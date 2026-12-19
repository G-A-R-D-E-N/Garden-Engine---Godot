using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Physics;

public readonly record struct CarryVec3(float X, float Y, float Z);

public static class PlayerCarryRules
{
    public const float MaxFlightAgeSeconds = 12f;

    public static readonly IReadOnlyList<string> UncarriableGroups =
    [
        "containers",
        "doors",
        "teleport_doors",
        "furniture",
        "terminals",
        "actors",
    ];

    public static bool CanCarrySize(float measuredSize, float maxCarrySize) =>
        measuredSize > 0f && measuredSize <= maxCarrySize;

    public static float ComputeLargestExtent(float currentLargest, float sizeX, float sizeY, float sizeZ)
    {
        float extent = MathF.Max(sizeX, MathF.Max(sizeY, sizeZ));
        return MathF.Max(currentLargest, extent);
    }

    public static CarryVec3 ComputeFollowTarget(CarryVec3 rigOrigin, CarryVec3 cameraBack, float carryDistance) =>
        new(
            rigOrigin.X - cameraBack.X * carryDistance,
            rigOrigin.Y - cameraBack.Y * carryDistance,
            rigOrigin.Z - cameraBack.Z * carryDistance);

    public static float ComputeFollowAlpha(float followSpeed, float dt)
    {
        float step = followSpeed * dt;
        if (!float.IsFinite(step) || step <= 0f) return 0f;
        return step > 1f ? 1f : step;
    }

    public static CarryVec3 ComputeThrowVelocity(CarryVec3 forward, float throwSpeed, CarryVec3 playerVelocity) =>
        new(
            forward.X * throwSpeed + playerVelocity.X,
            forward.Y * throwSpeed + playerVelocity.Y,
            forward.Z * throwSpeed + playerVelocity.Z);

    public static CarryVec3 ComputeThrowSpin(float throwSpinSpeed) =>
        new(throwSpinSpeed, throwSpinSpeed * 0.5f, 0f);

    public static void StepFlight(
        CarryVec3 velocity,
        float gravity,
        float dt,
        out CarryVec3 nextVelocity,
        out CarryVec3 displacement)
    {
        nextVelocity = new CarryVec3(velocity.X, velocity.Y - gravity * dt, velocity.Z);
        displacement = new CarryVec3(nextVelocity.X * dt, nextVelocity.Y * dt, nextVelocity.Z * dt);
    }

    public static bool IsFlightExpired(float ageSeconds) =>
        ageSeconds > MaxFlightAgeSeconds;
}
