using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Events;

public sealed class ReferenceDistanceEvents(
    EventRegistrations registrations,
    Func<string, (double X, double Y, double Z)?> positionOf,
    Func<string, EngineObjectReference> handleOf,
    Action<string> log,
    Func<string, string, string, string, bool?>? sees = null)
{
    private const double PollSeconds = 0.25;
    private const string AliasPrefix = "alias:";
    private readonly HashSet<string> _unplaced = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(ScriptInstance Receiver, string Kind, string Filter)> _scratch = [];
    private double _wait;

    public int Deliver(IScriptHost host, Func<string, int, string?>? resolveAlias, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return 0;
        _wait -= seconds;
        if (_wait > 0) return 0;
        _wait = PollSeconds;
        return Deliver(host, resolveAlias, ScriptEventNativeAdapters.DistanceLessKind, "OnDistanceLessThan", closer: true)
            + Deliver(host, resolveAlias, ScriptEventNativeAdapters.DistanceGreaterKind, "OnDistanceGreaterThan", closer: false)
            + DeliverSight(host, resolveAlias, ScriptEventNativeAdapters.SightGainKind, "OnGainLOS", wanted: true)
            + DeliverSight(host, resolveAlias, ScriptEventNativeAdapters.SightLostKind, "OnLostLOS", wanted: false);
    }

    private int DeliverSight(IScriptHost host, Func<string, int, string?>? resolveAlias, string kind, string handler, bool wanted)
    {
        if (sees is null) return 0;
        registrations.CopyOf(kind, _scratch);
        if (_scratch.Count == 0) return 0;
        var sent = 0;
        for (int i = 0; i < _scratch.Count; i++)
        {
            var (receiver, _, filter) = _scratch[i];
            var parts = filter.Split('|');
            if (parts.Length is not (2 or 4)) continue;
            if (receiver.Lifecycle == ScriptLifecycle.NotInitialized || !host.HasInstance(receiver)) continue;
            if (RefKey(parts[0], resolveAlias) is not { } viewer || RefKey(parts[1], resolveAlias) is not { } target) continue;
            if (sees(viewer, target, parts.Length == 4 ? parts[2] : "", parts.Length == 4 ? parts[3] : "") != wanted) continue;
            registrations.Remove(receiver, kind, filter);
            host.RunEvent(receiver, handler, PapyrusValue.FromObject(handleOf(viewer)), PapyrusValue.FromObject(handleOf(target)));
            sent++;
        }
        return sent;
    }

    private int Deliver(IScriptHost host, Func<string, int, string?>? resolveAlias, string kind, string handler, bool closer)
    {
        registrations.CopyOf(kind, _scratch);
        if (_scratch.Count == 0) return 0;
        var sent = 0;
        for (int i = 0; i < _scratch.Count; i++)
        {
            var (receiver, _, filter) = _scratch[i];
            var parts = filter.Split('|');
            if (parts.Length != 3 || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var limit)) continue;
            if (receiver.Lifecycle == ScriptLifecycle.NotInitialized || !host.HasInstance(receiver)) continue;
            if (RefKey(parts[0], resolveAlias) is not { } first || RefKey(parts[1], resolveAlias) is not { } second) continue;
            if (Position(first) is not { } a || Position(second) is not { } b) continue;
            var distance = Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
            if (!double.IsFinite(limit) || !double.IsFinite(distance)) continue;
            if (closer ? distance >= limit : distance <= limit) continue;
            registrations.Remove(receiver, kind, filter);
            host.RunEvent(receiver, handler, PapyrusValue.FromObject(handleOf(first)), PapyrusValue.FromObject(handleOf(second)),
                PapyrusValue.FromFloat(distance));
            sent++;
        }
        return sent;
    }

    private (double X, double Y, double Z)? Position(string refKey)
    {
        var position = positionOf(refKey);
        if (position is null && _unplaced.Add(refKey)) log($"[Papyrus] distance event waits: no position for {refKey}");
        return position;
    }

    internal static string? RefKey(string identity, Func<string, int, string?>? resolveAlias)
    {
        if (!identity.StartsWith(AliasPrefix, StringComparison.OrdinalIgnoreCase))
            return ScriptEventNativeAdapters.InventoryFilterKey(identity);
        var hash = identity.IndexOf('#');
        return hash > AliasPrefix.Length && int.TryParse(identity[(hash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var alias)
            ? resolveAlias?.Invoke(identity[AliasPrefix.Length..hash], alias)
            : null;
    }
}
