using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Companions;

/// <summary>
/// Candidate world spot (chair, workbench, railing lean, bed, idle marker) eligible for idle sandboxing.
/// </summary>
public readonly record struct SandboxCandidateSpot(
    string SpotKey,
    SquadSandboxActivity Activity,
    Vector3 Position,
    bool IsFree);

/// <summary>
/// Active sandbox assignment keeping one squadmate naturally occupied around the player or Hold spot.
/// </summary>
public sealed record SquadSandboxAssignment(
    string MemberRefKey,
    string SpotKey,
    SquadSandboxActivity Activity,
    Vector3 Position,
    double StartedAtSeconds,
    double DwellSeconds,
    bool IsFurnitureSpot);

/// <summary>
/// Deterministic idle sandbox director ensuring squadmates sit, tinker at workbenches, lean on rails,
/// inspect idle markers, patrol the perimeter, or (for Dogmeat) sniff around camp without two allies
/// ever claiming the same spot. Breaks immediately on combat, stealth, sprinting, orders, or vehicle boarding.
/// </summary>
public sealed class SquadSandboxDirector
{
    public const double PlayerIdleTriggerSeconds = 2.5;
    public const double MinDwellSeconds = 12.0;
    public const double MaxDwellSeconds = 28.0;
    public const float MinLeashMeters = 5f;
    public const float MaxLeashMeters = 30f;

    private readonly object _gate = new();
    private readonly Dictionary<string, SquadSandboxAssignment> _byMember = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _claimedSpots = new(StringComparer.OrdinalIgnoreCase);
    private double _playerIdleSeconds;

    public IReadOnlyList<SquadSandboxAssignment> ActiveAssignments
    {
        get { lock (_gate) return new List<SquadSandboxAssignment>(_byMember.Values); }
    }

    public SquadSandboxAssignment? AssignmentFor(string? memberRefKey)
    {
        if (string.IsNullOrWhiteSpace(memberRefKey)) return null;
        lock (_gate) return _byMember.GetValueOrDefault(memberRefKey);
    }

    public IReadOnlyList<SquadSandboxAssignment> Update(
        IReadOnlyList<SquadMemberEntry> members,
        IReadOnlyList<SandboxCandidateSpot> spots,
        Vector3 playerPosition,
        float playerYawRadians,
        bool playerMoving,
        bool playerSneaking,
        bool squadInCombat,
        SquadConfig config,
        double nowSeconds,
        double deltaSeconds,
        out IReadOnlyList<SquadSandboxAssignment> released,
        out IReadOnlyList<SquadSandboxAssignment> newlyStarted)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(spots);
        ArgumentNullException.ThrowIfNull(config);

        var releasedList = new List<SquadSandboxAssignment>();
        var startedList = new List<SquadSandboxAssignment>();
        var leash = float.IsFinite(config.SandboxLeashMeters)
            ? Math.Clamp(config.SandboxLeashMeters, MinLeashMeters, MaxLeashMeters)
            : 12f;

        lock (_gate)
        {
            if (playerMoving || playerSneaking || squadInCombat || !config.Enabled || !config.IdleSandboxEnabled)
                _playerIdleSeconds = 0.0;
            else if (double.IsFinite(deltaSeconds) && deltaSeconds > 0.0)
                _playerIdleSeconds += deltaSeconds;

            var allowFollowSandbox = !playerMoving && !playerSneaking && !squadInCombat
                && config.Enabled && config.IdleSandboxEnabled
                && _playerIdleSeconds >= PlayerIdleTriggerSeconds;

            var memberLookup = new Dictionary<string, SquadMemberEntry>(members.Count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < members.Count; i++)
                memberLookup[members[i].RefKey] = members[i];

            PruneLocked(memberLookup, allowFollowSandbox, playerPosition, leash, nowSeconds, playerSneaking, squadInCombat, config, releasedList);

            if (!config.Enabled || !config.IdleSandboxEnabled || playerSneaking || squadInCombat)
            {
                released = releasedList;
                newlyStarted = startedList;
                return new List<SquadSandboxAssignment>(_byMember.Values);
            }

            for (var i = 0; i < members.Count; i++)
            {
                var m = members[i];
                if (_byMember.ContainsKey(m.RefKey)) continue;
                if (!CanSandboxMember(m, allowFollowSandbox)) continue;

                var anchor = m.Order == SquadTacticalOrder.Hold && m.WaitSpot is { } wait
                    ? new Vector3(wait.X, wait.Y, wait.Z)
                    : playerPosition;
                var assignment = PickAssignmentLocked(m, i, members.Count, spots, anchor, playerYawRadians, leash, nowSeconds);
                if (assignment is null) continue;

                _byMember[m.RefKey] = assignment;
                _claimedSpots.Add(assignment.SpotKey);
                startedList.Add(assignment);
            }

            released = releasedList;
            newlyStarted = startedList;
            return new List<SquadSandboxAssignment>(_byMember.Values);
        }
    }

    public void ReleaseMember(string memberRefKey)
    {
        if (string.IsNullOrWhiteSpace(memberRefKey)) return;
        lock (_gate)
        {
            if (_byMember.Remove(memberRefKey, out var removed))
                _claimedSpots.Remove(removed.SpotKey);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _byMember.Clear();
            _claimedSpots.Clear();
            _playerIdleSeconds = 0.0;
        }
    }

    private static bool CanSandboxMember(SquadMemberEntry member, bool allowFollowSandbox)
    {
        var t = member.Telemetry ?? SquadMemberTelemetry.Empty;
        if (t.IsDowned || t.InCombat || t.IsRevivingAlly || t.InVehicle || !string.IsNullOrEmpty(member.VehicleMountKey))
            return false;
        if (member.Order == SquadTacticalOrder.Hold) return true;
        return allowFollowSandbox && member.Order == SquadTacticalOrder.Follow;
    }

    private void PruneLocked(
        Dictionary<string, SquadMemberEntry> memberLookup,
        bool allowFollowSandbox,
        Vector3 playerPosition,
        float leash,
        double nowSeconds,
        bool playerSneaking,
        bool squadInCombat,
        SquadConfig config,
        List<SquadSandboxAssignment> releasedList)
    {
        var toRemove = new List<string>();
        foreach (var (refKey, assignment) in _byMember)
        {
            if (!config.Enabled || !config.IdleSandboxEnabled || playerSneaking || squadInCombat
                || !memberLookup.TryGetValue(refKey, out var member)
                || !CanSandboxMember(member, allowFollowSandbox))
            {
                toRemove.Add(refKey);
                continue;
            }
            var anchor = member.Order == SquadTacticalOrder.Hold && member.WaitSpot is { } wait
                ? new Vector3(wait.X, wait.Y, wait.Z)
                : playerPosition;
            var outOfLeash = Vector3.DistanceSquared(assignment.Position, anchor) > (leash + 3f) * (leash + 3f);
            var dwellDone = double.IsFinite(nowSeconds) && nowSeconds - assignment.StartedAtSeconds >= assignment.DwellSeconds;
            if (outOfLeash || dwellDone)
                toRemove.Add(refKey);
        }
        for (var i = 0; i < toRemove.Count; i++)
        {
            var key = toRemove[i];
            if (_byMember.Remove(key, out var removed))
            {
                _claimedSpots.Remove(removed.SpotKey);
                releasedList.Add(removed);
            }
        }
    }

    private SquadSandboxAssignment? PickAssignmentLocked(
        SquadMemberEntry member,
        int slotIndex,
        int squadCount,
        IReadOnlyList<SandboxCandidateSpot> spots,
        Vector3 anchor,
        float playerYawRadians,
        float leash,
        double nowSeconds)
    {
        var leashSq = leash * leash;
        SquadSandboxAssignment? best = null;
        var bestScore = float.NegativeInfinity;

        for (var i = 0; i < spots.Count; i++)
        {
            var spot = spots[i];
            if (!spot.IsFree || _claimedSpots.Contains(spot.SpotKey)) continue;
            if (member.IsDogmeat && spot.Activity is SquadSandboxActivity.Workbench or SquadSandboxActivity.Lean)
                continue;

            var distSq = Vector3.DistanceSquared(spot.Position, anchor);
            if (!float.IsFinite(distSq) || distSq > leashSq) continue;

            var score = ScoreActivity(member, spot.Activity) - MathF.Sqrt(distSq) * 0.45f;
            if (score <= bestScore) continue;
            bestScore = score;
            var isFurniture = spot.Activity is SquadSandboxActivity.Sit or SquadSandboxActivity.Workbench or SquadSandboxActivity.Lean or SquadSandboxActivity.Rest;
            best = new SquadSandboxAssignment(
                MemberRefKey: member.RefKey,
                SpotKey: spot.SpotKey,
                Activity: spot.Activity,
                Position: spot.Position,
                StartedAtSeconds: nowSeconds,
                DwellSeconds: ComputeDwell(member.RefKey, slotIndex, nowSeconds),
                IsFurnitureSpot: isFurniture);
        }

        if (best is not null) return best;

        // No furniture/marker nearby — run a natural perimeter patrol or Dogmeat sniff loop around camp.
        var angle = playerYawRadians + (slotIndex * (MathF.Tau / Math.Max(1, squadCount))) + (float)(nowSeconds * 0.05);
        var radius = Math.Clamp(leash * (member.IsDogmeat ? 0.45f : 0.6f), 2.5f, 8.5f);
        var roamPos = new Vector3(
            anchor.X + MathF.Cos(angle) * radius,
            anchor.Y,
            anchor.Z + MathF.Sin(angle) * radius);
        var fallbackActivity = member.IsDogmeat ? SquadSandboxActivity.DogSniff : SquadSandboxActivity.Patrol;
        var roamKey = $"roam:{member.RefKey}:{(int)(nowSeconds / 10.0)}";
        return new SquadSandboxAssignment(
            MemberRefKey: member.RefKey,
            SpotKey: roamKey,
            Activity: fallbackActivity,
            Position: roamPos,
            StartedAtSeconds: nowSeconds,
            DwellSeconds: ComputeDwell(member.RefKey, slotIndex, nowSeconds),
            IsFurnitureSpot: false);
    }

    private static float ScoreActivity(SquadMemberEntry member, SquadSandboxActivity activity)
    {
        if (member.IsDogmeat)
            return activity == SquadSandboxActivity.DogSniff ? 15f : activity == SquadSandboxActivity.Rest ? 12f : activity == SquadSandboxActivity.Sit ? 10f : 4f;

        if (member.Specialty == SquadSpecialty.PackMule && activity == SquadSandboxActivity.Workbench) return 16f;
        if (member.Specialty == SquadSpecialty.Overwatch && activity == SquadSandboxActivity.Lean) return 16f;
        if (member.Specialty == SquadSpecialty.Scout && activity == SquadSandboxActivity.Patrol) return 15f;
        if (member.Specialty == SquadSpecialty.Medic && activity == SquadSandboxActivity.Sit) return 14f;
        if (member.Specialty == SquadSpecialty.Pointman && activity == SquadSandboxActivity.Lean) return 14f;

        if (activity == SquadSandboxActivity.Sit) return 12f;
        if (activity == SquadSandboxActivity.Workbench) return 11f;
        if (activity == SquadSandboxActivity.Lean) return 10f;
        if (activity == SquadSandboxActivity.IdleMarker) return 9f;
        if (activity == SquadSandboxActivity.Rest) return 7f;
        return 5f;
    }

    private static double ComputeDwell(string refKey, int slotIndex, double nowSeconds)
    {
        var hash = Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(refKey) + slotIndex * 31 + (int)Math.Floor(nowSeconds * 0.1));
        var t = (hash % 100) / 100.0;
        return MinDwellSeconds + (MaxDwellSeconds - MinDwellSeconds) * t;
    }
}
