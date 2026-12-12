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

    [PapyrusNative("ObjectReference", "PlayGamebryoAnimation", IsUnimplementedStub = true)]
    public static bool PlayGamebryoAnimation([PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "ObjectReference.PlayGamebryoAnimation",
            "Garden has no legacy animation player connected", RefusalReason.MissingService);
}
