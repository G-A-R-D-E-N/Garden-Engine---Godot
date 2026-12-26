using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using RadicleKey = Radicle.Interop.FormKey;
using static OpenCommonwealth.WorkshopNativeArgs;

namespace OpenCommonwealth;

internal sealed class WorkshopObjectStateNatives(WorkshopNativeContext ctx)
{
    public void Bind()
    {
        ctx.Reg("ObjectReference", "SetHarvested", (r, a) => Done(() => SetHarvested(ctx.Self(r), Flag(a, 0, true))));
        ctx.Reg("ObjectReference", "IsCreated", (r, _) => PapyrusValue.FromBool(IsCreated(ctx.Self(r))));
        ctx.Reg("ObjectReference", "SetPersistLoc", (r, a) => Done(() => NativeWorldState.Current.SetPersistLocation(ctx.Self(r), OptionalForm(a, 0, "location"))));
        ctx.Reg("ObjectReference", "getLinkedRefChildren", (r, a) => LinkedChildren(ctx.Self(r), a));
        ctx.Reg("ObjectReference", "GetRefsLinkedToMe", (r, a) => RefsLinkedToMe(ctx.Self(r), a));
        ctx.Reg("ObjectReference", "Reset", (r, a) => Done(() => ResetReference(ctx.Self(r), OptionalForm(a, 0, "target"))));
        ctx.Reg("ObjectReference", "PlayImpactEffect", (r, a) => PapyrusValue.FromBool(PlayImpactEffect(ctx.Self(r), a)));
        ctx.Reg("ObjectReference", "SendStealAlarm", (r, a) => Done(() => SendStealAlarm(ctx.Self(r), OptionalForm(a, 0, "thief"))));
        ctx.Reg("ObjectReference", "GetEnableParent", (r, _) => GetEnableParent(ctx.Self(r)));
        ctx.Reg("ObjectReference", "AttachTo", (r, a) => Done(() => AttachTo(ctx.Self(r), OptionalForm(a, 0, "parent"))));
        ctx.Reg("Terminal", "ShowOnPipboy", (r, _) => PapyrusValue.FromBool(UI.Terminals.TerminalOpener.ShowOnPipboy(NativeReferenceKeys.FormKey(r, "terminal"))));
        ctx.Reg("ScriptObject", "CallFunction", CallScriptFunction, NativeTargetKind.ScriptInstance);
        ctx.Reg("ScriptObject", "GetPropertyValue", GetScriptPropertyValue, NativeTargetKind.ScriptInstance);
        ctx.Reg("ScriptObject", "SetPropertyValue", SetScriptPropertyValue, NativeTargetKind.ScriptInstance);
    }

    private void ResetReference(string refKey, string? targetKey)
    {
        var ledger = ContainerLedger.Current;
        ledger.ResetContainer(refKey);
        if (ReferenceEnable.Find(refKey) is { } node && GodotObject.IsInstanceValid(node))
        {
            if (targetKey is not null && ReferenceEnable.Find(targetKey) is { } targetNode && GodotObject.IsInstanceValid(targetNode))
                WorkshopNodeMotion.Move(refKey, node, targetNode.GlobalPosition, (float)targetNode.GlobalRotation.Y);
            if (node.GetParent() is { } cellRoot)
            {
                if (node.HasMeta(ScriptAttachments.MetadataKey))
                    PapyrusCellHost.MarkReset(cellRoot, node);
                Callable.From(() =>
                {
                    if (GodotObject.IsInstanceValid(cellRoot))
                        PapyrusRuntime.Of(cellRoot)?.CellHost.DeliverResets(cellRoot);
                }).CallDeferred();
            }
        }
    }

    private static bool PlayImpactEffect(string refKey, IReadOnlyList<PapyrusValue> arguments)
    {
        var impactKey = OptionalForm(arguments, 0, "impact data set");
        if (impactKey is null || ReferenceEnable.Find(refKey) is not { } node || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            return false;
        var nodeName = Text(arguments, 1);
        var origin = !string.IsNullOrWhiteSpace(nodeName) && WorkshopNodeMotion.NamedNode(node, nodeName) is { } named
            ? named.GlobalPosition
            : node.GlobalPosition;
        var dir = new Vector3((float)Number(arguments, 2, 0), (float)Number(arguments, 3, -1), (float)Number(arguments, 4, 0));
        if (dir.LengthSquared() < 1e-4f) dir = Vector3.Down;
        DynamicDecalHost.Ensure(node).PlaceImpact(impactKey, null, null, null, origin, dir.Normalized());
        return true;
    }

    private static void SendStealAlarm(string refKey, string? thiefKey)
    {
        if (thiefKey is null) return;
        var owner = ReferenceOverrides.Current.TryGetOwner(refKey, out var held) ? held.ActorRef : null;
        if (string.IsNullOrWhiteSpace(owner) && GameLoader.TryParseKey(refKey, out var form))
            PlayRecordAccess.TryReadActiveRecords(records => records.Winner(form) is { } rec ? records.PlacedReference(rec).Owner?.ToString() : null, out owner);
        var crime = CrimeLedger.Current.Report(CrimeKind.Theft, owner, owner, 1, refKey, witnessed: true);
        LiveCrimeAlarms.Raise(crime);
    }

    private static PapyrusValue GetEnableParent(string refKey)
    {
        if (!GameLoader.TryParseKey(refKey, out var form)) return PapyrusValue.None;
        if (!PlayRecordAccess.TryReadActiveRecords(records =>
                records.Winner(form) is { } rec && records.PlacedReference(rec).EnableParent is { LocalId: not 0 } ep ? ep.ToString() : null,
                out var parentKey) || string.IsNullOrEmpty(parentKey))
            return PapyrusValue.None;
        return Form(parentKey, "ObjectReference");
    }

    private static void AttachTo(string refKey, string? parentKey)
    {
        if (string.IsNullOrWhiteSpace(parentKey)) return;
        var child = WorkshopNodeMotion.NodeOf(refKey);
        var parent = WorkshopNodeMotion.NodeOf(parentKey);
        if (child is null || parent is null || !GodotObject.IsInstanceValid(child) || !GodotObject.IsInstanceValid(parent) || child == parent)
            return;
        if (parent.IsAncestorOf(child)) return;
        if (child.IsAncestorOf(parent)) return;
        var transform = child.IsInsideTree() ? child.GlobalTransform : child.Transform;
        child.GetParent()?.RemoveChild(child);
        parent.AddChild(child);
        if (child.IsInsideTree()) child.GlobalTransform = transform;
    }

    private PapyrusValue CallScriptFunction(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (receiver.Kind != PapyrusValueKind.Object || receiver.Reference is not ScriptInstance instance)
            throw Refused("ScriptObject.CallFunction", "the receiver is not a script instance", RefusalReason.InvalidArgument);
        var functionName = Text(arguments, 0);
        if (string.IsNullOrWhiteSpace(functionName))
            throw Refused("ScriptObject.CallFunction", "the function name is empty", RefusalReason.InvalidArgument);
        IReadOnlyList<PapyrusValue> parameters = arguments.Count > 1 && arguments[1].Kind == PapyrusValueKind.Array && arguments[1].Elements is { } elems
            ? elems
            : Array.Empty<PapyrusValue>();
        if (ctx.Host is OpenCommonwealth.Services.Papyrus.Host.RadicleScriptHost { InNativeCallback: true })
        {
            var packed = EngineValue.FromArray(parameters.Select(ToEngineValue).ToArray());
            ctx.Services.ScriptHostState.QueueScriptCall(instance, functionName, packed);
            return PapyrusValue.None;
        }
        return ctx.Host.CallScriptFunction(instance, functionName, parameters);
    }

    private static EngineValue ToEngineValue(PapyrusValue value)
    {
        if (value.Kind == PapyrusValueKind.Int) return EngineValue.FromInt(value.Integer);
        if (value.Kind == PapyrusValueKind.Float) return EngineValue.FromFloat(value.Real);
        if (value.Kind == PapyrusValueKind.Bool) return EngineValue.FromBool(value.Flag);
        if (value.Kind == PapyrusValueKind.String) return EngineValue.FromString(value.Text ?? "");
        if (value.Kind == PapyrusValueKind.Object && value.Reference is EngineObjectReference obj)
            return EngineValue.FromReference(OpenCommonwealth.Services.Papyrus.Natives.NativeReferenceKeys.Handle(obj));
        return EngineValue.None;
    }

    private PapyrusValue GetScriptPropertyValue(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (receiver.Kind != PapyrusValueKind.Object || receiver.Reference is not ScriptInstance instance)
            throw Refused("ScriptObject.GetPropertyValue", "the receiver is not a script instance", RefusalReason.InvalidArgument);
        var propName = Text(arguments, 0);
        if (string.IsNullOrWhiteSpace(propName)) return PapyrusValue.None;
        return ctx.Host.ReadScriptProperty(instance, propName);
    }

    private PapyrusValue SetScriptPropertyValue(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (receiver.Kind != PapyrusValueKind.Object || receiver.Reference is not ScriptInstance instance)
            throw Refused("ScriptObject.SetPropertyValue", "the receiver is not a script instance", RefusalReason.InvalidArgument);
        var propName = Text(arguments, 0);
        var value = arguments.Count > 1 ? arguments[1] : PapyrusValue.None;
        if (!string.IsNullOrWhiteSpace(propName))
            ctx.Host.WriteScriptProperty(instance, propName, value);
        return PapyrusValue.None;
    }

    private static void SetHarvested(string refKey, bool harvested)
    {
        if (harvested) HarvestedPlants.Current.Mark(refKey, RadicleFormLookup.PlacementWithCell(refKey)?.CellKey ?? "");
        else HarvestedPlants.Current.Unmark(refKey);
    }

    private static bool IsCreated(string key) =>
        key.StartsWith(BuiltObjectLedger.TokenPrefix, StringComparison.Ordinal) || key.StartsWith(SpawnService.DynamicPrefix, StringComparison.Ordinal);

    internal static IReadOnlyList<string> LinkedRefChildrenOf(string target, string? keyword) =>
        RuntimeLinkers(target, keyword).Concat(PlacedLinkers(target, keyword))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static PapyrusValue LinkedChildren(string target, IReadOnlyList<PapyrusValue> arguments) =>
        References(LinkedRefChildrenOf(target, OptionalForm(arguments, 0, "keyword")));

    private PapyrusValue RefsLinkedToMe(string target, IReadOnlyList<PapyrusValue> arguments)
    {
        var keyword = OptionalForm(arguments, 0, "keyword");
        var excluded = OptionalForm(arguments, 1, "excluded keyword");
        return References(LinkedRefChildrenOf(target, keyword)
            .Where(child => excluded is null || !HasLink(child, excluded)));
    }

    private static bool HasLink(string refKey, string keyword) =>
        ReferenceOverrides.Current.TryGetLink(refKey, keyword, out var target)
            ? target is not null
            : RadicleLinkedRefs.Read(refKey, keyword) is not null;

    private static PapyrusValue References(IEnumerable<string> keys) =>
        PapyrusValue.FromArray(keys.Select(key => Form(key, "ObjectReference")).ToArray());

    private static IEnumerable<string> PlacedLinkers(string target, string? keyword)
    {
        if (!RecordKey.TryParse(target, out _, out _)) return [];
        Exception? failure = null;
        var read = PlayRecordAccess.TryReadRecords(
            records => new RadicleRecordReader(records) { OnFailure = ex => failure = ex }.ReferencedBy(target),
            out var hits,
            ex => failure = ex);
        if (failure is not null)
        {
            GD.PushWarning($"[Papyrus] placed linked-reference lookup failed for {target}: {failure.Message}");
            throw Refused("ObjectReference.GetLinkedRefChildren", $"the placed linked references of {target} could not be read: {failure.Message}");
        }
        if (!read)
        {
            GD.PushWarning($"[Papyrus] placed linked-reference lookup skipped for {target}: record sources are not loaded");
            return [];
        }
        if (hits is null)
            throw Refused("ObjectReference.GetLinkedRefChildren", $"the placed linked references of {target} could not be read");
        return hits.Where(hit => hit.Subrecord == "XLKR").Select(hit => hit.Record)
            .Where(child => !ReferenceOverrides.Current.TryGetLink(child, keyword, out _)
                && RadicleLinkedRefs.Read(child, keyword) is { } linked && SceneActorLookup.SameForm(linked, target));
    }

    private static List<string> RuntimeLinkers(string target, string? keyword)
    {
        RadicleKey? parsed = keyword is not null && GameLoader.TryParseKey(keyword, out var key) ? key : null;
        var children = new List<string>(ReferenceOverrides.Current.ChildrenOf(target, keyword));
        foreach (var built in BuiltObjectLedger.Current.All)
            if (!ReferenceOverrides.Current.TryGetLink(built.Token, keyword, out _)
                && BuiltObjectScripts.LinkedRef(built.Token, parsed) is { } bench && SceneActorLookup.SameForm(bench, target))
                children.Add(built.Token);
        return children;
    }
}
