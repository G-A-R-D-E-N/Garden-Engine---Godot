using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class QuestSceneNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Quest", "IsRunning"),
        new("Quest", "IsCompleted"),
        new("Quest", "GetCurrentStageID"),
        new("Quest", "IsStageDone"),
        new("Quest", "Start"),
        new("Quest", "Stop"),
        new("Quest", "CompleteQuest"),
        new("Quest", "SetStage"),
        new("Quest", "SetCurrentStageID"),
        new("Quest", "SetObjectiveDisplayed"),
        new("Quest", "SetObjectiveCompleted"),
        new("Quest", "Reset"),
        new("Quest", "SetActive"),
        new("Quest", "IsActive"),
        new("Quest", "IsStarting"),
        new("Quest", "IsStopped"),
        new("Quest", "IsStopping"),
        new("Quest", "IsObjectiveDisplayed"),
        new("Quest", "IsObjectiveCompleted"),
        new("Quest", "IsObjectiveFailed"),
        new("Quest", "SetObjectiveFailed"),
        new("Quest", "CompleteAllObjectives"),
        new("Quest", "FailAllObjectives"),
        new("Scene", "IsPlaying"),
        new("Scene", "Stop"),
        new("Scene", "GetOwningQuest"),
    };

    [PapyrusNative("Quest", "IsRunning")]
    public static bool IsRunning(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.IsQuestRunning(Owner(quests, receiver, "Quest.IsRunning"));

    [PapyrusNative("Quest", "IsCompleted")]
    public static bool IsCompleted(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.IsQuestCompleted(Owner(quests, receiver, "Quest.IsCompleted"));

    [PapyrusNative("Quest", "GetCurrentStageID")]
    public static int GetStage(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.GetQuestStage(Owner(quests, receiver, "Quest.GetCurrentStageID"));

    [PapyrusNative("Quest", "IsStageDone")]
    public static bool IsStageDone(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, int stage) =>
        quests.IsQuestStageDone(Owner(quests, receiver, "Quest.IsStageDone"), stage);

    [PapyrusNative("Quest", "Start")]
    public static bool Start(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.ApplyQuestStart(Owner(quests, receiver, "Quest.Start"));

    [PapyrusNative("Quest", "Stop")]
    public static void Stop(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.StopQuest(Owner(quests, receiver, "Quest.Stop"));

    [PapyrusNative("Quest", "CompleteQuest")]
    public static void Complete(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.CompleteQuest(Owner(quests, receiver, "Quest.CompleteQuest"));

    [PapyrusNative("Quest", "SetStage")]
    public static bool SetStage(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, int stage) =>
        quests.SetQuestStage(Owner(quests, receiver, "Quest.SetStage"), stage);

    [PapyrusNative("Quest", "SetCurrentStageID")]
    public static bool SetCurrentStage(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, int stage) =>
        quests.SetQuestStage(Owner(quests, receiver, "Quest.SetCurrentStageID"), stage);

    [PapyrusNative("Quest", "SetObjectiveDisplayed")]
    public static void SetObjectiveDisplayed(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, int objective,
        bool displayed = true, bool force = false) =>
        quests.SetObjectiveDisplayed(Owner(quests, receiver, "Quest.SetObjectiveDisplayed"), objective, displayed, force);

    [PapyrusNative("Quest", "SetObjectiveCompleted")]
    public static void SetObjectiveCompleted(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, int objective,
        bool completed = true) =>
        quests.SetObjectiveCompleted(Owner(quests, receiver, "Quest.SetObjectiveCompleted"), objective, completed);

    [PapyrusNative("Quest", "Reset")]
    public static void Reset(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.ResetQuest(Owner(quests, receiver, "Quest.Reset"));

    [PapyrusNative("Quest", "SetActive")]
    public static void SetActive(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, bool active) =>
        quests.SetQuestActive(Owner(quests, receiver, "Quest.SetActive"), active);

    [PapyrusNative("Quest", "IsActive")]
    public static bool IsActive(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.IsQuestActive(Owner(quests, receiver, "Quest.IsActive"));

    [PapyrusNative("Quest", "IsStarting")]
    public static bool IsStarting(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver)
    {
        _ = Owner(quests, receiver, "Quest.IsStarting");
        return false;
    }

    [PapyrusNative("Quest", "IsStopped")]
    public static bool IsStopped(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver)
    {
        var quest = Owner(quests, receiver, "Quest.IsStopped");
        return !quests.IsQuestRunning(quest) && !quests.IsQuestCompleted(quest);
    }

    [PapyrusNative("Quest", "IsStopping")]
    public static bool IsStopping(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver)
    {
        _ = Owner(quests, receiver, "Quest.IsStopping");
        return false;
    }

    [PapyrusNative("Quest", "IsObjectiveDisplayed")]
    public static bool IsObjectiveDisplayed(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, int objective) =>
        quests.IsObjectiveDisplayed(Owner(quests, receiver, "Quest.IsObjectiveDisplayed"), objective);

    [PapyrusNative("Quest", "IsObjectiveCompleted")]
    public static bool IsObjectiveCompleted(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, int objective) =>
        quests.IsObjectiveCompleted(Owner(quests, receiver, "Quest.IsObjectiveCompleted"), objective);

    [PapyrusNative("Quest", "IsObjectiveFailed")]
    public static bool IsObjectiveFailed(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, int objective) =>
        quests.IsObjectiveFailed(Owner(quests, receiver, "Quest.IsObjectiveFailed"), objective);

    [PapyrusNative("Quest", "SetObjectiveFailed")]
    public static void SetObjectiveFailed(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, int objective,
        bool failed = true) =>
        quests.SetObjectiveFailed(Owner(quests, receiver, "Quest.SetObjectiveFailed"), objective, failed);

    [PapyrusNative("Quest", "CompleteAllObjectives")]
    public static void CompleteAllObjectives(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.CompleteAllObjectives(Owner(quests, receiver, "Quest.CompleteAllObjectives"));

    [PapyrusNative("Quest", "FailAllObjectives")]
    public static void FailAllObjectives(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.FailAllObjectives(Owner(quests, receiver, "Quest.FailAllObjectives"));

    [PapyrusNative("Scene", "IsPlaying")]
    public static bool IsScenePlaying(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.IsScenePlaying(SceneKey(receiver, "Scene.IsPlaying"));

    [PapyrusNative("Scene", "Stop")]
    public static void StopScene(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.StopScene(SceneKey(receiver, "Scene.Stop"));

    [PapyrusNative("Scene", "GetOwningQuest")]
    public static EngineRefHandle GetSceneOwningQuest(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.OwningQuestOfScene(SceneKey(receiver, "Scene.GetOwningQuest")) is { } quest
            ? NativeReferenceKeys.Handle(new EngineObjectReference(PapyrusOwnerId.ForForm(quest)))
            : EngineRefHandle.Empty;

    private static string Owner(IQuestSceneService quests, EngineValue receiver, string operation)
    {
        var key = Key(receiver, operation);
        return quests.IsQuestKnown(key)
            ? key
            : throw Refuse(operation, RefusalReason.InvalidArgument, "the receiver is not a known Quest form owner");
    }

    private static string SceneKey(EngineValue receiver, string operation)
    {
        var key = Key(receiver, operation);
        return receiver.Reference.FormOwner switch
        {
            true => key,
            false => throw Refuse(operation, RefusalReason.InvalidArgument, "the receiver owner is not a form"),
            null => key.Contains(':') && !key.Contains('#') ? key : throw Refuse(operation, RefusalReason.InvalidArgument, "the receiver identity is not a form key"),
        };
    }

    private static string Key(EngineValue receiver, string operation) =>
        receiver.Kind == EngineValueKind.Reference && receiver.Reference.IsValid && !string.IsNullOrWhiteSpace(receiver.Reference.RefKey)
            ? receiver.Reference.RefKey
            : throw Refuse(operation, RefusalReason.InvalidArgument, "the receiver is not a form");

    private static UnimplementedNativeException Refuse(string operation, RefusalReason reason, string detail) =>
        StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation, detail, reason);
}
