namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public enum LifecycleTransition
{
    CellLoaded,
    Loaded,
    Unloaded,
    CellAttached,
    CellDetached,
}

public sealed record LifecycleOutcome(
    PapyrusOwnerId Owner,
    LifecycleTransition Transition,
    string? EventName,
    bool Delivered,
    bool Parked,
    string? Reason);

public sealed record LifecycleReport(
    IReadOnlyList<LifecycleOutcome> Outcomes,
    int Delivered,
    int Parked,
    int UnloadedUncertainty)
{
    public string ToReport()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture,
            $"transitions={Outcomes.Count} delivered={Delivered} parked={Parked} unloaded-uncertainty={UnloadedUncertainty}\n");
        foreach (var outcome in Outcomes)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"  {outcome.Owner.Key} {outcome.Transition.ToString().ToLowerInvariant()} event={outcome.EventName} delivered={outcome.Delivered} parked={outcome.Parked} {outcome.Reason}\n");
        }
        return text.ToString();
    }
}

public sealed class ReferenceLifecycle
{
    public const string UnloadedKey = "event.reference.unloaded";
    public const string LifecycleKey = "event.reference.lifecycle";

    public static readonly IReadOnlyList<LifecycleTransition> UnloadOrder =
        new[] { LifecycleTransition.CellDetached, LifecycleTransition.Unloaded };

    public static readonly IReadOnlyList<LifecycleTransition> LoadOrder =
        new[] { LifecycleTransition.CellLoaded, LifecycleTransition.CellAttached, LifecycleTransition.Loaded };

    private readonly Func<string, PapyrusOwnerId, PapyrusValue[], EventBatch> _send;

    public ReferenceLifecycle(PapyrusEventBridge bridge, EvidenceGate gate,
        Func<string, PapyrusOwnerId, PapyrusValue[], EventBatch>? send = null)
    {
        _send = send ?? ((name, owner, arguments) => bridge.Send(new EngineEvent(name, arguments, owner)));
    }

    public int Delivered { get; private set; }

    public int Parked { get; private set; }

    public int UnloadedUncertainty { get; private set; }

    public LifecycleReport Report(IEnumerable<LifecycleOutcome> outcomes)
    {
        var list = outcomes.ToList();
        return new LifecycleReport(list, list.Count(outcome => outcome.Delivered),
            list.Count(outcome => outcome.Parked), UnloadedUncertainty);
    }

    public LifecycleOutcome Transition(PapyrusOwnerId owner, LifecycleTransition transition)
    {
        if (transition == LifecycleTransition.Unloaded)
        {
            return Unload(owner);
        }

        var eventName = transition switch
        {
            LifecycleTransition.CellLoaded => "OnCellLoad",
            LifecycleTransition.Loaded => "OnLoad",
            LifecycleTransition.CellAttached => "OnCellAttach",
            _ => "OnCellDetach",
        };

        var batch = _send(eventName, owner, Array.Empty<PapyrusValue>());
        var delivered = batch.Delivered > 0;
        if (delivered)
        {
            Delivered++;
        }
        return new LifecycleOutcome(owner, transition, eventName, delivered, false,
            delivered ? null : batch.Outcomes.FirstOrDefault()?.Result.ToString());
    }

    public IReadOnlyList<LifecycleOutcome> TransitionUnload(IEnumerable<PapyrusOwnerId> owners) =>
        TransitionOrdered(owners, UnloadOrder);

    public IReadOnlyList<LifecycleOutcome> TransitionLoad(IEnumerable<PapyrusOwnerId> owners) =>
        TransitionOrdered(owners, LoadOrder);

    public IReadOnlyList<LifecycleOutcome> TransitionCell(IEnumerable<PapyrusOwnerId> leaving, IEnumerable<PapyrusOwnerId> entering)
    {
        var outcomes = new List<LifecycleOutcome>();
        outcomes.AddRange(TransitionUnload(leaving));
        outcomes.AddRange(TransitionLoad(entering));
        return outcomes;
    }

    private IReadOnlyList<LifecycleOutcome> TransitionOrdered(IEnumerable<PapyrusOwnerId> owners, IReadOnlyList<LifecycleTransition> order)
    {
        var sorted = owners.Distinct().OrderBy(owner => owner.Key, StringComparer.Ordinal).ToArray();
        var outcomes = new List<LifecycleOutcome>(sorted.Length * order.Count);
        foreach (var transition in order)
            foreach (var owner in sorted)
                outcomes.Add(Transition(owner, transition));
        return outcomes;
    }

    private LifecycleOutcome Unload(PapyrusOwnerId owner)
    {
        var batch = _send("OnUnload", owner, Array.Empty<PapyrusValue>());
        var delivered = batch.Delivered > 0;
        if (delivered) Delivered++;
        return new LifecycleOutcome(owner, LifecycleTransition.Unloaded, "OnUnload", delivered, false,
            delivered ? null : batch.Outcomes.FirstOrDefault()?.Result.ToString());
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;

public sealed record ScriptRegistration(string EventName)
{
    public static ScriptRegistration ForCustomEvent(string eventName) =>
        new(string.IsNullOrWhiteSpace(eventName)
            ? throw new ArgumentException("an event registration needs a name", nameof(eventName))
            : eventName);
}

public sealed record ScriptRegistrationEntry(long Handle, PapyrusOwnerId Owner, ScriptRegistration Registration);

public sealed class ScriptRegistrationRegistry
{
    private readonly List<ScriptRegistrationEntry> _entries = new();
    private readonly Dictionary<long, ScriptRegistrationEntry> _byHandle = new();
    private long _nextHandle = 1;

    public int Count => _entries.Count;

    public IReadOnlyList<ScriptRegistrationEntry> Entries => _entries;

    public ScriptRegistrationEntry Register(PapyrusOwnerId owner, ScriptRegistration registration)
    {
        var entry = new ScriptRegistrationEntry(_nextHandle++, owner, registration);
        _entries.Add(entry);
        _byHandle[entry.Handle] = entry;
        return entry;
    }

    public bool Unregister(long handle)
    {
        if (!_byHandle.Remove(handle, out var entry))
        {
            return false;
        }
        _entries.Remove(entry);
        return true;
    }

    public IReadOnlyList<ScriptRegistrationEntry> MatchCustomEvent(string eventName) =>
        _entries.Where(entry => string.Equals(entry.Registration.EventName, eventName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.Handle)
            .ToList();
}
}

namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class ScriptTimers
{
    public const int Capacity = 1024;
    public const double MinRealTimeSeconds = 0.033;
    public const double MaxRealTimeSeconds = 86_400.0;
    public const double MaxWaitSeconds = 86_400.0;
    public const double MinGameTimeHours = 1.0 / 30.0;
    public const string HandlerName = "OnTimer";
    public const string GameTimeHandlerName = "OnTimerGameTime";

    private readonly record struct Pending(ScriptInstance Instance, int Id, double Due, long Sequence);

    private readonly string _handler;
    private readonly List<Pending> _timers = new();
    private double _now;
    private long _sequence;

    public ScriptTimers(string handler = HandlerName) => _handler = handler;

    public int Count => _timers.Count;

    public IReadOnlyList<(ScriptInstance Instance, int Id, double Remaining)> Scheduled =>
        _timers.Where(timer => !timer.Instance.Discarded && !timer.Instance.Closed).OrderBy(timer => timer.Sequence).Select(timer => (timer.Instance, timer.Id, Math.Max(0, timer.Due - _now))).ToArray();

    public static double ClampRealTimeDelay(double seconds) =>
        seconds > 0.0 ? Math.Clamp(seconds, MinRealTimeSeconds, MaxRealTimeSeconds) : MinRealTimeSeconds;

    public static double ClampWaitSeconds(double seconds) =>
        !double.IsFinite(seconds)
            ? (double.IsPositiveInfinity(seconds) ? MaxWaitSeconds : 0.0)
            : seconds > 0.0 ? Math.Min(seconds, MaxWaitSeconds) : 0.0;

    public bool Start(ScriptInstance instance, double interval, int id)
    {
        if (!double.IsFinite(interval)) return false;
        var delay = string.Equals(_handler, GameTimeHandlerName, StringComparison.Ordinal)
            ? Math.Max(MinGameTimeHours, interval)
            : ClampRealTimeDelay(interval);
        return Schedule(instance, delay, id);
    }

    public bool Restore(ScriptInstance instance, double remaining, int id)
    {
        if (!double.IsFinite(remaining) || remaining < 0.0) return false;
        return Schedule(instance, remaining, id);
    }

    private bool Schedule(ScriptInstance instance, double delay, int id)
    {
        if (!double.IsFinite(_now + delay)) return false;
        var replaced = _timers.RemoveAll(timer => ReferenceEquals(timer.Instance, instance) && timer.Id == id) > 0;
        if (!replaced && _timers.Count >= Capacity)
        {
            _timers.RemoveAll(timer => timer.Instance.Discarded);
            if (_timers.Count >= Capacity) return false;
        }
        _timers.Add(new Pending(instance, id, _now + delay, _sequence++));
        return true;
    }

    public bool Cancel(ScriptInstance instance, int id) =>
        _timers.RemoveAll(timer => ReferenceEquals(timer.Instance, instance) && timer.Id == id) > 0;

    public IReadOnlyList<(ScriptInstance Instance, int Id)> Advance(double seconds)
    {
        AddElapsed(seconds);
        var due = _timers.Where(timer => timer.Due <= _now).OrderBy(timer => timer.Due).ThenBy(timer => timer.Sequence)
            .Select(timer => (timer.Instance, timer.Id)).ToList();
        _timers.RemoveAll(timer => timer.Due <= _now);
        return due;
    }

    private void AddElapsed(double seconds)
    {
        if (double.IsFinite(seconds) && seconds > 0 && double.IsFinite(_now + seconds)) _now += seconds;
    }

    public int Skipped { get; private set; }

    public int Refused { get; private set; }

    public int Deliver(IScriptHost host, double seconds)
    {
        AddElapsed(seconds);
        var limit = _sequence;
        var delivered = 0;
        while (TakeDue(limit) is { } due)
        {
            if (due.Instance.Detached || !host.HasInstance(due.Instance) || !due.Instance.DefinesFunction(_handler))
            {
                Skipped++;
                continue;
            }
            var result = host.RunEvent(due.Instance, _handler, PapyrusValue.FromInt(due.Id));
            if (result.Completed || result.Reason == VmStopReason.Waiting) delivered++;
            else Refused++;
        }
        return delivered;
    }

    private Pending? TakeDue(long limit)
    {
        var best = -1;
        for (var i = 0; i < _timers.Count; i++)
        {
            var timer = _timers[i];
            if (timer.Due > _now || timer.Sequence >= limit) continue;
            if (best < 0 || timer.Due < _timers[best].Due || (timer.Due == _timers[best].Due && timer.Sequence < _timers[best].Sequence)) best = i;
        }
        if (best < 0) return null;
        var found = _timers[best];
        _timers.RemoveAt(best);
        return found;
    }

    public void Clear() => _timers.Clear();
}
}
