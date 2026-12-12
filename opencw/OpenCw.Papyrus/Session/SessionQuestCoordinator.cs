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

    public QuestStartupResult? StartupResult { get; private set; }
    public StartupStageIdentification? StartupStages { get; private set; }
    public int SeededStages { get; private set; }
    public bool StartingNewGame { get; private set; }

    public void StartPendingQuests()
    {
        if (_decode.PendingStarts.Count == 0) return;
        if (_decode.DecodeQuests is not null)
            _decode.RefreshDecoded(_decode.PendingStarts.Where(quest => _decode.StartupFor(quest) is null).ToArray());
        foreach (var quest in _decode.SnapshotPending())
        {
            if (_decode.StartupFor(quest) is null && _decode.DecodeQuest is null && _decode.DecodeQuests is null
                && _questStages.StateOf(quest) is not (QuestState.NotStarted or QuestState.Stopped)) continue;
            _decode.RemovePending(quest);
            try
            {
                EnsureQuestStarted(quest);
                SetStartupStage(quest);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                _decode.ReportStartFailure($"{quest}: {error.GetType().Name}: {error.Message}");
            }
        }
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

    public IReadOnlyList<string> StopQuestsAbsentFrom(IReadOnlySet<string> running, IReadOnlySet<string> recorded, List<string> stopped)
    {
        var failures = new List<string>();
        foreach (var quest in _quests.Started.Where(quest => !running.Contains(quest)
            && (recorded.Contains(quest) || _decode.StartupFor(quest)?.StartGameEnabled != true)).ToArray())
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
            var stageBlocked = new HashSet<string>(StringComparer.Ordinal);
            QuestStartupResult? result = null;
            foreach (var step in _quests.ApplySteps(_decode.QuestStartup, _host))
            {
                if (step is null) yield return null;
                else result = step;
            }
            if (result!.Applied)
            {
                foreach (var input in _decode.QuestStartup)
                {
                    RegisterQuestInstances(input.Quest);
                    yield return null;
                }
                foreach (var step in SeedStartupStages(result, stageBlocked))
                {
                    if (step is null) yield return null;
                    else result = step;
                }
                if (result.Applied) StartupResult = result;
            }
            foreach (var _ in StartGameQuestSteps(stageBlocked)) yield return null;
            yield return result;
        }
        finally { StartingNewGame = false; }
    }

    public QuestStartupResult StartQuestCore(string quest, bool decode)
    {
        if (_quests.Started.Contains(quest))
            return new QuestStartupResult(true, 0, 0, Array.Empty<string>(), Array.Empty<QuestStartupOutcome>());
        var input = decode
            ? _decode.ResolveStoryStartup(quest)
            : _decode.QuestStartup.FirstOrDefault(entry => entry.Quest == quest);
        if (input is null)
            return new QuestStartupResult(false, 0, 0, new[] { $"{quest}: no quest startup row; rebuild the script cache" }, Array.Empty<QuestStartupOutcome>());
        if (decode && input.Aliases != 0)
            return new QuestStartupResult(false, 0, 0, new[] { $"{quest}: story event aliases are unsupported" }, Array.Empty<QuestStartupOutcome>());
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
        foreach (var _ in StartGameQuestSteps(recorded)) { }
    }

    private IEnumerable<string> StartGameQuestSteps(IReadOnlySet<string>? recorded)
    {
        foreach (var input in _decode.QuestStartup)
        {
            if (!input.StartGameEnabled || recorded?.Contains(input.Quest) == true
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
        _initDue.Add(quest);
        SendInit(quest);
    }

    public void OnQuestReset(string quest) => _initDue.Remove(quest);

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

    private void Send(string quest, string eventName, bool toAliases)
    {
        foreach (var owner in _quests.InstancesFor(quest).Select(instance => instance.Owner ?? PapyrusOwnerId.ForForm(quest)).Distinct().ToArray())
            if (owner.Kind == PapyrusOwnerKind.QuestAlias == toAliases)
                _events.Send(new EngineEvent(eventName, Array.Empty<PapyrusValue>(), owner));
    }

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

    private IEnumerable<QuestStartupResult?> SeedStartupStages(QuestStartupResult result, HashSet<string> stageBlocked)
    {
        var started = _decode.QuestStartup.Where(input => _quests.Started.Contains(input.Quest)).ToArray();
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
