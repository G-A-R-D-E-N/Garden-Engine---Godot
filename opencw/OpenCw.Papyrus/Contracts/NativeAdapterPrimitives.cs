using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed record GameplayNativeFamily(string Family, string OwningSystem, string Key, NativeId Native);

public enum AdapterState
{
    Bound,
    Conflict,
    Unsupported,
}

public sealed record AdapterOutcome(GameplayNativeFamily Family, AdapterState State, string Reason);

public sealed record AdapterReport(IReadOnlyList<AdapterOutcome> Natives, int Bound, int Unbound)
{
    public string ToReport()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture,
            $"natives={Natives.Count} bound={Bound} unbound={Unbound}\n");
        foreach (var outcome in Natives)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"  {outcome.Family.Native} family={outcome.Family.Family} system={outcome.Family.OwningSystem} {outcome.State.ToString().ToLowerInvariant()} {outcome.Reason}\n");
        }
        return text.ToString();
    }

    public string Digest() => Sha256Hex.OfText(ToReport());
}

internal static class NativeBinding
{
    internal readonly record struct Native(
        GameplayNativeFamily Family, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> Handler);

    internal static GameplayNativeFamily Family(string family, string key, string script, string name) =>
        new(family, "Garden.Interaction", key, new NativeId(script, name));

    internal static AdapterReport Bind(IScriptHost host, EvidenceGate gate, string systemKey, string boundReason,
        NativeTargetKind kind, string? requiredScript, params Native[] natives)
    {
        var outcomes = new List<AdapterOutcome>();
        gate.Gate(systemKey);
        foreach (var (family, handler) in natives)
        {
            outcomes.Add(host.TryRegisterNative(family.Native, handler, kind, requiredScript)
                ? new AdapterOutcome(family, AdapterState.Bound, boundReason)
                : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved"));
        }
        var bound = outcomes.FindAll(outcome => outcome.State == AdapterState.Bound).Count;
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }
}

internal static class NativeReferenceKeys
{
    internal const string CoreSystemKey = "system.core";

    internal static string RefKey(PapyrusValue receiver, Func<string, int, string?>? resolveAlias = null)
    {
        if (receiver.Kind != PapyrusValueKind.Object)
            throw new InvalidOperationException("the receiver is not an object reference");
        if (receiver.Reference is ScriptInstance { Owner: { } scriptOwner })
            return RefKeyFromOwner(scriptOwner, resolveAlias);
        if (receiver.Reference is not EngineObjectReference reference)
            throw new InvalidOperationException("the receiver is not an object reference");
        if (reference.Owner is not { } owner)
        {
            if (!reference.Identity.Contains(':') || reference.Identity.Contains('#'))
                throw new InvalidOperationException("the receiver identity is not a reference form key");
            return reference.Identity;
        }
        if (reference.Identity != owner.Key)
            throw new InvalidOperationException("the receiver has no valid Garden owner");
        return RefKeyFromOwner(owner, resolveAlias);
    }

    private static string RefKeyFromOwner(PapyrusOwnerId owner, Func<string, int, string?>? resolveAlias)
    {
        if (owner.Kind is PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference)
            return owner.Discriminator;
        if (owner.Kind == PapyrusOwnerKind.QuestAlias
            && resolveAlias is not null
            && int.TryParse(owner.Discriminator, NumberStyles.Integer, CultureInfo.InvariantCulture, out var aliasId))
        {
            return resolveAlias(owner.BaseFormKey, aliasId)
                ?? throw new InvalidOperationException($"the receiver quest alias {owner.BaseFormKey}#{aliasId} is currently unfilled");
        }
        throw new InvalidOperationException($"the receiver owner kind {owner.Kind} is unsupported");
    }

    internal static string ObjectKey(PapyrusValue receiver)
    {
        if (receiver.Kind != PapyrusValueKind.Object || receiver.Reference is not EngineObjectReference reference)
            throw new InvalidOperationException("the receiver is not an object reference");
        return reference.Owner switch
        {
            null => reference.Identity,
            { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } owner => owner.Discriminator,
            { Kind: PapyrusOwnerKind.Form } owner => owner.BaseFormKey,
            { } owner => throw new InvalidOperationException($"the receiver owner kind {owner.Kind} has no reference key"),
        };
    }

    internal static EngineRefHandle Handle(EngineObjectReference reference) => reference.Owner switch
    {
        null => new EngineRefHandle(reference.Identity) { ScriptType = reference.ScriptType },
        { Kind: PapyrusOwnerKind.Form } owner => new EngineRefHandle(owner.BaseFormKey, FormOwner: true)
        {
            OwnerKind = nameof(PapyrusOwnerKind.Form),
            ScriptType = reference.ScriptType,
        },
        { } owner => new EngineRefHandle(owner.Discriminator, owner.BaseFormKey, FormOwner: false)
        {
            OwnerKind = owner.Kind.ToString(),
            ScriptType = reference.ScriptType,
        },
    };

    internal static EngineObjectReference Reference(EngineRefHandle handle)
    {
        if (handle.OwnerKind is not { } kind) return new EngineObjectReference(handle.RefKey) { ScriptType = handle.ScriptType };
        var parsed = Enum.Parse<PapyrusOwnerKind>(kind);
        var owner = parsed == PapyrusOwnerKind.Form
            ? PapyrusOwnerId.ForForm(handle.RefKey)
            : PapyrusOwnerId.From(parsed, handle.BaseKey ?? "", handle.RefKey);
        return new EngineObjectReference(owner) { ScriptType = handle.ScriptType };
    }

    internal static string SenderKey(PapyrusValue sender) => sender.Reference switch
    {
        EngineObjectReference { Owner: { } owner } => OwnerKey(owner),
        EngineObjectReference engine => engine.Identity,
        ScriptInstance { Owner: { } owner } => OwnerKey(owner),
        _ => throw new InvalidOperationException("the custom event sender must be an object with an identity"),
    };

    private static string OwnerKey(PapyrusOwnerId owner) => owner.Kind switch
    {
        PapyrusOwnerKind.PlacedReference => owner.Discriminator,
        PapyrusOwnerKind.Form => owner.BaseFormKey,
        _ => owner.Key,
    };

    internal static PapyrusValue FromEngineValue(EngineValue value) => value.Kind switch
    {
        EngineValueKind.None => PapyrusValue.None,
        EngineValueKind.Int => PapyrusValue.FromInt(value.Integer),
        EngineValueKind.Float => PapyrusValue.FromFloat(value.Real),
        EngineValueKind.Bool => PapyrusValue.FromBool(value.Flag),
        EngineValueKind.String => PapyrusValue.FromString(value.Text ?? ""),
        EngineValueKind.Reference => value.Reference.IsValid ? PapyrusValue.FromObject(Reference(value.Reference)) : PapyrusValue.None,
        EngineValueKind.Array => PapyrusValue.FromArray(value.Elements!.Select(FromEngineValue).ToArray()),
        EngineValueKind.Struct => PapyrusValue.FromStruct(value.Members!.ToDictionary(pair => pair.Key, pair => FromEngineValue(pair.Value))),
        _ => throw new InvalidOperationException($"unsupported engine value {value.Kind}"),
    };

    internal static string FormKey(PapyrusValue value, string label)
    {
        if (value.Kind != PapyrusValueKind.Object || value.Reference is not EngineObjectReference reference)
            throw new InvalidOperationException($"the {label} is none or not a form");
        var key = reference.Identity;
        if (reference.Owner is { } owner)
        {
            if (owner.Kind != PapyrusOwnerKind.Form) throw new InvalidOperationException($"the {label} owner kind {owner.Kind} is unsupported");
            key = owner.BaseFormKey;
        }
        if (string.IsNullOrWhiteSpace(key) || !key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException($"the {label} identity is not a form key");
        return key;
    }
}

public interface IGeneratedDispatchGuard
{
    bool Allows(NativeId native, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments);
}

public interface IGeneratedNativeHost
{
    bool TryRegisterGeneratedNative(NativeId native, IEngineServices services, NativeTargetKind kind, string? requiredScript = null);
    void EnableGeneratedDispatch(IEngineServices services, IEnumerable<NativeId> natives, IGeneratedDispatchGuard? guard = null);
}
