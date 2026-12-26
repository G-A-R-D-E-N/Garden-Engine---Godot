using System;

namespace OpenCommonwealth.Services.Navigation;

/// <summary>Per-race or per-actor locomotion capability flags and vertical traversal limits.</summary>
public readonly record struct NavCapabilities(
    bool CanSwim = true,
    bool CanJump = true,
    bool CanVault = false,
    float MaxDropMeters = NavLinkRules.MaxDropDownMeters,
    float MaxJumpMeters = 1.6f)
{
    public static readonly NavCapabilities Human = new(CanSwim: true, CanJump: true, CanVault: true, MaxDropMeters: 4.0f, MaxJumpMeters: 1.6f);
    public static readonly NavCapabilities PowerArmor = new(CanSwim: false, CanJump: false, CanVault: false, MaxDropMeters: 6.0f, MaxJumpMeters: 0.9f);
    public static readonly NavCapabilities Robot = new(CanSwim: false, CanJump: false, CanVault: false, MaxDropMeters: 2.5f, MaxJumpMeters: 0.75f);

    public uint ToLayerMask(bool large = false)
    {
        uint mask = CanSwim
            ? (large ? NavProfile.LargeAllowed : NavProfile.AllTriangles)
            : (large ? NavProfile.DryLarge : NavProfile.DryNormal);
        if (CanSwim) mask |= NavProfile.WaterAllowed;
        if (CanJump) mask |= NavProfile.JumpAllowed;
        if (CanVault) mask |= NavProfile.VaultAllowed;
        return mask;
    }
}

public enum NavTraversalMode
{
    Ground,
    JumpArc,
    FallDrop,
    Swim,
}

/// <summary>Computes gravity-driven jump/drop arcs and swim transitions for non-flat navmesh links.</summary>
public static class NavTraversal
{
    public const float GravityMetersPerSecSq = 18.0f;
    public const float MinDropHeightMeters = 0.65f;
    public const float MinJumpRiseMeters = 0.55f;
    public const float SwimDepthFraction = 0.65f;

    public static NavTraversalMode ClassifySegment(
        float startY,
        float endY,
        float? waterSurfaceY = null,
        float actorHeightMeters = 1.8f,
        bool canSwim = true)
    {
        if (canSwim && waterSurfaceY is { } surface && float.IsFinite(surface))
        {
            float depth = surface - startY;
            if (depth >= actorHeightMeters * SwimDepthFraction)
                return NavTraversalMode.Swim;
        }
        float deltaY = endY - startY;
        if (deltaY >= MinJumpRiseMeters) return NavTraversalMode.JumpArc;
        if (deltaY <= -MinDropHeightMeters) return NavTraversalMode.FallDrop;
        return NavTraversalMode.Ground;
    }

    /// <summary>
    /// Samples a ballistic jump or fall arc between startY and endY for normalized progress <paramref name="t"/> in [0, 1].
    /// </summary>
    public static float SampleArcY(float startY, float endY, float t, NavTraversalMode mode, float apexBonusMeters = 0.55f)
    {
        float u = Math.Clamp(t, 0f, 1f);
        float linear = startY + (endY - startY) * u;
        if (mode == NavTraversalMode.JumpArc)
        {
            float peak = Math.Max(0.2f, apexBonusMeters);
            return linear + 4f * peak * u * (1f - u);
        }
        if (mode == NavTraversalMode.FallDrop)
        {
            // Gravity ease-in curve: drop accelerates downward rather than sliding linearly.
            return startY + (endY - startY) * (u * u);
        }
        return linear;
    }
}

/// <summary>Velocity-aware collision avoidance and stationary-actor doorway yield helper.</summary>
public static class NavVelocityAvoidance
{
    public const float PredictionHorizonSeconds = 0.9f;
    public const float MinYieldGapMeters = 1.15f;

    /// <summary>
    /// Computes lateral avoidance push using predicted future positions of both actors over a short horizon.
    /// </summary>
    public static (float PushX, float PushZ) PredictPush(
        float myX, float myZ, float myVx, float myVz, float myRadius,
        float otherX, float otherZ, float otherVx, float otherVz, float otherRadius,
        float horizonSeconds = PredictionHorizonSeconds)
    {
        float t = Math.Clamp(horizonSeconds, 0f, 2f);
        float dx = otherX - myX;
        float dz = otherZ - myZ;
        float rvx = otherVx - myVx;
        float rvz = otherVz - myVz;
        float rvsSq = rvx * rvx + rvz * rvz;
        float tc = rvsSq > 1e-4f ? Math.Clamp(-(dx * rvx + dz * rvz) / rvsSq, 0f, t) : 0f;

        float predDx = (myX + myVx * tc) - (otherX + otherVx * tc);
        float predDz = (myZ + myVz * tc) - (otherZ + otherVz * tc);
        float distSq = predDx * predDx + predDz * predDz;
        float touch = Math.Max(0.1f, myRadius + otherRadius + 0.15f);
        if (distSq >= touch * touch) return (0f, 0f);

        float dist = MathF.Sqrt(distSq);
        float weight = (touch - dist) / touch;
        if (dist < 1e-4f)
        {
            float mLen = MathF.Sqrt(myVx * myVx + myVz * myVz);
            if (mLen > 1e-4f) return (-myVz / mLen * weight, myVx / mLen * weight);
            return (weight, 0f);
        }
        return (predDx / dist * weight, predDz / dist * weight);
    }

    /// <summary>
    /// Returns a lateral step-aside direction for a stationary idle actor when an approaching actor heads straight toward it.
    /// </summary>
    public static (bool ShouldYield, float DirX, float DirZ) DoorwayYield(
        float idleX, float idleZ,
        float moverX, float moverZ,
        float moverVx, float moverVz,
        float combinedRadius)
    {
        float speedSq = moverVx * moverVx + moverVz * moverVz;
        if (speedSq < 0.04f) return (false, 0f, 0f);
        float dx = idleX - moverX;
        float dz = idleZ - moverZ;
        float distSq = dx * dx + dz * dz;
        float maxDist = combinedRadius + MinYieldGapMeters;
        if (distSq > maxDist * maxDist) return (false, 0f, 0f);

        float speed = MathF.Sqrt(speedSq);
        float fx = moverVx / speed;
        float fz = moverVz / speed;
        float ahead = dx * fx + dz * fz;
        if (ahead <= 0f) return (false, 0f, 0f);

        // Perpendicular right-hand vector to mover velocity.
        float rightX = -fz;
        float rightZ = fx;
        float lateral = dx * rightX + dz * rightZ;
        if (MathF.Abs(lateral) > combinedRadius + 0.4f) return (false, 0f, 0f);
        float sign = lateral >= 0f ? 1f : -1f;
        return (true, rightX * sign, rightZ * sign);
    }
}
