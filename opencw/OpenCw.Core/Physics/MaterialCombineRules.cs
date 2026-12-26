using System;

namespace OpenCommonwealth.Services.Physics;

public enum CombinePolicy
{
    Average = 0,
    Min = 1,
    Max = 2,
    GeometricMean = 3,
}

public enum MassChangerCategory
{
    Ignore = 0,
    Debris = 1,
    Heavy = 2,
}

public readonly record struct ContactMaterialProps(
    float StaticFriction,
    float DynamicFriction,
    float Restitution,
    float MaxImpulse = 0f,
    CombinePolicy DynamicFrictionPolicy = CombinePolicy.GeometricMean,
    CombinePolicy RestitutionPolicy = CombinePolicy.GeometricMean,
    MassChangerCategory MassCategory = MassChangerCategory.Ignore,
    float HeavyObjectFactor = 1f)
{
    public static readonly ContactMaterialProps Default = new(
        StaticFriction: 0.5f,
        DynamicFriction: 0.5f,
        Restitution: 0.1f,
        MaxImpulse: 0f,
        DynamicFrictionPolicy: CombinePolicy.GeometricMean,
        RestitutionPolicy: CombinePolicy.GeometricMean,
        MassCategory: MassChangerCategory.Ignore,
        HeavyObjectFactor: 1f);
}

public readonly record struct CombinedContactMaterial(
    float StaticFriction,
    float DynamicFriction,
    float Restitution,
    float MaxImpulse);

public readonly record struct ClippedImpulseResult(
    float Impulse,
    float ClippedFraction,
    bool WasClipped);

public static class MaterialCombineRules
{
    public static float CombineScalar(float a, float b, CombinePolicy policy)
    {
        float sa = SanitizeNonNegative(a);
        float sb = SanitizeNonNegative(b);
        return policy switch
        {
            CombinePolicy.Average => (sa + sb) * 0.5f,
            CombinePolicy.Min => MathF.Min(sa, sb),
            CombinePolicy.Max => MathF.Max(sa, sb),
            CombinePolicy.GeometricMean => MathF.Sqrt(sa * sb),
            _ => (sa + sb) * 0.5f,
        };
    }

    public static CombinePolicy ResolveEffectivePolicy(CombinePolicy policyA, CombinePolicy policyB)
    {
        if (policyA == CombinePolicy.Min || policyB == CombinePolicy.Min) return CombinePolicy.Min;
        if (policyA == CombinePolicy.Max || policyB == CombinePolicy.Max) return CombinePolicy.Max;
        if (policyA == CombinePolicy.Average || policyB == CombinePolicy.Average) return CombinePolicy.Average;
        return CombinePolicy.GeometricMean;
    }

    public static CombinedContactMaterial Combine(in ContactMaterialProps a, in ContactMaterialProps b)
    {
        float staticFriction = MathF.Max(
            SanitizeNonNegative(a.StaticFriction),
            SanitizeNonNegative(b.StaticFriction));

        float dynamicFriction = CombineScalar(
            a.DynamicFriction,
            b.DynamicFriction,
            ResolveEffectivePolicy(a.DynamicFrictionPolicy, b.DynamicFrictionPolicy));

        float restitution = CombineScalar(
            a.Restitution,
            b.Restitution,
            ResolveEffectivePolicy(a.RestitutionPolicy, b.RestitutionPolicy));

        float maxA = SanitizeNonNegative(a.MaxImpulse);
        float maxB = SanitizeNonNegative(b.MaxImpulse);
        float maxImpulse = (maxA > 0f && maxB > 0f)
            ? MathF.Min(maxA, maxB)
            : (maxA > 0f ? maxA : maxB);

        return new CombinedContactMaterial(staticFriction, dynamicFriction, restitution, maxImpulse);
    }

    public static ClippedImpulseResult ClipImpulse(float rawImpulse, float maxImpulse)
    {
        if (!float.IsFinite(rawImpulse) || rawImpulse <= 0f)
            return new ClippedImpulseResult(0f, 0f, false);

        if (!float.IsFinite(maxImpulse) || maxImpulse <= 0f || rawImpulse <= maxImpulse)
            return new ClippedImpulseResult(rawImpulse, 0f, false);

        float clippedFraction = (rawImpulse - maxImpulse) / rawImpulse;
        return new ClippedImpulseResult(maxImpulse, clippedFraction, true);
    }

    public static float ComputeMassResponseFactor(MassChangerCategory category, float heavyObjectFactor = 1f) => category switch
    {
        MassChangerCategory.Debris => 0f,
        MassChangerCategory.Heavy => (float.IsFinite(heavyObjectFactor) && heavyObjectFactor > 0f)
            ? MathF.Max(1f, heavyObjectFactor)
            : 1f,
        _ => 1f,
    };

    public static (float FactorA, float FactorB) ResolveMassChangerPair(
        in ContactMaterialProps a,
        in ContactMaterialProps b)
    {
        if (a.MassCategory == MassChangerCategory.Debris && b.MassCategory != MassChangerCategory.Debris)
            return (0f, 1f);
        if (b.MassCategory == MassChangerCategory.Debris && a.MassCategory != MassChangerCategory.Debris)
            return (1f, 0f);
        if (a.MassCategory == MassChangerCategory.Debris && b.MassCategory == MassChangerCategory.Debris)
            return (1f, 1f);

        float heavyA = a.MassCategory == MassChangerCategory.Heavy
            ? ComputeMassResponseFactor(MassChangerCategory.Heavy, a.HeavyObjectFactor)
            : 1f;
        float heavyB = b.MassCategory == MassChangerCategory.Heavy
            ? ComputeMassResponseFactor(MassChangerCategory.Heavy, b.HeavyObjectFactor)
            : 1f;

        if (heavyA > 1f || heavyB > 1f)
            return (1f / heavyA, 1f / heavyB);

        return (1f, 1f);
    }

    private static float SanitizeNonNegative(float value) =>
        float.IsFinite(value) && value > 0f ? value : 0f;
}
