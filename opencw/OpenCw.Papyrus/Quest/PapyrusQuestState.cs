namespace OpenCommonwealth.Services.Papyrus.Quest
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class QuestStateMachine : IQuestStateTarget
{
    public const string LifecycleKey = QuestStateKeys.Lifecycle;
    public const string SetActiveKey = QuestStateKeys.SetActive;

    private static readonly IReadOnlyDictionary<int, QuestObjectiveState> EmptyObjectives =
        new Dictionary<int, QuestObjectiveState>();

    private readonly EvidenceGate _gate;
    private readonly Dictionary<string, QuestState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _stages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<int>> _done = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<int, QuestObjectiveState>> _objectives = new(StringComparer.Ordinal);
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<QuestStartupFragment>> _fragments = new(StringComparer.Ordinal);
    private readonly List<QueuedFragment> _queued = new();

    private IReadOnlySet<string> _owners = new HashSet<string>(StringComparer.Ordinal);

    public QuestStateMachine(EvidenceGate gate) => _gate = gate;

    public int StageChanges { get; private set; }

    public int QueuedFragments => _queued.Count;

    public Func<string, int, int?>? LogEntrySelector { get; set; }

    public event Action<string>? QuestReset;

    public event Action<string>? QuestStarted;

    public event Action<string>? QuestCompleted;

    public event Action<QuestObjectiveChange>? ObjectiveChanged;

    public event Action? StateRestored;

    public bool IsKnown(string quest) => _owners.Contains(quest) || _stages.ContainsKey(quest);

    public bool IsOwner(string quest) => _owners.Contains(quest);

    public QuestState StateOf(string quest) =>
        _states.TryGetValue(quest, out var state) ? state : QuestState.NotStarted;

    public bool IsActive(string quest) => _active.Contains(quest);

    public int StageOf(string quest) => _stages.TryGetValue(quest, out var stage) ? stage : 0;

    public bool StageDone(string quest, int stage) => _done.TryGetValue(quest, out var set) && set.Contains(stage);

    public bool IsObjectiveDisplayed(string quest, int objective) =>
        _objectives.TryGetValue(quest, out var map) && map.TryGetValue(objective, out var state) && state.Displayed;

    public bool IsObjectiveCompleted(string quest, int objective) =>
        _objectives.TryGetValue(quest, out var map) && map.TryGetValue(objective, out var state) && state.Completed;

    public bool IsObjectiveFailed(string quest, int objective) =>
        _objectives.TryGetValue(quest, out var map) && map.TryGetValue(objective, out var state) && state.Failed;

    public IReadOnlyDictionary<int, QuestObjectiveState> ObjectivesOf(string quest) =>
        _objectives.TryGetValue(quest, out var map) ? map : EmptyObjectives;

    public IReadOnlyList<(string Quest, int Objective)> ActiveObjectives()
    {
        var active = new List<(string Quest, int Objective)>();
        foreach (var (quest, map) in _objectives.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (StateOf(quest) != QuestState.Running) continue;
            foreach (var (objective, state) in map.OrderBy(entry => entry.Key))
                if (state.Displayed && !state.Completed && !state.Failed)
                    active.Add((quest, objective));
        }
        return active;
    }

    public void SetObjectiveDisplayed(string quest, int objective, bool displayed = true, bool force = false) =>
        UpdateObjective(quest, objective, current => current with { Displayed = displayed }, force);

    public void SetObjectiveCompleted(string quest, int objective, bool completed = true) =>
        UpdateObjective(quest, objective, current => current with { Completed = completed, Failed = completed ? false : current.Failed });

    public void SetObjectiveFailed(string quest, int objective, bool failed = true) =>
        UpdateObjective(quest, objective, current => current with { Failed = failed, Completed = failed ? false : current.Completed });

    private void UpdateObjective(string quest, int objective, Func<QuestObjectiveState, QuestObjectiveState> transform, bool force = false)
    {
        _objectives.TryGetValue(quest, out var map);
        var current = map is not null && map.TryGetValue(objective, out var existing) ? existing : new QuestObjectiveState(false, false, false);
        var next = transform(current);
        if (!force && next == current) return;
        map ??= _objectives[quest] = new Dictionary<int, QuestObjectiveState>();
        map[objective] = next;
        StageChanges++;
        ObjectiveChanged?.Invoke(new QuestObjectiveChange(quest, objective, next.Displayed, next.Completed, next.Failed));
    }

    public void CompleteAllObjectives(string quest) => CloseOpenObjectives(quest, SetObjectiveCompleted);

    public void FailAllObjectives(string quest) => CloseOpenObjectives(quest, SetObjectiveFailed);

    private void CloseOpenObjectives(string quest, Action<string, int, bool> close)
    {
        if (!_objectives.TryGetValue(quest, out var map)) return;
        foreach (var (objective, state) in map.OrderBy(entry => entry.Key).ToArray())
            if (state.Displayed && !state.Completed && !state.Failed)
                close(quest, objective, true);
    }

    public void BindFragments(string quest, IReadOnlyList<QuestStartupFragment> fragments) => _fragments[quest] = fragments;

    public void UnbindFragments(string quest) => _fragments.Remove(quest);

    public void DropQueuedFragments(string quest) => _queued.RemoveAll(fragment => fragment.Quest == quest);

    public IReadOnlyDictionary<string, IReadOnlyList<QuestStartupFragment>> CaptureFragmentBindings() =>
        _fragments.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);

    public void RestoreFragmentBindings(IReadOnlyDictionary<string, IReadOnlyList<QuestStartupFragment>> bindings)
    {
        _fragments.Clear();
        foreach (var entry in bindings) _fragments.Add(entry.Key, entry.Value);
    }

    public IReadOnlyList<QueuedFragment> TakeQueuedFragments()
    {
        var taken = _queued.ToArray();
        _queued.Clear();
        return taken;
    }

    public void PrependQueuedFragments(IReadOnlyList<QueuedFragment> fragments, int startIndex)
    {
        if (startIndex >= fragments.Count) return;
        if (_queued.Count == 0)
        {
            for (var i = startIndex; i < fragments.Count; i++) _queued.Add(fragments[i]);
            return;
        }
        var remaining = new List<QueuedFragment>(fragments.Count - startIndex + _queued.Count);
        for (var i = startIndex; i < fragments.Count; i++) remaining.Add(fragments[i]);
        remaining.AddRange(_queued);
        _queued.Clear();
        _queued.AddRange(remaining);
    }

    public void RestoreQueuedFragments(IReadOnlyList<QueuedFragment> fragments)
    {
        _queued.Clear();
        _queued.AddRange(fragments);
    }

    public void DropFirstQueued(int count) => _queued.RemoveRange(0, Math.Min(count, _queued.Count));

    public QuestStateSnapshot Capture() => new(_states.Keys.Concat(_stages.Keys).Concat(_done.Keys).Concat(_active).Concat(_objectives.Keys)
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
        .Select(quest => new QuestStateEntry(quest,
            _states.TryGetValue(quest, out var state) ? state : null,
            _stages.TryGetValue(quest, out var stage) ? stage : null,
            _done.TryGetValue(quest, out var done) ? done.Order().ToArray() : Array.Empty<int>(),
            _active.Contains(quest),
            _objectives.TryGetValue(quest, out var objectives)
                ? objectives.OrderBy(pair => pair.Key).Select(pair => new QuestObjectiveEntry(pair.Key, pair.Value.Displayed, pair.Value.Completed, pair.Value.Failed)).ToArray()
                : null))
        .ToArray(), _queued.Count == 0 ? null : _queued.ToArray());

    public int Restore(QuestStateSnapshot snapshot)
    {
        snapshot.Validate();
        var kept = _owners.Count == 0 ? snapshot.Quests : snapshot.Quests.Where(entry => _owners.Contains(entry.Quest)).ToArray();
        _states.Clear();
        _stages.Clear();
        _done.Clear();
        _objectives.Clear();
        _active.Clear();
        _queued.Clear();
        foreach (var entry in kept)
        {
            if (entry.Active) _active.Add(entry.Quest);
            if (entry.State is { } state) _states[entry.Quest] = state;
            if (entry.Stage is { } stage) _stages[entry.Quest] = stage;
            if (entry.Done.Count != 0) _done[entry.Quest] = entry.Done.ToHashSet();
            if (entry.Objectives is { Count: > 0 })
                _objectives[entry.Quest] = entry.Objectives.ToDictionary(item => item.Id, item => new QuestObjectiveState(item.Displayed, item.Completed, item.Failed));
        }
        foreach (var queued in snapshot.QueuedOrEmpty)
            if (kept.Any(entry => entry.Quest == queued.Quest)) _queued.Add(queued);
        StageChanges++;
        StateRestored?.Invoke();
        return snapshot.Quests.Count - kept.Count;
    }

    public NativeReport Bind(IScriptHost host, IEnumerable<string> quests)
    {
        var owners = quests.ToHashSet(StringComparer.Ordinal);
        _owners = owners;
        return QuestStateNativeBinder.Bind(this, _gate, host, owners);
    }

    public bool StartWithStage(string quest, int stage)
    {
        var hadState = _states.TryGetValue(quest, out var previous);
        if (!Apply(quest, QuestNative.Start)) return false;
        try { return Apply(quest, QuestNative.SetStage, stage); }
        catch
        {
            if (hadState) _states[quest] = previous;
            else _states.Remove(quest);
            throw;
        }
    }

    public bool Apply(string quest, QuestNative native, int stage = 0, bool active = true)
    {
        if (native == QuestNative.SetActive)
        {
            if (!_gate.Gate(SetActiveKey).Allowed) return false;
            if (active) _active.Add(quest);
            else _active.Remove(quest);
            return true;
        }
        if (native == QuestNative.SetStage)
        {
            if (!_gate.Gate(QuestRuntime.FragmentTimingKey).Allowed) return false;
            var first = !_done.TryGetValue(quest, out var done) || !done.Contains(stage);
            var chosen = first && _fragments.TryGetValue(quest, out var fragments) && fragments.Any(entry => entry.Stage == stage)
                ? ChooseLogEntry(quest, stage) : null;
            _stages[quest] = stage;
            if (done is null) _done[quest] = done = new HashSet<int>();
            if (done.Add(stage) && _fragments.TryGetValue(quest, out var bound))
            {
                foreach (var fragment in bound.Where(entry => entry.Stage == stage && (chosen is null || entry.StageIndex == chosen)).OrderBy(entry => entry.StageIndex))
                    _queued.Add(new QueuedFragment(quest, stage, fragment.StageIndex, fragment.Script, fragment.Function));
            }
            StageChanges++;
            return true;
        }

        if (!_gate.Gate(LifecycleKey).Allowed) return false;
        var current = StateOf(quest);
        var next = native switch
        {
            QuestNative.Start when current is QuestState.NotStarted or QuestState.Stopped => QuestState.Running,
            QuestNative.Stop when current == QuestState.Running => QuestState.Stopped,
            QuestNative.Reset => QuestState.NotStarted,
            QuestNative.CompleteQuest when current == QuestState.Running => QuestState.Completed,
            _ => (QuestState?)null,
        };
        if (next is null)
        {
            if (native == QuestNative.Start && current == QuestState.Running) QuestStarted?.Invoke(quest);
            return false;
        }

        _states[quest] = next.Value;
        if (native == QuestNative.Start && next == QuestState.Running) QuestStarted?.Invoke(quest);
        if (native == QuestNative.CompleteQuest && next == QuestState.Completed) QuestCompleted?.Invoke(quest);
        if (native == QuestNative.Stop) _queued.RemoveAll(fragment => fragment.Quest == quest);
        if (native == QuestNative.Reset)
        {
            _stages.Remove(quest);
            _done.Remove(quest);
            _objectives.Remove(quest);
            _queued.RemoveAll(fragment => fragment.Quest == quest);
            StageChanges++;
            QuestReset?.Invoke(quest);
        }
        return true;
    }

    private int? ChooseLogEntry(string quest, int stage)
    {
        if (LogEntrySelector is null) return null;
        try
        {
            return LogEntrySelector(quest, stage);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidOperationException($"Unable to select a log entry for quest {quest} stage {stage}.", ex);
        }
    }
}
}
