using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Companions;

/// <summary>
/// Snapshot of a doorway or narrow corridor hazard used to push squadmates out of the player's path.
/// </summary>
public readonly record struct DoorwayYieldQuery(
    Vector3 PlayerPosition,
    Vector3 PlayerForward,
    Vector3 SelfPosition,
    float SelfRadiusMeters,
    int SlotIndex,
    int SquadCount,
    bool PlayerMovingTowardSelf,
    bool NarrowSpaceDetected,
    float YieldDistanceMeters = 1.6f,
    float CorridorHalfWidthMeters = 1.1f);

/// <summary>
/// Result of doorway-yield and formation offset evaluation for one squadmate.
/// </summary>
public readonly record struct DoorwayYieldResult(
    bool ShouldYield,
    Vector3 AdjustedGoal,
    float PriorityBoost);

/// <summary>
/// Deterministic formation slot and doorway-yield math ensuring squadmates fan out naturally
/// and sidestep whenever they risk blocking the player in a doorway or hallway.
/// </summary>
public static class SquadDoorwayYield
{
    public const float DefaultBaseSpacingMeters = 1.9f;
    public const float NarrowSpacingMeters = 1.35f;
    public const float DoorwayConeCos = 0.45f;
    public const float BlockingDistanceMeters = 2.6f;

    public static Vector3 FormationOffset(
        SquadFormation formation,
        int slotIndex,
        int squadCount,
        float playerYawRadians,
        float baseSpacingMeters = DefaultBaseSpacingMeters)
    {
        if (slotIndex < 0) slotIndex = 0;
        var spacing = float.IsFinite(baseSpacingMeters) && baseSpacingMeters > 0.5f
            ? baseSpacingMeters
            : DefaultBaseSpacingMeters;
        var forward = HorizontalForward(playerYawRadians);
        var right = new Vector3(-forward.Z, 0f, forward.X);

        var rank = (slotIndex / 2) + 1;
        var side = (slotIndex % 2 == 0) ? 1f : -1f;

        if (formation == SquadFormation.Column)
        {
            var stagger = ((slotIndex % 2 == 0) ? 0.35f : -0.35f) * spacing;
            return -forward * ((slotIndex + 1) * spacing) + right * stagger;
        }
        if (formation == SquadFormation.Spread)
        {
            var total = Math.Max(1, squadCount);
            var centered = slotIndex - (total - 1) * 0.5f;
            var back = total > 3 && (slotIndex % 2 == 1) ? 1.35f : 0.85f;
            return -forward * (back * spacing) + right * (centered * spacing * 1.15f);
        }
        if (formation == SquadFormation.FlankArc)
        {
            var total = Math.Max(1, squadCount);
            var span = MathF.Min(MathF.PI * 0.85f, total * 0.45f);
            var t = total == 1 ? 0f : (slotIndex / (float)(total - 1)) - 0.5f;
            var angle = t * span;
            var arcRadius = spacing * 1.85f;
            return (forward * MathF.Cos(angle) + right * MathF.Sin(angle)) * arcRadius;
        }
        // Default: Wedge (classic tactical chevron trailing behind the player's shoulders).
        return -forward * (rank * spacing * 0.95f) + right * (side * rank * spacing * 0.8f);
    }

    public static DoorwayYieldResult Evaluate(in DoorwayYieldQuery query)
    {
        var toSelf = new Vector3(
            query.SelfPosition.X - query.PlayerPosition.X,
            0f,
            query.SelfPosition.Z - query.PlayerPosition.Z);
        var dist = toSelf.Length();
        var fwd = NormalizeHorizontal(query.PlayerForward, new Vector3(0f, 0f, -1f));
        var right = new Vector3(-fwd.Z, 0f, fwd.X);

        if (!float.IsFinite(dist) || dist < 1e-3f)
        {
            var sideFallback = (query.SlotIndex % 2 == 0) ? 1f : -1f;
            return new DoorwayYieldResult(
                ShouldYield: true,
                AdjustedGoal: query.PlayerPosition - fwd * query.YieldDistanceMeters + right * (sideFallback * Math.Max(0.9f, query.SelfRadiusMeters * 2.2f)),
                PriorityBoost: 1f);
        }

        var dirToSelf = toSelf / dist;
        var aheadDot = Vector3.Dot(fwd, dirToSelf);
        var personalClearance = Math.Max(BlockingDistanceMeters, query.SelfRadiusMeters * 3.5f);
        var inFrontCone = aheadDot >= DoorwayConeCos && dist <= personalClearance;
        var trappingNarrow = query.NarrowSpaceDetected && dist <= query.CorridorHalfWidthMeters * 2.4f && aheadDot > -0.1f;
        var blockingPath = inFrontCone && (query.PlayerMovingTowardSelf || dist <= Math.Max(1.45f, query.SelfRadiusMeters * 2.8f));

        if (!blockingPath && !trappingNarrow)
            return new DoorwayYieldResult(false, query.SelfPosition, 0f);

        var sideSign = Vector3.Dot(right, dirToSelf) >= 0f ? 1f : -1f;
        var lateralOffset = Math.Max(1.1f, query.SelfRadiusMeters * 2.4f);
        if (query.NarrowSpaceDetected)
        {
            // In narrow doorways, step back and slightly aside so the player walks straight through.
            var behind = query.PlayerPosition - fwd * (query.YieldDistanceMeters + query.SlotIndex * 0.65f)
                + right * (sideSign * Math.Min(0.65f, query.CorridorHalfWidthMeters * 0.6f));
            return new DoorwayYieldResult(true, behind, 1.5f);
        }

        var sidestep = query.SelfPosition + right * (sideSign * lateralOffset) - fwd * (query.YieldDistanceMeters * 0.4f);
        return new DoorwayYieldResult(true, sidestep, 1.0f);
    }

    public static IReadOnlyList<Vector3> ComputeFlankPositions(
        Vector3 targetPosition,
        Vector3 originPosition,
        int flankerCount,
        float radiusMeters = 5.5f)
    {
        if (flankerCount <= 0) return Array.Empty<Vector3>();
        var radius = float.IsFinite(radiusMeters) && radiusMeters > 1f ? radiusMeters : 5.5f;
        var toTarget = new Vector3(targetPosition.X - originPosition.X, 0f, targetPosition.Z - originPosition.Z);
        var baseDir = NormalizeHorizontal(toTarget, new Vector3(0f, 0f, -1f));
        var right = new Vector3(-baseDir.Z, 0f, baseDir.X);

        var positions = new Vector3[flankerCount];
        for (var i = 0; i < flankerCount; i++)
        {
            var side = (i % 2 == 0) ? 1f : -1f;
            var ring = (i / 2) + 1;
            var angle = side * MathF.Min(MathF.PI * 0.65f, 0.75f + (ring - 1) * 0.35f);
            var offset = (-baseDir * MathF.Cos(angle) + right * MathF.Sin(angle)) * radius;
            positions[i] = new Vector3(targetPosition.X + offset.X, targetPosition.Y, targetPosition.Z + offset.Z);
        }
        return positions;
    }

    public static Vector3 HorizontalForward(float yawRadians) =>
        float.IsFinite(yawRadians)
            ? new Vector3(-MathF.Sin(yawRadians), 0f, -MathF.Cos(yawRadians))
            : new Vector3(0f, 0f, -1f);

    private static Vector3 NormalizeHorizontal(Vector3 v, Vector3 fallback)
    {
        var flat = new Vector3(v.X, 0f, v.Z);
        var lenSq = flat.LengthSquared();
        return float.IsFinite(lenSq) && lenSq > 1e-6f ? flat / MathF.Sqrt(lenSq) : fallback;
    }
}
