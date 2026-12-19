using System;

namespace OpenCommonwealth;

public enum CameraMode { FirstPerson, ThirdPerson, Free, IronSights, Dialogue, Furniture, Mount, Vats, CharGen }

public readonly record struct CameraOffset3(float X, float Y, float Z)
{
    public static CameraOffset3 Zero => new(0f, 0f, 0f);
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
    public const float MinVisibleBodyDistance = 0.45f;
    public const float DefaultCharGenDistance = 0.95f;
    public const float DefaultCharGenFov = 28f;
    public const float FurnitureYawLimitRadians = 80f * (MathF.PI / 180f);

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
        float charGenFov = DefaultCharGenFov)
    {
        if (mode == CameraMode.Furniture)
        {
            var offset = furnitureThirdPerson ? new CameraOffset3(0f, thirdHeight, thirdDistance) : CameraOffset3.Zero;
            return new CameraPoseSpec(offset, YawLimit: FurnitureYawLimitRadians, BodyVisible: furnitureThirdPerson, AllowsMovement: false);
        }
        if (mode == CameraMode.ThirdPerson)
            return new CameraPoseSpec(new CameraOffset3(0f, thirdHeight, thirdDistance), BodyVisible: true);
        if (mode == CameraMode.IronSights)
            return new CameraPoseSpec(CameraOffset3.Zero, PoseFovDeg: AimFov, LookScale: 0.6f);
        if (mode == CameraMode.Dialogue)
            return new CameraPoseSpec(CameraOffset3.Zero, PoseFovDeg: 65f, LookScale: 0f, BodyVisible: false, AllowsMovement: false, AimsAtFocus: true);
        if (mode == CameraMode.Mount)
            return new CameraPoseSpec(new CameraOffset3(0f, 1.0f, 4.2f), BodyVisible: true, AllowsMovement: false);
        if (mode == CameraMode.Vats)
            return new CameraPoseSpec(new CameraOffset3(0f, 0.6f, 3.5f), PoseFovDeg: 60f, LookScale: 0f, BodyVisible: true, AllowsMovement: false, AimsAtFocus: true);
        if (mode == CameraMode.CharGen)
            return new CameraPoseSpec(new CameraOffset3(0f, 0f, -charGenDistance), PoseFovDeg: charGenFov, LookScale: 0f, BodyVisible: true, AllowsMovement: false, AimsAtFocus: true);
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
