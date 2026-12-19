using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Events;

/* Constraint: one collector for everything the engine announces to player-owned scripts; a new kind arrives as data, not as a named field on PapyrusRuntime. */
public sealed class PlayerSessionEvents
{
    public const string TeleportRegistrationKind = "PlayerTeleport";

    private readonly EventRegistrations registrations;
    private readonly Queue<(string Name, PapyrusValue Message)> _pending = new();

    public PlayerSessionEvents(EventRegistrations registrations) => this.registrations = registrations;
    private readonly List<(ScriptInstance Receiver, string Kind, string Filter)> _trackedScratch = new();
    private readonly Dictionary<string, (bool Valid, string Name, int Threshold)> _parsedThresholds = new(StringComparer.Ordinal);
    private bool _teleportPending;
    private bool _skipNextTeleport;

    public Func<string, long>? StatSource { get; set; }

    public void Raise(string name, PapyrusValue message = default) => _pending.Enqueue((name, message));

    public void RaisePlayerTeleport(long frame) => _teleportPending = true;

    /* Constraint: the skip is held until the save restore's own travel raises its teleport, however many frames the deferred arrival takes; Drain consumes it exactly there. */
    public void SkipNextPlayerTeleport() => _skipNextTeleport = true;

    public void ConsumeSkipPlayerTeleport() => _skipNextTeleport = false;

    public int Drain(IScriptHost host, long frame)
    {
        var sent = DrainPending(host) + DrainTeleport(host);
        // Requires: tracked stats go last. They are retried when a starting script's queue is full; a teleport is not.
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
        if (!_teleportPending) return 0;
        _teleportPending = false;
        if (_skipNextTeleport)
        {
            _skipNextTeleport = false;
            return 0;
        }
        var sent = 0;
        foreach (var (receiver, _, _) in registrations.Of(TeleportRegistrationKind))
        {
            var result = host.RunEvent(receiver, "OnPlayerTeleport");
            if (result.Completed || result.Reason == VmStopReason.Waiting) sent++;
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
        if (StatSource is not { } stat) return 0;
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
        _teleportPending = false;
        _skipNextTeleport = false;
    }
}
