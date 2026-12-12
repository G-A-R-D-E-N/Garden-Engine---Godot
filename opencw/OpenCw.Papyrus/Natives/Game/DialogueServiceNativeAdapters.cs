using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class DialogueServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Actor", "ShowBarterMenu"),
        new("Actor", "OpenInventory"),
        new("ObjectReference", "IsInDialogueWithPlayer"),
        new("Game", "StartDialogueCameraOrCenterOnTarget"),
        new("Game", "StopDialogueCamera"),
        new("Actor", "IsInScene"),
        new("Scene", "Pause"),
        new("TopicInfo", "GetOwningQuest"),
        new("Actor", "GetDialogueTarget"),
        new("ObjectReference", "GetCurrentScene"),
    };

    [PapyrusNative("Actor", "ShowBarterMenu")]
    public static void ShowBarterMenu(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.ShowBarterMenu(RefKey(receiver));

    [PapyrusNative("Actor", "OpenInventory")]
    public static void OpenInventory(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, bool force = false) =>
        quests.OpenActorInventory(RefKey(receiver), force);

    [PapyrusNative("ObjectReference", "IsInDialogueWithPlayer")]
    public static bool IsInDialogueWithPlayer(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.IsInDialogueWithPlayer(RefKey(receiver));

    [PapyrusNative("Game", "StartDialogueCameraOrCenterOnTarget", IsGlobal = true)]
    public static void StartDialogueCamera(IQuestSceneService quests, EngineValue target = default)
    {
        if (target.Kind is not (EngineValueKind.Reference or EngineValueKind.None))
            throw new InvalidOperationException("Game.StartDialogueCameraOrCenterOnTarget takes at most one reference");
        quests.StartDialogueCamera(target.Kind == EngineValueKind.Reference ? RefKey(target) : null);
    }

    [PapyrusNative("Game", "StopDialogueCamera", IsGlobal = true)]
    public static void StopDialogueCamera(IQuestSceneService quests, bool considerResume = false, bool switchingToFirstPerson = false) =>
        quests.StopDialogueCamera();

    [PapyrusNative("Actor", "IsInScene")]
    public static bool IsInScene(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.IsActorInScene(RefKey(receiver));

    [PapyrusNative("Scene", "Pause")]
    public static void Pause(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, bool paused) =>
        quests.PauseScene(FormKeyOf(receiver), paused);

    [PapyrusNative("TopicInfo", "GetOwningQuest")]
    public static EngineRefHandle GetOwningQuest(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver)
    {
        var info = ObjectKey(receiver);
        return quests.OwningQuestOfTopicInfo(info) is { Length: > 0 } quest
            ? NativeReferenceKeys.Handle(new EngineObjectReference(PapyrusOwnerId.ForForm(quest)))
            : throw new InvalidOperationException($"the owning quest of topic info {info} is not known: the dialogue layer has not run it in this session");
    }

    [PapyrusNative("Actor", "GetDialogueTarget")]
    public static EngineRefHandle GetDialogueTarget(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.DialogueTargetOf(RefKey(receiver)) is { } target
            ? NativeReferenceKeys.Handle(new EngineObjectReference(target) { ScriptType = "Actor" })
            : EngineRefHandle.Empty;

    [PapyrusNative("ObjectReference", "GetCurrentScene")]
    public static EngineRefHandle GetCurrentScene(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.CurrentSceneOf(RefKey(receiver)) is { } scene
            ? NativeReferenceKeys.Handle(new EngineObjectReference(scene) { ScriptType = "Scene" })
            : EngineRefHandle.Empty;

    private static string RefKey(EngineValue value)
    {
        if (value.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("the receiver is not an object reference");
        if (value.Reference.OwnerKind is { } ownerKind)
            return ownerKind is nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.DynamicReference)
                ? value.Reference.RefKey
                : throw new InvalidOperationException($"the receiver owner kind {ownerKind} is unsupported");
        var key = value.Reference.RefKey;
        if (string.IsNullOrEmpty(key))
            throw new InvalidOperationException("the receiver is not an object reference");
        if (!key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException("the receiver identity is not a reference form key");
        return key;
    }

    private static string ObjectKey(EngineValue value) =>
        value.Kind == EngineValueKind.Reference && value.Reference.IsValid
            ? value.Reference.RefKey
            : value.Kind == EngineValueKind.Reference && value.Reference.OwnerKind is { } kind
                ? throw new InvalidOperationException($"the receiver owner kind {kind} has no reference key")
                : throw new InvalidOperationException("the receiver is not an object reference");

    private static string FormKeyOf(EngineValue value)
    {
        if (value.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("the value is not a form");
        if (value.Reference.OwnerKind is { } ownerKind)
            return ownerKind == nameof(PapyrusOwnerKind.Form)
                ? value.Reference.RefKey
                : throw new InvalidOperationException($"the value owner kind {ownerKind} is not a form");
        var key = value.Reference.RefKey;
        if (string.IsNullOrEmpty(key) || !key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException("the value identity is not a form key");
        return key;
    }
}
