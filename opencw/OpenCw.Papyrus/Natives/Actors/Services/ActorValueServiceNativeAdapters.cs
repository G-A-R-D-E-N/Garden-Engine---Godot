using System.Collections.Concurrent;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IPlayerLiveValues
{
    double? Current(string actor, string value);

    double? Maximum(string actor, string value);

    double? Permanent(string actor, string value) => Maximum(actor, value);

    bool TryChange(string actor, string value, double delta);
}

public static class ActorValueServiceNativeAdapters
{
    private const int MaxLoggedMissingValues = 1024;
    private static readonly ConcurrentDictionary<(string Operation, string Actor), byte> LoggedMissingValues = new();

    public static IPlayerLiveValues? Player { get; set; }

    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("ObjectReference", "GetValue"),
        new("ObjectReference", "SetValue"),
        new("ObjectReference", "ModValue"),
        new("ObjectReference", "GetBaseValue"),
        new("ObjectReference", "GetPermanentValue"),
        new("ObjectReference", "DamageValue"),
        new("ObjectReference", "RestoreValue"),
        new("ObjectReference", "GetValuePercentage"),
    };

    [PapyrusNative("ObjectReference", "GetValue")]
    public static double GetValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value)
    {
        if (!TryKeys(receiver, value, "ObjectReference.GetValue", out var actor, out var name)) return 0;
        return Player?.Current(actor, name) ?? Entry(actors, actor, name, "ObjectReference.GetValue").CurrentValue;
    }

    [PapyrusNative("ObjectReference", "GetBaseValue")]
    public static double GetBaseValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value)
    {
        if (!TryKeys(receiver, value, "ObjectReference.GetBaseValue", out var actor, out var name)) return 0;
        return Player?.Maximum(actor, name) ?? Entry(actors, actor, name, "ObjectReference.GetBaseValue").BaseValue;
    }

    [PapyrusNative("ObjectReference", "GetPermanentValue")]
    public static double GetPermanentValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value)
    {
        if (!TryKeys(receiver, value, "ObjectReference.GetPermanentValue", out var actor, out var name)) return 0;
        if (Player?.Permanent(actor, name) is { } live)
        {
            if (actors?.TryGetLiveActorValue(actor, name, out var liveOverride) == true)
                return actors.HasExplicitActorValueBase(actor, name)
                    ? liveOverride.PermanentValue
                    : live + liveOverride.PermDelta;
            return live;
        }
        return Entry(actors, actor, name, "ObjectReference.GetPermanentValue").PermanentValue;
    }

    [PapyrusNative("ObjectReference", "GetValuePercentage")]
    public static double GetValuePercentage(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value)
    {
        if (!TryKeys(receiver, value, "ObjectReference.GetValuePercentage", out var actor, out var name)) return 0;
        if (Player?.Current(actor, name) is { } live && Player.Maximum(actor, name) is { } full && full > 0)
            return Math.Clamp(live / full, 0, 1);
        var entry = Entry(actors, actor, name, "ObjectReference.GetValuePercentage");
        var maximum = entry.BaseValue + entry.PermDelta + entry.TempDelta;
        return maximum > 0 ? Math.Clamp(entry.CurrentValue / maximum, 0, 1) : 0;
    }

    [PapyrusNative("ObjectReference", "SetValue")]
    public static void SetValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value, double amount)
    {
        if (!TryKeys(receiver, value, "ObjectReference.SetValue", out var actor, out var name)) return;
        if (!actors.SetActorValue(actor, name, amount)) throw Refused("ObjectReference.SetValue", name, actor, "the amount is not finite");
    }

    [PapyrusNative("ObjectReference", "ModValue")]
    public static void ModValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value, double amount)
    {
        if (!TryKeys(receiver, value, "ObjectReference.ModValue", out var actor, out var name)) return;
        if (!actors.ModifyActorValue(actor, name, ActorValueModifierKind.Permanent, amount))
            throw Refused("ObjectReference.ModValue", name, actor, "it has no readable base or the amount is not finite");
    }

    [PapyrusNative("ObjectReference", "DamageValue")]
    public static void DamageValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value, double amount)
    {
        if (!TryKeys(receiver, value, "ObjectReference.DamageValue", out var actor, out var name)) return;
        if (Player?.TryChange(actor, name, -Math.Max(amount, 0)) == true) return;
        if (!actors.DamageActorValue(actor, name, amount > 0 ? amount : 0))
            throw Refused("ObjectReference.DamageValue", name, actor, "it has no readable base or the amount is not finite");
    }

    [PapyrusNative("ObjectReference", "RestoreValue")]
    public static void RestoreValue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue value, double amount)
    {
        if (!TryKeys(receiver, value, "ObjectReference.RestoreValue", out var actor, out var name)) return;
        if (Player?.TryChange(actor, name, Math.Max(amount, 0)) == true) return;
        if (!actors.RestoreActorValue(actor, name, amount > 0 ? amount : 0))
            throw Refused("ObjectReference.RestoreValue", name, actor, "it has no readable base or the amount is not finite");
    }

    private static ActorValueEntry Entry(IActorStateService actors, string actor, string name, string operation) =>
        actors.TryGetActorValue(actor, name, out var entry)
            ? entry
            : throw Refused(operation, name, actor, "it has no readable base");

    private static bool TryKeys(EngineValue receiver, EngineValue value, string operation, out string actor, out string name)
    {
        actor = ReceiverKey(receiver, operation);
        if (value.Kind == EngineValueKind.None || (value.Kind == EngineValueKind.Reference && !value.Reference.IsValid))
        {
            if (LoggedMissingValues.Count < MaxLoggedMissingValues && LoggedMissingValues.TryAdd((operation, actor), 0))
                GardenLog.Warn($"[Papyrus] {operation} on {actor} received None ActorValue; returning default");
            name = "";
            return false;
        }
        if (value.Kind == EngineValueKind.Reference)
        {
            name = value.Reference.Identity ?? value.Reference.RefKey;
            return true;
        }
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation,
            "the actor value is not a reference", RefusalReason.InvalidArgument);
    }

    private static string ReceiverKey(EngineValue value, string operation)
    {
        if (value.Kind != EngineValueKind.Reference || !value.Reference.IsValid)
            throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation,
                "the receiver is not a reference", RefusalReason.InvalidArgument);
        return value.Reference.OwnerKind == nameof(PapyrusOwnerKind.DynamicReference) && value.Reference.Identity is { Length: > 0 } identity
            ? identity
            : value.Reference.RefKey;
    }

    private static Exception Refused(string operation, string value, string actor, string why) =>
        StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation,
            $"the actor value {value} on {actor} cannot be used: {why}", RefusalReason.BlockedByState);
}
