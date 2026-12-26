using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public sealed class QuestSceneService : IQuestSceneService
{
    private sealed class QuestState
    {
        public int Stage;
        public bool Running;
        public bool Completed;
        public bool AwaitingStop;
        public readonly HashSet<int> DoneStages = new();
        public readonly HashSet<int> Displayed = new();
        public readonly HashSet<int> CompletedObjectives = new();
        public readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, QuestState> _quests = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _scenes = new(StringComparer.OrdinalIgnoreCase);

    public bool IsQuestRunning(string questKey) => Find(questKey)?.Running ?? false;

    public bool IsQuestCompleted(string questKey) => Find(questKey)?.Completed ?? false;

    public bool IsQuestStopped(string questKey) => Find(questKey) is not { } quest || (!quest.Running && !quest.AwaitingStop);

    public int GetQuestStage(string questKey) => Find(questKey)?.Stage ?? 0;

    public bool IsQuestStageDone(string questKey, int stage) => Find(questKey)?.DoneStages.Contains(stage) ?? false;

    public bool StartQuest(string questKey)
    {
        var quest = Get(questKey);
        if (quest is null || quest.Completed) return false;
        quest.Running = true;
        return true;
    }

    public bool StopQuest(string questKey)
    {
        var quest = Find(questKey);
        if (quest is null || (!quest.Running && !quest.AwaitingStop)) return false;
        quest.Running = false;
        quest.AwaitingStop = false;
        return true;
    }

    public bool CompleteQuest(string questKey)
    {
        var quest = Get(questKey);
        if (quest is null || quest.Completed) return false;
        quest.Completed = true;
        quest.AwaitingStop = quest.Running;
        quest.Running = false;
        return true;
    }

    public bool SetQuestStage(string questKey, int stage)
    {
        var quest = Find(questKey);
        if (quest is null || !quest.Running || stage < 0) return false;
        quest.Stage = stage;
        quest.DoneStages.Add(stage);
        return true;
    }

    public bool SetObjectiveDisplayed(string questKey, int objectiveIndex, bool displayed, bool force = false)
    {
        var quest = Find(questKey);
        if (quest is null || objectiveIndex < 0 || (!quest.Running && !force)) return false;
        if (displayed) quest.Displayed.Add(objectiveIndex);
        else quest.Displayed.Remove(objectiveIndex);
        return true;
    }

    public bool SetObjectiveCompleted(string questKey, int objectiveIndex, bool completed)
    {
        var quest = Find(questKey);
        if (quest is null || !quest.Displayed.Contains(objectiveIndex)) return false;
        if (completed) quest.CompletedObjectives.Add(objectiveIndex);
        else quest.CompletedObjectives.Remove(objectiveIndex);
        return true;
    }

    public bool ForceAliasToReference(string questKey, string aliasName, string refKey)
    {
        if (string.IsNullOrWhiteSpace(aliasName) || string.IsNullOrWhiteSpace(refKey)) return false;
        var quest = Get(questKey);
        if (quest is null) return false;
        quest.Aliases[aliasName] = refKey;
        return true;
    }

    public bool ClearAlias(string questKey, string aliasName) =>
        !string.IsNullOrWhiteSpace(aliasName) && (Find(questKey)?.Aliases.Remove(aliasName) ?? false);

    public string? ResolveAlias(string questKey, string aliasName) =>
        !string.IsNullOrWhiteSpace(aliasName) && Find(questKey)?.Aliases.TryGetValue(aliasName, out var reference) == true ? reference : null;

    public bool StartScene(string sceneKey) => !string.IsNullOrWhiteSpace(sceneKey) && _scenes.Add(sceneKey);

    public bool StopScene(string sceneKey) => !string.IsNullOrWhiteSpace(sceneKey) && _scenes.Remove(sceneKey);

    public bool IsScenePlaying(string sceneKey) => !string.IsNullOrWhiteSpace(sceneKey) && _scenes.Contains(sceneKey);

    public QuestStageStatus GetQuestStatus(string questKey)
    {
        var quest = Find(questKey);
        return new QuestStageStatus(questKey, quest?.Stage ?? 0, quest?.Running ?? false, quest?.Completed ?? false, false);
    }

    private QuestState? Find(string questKey) =>
        !string.IsNullOrWhiteSpace(questKey) && _quests.TryGetValue(questKey, out var quest) ? quest : null;

    private QuestState? Get(string questKey)
    {
        if (string.IsNullOrWhiteSpace(questKey)) return null;
        if (!_quests.TryGetValue(questKey, out var quest))
        {
            quest = new QuestState();
            _quests[questKey] = quest;
        }
        return quest;
    }
}
