using System;

namespace OpenCommonwealth.Services.Combat;

/// <summary>Inputs for evaluating ranged weapon angular spread in radians.</summary>
public readonly record struct RangedSpreadInput(
    float BaseSpreadDegrees,
    float StyleAccuracyMult = 1f,
    float TargetSpeedMetersPerSec = 0f,
    bool TargetCrouching = false,
    bool ShooterArmCrippled = false,
    bool ShooterHeadCrippled = false,
    float DistanceMeters = 10f,
    bool Suppressed = false,
    bool BlindFiring = false,
    float? MinSpreadDegrees = null,
    float? MaxSpreadDegrees = null);

/// <summary>Result of checking whether an ally obstructs a shooter's firing corridor.</summary>
public readonly record struct FriendlyFireCheckResult(
    bool Blocked,
    float StrafeSignX,
    float StrafeSignZ);

/// <summary>Pure geometric line-of-fire checks and accuracy spread math for ranged combat AI.</summary>
public static class CombatLineOfFire
{
    public const float DefaultAllyRadiusMeters = 0.55f;
    public const float DefaultBaseSpreadDegrees = 2.5f;
    public const float MaxSpreadDegrees = 18f;
    public const float MinSpreadDegrees = 0.35f;

    /// <summary>
    /// Returns true if an ally cylinder around <paramref name="ally"/> intrudes into the firing segment
    /// from <paramref name="muzzle"/> to <paramref name="target"/>, and suggests a lateral strafe unit vector.
    /// </summary>
    public static FriendlyFireCheckResult CheckAllyInLane(
        float muzzleX, float muzzleY, float muzzleZ,
        float targetX, float targetY, float targetZ,
        float allyX, float allyY, float allyZ,
        float allyRadiusMeters = DefaultAllyRadiusMeters,
        float allyHeightMeters = 1.9f)
    {
        float segX = targetX - muzzleX;
        float segY = targetY - muzzleY;
        float segZ = targetZ - muzzleZ;
        float segLenSq = segX * segX + segY * segY + segZ * segZ;
        if (!float.IsFinite(segLenSq) || segLenSq < 1e-6f)
            return new FriendlyFireCheckResult(false, 0f, 0f);

        float relX = allyX - muzzleX;
        float relY = allyY - muzzleY;
        float relZ = allyZ - muzzleZ;
        float t = (relX * segX + relY * segY + relZ * segZ) / segLenSq;
        // Only consider allies strictly in front of the muzzle and ahead of the target.
        if (t <= 0.02f || t >= 0.98f)
            return new FriendlyFireCheckResult(false, 0f, 0f);

        float closestX = muzzleX + segX * t;
        float closestY = muzzleY + segY * t;
        float closestZ = muzzleZ + segZ * t;
        float dx = closestX - allyX;
        float dz = closestZ - allyZ;
        float dy = closestY - allyY;
        float horizDistSq = dx * dx + dz * dz;
        float radius = float.IsFinite(allyRadiusMeters) && allyRadiusMeters > 0f ? allyRadiusMeters : DefaultAllyRadiusMeters;
        float halfHeight = float.IsFinite(allyHeightMeters) && allyHeightMeters > 0f ? allyHeightMeters * 0.6f : 1.15f;
        if (horizDistSq > radius * radius || MathF.Abs(dy) > halfHeight)
            return new FriendlyFireCheckResult(false, 0f, 0f);

        // Compute horizontal right-hand vector perpendicular to the firing line.
        float horizLen = MathF.Sqrt(segX * segX + segZ * segZ);
        if (horizLen < 1e-4f)
            return new FriendlyFireCheckResult(true, 1f, 0f);
        float rightX = -segZ / horizLen;
        float rightZ = segX / horizLen;
        // Step away from the side the ally occupies relative to the firing ray.
        float allySide = (allyX - closestX) * rightX + (allyZ - closestZ) * rightZ;
        float sign = allySide >= 0f ? -1f : 1f;
        return new FriendlyFireCheckResult(true, rightX * sign, rightZ * sign);
    }

    /// <summary>Computes effective angular spread in radians using weapon spread, style accuracy, target motion, and injuries.</summary>
    public static float SpreadRadians(in RangedSpreadInput input)
    {
        float deg = float.IsFinite(input.BaseSpreadDegrees) && input.BaseSpreadDegrees > 0f
            ? input.BaseSpreadDegrees
            : DefaultBaseSpreadDegrees;
        float accuracy = float.IsFinite(input.StyleAccuracyMult) && input.StyleAccuracyMult > 0.05f
            ? Math.Clamp(input.StyleAccuracyMult, 0.25f, 4f)
            : 1f;
        // Higher accuracy multiplier tightens spread; lower widens it.
        deg /= accuracy;

        float speed = float.IsFinite(input.TargetSpeedMetersPerSec) && input.TargetSpeedMetersPerSec > 0f
            ? input.TargetSpeedMetersPerSec
            : 0f;
        deg += Math.Min(speed * 0.55f, 4.5f);
        if (input.TargetCrouching) deg *= 1.15f;
        if (input.ShooterArmCrippled) deg *= 1.75f;
        if (input.ShooterHeadCrippled) deg *= 1.55f;
        if (input.Suppressed) deg *= 1.45f;
        if (input.BlindFiring) deg *= 2.1f;

        float dist = float.IsFinite(input.DistanceMeters) && input.DistanceMeters > 0f ? input.DistanceMeters : 0f;
        if (dist > 25f)
            deg += Math.Min((dist - 25f) * 0.08f, 3.5f);

        float minDeg = input.MinSpreadDegrees is { } min && float.IsFinite(min) && min >= 0f
            ? min
            : MinSpreadDegrees;
        float maxDeg = input.MaxSpreadDegrees is { } max && float.IsFinite(max) && max >= minDeg
            ? max
            : Math.Max(minDeg, MaxSpreadDegrees);
        deg = Math.Clamp(deg, minDeg, maxDeg);
        return deg * (MathF.PI / 180f);
    }

    /// <summary>
    /// Applies deterministic/rolled yaw and pitch offsets inside a cone of half-angle <paramref name="spreadRadians"/>.
    /// <paramref name="rollA"/> and <paramref name="rollB"/> are in [0, 1).
    /// </summary>
    public static (float X, float Y, float Z) ApplySpread(
        float dirX, float dirY, float dirZ,
        float spreadRadians,
        double rollA,
        double rollB)
    {
        float len = MathF.Sqrt(dirX * dirX + dirY * dirY + dirZ * dirZ);
        if (!float.IsFinite(len) || len < 1e-6f)
            return (0f, 0f, -1f);
        float fx = dirX / len;
        float fy = dirY / len;
        float fz = dirZ / len;
        if (!float.IsFinite(spreadRadians) || spreadRadians <= 1e-6f)
            return (fx, fy, fz);

        double u = Math.Clamp(rollA, 0.0, 0.999999);
        double v = Math.Clamp(rollB, 0.0, 0.999999);
        float theta = spreadRadians * MathF.Sqrt((float)u);
        float phi = (float)(2.0 * Math.PI * v);

        // Build orthonormal basis around forward.
        float upX = MathF.Abs(fy) > 0.9f ? 1f : 0f;
        float upY = MathF.Abs(fy) > 0.9f ? 0f : 1f;
        float upZ = 0f;
        float rx = upY * fz - upZ * fy;
        float ry = upZ * fx - upX * fz;
        float rz = upX * fy - upY * fx;
        float rLen = MathF.Sqrt(rx * rx + ry * ry + rz * rz);
        if (rLen < 1e-6f) return (fx, fy, fz);
        rx /= rLen;
        ry /= rLen;
        rz /= rLen;

        float bx = fy * rz - fz * ry;
        float by = fz * rx - fx * rz;
        float bz = fx * ry - fy * rx;

        float sinT = MathF.Sin(theta);
        float cosT = MathF.Cos(theta);
        float offR = MathF.Cos(phi) * sinT;
        float offB = MathF.Sin(phi) * sinT;

        float ox = fx * cosT + rx * offR + bx * offB;
        float oy = fy * cosT + ry * offR + by * offB;
        float oz = fz * cosT + rz * offR + bz * offB;
        float oLen = MathF.Sqrt(ox * ox + oy * oy + oz * oz);
        return oLen > 1e-6f ? (ox / oLen, oy / oLen, oz / oLen) : (fx, fy, fz);
    }
}
