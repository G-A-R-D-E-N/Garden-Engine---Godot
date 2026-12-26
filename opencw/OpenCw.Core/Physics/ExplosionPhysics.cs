using System;
using System.Numerics;

namespace OpenCommonwealth.Services.Physics;

public readonly record struct LinearVelocityClampResult(
    Vector3 Velocity,
    bool WasClamped,
    bool ShouldRearmRagdollRecovery);

public static class ExplosionPhysics
{
    public const double DefaultUpwardBias = 0.5;
    public const double DefaultMinMassThreshold = 1.0;
    public const double MaxImpulseFo4 = 8000.0;
    public const double MaxImpulseGodot = MaxImpulseFo4 / WorldScale.UnitsPerMeter;
    public const double DefaultMaxAngularImpulse = 6.0;
    public const double DefaultMaxLinearVelocityGodot = 35.0;
    public const double WaterRadiusRatio = 0.75;
    public const double LosBufferFo4 = 3.0;
    public const double LosBufferGodot = LosBufferFo4 / WorldScale.UnitsPerMeter;
    public const double LosDistanceMarginFo4 = 24.0;
    public const double LosDistanceMarginGodot = LosDistanceMarginFo4 / WorldScale.UnitsPerMeter;

    private const float EpsilonSq = 1e-12f;

    public static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    public static Vector3 BiasDirection(Vector3 direction, double upwardBias = DefaultUpwardBias)
    {
        var bias = double.IsFinite(upwardBias) ? upwardBias : 0.0;
        if (!IsFinite(direction) || direction.LengthSquared() <= EpsilonSq)
            return bias > 0.0 ? Vector3.UnitY : bias < 0.0 ? -Vector3.UnitY : Vector3.Zero;

        var normalized = Vector3.Normalize(direction);
        var biased = new Vector3(normalized.X, normalized.Y + (float)bias, normalized.Z);
        if (!IsFinite(biased) || biased.LengthSquared() <= EpsilonSq)
            return Vector3.Zero;

        return Vector3.Normalize(biased);
    }

    public static double ScaleImpulseForMass(
        double impulse,
        double mass,
        double minMassThreshold = DefaultMinMassThreshold,
        double layerScale = 1.0)
    {
        if (!double.IsFinite(impulse) || impulse <= 0.0) return 0.0;
        if (!double.IsFinite(mass) || mass <= 0.0) return 0.0;
        if (!double.IsFinite(minMassThreshold) || minMassThreshold <= 0.0) return 0.0;
        if (!double.IsFinite(layerScale) || layerScale <= 0.0) return 0.0;

        var massFactor = mass < minMassThreshold ? mass / minMassThreshold : 1.0;
        var scaled = impulse * layerScale * massFactor;
        return double.IsFinite(scaled) && scaled > 0.0 ? scaled : 0.0;
    }

    public static double ToGodotImpulse(double fo4Impulse)
    {
        if (!double.IsFinite(fo4Impulse) || fo4Impulse <= 0.0) return 0.0;
        var converted = fo4Impulse / WorldScale.UnitsPerMeter;
        return double.IsFinite(converted) && converted > 0.0 ? converted : 0.0;
    }

    public static double ClampImpulseGodot(
        double impulseGodot,
        bool isSourceObject = false,
        double sourceMultiplier = 1.0,
        double maxImpulseGodot = MaxImpulseGodot)
    {
        if (!double.IsFinite(impulseGodot) || impulseGodot <= 0.0) return 0.0;
        if (isSourceObject)
        {
            if (!double.IsFinite(sourceMultiplier) || sourceMultiplier <= 0.0) return 0.0;
            var scaled = impulseGodot * sourceMultiplier;
            return double.IsFinite(scaled) && scaled > 0.0 ? scaled : 0.0;
        }

        if (!double.IsFinite(maxImpulseGodot) || maxImpulseGodot <= 0.0) return 0.0;
        return impulseGodot > maxImpulseGodot ? maxImpulseGodot : impulseGodot;
    }

    public static Vector3 ComputeAngularTumble(double maxMagnitude = DefaultMaxAngularImpulse, int? seed = null)
    {
        if (!double.IsFinite(maxMagnitude) || maxMagnitude <= 0.0) return Vector3.Zero;
        var rng = seed is { } s ? new Random(s) : Random.Shared;

        var axis = new Vector3(
            (float)(rng.NextDouble() * 2.0 - 1.0),
            (float)(rng.NextDouble() * 2.0 - 1.0),
            (float)(rng.NextDouble() * 2.0 - 1.0));
        if (!IsFinite(axis) || axis.LengthSquared() <= EpsilonSq)
            axis = Vector3.UnitX;
        else
            axis = Vector3.Normalize(axis);

        var magnitude = rng.NextDouble() * maxMagnitude;
        if (magnitude > maxMagnitude) magnitude = maxMagnitude;
        return axis * (float)magnitude;
    }

    public static LinearVelocityClampResult ClampLinearVelocity(
        Vector3 velocity,
        double maxSpeedGodot = DefaultMaxLinearVelocityGodot,
        bool isActorBody = false)
    {
        if (!IsFinite(velocity))
            return new LinearVelocityClampResult(Vector3.Zero, WasClamped: true, ShouldRearmRagdollRecovery: isActorBody);

        if (!double.IsFinite(maxSpeedGodot) || maxSpeedGodot <= 0.0)
        {
            var nonZero = velocity.LengthSquared() > 0f;
            return new LinearVelocityClampResult(Vector3.Zero, WasClamped: nonZero, ShouldRearmRagdollRecovery: isActorBody && nonZero);
        }

        var speedSq = (double)velocity.LengthSquared();
        var maxSq = maxSpeedGodot * maxSpeedGodot;
        if (speedSq <= maxSq)
            return new LinearVelocityClampResult(velocity, WasClamped: false, ShouldRearmRagdollRecovery: false);

        var speed = Math.Sqrt(speedSq);
        var scale = (float)(maxSpeedGodot / speed);
        return new LinearVelocityClampResult(velocity * scale, WasClamped: true, ShouldRearmRagdollRecovery: isActorBody);
    }

    public static double WaterBlastRadius(double outerRadius, double waterRadiusRatio = WaterRadiusRatio)
    {
        if (!double.IsFinite(outerRadius) || outerRadius <= 0.0) return 0.0;
        if (!double.IsFinite(waterRadiusRatio) || waterRadiusRatio <= 0.0) return 0.0;
        var result = outerRadius * waterRadiusRatio;
        return double.IsFinite(result) && result > 0.0 ? result : 0.0;
    }

    public static bool ShouldReflectOffWater(bool reflectionEnabled, bool isUnderwater, bool hitWaterSurface) =>
        reflectionEnabled && !isUnderwater && hitWaterSurface;

    public static Vector3 LosProbeStart(Vector3 origin, Vector3 directionToTarget, double bufferGodot = LosBufferGodot)
    {
        if (!IsFinite(origin)) return Vector3.Zero;
        if (!IsFinite(directionToTarget) || !double.IsFinite(bufferGodot) || bufferGodot <= 0.0)
            return origin;
        if (directionToTarget.LengthSquared() <= EpsilonSq)
            return origin;
        return origin + Vector3.Normalize(directionToTarget) * (float)bufferGodot;
    }

    public static bool WithinLosMargin(double distanceGodot, double marginGodot = LosDistanceMarginGodot) =>
        double.IsFinite(distanceGodot) && distanceGodot >= 0.0
        && double.IsFinite(marginGodot) && marginGodot >= 0.0
        && distanceGodot <= marginGodot;

    public static bool IsLineOfSightExemptByDistance(double distanceFo4, double marginFo4 = LosDistanceMarginFo4) =>
        double.IsFinite(distanceFo4) && distanceFo4 >= 0.0
        && double.IsFinite(marginFo4) && marginFo4 >= 0.0
        && distanceFo4 <= marginFo4;
}
