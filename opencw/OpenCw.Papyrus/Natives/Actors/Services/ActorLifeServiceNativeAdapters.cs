using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class ActorLifeServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Actor", "IsDead"),
        new("Actor", "IsBleedingOut"),
    };

    [PapyrusNative("Actor", "IsDead")]
    public static bool IsDead(IActorStateService actors, [PapyrusReceiver] EngineValue receiver)
    {
        if (receiver.Kind != EngineValueKind.Reference || !receiver.Reference.IsValid)
            throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "Actor.IsDead", "the receiver is not a reference", RefusalReason.InvalidArgument);
        if (receiver.Reference.OwnerKind is not { } ownerKind)
            throw new InvalidOperationException("the receiver has no valid Garden owner");
        if (ownerKind is not (nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.DynamicReference)))
            throw new InvalidOperationException($"the receiver owner kind {ownerKind} is unsupported");
        return actors.TryGetActorDead(receiver.Reference.RefKey, out var dead)
            ? dead
            : throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "Actor.IsDead",
                $"Garden has no actor state for {receiver.Reference.RefKey}", RefusalReason.BlockedByState);
    }

    [PapyrusNative("Actor", "IsBleedingOut")]
    public static bool IsBleedingOut(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        RefKey(receiver) is { } key && actors.IsActorBleedingOut(key);

    private static string? RefKey(EngineValue receiver)
    {
        if (receiver.Kind != EngineValueKind.Reference || !receiver.Reference.IsValid) return null;
        if (receiver.Reference.OwnerKind is { } ownerKind)
            return ownerKind is nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.DynamicReference)
                ? receiver.Reference.RefKey
                : null;
        var key = receiver.Reference.RefKey;
        return key.Contains(':') && !key.Contains('#') ? key : null;
    }
}
