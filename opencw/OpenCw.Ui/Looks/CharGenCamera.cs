using System;

namespace OpenCommonwealth.Services.Ui.Looks;

public enum CharGenZoomMode
{
    CloseUp,
    Medium,
    Body,
}

public readonly record struct CharGenCameraZoomSpec(
    float Distance,
    float CameraHeight,
    float TargetHeight,
    float Fov);

public readonly record struct CharGenCameraFrame(
    float PositionX,
    float PositionY,
    float PositionZ,
    float TargetX,
    float TargetY,
    float TargetZ,
    float OrbitYaw);

public static class CharGenCamera
{
    public const float DefaultDistance = CameraPoseRules.DefaultCharGenDistance;
    public const float DefaultCameraHeight = 1.64f;
    public const float DefaultTargetHeight = 1.61f;
    public const float DefaultFov = CameraPoseRules.DefaultCharGenFov;
    public const float MinPortraitFov = 18f;
    public const float MaxPortraitFov = 60f;
    public const float MaxOrbitYawRadians = 0.9599311f;
    public const float MaxTurntableYawRadians = MathF.PI;
    public const float KeyOrbitStepRadians = 0.14f;
    public const float DragSensitivity = 0.006f;
    public const float HeadDragDegreesPerPixel = 0.11f;
    public const float MaxHeadYawDegrees = 60f;
    public const float MaxHeadPitchDegrees = 30f;
    public const float MinClearanceDistance = 0.35f;
    public const float SexPanDurationSeconds = 0.6f;
    public const float SexPanAmplitude = 0.32f;
    public const float ZoomBlendSpeed = 7.0f;

    public static CharGenCameraZoomSpec ZoomSpec(CharGenZoomMode mode) => mode switch
    {
        CharGenZoomMode.CloseUp => new CharGenCameraZoomSpec(0.62f, 1.69f, 1.67f, 24f),
        CharGenZoomMode.Body => new CharGenCameraZoomSpec(2.35f, 1.16f, 1.02f, 44f),
        _ => new CharGenCameraZoomSpec(0.95f, 1.64f, 1.61f, 28f),
    };

    public static float ResolvePortraitFov(float specFov) =>
        float.IsFinite(specFov) ? Math.Clamp(specFov, MinPortraitFov, MaxPortraitFov) : DefaultFov;

    public static (float Yaw, float Pitch) DragHead(float yaw, float pitch, float dx, float dy) =>
        float.IsFinite(dx) && float.IsFinite(dy)
            ? (Math.Clamp(yaw + dx * HeadDragDegreesPerPixel, -MaxHeadYawDegrees, MaxHeadYawDegrees),
                Math.Clamp(pitch - dy * HeadDragDegreesPerPixel, -MaxHeadPitchDegrees, MaxHeadPitchDegrees))
            : (yaw, pitch);

    /// <summary>
    /// Computes the world-space look target position in Godot's right-handed Y-up space,
    /// where actor forward is (-sin(actorYaw), 0, -cos(actorYaw)).
    /// </summary>
    public static (float X, float Y, float Z) ComputeLookTarget(
        float lookAtX,
        float lookAtY,
        float lookAtZ,
        float actorYawRadians,
        float headTrackYawDegrees,
        float headTrackPitchDegrees,
        float lookDistance = DefaultDistance)
    {
        float safeActorYaw = float.IsFinite(actorYawRadians) ? actorYawRadians : 0f;
        float yawRad = Math.Clamp(float.IsFinite(headTrackYawDegrees) ? headTrackYawDegrees : 0f, -MaxHeadYawDegrees, MaxHeadYawDegrees) * (MathF.PI / 180f);
        float pitchRad = Math.Clamp(float.IsFinite(headTrackPitchDegrees) ? headTrackPitchDegrees : 0f, -MaxHeadPitchDegrees, MaxHeadPitchDegrees) * (MathF.PI / 180f);
        float dist = float.IsFinite(lookDistance) && lookDistance > 0f ? lookDistance : DefaultDistance;

        float cosPitch = MathF.Cos(pitchRad);
        float sinPitch = MathF.Sin(pitchRad);
        float totalYaw = safeActorYaw + yawRad;
        float dirX = -MathF.Sin(totalYaw) * cosPitch;
        float dirY = sinPitch;
        float dirZ = -MathF.Cos(totalYaw) * cosPitch;

        return (
            (float.IsFinite(lookAtX) ? lookAtX : 0f) + dirX * dist,
            (float.IsFinite(lookAtY) ? lookAtY : 0f) + dirY * dist,
            (float.IsFinite(lookAtZ) ? lookAtZ : 0f) + dirZ * dist);
    }

    public static float ClampOrbitYaw(float radians) =>
        float.IsFinite(radians) ? Math.Clamp(radians, -MaxOrbitYawRadians, MaxOrbitYawRadians) : 0f;

    public static float ClampTurntableYaw(float radians) =>
        float.IsFinite(radians) ? Math.Clamp(radians, -MaxTurntableYawRadians, MaxTurntableYawRadians) : 0f;

    public static CharGenCameraFrame ComputeFrame(
        float playerX,
        float playerY,
        float playerZ,
        float playerYaw,
        float orbitYaw = 0f,
        float distance = DefaultDistance,
        float cameraHeight = DefaultCameraHeight,
        float targetHeight = DefaultTargetHeight,
        float lateralOffset = 0f)
    {
        var safeYaw = float.IsFinite(playerYaw) ? playerYaw : 0f;
        var clampedOrbit = ClampOrbitYaw(orbitYaw);
        var safeDistance = float.IsFinite(distance) && distance > 0f ? distance : DefaultDistance;
        var safeCameraHeight = float.IsFinite(cameraHeight) ? cameraHeight : DefaultCameraHeight;
        var safeTargetHeight = float.IsFinite(targetHeight) ? targetHeight : DefaultTargetHeight;
        var safeLateral = float.IsFinite(lateralOffset) ? lateralOffset : 0f;
        var totalYaw = safeYaw + clampedOrbit;
        var forwardX = -MathF.Sin(totalYaw);
        var forwardZ = -MathF.Cos(totalYaw);
        var rightX = MathF.Cos(totalYaw);
        var rightZ = -MathF.Sin(totalYaw);
        return new CharGenCameraFrame(
            playerX + forwardX * safeDistance + rightX * safeLateral,
            playerY + safeCameraHeight,
            playerZ + forwardZ * safeDistance + rightZ * safeLateral,
            playerX + rightX * safeLateral,
            playerY + safeTargetHeight,
            playerZ + rightZ * safeLateral,
            clampedOrbit);
    }

    public static CharGenCameraFrame ComputeFocusedFrame(
        float originX,
        float originY,
        float originZ,
        float focusX,
        float focusY,
        float focusZ,
        bool hasFocusBone,
        float playerYaw,
        float orbitYaw,
        CharGenCameraZoomSpec spec,
        float lateralOffset = 0f)
    {
        var anchorX = originX;
        var anchorZ = originZ;
        var cameraHeight = spec.CameraHeight;
        var targetHeight = spec.TargetHeight;

        if (hasFocusBone && float.IsFinite(focusX) && float.IsFinite(focusY) && float.IsFinite(focusZ))
        {
            var dx = focusX - originX;
            var dz = focusZ - originZ;
            if (dx * dx + dz * dz <= 2.25f)
            {
                anchorX = focusX;
                anchorZ = focusZ;
            }

            if (targetHeight >= 1.4f)
            {
                var headRelY = focusY - originY;
                if (float.IsFinite(headRelY) && headRelY > 0.5f && headRelY < 2.2f)
                {
                    var deltaY = headRelY - DefaultTargetHeight;
                    cameraHeight += deltaY;
                    targetHeight += deltaY;
                }
            }
        }

        return ComputeFrame(
            anchorX,
            originY,
            anchorZ,
            playerYaw,
            orbitYaw,
            spec.Distance,
            cameraHeight,
            targetHeight,
            lateralOffset);
    }

    public static float ApplyClearance(float desiredDistance, float hitFraction, float minDistance = MinClearanceDistance)
    {
        var safeDesired = float.IsFinite(desiredDistance) && desiredDistance > 0f ? desiredDistance : DefaultDistance;
        var safeMin = float.IsFinite(minDistance) && minDistance > 0f ? MathF.Min(minDistance, safeDesired) : 0f;
        if (!float.IsFinite(hitFraction) || hitFraction >= 1f) return safeDesired;
        var clampedFraction = Math.Clamp(hitFraction, 0f, 1f);
        return MathF.Max(safeMin, safeDesired * clampedFraction);
    }

    public static bool ClearAfterTravel(bool isTraveling, bool isCharGenCameraActive, Action clearImmediate)
    {
        if (isTraveling || !isCharGenCameraActive) return false;
        clearImmediate();
        return true;
    }

    public static void CompleteExit(
        CharGenCameraState camera,
        bool clearedByTravel,
        bool isSeated,
        bool inCharGenCamera,
        Action<bool> leaveSeat)
    {
        camera.Reset();
        if (isSeated && inCharGenCamera)
            leaveSeat(!clearedByTravel);
    }

    public static bool ShouldTeleportToSeatReturn(bool restoreReturnPose, bool wasSeatedCamera, bool hasReturnPose) =>
        restoreReturnPose && wasSeatedCamera && hasReturnPose;
}

public sealed class CharGenCameraState
{
    private CharGenCameraZoomSpec _currentSpec = CharGenCamera.ZoomSpec(CharGenZoomMode.Medium);
    private float _panElapsed = CharGenCamera.SexPanDurationSeconds;
    private float _panStartOffset;

    public bool PapyrusActive { get; private set; }

    public bool MenuActive { get; private set; }

    public bool IsActive => PapyrusActive || MenuActive;

    public bool RunsMirrorSequence(bool seated, bool hasSpouse) => (seated && IsActive) || (hasSpouse && MenuActive);

    public float OrbitYaw { get; private set; }

    public float TurntableYaw { get; private set; }

    public CharGenZoomMode ZoomMode { get; private set; } = CharGenZoomMode.Medium;

    public CharGenCameraZoomSpec CurrentSpec => _currentSpec;

    public float LateralPanOffset { get; private set; }

    public bool SetPapyrusActive(bool active)
    {
        var wasActive = IsActive;
        PapyrusActive = active;
        if (wasActive != IsActive) ResetTransientOffsets();
        return wasActive != IsActive;
    }

    public bool SetMenuActive(bool active)
    {
        var wasActive = IsActive;
        MenuActive = active;
        if (wasActive != IsActive) ResetTransientOffsets();
        return wasActive != IsActive;
    }

    public float Orbit(float deltaRadians)
    {
        if (!IsActive || !float.IsFinite(deltaRadians)) return OrbitYaw;
        OrbitYaw = CharGenCamera.ClampOrbitYaw(OrbitYaw + deltaRadians);
        return OrbitYaw;
    }

    public float RotateCharacter(float deltaRadians)
    {
        if (!IsActive || !float.IsFinite(deltaRadians)) return TurntableYaw;
        TurntableYaw = CharGenCamera.ClampTurntableYaw(TurntableYaw + deltaRadians);
        return TurntableYaw;
    }

    public void SetZoom(CharGenZoomMode mode)
    {
        ZoomMode = mode;
    }

    public void TriggerSexPan(float direction)
    {
        var sign = direction < 0f ? -1f : 1f;
        _panStartOffset = sign * CharGenCamera.SexPanAmplitude;
        LateralPanOffset = _panStartOffset;
        _panElapsed = 0f;
    }

    public void ClearSexPan()
    {
        _panElapsed = CharGenCamera.SexPanDurationSeconds;
        _panStartOffset = 0f;
        LateralPanOffset = 0f;
    }

    public void Tick(float deltaSeconds)
    {
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0f) return;
        var target = CharGenCamera.ZoomSpec(ZoomMode);
        var alpha = 1f - MathF.Exp(-CharGenCamera.ZoomBlendSpeed * deltaSeconds);
        _currentSpec = new CharGenCameraZoomSpec(
            Lerp(_currentSpec.Distance, target.Distance, alpha),
            Lerp(_currentSpec.CameraHeight, target.CameraHeight, alpha),
            Lerp(_currentSpec.TargetHeight, target.TargetHeight, alpha),
            Lerp(_currentSpec.Fov, target.Fov, alpha));

        if (_panElapsed < CharGenCamera.SexPanDurationSeconds)
        {
            _panElapsed = MathF.Min(CharGenCamera.SexPanDurationSeconds, _panElapsed + deltaSeconds);
            var t = _panElapsed / CharGenCamera.SexPanDurationSeconds;
            var smooth = t * t * (3f - 2f * t);
            LateralPanOffset = Lerp(_panStartOffset, 0f, smooth);
        }
        else
        {
            LateralPanOffset = 0f;
        }
    }

    public void Reset()
    {
        PapyrusActive = false;
        MenuActive = false;
        ResetTransientOffsets();
    }

    private void ResetTransientOffsets()
    {
        OrbitYaw = 0f;
        TurntableYaw = 0f;
        ZoomMode = CharGenZoomMode.Medium;
        _currentSpec = CharGenCamera.ZoomSpec(CharGenZoomMode.Medium);
        _panElapsed = CharGenCamera.SexPanDurationSeconds;
        _panStartOffset = 0f;
        LateralPanOffset = 0f;
    }

    private static float Lerp(float from, float to, float t) => from + (to - from) * Math.Clamp(t, 0f, 1f);
}
