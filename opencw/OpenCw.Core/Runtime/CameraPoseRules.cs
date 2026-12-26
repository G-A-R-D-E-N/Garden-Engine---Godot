using System;

namespace OpenCommonwealth;

public enum CameraMode { FirstPerson, ThirdPerson, Free, IronSights, Dialogue, Furniture, Mount, Vats, CharGen, Vanity, Terminal, Workbench, Death }

public readonly record struct CameraOffset3(float X, float Y, float Z)
{
    public static CameraOffset3 Zero => new(0f, 0f, 0f);
}

public readonly record struct CameraThirdPersonProfile(
    bool WeaponDrawn = false,
    bool Crouching = false,
    bool Melee = false,
    bool PowerArmor = false,
    float ZoomFraction = 0.5f)
{
    public static CameraThirdPersonProfile Default => new();
}

public sealed class ScopeStabilizationState
{
    public const float HoldBreathDrainPerSecond = 8f;
    public const float BaseSwayAmplitude = 0.012f;
    public const float StabilizedSwayMultiplier = 0.1f;

    public bool HoldingBreath { get; private set; }
    public float SwayMultiplier => HoldingBreath ? StabilizedSwayMultiplier : 1f;
    public float SwayAmplitude => BaseSwayAmplitude * SwayMultiplier;

    public float Update(bool wantsHoldBreath, bool hasScopeAiming, float availableAp, float dt)
    {
        if (!wantsHoldBreath || !hasScopeAiming || !float.IsFinite(dt) || dt <= 0f || availableAp <= 0f)
        {
            HoldingBreath = false;
            return 0f;
        }
        float cost = HoldBreathDrainPerSecond * dt;
        if (availableAp < cost)
        {
            HoldingBreath = false;
            return 0f;
        }
        HoldingBreath = true;
        return cost;
    }

    public void Reset() => HoldingBreath = false;
}

public sealed class VanityOrbitState
{
    public const float DefaultIdleTimeoutSeconds = 120f;
    public const float AutoOrbitRadiansPerSecond = 0.28f;
    public const float MinPitchOffset = -0.6f;
    public const float MaxPitchOffset = 0.6f;

    public bool Active { get; private set; }
    public bool ManualOrbit { get; private set; }
    public float IdleSeconds { get; private set; }
    public float YawOffset { get; private set; }
    public float PitchOffset { get; private set; }

    public bool Tick(float dt, bool inThirdPerson, bool hasMovementInput, bool povHeld, float lookX, float lookY, float idleTimeout = DefaultIdleTimeoutSeconds)
    {
        if (!inThirdPerson || !float.IsFinite(dt) || dt < 0f)
        {
            Reset();
            return false;
        }
        if (povHeld)
        {
            Active = true;
            ManualOrbit = true;
            IdleSeconds = 0f;
            YawOffset -= float.IsFinite(lookX) ? lookX : 0f;
            PitchOffset = Math.Clamp(PitchOffset - (float.IsFinite(lookY) ? lookY : 0f), MinPitchOffset, MaxPitchOffset);
            return true;
        }
        if (ManualOrbit || hasMovementInput)
        {
            Reset();
            return false;
        }
        if (Active && (MathF.Abs(lookX) > 1e-4f || MathF.Abs(lookY) > 1e-4f))
        {
            Reset();
            return false;
        }
        IdleSeconds += dt;
        if (!Active && idleTimeout > 0f && IdleSeconds >= idleTimeout)
            Active = true;
        if (Active)
            YawOffset += AutoOrbitRadiansPerSecond * dt;
        return Active;
    }

    public void Reset()
    {
        Active = false;
        ManualOrbit = false;
        IdleSeconds = 0f;
        YawOffset = 0f;
        PitchOffset = 0f;
    }
}

public readonly record struct CameraPoseSpec(
    CameraOffset3 Offset,
    float PoseFovDeg = 75f,
    float LookScale = 1f,
    float YawLimit = 0f,
    bool BodyVisible = false,
    bool AllowsMovement = true,
    bool AimsAtFocus = false);

public static class CameraPoseRules
{
    public const float AimFov = 55f;
    public const float MinAimFov = 5f;
    public const float SprintFovBonus = 10f;
    public const float MinVisibleBodyDistance = 0.45f;
    public const float DefaultCharGenDistance = 0.95f;
    public const float DefaultCharGenFov = 28f;
    public const float FurnitureYawLimitRadians = 80f * (MathF.PI / 180f);
    public const float OverShoulderRightX = 0.42f;
    public const float OverShoulderCombatRightX = 0.52f;
    public const float OverShoulderCombatHeightY = 0.12f;
    public const float OverShoulderCrouchHeightY = -0.15f;
    public const float OverShoulderMeleeRightX = 0.35f;
    public const float OverShoulderPowerArmorRightX = 0.62f;
    public const float OverShoulderPowerArmorHeightY = 0.35f;
    public const float TerminalCameraDistance = 0.72f;
    public const float TerminalCameraHeight = 0.08f;
    public const float TerminalFov = 50f;
    public const float WorkbenchCameraDistance = 1.65f;
    public const float WorkbenchCameraHeight = 0.32f;
    public const float WorkbenchFov = 55f;
    public const float DeathCameraDistance = 3.2f;
    public const float DeathCameraHeight = 1.1f;
    public const float DeathFov = 65f;
    public const double DeathSlowMoScale = 0.25;

    public static CameraOffset3 ThirdPersonOffset(float thirdDistance, float thirdHeight, CameraThirdPersonProfile profile)
    {
        float zoom = float.IsFinite(profile.ZoomFraction) ? Math.Clamp(profile.ZoomFraction, 0f, 1f) : 0.5f;
        float rightX = profile.PowerArmor
            ? OverShoulderPowerArmorRightX
            : profile.Melee
                ? OverShoulderMeleeRightX
                : profile.WeaponDrawn
                    ? OverShoulderCombatRightX
                    : OverShoulderRightX;
        float x = rightX * (1f - 0.35f * zoom);
        float y = thirdHeight;
        if (profile.PowerArmor) y += OverShoulderPowerArmorHeightY;
        if (profile.WeaponDrawn && !profile.Melee) y += OverShoulderCombatHeightY * (1f - zoom);
        if (profile.Crouching) y += OverShoulderCrouchHeightY;
        return new CameraOffset3(x, y, thirdDistance);
    }

    public static float AimFovFor(float baseFovDeg, float? zoomFovMultiplier)
    {
        if (!float.IsFinite(baseFovDeg) || baseFovDeg <= 0f)
            baseFovDeg = 75f;
        if (zoomFovMultiplier is { } mult && float.IsFinite(mult) && mult > 0f)
        {
            if (mult > 1f)
                return Math.Clamp(baseFovDeg / mult, MinAimFov, baseFovDeg);
            if (mult < 1f)
                return Math.Clamp(baseFovDeg * mult, MinAimFov, baseFovDeg);
        }
        return AimFov;
    }

    public static float ResolveTargetFov(
        float basePoseFovDeg,
        bool isAiming,
        float? zoomFovMultiplier,
        bool isSprinting,
        float sprintBonusDeg = SprintFovBonus)
    {
        if (isAiming)
            return AimFovFor(basePoseFovDeg, zoomFovMultiplier);
        if (isSprinting && float.IsFinite(sprintBonusDeg) && sprintBonusDeg > 0f)
            return Math.Clamp(basePoseFovDeg + sprintBonusDeg, MinAimFov, 130f);
        return basePoseFovDeg;
    }

    public static bool ShouldShowBody(bool bodyVisible, bool aimsAtFocus, bool transitioning, float eyeToCameraDistance)
    {
        if (transitioning)
            return true;
        if (!bodyVisible)
            return false;
        return aimsAtFocus || eyeToCameraDistance >= MinVisibleBodyDistance;
    }

    public static CameraPoseSpec For(
        CameraMode mode,
        float thirdDistance,
        float thirdHeight,
        bool furnitureThirdPerson = false,
        float charGenDistance = DefaultCharGenDistance,
        float charGenFov = DefaultCharGenFov) =>
        For(mode, thirdDistance, thirdHeight, CameraThirdPersonProfile.Default, furnitureThirdPerson, charGenDistance, charGenFov);

    public static CameraPoseSpec For(
        CameraMode mode,
        float thirdDistance,
        float thirdHeight,
        CameraThirdPersonProfile profile,
        bool furnitureThirdPerson = false,
        float charGenDistance = DefaultCharGenDistance,
        float charGenFov = DefaultCharGenFov)
    {
        if (mode == CameraMode.Furniture)
        {
            var offset = furnitureThirdPerson ? new CameraOffset3(0f, thirdHeight, thirdDistance) : CameraOffset3.Zero;
            return new CameraPoseSpec(offset, YawLimit: FurnitureYawLimitRadians, BodyVisible: furnitureThirdPerson, AllowsMovement: false);
        }
        if (mode == CameraMode.ThirdPerson)
            return new CameraPoseSpec(ThirdPersonOffset(thirdDistance, thirdHeight, profile), BodyVisible: true);
        if (mode == CameraMode.Vanity)
            return new CameraPoseSpec(new CameraOffset3(0f, thirdHeight, thirdDistance), BodyVisible: true, AllowsMovement: true);
        if (mode == CameraMode.IronSights)
            return new CameraPoseSpec(CameraOffset3.Zero, PoseFovDeg: AimFov, LookScale: 0.6f);
        if (mode == CameraMode.Dialogue)
            return new CameraPoseSpec(CameraOffset3.Zero, PoseFovDeg: 65f, LookScale: 1f, BodyVisible: true, AllowsMovement: true, AimsAtFocus: true);
        if (mode == CameraMode.Mount)
            return new CameraPoseSpec(new CameraOffset3(0f, 1.0f, 4.2f), BodyVisible: true, AllowsMovement: false);
        if (mode == CameraMode.Vats)
            return new CameraPoseSpec(new CameraOffset3(0f, 0.6f, 3.5f), PoseFovDeg: 60f, LookScale: 0f, BodyVisible: true, AllowsMovement: false, AimsAtFocus: true);
        if (mode == CameraMode.CharGen)
            return new CameraPoseSpec(new CameraOffset3(0f, 0f, -charGenDistance), PoseFovDeg: charGenFov, LookScale: 0f, BodyVisible: true, AllowsMovement: false, AimsAtFocus: true);
        if (mode == CameraMode.Terminal)
            return new CameraPoseSpec(new CameraOffset3(0f, TerminalCameraHeight, TerminalCameraDistance), PoseFovDeg: TerminalFov, LookScale: 0f, BodyVisible: false, AllowsMovement: false, AimsAtFocus: true);
        if (mode == CameraMode.Workbench)
            return new CameraPoseSpec(new CameraOffset3(0.45f, WorkbenchCameraHeight, WorkbenchCameraDistance), PoseFovDeg: WorkbenchFov, LookScale: 0f, BodyVisible: true, AllowsMovement: false, AimsAtFocus: true);
        if (mode == CameraMode.Death)
            return new CameraPoseSpec(new CameraOffset3(0f, DeathCameraHeight, DeathCameraDistance), PoseFovDeg: DeathFov, LookScale: 0f, BodyVisible: true, AllowsMovement: false, AimsAtFocus: true);
        return new CameraPoseSpec(CameraOffset3.Zero);
    }

    public static bool IsValidFocusBoneHeight(float relativeY, bool headFocus)
    {
        if (!float.IsFinite(relativeY))
            return false;
        return headFocus
            ? relativeY > 0.5f && relativeY < 2.2f
            : relativeY >= 0.0f && relativeY < 2.4f;
    }

    public static float ComputeExitHandoffWeight(float progress)
    {
        float t = float.IsFinite(progress) ? Math.Clamp(progress, 0f, 1f) : 0f;
        return t * t * (3f - 2f * t);
    }

    public static float ComputeExitHandoffWeight(float progress, float capturedProgress)
    {
        float start = float.IsFinite(capturedProgress) ? Math.Clamp(capturedProgress, 0f, 1f) : 0f;
        if (start >= 1f) return 1f;
        float p = float.IsFinite(progress) ? progress : start;
        return ComputeExitHandoffWeight((p - start) / (1f - start));
    }

    public static float ComputeAttenuatedLightEnergy(
        double baseEnergy,
        double designedDistance,
        double placedDistance,
        double attenuation,
        float energyScale)
    {
        if (!double.IsFinite(baseEnergy) || !double.IsFinite(attenuation) || !float.IsFinite(energyScale))
            return 0f;
        float scale = Math.Clamp(energyScale, 0f, 1f);
        if (designedDistance <= 0.01 || !double.IsFinite(designedDistance) || !double.IsFinite(placedDistance))
            return (float)(baseEnergy * scale);
        double ratio = Math.Max(0.0, placedDistance) / designedDistance;
        double attenuated = baseEnergy * Math.Pow(ratio, attenuation);
        return double.IsFinite(attenuated) ? (float)(attenuated * scale) : 0f;
    }
}
