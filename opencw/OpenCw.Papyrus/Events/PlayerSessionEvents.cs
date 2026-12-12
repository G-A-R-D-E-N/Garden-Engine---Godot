using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Events;

/* Constraint: one collector for everything the engine announces to player-owned scripts; a new kind arrives as data, not as a named field on PapyrusRuntime. */
public sealed class PlayerSessionEvents(EventRegistrations registrations)
{
    public const string TeleportRegistrationKind = "PlayerTeleport";

    private readonly Queue<(string Name, PapyrusValue Message)> _pending = new();
    private bool _teleportPending;
    private bool _skipNextTeleport;

    public void Raise(string name, PapyrusValue message = default) => _pending.Enqueue((name, message));

    public void RaisePlayerTeleport(long frame) => _teleportPending = true;

    /* Constraint: the skip is held until the save restore's own travel raises its teleport, however many frames the deferred arrival takes; Drain consumes it exactly there. */
    public void SkipNextPlayerTeleport() => _skipNextTeleport = true;

    public void ConsumeSkipPlayerTeleport() => _skipNextTeleport = false;

    public int Drain(IScriptHost host, long frame)
    {
        var sent = DrainPending(host);
        if (!_teleportPending) return sent;
        _teleportPending = false;
        if (_skipNextTeleport)
        {
            _skipNextTeleport = false;
            return sent;
        }
        foreach (var (receiver, _, _) in registrations.Of(TeleportRegistrationKind))
        {
            var result = host.RunEvent(receiver, "OnPlayerTeleport");
            if (result.Completed || result.Reason == VmStopReason.Waiting) sent++;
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
