using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Session;

public sealed class LiveQuestSceneService(
    Func<GameSession?> session,
    Func<SceneRuntime?> scenes,
    Func<QuestAliasResolver?> aliases) : IQuestSceneService
{
    private QuestStateMachine? Stages => session()?.QuestStages;

    public bool IsQuestKnown(string questKey) => Stages?.IsOwner(questKey) ?? false;
    public bool IsQuestRunning(string questKey) => Stages?.StateOf(questKey) == QuestState.Running;
    public bool IsQuestCompleted(string questKey) => Stages?.StateOf(questKey) == QuestState.Completed;
    public int GetQuestStage(string questKey) => Stages?.StageOf(questKey) ?? 0;
    public bool IsQuestStageDone(string questKey, int stage) => Stages?.StageDone(questKey, stage) ?? false;
    public IReadOnlyList<string> GetQuestVariableNames(string questKey) => QuestScriptVariables.Names(session()?.Host, questKey);
    public double? GetQuestVariable(string questKey, string name) => QuestScriptVariables.ValueFor(session()?.Host, questKey, name);
    public bool StartQuest(string questKey)
    {
        var owner = session();
        if (owner is null || string.IsNullOrWhiteSpace(questKey)) return false;
        if (owner.Quests.Started.Contains(questKey)) return owner.QuestStages.Apply(questKey, QuestNative.Start);
        return owner.StartQuest(questKey).Applied;
    }
    public bool ApplyQuestStart(string questKey) => Apply(questKey, QuestNative.Start);
    public bool StopQuest(string questKey) => Apply(questKey, QuestNative.Stop);
    public bool CompleteQuest(string questKey) => Apply(questKey, QuestNative.CompleteQuest);
    public bool SetQuestStage(string questKey, int stage) => Apply(questKey, QuestNative.SetStage, stage);

    public bool SetObjectiveDisplayed(string questKey, int objectiveIndex, bool displayed, bool force = false)
    {
        var state = Stages;
        if (state is null || string.IsNullOrWhiteSpace(questKey)) return false;
        state.SetObjectiveDisplayed(questKey, objectiveIndex, displayed, force);
        return true;
    }

    public bool SetObjectiveCompleted(string questKey, int objectiveIndex, bool completed)
    {
        var state = Stages;
        if (state is null || string.IsNullOrWhiteSpace(questKey)) return false;
        state.SetObjectiveCompleted(questKey, objectiveIndex, completed);
        return true;
    }

    public bool IsQuestActive(string questKey) => Stages?.IsActive(questKey) ?? false;
    public bool SetQuestActive(string questKey, bool active) =>
        !string.IsNullOrWhiteSpace(questKey) && (Stages?.Apply(questKey, QuestNative.SetActive, 0, active) ?? false);
    public bool ResetQuest(string questKey) => Apply(questKey, QuestNative.Reset);
    public bool IsObjectiveDisplayed(string questKey, int objectiveIndex) => Stages?.IsObjectiveDisplayed(questKey, objectiveIndex) ?? false;
    public bool IsObjectiveCompleted(string questKey, int objectiveIndex) => Stages?.IsObjectiveCompleted(questKey, objectiveIndex) ?? false;
    public bool IsObjectiveFailed(string questKey, int objectiveIndex) => Stages?.IsObjectiveFailed(questKey, objectiveIndex) ?? false;

    public bool SetObjectiveFailed(string questKey, int objectiveIndex, bool failed)
    {
        var state = Stages;
        if (state is null || string.IsNullOrWhiteSpace(questKey)) return false;
        state.SetObjectiveFailed(questKey, objectiveIndex, failed);
        return true;
    }

    public bool CompleteAllObjectives(string questKey)
    {
        var state = Stages;
        if (state is null || string.IsNullOrWhiteSpace(questKey)) return false;
        state.CompleteAllObjectives(questKey);
        return true;
    }

    public bool FailAllObjectives(string questKey)
    {
        var state = Stages;
        if (state is null || string.IsNullOrWhiteSpace(questKey)) return false;
        state.FailAllObjectives(questKey);
        return true;
    }

    public string? ResolveAlias(string questKey, string aliasName) =>
        !string.IsNullOrWhiteSpace(questKey) && int.TryParse(aliasName, out var id) ? aliases()?.Resolve(questKey, id) : null;

    public bool ForceAliasToReference(string questKey, string aliasName, string refKey)
    {
        var owner = aliases();
        if (owner is null || string.IsNullOrWhiteSpace(questKey) || string.IsNullOrWhiteSpace(refKey) || !int.TryParse(aliasName, out var id)) return false;
        owner.ForceRefTo(questKey, id, refKey);
        return true;
    }

    public bool ClearAlias(string questKey, string aliasName)
    {
        var owner = aliases();
        if (owner is null || string.IsNullOrWhiteSpace(questKey) || !int.TryParse(aliasName, out var id)) return false;
        owner.Clear(questKey, id);
        return true;
    }

    public bool StartScene(string sceneKey) => !string.IsNullOrWhiteSpace(sceneKey) && scenes()?.Start(sceneKey).Outcome == SceneStartOutcome.Started;
    public bool StopScene(string sceneKey) => !string.IsNullOrWhiteSpace(sceneKey) && (scenes()?.Stop(sceneKey) ?? false);
    public bool IsScenePlaying(string sceneKey) => !string.IsNullOrWhiteSpace(sceneKey) && (scenes()?.IsPlaying(sceneKey) ?? false);
    public string? OwningQuestOfScene(string sceneKey) => !string.IsNullOrWhiteSpace(sceneKey) ? scenes()?.QuestOf(sceneKey) : null;
    public QuestStageStatus GetQuestStatus(string questKey) => new(questKey, GetQuestStage(questKey), IsQuestRunning(questKey), IsQuestCompleted(questKey), false);

    private bool Apply(string questKey, QuestNative native, int stage = 0) =>
        !string.IsNullOrWhiteSpace(questKey) && (Stages?.Apply(questKey, native, stage) ?? false);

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
        (session() ?? throw new InvalidOperationException("the game session is not bound")).OwningQuestOfInfo(infoKey);
    public string? DialogueTargetOf(string actorRefKey) => Dialogue.DialogueTargetOf(actorRefKey);
    public string? CurrentSceneOf(string refKey) => SceneOwner.SceneOf(refKey);
    public bool TryGetPackageOwningQuest(string packageKey, out string? quest) => Records.TryOwningQuest(packageKey, out quest);
    public EngineRefHandle ResolveAliasReference(string refKey) =>
        AliasReferenceHost.ResolveReference(refKey) is { } reference
            ? OpenCommonwealth.Services.Papyrus.Natives.NativeReferenceKeys.Handle(reference)
            : EngineRefHandle.Empty;
    public bool TryGetAliasLocation(string questKey, int aliasId, out string? location) =>
        AliasLocations.TryLocationOfAlias(questKey, aliasId, out location);
    public IReadOnlyList<string> GetAliasCollectionMembers(string questKey, int aliasId) => AliasResolver.Members(questKey, aliasId);
    public bool AddAliasCollectionMember(string questKey, int aliasId, string refKey) => AliasResolver.AddMember(questKey, aliasId, refKey);
    public bool RemoveAliasCollectionMember(string questKey, int aliasId, string refKey) => AliasResolver.RemoveMember(questKey, aliasId, refKey);
    public void ClearAliasCollection(string questKey, int aliasId) => AliasResolver.ClearMembers(questKey, aliasId);

    public void SpeakTopic(string speakerRefKey, string topicKey, bool inPlayersHead)
    {
        var context = inPlayersHead ? $"ObjectReference.Say (in player head) topic {topicKey}" : $"ObjectReference.Say topic {topicKey}";
        var result = SceneWorldHost.Speak(context, topicKey, speakerRefKey, inPlayersHead);
        session()?.SceneLog?.Invoke($"ObjectReference.Say {speakerRefKey} topic={topicKey} inHead={inPlayersHead} {result.Status} seconds={result.Seconds:F2} {result.Detail}");
    }

    public void SpeakCustom(string speakerRefKey, string keywordKey, bool inPlayersHead)
    {
        var context = inPlayersHead ? $"ObjectReference.SayCustom (in player head) keyword {keywordKey}" : $"ObjectReference.SayCustom keyword {keywordKey}";
        var result = SceneWorldHost.SpeakCustom(context, keywordKey, speakerRefKey, inPlayersHead);
        session()?.SceneLog?.Invoke($"ObjectReference.SayCustom {speakerRefKey} keyword={keywordKey} inHead={inPlayersHead} {result.Status} seconds={result.Seconds:F2} {result.Detail}");
    }

    private ISceneWorld SceneWorldHost =>
        session()?.SceneWorld ?? throw new InvalidOperationException("the scene world is not bound");

    private OpenCommonwealth.Services.Papyrus.Natives.IDialogueNativeHost Dialogue =>
        session()?.DialogueHost ?? throw new InvalidOperationException("the dialogue host is not bound");

    private OpenCommonwealth.Services.Papyrus.Natives.IQuestRecordSource Records =>
        session()?.QuestRecords ?? throw new InvalidOperationException("the quest records are not bound");

    private OpenCommonwealth.Services.Papyrus.Natives.IAliasReferenceHost AliasReferenceHost =>
        session()?.AliasReferenceHost ?? throw new InvalidOperationException("the alias reference host is not bound");

    private OpenCommonwealth.Services.Papyrus.Natives.IAliasLocationSource AliasLocations =>
        session()?.AliasLocations ?? throw new InvalidOperationException("the alias location source is not bound");

    private QuestAliasResolver AliasResolver =>
        aliases() ?? throw new InvalidOperationException("the quest alias resolver is not bound");

    private SceneRuntime SceneOwner => scenes() ?? throw new InvalidOperationException("the scene runtime is not created");
}
