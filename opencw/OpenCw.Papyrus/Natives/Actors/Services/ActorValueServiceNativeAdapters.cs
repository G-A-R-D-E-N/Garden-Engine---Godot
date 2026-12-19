using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IPlayerLiveValues
{
    double? Current(string actor, string value);

    double? Maximum(string actor, string value);

    bool TryChange(string actor, string value, double delta);
}

public static class ActorValueServiceNativeAdapters
{
    public static IPlayerLiveValues? Player { get; set; }

    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("ObjectReference", "GetValue"),
        new("ObjectReference", "SetValue"),
        new("ObjectReference", "ModValue"),
        new("ObjectReference", "GetBaseValue"),
        new("ObjectReference", "DamageValue"),
        new("ObjectReference", "RestoreValue"),
        new("ObjectReference", "GetValuePercentage"),
    };

    [PapyrusNative("ObjectReference", "GetValue")]
    public static double GetValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value)
    {
        var (actor, name) = Keys(receiver, value, "ObjectReference.GetValue");
        return Player?.Current(actor, name) ?? Entry(actors, receiver, value, "ObjectReference.GetValue").CurrentValue;
    }

    [PapyrusNative("ObjectReference", "GetBaseValue")]
    public static double GetBaseValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value)
    {
        var (actor, name) = Keys(receiver, value, "ObjectReference.GetBaseValue");
        return Player?.Maximum(actor, name) ?? Entry(actors, receiver, value, "ObjectReference.GetBaseValue").BaseValue;
    }

    [PapyrusNative("ObjectReference", "GetValuePercentage")]
    public static double GetValuePercentage(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value)
    {
        var (actor, name) = Keys(receiver, value, "ObjectReference.GetValuePercentage");
        if (Player?.Current(actor, name) is { } live && Player.Maximum(actor, name) is { } full && full > 0)
            return Math.Clamp(live / full, 0, 1);
        var entry = Entry(actors, receiver, value, "ObjectReference.GetValuePercentage");
        var maximum = entry.BaseValue + entry.PermDelta + entry.TempDelta;
        return maximum > 0 ? Math.Clamp(entry.CurrentValue / maximum, 0, 1) : 0;
    }

    [PapyrusNative("ObjectReference", "SetValue")]
    public static void SetValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value, double amount)
    {
        var (actor, name) = Keys(receiver, value, "ObjectReference.SetValue");
        if (!actors.SetActorValue(actor, name, amount)) throw Refused("ObjectReference.SetValue", name, actor, "the amount is not finite");
    }

    [PapyrusNative("ObjectReference", "ModValue")]
    public static void ModValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value, double amount)
    {
        var (actor, name) = Keys(receiver, value, "ObjectReference.ModValue");
        if (!actors.ModifyActorValue(actor, name, ActorValueModifierKind.Permanent, amount))
            throw Refused("ObjectReference.ModValue", name, actor, "it has no readable base or the amount is not finite");
    }

    [PapyrusNative("ObjectReference", "DamageValue")]
    public static void DamageValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value, double amount)
    {
        var (actor, name) = Keys(receiver, value, "ObjectReference.DamageValue");
        if (Player?.TryChange(actor, name, -Math.Max(amount, 0)) == true) return;
        if (!actors.DamageActorValue(actor, name, amount > 0 ? amount : 0))
            throw Refused("ObjectReference.DamageValue", name, actor, "it has no readable base or the amount is not finite");
    }

    [PapyrusNative("ObjectReference", "RestoreValue")]
    public static void RestoreValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value, double amount)
    {
        var (actor, name) = Keys(receiver, value, "ObjectReference.RestoreValue");
        if (Player?.TryChange(actor, name, Math.Max(amount, 0)) == true) return;
        if (!actors.RestoreActorValue(actor, name, amount > 0 ? amount : 0))
            throw Refused("ObjectReference.RestoreValue", name, actor, "it has no readable base or the amount is not finite");
    }

    private static ActorValueEntry Entry(IActorStateService actors, EngineValue receiver, EngineValue value, string operation)
    {
        var (actor, name) = Keys(receiver, value, operation);
        return actors.TryGetActorValue(actor, name, out var entry)
            ? entry
            : throw Refused(operation, name, actor, "it has no readable base");
    }

    private static (string Actor, string Value) Keys(EngineValue receiver, EngineValue value, string operation) =>
        (ReceiverKey(receiver, operation), ValueKey(value, operation));

    private static string ReceiverKey(EngineValue value, string operation)
    {
        if (value.Kind != EngineValueKind.Reference || !value.Reference.IsValid)
            throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation,
                "the receiver is not a reference", RefusalReason.InvalidArgument);
        return value.Reference.OwnerKind == nameof(PapyrusOwnerKind.DynamicReference) && value.Reference.Identity is { Length: > 0 } identity
            ? identity
            : value.Reference.RefKey;
    }

    private static string ValueKey(EngineValue value, string operation) =>
        value.Kind == EngineValueKind.Reference && value.Reference.IsValid
            ? value.Reference.Identity ?? value.Reference.RefKey
            : throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation,
                "the actor value is not a reference", RefusalReason.InvalidArgument);

    private static Exception Refused(string operation, string value, string actor, string why) =>
        StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation,
            $"the actor value {value} on {actor} cannot be used: {why}", RefusalReason.BlockedByState);
}
