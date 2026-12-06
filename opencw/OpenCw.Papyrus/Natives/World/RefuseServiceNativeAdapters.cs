using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class RefuseServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Game", "GetDifficulty"),
        new("Game", "SetPlayerAIDriven"),
        new("Actor", "IsTalking"),
        new("InstanceNamingRules", "MergeWith"),
        new("ObjectReference", "SetLockLevel"),
        new("ObjectReference", "SetActivateTextOverride"),
        new("ObjectReference", "PlayGamebryoAnimation"),
        new("Faction", "SetEnemy"),
        new("Faction", "SetAlly"),
    };

    [PapyrusNative("Game", "GetDifficulty", IsGlobal = true, IsUnimplementedStub = true)]
    public static int GetDifficulty(IReadOnlyList<EngineValue> arguments) =>
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "Game.GetDifficulty",
            "Garden has no difficulty reader connected", RefusalReason.MissingService);

    [PapyrusNative("Game", "SetPlayerAIDriven", IsGlobal = true, IsUnimplementedStub = true)]
    public static void SetPlayerAiDriven(IReadOnlyList<EngineValue> arguments) =>
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "Game.SetPlayerAIDriven",
            "Garden has no player AI control connected", RefusalReason.MissingService);

    [PapyrusNative("Actor", "IsTalking", IsUnimplementedStub = true)]
    public static bool IsTalking([PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "Actor.IsTalking",
            "Garden has no dialogue state reader connected", RefusalReason.MissingService);

    [PapyrusNative("InstanceNamingRules", "MergeWith", IsUnimplementedStub = true)]
    public static void MergeWith([PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "InstanceNamingRules.MergeWith",
            "Garden has no naming rule store connected", RefusalReason.MissingService);

    [PapyrusNative("ObjectReference", "SetLockLevel", IsUnimplementedStub = true)]
    public static void SetLockLevel([PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "ObjectReference.SetLockLevel",
            "Garden has no lock level writer connected", RefusalReason.MissingService);

    [PapyrusNative("ObjectReference", "SetActivateTextOverride", IsUnimplementedStub = true)]
    public static void SetActivateTextOverride([PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "ObjectReference.SetActivateTextOverride",
            "Garden has no activation prompt override connected", RefusalReason.MissingService);

    [PapyrusNative("ObjectReference", "PlayGamebryoAnimation", IsUnimplementedStub = true)]
    public static bool PlayGamebryoAnimation([PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "ObjectReference.PlayGamebryoAnimation",
            "Garden has no legacy animation player connected", RefusalReason.MissingService);

    [PapyrusNative("Faction", "SetEnemy", IsUnimplementedStub = true)]
    public static void SetEnemy([PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "Faction.SetEnemy",
            "Garden has no faction relation store connected", RefusalReason.MissingService);

    [PapyrusNative("Faction", "SetAlly", IsUnimplementedStub = true)]
    public static void SetAlly([PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "Faction.SetAlly",
            "Garden has no faction relation store connected", RefusalReason.MissingService);
}
