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
}
