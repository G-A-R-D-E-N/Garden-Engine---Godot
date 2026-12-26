namespace OpenCommonwealth.Services.Papyrus.Session;

using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;

internal sealed class SessionQuestCoordinator
{
    private readonly IScriptHost _host;
    private readonly EvidenceGate _gate;
    private readonly PapyrusEventBridge _events;
    private readonly QuestRuntime _quests;
    private readonly QuestStateMachine _questStages;
    private readonly SessionQuestDecodeStore _decode;
    private readonly SessionReferenceRegistry _references;
    private readonly SessionFragmentRunner _fragments;
    private readonly HashSet<string> _initDue = new(StringComparer.Ordinal);
    private readonly HashSet<string> _onResetDue = new(StringComparer.Ordinal);
    private readonly HashSet<string> _startupStageDue = new(StringComparer.Ordinal);
    private (string Quest, bool Attached)? _coordinatedStart;
    private readonly Dictionary<string, int> _stoppedRuns = new(StringComparer.OrdinalIgnoreCase);
    private string? _scriptsReplacedFor;
    private readonly StoryRadiantTracker _storyTracker = new();
    private readonly Dictionary<string, QuestStartupInput> _dormantStartup = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, QuestStartupInput> _deferredDormantWake = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _waking = new(StringComparer.OrdinalIgnoreCase);
    private Queue<string>? _parkedOrder;
    private readonly HashSet<string> _retried = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Quest, bool Stage, Action Send)> _heldEvents = new();
    private readonly Queue<string> _modWakes = new();
    private readonly HashSet<string> _reportedUnfilled = new(StringComparer.Ordinal);

    public SessionQuestCoordinator(
        IScriptHost host,
        EvidenceGate gate,
        PapyrusEventBridge events,
        QuestRuntime quests,
        QuestStateMachine questStages,
        SessionQuestDecodeStore decode,
        SessionReferenceRegistry references,
        SessionFragmentRunner fragments)
    {
        _host = host;
        _gate = gate;
        _events = events;
        _quests = quests;
        _questStages = questStages;
        _decode = decode;
        _references = references;
        _fragments = fragments;
    }

    public Func<double>? StoryClockHours { get; set; }
    public string? OpeningQuest { get; set; }
    public bool OnDemandStartup { get; set; }
    public IReadOnlyCollection<string>? VanillaPlugins { get; set; }
    public int DormantStartupCount => _dormantStartup.Count;
    public StoryRadiantTracker StoryTracker => _storyTracker;

    public bool IsDormant(string quest) => _dormantStartup.ContainsKey(quest);

    public (QuestStartupInput[] Quests, (string Quest, bool Stage, Action Send)[] Held) CaptureDormantStartup() =>
        (_dormantStartup.Values.ToArray(), _heldEvents.ToArray());

    public IReadOnlyList<string> CaptureModWakes() => _modWakes.ToArray();

    public void RestoreDormantStartup((QuestStartupInput[] Quests, (string Quest, bool Stage, Action Send)[] Held) snapshot, IReadOnlyList<string> modWakes)
    {
        _dormantStartup.Clear();
        _deferredDormantWake.Clear();
        _modWakes.Clear();
        _heldEvents.Clear();
        _heldEvents.AddRange(snapshot.Held);
        _parkedOrder = null;
        foreach (var item in snapshot.Quests)
            _dormantStartup[item.Quest] = item;
        foreach (var quest in modWakes)
            _modWakes.Enqueue(quest);
    }

    private bool IsModQuest(string quest) =>
        VanillaPlugins is { } vanilla
        && !vanilla.Contains(quest[(quest.IndexOf(':') + 1)..], StringComparer.OrdinalIgnoreCase);

    private void Defer(QuestStartupInput item)
    {
        _dormantStartup[item.Quest] = item;
        if (IsModQuest(item.Quest) && !_modWakes.Contains(item.Quest))
            _modWakes.Enqueue(item.Quest);
    }

    public bool WakeNextModQuest()
    {
        if (StartingNewGame || !_modWakes.TryDequeue(out var quest)) return false;
        WakeDormantQuest(quest);
        return true;
    }

    public void StartParkedQuests(TimeSpan slice)
    {
        if (StartingNewGame || _dormantStartup.Count == 0) return;
        if (_parkedOrder is null)
        {
            _retried.Clear();
            _parkedOrder = new Queue<string>(_dormantStartup.Keys.Where(quest => !IsModQuest(quest)).OrderBy(quest => quest, StringComparer.Ordinal));
        }
        long startTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        while (_parkedOrder.TryDequeue(out var quest))
        {
            /* Invariant: one retry, on a later slice; pending script cleanup can block a start once. */
            if (!WakeDormantQuest(quest) && _dormantStartup.ContainsKey(quest) && _retried.Add(quest))
            {
                _quests.ClearBlocked(quest);
                _parkedOrder.Enqueue(quest);
                return;
            }
            if (System.Diagnostics.Stopwatch.GetElapsedTime(startTimestamp) >= slice) return;
        }
    }

    public bool WakeDormantQuest(string quest)
    {
        if (string.IsNullOrWhiteSpace(quest) || !_dormantStartup.TryGetValue(quest, out var input) || !_waking.Add(quest))
            return false;
        _dormantStartup.Remove(quest);
        var attachedHere = false;
        try
        {
            if (_quests.Started.Contains(input.Quest)) return true;
            if (_host is RadicleScriptHost { InNativeCallback: true })
            {
                ActivateAwakenedStages(input);
                _deferredDormantWake[input.Quest] = input;
                _decode.AddPending(input.Quest);
                return true;
            }
            var startResult = _quests.StartNewGame(new[] { input }, _host);
            if (!startResult.Applied || !_quests.Started.Contains(input.Quest))
            {
                _dormantStartup[quest] = input;
                _decode.ReportStartFailure(startResult.Reasons.Count > 0 ? string.Join("; ", startResult.Reasons) : $"{quest}: dormant quest activation failed");
                return false;
            }
            attachedHere = true;
            RegisterQuestInstances(input.Quest);
            ActivateAwakenedStages(input);
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (attachedHere)
                AbandonQuest(input.Quest, new List<string>());
            _dormantStartup[quest] = input;
            _decode.ReportStartFailure($"{quest}: {error.Message}");
            return false;
        }
        finally { _waking.Remove(quest); }
    }

    private void ActivateAwakenedStages(QuestStartupInput input)
    {
        if (input.Stages is not null && _questStages.StateOf(input.Quest) == QuestState.NotStarted)
        {
            foreach (var (startupQuest, stage) in RadicleStartupStages.Identify(new[] { input }).Stages)
                if (_questStages.StateOf(startupQuest) == QuestState.NotStarted && _questStages.StartWithStage(startupQuest, stage))
                    SeededStages++;
        }
        if (input.StartGameEnabled && _questStages.StateOf(input.Quest) == QuestState.NotStarted)
            _questStages.Apply(input.Quest, QuestNative.Start);
    }

    public bool IsStoryQuestRunning(string quest) => _questStages.StateOf(quest) is QuestState.Running or QuestState.Completed or QuestState.Stopping;

    public bool CountsTowardStoryLimit(string quest) =>
        IsStoryQuestRunning(quest) || _dormantStartup.ContainsKey(quest) || _deferredDormantWake.ContainsKey(quest);

    public bool CanStartStoryQuest(string quest, StoryEventData? data = null) =>
        !IsStoryQuestRunning(quest) && FillableWith(quest, _references.EventFills(quest, data));

    private bool FillableWith(string quest, IReadOnlyDictionary<int, string>? fills)
    {
        var input = _dormantStartup.GetValueOrDefault(quest) ?? _decode.ResolveStoryStartup(quest);
        return input is not null && StoryAliasesFillable(quest, input, WithEventFills(quest, fills, _references.ProbeQuestAlias));
    }

    private static Func<string, int, string?>? WithEventFills(string quest, IReadOnlyDictionary<int, string>? fills, Func<string, int, string?>? resolve) =>
        fills is not { Count: > 0 } ? resolve
            : (owner, alias) => SameQuest(owner, quest) && fills.TryGetValue(alias, out var found) ? found : resolve?.Invoke(owner, alias);

    private bool StoryAliasesFillable(string quest, QuestStartupInput input, Func<string, int, string?>? resolve)
    {
        if (_references.QuestHoldsAliases?.Invoke(quest) == true) return true;
        if (_references.RequiredQuestAliases is not { } required) return input.Aliases == 0;
        if (required(quest) is not { } aliases)
            return ReportUnfilled($"{quest}: the quest aliases could not be read");
        foreach (var alias in aliases)
            if (resolve is null || !(alias.AnyOf ?? [alias.Probe]).Any(probe => !string.IsNullOrWhiteSpace(resolve(quest, probe))))
                return ReportUnfilled($"{quest}: required alias {alias.AliasId} with fill type {alias.Fill} cannot be filled");
        return true;
    }

    private bool ReportUnfilled(string reason)
    {
        if (_reportedUnfilled.Add(reason)) _decode.ReportStartFailure(reason);
        return false;
    }

    public QuestStartupResult? StartupResult { get; private set; }
    public StartupStageIdentification? StartupStages { get; private set; }
    public int SeededStages { get; private set; }
    public bool StartingNewGame { get; private set; }
    public event Action? StartupCompleted;

    public void StartPendingQuests()
    {
        if (_decode.PendingStarts.Count == 0)
        {
            DeliverHeldEvents();
            return;
        }
        if (_decode.DecodeQuests is not null)
            _decode.RefreshDecoded(_decode.PendingStarts.Where(quest => _decode.StartupFor(quest) is null).ToArray());
        foreach (var quest in _decode.SnapshotPending())
        {
            if (_decode.StartupFor(quest) is null && _decode.DecodeQuest is null && _decode.DecodeQuests is null
                && _questStages.StateOf(quest) is not (QuestState.NotStarted or QuestState.Stopped)) continue;
            _decode.RemovePending(quest);
            var hadDeferred = _deferredDormantWake.Remove(quest, out var deferred);
            try
            {
                EnsureQuestStarted(quest);
                SetStartupStage(quest);
                if (hadDeferred && deferred is not null && !_quests.Started.Contains(quest))
                    RollbackDeferredWake(quest, deferred);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (hadDeferred && deferred is not null && !_quests.Started.Contains(quest))
                    RollbackDeferredWake(quest, deferred);
                _decode.ReportStartFailure($"{quest}: {error.GetType().Name}: {error.Message}");
            }
        }
        DeliverHeldEvents();
    }

    private void RollbackDeferredWake(string quest, QuestStartupInput deferred)
    {
        _questStages.ClearQuestState(quest);
        _heldEvents.RemoveAll(held => SameQuest(held.Quest, quest));
        _dormantStartup[quest] = deferred;
    }

    public void StartRunningQuests(IEnumerable<string> quests, bool restoreAttachments = false)
    {
        var list = quests.ToArray();
        _decode.RefreshDecoded(list);
        foreach (var quest in list)
        {
            try { EnsureQuestStarted(quest, restoreAttachments); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                _decode.ReportStartFailure($"{quest}: {error.GetType().Name}: {error.Message}");
            }
        }
    }

    public bool RollingBackQuestStarts { get; private set; }

    public IReadOnlyList<string> UndoQuestStarts(IReadOnlyCollection<string> before)
    {
        var failures = new List<string>();
        RollingBackQuestStarts = true;
        try
        {
            foreach (var quest in _quests.Started.Where(quest => !before.Contains(quest)).ToArray())
                AbandonQuest(quest, failures);
        }
        finally { RollingBackQuestStarts = false; }
        return failures;
    }

    private string? EffectiveOpeningQuest()
    {
        if (!OnDemandStartup) return null;
        var opening = !string.IsNullOrWhiteSpace(OpeningQuest) ? OpeningQuest : NewGameConfig.Current.StartingQuest;
        return string.IsNullOrWhiteSpace(opening) ? null : opening;
    }

    public IReadOnlyList<string> StopQuestsAbsentFrom(IReadOnlySet<string> running, IReadOnlySet<string> recorded, List<string> stopped)
    {
        var failures = new List<string>();
        var opening = EffectiveOpeningQuest();
        foreach (var quest in _quests.Started.Where(quest => !running.Contains(quest)
            && (recorded.Contains(quest)
                || _decode.StartupFor(quest)?.StartGameEnabled != true
                || (OnDemandStartup && !string.Equals(quest, opening, StringComparison.OrdinalIgnoreCase)))).ToArray())
        {
            stopped.Add(quest);
            AbandonQuest(quest, failures);
        }
        return failures;
    }

    public void EnsureQuestStarted(string quest, bool restoreAttachments = false)
    {
        if (_quests.Started.Contains(quest)) return;
        if (!restoreAttachments && _questStages.StateOf(quest) is (QuestState.NotStarted or QuestState.Stopped)) return;
        var input = _decode.ResolveStartup(quest);
        _decode.ClearFirstDecode(quest);
        if (input is null && _decode.DecodeQuest is null && _decode.DecodeQuests is null)
        {
            _decode.AddPending(quest);
            return;
        }
        if (input is null) return;
        QuestStartupResult result;
        try { result = _quests.StartMidGame(input, _host); }
        catch
        {
            _decode.DiscardDecoded(quest);
            throw;
        }
        if (result.Started == 0)
        {
            _decode.DiscardDecoded(quest);
            _decode.ReportStartFailure(result.Reasons.Count > 0 ? string.Join("; ", result.Reasons) : $"{quest}: the mid-game start attached nothing");
            return;
        }
        _decode.RememberDecoded(input);
        RegisterQuestInstances(quest);
    }

    internal static IReadOnlyList<QuestStartupInput> PrioritizeStartup(
        IReadOnlyList<QuestStartupInput> inputs,
        string? openingQuest = null)
    {
        if (inputs.Count <= 1) return inputs;
        var opening = !string.IsNullOrWhiteSpace(openingQuest) ? openingQuest : NewGameConfig.Current.StartingQuest;
        if (string.IsNullOrWhiteSpace(opening))
            return inputs.OrderBy(item => item.Quest, StringComparer.Ordinal).ToList();
        var colon = opening.IndexOf(':');
        var openingSuffix = colon >= 0 && colon + 1 < opening.Length ? opening[colon..] : null;
        return inputs
            .OrderBy(item => StartupTier(item.Quest, opening, openingSuffix))
            .ThenBy(item => item.Quest, StringComparer.Ordinal)
            .ToList();
    }

    private static int StartupTier(string quest, string opening, string? openingSuffix) =>
        string.Equals(quest, opening, StringComparison.OrdinalIgnoreCase) ? 0
            : openingSuffix is not null && quest.EndsWith(openingSuffix, StringComparison.OrdinalIgnoreCase) ? 1
            : 2;

    public QuestStartupResult StartNewGame() => StartNewGameSteps().Last()!;

    public IEnumerable<QuestStartupResult?> StartNewGameSteps()
    {
        _quests.RetryCleanup(_host);
        if (StartupResult is { Applied: true })
        {
            yield return StartupResult;
            yield break;
        }
        StartingNewGame = true;
        try
        {
            var prioritized = PartitionOnDemandStartup(PrioritizeStartup(_decode.QuestStartup, OpeningQuest));
            var stageBlocked = new HashSet<string>(StringComparer.Ordinal);
            QuestStartupResult? result = null;
            foreach (var step in _quests.ApplySteps(prioritized, _host, preserveOrder: true))
            {
                if (step is null) yield return null;
                else result = step;
            }
            if (result!.Applied)
            {
                foreach (var input in prioritized)
                {
                    RegisterQuestInstances(input.Quest);
                    yield return null;
                }
                foreach (var step in SeedStartupStages(prioritized, result, stageBlocked))
                {
                    if (step is null) yield return null;
                    else result = step;
                }
                if (result.Applied) StartupResult = result;
            }
            foreach (var _ in StartGameQuestSteps(prioritized, stageBlocked)) yield return null;
            yield return result;
        }
        finally
        {
            StartingNewGame = false;
            StartupCompleted?.Invoke();
        }
    }

    private IReadOnlyList<QuestStartupInput> PartitionOnDemandStartup(IReadOnlyList<QuestStartupInput> prioritized)
    {
        var opening = EffectiveOpeningQuest();
        if (opening is null) return prioritized;
        var immediate = prioritized.Where(item => string.Equals(item.Quest, opening, StringComparison.OrdinalIgnoreCase)).ToList();
        _parkedOrder = null;
        foreach (var item in prioritized)
            if (item.StartGameEnabled && !string.Equals(item.Quest, opening, StringComparison.OrdinalIgnoreCase))
                Defer(item);
        return immediate;
    }

    public QuestStartupResult StartQuestCore(string quest, bool decode, StoryEventData? data = null)
    {
        var fills = decode && !IsStoryQuestRunning(quest) ? _references.EventFills(quest, data) : null;
        if (fills is not { Count: > 0 } || _references.ForceQuestAlias is not { } force)
            return WakeAndStart(quest, decode);
        if (!FillableWith(quest, fills)) return Refused($"{quest}: story event aliases do not resolve");
        var release = _references.HoldQuestPlacements?.Invoke(quest);
        try
        {
            foreach (var (alias, key) in fills) force(quest, alias, key);
            var result = WakeAndStart(quest, decode);
            if (result.Applied && _questStages.StateOf(quest) == QuestState.Running) _references.HoldRequiredAliases(quest);
            return result;
        }
        finally
        {
            if (_questStages.StateOf(quest) is QuestState.NotStarted or QuestState.Stopped) _references.ClearQuestAliases?.Invoke(quest);
            release?.Invoke();
        }
    }

    private QuestStartupResult WakeAndStart(string quest, bool decode)
    {
        if (IsDormant(quest) && !WakeDormantQuest(quest))
            return Refused($"{quest}: dormant quest activation failed");
        var state = _questStages.StateOf(quest);
        if (decode && state == QuestState.Running && _questStages.IsCompleted(quest))
            return Refused($"{quest}: a completed quest cannot be started again before it stops");
        var restart = state == QuestState.Stopped || (decode && state == QuestState.NotStarted
            && (_quests.Started.Contains(quest) || _questStages.HasStarted(quest)));
        var result = new QuestStartupResult(true, 0, 0, Array.Empty<string>(), Array.Empty<QuestStartupOutcome>());
        if (_quests.Started.Contains(quest) && !restart) return result;
        var input = StartupInput(quest, decode) ?? (restart ? _decode.StartupFor(quest) : null);
        if (input is null)
            return Refused($"{quest}: no quest startup row; rebuild the script cache");
        var resolve = restart ? _references.ProbeQuestAlias ?? _references.ResolveQuestAlias : _references.ResolveQuestAlias;
        if (decode && !StoryAliasesFillable(quest, input, resolve))
            return Refused($"{quest}: story event aliases do not resolve");
        var attach = !_quests.Started.Contains(quest);
        if (attach && !TryAttachQuest(quest, input, decode, out result))
        {
            if (restart) _quests.ClearBlocked(quest);
            return result with { Applied = false };
        }
        if (restart || _questStages.StateOf(quest) == QuestState.NotStarted) StartCoordinated(quest, input, attach);
        var running = _questStages.StateOf(quest) == QuestState.Running;
        if (restart && decode && running) _references.HoldRequiredAliases(quest);
        return result with { Applied = !restart || running };
    }

    private void StartCoordinated(string quest, QuestStartupInput input, bool attached)
    {
        var outer = _coordinatedStart;
        _coordinatedStart = (quest, attached);
        try { StartFromStartupStages(quest, input); }
        finally { _coordinatedStart = outer; }
    }

    private static QuestStartupResult Refused(string reason) =>
        new(false, 0, 0, new[] { reason }, Array.Empty<QuestStartupOutcome>());

    private QuestStartupInput? StartupInput(string quest, bool decode) => decode
        ? _decode.ResolveStoryStartup(quest)
        : _decode.QuestStartup.FirstOrDefault(entry => entry.Quest == quest);

    private bool TryAttachQuest(string quest, QuestStartupInput input, bool decode, out QuestStartupResult result)
    {
        if (decode) _decode.PrimeFragments(quest, input);
        result = _quests.StartNewGame(new[] { input with { StartGameEnabled = true } }, _host);
        if (!_quests.Started.Contains(quest)) return false;
        _decode.RememberDecoded(input);
        RegisterQuestInstances(quest);
        return true;
    }

    private void StartFromStartupStages(string quest, QuestStartupInput input)
    {
        var stages = RadicleStartupStages.Identify(new[] { input }).Stages;
        if (stages.Count == 0) _questStages.Apply(quest, QuestNative.Start);
        else foreach (var (startup, stage) in stages) StartWithStage(startup, stage);
    }

    public void StartGameQuests(IReadOnlySet<string>? recorded = null)
    {
        if (recorded is not null)
            foreach (var quest in recorded) _dormantStartup.Remove(quest);
        _parkedOrder = null;
        var prioritized = PrioritizeStartup(_decode.QuestStartup, OpeningQuest);
        if (OnDemandStartup)
        {
            var opening = EffectiveOpeningQuest();
            foreach (var item in prioritized)
                if (item.StartGameEnabled && !string.Equals(item.Quest, opening, StringComparison.OrdinalIgnoreCase)
                    && recorded?.Contains(item.Quest) != true && !_quests.Started.Contains(item.Quest)
                    && _questStages.StateOf(item.Quest) == QuestState.NotStarted)
                    Defer(item);
        }
        foreach (var _ in StartGameQuestSteps(prioritized, recorded)) { }
    }

    private IEnumerable<string> StartGameQuestSteps(IReadOnlyList<QuestStartupInput> inputs, IReadOnlySet<string>? recorded)
    {
        foreach (var input in inputs)
        {
            if (!input.StartGameEnabled || recorded?.Contains(input.Quest) == true
                || _dormantStartup.ContainsKey(input.Quest)
                || _questStages.StateOf(input.Quest) != QuestState.NotStarted) continue;
            _questStages.Apply(input.Quest, QuestNative.Start);
            yield return input.Quest;
        }
    }

    public void StartRecordedQuestInstances(QuestStateSnapshot stages)
    {
        foreach (var entry in stages.Quests)
        {
            if (_quests.Started.Contains(entry.Quest)) continue;
            if (entry.State is not (null or QuestState.NotStarted or QuestState.Stopped)) StartQuestCore(entry.Quest, false);
            else if (_questStages.HasStarted(entry.Quest) && _questStages.IsRunOnce?.Invoke(entry.Quest) == true)
                AttachWithoutStarting(entry.Quest);
        }
    }

    private void AttachWithoutStarting(string quest)
    {
        if (_decode.ResolveStartup(quest) is not { } input)
        {
            _decode.ReportStartFailure($"{quest}: no quest startup row, so the saved script values were not restored");
            return;
        }
        if (!TryAttachQuest(quest, input, true, out var result))
            _decode.ReportStartFailure($"{quest}: {string.Join("; ", result.Reasons)}");
    }

    private void AbandonQuest(string quest, List<string> failures)
    {
        _dormantStartup.Remove(quest);
        _deferredDormantWake.Remove(quest);
        _onResetDue.Remove(quest);
        _startupStageDue.Remove(quest);
        _heldEvents.RemoveAll(held => SameQuest(held.Quest, quest));
        _questStages.DiscardHeldLogEntries(quest);
        foreach (var instance in _quests.InstancesFor(quest))
            _events.Unregister(instance.Owner ?? PapyrusOwnerId.ForForm(quest), instance);
        failures.AddRange(_fragments.DiscardFragmentScripts(quest));
        try { failures.AddRange(_quests.Abandon(quest, _host)); }
        catch (Exception error) when (error is not OutOfMemoryException) { failures.Add($"{quest}: {error.Message}"); }
        _decode.DiscardDecoded(quest);
        _decode.RemoveAllPending(quest);
        _quests.ClearBlocked(quest);
    }

    public void OnQuestBegan(string quest)
    {
        /* Ordering: a stage event still waiting for scripts belongs to the run before this one. */
        if (AwaitsScripts(quest)) _heldEvents.RemoveAll(held => held.Stage && SameQuest(held.Quest, quest));
        _initDue.Add(quest);
        SendInit(quest);
    }

    public void OnQuestRestarting(string quest)
    {
        var coordinated = _coordinatedStart is { } start && SameQuest(start.Quest, quest);
        if (!coordinated) _startupStageDue.Add(quest);
        if (_questStages.IsRunOnce?.Invoke(quest) == true) return;
        _onResetDue.Add(quest);
        var freshScripts = coordinated && _coordinatedStart!.Value.Attached;
        var replaced = _scriptsReplacedFor is { } done && SameQuest(done, quest);
        _scriptsReplacedFor = null;
        if (freshScripts || replaced || !_quests.Started.Contains(quest)) return;
        var run = _stoppedRuns.GetValueOrDefault(quest);
        _questStages.HoldLogEntries(quest);
        Raise(quest, false, () => ReplaceScriptsOrStop(quest, run));
    }

    public bool PrepareRestart(string quest)
    {
        _scriptsReplacedFor = null;
        if (_coordinatedStart is { Attached: true } fresh && SameQuest(fresh.Quest, quest)) return true;
        if (!_quests.Started.Contains(quest) || _questStages.IsRunOnce?.Invoke(quest) == true) return true;
        if (_host is not RadicleScriptHost { InNativeCallback: true })
        {
            if (!ResetScripts(quest)) return false;
            _scriptsReplacedFor = quest;
            return true;
        }
        return CanReplaceScripts(quest, _decode.ResolveStartup(quest));
    }

    private bool CanReplaceScripts(string quest, QuestStartupInput? input)
    {
        if (input is null || QuestStartupBinding.ReplacementRefusal(input, _host) is not { } refusal) return true;
        _decode.ReportStartFailure($"{quest}: restart refused: {refusal}");
        return false;
    }

    private void ReplaceScriptsOrStop(string quest, int run)
    {
        if (run != _stoppedRuns.GetValueOrDefault(quest)) return;
        try
        {
            if (ResetScripts(quest))
            {
                _questStages.ReselectQueuedEntries(quest);
                return;
            }
        }
        catch (InvalidOperationException error) { _decode.ReportStartFailure($"{quest}: {error.Message}"); }
        _questStages.DiscardHeldLogEntries(quest);
        _questStages.DropQueuedFragments(quest);
        if (_questStages.StateOf(quest) == QuestState.Running) _questStages.Apply(quest, QuestNative.Stop);
    }

    private bool ResetScripts(string quest)
    {
        if (!_quests.Started.Contains(quest)) return true;
        var replaced = false;
        try
        {
            if (_decode.ResolveStartup(quest) is not { } input)
            {
                _decode.ReportStartFailure($"{quest}: no quest startup row, so the restart kept the old script values");
                return true;
            }
            if (!CanReplaceScripts(quest, input)) return false;
            foreach (var instance in _quests.InstancesFor(quest))
                _events.Unregister(instance.Owner ?? PapyrusOwnerId.ForForm(quest), instance);
            var failures = _fragments.DiscardFragmentScripts(quest);
            failures.AddRange(_quests.Abandon(quest, _host));
            _quests.ClearBlocked(quest);
            replaced = TryAttachQuest(quest, input, true, out var result);
            if (!replaced) failures.AddRange(result.Reasons);
            foreach (var failure in failures) _decode.ReportStartFailure(failure);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _decode.ReportStartFailure($"{quest}: script reset failed: {error.Message}");
        }
        if (!replaced) _quests.ClearBlocked(quest);
        return replaced;
    }

    public void OnQuestReset(string quest)
    {
        _initDue.Remove(quest);
        _onResetDue.Remove(quest);
        _startupStageDue.Remove(quest);
        _heldEvents.RemoveAll(held => held.Stage && SameQuest(held.Quest, quest));
    }

    public void DropHeldStageEvents() => _heldEvents.RemoveAll(held => held.Stage);

    public void OnQuestStopped(string quest)
    {
        _stoppedRuns[quest] = _stoppedRuns.GetValueOrDefault(quest) + 1;
        var scripts = _quests.InstancesFor(quest).ToArray();
        Send(quest, "OnAliasShutdown", toAliases: true);
        Send(quest, "OnQuestShutdown", toAliases: false);
        Raise(quest, false, () => ForgetRegistrations(scripts));
    }

    private void ForgetRegistrations(IReadOnlyList<ScriptInstance> scripts)
    {
        foreach (var script in scripts)
        {
            if (_references.RemoteEventRegistrations is { } remote)
                foreach (var entry in remote.All.Where(entry => entry.Receiver == script).ToArray())
                    remote.Remove(entry.Receiver, entry.Kind, entry.Filter);
            _references.ForgetScriptRegistrations?.Invoke(script);
        }
    }

    private void SendInit(string quest)
    {
        if (!_quests.Started.Contains(quest) || !_initDue.Remove(quest)) return;
        Send(quest, "OnAliasInit", toAliases: true);
        Send(quest, "OnQuestInit", toAliases: false);
        if (_onResetDue.Remove(quest)) Send(quest, "OnReset", toAliases: false);
        if (_startupStageDue.Remove(quest)) SetStartupStage(quest);
    }

    public void OnStageSet(string quest, int stage, int item) =>
        Raise(quest, true, () => _references.SendToReferenceAndAliases("OnStageSet", PapyrusOwnerId.ForForm(quest),
            [PapyrusValue.FromInt(stage), PapyrusValue.FromInt(_questStages.ItemFor(quest, stage, item))]));

    private void Send(string quest, string eventName, bool toAliases) => Raise(quest, false, () =>
    {
        foreach (var owner in _quests.InstancesFor(quest).Select(instance => instance.Owner ?? PapyrusOwnerId.ForForm(quest)).Distinct().ToArray())
            if (owner.Kind == PapyrusOwnerKind.QuestAlias == toAliases)
                _events.Send(new EngineEvent(eventName, Array.Empty<PapyrusValue>(), owner));
    });

    private void Raise(string quest, bool stage, Action send)
    {
        _heldEvents.Add((quest, stage, send));
        DeliverHeldEvents();
    }

    /* Ordering: the host refuses events raised inside a native callback, and a quest still attaching has no scripts to hear them. */
    internal void DeliverHeldEvents()
    {
        if (_host is RadicleScriptHost { InNativeCallback: true }) return;
        for (var i = 0; i < _heldEvents.Count;)
        {
            var held = _heldEvents[i];
            if (AwaitsScripts(held.Quest)) { i++; continue; }
            _heldEvents.RemoveAt(i);
            held.Send();
        }
    }

    private static bool SameQuest(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private bool AwaitsScripts(string quest) => _decode.PendingStarts.Contains(quest, StringComparer.OrdinalIgnoreCase)
        && (_decode.DecodeQuest is not null || _decode.DecodeQuests is not null || _decode.StartupFor(quest) is not null);

    private void RegisterQuestInstances(string quest)
    {
        foreach (var instance in _quests.InstancesFor(quest))
        {
            _events.Register(instance.Owner ?? PapyrusOwnerId.ForForm(quest), instance);
            _references.PromoteScriptProperties(instance);
        }
        SendInit(quest);
    }

    private void SetStartupStage(string quest)
    {
        if (_questStages.StateOf(quest) == QuestState.Running && PendingStartupStage(quest) is { } startup)
            _questStages.Apply(quest, QuestNative.SetStage, startup);
    }

    private int? PendingStartupStage(string quest)
    {
        if (!_quests.Started.Contains(quest) || _decode.StartupFor(quest) is not { Stages: { } stages } input
            || stages.Any(stage => _questStages.StageDone(quest, stage.Index))) return null;
        return RadicleStartupStages.Identify(new[] { input }).Stages.TryGetValue(quest, out var startup) ? startup : null;
    }

    private bool StartWithStage(string quest, int stage)
    {
        try { return _questStages.StartWithStage(quest, stage); }
        catch
        {
            var failures = UndoQuestStarts(_quests.Started.Where(started => started != quest).ToArray());
            if (failures.Count > 0) throw new QuestCleanupException(string.Join("; ", failures));
            throw;
        }
    }

    private IEnumerable<QuestStartupResult?> SeedStartupStages(IReadOnlyList<QuestStartupInput> inputs, QuestStartupResult result, HashSet<string> stageBlocked)
    {
        var started = inputs.Where(input => _quests.Started.Contains(input.Quest)).ToArray();
        if (!started.Any(input => input.Stages is not null))
        {
            yield return result;
            yield break;
        }
        StartupStages = RadicleStartupStages.Identify(started);
        List<QuestStartupOutcome>? blocked = null;
        List<string>? reasons = null;
        var failedCount = 0;
        foreach (var (quest, stage) in StartupStages.Stages)
        {
            if (_questStages.StateOf(quest) != QuestState.NotStarted) continue;
            var fragments = started.First(input => input.Quest == quest).Stages!.First(entry => entry.Index == stage).Fragments;
            if (fragments > 0) _ = _gate.Gate(QuestRuntime.FragmentTimingKey);
            try
            {
                if (_questStages.StartWithStage(quest, stage)) SeededStages++;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                var failures = UndoQuestStarts(_quests.Started.Where(entry => entry != quest).ToArray());
                if (failures.Count > 0) throw new QuestCleanupException(string.Join("; ", failures));
                blocked ??= new List<QuestStartupOutcome>(result.Blocked);
                reasons ??= new List<string>(result.Reasons);
                stageBlocked.Add(quest);
                blocked.Add(new QuestStartupOutcome(quest, QuestStartupState.Blocked, error.Message));
                reasons.Add($"{quest}: {error.Message}");
                failedCount++;
            }
            yield return null;
        }
        yield return failedCount == 0 ? result : new QuestStartupResult(_quests.Started.Count > 0 || blocked!.Count == 0,
            Math.Max(0, result.Started - failedCount), result.AttachedScripts, reasons!, blocked!);
    }
}
