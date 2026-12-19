namespace OpenCommonwealth.Services.Papyrus.Quest
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class QuestStateMachine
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

    public Action<string>? BeforeQuestAccessed { get; set; }

    public event Action<string>? QuestReset;
    public event Action<string>? QuestRolledBack;

    public event Action<string>? QuestStarted;

    public event Action<string>? QuestBegan;

    public event Action<string>? QuestCompleted;

    public event Action<string>? QuestStopped;

    public event Action<string, int, int>? StageSet;

    public event Action<QuestObjectiveChange>? ObjectiveChanged;

    public event Action? StateRestored;

    public bool IsKnown(string quest) => _owners.Contains(quest) || _stages.ContainsKey(quest);

    public bool IsOwner(string quest) => _owners.Contains(quest);

    public QuestState StateOf(string quest) =>
        _states.TryGetValue(quest, out var state) ? state : QuestState.NotStarted;

    public bool IsActive(string quest) => _active.Contains(quest);

    public IReadOnlyList<string> RunningQuests() =>
        _states.Where(pair => pair.Value == QuestState.Running).Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray();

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
        var offset = Math.Max(0, startIndex);
        if (offset >= fragments.Count) return;
        if (_queued.Count == 0)
        {
            for (var i = offset; i < fragments.Count; i++) _queued.Add(fragments[i]);
            return;
        }
        var remaining = new List<QueuedFragment>(fragments.Count - offset + _queued.Count);
        for (var i = offset; i < fragments.Count; i++) remaining.Add(fragments[i]);
        remaining.AddRange(_queued);
        _queued.Clear();
        _queued.AddRange(remaining);
    }

    public void RestoreQueuedFragments(IReadOnlyList<QueuedFragment> fragments)
    {
        _queued.Clear();
        _queued.AddRange(fragments);
    }

    public void DropFirstQueued(int count)
    {
        if (count > 0) _queued.RemoveRange(0, Math.Min(count, _queued.Count));
    }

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
        var radicle = host as IGeneratedNativeHost;
        var services = new BoundQuests(this, owners);
        var bindings = new List<NativeBinding>();
        var bound = 0;
        var blocked = 0;

        foreach (var native in Enum.GetValues<QuestNative>().OrderBy(native => native.ToString(), StringComparer.Ordinal))
        {
            var key = native switch
            {
                QuestNative.SetActive => QuestStateKeys.SetActive,
                QuestNative.SetStage => QuestStateKeys.FragmentTiming,
                _ => QuestStateKeys.Lifecycle,
            };
            var allowed = _gate.Gate(key).Allowed;
            if (allowed && !_gate.Gate("owner.engine_identity").Allowed)
            {
                key = "owner.engine_identity";
                allowed = false;
            }
            if (!allowed || owners.Count == 0)
            {
                blocked++;
                bindings.Add(new NativeBinding(native, false, key,
                    allowed ? "no known quest owners were supplied"
                        : "the key does not allow it, so the native is not bound"));
                continue;
            }

            if (!Register(radicle, services, native.ToString()))
            {
                blocked++;
                bindings.Add(new NativeBinding(native, false, key, radicle is null
                    ? "the host cannot register generated natives"
                    : "the native already has an owner, so its registration was preserved"));
                continue;
            }
            if (native == QuestNative.SetStage) Register(radicle, services, "SetCurrentStageID");
            bound++;
            bindings.Add(new NativeBinding(native, true, key, "the key allows it"));
        }

        if (owners.Count != 0 && _gate.Gate(QuestStateKeys.Lifecycle).Allowed && _gate.Gate("owner.engine_identity").Allowed)
        {
            foreach (var name in StateNatives)
                Register(radicle, services, name);
            host.TryRegisterNative(new NativeId("Quest", "UpdateCurrentInstanceGlobal"), UpdateInstanceGlobal, NativeTargetKind.EngineObject);
        }
        return new NativeReport(bindings, bound, blocked);
    }

    // Invariant: objective text keeps no per-instance copy of a global, so there is nothing to write; unbound, the call ends the script.
    private static PapyrusValue UpdateInstanceGlobal(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        PapyrusValue.FromBool(arguments is [{ Reference: not null }]);

    private static readonly string[] StateNatives =
    [
        "GetCurrentStageID", "IsActive", "IsCompleted", "IsRunning", "IsStageDone", "IsStarting", "IsStopped", "IsStopping",
        "CompleteAllObjectives", "FailAllObjectives", "IsObjectiveDisplayed", "IsObjectiveCompleted", "IsObjectiveFailed",
        "SetObjectiveDisplayed", "SetObjectiveCompleted", "SetObjectiveFailed",
    ];

    private static bool Register(IGeneratedNativeHost? host, BoundQuests services, string name)
    {
        var native = new NativeId("Quest", name);
        if (host is null || !host.TryRegisterGeneratedNative(native, services, NativeTargetKind.EngineObject, "Quest")) return false;
        host.EnableGeneratedDispatch(services, [native], services);
        return true;
    }

    private sealed class BoundQuests
        : IEngineServices, IQuestSceneService, IGeneratedDispatchGuard
    {
        private readonly QuestStateMachine machine;
        private readonly IReadOnlySet<string> owners;

        public BoundQuests(QuestStateMachine machine, IReadOnlySet<string> owners)
        {
            this.machine = machine;
            this.owners = owners;
        }
        public IWorldQueryService WorldQuery => null!;
        public IWorldMutationService WorldMutation => null!;
        public IActorStateService ActorState => null!;
        public IActorPresentationService ActorPresentation => null!;
        public IFactionService Factions => null!;
        public IInputLayerService InputLayers => null!;
        public IInventoryService Inventory => null!;
        public IQuestSceneService QuestScenes => this;
        public IAudioVisualService AudioVisual => null!;
        public IUiMenuService UiMenus => null!;

        public bool TryGetService(EngineServiceSlot slot, out object? service)
        {
            service = slot == EngineServiceSlot.QuestScene ? this : null;
            return service is not null;
        }

        public bool Allows(NativeId native, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
        {
            var bare = receiver.Kind == PapyrusValueKind.Object && receiver.Reference is EngineObjectReference { Owner: null } unowned
                && owners.Contains(unowned.Identity);
            if (!bare && (receiver.Kind != PapyrusValueKind.Object || receiver.Reference is not EngineObjectReference reference
                || reference.Owner is not { Kind: PapyrusOwnerKind.Form } owner
                || string.IsNullOrWhiteSpace(owner.BaseFormKey) || reference.Identity != owner.Key
                || !owners.Contains(owner.BaseFormKey)))
                throw new InvalidOperationException("the native needs a resolved, known Quest form owner");

            var name = native.Function;
            var count = arguments.Count;
            var intFirst = count > 0 && arguments[0].Kind == PapyrusValueKind.Int;
            var boolSecond = count < 2 || arguments[1].Kind == PapyrusValueKind.Bool;
            var error = name switch
            {
                "Start" or "Stop" or "Reset" or "CompleteQuest" when count != 0 => $"Quest.{name} needs no arguments",
                "SetStage" or "SetCurrentStageID" when count != 1 || !intFirst || arguments[0].Integer is < int.MinValue or > int.MaxValue
                    => "Quest.SetStage needs one integer representable by the Garden stage model",
                "SetActive" when count != 1 || arguments[0].Kind != PapyrusValueKind.Bool => "Quest.SetActive needs one bool",
                "IsStageDone" when count != 1 || !intFirst => "Quest.IsStageDone has the wrong arguments",
                "GetCurrentStageID" or "IsActive" or "IsCompleted" or "IsRunning" or "IsStarting" or "IsStopped" or "IsStopping" when count != 0
                    => $"Quest.{name} has the wrong arguments",
                "CompleteAllObjectives" or "FailAllObjectives" when count != 0 => $"Quest.{name} takes no arguments",
                "IsObjectiveDisplayed" or "IsObjectiveCompleted" or "IsObjectiveFailed" when count != 1 || !intFirst
                    => $"Quest.{name} needs one integer objective index",
                "SetObjectiveDisplayed" when count > 3 || !intFirst || !boolSecond || (count > 2 && arguments[2].Kind != PapyrusValueKind.Bool)
                    => "Quest.SetObjectiveDisplayed takes an objective index and up to two bools",
                "SetObjectiveCompleted" or "SetObjectiveFailed" when count > 2 || !intFirst || !boolSecond
                    => $"Quest.{name} takes an objective index and an optional bool",
                _ => null,
            };
            if (error is not null) throw new InvalidOperationException(error);
            return true;
        }

        private void Wake(string questKey) => machine.BeforeQuestAccessed?.Invoke(questKey);

        public bool IsQuestKnown(string questKey) => owners.Contains(questKey);
        public bool IsQuestRunning(string questKey) { Wake(questKey); return machine.StateOf(questKey) == QuestState.Running; }
        public bool IsQuestCompleted(string questKey) { Wake(questKey); return machine.StateOf(questKey) == QuestState.Completed; }
        public bool IsQuestActive(string questKey) { Wake(questKey); return machine.IsActive(questKey); }
        public int GetQuestStage(string questKey) { Wake(questKey); return machine.StageOf(questKey); }
        public bool IsQuestStageDone(string questKey, int stage) { Wake(questKey); return machine.StageDone(questKey, stage); }
        public bool ApplyQuestStart(string questKey) { Wake(questKey); return machine.Apply(questKey, QuestNative.Start); }
        public bool StartQuest(string questKey) { Wake(questKey); return machine.Apply(questKey, QuestNative.Start); }
        public bool StopQuest(string questKey) { Wake(questKey); return machine.Apply(questKey, QuestNative.Stop); }
        public bool ResetQuest(string questKey) { Wake(questKey); return machine.Apply(questKey, QuestNative.Reset); }
        public bool CompleteQuest(string questKey) { Wake(questKey); return machine.Apply(questKey, QuestNative.CompleteQuest); }
        public bool SetQuestStage(string questKey, int stage) { Wake(questKey); return machine.Apply(questKey, QuestNative.SetStage, stage); }
        public bool SetQuestActive(string questKey, bool active) { Wake(questKey); return machine.Apply(questKey, QuestNative.SetActive, 0, active); }
        public bool IsObjectiveDisplayed(string questKey, int objectiveIndex) { Wake(questKey); return machine.IsObjectiveDisplayed(questKey, objectiveIndex); }
        public bool IsObjectiveCompleted(string questKey, int objectiveIndex) { Wake(questKey); return machine.IsObjectiveCompleted(questKey, objectiveIndex); }
        public bool IsObjectiveFailed(string questKey, int objectiveIndex) { Wake(questKey); return machine.IsObjectiveFailed(questKey, objectiveIndex); }

        public bool SetObjectiveDisplayed(string questKey, int objectiveIndex, bool displayed, bool force = false)
        {
            Wake(questKey);
            machine.SetObjectiveDisplayed(questKey, objectiveIndex, displayed, force);
            return true;
        }

        public bool SetObjectiveCompleted(string questKey, int objectiveIndex, bool completed)
        {
            Wake(questKey);
            machine.SetObjectiveCompleted(questKey, objectiveIndex, completed);
            return true;
        }

        public bool SetObjectiveFailed(string questKey, int objectiveIndex, bool failed)
        {
            Wake(questKey);
            machine.SetObjectiveFailed(questKey, objectiveIndex, failed);
            return true;
        }

        public bool CompleteAllObjectives(string questKey)
        {
            Wake(questKey);
            machine.CompleteAllObjectives(questKey);
            return true;
        }

        public bool FailAllObjectives(string questKey)
        {
            Wake(questKey);
            machine.FailAllObjectives(questKey);
            return true;
        }

        public bool ForceAliasToReference(string questKey, string aliasName, string refKey) => false;
        public bool ClearAlias(string questKey, string aliasName) => false;
        public bool StartScene(string sceneKey) => false;
        public bool StopScene(string sceneKey) => false;
        public bool IsScenePlaying(string sceneKey) => false;
        public QuestStageStatus GetQuestStatus(string questKey) =>
            new(questKey, GetQuestStage(questKey), IsQuestRunning(questKey), IsQuestCompleted(questKey), false);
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

    internal void ClearQuestState(string quest)
    {
        _states.Remove(quest);
        _stages.Remove(quest);
        _done.Remove(quest);
        _objectives.Remove(quest);
        _active.Remove(quest);
        _queued.RemoveAll(fragment => fragment.Quest == quest);
        QuestRolledBack?.Invoke(quest);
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
        if (native == QuestNative.SetStage) return ApplyStage(quest, stage);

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
        Announce(quest, native, next.Value);
        return true;
    }

    private bool ApplyStage(string quest, int stage)
    {
        if (!_gate.Gate(QuestRuntime.FragmentTimingKey).Allowed) return false;
        if (StateOf(quest) == QuestState.NotStarted) Apply(quest, QuestNative.Start);
        var first = !_done.TryGetValue(quest, out var done) || !done.Contains(stage);
        var fires = _fragments.TryGetValue(quest, out var fragments) && fragments.Any(entry => entry.Stage == stage);
        var chosen = first && fires ? ChooseLogEntry(quest, stage) : null;
        var item = chosen ?? (first && !fires && StageSet is not null ? EventItem(quest, stage) : 0);
        _stages[quest] = stage;
        if (done is null) _done[quest] = done = new HashSet<int>();
        var added = done.Add(stage);
        if (added && _fragments.TryGetValue(quest, out var bound))
        {
            foreach (var fragment in bound.Where(entry => entry.Stage == stage && (chosen is null || entry.StageIndex == chosen)).OrderBy(entry => entry.StageIndex))
                _queued.Add(new QueuedFragment(quest, stage, fragment.StageIndex, fragment.Script, fragment.Function));
        }
        StageChanges++;
        if (added) StageSet?.Invoke(quest, stage, item);
        return true;
    }

    private void Announce(string quest, QuestNative native, QuestState next)
    {
        if (native == QuestNative.Start && next == QuestState.Running)
        {
            QuestStarted?.Invoke(quest);
            QuestBegan?.Invoke(quest);
        }
        if (native == QuestNative.CompleteQuest && next == QuestState.Completed) QuestCompleted?.Invoke(quest);
        if (native == QuestNative.Stop)
        {
            _queued.RemoveAll(fragment => fragment.Quest == quest);
            QuestStopped?.Invoke(quest);
        }
        if (native == QuestNative.Reset)
        {
            _stages.Remove(quest);
            _done.Remove(quest);
            _objectives.Remove(quest);
            _queued.RemoveAll(fragment => fragment.Quest == quest);
            StageChanges++;
            QuestReset?.Invoke(quest);
        }
    }

    /* Invariant: a stage with no fragment never fails SetStage over its log conditions; the event then carries item 0. */
    private int EventItem(string quest, int stage)
    {
        try { return ChooseLogEntry(quest, stage) is { } entry and >= 0 ? entry : 0; }
        catch (InvalidOperationException) { return 0; }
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
