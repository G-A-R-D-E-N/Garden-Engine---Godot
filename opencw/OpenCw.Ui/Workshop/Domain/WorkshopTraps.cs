using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Workshop;

public enum WorkshopTrapKind
{
    None,
    PressurePlate,
    Tripwire,
    LaserTripwire,
    Flamethrower,
    TeslaArc,
    SpikeTrap,
    RadiationTrap,
    SpringTrap,
}

public enum WorkshopTrapState
{
    Disarmed,
    Armed,
    Triggered,
    Broken,
}

public sealed record WorkshopTrapSpec(
    string Token,
    WorkshopTrapKind Kind,
    double X,
    double Y,
    double Z,
    double TriggerRadiusMeters,
    bool RequiresPower,
    double Damage,
    int StaggerMagnitude,
    double ResetSeconds,
    bool SingleUse = false,
    string? LinkedTrapToken = null);

public sealed record TrapActorSample(string RefKey, double X, double Y, double Z, bool Alive = true);

public sealed record WorkshopTrapActivation(
    string TrapToken,
    WorkshopTrapKind Kind,
    double X,
    double Y,
    double Z,
    double Damage,
    int StaggerMagnitude,
    IReadOnlyList<string> HitActorKeys,
    bool RequiresRepair);

public static class WorkshopTrapClassifier
{
    private static readonly (string Marker, WorkshopTrapKind Kind)[] Rules =
    [
        ("LaserTripwire", WorkshopTrapKind.LaserTripwire),
        ("Tripwire", WorkshopTrapKind.Tripwire),
        ("PressurePlate", WorkshopTrapKind.PressurePlate),
        ("Flamethrower", WorkshopTrapKind.Flamethrower),
        ("FlameTrap", WorkshopTrapKind.Flamethrower),
        ("TeslaArc", WorkshopTrapKind.TeslaArc),
        ("Tesla Arc", WorkshopTrapKind.TeslaArc),
        ("TeslaTrap", WorkshopTrapKind.TeslaArc),
        ("Tesla Trap", WorkshopTrapKind.TeslaArc),
        ("RadiationEmitter", WorkshopTrapKind.RadiationTrap),
        ("RadiationTrap", WorkshopTrapKind.RadiationTrap),
        ("SpikeTrap", WorkshopTrapKind.SpikeTrap),
        ("SpringTrap", WorkshopTrapKind.SpringTrap),
    ];

    public static WorkshopTrapKind Classify(IEnumerable<string>? keywords, string? editorId = null, string? name = null)
    {
        if (keywords is not null)
        {
            foreach (var keyword in keywords)
            {
                var found = MatchText(keyword);
                if (found != WorkshopTrapKind.None) return found;
            }
        }
        var fromEditorId = MatchText(editorId);
        if (fromEditorId != WorkshopTrapKind.None) return fromEditorId;
        return MatchText(name);
    }

    public static bool IsTrigger(WorkshopTrapKind kind) =>
        kind is WorkshopTrapKind.PressurePlate or WorkshopTrapKind.Tripwire or WorkshopTrapKind.LaserTripwire;

    public static bool RequiresPower(WorkshopTrapKind kind) =>
        kind is WorkshopTrapKind.LaserTripwire or WorkshopTrapKind.Flamethrower or WorkshopTrapKind.TeslaArc or WorkshopTrapKind.RadiationTrap;

    public static WorkshopTrapSpec DefaultSpec(string token, WorkshopTrapKind kind, double x, double y, double z, string? linkedTrapToken = null)
    {
        if (kind == WorkshopTrapKind.PressurePlate)
            return new WorkshopTrapSpec(token, kind, x, y, z, TriggerRadiusMeters: 1.25, RequiresPower: false, Damage: 0, StaggerMagnitude: 0, ResetSeconds: 3.0, SingleUse: false, LinkedTrapToken: linkedTrapToken);
        if (kind == WorkshopTrapKind.Tripwire)
            return new WorkshopTrapSpec(token, kind, x, y, z, TriggerRadiusMeters: 1.5, RequiresPower: false, Damage: 0, StaggerMagnitude: 0, ResetSeconds: 0.0, SingleUse: true, LinkedTrapToken: linkedTrapToken);
        if (kind == WorkshopTrapKind.LaserTripwire)
            return new WorkshopTrapSpec(token, kind, x, y, z, TriggerRadiusMeters: 1.8, RequiresPower: true, Damage: 0, StaggerMagnitude: 0, ResetSeconds: 2.0, SingleUse: false, LinkedTrapToken: linkedTrapToken);
        if (kind == WorkshopTrapKind.Flamethrower)
            return new WorkshopTrapSpec(token, kind, x, y, z, TriggerRadiusMeters: 3.5, RequiresPower: true, Damage: 40.0, StaggerMagnitude: 1, ResetSeconds: 4.0, SingleUse: false, LinkedTrapToken: linkedTrapToken);
        if (kind == WorkshopTrapKind.TeslaArc)
            return new WorkshopTrapSpec(token, kind, x, y, z, TriggerRadiusMeters: 3.5, RequiresPower: true, Damage: 35.0, StaggerMagnitude: 2, ResetSeconds: 3.0, SingleUse: false, LinkedTrapToken: linkedTrapToken);
        if (kind == WorkshopTrapKind.RadiationTrap)
            return new WorkshopTrapSpec(token, kind, x, y, z, TriggerRadiusMeters: 4.0, RequiresPower: true, Damage: 18.0, StaggerMagnitude: 0, ResetSeconds: 2.5, SingleUse: false, LinkedTrapToken: linkedTrapToken);
        if (kind == WorkshopTrapKind.SpikeTrap)
            return new WorkshopTrapSpec(token, kind, x, y, z, TriggerRadiusMeters: 1.8, RequiresPower: false, Damage: 30.0, StaggerMagnitude: 2, ResetSeconds: 0.0, SingleUse: true, LinkedTrapToken: linkedTrapToken);
        if (kind == WorkshopTrapKind.SpringTrap)
            return new WorkshopTrapSpec(token, kind, x, y, z, TriggerRadiusMeters: 2.0, RequiresPower: false, Damage: 25.0, StaggerMagnitude: 3, ResetSeconds: 0.0, SingleUse: true, LinkedTrapToken: linkedTrapToken);
        return new WorkshopTrapSpec(token, kind, x, y, z, TriggerRadiusMeters: 0, RequiresPower: false, Damage: 0, StaggerMagnitude: 0, ResetSeconds: 0);
    }

    private static WorkshopTrapKind MatchText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return WorkshopTrapKind.None;
        foreach (var (marker, kind) in Rules)
            if (text.Contains(marker, StringComparison.OrdinalIgnoreCase)) return kind;
        return WorkshopTrapKind.None;
    }
}

public sealed class WorkshopTrapRuntimeModel
{
    private sealed class TrapRecord
    {
        public required WorkshopTrapSpec Spec { get; set; }
        public WorkshopTrapState State { get; set; } = WorkshopTrapState.Armed;
        public double LastTriggeredAt { get; set; } = double.NegativeInfinity;
    }

    private readonly Dictionary<string, TrapRecord> _traps = new(StringComparer.Ordinal);

    public static WorkshopTrapRuntimeModel Current { get; } = new();

    public int Count => _traps.Count;

    public void Register(WorkshopTrapSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrEmpty(spec.Token);
        if (spec.Kind == WorkshopTrapKind.None) return;
        if (_traps.TryGetValue(spec.Token, out var existing))
        {
            existing.Spec = spec;
            return;
        }
        _traps[spec.Token] = new TrapRecord { Spec = spec, State = WorkshopTrapState.Armed };
    }

    public bool Remove(string token) => !string.IsNullOrEmpty(token) && _traps.Remove(token);

    public void Clear() => _traps.Clear();

    public WorkshopTrapState? StateOf(string token) =>
        _traps.TryGetValue(token, out var record) ? record.State : null;

    public bool Rearm(string token)
    {
        if (!_traps.TryGetValue(token, out var record) || record.State == WorkshopTrapState.Broken) return false;
        record.State = WorkshopTrapState.Armed;
        return true;
    }

    public bool Repair(string token)
    {
        if (!_traps.TryGetValue(token, out var record)) return false;
        record.State = WorkshopTrapState.Armed;
        record.LastTriggeredAt = double.NegativeInfinity;
        return true;
    }

    public bool MarkBroken(string token)
    {
        if (!_traps.TryGetValue(token, out var record) || record.State == WorkshopTrapState.Broken) return false;
        record.State = WorkshopTrapState.Broken;
        return true;
    }

    public bool Disarm(string token)
    {
        if (!_traps.TryGetValue(token, out var record) || record.State == WorkshopTrapState.Broken) return false;
        record.State = WorkshopTrapState.Disarmed;
        return true;
    }

    public IReadOnlyList<WorkshopTrapActivation> Tick(
        double nowSeconds,
        IReadOnlyList<TrapActorSample> actors,
        Func<string, bool>? isPowered = null)
    {
        if (_traps.Count == 0 || actors is null || !double.IsFinite(nowSeconds)) return [];
        var activations = new List<WorkshopTrapActivation>();
        var pendingLinked = new List<string>();
        foreach (var record in _traps.Values)
        {
            var spec = record.Spec;
            if (record.State == WorkshopTrapState.Triggered && !spec.SingleUse && spec.ResetSeconds > 0 && nowSeconds - record.LastTriggeredAt >= spec.ResetSeconds)
                record.State = WorkshopTrapState.Armed;
            if (record.State != WorkshopTrapState.Armed) continue;
            if (spec.RequiresPower && isPowered?.Invoke(spec.Token) != true) continue;
            var hit = ActorsInside(spec, actors);
            if (hit.Count == 0) continue;
            var activation = FireRecord(record, nowSeconds, hit);
            activations.Add(activation);
            if (!string.IsNullOrEmpty(spec.LinkedTrapToken))
                pendingLinked.Add(spec.LinkedTrapToken!);
        }
        foreach (var linkedToken in pendingLinked)
        {
            if (!_traps.TryGetValue(linkedToken, out var linked) || linked.State != WorkshopTrapState.Armed) continue;
            if (linked.Spec.RequiresPower && isPowered?.Invoke(linked.Spec.Token) != true) continue;
            var victims = ActorsInside(linked.Spec, actors);
            activations.Add(FireRecord(linked, nowSeconds, victims));
        }
        return activations;
    }

    private static WorkshopTrapActivation FireRecord(TrapRecord record, double nowSeconds, IReadOnlyList<string> hitActors)
    {
        var spec = record.Spec;
        record.LastTriggeredAt = nowSeconds;
        var requiresRepair = spec.SingleUse || spec.ResetSeconds <= 0;
        record.State = requiresRepair ? WorkshopTrapState.Broken : WorkshopTrapState.Triggered;
        return new WorkshopTrapActivation(
            spec.Token,
            spec.Kind,
            spec.X,
            spec.Y,
            spec.Z,
            spec.Damage,
            spec.StaggerMagnitude,
            hitActors,
            requiresRepair);
    }

    private static List<string> ActorsInside(WorkshopTrapSpec spec, IReadOnlyList<TrapActorSample> actors)
    {
        var hit = new List<string>();
        var radiusSq = spec.TriggerRadiusMeters * spec.TriggerRadiusMeters;
        if (!(radiusSq > 0)) return hit;
        foreach (var actor in actors)
        {
            if (!actor.Alive) continue;
            var dx = actor.X - spec.X;
            var dy = actor.Y - spec.Y;
            var dz = actor.Z - spec.Z;
            if (dx * dx + dy * dy + dz * dz <= radiusSq)
                hit.Add(actor.RefKey);
        }
        return hit;
    }
}
