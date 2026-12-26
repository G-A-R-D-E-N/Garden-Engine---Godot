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
    private const string LogFlagsPath = "QUST\\LogEntryFlags";

    private static readonly IReadOnlyDictionary<int, QuestObjectiveState> EmptyObjectives =
        new Dictionary<int, QuestObjectiveState>();

    private readonly EvidenceGate _gate;
    private readonly Dictionary<string, QuestState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _stages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<int>> _done = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<int, QuestObjectiveState>> _objectives = new(StringComparer.Ordinal);
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);
    private readonly HashSet<string> _completed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<int, int>> _journal = new(StringComparer.Ordinal);
    private readonly HashSet<string> _everStarted = new(StringComparer.Ordinal);
    private readonly HashSet<string> _announced = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<QuestStartupFragment>> _fragments = new(StringComparer.Ordinal);
    private readonly List<QueuedFragment> _queued = new();
    private readonly Dictionary<string, Dictionary<int, Queue<int>>> _reselected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(int Stage, QuestLogPicks? Picks)>> _held = new(StringComparer.Ordinal);
    private static readonly QuestLogPicks Unavailable = new([]);
    private const int Unselected = int.MinValue;
    private readonly Dictionary<string, int> _endedRuns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, QuestShutdown> _shutdown = new(StringComparer.Ordinal);
    private readonly HashSet<string> _keepInstance = new(StringComparer.Ordinal);
    // Stop listeners not yet told, per quest.
    private readonly Dictionary<string, Queue<Action<string>>> _untoldStop = new(StringComparer.Ordinal);

    private IReadOnlySet<string> _owners = new HashSet<string>(StringComparer.Ordinal);

    public QuestStateMachine(EvidenceGate gate) => _gate = gate;

    public int StageChanges { get; private set; }

    public int QueuedFragments => _queued.Count;

    public Func<string, int, QuestLogPicks?>? LogEntrySelector { get; set; }

    public Action<string>? BeforeQuestAccessed { get; set; }

    public Func<string, bool>? IsRunOnce { get; set; }

    public Func<string, QuestStageRules?>? StageRules { get; set; }

    public Func<string, bool>? PrepareRestart { get; set; }

    public Func<string, bool>? IsMiscellaneous { get; set; }

    public Action<string>? ClearSaidOnceInfos { get; set; }

    public event Action<string>? QuestAnnounced;

    public event Action<string>? ActiveChanged;

    public event Action<string>? QuestRestarting;

    public event Action<string>? QuestReset;
    public event Action<string>? QuestRolledBack;

    public event Action<string>? QuestStarted;

    public event Action<string>? QuestBegan;

    public event Action<string>? QuestCompleted;

    public event Action<string>? QuestFailed;

    public event Action<string>? QuestStopped;

    public event Action<string, int, int>? StageSet;

    public event Action<QuestObjectiveChange>? ObjectiveChanged;

    public event Action? StateRestored;

    public bool IsKnown(string quest) => _owners.Contains(quest) || _stages.ContainsKey(quest);

    public bool IsOwner(string quest) => _owners.Contains(quest);

    public QuestState StateOf(string quest) =>
        _states.TryGetValue(quest, out var state) ? state : QuestState.NotStarted;

    public bool IsActive(string quest) => _active.Contains(quest);

    public bool IsRunningOrStopping(string quest) => StateOf(quest) is QuestState.Running or QuestState.Stopping;

    public bool IsCompleted(string quest) => _completed.Contains(quest);

    public bool IsFailed(string quest) => _failed.Contains(quest);

    public bool IsKeepingInstance(string quest) => _keepInstance.Contains(quest);

    public int? JournalEntry(string quest, int stage) =>
        _journal.TryGetValue(quest, out var entries) && entries.TryGetValue(stage, out var entry) && entry != Unselected ? entry : null;

    public bool HasStarted(string quest) => _everStarted.Contains(quest);

    public bool CanScriptStart(string quest) => StateOf(quest) == QuestState.Running
        || !HasStarted(quest) || IsRunOnce?.Invoke(quest) != true;

    public IReadOnlyList<string> RunningQuests() =>
        _states.Where(pair => pair.Value == QuestState.Running).Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray();

    public IReadOnlyList<string> RunningOrStoppingQuests() =>
        _states.Where(pair => pair.Value is QuestState.Running or QuestState.Stopping).Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray();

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
            if (StateOf(quest) != QuestState.Running || IsCompleted(quest) || IsFailed(quest)) continue;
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
        if (next.Displayed && !current.Displayed) TrackShownQuest(quest);
        ObjectiveChanged?.Invoke(new QuestObjectiveChange(quest, objective, next.Displayed, next.Completed, next.Failed));
    }

    private void TrackShownQuest(string quest)
    {
        if (StateOf(quest) != QuestState.Running) return;
        if (IsMiscellaneous?.Invoke(quest) != true)
        {
            if (!_announced.Add(quest)) return;
            QuestAnnounced?.Invoke(quest);
        }
        if (!_active.Any(HasTrackedObjective)) Apply(quest, QuestNative.SetActive);
    }

    private bool HasTrackedObjective(string quest)
    {
        if (StateOf(quest) != QuestState.Running || !_objectives.TryGetValue(quest, out var map)) return false;
        var miscellaneous = IsMiscellaneous?.Invoke(quest) == true;
        return map.Values.Any(state => state.Displayed && (!miscellaneous || !state.Completed && !state.Failed));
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

    internal int EndedRuns(string quest) => _endedRuns.GetValueOrDefault(quest);

    private void EndRun(string quest)
    {
        _endedRuns[quest] = EndedRuns(quest) + 1;
        DropQueuedFragments(quest);
    }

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

    public IReadOnlyList<QueuedFragment> TakeQueuedFragments(string quest)
    {
        var taken = _queued.Where(fragment => fragment.Quest == quest).ToArray();
        DropQueuedFragments(quest);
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

    public QuestStateSnapshot Capture() => new(_states.Keys.Concat(_stages.Keys).Concat(_done.Keys).Concat(_active).Concat(_objectives.Keys).Concat(_everStarted)
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
        .Select(quest => new QuestStateEntry(quest,
            _states.TryGetValue(quest, out var state) ? state : null,
            _stages.TryGetValue(quest, out var stage) ? stage : null,
            _done.TryGetValue(quest, out var done) ? done.Order().ToArray() : Array.Empty<int>(),
            _active.Contains(quest),
            _objectives.TryGetValue(quest, out var objectives)
                ? objectives.OrderBy(pair => pair.Key).Select(pair => new QuestObjectiveEntry(pair.Key, pair.Value.Displayed, pair.Value.Completed, pair.Value.Failed)).ToArray()
                : null,
            _completed.Contains(quest),
            _everStarted.Contains(quest) && StateOf(quest) == QuestState.NotStarted && !_completed.Contains(quest),
            _failed.Contains(quest),
            _journal.TryGetValue(quest, out var journal)
                ? journal.OrderBy(pair => pair.Key).Select(pair => new QuestJournalEntry(pair.Key, pair.Value)).ToArray()
                : null,
            _announced.Contains(quest) ? true : objectives?.Values.Any(item => item.Displayed) == true ? false : null,
            _shutdown.GetValueOrDefault(quest),
            _keepInstance.Contains(quest)))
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
        _completed.Clear();
        _failed.Clear();
        _journal.Clear();
        _everStarted.Clear();
        _announced.Clear();
        _queued.Clear();
        _held.Clear();
        _shutdown.Clear();
        _keepInstance.Clear();
        foreach (var entry in kept)
        {
            if (entry.Started || entry.Completed || entry.State is not (null or QuestState.NotStarted)) _everStarted.Add(entry.Quest);
            if (entry.Active) _active.Add(entry.Quest);
            if (entry.Announced ?? entry.Objectives?.Any(item => item.Displayed) == true) _announced.Add(entry.Quest);
            if (entry.Completed || entry.State == QuestState.Completed) _completed.Add(entry.Quest);
            if (entry.Failed)
            {
                _failed.Add(entry.Quest);
                _completed.Add(entry.Quest);
            }
            if (entry.Journal is { Count: > 0 }) _journal[entry.Quest] = entry.Journal.ToDictionary(item => item.Stage, item => item.Entry);
            if (entry.State is { } state) _states[entry.Quest] = state == QuestState.Completed ? QuestState.Running : state;
            if (entry.State == QuestState.Stopping) _shutdown[entry.Quest] = entry.Shutdown;
            if (entry.KeepInstance) _keepInstance.Add(entry.Quest);
            if (entry.Stage is not null) _stages[entry.Quest] = entry.Done.Max();
            if (entry.Done.Count != 0) _done[entry.Quest] = entry.Done.ToHashSet();
            if (entry.Objectives is { Count: > 0 })
                _objectives[entry.Quest] = entry.Objectives.ToDictionary(item => item.Id, item => new QuestObjectiveState(item.Displayed, item.Completed, item.Failed));
        }
        foreach (var queued in snapshot.QueuedOrEmpty)
            if (kept.Any(entry => entry.Quest == queued.Quest)) _queued.Add(queued);
        StageChanges++;
        RestoreCount++;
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
        public bool IsQuestCompleted(string questKey) { Wake(questKey); return machine.IsCompleted(questKey); }
        public bool IsQuestStopped(string questKey) { Wake(questKey); return !machine.IsRunningOrStopping(questKey); }
        public bool IsQuestStopping(string questKey) { Wake(questKey); return machine.StateOf(questKey) == QuestState.Stopping; }
        public bool IsQuestActive(string questKey) { Wake(questKey); return machine.IsActive(questKey); }
        public int GetQuestStage(string questKey) { Wake(questKey); return machine.StageOf(questKey); }
        public bool IsQuestStageDone(string questKey, int stage) { Wake(questKey); return machine.StageDone(questKey, stage); }
        public bool ApplyQuestStart(string questKey) { Wake(questKey); return machine.CanScriptStart(questKey) && machine.Apply(questKey, QuestNative.Start); }
        public bool StartQuest(string questKey) => ApplyQuestStart(questKey);
        public bool StopQuest(string questKey) { Wake(questKey); return machine.Apply(questKey, QuestNative.Stop); }
        public bool ResetQuest(string questKey) { Wake(questKey); return machine.Apply(questKey, QuestNative.Reset); }
        public bool CompleteQuest(string questKey) { Wake(questKey); return machine.Apply(questKey, QuestNative.CompleteQuest); }
        public bool SetQuestStage(string questKey, int stage) { Wake(questKey); return machine.CanScriptSetStage(questKey) && machine.Apply(questKey, QuestNative.SetStage, stage); }
        public bool SetQuestActive(string questKey, bool active) { Wake(questKey); return machine.Apply(questKey, QuestNative.SetActive, 0, active); }
        public bool IsObjectiveDisplayed(string questKey, int objectiveIndex) { Wake(questKey); return machine.IsObjectiveDisplayed(questKey, objectiveIndex); }
        public bool IsObjectiveCompleted(string questKey, int objectiveIndex) { Wake(questKey); return machine.IsObjectiveCompleted(questKey, objectiveIndex); }
        public bool IsObjectiveFailed(string questKey, int objectiveIndex) { Wake(questKey); return machine.IsObjectiveFailed(questKey, objectiveIndex); }

        public bool SetObjectiveDisplayed(string questKey, int objectiveIndex, bool displayed, bool force = false)
        {
            Wake(questKey);
            if (objectiveIndex < 0 || (!machine.IsRunningOrStopping(questKey) && !force)) return false;
            machine.SetObjectiveDisplayed(questKey, objectiveIndex, displayed, force);
            return true;
        }

        public bool SetObjectiveCompleted(string questKey, int objectiveIndex, bool completed)
        {
            Wake(questKey);
            if (objectiveIndex < 0 || !machine.IsRunningOrStopping(questKey)) return false;
            machine.SetObjectiveCompleted(questKey, objectiveIndex, completed);
            return true;
        }

        public bool SetObjectiveFailed(string questKey, int objectiveIndex, bool failed)
        {
            Wake(questKey);
            if (objectiveIndex < 0 || !machine.IsRunningOrStopping(questKey)) return false;
            machine.SetObjectiveFailed(questKey, objectiveIndex, failed);
            return true;
        }

        public bool CompleteAllObjectives(string questKey)
        {
            Wake(questKey);
            if (!machine.IsRunningOrStopping(questKey)) return false;
            machine.CompleteAllObjectives(questKey);
            return true;
        }

        public bool FailAllObjectives(string questKey)
        {
            Wake(questKey);
            if (!machine.IsRunningOrStopping(questKey)) return false;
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

    public bool CanScriptSetStage(string quest) => StateOf(quest) != QuestState.NotStarted || CanScriptStart(quest);

    private void ProbeRestartEntry(string quest, int stage)
    {
        if (StateOf(quest) != QuestState.Stopped || !_fragments.TryGetValue(quest, out var fragments)
            || !fragments.Any(entry => entry.Stage == stage)) return;
        _states[quest] = QuestState.Running;
        try { ChooseAsNewRun(quest, stage); }
        finally { _states[quest] = QuestState.Stopped; }
    }

    private QuestLogPicks? ChooseAsNewRun(string quest, int stage)
    {
        var progress = ProgressOf(quest);
        ClearProgress(quest);
        try { return ChooseLogEntry(quest, stage); }
        finally { RestoreProgress(quest, progress); }
    }

    internal void HoldLogEntries(string quest) => _held[quest] = new();

    internal void DiscardHeldLogEntries(string quest) => _held.Remove(quest);

    private void ApplyHeldLogEntries(string quest)
    {
        if (!_held.Remove(quest, out var held)) return;
        foreach (var (stage, picks) in held) ApplyLogEntries(quest, stage, picks);
    }

    internal void ReselectQueuedEntries(string quest)
    {
        var held = _held.Remove(quest, out var runs) ? runs : null;
        _fragments.TryGetValue(quest, out var bound);
        if (bound is null && held is null) return;
        var queued = _queued.Where(fragment => fragment.Quest == quest).Select(fragment => fragment.Stage).ToArray();
        var stages = held?.Select(run => run.Stage).ToArray() ?? queued.Distinct().ToArray();
        var items = new Dictionary<int, Queue<int>>();
        var replaced = new List<QueuedFragment>();
        for (var index = 0; index < stages.Length; index++)
        {
            var stage = stages[index];
            var fires = bound?.Any(entry => entry.Stage == stage) == true;
            var chosen = ChooseBeforeStages(quest, stage, stages[index..].Except(stages[..index]).ToArray(), fires);
            ApplyLogEntries(quest, stage, chosen);
            if (!items.TryGetValue(stage, out var pending)) items[stage] = pending = new();
            pending.Enqueue(chosen is null ? 0 : fires ? chosen.FirstEntry : Math.Max(0, chosen.FirstEntry));
            var heldWithoutFragment = held?[index].Picks is { } first && bound?.Any(entry => entry.Stage == stage && first.Holds(entry.StageIndex)) != true;
            if (bound is null || (!queued.Contains(stage) && !heldWithoutFragment)) continue;
            replaced.AddRange(bound.Where(entry => entry.Stage == stage && (chosen is null || chosen.Holds(entry.StageIndex)))
                .OrderBy(entry => entry.StageIndex).Select(entry => new QueuedFragment(quest, stage, entry.StageIndex, entry.Script, entry.Function)));
        }
        _reselected[quest] = items;
        if (bound is not null) RequeueStages(quest, stages, replaced);
    }

    private void RequeueStages(string quest, int[] stages, List<QueuedFragment> replaced)
    {
        var next = _queued.Count;
        foreach (var stage in stages.Distinct().Reverse())
        {
            var at = _queued.FindIndex(fragment => fragment.Quest == quest && fragment.Stage == stage);
            if (at < 0) at = Math.Min(next, _queued.Count);
            _queued.RemoveAll(fragment => fragment.Quest == quest && fragment.Stage == stage);
            _queued.InsertRange(at, replaced.Where(fragment => fragment.Stage == stage));
            next = at;
        }
    }

    internal int ItemFor(string quest, int stage, int item) =>
        _reselected.TryGetValue(quest, out var items) && items.TryGetValue(stage, out var pending) && pending.TryDequeue(out var chosen) ? chosen : item;

    private QuestLogPicks? ChooseBeforeStages(string quest, int stage, int[] pending, bool fires)
    {
        if (!_done.TryGetValue(quest, out var done) || !_stages.TryGetValue(quest, out var current)) return Choose(quest, stage, fires);
        var hidden = pending.Where(done.Remove).ToArray();
        if (done.Count == 0) _stages.Remove(quest);
        else if (!done.Contains(current)) _stages[quest] = done.Max();
        try { return Choose(quest, stage, fires); }
        finally
        {
            done.UnionWith(hidden);
            _stages[quest] = current;
        }
    }

    public bool StartWithStage(string quest, int stage)
    {
        ProbeRestartEntry(quest, stage);
        var hadState = _states.TryGetValue(quest, out var previous);
        var hadStarted = HasStarted(quest);
        var progress = ProgressOf(quest);
        if (!Apply(quest, QuestNative.Start)) return false;
        try { return Apply(quest, QuestNative.SetStage, stage); }
        catch
        {
            if (previous == QuestState.Stopped)
            {
                Apply(quest, QuestNative.Stop);
                FinishShutdown(quest);
            }
            if (hadState) _states[quest] = previous;
            else _states.Remove(quest);
            if (!hadStarted) _everStarted.Remove(quest);
            if (previous == QuestState.Stopped) RestoreProgress(quest, progress);
            throw;
        }
    }

    private (int? Stage, HashSet<int>? Done, Dictionary<int, QuestObjectiveState>? Objectives, bool Completed, bool Failed, bool KeepInstance, Dictionary<int, int>? Journal, QueuedFragment[] Queued) ProgressOf(string quest) =>
        (_stages.TryGetValue(quest, out var stage) ? stage : null, _done.GetValueOrDefault(quest),
            _objectives.GetValueOrDefault(quest), _completed.Contains(quest), _failed.Contains(quest), _keepInstance.Contains(quest), _journal.GetValueOrDefault(quest),
            _queued.Where(fragment => fragment.Quest == quest).ToArray());

    private void RestoreProgress(string quest, (int? Stage, HashSet<int>? Done, Dictionary<int, QuestObjectiveState>? Objectives, bool Completed, bool Failed, bool KeepInstance, Dictionary<int, int>? Journal, QueuedFragment[] Queued) progress)
    {
        ClearProgress(quest);
        if (progress.Stage is { } stage) _stages[quest] = stage;
        if (progress.Done is not null) _done[quest] = progress.Done;
        if (progress.Objectives is not null) _objectives[quest] = progress.Objectives;
        if (progress.Completed) _completed.Add(quest);
        if (progress.Failed) _failed.Add(quest);
        if (progress.KeepInstance) _keepInstance.Add(quest);
        if (progress.Journal is not null) _journal[quest] = progress.Journal;
        _queued.AddRange(progress.Queued);
    }

    private void ClearProgress(string quest)
    {
        _stages.Remove(quest);
        _done.Remove(quest);
        _objectives.Remove(quest);
        _completed.Remove(quest);
        _failed.Remove(quest);
        _keepInstance.Remove(quest);
        _journal.Remove(quest);
        _queued.RemoveAll(fragment => fragment.Quest == quest);
        _reselected.Remove(quest);
        _held.Remove(quest);
        StageChanges++;
    }

    internal void ClearQuestState(string quest)
    {
        _states.Remove(quest);
        _shutdown.Remove(quest);
        _active.Remove(quest);
        _everStarted.Remove(quest);
        _announced.Remove(quest);
        ClearProgress(quest);
        EndRun(quest);
        QuestRolledBack?.Invoke(quest);
    }

    public bool Apply(string quest, QuestNative native, int stage = 0, bool active = true)
    {
        if (native == QuestNative.SetActive)
        {
            if (!_gate.Gate(SetActiveKey).Allowed) return false;
            if (active ? _active.Add(quest) : _active.Remove(quest)) ActiveChanged?.Invoke(quest);
            return true;
        }
        if (native == QuestNative.SetStage) return ApplyStage(quest, stage);

        if (!_gate.Gate(LifecycleKey).Allowed) return false;
        // Ordering: the old run is dropped before a start asked for by a stop listener reads the state.
        if (native == QuestNative.Start && _untoldStop.TryGetValue(quest, out var untold)) Tell(quest, untold);
        var current = StateOf(quest);
        if (native == QuestNative.CompleteQuest)
        {
            if (current is not (QuestState.Running or QuestState.Stopping) || !MarkCompleted(quest)) return false;
            StageChanges++;
            return true;
        }
        if (current == QuestState.Stopping && native is QuestNative.Start or QuestNative.Reset)
        {
            _shutdown[quest] = _shutdown.GetValueOrDefault(quest) | (native == QuestNative.Start ? QuestShutdown.Start : QuestShutdown.Reset);
            return true;
        }
        if (current == QuestState.Running && native is QuestNative.Stop or QuestNative.Reset
            && StageRules?.Invoke(quest) is { StopStages.Count: > 0 } shutdown
            && (native == QuestNative.Stop || !shutdown.StartGameEnabled))
        {
            var reset = native == QuestNative.Reset;
            if (reset) ClearProgress(quest);
            EndRun(quest);
            _states[quest] = QuestState.Stopping;
            _shutdown[quest] = QuestShutdown.StagesDue | (reset ? QuestShutdown.Reset : QuestShutdown.None);
            StageChanges++;
            return true;
        }
        var next = native switch
        {
            QuestNative.Start when current is QuestState.NotStarted or QuestState.Stopped => QuestState.Running,
            QuestNative.Stop when current == QuestState.Running => QuestState.Stopped,
            QuestNative.Reset => QuestState.NotStarted,
            _ => (QuestState?)null,
        };
        if (next is null)
        {
            if (native == QuestNative.Start && current == QuestState.Running) QuestStarted?.Invoke(quest);
            return false;
        }

        if (native == QuestNative.Start && current == QuestState.Stopped)
        {
            var progress = ProgressOf(quest);
            ClearProgress(quest);
            if (PrepareRestart?.Invoke(quest) == false)
            {
                RestoreProgress(quest, progress);
                return false;
            }
            _announced.Remove(quest);
            ClearSaidOnceInfos?.Invoke(quest);
            QuestRestarting?.Invoke(quest);
        }
        _states[quest] = next.Value;
        if (native == QuestNative.Start) _everStarted.Add(quest);
        Announce(quest, native, next.Value);
        return true;
    }

    internal int RestoreCount { get; private set; }

    // Ordering: the first pass sets the shutdown stages; a later pass finishes once their fragments have run.
    internal void AdvanceShutdowns(Func<string, bool> waiting)
    {
        if (_shutdown.Count == 0) return;
        foreach (var quest in _shutdown.Keys.ToArray())
        {
            // Read live: an earlier quest's stage handler can ask this one to start or reset.
            if (!_shutdown.TryGetValue(quest, out var pending)) continue;
            if (pending.HasFlag(QuestShutdown.StagesDue))
            {
                _shutdown[quest] = pending & ~QuestShutdown.StagesDue;
                foreach (var stage in StageRules?.Invoke(quest)?.StopStages ?? [])
                {
                    try { ApplyStage(quest, stage, shuttingDown: true); }
                    catch (InvalidOperationException error) { GardenLog.Warn($"[Quest] shutdown stage {stage} of {quest} was not set: {error.Message}"); }
                }
            }
            else if (_queued.All(fragment => fragment.Quest != quest) && !waiting(quest)) FinishShutdown(quest);
        }
    }

    private void FinishShutdown(string quest)
    {
        if (!_shutdown.Remove(quest, out var pending)) return;
        var reset = pending.HasFlag(QuestShutdown.Reset);
        _states[quest] = reset ? QuestState.NotStarted : QuestState.Stopped;
        StageChanges++;
        var ended = EndedRuns(quest);
        NotifyStopped(quest, reset ? DropReset : null);
        // A listener that started and stopped a later run overrides the start saved for this one.
        if (pending.HasFlag(QuestShutdown.Start) && EndedRuns(quest) == ended) Apply(quest, QuestNative.Start);
    }

    private void DropReset(string quest)
    {
        ClearProgress(quest);
        _announced.Remove(quest);
        ClearSaidOnceInfos?.Invoke(quest);
        QuestReset?.Invoke(quest);
    }

    private void NotifyStopped(string quest, Action<string>? last = null)
    {
        var untold = new Queue<Action<string>>(QuestStopped?.GetInvocationList().Cast<Action<string>>() ?? []);
        if (last is not null) untold.Enqueue(last);
        _untoldStop[quest] = untold;
        try { Tell(quest, untold); }
        finally
        {
            _untoldStop.Remove(quest);
            // Still queued only when a listener threw, so a failure here must not replace that exception.
            if (last is not null && untold.Contains(last))
            {
                try { last(quest); }
                catch (Exception error) when (error is not OutOfMemoryException) { GardenLog.Warn($"[Quest] reset cleanup of {quest} failed: {error.Message}"); }
            }
        }
    }

    private static void Tell(string quest, Queue<Action<string>> untold)
    {
        while (untold.TryDequeue(out var listener)) listener(quest);
    }

    private bool ApplyStage(string quest, int stage, bool shuttingDown = false)
    {
        if (!_gate.Gate(QuestRuntime.FragmentTimingKey).Allowed) return false;
        if (!shuttingDown && StateOf(quest) == QuestState.Stopping) return false;
        var rules = StageRules?.Invoke(quest);
        if (rules is not null && !rules.Stages.Contains(stage)) return false;
        if (!shuttingDown)
        {
            if (StateOf(quest) == QuestState.NotStarted) Apply(quest, QuestNative.Start);
            if (StateOf(quest) != QuestState.Running) return false;
        }
        var runs = !_done.TryGetValue(quest, out var done) || !done.Contains(stage) || rules?.RepeatableStages == true;
        var fires = _fragments.TryGetValue(quest, out var fragments) && fragments.Any(entry => entry.Stage == stage);
        var retries = !runs && !fires && _journal.GetValueOrDefault(quest) is { } passed && passed.GetValueOrDefault(stage) == Unselected;
        var chosen = runs || retries ? Choose(quest, stage, fires) : null;
        var item = chosen is null ? 0 : fires ? chosen.FirstEntry : Math.Max(0, chosen.FirstEntry);
        _stages[quest] = _stages.TryGetValue(quest, out var current) ? Math.Max(current, stage) : stage;
        if (done is null) _done[quest] = done = new HashSet<int>();
        done.Add(stage);
        if (runs && rules?.KeepInstanceStages?.Contains(stage) == true) _keepInstance.Add(quest);
        if (runs && _fragments.TryGetValue(quest, out var bound))
        {
            foreach (var fragment in bound.Where(entry => entry.Stage == stage && (chosen is null || chosen.Holds(entry.StageIndex))).OrderBy(entry => entry.StageIndex))
                _queued.Add(new QueuedFragment(quest, stage, fragment.StageIndex, fragment.Script, fragment.Function));
        }
        StageChanges++;
        if (runs || retries)
        {
            if (_held.TryGetValue(quest, out var held)) held.Add((stage, chosen));
            else ApplyLogEntries(quest, stage, chosen);
        }
        if (runs) StageSet?.Invoke(quest, stage, item);
        return true;
    }

    private void ApplyLogEntries(string quest, int stage, QuestLogPicks? picks)
    {
        if (picks is null) return;
        if (!_journal.TryGetValue(quest, out var entries)) _journal[quest] = entries = new();
        if (ReferenceEquals(picks, Unavailable))
        {
            entries[stage] = Unselected;
            return;
        }
        var journal = -1;
        foreach (var pick in picks.Entries)
        {
            if (pick.HasText) journal = pick.Entry;
            if (pick.Flags == 0) continue;
            if (HasLogFlag(pick.Flags, "Complete quest")) MarkCompleted(quest);
            if (HasLogFlag(pick.Flags, "Fail quest")) MarkFailed(quest);
        }
        entries[stage] = journal;
    }

    private static bool HasLogFlag(byte flags, string name) =>
        Radicle.Interop.RecordFieldSchemaEx.ValueOf("QUST", LogFlagsPath, name) is { } mask && (flags & mask) != 0;

    private bool MarkCompleted(string quest)
    {
        if (!_completed.Add(quest)) return false;
        Untrack(quest);
        QuestCompleted?.Invoke(quest);
        return true;
    }

    private void MarkFailed(string quest)
    {
        if (!_completed.Add(quest)) return;
        _failed.Add(quest);
        Untrack(quest);
        QuestFailed?.Invoke(quest);
    }

    private void Untrack(string quest)
    {
        if (_active.Contains(quest) && StageRules?.Invoke(quest) is not { Miscellaneous: true }) _active.Remove(quest);
    }

    private void Announce(string quest, QuestNative native, QuestState next)
    {
        if (native == QuestNative.Start && next == QuestState.Running)
        {
            QuestStarted?.Invoke(quest);
            QuestBegan?.Invoke(quest);
        }
        if (native == QuestNative.Stop)
        {
            ApplyHeldLogEntries(quest);
            EndRun(quest);
            NotifyStopped(quest);
        }
        if (native == QuestNative.Reset)
        {
            ClearProgress(quest);
            _announced.Remove(quest);
            EndRun(quest);
            ClearSaidOnceInfos?.Invoke(quest);
            QuestReset?.Invoke(quest);
        }
    }

    /* Invariant: a stage with no fragment never fails SetStage over its log conditions; the event then carries item 0. */
    private QuestLogPicks? TryChooseLogEntry(string quest, int stage)
    {
        try { return ChooseLogEntry(quest, stage); }
        catch (InvalidOperationException) { return Unavailable; }
    }

    private QuestLogPicks? Choose(string quest, int stage, bool fires) =>
        fires ? ChooseLogEntry(quest, stage) : TryChooseLogEntry(quest, stage);

    private QuestLogPicks? ChooseLogEntry(string quest, int stage)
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
