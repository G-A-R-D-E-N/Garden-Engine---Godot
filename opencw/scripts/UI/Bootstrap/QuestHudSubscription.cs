using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Protocol;
using OpenCommonwealth.Net.Session;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.TextTags;
using OpenCommonwealth.UI.Hud;

namespace OpenCommonwealth.UI.Bootstrap;

internal sealed class QuestHudSubscription : IDisposable
{
    private readonly HudRoot _hud;
    private readonly GameSession _session;
    private readonly HashSet<string> _startGameQuests = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _objectiveDisplayedQuests = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (bool HasObjectives, int QuestType)> _questFacts = new(StringComparer.OrdinalIgnoreCase);
    private ReplicatedQuestJournal? _replicatedJournal;
    private bool _disposed;

    public QuestHudSubscription(HudRoot hud, GameSession session)
    {
        _hud = hud;
        _session = session;
        if (NetSessionController.Active is { IsClient: true, ClientQuestJournal: { } journal })
        {
            _replicatedJournal = journal;
            journal.QuestUpdated += OnReplicatedQuestUpdated;
            journal.JournalChanged += OnReplicatedJournalChanged;
            RefreshFromReplicatedJournal();
            return;
        }
        foreach (var entry in session.QuestStartup)
        {
            if (entry.StartGameEnabled)
                _startGameQuests.Add(entry.Quest);
        }
        _session.QuestStages.ObjectiveChanged += OnObjectiveChanged;
        _session.QuestStages.StateRestored += OnStateRestored;
        _session.QuestStages.QuestStarted += OnQuestStarted;
        _session.QuestStages.QuestCompleted += OnQuestCompleted;
        _session.QuestStages.QuestFailed += OnQuestFailed;
        _session.QuestStages.QuestReset += OnQuestReset;
        _session.QuestStages.QuestAnnounced += OnQuestAnnounced;
        _session.QuestStages.ActiveChanged += OnActiveChanged;
        _session.StartupCompleted += OnStartupCompleted;
        try { RefreshActiveObjective(); }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static string? QuestName(string questKey)
    {
        return PlayRecordAccess.TryReadRecords(_ => UiRecordSources.Current()?.Records.Name(questKey) is { Length: > 0 } name ? name.Trim() : null, out var questName, ex => GD.PushWarning($"PlayerHudBinding.QuestName record read failed: {ex.Message}")) ? questName : null;
    }

    private (bool HasObjectives, int QuestType) QuestToastFacts(string questKey)
    {
        if (_questFacts.TryGetValue(questKey, out var cached)) return cached;
        var fallback = (HasObjectives: true, QuestType: HudQuestToastPolicy.UnknownQuestType);
        if (!PlayRecordAccess.TryReadRecords(records =>
        {
            if (!GameLoader.TryParseKey(questKey, out var key) || records.ReadQuestStructure(key) is not { } read)
                return ((bool HasObjectives, int QuestType)?)null;
            var hasObjectives = read.Structure.Objectives.Count > 0;
            IRecordReader reader = new RadicleRecordReader(records);
            var noneType = reader.SchemaValue("QUST", "QUST\\Type", "None");
            if (!HudQuestToastPolicy.TryParseQuestType(reader.Scalar(questKey, "QUST\\Type"), noneType, out var questType))
                return ((bool HasObjectives, int QuestType)?)null;
            return ((bool HasObjectives, int QuestType)?)(hasObjectives, questType);
        }, out var readFacts, ex => GD.PushWarning($"PlayerHudBinding.QuestToastFacts record read failed: {ex.Message}"))
            || readFacts is not { } resolved)
            return fallback;
        _questFacts[questKey] = resolved;
        return resolved;
    }

    private void OnStateRestored()
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        _objectiveDisplayedQuests.Clear();
        foreach (var entry in _session.QuestStages.Capture().Quests)
            if (entry.Objectives is { } objectives && objectives.Any(objective => objective.Displayed))
                _objectiveDisplayedQuests.Add(entry.Quest);
        RefreshActiveObjective();
    }

    private void OnStartupCompleted()
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        RefreshActiveObjective();
    }

    private void OnQuestStarted(string quest)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        RefreshActiveObjective();
    }

    private void OnQuestAnnounced(string quest)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud) || _session.StartingNewGame) return;
        if (QuestName(quest) is { Length: > 0 } name && HudQuestToastPolicy.ShouldToastStarted(name, false, false))
        {
            PostBanner("sQuestAddedText", "Started", name);
            NotificationAudio.Stinger(_hud, NotificationSounds.QuestNew);
        }
    }

    private void OnActiveChanged(string quest)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        RefreshActiveObjective();
    }

    private void OnQuestCompleted(string quest)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        if (QuestName(quest) is { Length: > 0 } name)
        {
            var (hasObjectives, questType) = QuestToastFacts(quest);
            if (HudQuestToastPolicy.ShouldToastCompleted(name, _startGameQuests.Contains(quest), _objectiveDisplayedQuests.Contains(quest), hasObjectives, questType))
            {
                PostBanner("sQuestCompletedText", "Completed", name);
                NotificationAudio.Stinger(_hud, NotificationSounds.Completed(questType));
            }
        }
        RefreshActiveObjective();
    }

    private void OnQuestFailed(string quest)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        if (_objectiveDisplayedQuests.Contains(quest) && QuestName(quest) is { Length: > 0 } name)
        {
            var (hasObjectives, questType) = QuestToastFacts(quest);
            if (HudQuestToastPolicy.ShouldToastCompleted(name, _startGameQuests.Contains(quest), true, hasObjectives, questType))
                PostBanner("sQuestFailed", "Failed", name);
        }
        RefreshActiveObjective();
    }

    private void PostBanner(string setting, string fallback, string name) =>
        _hud.Toasts.Post($"{GameText.Of(setting, fallback)}: {name}", ToastKind.Quest);

    private void OnQuestReset(string quest)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        _objectiveDisplayedQuests.Remove(quest);
        RefreshActiveObjective();
    }

    private void OnObjectiveChanged(QuestObjectiveChange change)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        if (_session.StartingNewGame || !_session.QuestStages.IsRunningOrStopping(change.Quest)) return;
        var text = ObjectiveText(change.Quest, change.Objective);
        if (change.Displayed && !change.Completed && !change.Failed)
        {
            if (_session.QuestStages.IsCompleted(change.Quest) || _session.QuestStages.IsFailed(change.Quest)) return;
            _objectiveDisplayedQuests.Add(change.Quest);
            if (!string.IsNullOrEmpty(text))
            {
                if (_session.QuestStages.IsActive(change.Quest)) _hud.State.SetObjective(text);
                _hud.Toasts.Post(text, ToastKind.Objective);
            }
            return;
        }
        if (change.Completed && !string.IsNullOrEmpty(text))
            _hud.Toasts.Post($"Completed: {text}", ToastKind.Objective);
        else if (change.Failed && !string.IsNullOrEmpty(text))
        {
            _hud.Toasts.Post($"Failed: {text}", ToastKind.Objective);
            NotificationAudio.Stinger(_hud, NotificationSounds.QuestUpdate);
        }
        RefreshActiveObjective();
    }

    private void RefreshActiveObjective()
    {
        foreach (var (quest, objective) in _session.QuestStages.ActiveObjectives())
        {
            if (_session.QuestStages.IsActive(quest) && ObjectiveText(quest, objective) is { Length: > 0 } text)
            {
                _hud.State.SetObjective(text);
                return;
            }
        }
        _hud.State.SetObjective(null);
    }

    private string? ObjectiveText(string quest, int objective)
    {
        var text = RadicleFormLookup.QuestObjectiveText(quest, objective);
        return text is null || !text.Contains('<')
            ? text
            : TagExpander.Expand(text, new QuestTextResolver(name => AliasName(quest, name), GlobalValue));
    }

    private string? AliasName(string quest, string name) => PlayRecordAccess.TryReadRecords(records =>
    {
        if (!GameLoader.TryParseKey(quest, out var key) || records.ReadQuestStructure(key) is not { } read
            || _session.Services?.QuestScenes is not { } live)
            return null;
        var alias = read.Structure.Aliases.FirstOrDefault(entry => entry.NameBytes is { } bytes
            && name.Equals(GameText.Decode(bytes).TrimEnd('\0'), StringComparison.OrdinalIgnoreCase));
        if (alias?.Id is not { } id) return null;
        var reader = new RadicleRecordReader(records);
        if (alias.Kind == Radicle.Interop.Native.QuestAliasKind.Location)
            return live.TryGetAliasLocation(quest, (int)id, out var location) && location is { Length: > 0 } ? reader.Name(location) : null;
        return live.ResolveAlias(quest, id.ToString(CultureInfo.InvariantCulture)) is { Length: > 0 } refKey
            ? new RadicleReferenceNames(reader).Name(refKey)
            : null;
    }, out var found, ex => GD.PushWarning($"[UI] quest alias name is unavailable: {ex.Message}")) ? found : null;

    internal static double? GlobalValue(string editorId) => PlayRecordAccess.TryReadRecords(records =>
    {
        if (records.FindEditorId(editorId, "GLOB") is not { } record) return (double?)null;
        var key = RecordKey.Format(records.Info(record).FormKey);
        return GlobalVariables.Current.Get(key) ?? RadicleFormLookup.GlobalValue(key);
    }, out var found, ex => GD.PushWarning($"[UI] quest global is unavailable: {ex.Message}")) ? found : null;

    private void OnReplicatedQuestUpdated(QuestStateDeltaMessage delta)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        string displayName = QuestName(delta.QuestKey) is { Length: > 0 } resolved ? resolved : delta.QuestKey;
        if (delta.IsCompleted)
        {
            PostBanner("sQuestCompletedText", "Completed", displayName);
            NotificationAudio.Stinger(_hud, NotificationSounds.QuestUpdate);
        }
        else if (delta.IsFailed)
        {
            PostBanner("sQuestFailed", "Failed", displayName);
        }
        else if (delta.ObjectiveCompleted)
        {
            var text = ObjectiveText(delta.QuestKey, delta.ObjectiveIndex);
            if (!string.IsNullOrEmpty(text))
                _hud.Toasts.Post($"Completed: {text}", ToastKind.Objective);
        }
        else if (delta.ObjectiveDisplayed)
        {
            var text = ObjectiveText(delta.QuestKey, delta.ObjectiveIndex);
            if (!string.IsNullOrEmpty(text))
            {
                _hud.State.SetObjective(text);
                _hud.Toasts.Post(text, ToastKind.Objective);
            }
        }
        else if (delta.IsRunning)
        {
            PostBanner("sQuestAddedText", "Updated", displayName);
        }
        RefreshFromReplicatedJournal();
    }

    private void OnReplicatedJournalChanged()
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        RefreshFromReplicatedJournal();
    }

    private void RefreshFromReplicatedJournal()
    {
        if (_replicatedJournal is null || !GodotObject.IsInstanceValid(_hud)) return;
        var active = _replicatedJournal.GetActiveQuests();
        for (int i = 0; i < active.Count; i++)
        {
            var entry = active[i];
            if (entry.ObjectiveDisplayed && !entry.ObjectiveCompleted)
            {
                var text = ObjectiveText(entry.QuestKey, entry.ObjectiveIndex);
                if (!string.IsNullOrEmpty(text))
                {
                    _hud.State.SetObjective(text);
                    return;
                }
            }
        }
        _hud.State.SetObjective(null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_replicatedJournal is not null)
        {
            _replicatedJournal.QuestUpdated -= OnReplicatedQuestUpdated;
            _replicatedJournal.JournalChanged -= OnReplicatedJournalChanged;
            _replicatedJournal = null;
            if (GodotObject.IsInstanceValid(_hud))
                _hud.State.SetObjective(null);
            return;
        }
        _session.QuestStages.ObjectiveChanged -= OnObjectiveChanged;
        _session.QuestStages.StateRestored -= OnStateRestored;
        _session.QuestStages.QuestStarted -= OnQuestStarted;
        _session.QuestStages.QuestCompleted -= OnQuestCompleted;
        _session.QuestStages.QuestFailed -= OnQuestFailed;
        _session.QuestStages.QuestReset -= OnQuestReset;
        _session.QuestStages.QuestAnnounced -= OnQuestAnnounced;
        _session.QuestStages.ActiveChanged -= OnActiveChanged;
        _session.StartupCompleted -= OnStartupCompleted;
        if (GodotObject.IsInstanceValid(_hud))
            _hud.State.SetObjective(null);
    }
}
