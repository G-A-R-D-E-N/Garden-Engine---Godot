namespace OpenCommonwealth.Services.Papyrus.Quest
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class QuestRuntime
{
    public const string StartupOrderingKey = "quest.runtime.startup_ordering";
    public const string FragmentTimingKey = "quest.runtime.fragment_dispatch_timing";
    public const string AliasFillKey = "quest.runtime.alias_fill_order";

    private readonly List<string> _started = new();
    private readonly Dictionary<string, IReadOnlyList<ScriptInstance>> _instances = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _lifecycleAttached = new(StringComparer.Ordinal);
    private readonly QuestCleanupLedger _cleanup = new();

    public QuestRuntime(EvidenceGate gate) { }

    public int StartedQuests => _started.Count;

    public int BlockedQuests => _cleanup.BlockedQuests;

    public int AttachedScripts { get; private set; }

    public string? CleanupFailure => _cleanup.CleanupFailure;

    public IReadOnlyList<string> Started => _started;

    public void RetryCleanup(IScriptHost host) => _cleanup.RetryCleanup(host);

    public (IReadOnlyDictionary<string, string> Failed, int BlockedQuests) CaptureRestoreState() =>
        _cleanup.CaptureRestoreState();

    public void RestoreRestoreState((IReadOnlyDictionary<string, string> Failed, int BlockedQuests) snapshot) =>
        _cleanup.RestoreRestoreState(snapshot);

    public bool IsLifecycle(string quest) => _lifecycleAttached.ContainsKey(quest);

    public void ClearBlocked(string quest) => _cleanup.ClearFailure(quest);

    public IReadOnlyList<ScriptInstance> LifecycleInstancesFor(string quest) =>
        _lifecycleAttached.TryGetValue(quest, out var count) ? InstancesFor(quest).Take(count).ToArray() : Array.Empty<ScriptInstance>();

    public IReadOnlyList<ScriptInstance> InstancesFor(string quest) =>
        _instances.TryGetValue(quest, out var instances) ? instances : Array.Empty<ScriptInstance>();

    public QuestStartupPlan Preflight(IEnumerable<QuestStartupInput> inputs) =>
        PreflightCore(inputs, preserveOrder: false);

    private QuestStartupPlan PreflightCore(IEnumerable<QuestStartupInput> inputs, bool preserveOrder)
    {
        var ordered = preserveOrder
            ? inputs.ToList()
            : inputs.OrderBy(input => input.Quest, StringComparer.Ordinal).ToList();
        var outcomes = new List<QuestStartupOutcome>(ordered.Count);
        var reasons = new List<string>();
        var blocked = 0;
        var duplicates = ordered.GroupBy(input => input.Quest, StringComparer.Ordinal)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);

        foreach (var input in ordered)
        {
            var refusal = duplicates.Contains(input.Quest) ? "duplicate quest inputs are unsupported"
                : _cleanup.TryGetFailure(input.Quest, out var failure) ? failure
                : null;
            if (refusal is not null)
            {
                blocked++;
                outcomes.Add(new QuestStartupOutcome(input.Quest, QuestStartupState.Blocked, refusal));
                reasons.Add($"{input.Quest}: {refusal}");
                continue;
            }
            if (_started.Contains(input.Quest))
            {
                outcomes.Add(new QuestStartupOutcome(input.Quest, QuestStartupState.Skipped, "already started"));
                continue;
            }

            var unsupported = input.Unsupported is { Count: > 0 } ? string.Join("; ", input.Unsupported) : null;
            if (!input.StartGameEnabled)
            {
                outcomes.Add(new QuestStartupOutcome(input.Quest, QuestStartupState.Skipped,
                    unsupported is null ? "not start-game enabled" : $"not start-game enabled; unsupported: {unsupported}"));
                continue;
            }

            refusal = unsupported;
            if (refusal is not null)
            {
                blocked++;
                outcomes.Add(new QuestStartupOutcome(input.Quest, QuestStartupState.Blocked, refusal));
                reasons.Add($"{input.Quest}: {refusal}");
                continue;
            }

            outcomes.Add(new QuestStartupOutcome(input.Quest, QuestStartupState.Ready, null));
        }

        return new QuestStartupPlan(outcomes, ordered, blocked, reasons);
    }

    public QuestStartupResult Apply(QuestStartupPlan plan, IScriptHost host) => Apply(plan.Inputs, host);

    private QuestStartupResult Apply(IEnumerable<QuestStartupInput> startup, IScriptHost host) =>
        ApplySteps(startup, host).Last()!;

    public IEnumerable<QuestStartupResult?> ApplySteps(IEnumerable<QuestStartupInput> startup, IScriptHost host) =>
        ApplySteps(startup, host, preserveOrder: false);

    internal IEnumerable<QuestStartupResult?> ApplySteps(IEnumerable<QuestStartupInput> startup, IScriptHost host, bool preserveOrder)
    {
        _cleanup.RetryCleanup(host);
        var plan = PreflightCore(startup, preserveOrder);
        var blocked = plan.Outcomes.Where(outcome => outcome.State == QuestStartupState.Blocked).ToList();
        var stopFailures = new List<string>();
        var attached = 0;
        var started = 0;
        var inputs = plan.Inputs.GroupBy(input => input.Quest, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        foreach (var outcome in plan.Outcomes.Where(outcome => outcome.State == QuestStartupState.Ready))
        {
            yield return null;
            var input = inputs[outcome.Quest];
            var refusal = QuestStartupBinding.PreAttachRefusal(input, host, out var properties);
            if (refusal is not null)
            {
                blocked.Add(new QuestStartupOutcome(input.Quest, QuestStartupState.Blocked, refusal));
                continue;
            }
            var attempt = AttachQuest(input, host, properties);
            attached += attempt.QuestAttached;
            if (attempt.Refusal is not null)
            {
                stopFailures.AddRange(attempt.StopFailures);
                blocked.Add(new QuestStartupOutcome(input.Quest, QuestStartupState.Blocked, attempt.Refusal));
                continue;
            }
            started++;
        }

        _cleanup.BlockedQuests = blocked.Count;
        var reasons = blocked.Select(outcome => $"{outcome.Quest}: {outcome.Reason}").Concat(stopFailures).ToArray();
        yield return new QuestStartupResult(_started.Count > 0 || blocked.Count == 0, started, attached, reasons, blocked);
    }

    public QuestStartupResult StartNewGame(IEnumerable<QuestStartupInput> inputs, IScriptHost host) =>
        Apply(inputs, host);

    public QuestStartupResult StartMidGame(QuestStartupInput input, IScriptHost host)
    {
        if (_started.Contains(input.Quest))
            return new QuestStartupResult(true, 0, QuestsAttached(input.Quest), Array.Empty<string>(), Array.Empty<QuestStartupOutcome>());
        _cleanup.RetryCleanup(host);
        _cleanup.ClearFailure(input.Quest);
        if (input.Unsupported is { Count: > 0 })
        {
            var refusal = string.Join("; ", input.Unsupported);
            _cleanup.RecordFailure(input.Quest, refusal);
            return new QuestStartupResult(false, 0, 0, new[] { $"{input.Quest}: {refusal}" },
                new[] { new QuestStartupOutcome(input.Quest, QuestStartupState.Blocked, refusal) });
        }
        return ApplyOne(input, host);
    }

    public IReadOnlyList<string> Abandon(string quest, IScriptHost host)
    {
        if (!_started.Contains(quest)) return _cleanup.DrainPending(quest, host);
        var instances = _instances.TryGetValue(quest, out var live) ? live : new List<ScriptInstance>();
        var isLifecycle = _lifecycleAttached.TryGetValue(quest, out var lifecycle);
        var failures = RollBack(quest, instances, host, isLifecycle ? host as IQuestLifecycleHost : null, lifecycle);
        _lifecycleAttached.Remove(quest);
        return failures;
    }

    private int QuestsAttached(string quest) => _instances.TryGetValue(quest, out var instances) ? instances.Count : 0;

    private QuestStartupResult ApplyOne(QuestStartupInput input, IScriptHost host)
    {
        var refusal = QuestStartupBinding.PreAttachRefusal(input, host, out var properties);
        if (refusal is not null)
        {
            _cleanup.RecordFailure(input.Quest, refusal);
            return new QuestStartupResult(false, 0, 0, new[] { $"{input.Quest}: {refusal}" },
                new[] { new QuestStartupOutcome(input.Quest, QuestStartupState.Blocked, refusal) });
        }
        var attempt = AttachQuest(input, host, properties);
        if (attempt.Refusal is not null)
        {
            var blocked = new QuestStartupOutcome(input.Quest, QuestStartupState.Blocked, attempt.Refusal);
            return new QuestStartupResult(false, 0, attempt.QuestAttached,
                attempt.StopFailures.Prepend($"{input.Quest}: {attempt.Refusal}").ToArray(), new[] { blocked });
        }
        _cleanup.BlockedQuests = _cleanup.FailedCount;
        return new QuestStartupResult(true, 1, attempt.QuestAttached, Array.Empty<string>(), Array.Empty<QuestStartupOutcome>());
    }

    private (int QuestAttached, string? Refusal, List<string> StopFailures) AttachQuest(
        QuestStartupInput input, IScriptHost host, Dictionary<string, Dictionary<string, PapyrusValue>> properties)
    {
        var instances = new List<ScriptInstance>();
        var lifecycle = host as IQuestLifecycleHost;
        var questAttached = 0;
        var viaLifecycle = false;
        var lifecycleAttached = 0;
        string? refusal = null;

        if (lifecycle is not null && input.Scripts.All(lifecycle.ChainEndsInLoadedRoot)
            && QuestStartupBinding.TryLifecycleProperties(input, out var lifecycleProperties))
        {
            viaLifecycle = true;
            var start = lifecycle.StartQuest(input.Quest, input.Scripts, lifecycleProperties, input.Fragments,
                input.Aliases, properties);
            instances.AddRange(start.Instances);
            questAttached = start.AttachedScripts;
            lifecycleAttached = start.Instances.Count;
            if (!start.Applied)
            {
                if (start.CleanupFailure is { } cleanupFailure)
                {
                    _cleanup.RecordStopFailure(input.Quest, cleanupFailure, instances);
                    throw new QuestCleanupException(cleanupFailure);
                }
                refusal = start.Reason ?? "the quest lifecycle refused the start";
                _cleanup.RecordFailure(input.Quest, refusal);
                var stopFailures = RollBack(input.Quest, instances, host, null, 0);
                if (CleanupFailure is { } rollbackFailure) throw new QuestCleanupException(rollbackFailure);
                return (questAttached, refusal, stopFailures);
            }
        }

        try
        {
            if (!viaLifecycle)
            {
                foreach (var script in input.Scripts)
                {
                    var instance = host.Attach(script, properties[script], PapyrusOwnerId.ForForm(input.Quest));
                    instances.Add(instance);
                    questAttached++;
                    var initialization = host.Initialize(instance);
                    if (initialization.Completed || initialization.Reason == VmStopReason.Waiting) continue;
                    refusal = $"{script}: {initialization.Message ?? initialization.Key ?? initialization.Reason.ToString()}";
                    break;
                }
            }
            if (refusal is null)
                questAttached += QuestStartupBinding.AttachAliasScripts(input, host, instances, ref refusal);
        }
        catch
        {
            RollBack(input.Quest, instances, host, viaLifecycle ? lifecycle : null, lifecycleAttached);
            if (CleanupFailure is { } cleanupFailure) throw new QuestCleanupException(cleanupFailure);
            throw;
        }

        if (refusal is not null)
        {
            _cleanup.RecordFailure(input.Quest, refusal);
            var stopFailures = RollBack(input.Quest, instances, host, viaLifecycle ? lifecycle : null, lifecycleAttached);
            if (CleanupFailure is { } cleanupFailure) throw new QuestCleanupException(cleanupFailure);
            return (questAttached, refusal, stopFailures);
        }

        AttachedScripts += questAttached;
        if (viaLifecycle) _lifecycleAttached[input.Quest] = lifecycleAttached;
        _instances.Add(input.Quest, instances);
        _started.Add(input.Quest);
        return (questAttached, null, new List<string>());
    }

    private List<string> RollBack(string quest, IReadOnlyList<ScriptInstance> instances, IScriptHost host, IQuestLifecycleHost? lifecycle, int lifecycleAttached)
    {
        _instances.Remove(quest);
        _started.Remove(quest);
        return _cleanup.QueueRollback(quest, instances, host, lifecycle, lifecycleAttached);
    }
}
}
