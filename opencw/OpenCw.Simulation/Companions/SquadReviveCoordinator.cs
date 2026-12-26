using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Companions;

/// <summary>
/// Active reservation pairing a downed squadmate with the healthy ally moving to revive them.
/// Prevents two allies from wasting stimpaks or crowding the same downed teammate.
/// </summary>
public sealed record SquadReviveAssignment(
    string RescuerRefKey,
    string DownedRefKey,
    bool UsesRepairKit,
    double AssignedAtSeconds);

/// <summary>
/// Actor position and medical supply snapshot passed into <see cref="SquadReviveCoordinator"/>.
/// </summary>
public readonly record struct SquadReviveCandidate(
    string RefKey,
    Vector3 Position,
    bool IsDowned,
    bool NeedsRepairKit,
    bool InVehicle,
    bool IsAlive,
    int StimpakCount,
    int RepairKitCount,
    bool IsMedic = false);

/// <summary>
/// Atomic planner that dispatches the nearest standing squadmate to revive a downed ally
/// (or robot requiring a repair kit), drawing from rescuer stock first and player stock second.
/// </summary>
public sealed class SquadReviveCoordinator
{
    public const float ReviveReachMeters = 2.4f;
    public const float MaxAutoReviveRangeMeters = 45f;
    public const double AssignmentTimeoutSeconds = 18.0;

    private readonly object _gate = new();
    private readonly Dictionary<string, SquadReviveAssignment> _byDowned = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _rescuerToDowned = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<SquadReviveAssignment> ActiveAssignments
    {
        get { lock (_gate) return new List<SquadReviveAssignment>(_byDowned.Values); }
    }

    public SquadReviveAssignment? AssignmentForRescuer(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return null;
        lock (_gate)
            return _rescuerToDowned.TryGetValue(refKey, out var downed) ? _byDowned.GetValueOrDefault(downed) : null;
    }

    public SquadReviveAssignment? AssignmentForDowned(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return null;
        lock (_gate)
            return _byDowned.GetValueOrDefault(refKey);
    }

    public IReadOnlyList<SquadReviveAssignment> UpdateAssignments(
        IReadOnlyList<SquadReviveCandidate> candidates,
        int playerStimpaks,
        int playerRepairKits,
        bool autoReviveEnabled,
        double nowSeconds)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        lock (_gate)
        {
            if (!autoReviveEnabled)
            {
                _byDowned.Clear();
                _rescuerToDowned.Clear();
                return Array.Empty<SquadReviveAssignment>();
            }

            var lookup = new Dictionary<string, SquadReviveCandidate>(candidates.Count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < candidates.Count; i++)
                lookup[candidates[i].RefKey] = candidates[i];

            PruneStaleLocked(lookup, nowSeconds);

            var newlyAssigned = new List<SquadReviveAssignment>();
            for (var i = 0; i < candidates.Count; i++)
            {
                var downed = candidates[i];
                if (!downed.IsAlive || !downed.IsDowned || _byDowned.ContainsKey(downed.RefKey))
                    continue;

                var best = SelectBestRescuerLocked(downed, candidates, playerStimpaks, playerRepairKits);
                if (best is not { } rescuer) continue;

                var assignment = new SquadReviveAssignment(
                    RescuerRefKey: rescuer.RefKey,
                    DownedRefKey: downed.RefKey,
                    UsesRepairKit: downed.NeedsRepairKit,
                    AssignedAtSeconds: nowSeconds);
                _byDowned[downed.RefKey] = assignment;
                _rescuerToDowned[rescuer.RefKey] = downed.RefKey;
                newlyAssigned.Add(assignment);
            }
            return newlyAssigned;
        }
    }

    public static bool CanCompleteRevive(Vector3 rescuerPosition, Vector3 downedPosition) =>
        Vector3.Distance(rescuerPosition, downedPosition) <= ReviveReachMeters;

    public void Complete(string downedRefKey)
    {
        if (string.IsNullOrWhiteSpace(downedRefKey)) return;
        lock (_gate)
        {
            if (_byDowned.Remove(downedRefKey, out var removed))
                _rescuerToDowned.Remove(removed.RescuerRefKey);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _byDowned.Clear();
            _rescuerToDowned.Clear();
        }
    }

    private void PruneStaleLocked(Dictionary<string, SquadReviveCandidate> lookup, double nowSeconds)
    {
        var remove = new List<string>();
        foreach (var (downedKey, assignment) in _byDowned)
        {
            var timedOut = double.IsFinite(nowSeconds) && nowSeconds - assignment.AssignedAtSeconds >= AssignmentTimeoutSeconds;
            var invalidDowned = !lookup.TryGetValue(downedKey, out var downed) || !downed.IsAlive || !downed.IsDowned;
            var invalidRescuer = !lookup.TryGetValue(assignment.RescuerRefKey, out var rescuer)
                || !rescuer.IsAlive || rescuer.IsDowned || rescuer.InVehicle;
            if (timedOut || invalidDowned || invalidRescuer)
                remove.Add(downedKey);
        }
        for (var i = 0; i < remove.Count; i++)
        {
            var key = remove[i];
            if (_byDowned.Remove(key, out var assignment))
                _rescuerToDowned.Remove(assignment.RescuerRefKey);
        }
    }

    private SquadReviveCandidate? SelectBestRescuerLocked(
        SquadReviveCandidate downed,
        IReadOnlyList<SquadReviveCandidate> candidates,
        int playerStimpaks,
        int playerRepairKits)
    {
        SquadReviveCandidate? best = null;
        var bestDistSq = MaxAutoReviveRangeMeters * MaxAutoReviveRangeMeters;
        var playerHasSupply = downed.NeedsRepairKit ? playerRepairKits > 0 : playerStimpaks > 0;

        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (string.Equals(c.RefKey, downed.RefKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (!c.IsAlive || c.IsDowned || c.InVehicle) continue;
            if (_rescuerToDowned.ContainsKey(c.RefKey)) continue;

            var selfHasSupply = downed.NeedsRepairKit ? c.RepairKitCount > 0 : c.StimpakCount > 0;
            if (!selfHasSupply && !playerHasSupply) continue;

            var distSq = Vector3.DistanceSquared(c.Position, downed.Position);
            if (!float.IsFinite(distSq) || distSq > MaxAutoReviveRangeMeters * MaxAutoReviveRangeMeters) continue;
            var effectiveDistSq = c.IsMedic ? distSq * 0.45f : distSq;
            if (effectiveDistSq > bestDistSq) continue;
            bestDistSq = effectiveDistSq;
            best = c;
        }
        return best;
    }
}
