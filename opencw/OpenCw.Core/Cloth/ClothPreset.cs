using System;

namespace OpenCommonwealth.Core.Cloth;

public readonly record struct ClothVec3(float X, float Y, float Z)
{
    public static readonly ClothVec3 Zero = new(0f, 0f, 0f);
    public static readonly ClothVec3 UnitY = new(0f, 1f, 0f);
    public static readonly ClothVec3 UnitZ = new(0f, 0f, 1f);
    public static readonly ClothVec3 Gravity = new(0f, -9.81f, 0f);

    public float LengthSquared => X * X + Y * Y + Z * Z;
    public float Length => MathF.Sqrt(LengthSquared);

    public ClothVec3 Normalized()
    {
        if (!float.IsFinite(X) || !float.IsFinite(Y) || !float.IsFinite(Z))
            return Zero;
        float scale = MathF.Max(MathF.Abs(X), MathF.Max(MathF.Abs(Y), MathF.Abs(Z)));
        if (scale <= 1e-7f)
            return Zero;
        float sx = X / scale;
        float sy = Y / scale;
        float sz = Z / scale;
        float len = MathF.Sqrt(sx * sx + sy * sy + sz * sz);
        return new ClothVec3(sx / len, sy / len, sz / len);
    }

    public static float Dot(ClothVec3 a, ClothVec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public static ClothVec3 Cross(ClothVec3 a, ClothVec3 b) => new(
        a.Y * b.Z - a.Z * b.Y,
        a.Z * b.X - a.X * b.Z,
        a.X * b.Y - a.Y * b.X);

    public static float Distance(ClothVec3 a, ClothVec3 b) => (a - b).Length;

    public static ClothVec3 Lerp(ClothVec3 a, ClothVec3 b, float t) => new(
        a.X + (b.X - a.X) * t,
        a.Y + (b.Y - a.Y) * t,
        a.Z + (b.Z - a.Z) * t);

    public static ClothVec3 operator +(ClothVec3 a, ClothVec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static ClothVec3 operator -(ClothVec3 a, ClothVec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static ClothVec3 operator -(ClothVec3 a) => new(-a.X, -a.Y, -a.Z);
    public static ClothVec3 operator *(ClothVec3 a, float s) => new(a.X * s, a.Y * s, a.Z * s);
    public static ClothVec3 operator *(float s, ClothVec3 a) => new(a.X * s, a.Y * s, a.Z * s);
    public static ClothVec3 operator /(ClothVec3 a, float s) => new(a.X / s, a.Y / s, a.Z / s);
}

public enum ClothMaterialClass
{
    Rigid,
    LightCurtainLinen,
    FlagRipstopCotton,
    HeavyTarpCanvas,
    HangingRagBurlap,
    HeavyCoatWool,
    StructuredLeather,
    BareSkin,
}

public enum ClothPinMode
{
    None,
    TopEdge,
    PoleEdge,
    CornerRidge,
    TwoCornerHang,
    BoneZoneTagged,
}

public enum ClothLodTier
{
    Full,
    Light,
    Rest,
}

public sealed record ClothSimParams(
    ClothMaterialClass MaterialClass,
    float ArealDensityKgM2,
    float StretchCompliance,
    float BendCompliance,
    float TetherStiffness,
    float MaxStretchRatio,
    float AerodynamicDrag,
    float AerodynamicLift,
    float VelocityDamping,
    float CollisionThicknessM,
    float Friction,
    int SubstepsFull,
    int SubstepsLight,
    int IterationsFull,
    int IterationsLight);

public static class ClothPresets
{
    public const float WorldFullLodMeters = 20f;
    public const float WorldLightLodMeters = 45f;
    public const float ActorClothFullLodMeters = 15f;
    public const float ActorClothLightLodMeters = 30f;
    public const float SoftTissueFullLodMeters = 10f;
    public const float SoftTissueLightLodMeters = 20f;

    public static readonly ClothSimParams Rigid = new(
        ClothMaterialClass.Rigid, 1.0f, 0f, 0f, 1f, 1.0f, 0f, 0f, 10f, 0.01f, 0.5f, 1, 1, 1, 1);

    public static readonly ClothSimParams LightCurtainLinen = new(
        ClothMaterialClass.LightCurtainLinen,
        ArealDensityKgM2: 0.14f,
        StretchCompliance: 1.0e-6f,
        BendCompliance: 1.2e-1f,
        TetherStiffness: 0.92f,
        MaxStretchRatio: 1.03f,
        AerodynamicDrag: 1.45f,
        AerodynamicLift: 0.55f,
        VelocityDamping: 0.85f,
        CollisionThicknessM: 0.018f,
        Friction: 0.25f,
        SubstepsFull: 5,
        SubstepsLight: 2,
        IterationsFull: 3,
        IterationsLight: 2);

    public static readonly ClothSimParams FlagRipstopCotton = new(
        ClothMaterialClass.FlagRipstopCotton,
        ArealDensityKgM2: 0.22f,
        StretchCompliance: 5.0e-7f,
        BendCompliance: 6.0e-2f,
        TetherStiffness: 0.95f,
        MaxStretchRatio: 1.025f,
        AerodynamicDrag: 0.95f,
        AerodynamicLift: 0.35f,
        VelocityDamping: 1.10f,
        CollisionThicknessM: 0.015f,
        Friction: 0.20f,
        SubstepsFull: 6,
        SubstepsLight: 2,
        IterationsFull: 3,
        IterationsLight: 2);

    public static readonly ClothSimParams HeavyTarpCanvas = new(
        ClothMaterialClass.HeavyTarpCanvas,
        ArealDensityKgM2: 0.48f,
        StretchCompliance: 2.0e-7f,
        BendCompliance: 1.4e-2f,
        TetherStiffness: 0.97f,
        MaxStretchRatio: 1.02f,
        AerodynamicDrag: 1.55f,
        AerodynamicLift: 0.65f,
        VelocityDamping: 1.10f,
        CollisionThicknessM: 0.022f,
        Friction: 0.40f,
        SubstepsFull: 5,
        SubstepsLight: 2,
        IterationsFull: 3,
        IterationsLight: 2);

    public static readonly ClothSimParams HangingRagBurlap = new(
        ClothMaterialClass.HangingRagBurlap,
        ArealDensityKgM2: 0.30f,
        StretchCompliance: 8.0e-7f,
        BendCompliance: 4.5e-2f,
        TetherStiffness: 0.93f,
        MaxStretchRatio: 1.03f,
        AerodynamicDrag: 1.60f,
        AerodynamicLift: 0.55f,
        VelocityDamping: 0.95f,
        CollisionThicknessM: 0.018f,
        Friction: 0.35f,
        SubstepsFull: 5,
        SubstepsLight: 2,
        IterationsFull: 3,
        IterationsLight: 2);

    public static readonly ClothSimParams HeavyCoatWool = new(
        ClothMaterialClass.HeavyCoatWool,
        ArealDensityKgM2: 0.52f,
        StretchCompliance: 3.0e-7f,
        BendCompliance: 1.8e-2f,
        TetherStiffness: 0.96f,
        MaxStretchRatio: 1.025f,
        AerodynamicDrag: 1.35f,
        AerodynamicLift: 0.45f,
        VelocityDamping: 1.35f,
        CollisionThicknessM: 0.020f,
        Friction: 0.35f,
        SubstepsFull: 5,
        SubstepsLight: 2,
        IterationsFull: 3,
        IterationsLight: 2);

    public static readonly ClothSimParams StructuredLeather = new(
        ClothMaterialClass.StructuredLeather,
        ArealDensityKgM2: 0.78f,
        StretchCompliance: 1.0e-7f,
        BendCompliance: 4.5e-3f,
        TetherStiffness: 0.98f,
        MaxStretchRatio: 1.015f,
        AerodynamicDrag: 0.90f,
        AerodynamicLift: 0.25f,
        VelocityDamping: 2.20f,
        CollisionThicknessM: 0.022f,
        Friction: 0.45f,
        SubstepsFull: 4,
        SubstepsLight: 2,
        IterationsFull: 2,
        IterationsLight: 1);

    public static readonly ClothSimParams BareSkin = new(
        ClothMaterialClass.BareSkin,
        ArealDensityKgM2: 1.05f,
        StretchCompliance: 8.0e-4f,
        BendCompliance: 2.0e-2f,
        TetherStiffness: 0.95f,
        MaxStretchRatio: 1.04f,
        AerodynamicDrag: 0.0f,
        AerodynamicLift: 0.0f,
        VelocityDamping: 6.50f,
        CollisionThicknessM: 0.012f,
        Friction: 0.50f,
        SubstepsFull: 4,
        SubstepsLight: 2,
        IterationsFull: 2,
        IterationsLight: 1);

    public static ClothSimParams For(ClothMaterialClass materialClass) => materialClass switch
    {
        ClothMaterialClass.LightCurtainLinen => LightCurtainLinen,
        ClothMaterialClass.FlagRipstopCotton => FlagRipstopCotton,
        ClothMaterialClass.HeavyTarpCanvas => HeavyTarpCanvas,
        ClothMaterialClass.HangingRagBurlap => HangingRagBurlap,
        ClothMaterialClass.HeavyCoatWool => HeavyCoatWool,
        ClothMaterialClass.StructuredLeather => StructuredLeather,
        ClothMaterialClass.BareSkin => BareSkin,
        _ => Rigid,
    };

    public static ClothLodTier SelectLod(float distanceMeters, float fullRadiusMeters, float lightRadiusMeters)
    {
        if (!float.IsFinite(distanceMeters) || distanceMeters < 0f)
            return ClothLodTier.Rest;
        if (distanceMeters <= fullRadiusMeters)
            return ClothLodTier.Full;
        if (distanceMeters <= lightRadiusMeters)
            return ClothLodTier.Light;
        return ClothLodTier.Rest;
    }
}
