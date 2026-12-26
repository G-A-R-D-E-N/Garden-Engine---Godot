using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth;

/// <summary>
/// Selects which reference up direction foot IK raycasts, clamps, and hip alignment use.
/// </summary>
public enum FootIkUpMode
{
    WorldUp = 0,
    CharacterUp = 1,
}

/// <summary>
/// Selects how look-at rotations combine with the animated base pose.
/// </summary>
public enum LookAtMode
{
    Replace = 0,
    AdditiveClamped = 1,
}

/// <summary>
/// Separate blend gains used by foot IK when rising, descending, locking, or unlocking.
/// </summary>
public sealed record FootIkGains
{
    public float OnOffGain { get; init; } = 0.25f;
    public float GroundAscendingGain { get; init; } = 0.35f;
    public float GroundDescendingGain { get; init; } = 0.2f;
    public float FootPlantedGain { get; init; } = 0.45f;
    public float FootRaisedGain { get; init; } = 0.15f;
    public float MaxAnkleAngleRad { get; init; } = 0.7853982f; // 45 deg
    public float MinKneeAngleRad { get; init; }
    public float MaxKneeAngleRad { get; init; } = 2.443461f; // 140 deg

    public static FootIkGains Default => new();
}

/// <summary>
/// Thresholds controlling when a foot locks to the ground and when it releases.
/// </summary>
public sealed record FootLockConfig
{
    public float LockHeightThreshold { get; init; } = 0.04f;
    public float UnlockHeightThreshold { get; init; } = 0.09f;
    public float MaxLockHorizontalDrift { get; init; } = 0.18f;
    public float MaxLockSpeed { get; init; } = 0.25f;
    public float MinContactWeight { get; init; } = 0.5f;

    public static FootLockConfig Default => new();
}

/// <summary>
/// Per-foot state persisted between updates for foot locking and gain smoothing.
/// </summary>
public struct FootLockState
{
    public bool IsLocked { get; set; }
    public Vector3 LockedPosition { get; set; }
    public float BlendWeight { get; set; }
    public float SmoothedOffset { get; set; }
    public float ActiveGain { get; set; }
}

/// <summary>
/// Output of a foot-lock evaluation step.
/// </summary>
public readonly record struct FootLockResult(
    Vector3 EffectivePosition,
    bool IsLocked,
    float BlendWeight,
    float SmoothedOffset,
    float AppliedGain);

/// <summary>
/// Configuration for aligning pelvis/hip orientation to the averaged ground plane.
/// </summary>
public sealed record FootIkGroundPlaneConfig
{
    public float MaxTiltAngleRad { get; init; } = 0.4363323f; // 25 deg
    public float AlignmentGain { get; init; } = 0.35f;
    public bool QuadrupedNarrowMode { get; init; }
    public float QuadrupedLateralScale { get; init; } = 0.35f;

    public static FootIkGroundPlaneConfig Default => new();
}

/// <summary>
/// Single ground sample contributing to pelvis plane alignment.
/// </summary>
public readonly record struct FootGroundContact(Vector3 Position, Vector3 Normal, float Weight);

/// <summary>
/// Output of pelvis ground-plane alignment.
/// </summary>
public readonly record struct FootGroundPlaneResult(Quaternion AlignmentRotation, Vector3 AlignedUp, float TiltAngleRad, bool Applied);

/// <summary>
/// Asymmetric yaw/pitch limits for a single look-at bone (all values non-negative radians).
/// </summary>
public sealed record LookAtBoneLimits(float MaxLeftRad, float MaxRightRad, float MaxUpRad, float MaxDownRad)
{
    public static LookAtBoneLimits DefaultHead => new(1.0471976f, 1.0471976f, 0.5235988f, 0.6108652f); // 60/60/30/35 deg
    public static LookAtBoneLimits DefaultNeck => new(0.5235988f, 0.5235988f, 0.2617994f, 0.3490659f); // 30/30/15/20 deg
    public static LookAtBoneLimits DefaultSpine => new(0.3490659f, 0.3490659f, 0.1745329f, 0.2094395f); // 20/20/10/12 deg
    public static LookAtBoneLimits DefaultEye => new(0.4363323f, 0.4363323f, 0.3141593f, 0.3490659f); // 25/25/18/20 deg
}

/// <summary>
/// Configuration for a single bone in a look-at chain.
/// </summary>
public sealed record LookAtBoneConfig
{
    public LookAtBoneLimits Limits { get; init; } = LookAtBoneLimits.DefaultHead;
    public float Gain { get; init; } = 0.25f;
    public float LeadInSeconds { get; init; } = 0.1f;
    public float Weight { get; init; } = 1.0f;
    public float ReferenceYawOffsetRad { get; init; }
    public float ReferencePitchOffsetRad { get; init; }
    public LookAtMode Mode { get; init; } = LookAtMode.Replace;
    public bool IsEyeBone { get; init; }
    public float MinEyeTargetDistance { get; init; } = 0.25f;
}

/// <summary>
/// Per-bone persistent state for look-at lead-in and smoothing.
/// </summary>
public struct LookAtBoneState
{
    public float CurrentYawRad { get; set; }
    public float CurrentPitchRad { get; set; }
    public float LeadInElapsed { get; set; }
    public bool WasActive { get; set; }
}

/// <summary>
/// Solved yaw/pitch output for a single look-at bone.
/// </summary>
public readonly record struct LookAtBoneResult(
    float YawRad,
    float PitchRad,
    float RawYawRad,
    float RawPitchRad,
    bool OutOfLimit,
    float LeadInFactor);

/// <summary>
/// Configuration for two-bone arm/hand IK toward a grip target and optional grip normal.
/// </summary>
public sealed record HandIkConfig
{
    public float MinElbowAngleRad { get; init; } = 0.05f;
    public float MaxElbowAngleRad { get; init; } = 2.6179939f; // 150 deg
    public float HandleTransitionDuration { get; init; } = 0.12f;
    public float FadeInRate { get; init; } = 6.0f;
    public float FadeOutRate { get; init; } = 6.0f;
    public float PositionGain { get; init; } = 1.0f;

    public static HandIkConfig Default => new();
}

/// <summary>
/// Persistent state for hand IK handle-change smoothing and fade-in/out weights.
/// </summary>
public struct HandIkState
{
    public int ActiveHandleId { get; set; }
    public Vector3 SmoothedTarget { get; set; }
    public Vector3 SmoothedNormal { get; set; }
    public float CurrentWeight { get; set; }
    public float TransitionElapsed { get; set; }
    public bool HasInitialized { get; set; }
}

/// <summary>
/// Result of solving two-bone hand/arm IK.
/// </summary>
public readonly record struct HandIkResult(
    Vector3 ElbowPosition,
    Vector3 WristPosition,
    Quaternion WristAlignment,
    float ElbowAngleRad,
    float BlendWeight,
    bool Solved);

/// <summary>
/// Configuration for aiming an arbitrary bone axis toward a world/local target.
/// </summary>
public sealed record DirectAtConfig
{
    public Vector3 LocalAimAxis { get; init; } = -Vector3.UnitZ;
    public Vector3 LocalUpAxis { get; init; } = Vector3.UnitY;
    public float MaxAngleRad { get; init; } = 1.5707964f; // 90 deg
    public float Gain { get; init; } = 1.0f;

    public static DirectAtConfig Default => new();
}

/// <summary>
/// Result of a direct-at aiming evaluation.
/// </summary>
public readonly record struct DirectAtResult(Quaternion DeltaRotation, float RequestedAngleRad, float AppliedAngleRad, bool OutOfLimit, bool Solved);

/// <summary>
/// Configuration for pushing a colliding limb segment outward within an angle cap.
/// </summary>
public sealed record LimbCollisionConfig
{
    public float ClearanceRadius { get; init; } = 0.05f;
    public float MaxPushAngleRad { get; init; } = 0.6981317f; // 40 deg
    public float Gain { get; init; } = 0.5f;

    public static LimbCollisionConfig Default => new();
}

/// <summary>
/// Result of a limb collision-avoidance clamp.
/// </summary>
public readonly record struct LimbCollisionResult(Quaternion DeltaRotation, Vector3 PushedTipPosition, float PushAngleRad, bool WasColliding);

/// <summary>
/// Pure, engine-independent IK parity solvers for foot locking/alignment, asymmetric look-at,
/// two-bone hand/arm IK, direct-at aiming, and limb collision avoidance.
/// Hook points:
/// - Foot IK and look-at are wired directly in ActorIkModifier.cs.
/// - SolveHandIk: call from weapon/furniture/interaction grip controllers when bone targets are active.
/// - SolveDirectAt / SolveDirectAtChain: call from aiming/turret/weapon-barrel controllers.
/// - SolveLimbCollisionAvoidance: call after foot/hand IK with physics sweep contact normals.
/// </summary>
public static class ActorIkSolvers
{
    private const float Eps = 1e-6f;

    public static Vector3 ResolveUpAxis(FootIkUpMode mode, Vector3 characterUp)
    {
        if (mode == FootIkUpMode.CharacterUp && IsFinite(characterUp) && characterUp.LengthSquared() > Eps)
            return Vector3.Normalize(characterUp);
        return Vector3.UnitY;
    }

    public static float SelectFootGain(float currentOffset, float targetOffset, bool isPlanted, FootIkGains? gains = null)
    {
        var g = gains ?? FootIkGains.Default;
        if (!float.IsFinite(currentOffset) || !float.IsFinite(targetOffset))
            return ClampFinite(g.OnOffGain, 0f, 1f);

        float verticalGain = targetOffset >= currentOffset
            ? ClampFinite(g.GroundAscendingGain, 0f, 1f)
            : ClampFinite(g.GroundDescendingGain, 0f, 1f);
        float stanceGain = isPlanted
            ? ClampFinite(g.FootPlantedGain, 0f, 1f)
            : ClampFinite(g.FootRaisedGain, 0f, 1f);
        return Math.Clamp((verticalGain + stanceGain) * 0.5f, 0f, 1f);
    }

    public static FootLockResult UpdateFootLock(
        ref FootLockState state,
        Vector3 animatedFootPosition,
        Vector3 groundPosition,
        Vector3 upAxis,
        float footSpeed,
        float contactWeight,
        bool lockEnabled,
        float dt,
        FootLockConfig? config = null,
        FootIkGains? gains = null)
    {
        var cfg = config ?? FootLockConfig.Default;
        var g = gains ?? FootIkGains.Default;
        var up = SafeNormalize(upAxis, Vector3.UnitY);

        if (!IsFinite(animatedFootPosition) || !IsFinite(groundPosition))
        {
            state.IsLocked = false;
            state.BlendWeight = 0f;
            state.ActiveGain = 0f;
            return new FootLockResult(Vector3.Zero, false, 0f, 0f, 0f);
        }

        float safeDt = ClampFinite(dt, 0f, 1f);
        float safeSpeed = ClampFinite(footSpeed, 0f, 1000f);
        float safeContact = ClampFinite(contactWeight, 0f, 1f);
        float heightAboveGround = Vector3.Dot(animatedFootPosition - groundPosition, up);

        bool canLock = lockEnabled && safeContact >= ClampFinite(cfg.MinContactWeight, 0f, 1f);
        if (!state.IsLocked)
        {
            if (canLock && heightAboveGround <= cfg.LockHeightThreshold && safeSpeed <= cfg.MaxLockSpeed)
            {
                state.IsLocked = true;
                state.LockedPosition = animatedFootPosition;
            }
        }
        else
        {
            Vector3 diff = animatedFootPosition - state.LockedPosition;
            Vector3 horiz = diff - up * Vector3.Dot(diff, up);
            bool unlocked = !canLock
                || heightAboveGround > cfg.UnlockHeightThreshold
                || horiz.Length() > cfg.MaxLockHorizontalDrift
                || safeSpeed > cfg.MaxLockSpeed * 1.5f;
            if (unlocked)
                state.IsLocked = false;
        }

        float targetBlend = state.IsLocked ? 1f : 0f;
        float onOffGain = ClampFinite(g.OnOffGain, 0f, 1f);
        float blendStep = safeDt > 0f ? Math.Clamp(onOffGain * MathF.Min(safeDt * 60f, 4f), 0f, 1f) : onOffGain;
        state.BlendWeight = Lerp(state.BlendWeight, targetBlend, blendStep);

        Vector3 blendedPos = state.IsLocked || state.BlendWeight > Eps
            ? Vector3.Lerp(animatedFootPosition, state.LockedPosition, state.BlendWeight)
            : animatedFootPosition;

        float targetOffset = Vector3.Dot(groundPosition - animatedFootPosition, up);
        float gain = SelectFootGain(state.SmoothedOffset, targetOffset, state.IsLocked, g);
        float offsetStep = safeDt > 0f ? Math.Clamp(gain * MathF.Min(safeDt * 60f, 4f), 0f, 1f) : gain;
        state.SmoothedOffset = Lerp(state.SmoothedOffset, targetOffset, offsetStep);
        state.ActiveGain = gain;

        return new FootLockResult(blendedPos, state.IsLocked, state.BlendWeight, state.SmoothedOffset, gain);
    }

    public static Vector3 ClampFootAboveGround(
        Vector3 footPosition,
        Vector3 groundPosition,
        Vector3 upAxis,
        float ankleHeightOffset,
        out float liftApplied)
    {
        liftApplied = 0f;
        if (!IsFinite(footPosition) || !IsFinite(groundPosition))
            return Vector3.Zero;
        var up = SafeNormalize(upAxis, Vector3.UnitY);
        float safeOffset = float.IsFinite(ankleHeightOffset) ? MathF.Max(0f, ankleHeightOffset) : 0f;
        float floorHeight = Vector3.Dot(groundPosition, up) + safeOffset;
        float footHeight = Vector3.Dot(footPosition, up);
        if (footHeight < floorHeight)
        {
            liftApplied = floorHeight - footHeight;
            return footPosition + up * liftApplied;
        }
        return footPosition;
    }

    public static float ClampKneeAngle(float kneeAngleRad, FootIkGains? gains = null)
    {
        if (!float.IsFinite(kneeAngleRad)) return 0f;
        var g = gains ?? FootIkGains.Default;
        float lo = ClampFinite(g.MinKneeAngleRad, 0f, MathF.PI);
        float hi = ClampFinite(g.MaxKneeAngleRad, lo, MathF.PI);
        return Math.Clamp(kneeAngleRad, lo, hi);
    }

    public static float ClampKneeDelta(float currentKneeAngleRad, float kneeDeltaRad, FootIkGains? gains = null)
    {
        if (!float.IsFinite(currentKneeAngleRad) || !float.IsFinite(kneeDeltaRad)) return 0f;
        float target = ClampKneeAngle(currentKneeAngleRad + kneeDeltaRad, gains);
        return target - currentKneeAngleRad;
    }

    /// <summary>
    /// Recomputes the signed hip flexion delta for a coupled two-bone leg when the knee bend angle is clamped,
    /// solving the signed thigh pitch from vertical so the ankle tracks <paramref name="goalDrop"/> below the hip.
    /// </summary>
    public static float RecomputeHipDeltaForClampedKnee(
        float thighLength,
        float shinLength,
        float currentThighFromVerticalRad,
        float clampedKneeAngleRad,
        float goalDrop,
        float footForwardSign = 1f)
    {
        if (!float.IsFinite(thighLength) || !float.IsFinite(shinLength)
            || !float.IsFinite(currentThighFromVerticalRad) || !float.IsFinite(clampedKneeAngleRad)
            || !float.IsFinite(goalDrop) || thighLength <= Eps || shinLength <= Eps)
        {
            return 0f;
        }

        float effDistSq = thighLength * thighLength + shinLength * shinLength
            - 2f * thighLength * shinLength * MathF.Cos(MathF.PI - clampedKneeAngleRad);
        float effDist = MathF.Sqrt(MathF.Max(Eps, effDistSq));
        float cosLegFromVertical = Math.Clamp(goalDrop / effDist, -1f, 1f);
        float legFromVertical = MathF.Acos(cosLegFromVertical);
        float signedLegFromVertical = (!float.IsFinite(footForwardSign) || footForwardSign >= 0f)
            ? legFromVertical
            : -legFromVertical;
        float cosAlpha = Math.Clamp(
            (thighLength * thighLength + effDist * effDist - shinLength * shinLength)
            / (2f * thighLength * effDist), -1f, 1f);
        float alpha = MathF.Acos(cosAlpha);
        float targetThighFromVertical = signedLegFromVertical + alpha;
        return targetThighFromVertical - currentThighFromVerticalRad;
    }

    public static LookAtBoneLimits ScaleLimits(LookAtBoneLimits limits, float weightShare)
    {
        ArgumentNullException.ThrowIfNull(limits);
        float s = ClampFinite(weightShare, 0f, 1f);
        return new LookAtBoneLimits(
            MathF.Max(0f, limits.MaxLeftRad) * s,
            MathF.Max(0f, limits.MaxRightRad) * s,
            MathF.Max(0f, limits.MaxUpRad) * s,
            MathF.Max(0f, limits.MaxDownRad) * s);
    }

    public static float ClampAnkleAngle(float ankleAngleRad, FootIkGains? gains = null)
    {
        if (!float.IsFinite(ankleAngleRad)) return 0f;
        var g = gains ?? FootIkGains.Default;
        float limit = ClampFinite(g.MaxAnkleAngleRad, 0f, MathF.PI * 0.5f);
        return Math.Clamp(ankleAngleRad, -limit, limit);
    }

    public static FootGroundPlaneResult ComputeGroundPlaneAlignment(
        IReadOnlyList<FootGroundContact> contacts,
        Vector3 upAxis,
        Vector3 characterRight,
        FootIkGroundPlaneConfig? config = null)
    {
        var cfg = config ?? FootIkGroundPlaneConfig.Default;
        var up = SafeNormalize(upAxis, Vector3.UnitY);
        if (contacts == null || contacts.Count == 0)
            return new FootGroundPlaneResult(Quaternion.Identity, up, 0f, false);

        Vector3 weightedNormal = Vector3.Zero;
        float totalWeight = 0f;
        for (int i = 0; i < contacts.Count; i++)
        {
            var c = contacts[i];
            if (!IsFinite(c.Normal) || !float.IsFinite(c.Weight) || c.Weight <= 0f || c.Normal.LengthSquared() <= Eps)
                continue;
            weightedNormal += Vector3.Normalize(c.Normal) * c.Weight;
            totalWeight += c.Weight;
        }

        if (totalWeight <= Eps || weightedNormal.LengthSquared() <= Eps)
            return new FootGroundPlaneResult(Quaternion.Identity, up, 0f, false);

        Vector3 targetUp = Vector3.Normalize(weightedNormal);
        if (cfg.QuadrupedNarrowMode && IsFinite(characterRight) && characterRight.LengthSquared() > Eps)
        {
            Vector3 right = Vector3.Normalize(characterRight);
            float lateral = Vector3.Dot(targetUp, right) * ClampFinite(cfg.QuadrupedLateralScale, 0f, 1f);
            Vector3 withoutLateral = targetUp - right * Vector3.Dot(targetUp, right);
            targetUp = SafeNormalize(withoutLateral + right * lateral, up);
        }

        float dot = Math.Clamp(Vector3.Dot(up, targetUp), -1f, 1f);
        float angle = MathF.Acos(dot);
        if (angle <= Eps)
            return new FootGroundPlaneResult(Quaternion.Identity, up, 0f, false);

        float maxTilt = ClampFinite(cfg.MaxTiltAngleRad, 0f, MathF.PI * 0.5f);
        float gain = ClampFinite(cfg.AlignmentGain, 0f, 1f);
        float appliedAngle = MathF.Min(angle, maxTilt) * gain;
        if (appliedAngle <= Eps)
            return new FootGroundPlaneResult(Quaternion.Identity, up, 0f, false);

        Vector3 axis = Vector3.Cross(up, targetUp);
        if (axis.LengthSquared() <= Eps)
            return new FootGroundPlaneResult(Quaternion.Identity, up, 0f, false);

        var rot = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), appliedAngle);
        return new FootGroundPlaneResult(rot, Vector3.Normalize(Vector3.Transform(up, rot)), appliedAngle, true);
    }

    public static LookAtBoneResult SolveLookAtBone(
        ref LookAtBoneState state,
        Vector3 bonePosition,
        Vector3 forwardAxis,
        Vector3 rightAxis,
        Vector3 upAxis,
        Vector3 targetPosition,
        bool isActive,
        float dt,
        LookAtBoneConfig? config = null)
    {
        var cfg = config ?? new LookAtBoneConfig();
        float safeDt = ClampFinite(dt, 0f, 1f);
        float weight = ClampFinite(cfg.Weight, 0f, 1f);
        float gain = ClampFinite(cfg.Gain, 0f, 1f);

        if (!isActive || !IsFinite(bonePosition) || !IsFinite(targetPosition) || weight <= Eps)
        {
            state.WasActive = false;
            state.LeadInElapsed = 0f;
            float decayStep = safeDt > 0f ? Math.Clamp(gain * MathF.Min(safeDt * 60f, 4f), 0f, 1f) : gain;
            state.CurrentYawRad = Lerp(state.CurrentYawRad, 0f, decayStep);
            state.CurrentPitchRad = Lerp(state.CurrentPitchRad, 0f, decayStep);
            return new LookAtBoneResult(state.CurrentYawRad, state.CurrentPitchRad, 0f, 0f, false, 0f);
        }

        if (!state.WasActive)
        {
            state.WasActive = true;
            state.LeadInElapsed = 0f;
        }
        else
        {
            state.LeadInElapsed += safeDt;
        }

        float leadInDuration = ClampFinite(cfg.LeadInSeconds, 0f, 10f);
        float leadInFactor = leadInDuration <= Eps ? 1f : Math.Clamp(state.LeadInElapsed / leadInDuration, 0f, 1f);

        Vector3 toTarget = targetPosition - bonePosition;
        float distSq = toTarget.LengthSquared();
        float minDist = cfg.IsEyeBone ? ClampFinite(cfg.MinEyeTargetDistance, 0.01f, 10f) : 0.001f;
        if (distSq <= minDist * minDist)
        {
            return new LookAtBoneResult(state.CurrentYawRad, state.CurrentPitchRad, 0f, 0f, false, leadInFactor);
        }

        Vector3 dir = toTarget / MathF.Sqrt(distSq);
        Vector3 fwd = SafeNormalize(forwardAxis, -Vector3.UnitZ);
        Vector3 right = SafeNormalize(rightAxis, Vector3.UnitX);
        Vector3 up = SafeNormalize(upAxis, Vector3.UnitY);

        float rawYaw = SignedAngle(fwd, dir, up) + ClampFinite(cfg.ReferenceYawOffsetRad, -MathF.PI, MathF.PI);
        float localFwd = Vector3.Dot(dir, fwd);
        float localRight = Vector3.Dot(dir, right);
        float localUp = Vector3.Dot(dir, up);
        float horiz = MathF.Sqrt(localFwd * localFwd + localRight * localRight);
        float rawPitch = MathF.Atan2(localUp, horiz) + ClampFinite(cfg.ReferencePitchOffsetRad, -MathF.PI, MathF.PI);

        float goalYaw = rawYaw * weight;
        float goalPitch = rawPitch * weight;

        float maxLeft = ClampFinite(cfg.Limits.MaxLeftRad, 0f, MathF.PI);
        float maxRight = ClampFinite(cfg.Limits.MaxRightRad, 0f, MathF.PI);
        float maxUp = ClampFinite(cfg.Limits.MaxUpRad, 0f, MathF.PI * 0.5f);
        float maxDown = ClampFinite(cfg.Limits.MaxDownRad, 0f, MathF.PI * 0.5f);

        // Positive yaw = turn left (CCW around +Y up), negative yaw = turn right.
        bool outOfLimit = goalYaw > maxLeft + Eps || goalYaw < -maxRight - Eps
            || goalPitch > maxUp + Eps || goalPitch < -maxDown - Eps;

        float clampedYaw = Math.Clamp(goalYaw, -maxRight, maxLeft);
        float clampedPitch = Math.Clamp(goalPitch, -maxDown, maxUp);

        float step = (safeDt > 0f ? Math.Clamp(gain * MathF.Min(safeDt * 60f, 4f), 0f, 1f) : gain) * leadInFactor;
        if (cfg.Mode == LookAtMode.AdditiveClamped)
        {
            state.CurrentYawRad = Math.Clamp(Lerp(state.CurrentYawRad, clampedYaw, step), -maxRight, maxLeft);
            state.CurrentPitchRad = Math.Clamp(Lerp(state.CurrentPitchRad, clampedPitch, step), -maxDown, maxUp);
        }
        else
        {
            state.CurrentYawRad = Lerp(state.CurrentYawRad, clampedYaw, step);
            state.CurrentPitchRad = Lerp(state.CurrentPitchRad, clampedPitch, step);
        }

        return new LookAtBoneResult(state.CurrentYawRad, state.CurrentPitchRad, rawYaw, rawPitch, outOfLimit, leadInFactor);
    }

    public static HandIkResult SolveHandIk(
        ref HandIkState state,
        Vector3 shoulderPos,
        float upperArmLength,
        float forearmLength,
        Vector3 targetGripPos,
        Vector3 targetGripNormal,
        Vector3 elbowPoleHint,
        int handleId,
        bool isActive,
        float dt,
        HandIkConfig? config = null)
    {
        var cfg = config ?? HandIkConfig.Default;
        if (!IsFinite(shoulderPos) || !IsFinite(targetGripPos)
            || !float.IsFinite(upperArmLength) || !float.IsFinite(forearmLength)
            || upperArmLength <= Eps || forearmLength <= Eps)
        {
            return new HandIkResult(shoulderPos, shoulderPos, Quaternion.Identity, 0f, state.CurrentWeight, false);
        }

        float safeDt = ClampFinite(dt, 0f, 1f);
        float fadeRate = isActive ? ClampFinite(cfg.FadeInRate, 0f, 100f) : ClampFinite(cfg.FadeOutRate, 0f, 100f);
        float targetWeight = isActive ? 1f : 0f;
        float weightDelta = safeDt > 0f ? fadeRate * safeDt : 1f;
        state.CurrentWeight = MoveToward(state.CurrentWeight, targetWeight, weightDelta);

        Vector3 safeNormal = SafeNormalize(targetGripNormal, -Vector3.UnitZ);
        if (!state.HasInitialized)
        {
            state.HasInitialized = true;
            state.ActiveHandleId = handleId;
            state.SmoothedTarget = targetGripPos;
            state.SmoothedNormal = safeNormal;
            state.TransitionElapsed = cfg.HandleTransitionDuration;
        }
        else if (handleId != state.ActiveHandleId)
        {
            state.ActiveHandleId = handleId;
            state.TransitionElapsed = 0f;
        }

        float transDur = ClampFinite(cfg.HandleTransitionDuration, 0f, 5f);
        if (transDur <= Eps || state.TransitionElapsed >= transDur)
        {
            float posGain = ClampFinite(cfg.PositionGain, 0f, 1f);
            state.SmoothedTarget = Vector3.Lerp(state.SmoothedTarget, targetGripPos, posGain);
            state.SmoothedNormal = SafeNormalize(Vector3.Lerp(state.SmoothedNormal, safeNormal, posGain), safeNormal);
        }
        else
        {
            state.TransitionElapsed += safeDt;
            float t = Math.Clamp(state.TransitionElapsed / transDur, 0f, 1f);
            state.SmoothedTarget = Vector3.Lerp(state.SmoothedTarget, targetGripPos, t);
            state.SmoothedNormal = SafeNormalize(Vector3.Lerp(state.SmoothedNormal, safeNormal, t), safeNormal);
        }

        Vector3 toGoal = state.SmoothedTarget - shoulderPos;
        float rawDist = toGoal.Length();
        if (rawDist <= Eps)
        {
            return new HandIkResult(shoulderPos, shoulderPos, Quaternion.Identity, 0f, state.CurrentWeight, false);
        }

        float minElbow = ClampFinite(cfg.MinElbowAngleRad, 0f, MathF.PI);
        float maxElbow = ClampFinite(cfg.MaxElbowAngleRad, minElbow, MathF.PI);
        float minDist = MathF.Sqrt(MathF.Max(Eps,
            upperArmLength * upperArmLength + forearmLength * forearmLength
            - 2f * upperArmLength * forearmLength * MathF.Cos(MathF.PI - maxElbow)));
        float maxDist = MathF.Sqrt(MathF.Max(Eps,
            upperArmLength * upperArmLength + forearmLength * forearmLength
            - 2f * upperArmLength * forearmLength * MathF.Cos(MathF.PI - minElbow)));
        float lo = MathF.Max(MathF.Abs(upperArmLength - forearmLength) + Eps, minDist);
        float hi = MathF.Min(upperArmLength + forearmLength - Eps, maxDist);
        if (!float.IsFinite(lo) || !float.IsFinite(hi) || lo > hi)
        {
            return new HandIkResult(shoulderPos, shoulderPos, Quaternion.Identity, 0f, state.CurrentWeight, false);
        }
        float clampedDist = Math.Clamp(rawDist, lo, hi);

        Vector3 dir = toGoal / rawDist;
        Vector3 wristPos = shoulderPos + dir * clampedDist;

        float cosKnee = Math.Clamp(
            (upperArmLength * upperArmLength + forearmLength * forearmLength - clampedDist * clampedDist)
            / (2f * upperArmLength * forearmLength), -1f, 1f);
        float elbowAngle = Math.Clamp(MathF.PI - MathF.Acos(cosKnee), minElbow, maxElbow);

        float cosShoulder = Math.Clamp(
            (upperArmLength * upperArmLength + clampedDist * clampedDist - forearmLength * forearmLength)
            / (2f * upperArmLength * clampedDist), -1f, 1f);
        float sinShoulder = MathF.Sqrt(MathF.Max(0f, 1f - cosShoulder * cosShoulder));

        Vector3 poleProj = elbowPoleHint - dir * Vector3.Dot(elbowPoleHint, dir);
        if (poleProj.LengthSquared() <= Eps)
        {
            Vector3 fallback = MathF.Abs(Vector3.Dot(dir, Vector3.UnitY)) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            poleProj = fallback - dir * Vector3.Dot(fallback, dir);
        }
        Vector3 bendAxis = SafeNormalize(poleProj, Vector3.UnitY);
        Vector3 elbowPos = shoulderPos + dir * (upperArmLength * cosShoulder) + bendAxis * (upperArmLength * sinShoulder);

        var wristRot = RotationBetweenVectors(-Vector3.UnitZ, state.SmoothedNormal);
        return new HandIkResult(elbowPos, wristPos, wristRot, elbowAngle, state.CurrentWeight, true);
    }

    public static DirectAtResult SolveDirectAt(
        Vector3 bonePosition,
        Quaternion currentWorldRotation,
        Vector3 targetPosition,
        DirectAtConfig? config = null)
    {
        var cfg = config ?? DirectAtConfig.Default;
        if (!IsFinite(bonePosition) || !IsFinite(targetPosition) || !IsFinite(currentWorldRotation))
            return new DirectAtResult(Quaternion.Identity, 0f, 0f, false, false);

        Vector3 toTarget = targetPosition - bonePosition;
        if (toTarget.LengthSquared() <= Eps)
            return new DirectAtResult(Quaternion.Identity, 0f, 0f, false, false);

        Vector3 desiredDir = Vector3.Normalize(toTarget);
        Vector3 localAim = SafeNormalize(cfg.LocalAimAxis, -Vector3.UnitZ);
        Vector3 currentAim = Vector3.Normalize(Vector3.Transform(localAim, Quaternion.Normalize(currentWorldRotation)));

        float dot = Math.Clamp(Vector3.Dot(currentAim, desiredDir), -1f, 1f);
        float requestedAngle = MathF.Acos(dot);
        float maxAngle = ClampFinite(cfg.MaxAngleRad, 0f, MathF.PI);
        bool outOfLimit = requestedAngle > maxAngle + Eps;
        float gain = ClampFinite(cfg.Gain, 0f, 1f);
        float appliedAngle = MathF.Min(requestedAngle, maxAngle) * gain;

        if (appliedAngle <= Eps)
            return new DirectAtResult(Quaternion.Identity, requestedAngle, 0f, outOfLimit, true);

        Vector3 axis = Vector3.Cross(currentAim, desiredDir);
        if (axis.LengthSquared() <= Eps)
        {
            Vector3 upWorld = Vector3.Transform(SafeNormalize(cfg.LocalUpAxis, Vector3.UnitY), Quaternion.Normalize(currentWorldRotation));
            axis = Vector3.Cross(currentAim, upWorld);
            if (axis.LengthSquared() <= Eps)
                axis = Vector3.UnitY;
        }
        var rot = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), appliedAngle);
        return new DirectAtResult(rot, requestedAngle, appliedAngle, outOfLimit, true);
    }

    public static DirectAtResult[] SolveDirectAtChain(
        IReadOnlyList<(Vector3 Position, Quaternion WorldRotation)> chain,
        IReadOnlyList<float> weights,
        Vector3 targetPosition,
        DirectAtConfig? config = null)
    {
        if (chain == null || chain.Count == 0)
            return Array.Empty<DirectAtResult>();

        var cfg = config ?? DirectAtConfig.Default;
        var results = new DirectAtResult[chain.Count];
        float totalWeight = 0f;
        for (int i = 0; i < chain.Count; i++)
        {
            float w = weights != null && i < weights.Count && float.IsFinite(weights[i]) ? MathF.Max(0f, weights[i]) : 1f;
            totalWeight += w;
        }
        if (totalWeight <= Eps)
            totalWeight = chain.Count;

        for (int i = 0; i < chain.Count; i++)
        {
            float w = weights != null && i < weights.Count && float.IsFinite(weights[i]) ? MathF.Max(0f, weights[i]) : 1f;
            float share = w / totalWeight;
            var boneCfg = cfg with { Gain = ClampFinite(cfg.Gain, 0f, 1f) * share };
            results[i] = SolveDirectAt(chain[i].Position, chain[i].WorldRotation, targetPosition, boneCfg);
        }
        return results;
    }

    public static LimbCollisionResult SolveLimbCollisionAvoidance(
        Vector3 segmentOrigin,
        Vector3 segmentTip,
        Vector3 contactPoint,
        Vector3 surfaceNormal,
        LimbCollisionConfig? config = null)
    {
        var cfg = config ?? LimbCollisionConfig.Default;
        if (!IsFinite(segmentOrigin) || !IsFinite(segmentTip) || !IsFinite(contactPoint) || !IsFinite(surfaceNormal))
            return new LimbCollisionResult(Quaternion.Identity, segmentTip, 0f, false);

        Vector3 segVec = segmentTip - segmentOrigin;
        float segLen = segVec.Length();
        if (segLen <= Eps || surfaceNormal.LengthSquared() <= Eps)
            return new LimbCollisionResult(Quaternion.Identity, segmentTip, 0f, false);

        Vector3 n = Vector3.Normalize(surfaceNormal);
        float signedDist = Vector3.Dot(segmentTip - contactPoint, n);
        float clearance = ClampFinite(cfg.ClearanceRadius, 0f, 2f);
        if (signedDist >= clearance)
            return new LimbCollisionResult(Quaternion.Identity, segmentTip, 0f, false);

        float penetration = clearance - signedDist;
        Vector3 pushedTarget = segmentTip + n * penetration;
        Vector3 pushedDir = SafeNormalize(pushedTarget - segmentOrigin, segVec / segLen);
        Vector3 curDir = segVec / segLen;

        float dot = Math.Clamp(Vector3.Dot(curDir, pushedDir), -1f, 1f);
        float rawAngle = MathF.Acos(dot);
        float maxAngle = ClampFinite(cfg.MaxPushAngleRad, 0f, MathF.PI * 0.5f);
        float gain = ClampFinite(cfg.Gain, 0f, 1f);
        float appliedAngle = MathF.Min(rawAngle, maxAngle) * gain;

        if (appliedAngle <= Eps)
            return new LimbCollisionResult(Quaternion.Identity, segmentTip, 0f, true);

        Vector3 axis = Vector3.Cross(curDir, pushedDir);
        if (axis.LengthSquared() <= Eps)
            axis = Vector3.Cross(curDir, n);
        if (axis.LengthSquared() <= Eps)
            return new LimbCollisionResult(Quaternion.Identity, segmentTip, 0f, true);

        var rot = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), appliedAngle);
        Vector3 newTip = segmentOrigin + Vector3.Transform(segVec, rot);
        return new LimbCollisionResult(rot, newTip, appliedAngle, true);
    }

    public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)
    {
        var axisN = SafeNormalize(axis, Vector3.UnitY);
        var a = from - axisN * Vector3.Dot(from, axisN);
        var b = to - axisN * Vector3.Dot(to, axisN);
        if (a.LengthSquared() <= Eps || b.LengthSquared() <= Eps) return 0f;
        a = Vector3.Normalize(a);
        b = Vector3.Normalize(b);
        float dot = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);
        float sin = Vector3.Dot(Vector3.Cross(a, b), axisN);
        return MathF.Atan2(sin, dot);
    }

    private static Quaternion RotationBetweenVectors(Vector3 from, Vector3 to)
    {
        var a = SafeNormalize(from, -Vector3.UnitZ);
        var b = SafeNormalize(to, -Vector3.UnitZ);
        float dot = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);
        if (dot > 1f - Eps) return Quaternion.Identity;
        if (dot < -1f + Eps)
        {
            Vector3 ortho = MathF.Abs(Vector3.Dot(a, Vector3.UnitY)) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(a, ortho)), MathF.PI);
        }
        Vector3 axis = Vector3.Normalize(Vector3.Cross(a, b));
        return Quaternion.CreateFromAxisAngle(axis, MathF.Acos(dot));
    }

    private static Vector3 SafeNormalize(Vector3 v, Vector3 fallback)
    {
        if (!IsFinite(v)) return fallback;
        float lenSq = v.LengthSquared();
        return lenSq > Eps ? v / MathF.Sqrt(lenSq) : fallback;
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool IsFinite(Quaternion q) =>
        float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W) && q.LengthSquared() > Eps;

    private static float ClampFinite(float value, float min, float max) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : min;

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static float MoveToward(float current, float target, float maxDelta)
    {
        if (MathF.Abs(target - current) <= maxDelta) return target;
        return current + MathF.Sign(target - current) * maxDelta;
    }
}
