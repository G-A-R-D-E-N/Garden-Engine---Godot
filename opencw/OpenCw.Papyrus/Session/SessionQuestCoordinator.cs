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
    private readonly StoryRadiantTracker _storyTracker = new();
    private readonly Dictionary<string, QuestStartupInput> _dormantStartup = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, QuestStartupInput> _deferredDormantWake = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _waking = new(StringComparer.OrdinalIgnoreCase);
    private Queue<string>? _parkedOrder;
    private readonly HashSet<string> _retried = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Quest, bool Stage, Action Send)> _heldEvents = new();
    private readonly Queue<string> _modWakes = new();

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

    public bool IsStoryQuestEligible(string quest, StoryQuestRun run)
    {
        if (_quests.Started.Contains(quest) || _questStages.StateOf(quest) != QuestState.NotStarted) return false;
        if (!StoryManagerRadiant.TryParseFormKey(quest, out var form)) return true;
        if (_storyTracker.GroupFull(form, run.MaxConcurrentQuests)) return false;
        return !_storyTracker.InCooldown(form, run.HoursUntilReset, NowHours());
    }

    public void NoteStoryQuestStarted(string quest, double? hours)
    {
        if (StoryManagerRadiant.TryParseFormKey(quest, out var form)) _storyTracker.NoteStarted(form, NowHours());
    }

    public void NoteStoryQuestFinished(string quest)
    {
        if (StoryManagerRadiant.TryParseFormKey(quest, out var form)) _storyTracker.NoteFinished(form);
    }

    private double NowHours() => StoryClockHours?.Invoke() ?? double.NaN;

    private bool StoryAliasesFillable(string quest, QuestStartupInput input)
    {
        var resolve = _references.ResolveQuestAlias;
        if (resolve is null) return input.Aliases == 0;
        for (var alias = 0; alias < input.Aliases; alias++)
            if (string.IsNullOrWhiteSpace(resolve(quest, alias))) return false;
        return true;
    }

    public QuestStartupResult? StartupResult { get; private set; }
    public StartupStageIdentification? StartupStages { get; private set; }
    public int SeededStages { get; private set; }
    public bool StartingNewGame { get; private set; }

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

    public IReadOnlyList<string> UndoQuestStarts(IReadOnlyCollection<string> before)
    {
        var failures = new List<string>();
        foreach (var quest in _quests.Started.Where(quest => !before.Contains(quest)).ToArray())
            AbandonQuest(quest, failures);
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
                || (opening is not null && !string.Equals(quest, opening, StringComparison.OrdinalIgnoreCase)))).ToArray())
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
        finally { StartingNewGame = false; }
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

    public QuestStartupResult StartQuestCore(string quest, bool decode)
    {
        if (IsDormant(quest) && !WakeDormantQuest(quest))
            return new QuestStartupResult(false, 0, 0, new[] { $"{quest}: dormant quest activation failed" }, Array.Empty<QuestStartupOutcome>());
        if (_quests.Started.Contains(quest))
            return new QuestStartupResult(true, 0, 0, Array.Empty<string>(), Array.Empty<QuestStartupOutcome>());
        var input = decode
            ? _decode.ResolveStoryStartup(quest)
            : _decode.QuestStartup.FirstOrDefault(entry => entry.Quest == quest);
        if (input is null)
            return new QuestStartupResult(false, 0, 0, new[] { $"{quest}: no quest startup row; rebuild the script cache" }, Array.Empty<QuestStartupOutcome>());
        if (decode && input.Aliases != 0 && !StoryAliasesFillable(quest, input))
            return new QuestStartupResult(false, 0, 0, new[] { $"{quest}: story event aliases do not resolve" }, Array.Empty<QuestStartupOutcome>());
        if (decode) _decode.PrimeFragments(quest, input);
        var result = _quests.StartNewGame(new[] { input with { StartGameEnabled = true } }, _host);
        if (!_quests.Started.Contains(quest)) return result with { Applied = false };
        _decode.RememberDecoded(input);
        RegisterQuestInstances(quest);
        if (_questStages.StateOf(quest) == QuestState.NotStarted)
        {
            var stages = RadicleStartupStages.Identify(new[] { input }).Stages;
            if (stages.Count == 0) _questStages.Apply(quest, QuestNative.Start);
            else foreach (var (startup, stage) in stages) StartWithStage(startup, stage);
        }
        return result with { Applied = true };
    }

    public void StartGameQuests(IReadOnlySet<string>? recorded = null)
    {
        if (recorded is not null)
            foreach (var quest in recorded) _dormantStartup.Remove(quest);
        _parkedOrder = null;
        var prioritized = PrioritizeStartup(_decode.QuestStartup, OpeningQuest);
        if (EffectiveOpeningQuest() is { } opening)
        {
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
            if (entry.State is null or QuestState.NotStarted or QuestState.Stopped || _quests.Started.Contains(entry.Quest)) continue;
            StartQuestCore(entry.Quest, false);
        }
    }

    private void AbandonQuest(string quest, List<string> failures)
    {
        _dormantStartup.Remove(quest);
        _deferredDormantWake.Remove(quest);
        _heldEvents.RemoveAll(held => SameQuest(held.Quest, quest));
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

    public void OnQuestReset(string quest)
    {
        _initDue.Remove(quest);
        _heldEvents.RemoveAll(held => held.Stage && SameQuest(held.Quest, quest));
    }

    public void DropHeldStageEvents() => _heldEvents.RemoveAll(held => held.Stage);

    public void OnQuestStopped(string quest)
    {
        Send(quest, "OnAliasShutdown", toAliases: true);
        Send(quest, "OnQuestShutdown", toAliases: false);
    }

    private void SendInit(string quest)
    {
        if (!_quests.Started.Contains(quest) || !_initDue.Remove(quest)) return;
        Send(quest, "OnAliasInit", toAliases: true);
        Send(quest, "OnQuestInit", toAliases: false);
    }

    public void OnStageSet(string quest, int stage, int item) =>
        Raise(quest, true, () => _references.SendToReferenceAndAliases("OnStageSet", PapyrusOwnerId.ForForm(quest),
            [PapyrusValue.FromInt(stage), PapyrusValue.FromInt(item)]));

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
    private void DeliverHeldEvents()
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
        if (!_quests.Started.Contains(quest) || _questStages.StateOf(quest) != QuestState.Running
            || _decode.StartupFor(quest) is not { Stages: { } stages } input
            || stages.Any(stage => _questStages.StageDone(quest, stage.Index))) return;
        if (RadicleStartupStages.Identify(new[] { input }).Stages.TryGetValue(quest, out var startup))
            _questStages.Apply(quest, QuestNative.SetStage, startup);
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
