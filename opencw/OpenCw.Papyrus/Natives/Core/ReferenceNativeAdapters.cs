namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;

public sealed record ActiveMagicEffect(string Target, string Source, string Effect, string ActorValue, double Magnitude, double RemainingSeconds, string Caster = "")
{
    internal long ApplicationId { get; init; }

    public int Index { get; init; } = -1;

    public bool Inactive { get; init; }

    public bool IsDisease { get; init; }

    public string? AddictionChemId { get; init; }

    public string? AddictionGroup { get; init; }

    public string? AddictionPhase { get; init; }
}

public delegate bool? EffectConditionTest(ActiveMagicEffect effect);
public delegate bool EffectKeyPredicate(string effectKey);

public sealed class ActiveMagicEffects
{
    private readonly List<ActiveMagicEffect> _effects = new();
    private double? _settledHours;
    private long _nextApplicationId;
    private readonly HashSet<long> _unannounced = new();
    public event Action<string, string>? Changed;
    private readonly Queue<ActiveMagicEffect> _applications = new();
    private readonly Queue<ActiveMagicEffect> _instantScripts = new();
    public long Generation { get; private set; }

    public void Delivered(string target, string source, string effect, string caster = "") =>
        _applications.Enqueue(new ActiveMagicEffect(target, source, effect, "", 0, 0, caster));

    public void DeliveredInstantScript(string target, string source, string effect, double magnitude = 0, string caster = "")
    {
        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(effect)) return;
        var entry = new ActiveMagicEffect(target, source, effect, "", double.IsFinite(magnitude) ? magnitude : 0, 0, caster);
        _instantScripts.Enqueue(entry);
        _applications.Enqueue(entry);
        Changed?.Invoke(target, "");
    }

    public IReadOnlyList<ActiveMagicEffect> TakeInstantScripts()
    {
        if (_instantScripts.Count == 0) return Array.Empty<ActiveMagicEffect>();
        var taken = _instantScripts.ToArray();
        _instantScripts.Clear();
        return taken;
    }

    public bool HasEffect(string target, string source, string effect) =>
        _effects.Any(e => Same(e.Target, target) && Same(e.Source, source) && Same(e.Effect, effect));

    public int DispelOnDeath(string target, EffectKeyPredicate persistsOnDeath)
    {
        ArgumentNullException.ThrowIfNull(persistsOnDeath);
        var removed = _effects.Where(e => Same(e.Target, target) && !persistsOnDeath(e.Effect)).ToArray();
        if (removed.Length == 0) return 0;
        _effects.RemoveAll(e => Same(e.Target, target) && !persistsOnDeath(e.Effect));
        Notify(removed);
        return removed.Length;
    }

    public IReadOnlyList<ActiveMagicEffect> TakeApplications()
    {
        if (_applications.Count == 0) return Array.Empty<ActiveMagicEffect>();
        var taken = _applications.ToArray();
        _applications.Clear();
        return taken;
    }

    private static bool Valid(ActiveMagicEffect effect) =>
        !string.IsNullOrWhiteSpace(effect.Target) && !string.IsNullOrWhiteSpace(effect.Source) &&
        !string.IsNullOrWhiteSpace(effect.Effect) && effect.ActorValue is not null &&
        double.IsFinite(effect.Magnitude) && double.IsFinite(effect.RemainingSeconds) && effect.RemainingSeconds > 0;

    public bool Apply(string target, string source, string effect, string actorValue, double magnitude, double durationSeconds, string caster = "",
        int index = -1, bool inactive = false)
    {
        var entry = new ActiveMagicEffect(target, source, effect, actorValue, magnitude, durationSeconds, caster) { Index = index, Inactive = inactive };
        if (!Valid(entry)) return false;
        var added = entry with { ApplicationId = ++_nextApplicationId };
        _effects.Add(added);
        if (inactive) _unannounced.Add(added.ApplicationId);
        Changed?.Invoke(target, actorValue);
        if (!inactive) _applications.Enqueue(added);
        return true;
    }

    public double Bonus(string target, string actorValue) => _effects
        .Where(e => !e.Inactive && Same(e.Target, target) && Same(e.ActorValue, actorValue)).Sum(e => e.Magnitude);

    public void Retest(EffectConditionTest holds)
    {
        List<ActiveMagicEffect>? changed = null;
        for (var i = 0; i < _effects.Count; i++)
        {
            var entry = _effects[i];
            if (entry.Index < 0 || holds(entry) is not { } met || met != entry.Inactive) continue;
            _effects[i] = entry with { Inactive = !met };
            (changed ??= []).Add(entry);
        }
        if (changed is null) return;
        Notify(changed);
        foreach (var entry in changed)
            if (entry.Inactive && _unannounced.Remove(entry.ApplicationId)) _applications.Enqueue(entry with { Inactive = false });
    }

    public bool ReplaceEffect(string target, string source, string effect, string actorValue, double magnitude, double durationSeconds, string caster = "",
        int index = -1, bool inactive = false)
    {
        var entry = new ActiveMagicEffect(target, source, effect, actorValue, magnitude, durationSeconds, caster) { Index = index, Inactive = inactive };
        if (!Valid(entry)) return false;
        DispelEffect(target, source, effect);
        return Apply(target, source, effect, actorValue, magnitude, durationSeconds, caster, index, inactive);
    }

    public int Dispel(string target, string source)
    {
        var removed = _effects.Where(e => Same(e.Target, target) && Same(e.Source, source)).ToArray();
        _effects.RemoveAll(e => Same(e.Target, target) && Same(e.Source, source));
        Notify(removed);
        return removed.Length;
    }

    public int DispelEffect(string target, string source, string effect)
    {
        var removed = _effects.Where(e => Same(e.Target, target) && Same(e.Source, source) && Same(e.Effect, effect)).ToArray();
        if (removed.Length == 0) return 0;
        _effects.RemoveAll(e => Same(e.Target, target) && Same(e.Source, source) && Same(e.Effect, effect));
        Notify(removed);
        return removed.Length;
    }

    public int DispelAll(string target, Func<string, bool> isSpell)
    {
        var removed = _effects.Where(e => Same(e.Target, target) && isSpell(e.Source)).ToArray();
        _effects.RemoveAll(e => removed.Contains(e));
        Notify(removed);
        return removed.Length;
    }

    public void Advance(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || _effects.Count == 0) return;
        List<ActiveMagicEffect>? expired = null;
        for (var i = _effects.Count - 1; i >= 0; i--)
        {
            var entry = _effects[i];
            if (entry.RemainingSeconds <= seconds)
            {
                expired ??= new List<ActiveMagicEffect>();
                expired.Add(entry);
                _effects.RemoveAt(i);
            }
            else _effects[i] = entry with { RemainingSeconds = entry.RemainingSeconds - seconds };
        }
        if (expired is not null) Notify(expired);
    }

    public void AdvanceTo(double gameHours, double timeScale)
    {
        if (!double.IsFinite(gameHours) || !double.IsFinite(timeScale) || timeScale <= 0) return;
        var last = _settledHours;
        _settledHours = gameHours;
        if (last is { } from) Advance((gameHours - from) * 3600 / timeScale);
    }

    public int Count => _effects.Count;

    public IReadOnlyList<ActiveMagicEffect> Capture() => _effects.Count == 0 ? Array.Empty<ActiveMagicEffect>() : _effects.Where(e => !e.Inactive).ToArray();

    public IReadOnlyList<ActiveMagicEffect> CaptureAll() => _effects.Count == 0 ? Array.Empty<ActiveMagicEffect>() : _effects.ToArray();

    public void Restore(IEnumerable<ActiveMagicEffect> effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        var restored = effects.ToArray();
        if (restored.Any(e => e is null || !Valid(e))) throw new ArgumentException("Invalid active magic effect", nameof(effects));
        for (var i = 0; i < restored.Length; i++)
            restored[i] = restored[i] with { ApplicationId = ++_nextApplicationId };
        var old = _effects.ToArray();
        _effects.Clear();
        _effects.AddRange(restored);
        _unannounced.Clear();
        _instantScripts.Clear();
        _settledHours = null;
        Generation++;
        Notify(old.Concat(restored));
    }

    public void Clear()
    {
        var old = _effects.ToArray();
        _effects.Clear();
        _unannounced.Clear();
        _applications.Clear();
        _instantScripts.Clear();
        _settledHours = null;
        Generation++;
        Notify(old);
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    private void Notify(IEnumerable<ActiveMagicEffect> effects)
    {
        foreach (var entry in effects) Changed?.Invoke(entry.Target, entry.ActorValue);
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;

public sealed record ResolvedMagicModifier(string Effect, string ActorValue, double Magnitude, double DurationSeconds)
{
    public int Index { get; init; } = -1;

    public bool Inactive { get; init; }
}

public delegate bool SpellDeliversToSelf(string spell);

public delegate (IReadOnlyList<ResolvedMagicModifier>? Modifiers, bool ImmediateDelivered) MagicEffectResolver(string source, string caster, string target);

public sealed class MagicEffectApplication(ActiveMagicEffects active, Func<string, string, string, IReadOnlyList<ResolvedMagicModifier>?> resolve, SpellDeliversToSelf? deliversToSelf = null)
{
    private MagicEffectResolver? _resolveDetailed;

    public static MagicEffectApplication WithImmediate(
        ActiveMagicEffects active,
        MagicEffectResolver resolve,
        SpellDeliversToSelf? deliversToSelf = null) =>
        new(active, (source, caster, target) => resolve(source, caster, target).Modifiers, deliversToSelf)
        {
            _resolveDetailed = resolve,
        };

    public bool Apply(string source, string caster, string target) => Apply(source, caster, target, out _);

    public bool Apply(string source, string caster, string target, out bool delivered)
    {
        delivered = false;
        if (string.IsNullOrWhiteSpace(target) && deliversToSelf?.Invoke(source) == true) target = caster;
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(caster) || string.IsNullOrWhiteSpace(target)) return false;
        IReadOnlyList<ResolvedMagicModifier>? effects;
        bool immediate = false;
        if (_resolveDetailed is { } detailed)
            (effects, immediate) = detailed(source, caster, target);
        else
            effects = resolve(source, caster, target);
        delivered = immediate;
        if (effects is null || effects.Count == 0 || effects.Any(e => e is null ||
            string.IsNullOrWhiteSpace(e.Effect) || e.ActorValue is null ||
            !double.IsFinite(e.Magnitude) || !double.IsFinite(e.DurationSeconds) || e.DurationSeconds <= 0)) return false;
        active.Dispel(target, source);
        foreach (var effect in effects)
            active.Apply(target, source, effect.Effect, effect.ActorValue, effect.Magnitude, effect.DurationSeconds, caster, effect.Index, effect.Inactive);
        delivered = true;
        return true;
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class EventRegistrations
{
    private readonly List<(ScriptInstance Receiver, string Kind, string Filter)> _entries = new();
    private readonly Dictionary<string, List<(ScriptInstance Receiver, string Kind, string Filter)>> _byKind = new(StringComparer.Ordinal);

    // Requires: a reached tracked stat stays due until its registration is delivered or replaced.
    private readonly Dictionary<(ScriptInstance Receiver, string Filter), long> _reached = new();

    private readonly Dictionary<(ScriptInstance Receiver, string Kind, string Filter), long> _stamps = new();
    private long _stamp;

    internal long? Stamp(ScriptInstance receiver, string kind, string filter) => _stamps.TryGetValue((receiver, kind, filter), out var stamp) ? stamp : null;

    public void MarkReached(ScriptInstance receiver, string filter, long value) => _reached.TryAdd((receiver, filter), value);

    public long? Reached(ScriptInstance receiver, string filter) => _reached.TryGetValue((receiver, filter), out var value) ? value : null;

    public int Count => _entries.Count(entry => !entry.Receiver.Detached);

    public IReadOnlyList<(ScriptInstance Receiver, string Kind, string Filter)> All =>
        _entries.Where(entry => !entry.Receiver.Detached).ToArray();

    internal bool HasKind(string kind) => _byKind.TryGetValue(kind, out var bucket) && bucket.Count > 0;

    public IReadOnlyList<(ScriptInstance Receiver, string Kind, string Filter)> Of(string kind)
    {
        if (!_byKind.TryGetValue(kind, out var bucket) || bucket.Count == 0)
            return Array.Empty<(ScriptInstance, string, string)>();
        List<(ScriptInstance Receiver, string Kind, string Filter)>? matches = null;
        for (var i = 0; i < bucket.Count; i++)
        {
            var entry = bucket[i];
            if (!entry.Receiver.Detached)
            {
                matches ??= new List<(ScriptInstance, string, string)>();
                matches.Add(entry);
            }
        }
        return matches is null ? Array.Empty<(ScriptInstance, string, string)>() : matches;
    }

    internal void CopyOf(string kind, List<(ScriptInstance Receiver, string Kind, string Filter)> destination)
    {
        destination.Clear();
        if (!_byKind.TryGetValue(kind, out var bucket) || bucket.Count == 0) return;
        for (var i = 0; i < bucket.Count; i++)
        {
            var entry = bucket[i];
            if (!entry.Receiver.Detached)
                destination.Add(entry);
        }
    }

    public void Add(ScriptInstance receiver, string kind, string filter)
    {
        // Requires: one threshold per tracked stat and script; a new one replaces the old.
        if (kind == ScriptEventNativeAdapters.TrackedStatsKind && _byKind.TryGetValue(kind, out var existingBucket) && existingBucket.Count > 0)
        {
            var stat = filter[..(filter.LastIndexOf('|') + 1)];
            if (stat.Length > 0)
            {
                var old = existingBucket.Where(entry => entry.Receiver == receiver && entry.Filter.LastIndexOf('|') + 1 == stat.Length && entry.Filter.StartsWith(stat, StringComparison.OrdinalIgnoreCase)).ToArray();
                foreach (var entry in old) Remove(entry.Receiver, entry.Kind, entry.Filter);
            }
        }
        var item = (receiver, kind, filter);
        if (!_entries.Contains(item))
        {
            _entries.Add(item);
            _stamps[item] = ++_stamp;
            if (!_byKind.TryGetValue(kind, out var bucket))
            {
                bucket = new List<(ScriptInstance, string, string)>();
                _byKind[kind] = bucket;
            }
            bucket.Add(item);
        }
    }

    public bool Remove(ScriptInstance receiver, string kind, string filter)
    {
        if (kind == ScriptEventNativeAdapters.TrackedStatsKind) _reached.Remove((receiver, filter));
        var item = (receiver, kind, filter);
        if (!_entries.Remove(item)) return false;
        _stamps.Remove(item);
        if (_byKind.TryGetValue(kind, out var bucket))
        {
            bucket.Remove(item);
            if (bucket.Count == 0) _byKind.Remove(kind);
        }
        return true;
    }

    public void Clear()
    {
        _entries.Clear();
        _byKind.Clear();
        _reached.Clear();
        _stamps.Clear();
    }
}

public readonly record struct ScheduledSingleUpdate
{
    public ScheduledSingleUpdate(ScriptInstance instance, double remaining)
    {
        Instance = instance;
        Remaining = remaining;
    }

    public ScriptInstance Instance { get; }
    public double Remaining { get; }
}

public sealed class ScriptUpdateQueue
{
    public const string UpdateHandler = "OnUpdate";
    public const string UpdateGameTimeHandler = "OnUpdateGameTime";
    public const int Capacity = 1024;

    private readonly List<(ScriptInstance Instance, double Due, long Sequence)> _updates = new();
    private readonly List<(ScriptInstance Instance, double Due, long Sequence)> _gameTimeUpdates = new();
    private readonly List<(ScriptInstance Instance, double Due, long Sequence)> _dueScratch = new();
    private bool _draining;
    private double _now;
    private double _gameNow;
    private long _sequence;

    public IReadOnlyList<ScriptInstance> Pending => _updates.Where(entry => !entry.Instance.Detached).Select(entry => entry.Instance).ToArray();

    public IReadOnlyList<ScriptInstance> PendingGameTime => _gameTimeUpdates.Where(entry => !entry.Instance.Detached).Select(entry => entry.Instance).ToArray();

    public IReadOnlyList<ScheduledSingleUpdate> Scheduled => _updates.Where(entry => !entry.Instance.Detached).Select(entry => new ScheduledSingleUpdate(entry.Instance, Math.Max(0, entry.Due - _now))).ToArray();

    public IReadOnlyList<ScheduledSingleUpdate> ScheduledGameTime => _gameTimeUpdates.Where(entry => !entry.Instance.Detached).Select(entry => new ScheduledSingleUpdate(entry.Instance, Math.Max(0, entry.Due - _gameNow))).ToArray();

    public bool Register(ScriptInstance instance) => Register(instance, 0);

    public bool Register(ScriptInstance instance, double interval) =>
        RegisterInto(_updates, instance, interval, _now);

    public bool RegisterGameTime(ScriptInstance instance) => RegisterGameTime(instance, 0);

    public bool RegisterGameTime(ScriptInstance instance, double interval) =>
        RegisterInto(_gameTimeUpdates, instance, interval, _gameNow);

    public bool Unregister(ScriptInstance instance) => UnregisterFrom(_updates, instance);

    public bool UnregisterGameTime(ScriptInstance instance) => UnregisterFrom(_gameTimeUpdates, instance);

    public void Clear()
    {
        _updates.Clear();
        _gameTimeUpdates.Clear();
    }

    public int Drain(IScriptHost host, double deltaSeconds = 0, double gameHours = 0)
    {
        Advance(ref _now, deltaSeconds);
        Advance(ref _gameNow, gameHours);
        return DrainFrom(host, _updates, _now, UpdateHandler)
            + DrainFrom(host, _gameTimeUpdates, _gameNow, UpdateGameTimeHandler);
    }

    private static void Advance(ref double now, double elapsed)
    {
        if (double.IsFinite(elapsed) && elapsed > 0 && double.IsFinite(now + elapsed)) now += elapsed;
    }

    private bool RegisterInto(List<(ScriptInstance Instance, double Due, long Sequence)> queue, ScriptInstance instance, double interval, double now)
    {
        if (instance.Detached) return true;
        if (!double.IsFinite(interval) || !double.IsFinite(now + Math.Max(0, interval))) return false;
        var existing = queue.FindIndex(entry => ReferenceEquals(entry.Instance, instance));
        if (existing >= 0)
        {
            queue[existing] = (instance, now + Math.Max(0, interval), queue[existing].Sequence);
            return true;
        }
        if (queue.Count >= Capacity) return false;
        queue.Add((instance, now + Math.Max(0, interval), _sequence++));
        return true;
    }

    private static bool UnregisterFrom(List<(ScriptInstance Instance, double Due, long Sequence)> queue, ScriptInstance instance)
    {
        var before = queue.Count;
        queue.RemoveAll(entry => ReferenceEquals(entry.Instance, instance));
        return queue.Count != before;
    }

    private int DrainFrom(IScriptHost host, List<(ScriptInstance Instance, double Due, long Sequence)> queue, double now, string handler)
    {
        if (queue.Count == 0) return 0;
        var useShared = !_draining;
        var scratch = useShared ? _dueScratch : new List<(ScriptInstance Instance, double Due, long Sequence)>();
        if (useShared) _draining = true;
        try
        {
            scratch.Clear();
            var write = 0;
            for (var i = 0; i < queue.Count; i++)
            {
                var entry = queue[i];
                if (entry.Instance.Detached)
                {
                    if (host.HasInstance(entry.Instance)) queue[write++] = entry;
                    continue;
                }
                if (entry.Due <= now)
                {
                    if (host.HasInstance(entry.Instance)) scratch.Add(entry);
                    continue;
                }
                queue[write++] = entry;
            }
            if (write < queue.Count) queue.RemoveRange(write, queue.Count - write);
            if (scratch.Count == 0) return 0;
            if (scratch.Count > 1)
                scratch.Sort(static (a, b) => a.Due != b.Due ? a.Due.CompareTo(b.Due) : a.Sequence.CompareTo(b.Sequence));
            var delivered = 0;
            for (var i = 0; i < scratch.Count; i++)
            {
                var entry = scratch[i];
                if (!entry.Instance.DefinesFunction(handler)) continue;
                var result = host.RunEvent(entry.Instance, handler);
                if (result.Completed || result.Reason == VmStopReason.Waiting) delivered++;
            }
            return delivered;
        }
        finally
        {
            scratch.Clear();
            if (useShared) _draining = false;
        }
    }
}

public sealed class EventRegistrationNativeAdapters(IScriptHost host, EvidenceGate gate, EventRegistrations registrations)
{
    public const string SystemKey = "system.event_registrations";

    private static readonly string[] Kinds = { "RemoteEvent", "HitEvent", "MagicEffectApplyEvent", "RadiationDamageEvent", "PlayerSleep", "PlayerWait", "PlayerTeleport" };

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "registrations are kept; Garden has no source for the event yet",
        NativeTargetKind.ScriptInstance, null,
        Kinds.SelectMany(kind => new[]
        {
            new NativeBinding.Native(NativeBinding.Family("event-registration", SystemKey, "ScriptObject", "RegisterFor" + kind), (receiver, arguments) => Change(receiver, arguments, kind, true)),
            new NativeBinding.Native(NativeBinding.Family("event-registration", SystemKey, "ScriptObject", "UnregisterFor" + kind), (receiver, arguments) => Change(receiver, arguments, kind, false)),
        }).ToArray());

    private PapyrusValue Change(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, string kind, bool add)
    {
        if (receiver.Reference is not ScriptInstance instance)
            return add && kind == "RemoteEvent" ? PapyrusValue.FromBool(false) : throw new InvalidOperationException("an event registration needs an attached script as receiver");
        if (kind == "RemoteEvent")
        {
            if (instance.Detached || arguments.Count < 2
                || arguments[0].Kind != PapyrusValueKind.Object || arguments[0].Reference is null
                || arguments[1].Kind != PapyrusValueKind.String || string.IsNullOrWhiteSpace(arguments[1].Text))
                return add ? PapyrusValue.FromBool(false) : PapyrusValue.None;
        }
        var filter = string.Join("|", arguments.Select(Describe));
        if (add) registrations.Add(instance, kind, filter);
        else registrations.Remove(instance, kind, filter);
        return add && kind == "RemoteEvent" ? PapyrusValue.FromBool(true) : PapyrusValue.None;
    }

    private static string Describe(PapyrusValue value) => value.Kind switch
    {
        PapyrusValueKind.Object => value.Reference switch { EngineObjectReference engine => engine.Identity, ScriptInstance script => script.Owner?.Key ?? script.ScriptName, _ => "?" },
        PapyrusValueKind.None => "none",
        PapyrusValueKind.Int => value.Integer.ToString(),
        PapyrusValueKind.Float => value.Real.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        PapyrusValueKind.Bool => value.Flag ? "true" : "false",
        PapyrusValueKind.String => value.Text ?? "",
        _ => "?",
    };
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class ReferenceTimerNativeAdapters(IScriptHost host, EvidenceGate gate, ScriptTimers timers, ScriptTimers? gameTimers = null)
{
    public const string SystemKey = "system.reftimers";
    public static readonly GameplayNativeFamily StartFamily =
        NativeBinding.Family("reftimers", SystemKey, "ScriptObject", "StartTimer");
    public static readonly GameplayNativeFamily CancelFamily =
        NativeBinding.Family("reftimers", SystemKey, "ScriptObject", "CancelTimer");

    public static readonly GameplayNativeFamily StartGameTimeFamily =
        NativeBinding.Family("reftimers", SystemKey, "ScriptObject", "StartTimerGameTime");
    public static readonly GameplayNativeFamily CancelGameTimeFamily =
        NativeBinding.Family("reftimers", SystemKey, "ScriptObject", "CancelTimerGameTime");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the per-script timer table",
        NativeTargetKind.ScriptInstance, null, Natives());

    private NativeBinding.Native[] Natives()
    {
        var natives = new List<NativeBinding.Native> { new(StartFamily, (r, a) => Start(timers, r, a)), new(CancelFamily, (r, a) => Cancel(timers, r, a)) };
        if (gameTimers is not null)
        {
            natives.Add(new(StartGameTimeFamily, (r, a) => Start(gameTimers, r, a, gameTime: true)));
            natives.Add(new(CancelGameTimeFamily, (r, a) => Cancel(gameTimers, r, a)));
        }
        return natives.ToArray();
    }

    private static PapyrusValue Start(ScriptTimers timers, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, bool gameTime = false)
    {
        var instance = InstanceOf(receiver);
        if (arguments.Count is < 1 or > 2 || !IsNumber(arguments[0]) || (arguments.Count == 2 && arguments[1].Kind != PapyrusValueKind.Int))
            throw new InvalidOperationException("StartTimer takes a float interval and an optional int timer id");
        var interval = arguments[0].Kind == PapyrusValueKind.Int ? arguments[0].Integer : arguments[0].Real;
        var id = arguments.Count == 2 ? (int)arguments[1].Integer : 0;
        if (gameTime && double.IsFinite(interval)) interval = Math.Max(ScriptTimers.MinGameTimeHours, interval);
        if (!timers.Start(instance, interval, id))
            throw new InvalidOperationException("the timer interval is not finite or the timer table is full");
        return PapyrusValue.None;
    }

    private static PapyrusValue Cancel(ScriptTimers timers, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var instance = InstanceOf(receiver);
        if (arguments.Count > 1 || (arguments.Count == 1 && arguments[0].Kind != PapyrusValueKind.Int))
            throw new InvalidOperationException("CancelTimer takes an optional int timer id");
        timers.Cancel(instance, arguments.Count == 1 ? (int)arguments[0].Integer : 0);
        return PapyrusValue.None;
    }

    private static bool IsNumber(PapyrusValue value) => value.Kind is PapyrusValueKind.Float or PapyrusValueKind.Int;

    private static ScriptInstance InstanceOf(PapyrusValue receiver) =>
        receiver.Reference as ScriptInstance ?? throw new InvalidOperationException("the receiver is not an attached script");
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class SceneNativeAdapters(
    IScriptHost host,
    EvidenceGate gate,
    SceneRuntime scenes,
    ISceneWorld world,
    Action<string> log,
    Func<string, int, string?>? resolveAlias = null)
{
    public const string SystemKey = "system.scene";

    public static readonly NativeId StartNative = new("Scene", "Start");
    public static readonly NativeId SayNative = new("ObjectReference", "Say");
    public static readonly NativeId SayCustomNative = new("ObjectReference", "SayCustom");

    private static readonly string[] SceneFunctions = { "Start", "ForceStart", "Stop", "IsPlaying", "GetOwningQuest" };

    public AdapterReport Bind()
    {
        gate.Gate(SystemKey);
        var outcomes = new List<AdapterOutcome>();
        foreach (var function in SceneFunctions)
        {
            var name = function;
            outcomes.Add(Register(new NativeId("Scene", name), (receiver, arguments) => Scene(name, receiver, arguments)));
        }
        outcomes.Add(Register(SayNative, Say));
        outcomes.Add(Register(SayCustomNative, SayCustom));
        var bound = outcomes.FindAll(outcome => outcome.State == AdapterState.Bound).Count;
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }

    private AdapterOutcome Register(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> handler)
    {
        var family = new GameplayNativeFamily("scene", "Garden.Scene", SystemKey, native);
        return host.TryRegisterNative(native, handler, NativeTargetKind.EngineObject)
            ? new AdapterOutcome(family, AdapterState.Bound, "bound to the scene runtime")
            : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved");
    }

    internal static string FormKeyOf(PapyrusValue value)
    {
        if (value.Kind != PapyrusValueKind.Object || value.Reference is not EngineObjectReference reference)
            throw new InvalidOperationException("the value is not a form");
        if (reference.Owner is { } owner)
            return owner.Kind == PapyrusOwnerKind.Form ? owner.BaseFormKey : throw new InvalidOperationException($"the value owner kind {owner.Kind} is not a form");
        if (!reference.Identity.Contains(':') || reference.Identity.Contains('#'))
            throw new InvalidOperationException("the value identity is not a form key");
        return reference.Identity;
    }

    private PapyrusValue Scene(string function, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException($"Scene.{function} takes no arguments");
        var scene = FormKeyOf(receiver);
        switch (function)
        {
            case "Stop":
                scenes.Stop(scene);
                return PapyrusValue.None;
            case "IsPlaying":
                return PapyrusValue.FromBool(scenes.IsPlaying(scene));
            case "GetOwningQuest":
                return scenes.QuestOf(scene) is { } quest ? PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(quest))) : PapyrusValue.None;
        }
        var result = scenes.Start(scene, force: function == "ForceStart");
        log($"Scene.{function} {result.Outcome}: {result.Detail}");
        return PapyrusValue.None;
    }

    // Invariant: a target that names no reference leaves the line unaimed; it never stops the line.
    private string? TargetKey(IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count <= 3 || arguments[3].Kind != PapyrusValueKind.Object) return null;
        try { return NativeReferenceKeys.RefKey(arguments[3], resolveAlias); }
        catch (InvalidOperationException) { return null; }
    }

    private PapyrusValue SayCustom(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 4) throw new InvalidOperationException("ObjectReference.SayCustom takes a keyword and up to three more arguments");
        var keyword = arguments[0].Kind == PapyrusValueKind.Object ? FormKeyOf(arguments[0]) : string.Empty;
        var speaker = arguments.Count > 1 && arguments[1].Kind == PapyrusValueKind.Object
            ? NativeReferenceKeys.RefKey(arguments[1], resolveAlias)
            : NativeReferenceKeys.RefKey(receiver, resolveAlias);
        var inPlayersHead = arguments.Count > 2 && arguments[2].Flag;
        var context = inPlayersHead ? $"ObjectReference.SayCustom (in player head) keyword {keyword}" : $"ObjectReference.SayCustom keyword {keyword}";
        using var aimed = OpenCommonwealth.Services.Dialogue.DialogueAim.At(TargetKey(arguments));
        var result = world.SpeakCustom(context, keyword, speaker, inPlayersHead);
        log($"ObjectReference.SayCustom {speaker} keyword={keyword} inHead={inPlayersHead} {result.Status} seconds={result.Seconds:F2} {result.Detail}");
        return PapyrusValue.None;
    }

    private PapyrusValue Say(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 4) throw new InvalidOperationException("ObjectReference.Say takes a topic and up to three more arguments");
        var topic = FormKeyOf(arguments[0]);
        var speaker = arguments.Count > 1 && arguments[1].Kind == PapyrusValueKind.Object
            ? NativeReferenceKeys.RefKey(arguments[1], resolveAlias)
            : NativeReferenceKeys.RefKey(receiver, resolveAlias);
        var inPlayersHead = arguments.Count > 2 && arguments[2].Flag;
        var context = inPlayersHead ? $"ObjectReference.Say (in player head) topic {topic}" : $"ObjectReference.Say topic {topic}";
        using var aimed = OpenCommonwealth.Services.Dialogue.DialogueAim.At(TargetKey(arguments));
        var result = world.Speak(context, topic, speaker, inPlayersHead);
        log($"ObjectReference.Say {speaker} topic={topic} inHead={inPlayersHead} {result.Status} seconds={result.Seconds:F2} {result.Detail}");
        return PapyrusValue.None;
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class ReferenceLocationAndWorkshopNativeAdapters
{
    private readonly IScriptHost host;
    private readonly EvidenceGate gate;
    private readonly LocationRefTypeOverlay locations;
    private readonly IReferenceLocationWorkshopHost workshopHost;

    public ReferenceLocationAndWorkshopNativeAdapters(IScriptHost host, EvidenceGate gate, IReferenceLocationWorkshopHost workshopHost, LocationRefTypeOverlay locations)
    {
        this.host = host;
        this.gate = gate;
        this.locations = locations;
        this.workshopHost = workshopHost ?? throw new ArgumentNullException(nameof(workshopHost));
    }

    public ReferenceLocationAndWorkshopNativeAdapters(IScriptHost host, EvidenceGate gate, LocationRefTypeOverlay locations,
        Func<string, string, bool>? isWithinBuildableArea = null, Action<string>? log = null)
        : this(host, gate, new DelegateWorkshopHost(isWithinBuildableArea, log), locations) { }

    public const string SystemKey = NativeReferenceKeys.CoreSystemKey;
    public static readonly GameplayNativeFamily ClearFromOldLocationsFamily = NativeBinding.Family("reference-location", SystemKey, "ObjectReference", "ClearFromOldLocations");
    public static readonly GameplayNativeFamily SetLocRefTypeFamily = NativeBinding.Family("reference-location", SystemKey, "ObjectReference", "SetLocRefType");
    public static readonly GameplayNativeFamily IsWithinBuildableAreaFamily = NativeBinding.Family("reference-workshop", SystemKey, "ObjectReference", "IsWithinBuildableArea");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "runtime location reference types and workshop buildable area checks",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(ClearFromOldLocationsFamily, ClearFromOldLocations),
        new NativeBinding.Native(SetLocRefTypeFamily, SetLocRefType),
        new NativeBinding.Native(IsWithinBuildableAreaFamily, IsWithinBuildableArea));

    private PapyrusValue ClearFromOldLocations(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0)
            throw new InvalidOperationException("ObjectReference.ClearFromOldLocations takes no arguments");
        var refKey = NativeReferenceKeys.ObjectKey(receiver);
        locations.ClearFromOldLocations(refKey);
        workshopHost.Log($"ObjectReference.ClearFromOldLocations {refKey}");
        return PapyrusValue.None;
    }

    private PapyrusValue SetLocRefType(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 2)
            throw new InvalidOperationException("ObjectReference.SetLocRefType takes a location and a location reference type");
        var refKey = NativeReferenceKeys.ObjectKey(receiver);
        if (arguments[0].Kind == PapyrusValueKind.None)
            return PapyrusValue.None;
        var locationKey = NativeReferenceKeys.ObjectKey(arguments[0]);
        var refTypeKey = arguments[1].Kind == PapyrusValueKind.None ? null : NativeReferenceKeys.ObjectKey(arguments[1]);
        locations.SetLocRefType(refKey, locationKey, refTypeKey);
        workshopHost.Log($"ObjectReference.SetLocRefType {refKey} location={locationKey} refType={refTypeKey ?? "None"}");
        return PapyrusValue.None;
    }

    private PapyrusValue IsWithinBuildableArea(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1)
            throw new InvalidOperationException("ObjectReference.IsWithinBuildableArea takes one reference");
        if (arguments[0].Kind == PapyrusValueKind.None)
            return PapyrusValue.FromBool(false);
        var workshopKey = NativeReferenceKeys.ObjectKey(receiver);
        var targetKey = NativeReferenceKeys.ObjectKey(arguments[0]);
        return PapyrusValue.FromBool(workshopHost.IsWithinBuildableArea(workshopKey, targetKey));
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class UnsupportedNativeAdapters(IScriptHost host, EvidenceGate gate, Action<string> log)
{
    public const string SystemKey = "system.unsupported_natives";

    public static readonly IReadOnlyList<(string Script, string Function, string Missing, NativeTargetKind Kind)> Table =
        Array.Empty<(string, string, string, NativeTargetKind)>();

    public AdapterReport Bind() => Bind(Table);

    public AdapterReport Bind(IReadOnlyList<(string Script, string Function, string Missing, NativeTargetKind Kind)> natives)
    {
        gate.Gate(SystemKey);
        var outcomes = natives.Select(entry =>
        {
            var family = new GameplayNativeFamily("unsupported", "Garden.Missing", SystemKey, new NativeId(entry.Script, entry.Function));
            var message = $"{entry.Script}.{entry.Function} is not supported: Garden has no {entry.Missing}";
            PapyrusValue Refuse(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
            {
                log(message);
                throw new InvalidOperationException(message);
            }
            return host.TryRegisterNative(family.Native, Refuse, entry.Kind)
                ? new AdapterOutcome(family, AdapterState.Unsupported, message)
                : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved");
        }).ToList();
        return new AdapterReport(outcomes, 0, outcomes.Count);
    }
}
}
