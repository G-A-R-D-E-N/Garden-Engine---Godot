using System;
using System.Numerics;

namespace OpenCommonwealth.Services.Physics;

public enum BuoyancyPartRole : byte
{
    Body,
    Extremity,
    Excluded,
}

public readonly record struct BuoyancyShapeSample(
    float MaterialBuoyancy,
    float Weight = 1f,
    BuoyancyPartRole Role = BuoyancyPartRole.Body);

public readonly record struct BuoyancyStepInput(
    float SubmersionFraction,
    float MaterialBuoyancy,
    float VerticalSpeed,
    float HorizontalSpeed,
    float DeltaTime,
    bool WasSubmerged,
    float MinSplashSpeed = ClutterBuoyancyRules.DefaultSplashSpeedThreshold);

public readonly record struct BuoyancyStepResult(
    float EffectiveBuoyancy,
    float VerticalVelocity,
    float HorizontalVelocity,
    bool TriggerSplash);

public static class ClutterBuoyancyRules
{
    public const float BodyPartMultiplier = 1.0f;
    public const float ExtremityPartMultiplier = -0.3f;
    public const float LowSubmersionThreshold = 0.25f;
    public const float LowSubmersionBoostFactor = 1.35f;
    public const float DefaultVerticalDragPerSecond = 3.2f;
    public const float DefaultHorizontalDragPerSecond = 1.6f;
    public const float DefaultSplashSpeedThreshold = 0.85f;
    public const float DefaultThinAxisRatio = 0.35f;
    public const float DefaultThinAxisOffsetScale = 0.25f;

    public static float PartRoleMultiplier(
        BuoyancyPartRole role,
        float bodyMultiplier = BodyPartMultiplier,
        float extremityMultiplier = ExtremityPartMultiplier) => role switch
    {
        BuoyancyPartRole.Body => float.IsFinite(bodyMultiplier) ? bodyMultiplier : BodyPartMultiplier,
        BuoyancyPartRole.Extremity => float.IsFinite(extremityMultiplier) ? extremityMultiplier : ExtremityPartMultiplier,
        _ => 0f,
    };

    public static float ComputeCompositeBuoyancy(
        ReadOnlySpan<BuoyancyShapeSample> samples,
        float bodyMultiplier = BodyPartMultiplier,
        float extremityMultiplier = ExtremityPartMultiplier)
    {
        float weightedSum = 0f;
        float totalWeight = 0f;
        for (int i = 0; i < samples.Length; i++)
        {
            var sample = samples[i];
            if (sample.Role == BuoyancyPartRole.Excluded)
                continue;
            if (!float.IsFinite(sample.MaterialBuoyancy) || !float.IsFinite(sample.Weight) || sample.Weight <= 0f)
                continue;
            float roleMult = PartRoleMultiplier(sample.Role, bodyMultiplier, extremityMultiplier);
            weightedSum += sample.MaterialBuoyancy * roleMult * sample.Weight;
            totalWeight += sample.Weight;
        }
        return totalWeight > 0f ? weightedSum / totalWeight : 0f;
    }

    public static float ApplyLowSubmersionBoost(
        float baseBuoyancy,
        float submersionFraction,
        float threshold = LowSubmersionThreshold,
        float boostFactor = LowSubmersionBoostFactor)
    {
        if (!float.IsFinite(baseBuoyancy) || !float.IsFinite(submersionFraction))
            return 0f;
        float clampedSub = Math.Clamp(submersionFraction, 0f, 1f);
        if (clampedSub <= 0f)
            return 0f;
        if (!float.IsFinite(threshold) || threshold <= 0f || !float.IsFinite(boostFactor) || boostFactor <= 1f)
            return baseBuoyancy;
        if (clampedSub >= threshold)
            return baseBuoyancy;
        float t = 1f - clampedSub / threshold;
        float multiplier = 1f + (boostFactor - 1f) * t;
        return baseBuoyancy * multiplier;
    }

    public static Vector3 ComputeThinAxisOffset(
        Vector3 halfExtents,
        float thinAxisRatio = DefaultThinAxisRatio,
        float offsetScale = DefaultThinAxisOffsetScale)
    {
        if (!IsFinite(halfExtents) || !float.IsFinite(thinAxisRatio) || !float.IsFinite(offsetScale) || offsetScale <= 0f)
            return Vector3.Zero;

        float ax = MathF.Abs(halfExtents.X);
        float ay = MathF.Abs(halfExtents.Y);
        float az = MathF.Abs(halfExtents.Z);
        float maxExtent = MathF.Max(ax, MathF.Max(ay, az));
        if (maxExtent <= 1e-6f)
            return Vector3.Zero;

        float minExtent = MathF.Min(ax, MathF.Min(ay, az));
        if (minExtent / maxExtent > thinAxisRatio)
            return Vector3.Zero;

        float offset = minExtent * offsetScale;
        if (ax <= ay && ax <= az)
            return new Vector3(offset, 0f, 0f);
        if (ay <= ax && ay <= az)
            return new Vector3(0f, offset, 0f);
        return new Vector3(0f, 0f, offset);
    }

    public static (float VerticalVelocity, float HorizontalVelocity) ApplySplitWaterDrag(
        float verticalSpeed,
        float horizontalSpeed,
        float submersionFraction,
        float dt,
        float verticalDragPerSecond = DefaultVerticalDragPerSecond,
        float horizontalDragPerSecond = DefaultHorizontalDragPerSecond)
    {
        float safeV = float.IsFinite(verticalSpeed) ? verticalSpeed : 0f;
        float safeH = float.IsFinite(horizontalSpeed) ? horizontalSpeed : 0f;
        if (!float.IsFinite(submersionFraction) || !float.IsFinite(dt) || dt <= 0f || submersionFraction <= 0f)
            return (safeV, safeH);

        float sub = Math.Clamp(submersionFraction, 0f, 1f);
        float vDrag = float.IsFinite(verticalDragPerSecond) && verticalDragPerSecond > 0f ? verticalDragPerSecond : 0f;
        float hDrag = float.IsFinite(horizontalDragPerSecond) && horizontalDragPerSecond > 0f ? horizontalDragPerSecond : 0f;

        float vFactor = MathF.Exp(-vDrag * sub * dt);
        float hFactor = MathF.Exp(-hDrag * sub * dt);
        return (safeV * vFactor, safeH * hFactor);
    }

    public static bool ShouldTriggerSplash(
        bool wasSubmerged,
        bool isSubmerged,
        float verticalSpeed,
        float horizontalSpeed,
        float minSplashSpeed = DefaultSplashSpeedThreshold)
    {
        if (wasSubmerged || !isSubmerged)
            return false;
        if (!float.IsFinite(verticalSpeed) || !float.IsFinite(horizontalSpeed) || !float.IsFinite(minSplashSpeed))
            return false;
        float speedSq = verticalSpeed * verticalSpeed + horizontalSpeed * horizontalSpeed;
        float threshold = MathF.Max(0f, minSplashSpeed);
        return speedSq >= threshold * threshold;
    }

    public static BuoyancyStepResult Step(
        in BuoyancyStepInput input,
        float verticalDragPerSecond = DefaultVerticalDragPerSecond,
        float horizontalDragPerSecond = DefaultHorizontalDragPerSecond)
    {
        float sub = float.IsFinite(input.SubmersionFraction) ? Math.Clamp(input.SubmersionFraction, 0f, 1f) : 0f;
        bool isSubmerged = sub > 0f;
        bool splash = ShouldTriggerSplash(
            input.WasSubmerged,
            isSubmerged,
            input.VerticalSpeed,
            input.HorizontalSpeed,
            input.MinSplashSpeed);
        float effectiveBuoyancy = ApplyLowSubmersionBoost(input.MaterialBuoyancy, sub);
        var (vy, vh) = ApplySplitWaterDrag(
            input.VerticalSpeed,
            input.HorizontalSpeed,
            sub,
            input.DeltaTime,
            verticalDragPerSecond,
            horizontalDragPerSecond);
        return new BuoyancyStepResult(effectiveBuoyancy, vy, vh, splash);
    }

    public static float ResolveMaterialBuoyancy(
        uint materialCrc,
        Func<uint, float?>? buoyancyLookup,
        float fallback = 0f)
    {
        float safeFallback = float.IsFinite(fallback) ? fallback : 0f;
        if (buoyancyLookup is null || materialCrc == 0)
            return safeFallback;
        float? lookedUp = buoyancyLookup(materialCrc);
        return lookedUp is { } value && float.IsFinite(value) ? value : safeFallback;
    }

    public static BuoyancyStepResult StepWithMaterialLookup(
        in BuoyancyStepInput input,
        uint materialCrc,
        Func<uint, float?>? buoyancyLookup,
        float verticalDragPerSecond = DefaultVerticalDragPerSecond,
        float horizontalDragPerSecond = DefaultHorizontalDragPerSecond)
    {
        float resolved = ResolveMaterialBuoyancy(materialCrc, buoyancyLookup, input.MaterialBuoyancy);
        var resolvedInput = input with { MaterialBuoyancy = resolved };
        return Step(in resolvedInput, verticalDragPerSecond, horizontalDragPerSecond);
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
