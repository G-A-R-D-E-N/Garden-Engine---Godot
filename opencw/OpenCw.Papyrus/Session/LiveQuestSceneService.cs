using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Session;

public sealed class LiveQuestSceneService : IQuestSceneService
{
    private readonly Func<GameSession?> _session;
    private readonly Func<SceneRuntime?> _scenes;
    private readonly Func<QuestAliasResolver?> _aliases;

    public LiveQuestSceneService(
        Func<GameSession?> session,
        Func<SceneRuntime?> scenes,
        Func<QuestAliasResolver?> aliases)
    {
        _session = session;
        _scenes = scenes;
        _aliases = aliases;
    }

    private QuestStateMachine? Stages => _session()?.QuestStages;

    private QuestStateMachine? StagesFor(string questKey)
    {
        var state = _session()?.QuestStages;
        if (state is not null && !string.IsNullOrWhiteSpace(questKey))
            state.BeforeQuestAccessed?.Invoke(questKey);
        return state;
    }

    public bool IsQuestKnown(string questKey) => Stages?.IsOwner(questKey) ?? false;
    public bool IsQuestRunning(string questKey) => StagesFor(questKey)?.StateOf(questKey) == QuestState.Running;
    public bool IsQuestCompleted(string questKey) => StagesFor(questKey)?.IsCompleted(questKey) ?? false;
    public bool IsQuestStopped(string questKey) => StagesFor(questKey)?.StateOf(questKey) is not (QuestState.Running or QuestState.Completed or QuestState.Stopping);
    public bool IsQuestStopping(string questKey) => StagesFor(questKey)?.StateOf(questKey) == QuestState.Stopping;
    public int GetQuestStage(string questKey) => StagesFor(questKey)?.StageOf(questKey) ?? 0;
    public bool IsQuestStageDone(string questKey, int stage) => StagesFor(questKey)?.StageDone(questKey, stage) ?? false;
    public IReadOnlyList<string> GetQuestVariableNames(string questKey)
    {
        _ = StagesFor(questKey);
        return QuestScriptVariables.Names(_session()?.Host, questKey);
    }
    public double? GetQuestVariable(string questKey, string name)
    {
        _ = StagesFor(questKey);
        return QuestScriptVariables.ValueFor(_session()?.Host, questKey, name);
    }
    public bool StartQuest(string questKey)
    {
        var owner = _session();
        if (owner is null || string.IsNullOrWhiteSpace(questKey) || !owner.QuestStages.CanScriptStart(questKey)) return false;
        if (owner.Quests.Started.Contains(questKey)) return owner.QuestStages.Apply(questKey, QuestNative.Start);
        return owner.StartQuest(questKey).Applied;
    }
    public bool ApplyQuestStart(string questKey) =>
        StagesFor(questKey)?.CanScriptStart(questKey) != false && Apply(questKey, QuestNative.Start);
    public bool StopQuest(string questKey) => Apply(questKey, QuestNative.Stop);
    public bool CompleteQuest(string questKey) => Apply(questKey, QuestNative.CompleteQuest);
    public bool SetQuestStage(string questKey, int stage) =>
        StagesFor(questKey)?.CanScriptSetStage(questKey) != false && Apply(questKey, QuestNative.SetStage, stage);

    public bool SetObjectiveDisplayed(string questKey, int objectiveIndex, bool displayed, bool force = false)
    {
        var state = StagesFor(questKey);
        if (state is null || string.IsNullOrWhiteSpace(questKey) || objectiveIndex < 0) return false;
        if (!state.IsRunningOrStopping(questKey) && !force) return false;
        state.SetObjectiveDisplayed(questKey, objectiveIndex, displayed, force);
        return true;
    }

    public bool SetObjectiveCompleted(string questKey, int objectiveIndex, bool completed)
    {
        var state = StagesFor(questKey);
        if (state is null || string.IsNullOrWhiteSpace(questKey) || objectiveIndex < 0) return false;
        var questState = state.StateOf(questKey);
        if (questState is not (QuestState.Running or QuestState.Completed or QuestState.Stopping)) return false;
        state.SetObjectiveCompleted(questKey, objectiveIndex, completed);
        return true;
    }

    public bool IsQuestActive(string questKey) => StagesFor(questKey)?.IsActive(questKey) ?? false;
    public bool SetQuestActive(string questKey, bool active) =>
        !string.IsNullOrWhiteSpace(questKey) && (StagesFor(questKey)?.Apply(questKey, QuestNative.SetActive, 0, active) ?? false);
    public bool ResetQuest(string questKey) => Apply(questKey, QuestNative.Reset);
    public bool IsObjectiveDisplayed(string questKey, int objectiveIndex) => StagesFor(questKey)?.IsObjectiveDisplayed(questKey, objectiveIndex) ?? false;
    public bool IsObjectiveCompleted(string questKey, int objectiveIndex) => StagesFor(questKey)?.IsObjectiveCompleted(questKey, objectiveIndex) ?? false;
    public bool IsObjectiveFailed(string questKey, int objectiveIndex) => StagesFor(questKey)?.IsObjectiveFailed(questKey, objectiveIndex) ?? false;

    public bool SetObjectiveFailed(string questKey, int objectiveIndex, bool failed)
    {
        var state = StagesFor(questKey);
        if (state is null || string.IsNullOrWhiteSpace(questKey) || objectiveIndex < 0) return false;
        if (!state.IsRunningOrStopping(questKey)) return false;
        state.SetObjectiveFailed(questKey, objectiveIndex, failed);
        return true;
    }

    public bool CompleteAllObjectives(string questKey)
    {
        var state = StagesFor(questKey);
        if (state is null || string.IsNullOrWhiteSpace(questKey)) return false;
        var questState = state.StateOf(questKey);
        if (questState is not (QuestState.Running or QuestState.Completed or QuestState.Stopping)) return false;
        state.CompleteAllObjectives(questKey);
        return true;
    }

    public bool FailAllObjectives(string questKey)
    {
        var state = StagesFor(questKey);
        if (state is null || string.IsNullOrWhiteSpace(questKey)) return false;
        if (!state.IsRunningOrStopping(questKey)) return false;
        state.FailAllObjectives(questKey);
        return true;
    }

    public string? ResolveAlias(string questKey, string aliasName)
    {
        if (string.IsNullOrWhiteSpace(questKey) || !int.TryParse(aliasName, out var id)) return null;
        _ = StagesFor(questKey);
        return _aliases()?.Resolve(questKey, id);
    }

    public bool ForceAliasToReference(string questKey, string aliasName, string refKey)
    {
        var owner = _aliases();
        if (owner is null || string.IsNullOrWhiteSpace(questKey) || string.IsNullOrWhiteSpace(refKey) || !int.TryParse(aliasName, out var id)) return false;
        _ = StagesFor(questKey);
        owner.ForceRefTo(questKey, id, refKey);
        return true;
    }

    public bool ClearAlias(string questKey, string aliasName)
    {
        var owner = _aliases();
        if (owner is null || string.IsNullOrWhiteSpace(questKey) || !int.TryParse(aliasName, out var id)) return false;
        _ = StagesFor(questKey);
        owner.Clear(questKey, id);
        return true;
    }

    public bool StartScene(string sceneKey) => !string.IsNullOrWhiteSpace(sceneKey) && _scenes()?.Start(sceneKey).Outcome == SceneStartOutcome.Started;
    public bool StopScene(string sceneKey) => !string.IsNullOrWhiteSpace(sceneKey) && (_scenes()?.Stop(sceneKey) ?? false);
    public bool IsScenePlaying(string sceneKey) => !string.IsNullOrWhiteSpace(sceneKey) && (_scenes()?.IsPlaying(sceneKey) ?? false);
    public string? OwningQuestOfScene(string sceneKey) => !string.IsNullOrWhiteSpace(sceneKey) ? _scenes()?.QuestOf(sceneKey) : null;
    public QuestStageStatus GetQuestStatus(string questKey) => new(questKey, GetQuestStage(questKey), IsQuestRunning(questKey), IsQuestCompleted(questKey), false);

    private bool Apply(string questKey, QuestNative native, int stage = 0) =>
        !string.IsNullOrWhiteSpace(questKey) && (StagesFor(questKey)?.Apply(questKey, native, stage) ?? false);

    public void ShowBarterMenu(string actorRefKey) => Dialogue.ShowBarter(actorRefKey);
    public void OpenActorInventory(string actorRefKey, bool force) => Dialogue.OpenInventory(actorRefKey, force);
    public bool IsInDialogueWithPlayer(string refKey) => Dialogue.IsInDialogueWithPlayer(refKey);
    public void StartDialogueCamera(string? targetRefKey) => Dialogue.StartDialogueCamera(targetRefKey);
    public void StopDialogueCamera() => Dialogue.StopDialogueCamera();
    public bool IsActorInScene(string actorRefKey) => SceneOwner.SceneOf(actorRefKey) is not null;
    public void PauseScene(string sceneKey, bool paused) => SceneOwner.Pause(sceneKey, paused);
    public bool QuestHasObjective(string questKey, int objectiveIndex) =>
        OpenCommonwealth.Services.Papyrus.Natives.QuestRecordNatives.ReadHasObjective(Records, questKey, objectiveIndex);
    public string? OwningQuestOfTopicInfo(string infoKey) =>
        (_session() ?? throw new InvalidOperationException("the game session is not bound")).OwningQuestOfInfo(infoKey);
    public string? DialogueTargetOf(string actorRefKey) => Dialogue.DialogueTargetOf(actorRefKey);
    public string? CurrentSceneOf(string refKey) => SceneOwner.SceneOf(refKey);
    public bool TryGetPackageOwningQuest(string packageKey, out string? quest) => Records.TryOwningQuest(packageKey, out quest);
    public EngineRefHandle ResolveAliasReference(string refKey) =>
        AliasReferenceHost.ResolveReference(refKey) is { } reference
            ? OpenCommonwealth.Services.Papyrus.Natives.NativeReferenceKeys.Handle(reference)
            : EngineRefHandle.Empty;
    public bool TryGetAliasLocation(string questKey, int aliasId, out string? location) =>
        AliasResolver.TryForced(questKey, aliasId, out location) || AliasLocations.TryLocationOfAlias(questKey, aliasId, out location);
    public IReadOnlyList<string> GetAliasCollectionMembers(string questKey, int aliasId) => AliasResolver.Members(questKey, aliasId);
    public bool AddAliasCollectionMember(string questKey, int aliasId, string refKey) => AliasResolver.AddMember(questKey, aliasId, refKey);
    public bool RemoveAliasCollectionMember(string questKey, int aliasId, string refKey) => AliasResolver.RemoveMember(questKey, aliasId, refKey);
    public void ClearAliasCollection(string questKey, int aliasId) => AliasResolver.ClearMembers(questKey, aliasId);

    public void SpeakTopic(string speakerRefKey, string topicKey, bool inPlayersHead)
    {
        var context = inPlayersHead ? $"ObjectReference.Say (in player head) topic {topicKey}" : $"ObjectReference.Say topic {topicKey}";
        var result = SceneWorldHost.Speak(context, topicKey, speakerRefKey, inPlayersHead);
        _session()?.SceneLog?.Invoke($"ObjectReference.Say {speakerRefKey} topic={topicKey} inHead={inPlayersHead} {result.Status} seconds={result.Seconds:F2} {result.Detail}");
    }

    public void SpeakCustom(string speakerRefKey, string keywordKey, bool inPlayersHead)
    {
        var context = inPlayersHead ? $"ObjectReference.SayCustom (in player head) keyword {keywordKey}" : $"ObjectReference.SayCustom keyword {keywordKey}";
        var result = SceneWorldHost.SpeakCustom(context, keywordKey, speakerRefKey, inPlayersHead);
        _session()?.SceneLog?.Invoke($"ObjectReference.SayCustom {speakerRefKey} keyword={keywordKey} inHead={inPlayersHead} {result.Status} seconds={result.Seconds:F2} {result.Detail}");
    }

    private ISceneWorld SceneWorldHost =>
        _session()?.SceneWorld ?? throw new InvalidOperationException("the scene world is not bound");

    private OpenCommonwealth.Services.Papyrus.Natives.IDialogueNativeHost Dialogue =>
        _session()?.DialogueHost ?? throw new InvalidOperationException("the dialogue host is not bound");

    private OpenCommonwealth.Services.Papyrus.Natives.IQuestRecordSource Records =>
        _session()?.QuestRecords ?? throw new InvalidOperationException("the quest records are not bound");

    private OpenCommonwealth.Services.Papyrus.Natives.IAliasReferenceHost AliasReferenceHost =>
        _session()?.AliasReferenceHost ?? throw new InvalidOperationException("the alias reference host is not bound");

    private OpenCommonwealth.Services.Papyrus.Natives.IAliasLocationSource AliasLocations =>
        _session()?.AliasLocations ?? throw new InvalidOperationException("the alias location source is not bound");

    private QuestAliasResolver AliasResolver =>
        _aliases() ?? throw new InvalidOperationException("the quest alias resolver is not bound");

    private SceneRuntime SceneOwner => _scenes() ?? throw new InvalidOperationException("the scene runtime is not created");
}
