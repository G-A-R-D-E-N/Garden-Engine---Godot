using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services;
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
    private bool _disposed;

    public QuestHudSubscription(HudRoot hud, GameSession session)
    {
        _hud = hud;
        _session = session;
        foreach (var entry in session.QuestStartup)
        {
            if (entry.StartGameEnabled)
                _startGameQuests.Add(entry.Quest);
        }
        _session.QuestStages.ObjectiveChanged += OnObjectiveChanged;
        _session.QuestStages.StateRestored += OnStateRestored;
        _session.QuestStages.QuestStarted += OnQuestStarted;
        _session.QuestStages.QuestCompleted += OnQuestCompleted;
        _session.QuestStages.QuestReset += OnQuestReset;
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

    private void OnStateRestored()
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        _objectiveDisplayedQuests.Clear();
        foreach (var entry in _session.QuestStages.Capture().Quests)
            if (entry.Objectives is { } objectives && objectives.Any(objective => objective.Displayed))
                _objectiveDisplayedQuests.Add(entry.Quest);
        RefreshActiveObjective();
    }

    private void OnQuestStarted(string quest)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        if (_session.StartingNewGame || _startGameQuests.Contains(quest)) return;
        if (QuestName(quest) is { Length: > 0 } name && HudQuestToastPolicy.ShouldToastStarted(name, false, false))
            _hud.Toasts.Post($"Started: {name}", ToastKind.Quest);
    }

    private void OnQuestCompleted(string quest)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        if (QuestName(quest) is { Length: > 0 } name
            && HudQuestToastPolicy.ShouldToastCompleted(name, _startGameQuests.Contains(quest), _objectiveDisplayedQuests.Contains(quest)))
            _hud.Toasts.Post($"Completed: {name}", ToastKind.Quest);
        RefreshActiveObjective();
    }

    private void OnQuestReset(string quest)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        _objectiveDisplayedQuests.Remove(quest);
        RefreshActiveObjective();
    }

    private void OnObjectiveChanged(QuestObjectiveChange change)
    {
        if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
        var text = ObjectiveText(change.Quest, change.Objective);
        if (change.Displayed && !change.Completed && !change.Failed)
        {
            _objectiveDisplayedQuests.Add(change.Quest);
            if (!string.IsNullOrEmpty(text))
            {
                _hud.State.SetObjective(text);
                _hud.Toasts.Post(text, ToastKind.Quest);
            }
            return;
        }
        if (change.Completed && !string.IsNullOrEmpty(text))
            _hud.Toasts.Post($"Completed: {text}", ToastKind.Quest);
        else if (change.Failed && !string.IsNullOrEmpty(text))
            _hud.Toasts.Post($"Failed: {text}", ToastKind.Quest);
        RefreshActiveObjective();
    }

    private void RefreshActiveObjective()
    {
        foreach (var (quest, objective) in _session.QuestStages.ActiveObjectives())
        {
            if (ObjectiveText(quest, objective) is { Length: > 0 } text)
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
            && name.Equals(GameLoader.Cp1252.GetString(bytes).TrimEnd('\0'), StringComparison.OrdinalIgnoreCase));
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.QuestStages.ObjectiveChanged -= OnObjectiveChanged;
        _session.QuestStages.StateRestored -= OnStateRestored;
        _session.QuestStages.QuestStarted -= OnQuestStarted;
        _session.QuestStages.QuestCompleted -= OnQuestCompleted;
        _session.QuestStages.QuestReset -= OnQuestReset;
        if (GodotObject.IsInstanceValid(_hud))
            _hud.State.SetObjective(null);
    }
}
