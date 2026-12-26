using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Events;

/* Constraint: one collector for everything the engine announces to player-owned scripts; a new kind arrives as data, not as a named field on PapyrusRuntime. */
public sealed class PlayerSessionEvents
{
    public const string TeleportRegistrationKind = "PlayerTeleport";
    public const string MagicEffectApplyKind = "MagicEffectApplyEvent";
    public const string RadiationDamageKind = "RadiationDamageEvent";

    private readonly List<(ScriptInstance Receiver, string Kind, string Filter)> _targetedScratch = new();

    public ActiveMagicEffects? MagicEffects { get; init; }

    public Func<(bool External, bool Ingested)>? RadiationSource { get; init; }
    public Func<string, int, string?>? ResolveAlias { get; init; }
    public Func<string, string, bool>? FilterHolds { get; init; }
    public Func<string, EngineObjectReference>? HandleOf { get; init; }

    private readonly EventRegistrations registrations;
    private readonly Queue<(string Name, PapyrusValue Message)> _pending = new();
    private readonly Queue<(ScriptInstance Receiver, string Kind, string Filter, string Handler, PapyrusValue[] Arguments, long Stamp)> _held = new();

    public PlayerSessionEvents(EventRegistrations registrations) => this.registrations = registrations;
    private readonly List<(ScriptInstance Receiver, string Kind, string Filter)> _trackedScratch = new();
    private readonly Dictionary<string, (bool Valid, string Name, int Threshold)> _parsedThresholds = new(StringComparer.Ordinal);
    private bool _teleportPending;
    private bool _skipNextTeleport;
    private readonly List<long> _teleportRefused = new();

    public Func<string, long>? StatSource { get; set; }

    public void Raise(string name, PapyrusValue message = default) => _pending.Enqueue((name, message));

    public void RaisePlayerTeleport(long frame) => _teleportPending = true;

    /* Constraint: the skip is held until the save restore's own travel raises its teleport, however many frames the deferred arrival takes; Drain consumes it exactly there. */
    public void SkipNextPlayerTeleport() => _skipNextTeleport = true;

    public void ConsumeSkipPlayerTeleport() => _skipNextTeleport = false;

    public int Drain(IScriptHost host, long frame)
    {
        var sent = DrainHeld(host) + DrainPending(host) + DrainTeleport(host) + DrainRadiation(host) + DrainMagicEffects(host);
        // Requires: tracked stats go last, so the other player events take a starting script's queue slots first.
        return sent + DrainTrackedStats(host);
    }

    public void StatChanged(string stat)
    {
        if (StatSource is not { } source) return;
        foreach (var (receiver, _, filter) in registrations.Of(ScriptEventNativeAdapters.TrackedStatsKind))
        {
            if (!TryThreshold(filter, out var name, out var threshold) || !name.Equals(stat, StringComparison.OrdinalIgnoreCase)) continue;
            var value = source(name);
            if (value > 0 && value >= threshold) registrations.MarkReached(receiver, filter, value);
        }
    }

    private static bool TryThreshold(string filter, out string name, out int threshold)
    {
        var split = filter.LastIndexOf('|');
        name = split < 0 ? string.Empty : filter[..split];
        threshold = 0;
        return split >= 0 && int.TryParse(filter.AsSpan(split + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out threshold);
    }

    private int DrainTeleport(IScriptHost host)
    {
        var announced = _teleportPending && !_skipNextTeleport;
        if (_teleportPending) _skipNextTeleport = false;
        _teleportPending = false;
        if (!announced && _teleportRefused.Count == 0) return 0;
        var retry = _teleportRefused.ToArray();
        _teleportRefused.Clear();
        var sent = 0;
        foreach (var (receiver, kind, filter) in registrations.Of(TeleportRegistrationKind))
        {
            var stamp = registrations.Stamp(receiver, kind, filter) ?? 0;
            if (!announced && !retry.Contains(stamp)) continue;
            var result = host.RunEvent(receiver, "OnPlayerTeleport");
            if (result.Completed || result.Reason == VmStopReason.Waiting) sent++;
            else if (receiver.Lifecycle == ScriptLifecycle.Initializing) _teleportRefused.Add(stamp);
        }
        return sent;
    }

    private bool TryThresholdCached(string filter, out string name, out int threshold)
    {
        if (_parsedThresholds.TryGetValue(filter, out var cached))
        {
            name = cached.Name;
            threshold = cached.Threshold;
            return cached.Valid;
        }
        var valid = TryThreshold(filter, out name, out threshold);
        _parsedThresholds[filter] = (valid, name, threshold);
        return valid;
    }

    private int DrainTrackedStats(IScriptHost host)
    {
        if (StatSource is not { } stat || !registrations.HasKind(ScriptEventNativeAdapters.TrackedStatsKind))
        {
            _trackedScratch.Clear();
            return 0;
        }
        registrations.CopyOf(ScriptEventNativeAdapters.TrackedStatsKind, _trackedScratch);
        if (_trackedScratch.Count == 0) return 0;
        var sent = 0;
        for (var i = 0; i < _trackedScratch.Count; i++)
        {
            var (receiver, kind, filter) = _trackedScratch[i];
            if (!TryThresholdCached(filter, out var name, out var threshold)) continue;
            var value = registrations.Reached(receiver, filter) ?? stat(name);
            if (value <= 0 || value < threshold) continue;
            // Requires: one shot, removed before the handler runs because the handler registers again.
            // An earlier handler may have replaced or unregistered this snapshot entry.
            if (!registrations.Remove(receiver, kind, filter)) continue;
            var result = host.RunEvent(receiver, "OnTrackedStatsEvent", PapyrusValue.FromString(name), PapyrusValue.FromInt((int)Math.Min(value, int.MaxValue)));
            if (result.Completed || result.Reason == VmStopReason.Waiting) sent++;
            // Still in OnInit with a full event queue: stay registered for a later drain.
            else if (receiver.Lifecycle == ScriptLifecycle.Initializing)
            {
                registrations.Add(receiver, kind, filter);
                registrations.MarkReached(receiver, filter, value);
            }
        }
        return sent;
    }

    private int DrainPending(IScriptHost host)
    {
        var sent = 0;
        for (var left = _pending.Count; left > 0; left--)
        {
            var (name, message) = _pending.Dequeue();
            foreach (var (receiver, kind, filter) in registrations.Of(ScriptEventNativeAdapters.TutorialKind))
            {
                if (!string.Equals(filter, name, StringComparison.OrdinalIgnoreCase)) continue;
                // Requires: removed before the handler runs, because the handler registers again.
                registrations.Remove(receiver, kind, filter);
                var result = host.RunEvent(receiver, "OnTutorialEvent", PapyrusValue.FromString(name), message);
                if (result.Completed || result.Reason == VmStopReason.Waiting) sent++;
                else registrations.Add(receiver, kind, filter);
            }
        }
        return sent;
    }

    public void Clear()
    {
        _pending.Clear();
        _held.Clear();
        _teleportRefused.Clear();
        _ = RadiationSource?.Invoke();
        _teleportPending = false;
        _skipNextTeleport = false;
        MagicEffects?.TakeApplications();
    }

    private int DrainHeld(IScriptHost host)
    {
        var sent = 0;
        for (var left = _held.Count; left > 0; left--)
        {
            var (receiver, kind, filter, handler, arguments, stamp) = _held.Dequeue();
            if (registrations.Stamp(receiver, kind, filter) == stamp) sent += SendOnce(host, receiver, kind, filter, handler, arguments);
        }
        return sent;
    }

    private int DrainRadiation(IScriptHost host)
    {
        var (external, ingested) = RadiationSource?.Invoke() ?? default;
        return (external ? SendRadiation(host, ingested: false) : 0) + (ingested ? SendRadiation(host, ingested: true) : 0);
    }

    private int SendRadiation(IScriptHost host, bool ingested)
    {
        registrations.CopyOf(RadiationDamageKind, _targetedScratch);
        var sent = 0;
        foreach (var (receiver, kind, filter) in _targetedScratch)
        {
            if (!Names(filter.Split('|')[0], SceneRuntime.PlayerRefKey)) continue;
            sent += SendOnce(host, receiver, kind, filter, "OnRadiationDamage",
                PapyrusValue.FromObject(Handle(SceneRuntime.PlayerRefKey)), PapyrusValue.FromBool(ingested));
        }
        return sent;
    }

    private int DrainMagicEffects(IScriptHost host)
    {
        var sent = 0;
        foreach (var row in MagicEffects?.TakeApplications() ?? Array.Empty<ActiveMagicEffect>()) sent += SendMagicEffect(host, row);
        return sent;
    }

    private int SendMagicEffect(IScriptHost host, ActiveMagicEffect row)
    {
        registrations.CopyOf(MagicEffectApplyKind, _targetedScratch);
        var caster = row.Caster.Length > 0 ? row.Caster : row.Target;
        var sent = 0;
        foreach (var (receiver, kind, filter) in _targetedScratch)
        {
            var parts = filter.Split('|');
            if (!Names(parts[0], row.Target)) continue;
            var matched = parts.Length != 4 || Accepts(parts[1], caster) && Accepts(parts[2], row.Effect);
            if (parts.Length > 1 && matched == (parts[^1] == "false")) continue;
            sent += SendOnce(host, receiver, kind, filter, "OnMagicEffectApply",
                PapyrusValue.FromObject(Handle(row.Target)), PapyrusValue.FromObject(Handle(caster)),
                PapyrusValue.FromObject(new EngineObjectReference(row.Effect) { ScriptType = "MagicEffect" }));
        }
        return sent;
    }

    private int SendOnce(IScriptHost host, ScriptInstance receiver, string kind, string filter, string handler, params PapyrusValue[] arguments)
    {
        if (receiver.Lifecycle == ScriptLifecycle.NotInitialized || !host.HasInstance(receiver)) return 0;
        if (registrations.Stamp(receiver, kind, filter) is not { } current || _held.Any(held => held.Stamp == current)) return 0;
        registrations.Remove(receiver, kind, filter);
        var result = host.RunEvent(receiver, handler, arguments);
        if (result.Completed || result.Reason == VmStopReason.Waiting) return 1;
        if (receiver.Lifecycle == ScriptLifecycle.Initializing)
        {
            registrations.Add(receiver, kind, filter);
            _held.Enqueue((receiver, kind, filter, handler, arguments, registrations.Stamp(receiver, kind, filter)!.Value));
        }
        return 0;
    }

    private EngineObjectReference Handle(string refKey) =>
        HandleOf?.Invoke(refKey) ?? new EngineObjectReference(refKey) { ScriptType = "Actor" };

    private bool Names(string identity, string key) =>
        string.Equals(ReferenceDistanceEvents.RefKey(identity, ResolveAlias), key, StringComparison.OrdinalIgnoreCase);

    private bool Accepts(string filter, string item) =>
        filter == "none" || Names(filter, item) || FilterHolds?.Invoke(ScriptEventNativeAdapters.InventoryFilterKey(filter), item) == true;
}
