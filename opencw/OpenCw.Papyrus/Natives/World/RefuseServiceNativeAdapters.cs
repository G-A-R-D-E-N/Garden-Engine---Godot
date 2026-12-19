using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class RefuseServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Game", "SetPlayerAIDriven"),
        new("ObjectReference", "PlayGamebryoAnimation"),
    };

    [PapyrusNative("Game", "SetPlayerAIDriven", IsGlobal = true, IsUnimplementedStub = true)]
    public static void SetPlayerAiDriven(IReadOnlyList<EngineValue> arguments) =>
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "Game.SetPlayerAIDriven",
            "Garden has no player AI control connected", RefusalReason.MissingService);

    [PapyrusNative("ObjectReference", "PlayGamebryoAnimation")]
    public static bool PlayGamebryoAnimation(IActorPresentationService actor, [PapyrusReceiver] EngineValue receiver,
        string animation, bool startOver = false, double easeInTime = 0.0)
    {
        if (string.IsNullOrWhiteSpace(animation)) return false;
        var refKey = ActorServiceNativeKeys.RefKey(receiver);
        return !startOver && actor.IsPlayingGamebryoAnimation(refKey, animation) || actor.PlayGamebryoAnimation(refKey, animation);
    }
}
