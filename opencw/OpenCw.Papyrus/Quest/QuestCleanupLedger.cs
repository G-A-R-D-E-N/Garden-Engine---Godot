namespace OpenCommonwealth.Services.Papyrus.Quest
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

internal sealed class QuestCleanupLedger
{
    private sealed class PendingCleanup
    {
        public readonly List<ScriptInstance> Discards = new();
        public bool Stop;
        public string? Failure;
    }

    private readonly Dictionary<string, string> _failed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingCleanup> _pending = new(StringComparer.Ordinal);

    internal int BlockedQuests { get; set; }

    internal int FailedCount => _failed.Count;

    internal string? CleanupFailure => _pending.Values.Select(entry => entry.Failure).FirstOrDefault(failure => failure is not null);

    internal bool TryGetFailure(string quest, out string failure) => _failed.TryGetValue(quest, out failure!);

    internal void RecordFailure(string quest, string failure) => _failed[quest] = failure;

    internal void ClearFailure(string quest) => _failed.Remove(quest);

    internal (IReadOnlyDictionary<string, string> Failed, int BlockedQuests) CaptureRestoreState() =>
        (_failed.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal), BlockedQuests);

    internal void RestoreRestoreState((IReadOnlyDictionary<string, string> Failed, int BlockedQuests) snapshot)
    {
        _failed.Clear();
        foreach (var entry in snapshot.Failed) _failed.Add(entry.Key, entry.Value);
        BlockedQuests = snapshot.BlockedQuests;
    }

    internal void RetryCleanup(IScriptHost host)
    {
        foreach (var quest in _pending.Keys.ToArray()) DrainPending(quest, host);
        if (CleanupFailure is { } failure) throw new QuestCleanupException(failure);
    }

    internal void RecordStopFailure(string quest, string message, IReadOnlyList<ScriptInstance> adopted)
    {
        var pending = PendingFor(quest);
        foreach (var instance in adopted)
        {
            instance.Detached = true;
            instance.Discarded = true;
            if (!pending.Discards.Contains(instance)) pending.Discards.Add(instance);
        }
        pending.Stop = true;
        pending.Failure ??= message;
    }

    internal List<string> DrainPending(string quest, IScriptHost host)
    {
        var failures = new List<string>();
        if (!_pending.TryGetValue(quest, out var pending)) return failures;
        pending.Failure = null;
        for (var i = 0; i < pending.Discards.Count;)
        {
            var instance = pending.Discards[i];
            try { host.Discard(instance); pending.Discards.RemoveAt(i); }
            catch (Exception discard)
            {
                var message = $"{quest}: discard of {instance.ScriptName} failed: {discard.Message}";
                failures.Add(message);
                pending.Failure ??= message;
                i++;
            }
        }
        if (pending.Stop)
        {
            try { (host as IQuestLifecycleHost)?.StopQuest(quest); pending.Stop = false; }
            catch (Exception stop)
            {
                var message = $"{quest}: stop failed: {stop.Message}";
                failures.Add(message);
                pending.Failure ??= message;
            }
        }
        if (pending.Discards.Count == 0 && !pending.Stop) _pending.Remove(quest);
        return failures;
    }

    internal List<string> QueueRollback(string quest, IReadOnlyList<ScriptInstance> instances, IScriptHost host,
        IQuestLifecycleHost? lifecycle, int lifecycleAttached)
    {
        var pending = PendingFor(quest);
        for (var i = 0; i < instances.Count; i++)
        {
            instances[i].Detached = true;
            instances[i].Discarded = true;
            if (lifecycle is not null && i < lifecycleAttached) continue;
            pending.Discards.Add(instances[i]);
        }
        pending.Stop |= lifecycle is not null;
        return DrainPending(quest, host);
    }

    private PendingCleanup PendingFor(string quest)
    {
        if (!_pending.TryGetValue(quest, out var pending)) _pending[quest] = pending = new PendingCleanup();
        return pending;
    }
}
}
