using System;

namespace OpenCommonwealth.Services.Physics;

public static class PlayerMovementKinematics
{
    public const float MinReversalSpeed = 0.1f;
    public const float StepLandingTolerance = 0.001f;

    public static float ComputeJumpVelocity(float gravity, float jumpRise)
    {
        if (!float.IsFinite(gravity) || !float.IsFinite(jumpRise) || gravity <= 0f || jumpRise <= 0f)
            return 0f;
        return MathF.Sqrt(2f * gravity * jumpRise);
    }

    // Constraint: jetpack thrust is a percent of gravity (100 hovers), and gravity is already in velocityY when airborne.
    public static float ApplyJetpackThrust(float velocityY, float thrustPercent, float gravity, float dt, bool onFloor)
    {
        if (!float.IsFinite(thrustPercent) || !float.IsFinite(gravity) || !float.IsFinite(dt) || dt <= 0f)
            return velocityY;
        float pushed = velocityY + thrustPercent / 100f * gravity * dt;
        return onFloor ? MathF.Max(velocityY, pushed - gravity * dt) : pushed;
    }

    public static double ComputeSwimIdleVerticalTarget(double waterSurface, float standEye, double bodyY)
    {
        if (!double.IsFinite(waterSurface) || !float.IsFinite(standEye) || !double.IsFinite(bodyY))
            return 0.0;
        return Math.Clamp(waterSurface - standEye - bodyY, -1.0, 1.0);
    }

    public static double ClampSwimRiseVelocity(double velocityY, double waterSurface, float standEye, double bodyY, float dt)
    {
        if (!double.IsFinite(velocityY))
            return 0.0;
        if (velocityY <= 0.0 || !float.IsFinite(dt) || dt <= 0f)
            return velocityY;
        if (!double.IsFinite(waterSurface) || !float.IsFinite(standEye) || !double.IsFinite(bodyY))
            return velocityY;
        double rise = Math.Max(0.0, waterSurface - standEye - bodyY);
        return Math.Min(velocityY, rise / dt);
    }

    public static float ComputeHorizontalStep(
        float targetLengthSquared,
        float currentLengthSquared,
        float accel,
        float decel,
        bool onFloor,
        float airSteer,
        float dt)
    {
        if (!float.IsFinite(dt) || dt <= 0f)
            return 0f;
        float rate = targetLengthSquared > currentLengthSquared ? accel : decel;
        float steer = onFloor ? 1f : airSteer;
        if (!float.IsFinite(rate) || !float.IsFinite(steer) || rate <= 0f || steer <= 0f)
            return 0f;
        return rate * dt * steer;
    }

    public static bool IsStepLandingValid(
        float lift,
        float stepMin,
        float stepMax,
        double landingDeltaY,
        double normalDotUp,
        double minNormalDotUp)
    {
        if (!float.IsFinite(lift) || !float.IsFinite(stepMin) || !float.IsFinite(stepMax)
            || !double.IsFinite(landingDeltaY) || !double.IsFinite(normalDotUp) || !double.IsFinite(minNormalDotUp))
            return false;
        if (lift < stepMin || lift > stepMax)
            return false;
        if (landingDeltaY > stepMax + StepLandingTolerance)
            return false;
        return normalDotUp >= minNormalDotUp;
    }

    public static double AngleDifferenceRadians(double fromRadians, double toRadians)
    {
        if (!double.IsFinite(fromRadians) || !double.IsFinite(toRadians))
            return 0.0;
        double tau = Math.PI * 2.0;
        double diff = (toRadians - fromRadians) % tau;
        if (diff > Math.PI)
            diff -= tau;
        else if (diff < -Math.PI)
            diff += tau;
        return diff;
    }

    public static bool ShouldTriggerReversal(
        double previousHeading,
        double currentHeading,
        float planarSpeed,
        float reverseAngle)
    {
        if (!float.IsFinite(planarSpeed) || !float.IsFinite(reverseAngle) || reverseAngle < 0f)
            return false;
        if (planarSpeed <= MinReversalSpeed)
            return false;
        return Math.Abs(AngleDifferenceRadians(previousHeading, currentHeading)) > reverseAngle;
    }

    public static System.Numerics.Vector3 ApplyMovingSurfaceVelocity(
        System.Numerics.Vector3 actorVelocity,
        System.Numerics.Vector3 surfaceVelocity,
        float maxInheritedSpeed = 12f)
    {
        if (!IsFinite(actorVelocity))
            actorVelocity = System.Numerics.Vector3.Zero;
        if (!IsFinite(surfaceVelocity) || !float.IsFinite(maxInheritedSpeed) || maxInheritedSpeed <= 0f)
            return actorVelocity;
        float speedSq = surfaceVelocity.LengthSquared();
        var clamped = speedSq > maxInheritedSpeed * maxInheritedSpeed
            ? surfaceVelocity * (maxInheritedSpeed / MathF.Sqrt(speedSq))
            : surfaceVelocity;
        return actorVelocity + clamped;
    }

    public static float CapBumperMass(float bodyMassKg, float maxBumperMassKg)
    {
        if (!float.IsFinite(bodyMassKg) || bodyMassKg <= 0f)
            return 0f;
        if (!float.IsFinite(maxBumperMassKg) || maxBumperMassKg <= 0f)
            return bodyMassKg;
        return MathF.Min(bodyMassKg, maxBumperMassKg);
    }

    public static bool ShouldResetStickyCollisionGroup(
        uint previousGroup,
        uint currentGroup,
        bool hasPreviousContact)
    {
        if (!hasPreviousContact)
            return false;
        return previousGroup != currentGroup;
    }

    private static bool IsFinite(System.Numerics.Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
