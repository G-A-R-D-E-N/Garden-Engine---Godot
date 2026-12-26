using System;

namespace OpenCommonwealth.Core.Cloth;

public readonly record struct ClothCapsule(ClothVec3 A, ClothVec3 B, float Radius, float Friction);

public readonly record struct ClothWindState(
    ClothVec3 VelocityMps,
    float GustStrength,
    float TurbulenceFrequencyHz,
    float TimeSeconds,
    bool IsInterior)
{
    public static readonly ClothWindState Calm = new(ClothVec3.Zero, 0f, 0.8f, 0f, false);

    public static ClothWindState CreateShelteredDraft(float baseDraftMps, float windScale, float elapsedSeconds)
    {
        float draft = baseDraftMps * windScale * (0.65f + 0.35f * MathF.Sin(elapsedSeconds * 0.55f));
        return new ClothWindState(
            new ClothVec3(draft * 0.35f, 0f, draft),
            0.20f,
            0.45f,
            elapsedSeconds,
            true);
    }
}

public static class ClothCollisionMath
{
    public const float AirDensityKgM3 = 1.225f;

    public static bool ResolveCapsule(
        ClothVec3 position,
        ClothVec3 prevPosition,
        in ClothCapsule capsule,
        float thickness,
        out ClothVec3 corrected)
    {
        if (!HasFiniteInputs(position, prevPosition, in capsule, thickness))
        {
            corrected = position;
            return false;
        }

        ClothVec3 ab = capsule.B - capsule.A;
        float abLenSq = ab.LengthSquared;
        float t = abLenSq > 1e-8f && float.IsFinite(abLenSq)
            ? Math.Clamp(ClothVec3.Dot(position - capsule.A, ab) / abLenSq, 0f, 1f)
            : 0f;

        ClothVec3 closest = capsule.A + ab * t;
        ClothVec3 diff = position - closest;
        float minDist = capsule.Radius + thickness;
        float distSq = diff.LengthSquared;

        if (!float.IsFinite(minDist) || minDist <= 0f || !float.IsFinite(distSq) || distSq >= minDist * minDist)
        {
            corrected = position;
            return false;
        }

        ClothVec3 normal;
        if (distSq > 1e-10f)
        {
            normal = diff / MathF.Sqrt(distSq);
        }
        else
        {
            ClothVec3 fallback = MathF.Abs(ab.Y) < 0.9f ? ClothVec3.UnitY : new ClothVec3(1f, 0f, 0f);
            normal = ClothVec3.Cross(ab, fallback).Normalized();
            if (normal.LengthSquared < 0.5f)
                normal = new ClothVec3(0f, 0f, 1f);
        }

        ClothVec3 pushed = closest + normal * minDist;
        ClothVec3 disp = pushed - prevPosition;
        float vn = ClothVec3.Dot(disp, normal);
        ClothVec3 tang = disp - normal * vn;
        float friction = float.IsFinite(capsule.Friction) ? Math.Clamp(capsule.Friction, 0f, 1f) : 0f;
        corrected = prevPosition + normal * vn + tang * (1f - friction);
        return true;
    }

    private static bool HasFiniteInputs(ClothVec3 position, ClothVec3 prevPosition, in ClothCapsule capsule, float thickness) =>
        IsFinite(position) && IsFinite(prevPosition)
        && IsFinite(capsule.A) && IsFinite(capsule.B)
        && float.IsFinite(capsule.Radius) && float.IsFinite(thickness);

    private static bool IsFinite(ClothVec3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    public static float SignedCapsuleClearance(ClothVec3 point, in ClothCapsule capsule)
    {
        ClothVec3 ab = capsule.B - capsule.A;
        float abLenSq = ab.LengthSquared;
        float t = abLenSq > 1e-8f
            ? Math.Clamp(ClothVec3.Dot(point - capsule.A, ab) / abLenSq, 0f, 1f)
            : 0f;
        ClothVec3 closest = capsule.A + ab * t;
        return ClothVec3.Distance(point, closest) - capsule.Radius;
    }

    public static ClothVec3 EvaluateWindAt(ClothVec3 position, in ClothWindState wind)
    {
        float speed = wind.VelocityMps.Length;
        if (speed <= 1e-4f)
            return ClothVec3.Zero;

        ClothVec3 dir = wind.VelocityMps / speed;
        ClothVec3 side = ClothVec3.Cross(ClothVec3.UnitY, dir);
        if (side.LengthSquared < 1e-4f)
            side = new ClothVec3(1f, 0f, 0f);
        else
            side = side.Normalized();

        float along = ClothVec3.Dot(position, dir);
        float across = ClothVec3.Dot(position, side);
        float freq = MathF.Max(wind.TurbulenceFrequencyHz, 0.1f);
        float phase1 = along * 2.4f - wind.TimeSeconds * (2.6f + 0.45f * speed) * freq + across * 0.9f;
        float phase2 = along * 4.2f - wind.TimeSeconds * (3.8f + 0.55f * speed) * freq - position.Y * 1.4f;

        float gust = Math.Clamp(wind.GustStrength, 0f, 1.5f);
        float waveAlong = 0.55f * MathF.Sin(phase1) + 0.25f * MathF.Sin(phase2);
        float waveSide = 0.40f * MathF.Cos(phase1 * 0.85f + 0.7f) + 0.20f * MathF.Sin(phase2 * 1.15f);
        float waveUp = 0.14f * MathF.Sin(phase1 * 1.3f - 0.4f);

        ClothVec3 flutter = (dir * (0.22f * waveAlong) + side * (0.28f * waveSide) + ClothVec3.UnitY * (0.10f * waveUp)) * (speed * (0.20f + 0.35f * gust));
        return wind.VelocityMps + flutter;
    }

    public static ClothVec3 ComputeAerodynamicForce(
        ClothVec3 relativeVelocity,
        ClothVec3 unitNormal,
        float triangleArea,
        float dragCoefficient,
        float liftCoefficient)
    {
        float relSpeed = relativeVelocity.Length;
        if (relSpeed <= 1e-5f || triangleArea <= 1e-8f)
            return ClothVec3.Zero;

        float vDotN = ClothVec3.Dot(relativeVelocity, unitNormal);
        float dynamicPressure = 0.5f * AirDensityKgM3 * triangleArea * relSpeed;
        ClothVec3 drag = unitNormal * (dragCoefficient * vDotN);
        ClothVec3 tangential = relativeVelocity - unitNormal * vDotN;
        ClothVec3 lift = tangential * (liftCoefficient * MathF.Abs(vDotN) / relSpeed);
        return (drag + lift) * dynamicPressure;
    }
}
