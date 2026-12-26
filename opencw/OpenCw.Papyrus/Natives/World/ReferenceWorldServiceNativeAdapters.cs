using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class ReferenceWorldServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("ObjectReference", "Enable"),
        new("ObjectReference", "Disable"),
        new("ObjectReference", "EnableNoWait"),
        new("ObjectReference", "DisableNoWait"),
        new("ObjectReference", "Delete"),
        new("ObjectReference", "IsDisabled"),
        new("ObjectReference", "IsEnabled"),
        new("ObjectReference", "Activate"),
        new("ObjectReference", "SetOpen"),
        new("ObjectReference", "GetDistance"),
    };

    [PapyrusNative("ObjectReference", "Enable")]
    public static void Enable(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        SetEnabled(world, receiver, arguments, true);

    [PapyrusNative("ObjectReference", "Disable")]
    public static void Disable(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        SetEnabled(world, receiver, arguments, false);

    [PapyrusNative("ObjectReference", "EnableNoWait")]
    public static void EnableNoWait(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        SetEnabled(world, receiver, arguments, true);

    [PapyrusNative("ObjectReference", "DisableNoWait")]
    public static void DisableNoWait(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        SetEnabled(world, receiver, arguments, false);

    [PapyrusNative("ObjectReference", "Delete")]
    public static void Delete(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var refKey = RefKey(receiver);
        if (arguments.Count != 0) throw new InvalidOperationException("Delete takes no arguments");
        world.DeleteReference(refKey);
    }

    [PapyrusNative("ObjectReference", "IsDisabled")]
    public static bool IsDisabled(IWorldQueryService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        QueryEnabled(world, receiver, arguments, invert: true);

    [PapyrusNative("ObjectReference", "IsEnabled")]
    public static bool IsEnabled(IWorldQueryService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        QueryEnabled(world, receiver, arguments, invert: false);

    // Constraint: a reference with no position counts as far away; infinity would not survive a JSON save.
    [PapyrusNative("ObjectReference", "GetDistance")]
    public static double GetDistance(IWorldQueryService world, [PapyrusReceiver] EngineValue receiver, EngineValue target) =>
        Math.Min(world.GetDistance(RefKey(receiver), RefKey(target)), float.MaxValue);

    [PapyrusNative("ObjectReference", "SetOpen")]
    public static void SetOpen(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var refKey = RefKey(receiver, allowAlias: false);
        if (arguments.Count > 1 || (arguments.Count == 1 && arguments[0].Kind != EngineValueKind.Bool))
            throw new InvalidOperationException("SetOpen takes at most one bool argument");
        world.SetOpenState(refKey, arguments.Count == 0 || arguments[0].Flag, false);
    }

    [PapyrusNative("ObjectReference", "Activate")]
    public static bool Activate(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var refKey = RefKey(receiver);
        if (arguments.Count is < 1 or > 2
            || (arguments[0].Kind != EngineValueKind.Reference && arguments[0].Kind != EngineValueKind.None)
            || (arguments.Count == 2 && arguments[1].Kind != EngineValueKind.Bool))
            throw new InvalidOperationException("Activate takes an activator reference and an optional bool");
        var activatorKey = arguments[0].Kind == EngineValueKind.Reference && arguments[0].Reference.IsValid
            ? arguments[0].Reference.RefKey
            : null;
        var defaultOnly = arguments.Count == 2 && arguments[1].Flag;
        return world.ActivateReference(refKey, activatorKey, defaultOnly);
    }

    private static void SetEnabled(IWorldMutationService world, EngineValue receiver, IReadOnlyList<EngineValue> arguments, bool enable)
    {
        var refKey = RefKey(receiver);
        if (arguments.Count > 1 || (arguments.Count == 1 && arguments[0].Kind != EngineValueKind.Bool))
            throw new InvalidOperationException("Enable and Disable take at most one bool argument");
        var fade = arguments.Count == 1 ? arguments[0].Flag : true;
        if (!world.SetReferenceEnabled(refKey, enable, fade))
            throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, enable ? "ObjectReference.Enable" : "ObjectReference.Disable",
                "the world service declined the enable state change", RefusalReason.BlockedByState);
    }

    private static bool QueryEnabled(IWorldQueryService world, EngineValue receiver, IReadOnlyList<EngineValue> arguments, bool invert)
    {
        var refKey = RefKey(receiver);
        if (arguments.Count != 0) throw new InvalidOperationException(invert ? "IsDisabled takes no arguments" : "IsEnabled takes no arguments");
        var enabled = world.IsReferenceEnabled(refKey);
        return invert ? !enabled : enabled;
    }

    private static string RefKey(EngineValue receiver, bool allowAlias = true)
    {
        if (receiver.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("the receiver is not an object reference");
        if (!allowAlias && receiver.Reference.IsQuestAlias)
            throw new InvalidOperationException("the receiver owner kind QuestAlias is unsupported");
        if (receiver.Reference.FormOwner == true)
            throw new InvalidOperationException("the receiver owner kind Form is unsupported");
        var key = receiver.Reference.RefKey;
        if (receiver.Reference.FormOwner is null && (!key.Contains(':') || key.Contains('#')))
            throw new InvalidOperationException("the receiver identity is not a reference form key");
        return key;
    }
}
