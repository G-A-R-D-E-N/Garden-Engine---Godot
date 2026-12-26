using System;

namespace OpenCommonwealth.Services.Physics;

public readonly record struct PickCapsuleSpec(float Height, float Radius, float CenterX, float CenterY, float CenterZ);

public readonly record struct PickBoxSize(float X, float Y, float Z);

public static class NpcPickBodyRules
{
    public const float MinHeight = 0.6f;
    public const float MaxHeight = 4f;
    public const float DefaultHeight = 1.8f;
    public const float DefaultRadius = 0.35f;
    public const float MinRadius = 0.2f;
    public const float MaxRadius = 0.4f;
    public const float MinCorpseExtent = 0.3f;
    public const float CorpsePadding = 0.15f;
    public const double CorpseRefitIntervalSeconds = 0.2;

    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    public static PickCapsuleSpec DefaultStandingCapsule() =>
        new(DefaultHeight, DefaultRadius, 0f, DefaultHeight / 2f, 0f);

    public static PickCapsuleSpec ComputeStandingCapsule(
        float sizeX,
        float sizeY,
        float sizeZ,
        float centerX,
        float centerY,
        float centerZ)
    {
        if (!float.IsFinite(sizeX) || !float.IsFinite(sizeY) || !float.IsFinite(sizeZ)
            || !float.IsFinite(centerX) || !float.IsFinite(centerY) || !float.IsFinite(centerZ)
            || sizeY < MinHeight || sizeY > MaxHeight)
            return DefaultStandingCapsule();
        float radiusLimit = MathF.Min(MaxRadius, sizeY * 0.5f);
        float radiusMin = MathF.Min(MinRadius, radiusLimit);
        float radius = Math.Clamp(MathF.Max(sizeX, sizeZ) / 2f, radiusMin, radiusLimit);
        return new PickCapsuleSpec(sizeY, radius, centerX, centerY, centerZ);
    }

    public static PickBoxSize ComputeCorpseBoxSize(float sizeX, float sizeY, float sizeZ)
    {
        float pad = 2f * CorpsePadding;
        return new PickBoxSize(
            float.IsFinite(sizeX) ? MathF.Max(sizeX + pad, MinCorpseExtent) : MinCorpseExtent,
            float.IsFinite(sizeY) ? MathF.Max(sizeY + pad, MinCorpseExtent) : MinCorpseExtent,
            float.IsFinite(sizeZ) ? MathF.Max(sizeZ + pad, MinCorpseExtent) : MinCorpseExtent);
    }

    public static bool CorpseRefitDue(double age, ref double nextRefit)
    {
        if (!double.IsFinite(age) || age < nextRefit) return false;
        nextRefit = age + CorpseRefitIntervalSeconds;
        return true;
    }

    public static ulong SeedFor(string placedRefKey)
    {
        ArgumentNullException.ThrowIfNull(placedRefKey);
        ulong hash = FnvOffsetBasis;
        for (int i = 0; i < placedRefKey.Length; i++)
            hash = (hash ^ placedRefKey[i]) * FnvPrime;
        return hash;
    }

    public static ulong StaggerMillis(string placedRefKey) =>
        SeedFor(placedRefKey) % 1000UL;
}
