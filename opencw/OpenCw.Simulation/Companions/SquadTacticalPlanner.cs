using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Companions;

/// <summary>
/// High-level movement/combat intent emitted by <see cref="SquadTacticalPlanner"/> for one tick.
/// </summary>
public enum SquadActionKind
{
    Idle = 0,
    MoveTo = 1,
    HoldPosition = 2,
    AttackTarget = 3,
    ReviveAlly = 4,
    ScavengeTarget = 5,
    StealthFollow = 6,
    StayInVehicle = 7,
}

/// <summary>
/// Tactical directive produced per squadmate per tick.
/// </summary>
public sealed record SquadMemberDirective(
    string RefKey,
    SquadActionKind Action,
    Vector3 Goal,
    string? TargetRefKey,
    bool ShouldRun,
    bool ShouldSneak,
    bool ShouldYieldDoorway,
    bool HoldFire);

/// <summary>
/// World snapshot consumed by <see cref="SquadTacticalPlanner"/>.
/// </summary>
public sealed record SquadTickContext(
    Vector3 PlayerPosition,
    float PlayerYawRadians,
    bool PlayerMoving,
    bool PlayerSneaking,
    bool NarrowSpaceDetected,
    SquadFormation Formation,
    SquadConfig Config,
    IReadOnlyDictionary<string, Vector3> MemberPositions,
    IReadOnlyDictionary<string, Vector3> HostilePositions,
    IReadOnlyDictionary<string, Vector3> LootPositions,
    IReadOnlyList<SquadReviveAssignment> ReviveAssignments);

/// <summary>
/// Pure deterministic planner converting squad orders, doorway-yield geometry, revive reservations,
/// stealth rules, and loot/scavenge orders into per-member runtime directives.
/// </summary>
public static class SquadTacticalPlanner
{
    public const float RunDistanceMeters = 7.5f;
    public const float ArriveThresholdMeters = 1.1f;

    public static IReadOnlyList<SquadMemberDirective> PlanTick(
        IReadOnlyList<SquadMemberEntry> members,
        SquadTickContext context)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(context);

        var directives = new List<SquadMemberDirective>(members.Count);
        var forward = SquadDoorwayYield.HorizontalForward(context.PlayerYawRadians);
        var activeRevives = IndexRevives(context.ReviveAssignments);
        var flankTargets = BuildFlankSlots(members, context);

        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            var selfPos = context.MemberPositions.TryGetValue(member.RefKey, out var known)
                ? known
                : context.PlayerPosition;
            var telemetry = member.Telemetry ?? SquadMemberTelemetry.Empty;

            if (telemetry.IsDowned)
            {
                directives.Add(new SquadMemberDirective(
                    member.RefKey, SquadActionKind.HoldPosition, selfPos, null, false, false, false, HoldFire: true));
                continue;
            }

            if (telemetry.InVehicle || !string.IsNullOrEmpty(member.VehicleMountKey))
            {
                directives.Add(new SquadMemberDirective(
                    member.RefKey, SquadActionKind.StayInVehicle, selfPos, member.TargetRefKey, false, false, false,
                    HoldFire: member.Engagement == SquadEngagementMode.Passive));
                continue;
            }

            if (activeRevives.TryGetValue(member.RefKey, out var revive))
            {
                var goal = context.MemberPositions.TryGetValue(revive.DownedRefKey, out var downedPos)
                    ? downedPos
                    : selfPos;
                directives.Add(new SquadMemberDirective(
                    member.RefKey, SquadActionKind.ReviveAlly, goal, revive.DownedRefKey, ShouldRun: true,
                    ShouldSneak: false, ShouldYieldDoorway: false, HoldFire: true));
                continue;
            }

            var holdFire = member.Engagement == SquadEngagementMode.Passive
                || (member.Order == SquadTacticalOrder.Stealth && !telemetry.InCombat);

            if (member.Order == SquadTacticalOrder.FocusTarget
                && !string.IsNullOrWhiteSpace(member.TargetRefKey)
                && context.HostilePositions.TryGetValue(member.TargetRefKey, out var focusPos))
            {
                directives.Add(new SquadMemberDirective(
                    member.RefKey, SquadActionKind.AttackTarget, focusPos, member.TargetRefKey, ShouldRun: true,
                    ShouldSneak: false, ShouldYieldDoorway: false, HoldFire: false));
                continue;
            }

            if (member.Order == SquadTacticalOrder.Hold)
            {
                var anchor = member.WaitSpot is { } spot
                    ? new Vector3(spot.X, spot.Y, spot.Z)
                    : selfPos;
                directives.Add(new SquadMemberDirective(
                    member.RefKey, SquadActionKind.HoldPosition, anchor, null, false, context.PlayerSneaking, false, holdFire));
                continue;
            }

            if (member.Order == SquadTacticalOrder.Move && member.OrderPoint is { } movePoint)
            {
                var moving = Vector3.Distance(selfPos, movePoint) > ArriveThresholdMeters;
                directives.Add(new SquadMemberDirective(
                    member.RefKey,
                    moving ? SquadActionKind.MoveTo : SquadActionKind.HoldPosition,
                    movePoint,
                    null,
                    ShouldRun: Vector3.Distance(selfPos, movePoint) > RunDistanceMeters * 0.7f,
                    ShouldSneak: context.PlayerSneaking,
                    ShouldYieldDoorway: false,
                    HoldFire: holdFire));
                continue;
            }

            if (member.Order == SquadTacticalOrder.Flank && flankTargets.TryGetValue(member.RefKey, out var flankGoal))
            {
                var dist = Vector3.Distance(selfPos, flankGoal);
                directives.Add(new SquadMemberDirective(
                    member.RefKey,
                    dist > ArriveThresholdMeters ? SquadActionKind.MoveTo : SquadActionKind.AttackTarget,
                    flankGoal,
                    member.TargetRefKey,
                    ShouldRun: dist > 2.5f,
                    ShouldSneak: false,
                    ShouldYieldDoorway: false,
                    HoldFire: member.Engagement == SquadEngagementMode.Passive));
                continue;
            }

            if ((member.Order == SquadTacticalOrder.Scavenge || context.Config.AutoLootScavenge)
                && !telemetry.InCombat
                && FindNearestLoot(selfPos, context.LootPositions, out var lootKey, out var lootPos))
            {
                directives.Add(new SquadMemberDirective(
                    member.RefKey, SquadActionKind.ScavengeTarget, lootPos, lootKey, ShouldRun: false,
                    ShouldSneak: context.PlayerSneaking, ShouldYieldDoorway: false, HoldFire: holdFire));
                continue;
            }

            var formationOffset = SquadDoorwayYield.FormationOffset(
                context.Formation, i, members.Count, context.PlayerYawRadians)
                * SquadSupportRules.SpacingScaleFor(member.Specialty);
            var desiredGoal = context.PlayerPosition + formationOffset;
            var yielded = false;

            if (context.Config.DoorwayYieldEnabled)
            {
                var yieldResult = SquadDoorwayYield.Evaluate(new DoorwayYieldQuery(
                    PlayerPosition: context.PlayerPosition,
                    PlayerForward: forward,
                    SelfPosition: selfPos,
                    SelfRadiusMeters: 0.45f,
                    SlotIndex: i,
                    SquadCount: members.Count,
                    PlayerMovingTowardSelf: context.PlayerMoving,
                    NarrowSpaceDetected: context.NarrowSpaceDetected));
                if (yieldResult.ShouldYield)
                {
                    desiredGoal = yieldResult.AdjustedGoal;
                    yielded = true;
                }
            }

            var sneak = member.Order == SquadTacticalOrder.Stealth || context.PlayerSneaking;
            var distance = Vector3.Distance(selfPos, desiredGoal);
            var action = distance <= ArriveThresholdMeters && !yielded
                ? SquadActionKind.Idle
                : sneak ? SquadActionKind.StealthFollow : SquadActionKind.MoveTo;

            directives.Add(new SquadMemberDirective(
                member.RefKey,
                action,
                desiredGoal,
                null,
                ShouldRun: !sneak && distance > RunDistanceMeters,
                ShouldSneak: sneak,
                ShouldYieldDoorway: yielded,
                HoldFire: holdFire));
        }

        return directives;
    }

    public static bool AllowsAutonomousEngagement(SquadEngagementMode mode, bool playerInCombat, bool targetAttackedSquad)
    {
        if (mode == SquadEngagementMode.Passive) return false;
        if (mode == SquadEngagementMode.Aggressive) return true;
        return playerInCombat || targetAttackedSquad;
    }

    private static Dictionary<string, SquadReviveAssignment> IndexRevives(IReadOnlyList<SquadReviveAssignment> assignments)
    {
        var map = new Dictionary<string, SquadReviveAssignment>(assignments.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < assignments.Count; i++)
            map[assignments[i].RescuerRefKey] = assignments[i];
        return map;
    }

    private static Dictionary<string, Vector3> BuildFlankSlots(IReadOnlyList<SquadMemberEntry> members, SquadTickContext context)
    {
        var flankers = new List<SquadMemberEntry>();
        Vector3? anchor = null;
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            if (m.Order != SquadTacticalOrder.Flank) continue;
            flankers.Add(m);
            anchor ??= m.OrderPoint;
            if (anchor is null && m.TargetRefKey is { } t && context.HostilePositions.TryGetValue(t, out var tp))
                anchor = tp;
        }
        var result = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        if (flankers.Count == 0 || anchor is not { } target) return result;
        var positions = SquadDoorwayYield.ComputeFlankPositions(target, context.PlayerPosition, flankers.Count);
        for (var i = 0; i < flankers.Count; i++)
            result[flankers[i].RefKey] = positions[i];
        return result;
    }

    private static bool FindNearestLoot(
        Vector3 origin,
        IReadOnlyDictionary<string, Vector3> lootPositions,
        out string lootKey,
        out Vector3 lootPos)
    {
        lootKey = string.Empty;
        lootPos = origin;
        var bestDistSq = 18f * 18f;
        var found = false;
        foreach (var (key, pos) in lootPositions)
        {
            var distSq = Vector3.DistanceSquared(origin, pos);
            if (!float.IsFinite(distSq) || distSq > bestDistSq) continue;
            bestDistSq = distSq;
            lootKey = key;
            lootPos = pos;
            found = true;
        }
        return found;
    }
}
