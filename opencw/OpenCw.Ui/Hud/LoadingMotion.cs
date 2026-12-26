using System;

namespace OpenCommonwealth.Services.Ui.Hud;

public readonly record struct LoadingLimits(
    float TurnMinDegrees,
    float TurnMaxDegrees,
    float ZoomMin,
    float ZoomMax,
    bool AllowRotation = true);

public sealed class LoadingMotion(LoadingLimits limits)
{
    private const float SpinRadiansPerSecond = 0.08f;
    private const float TurnPerPixel = 0.1f / 60f;
    private const float ZoomPerPixel = 0.025f / 60f;
    private const float SpinDelaySeconds = 1f;

    public const float KeyPanSpeed = 0.005f;
    public const float KeyPanPerSecond = KeyPanSpeed * 60f;
    public const float DefaultPanLimitX = 0.35f;
    public const float DefaultPanLimitY = 0.15f;

    private float _direction = -1f;
    private float _idle = SpinDelaySeconds;
    private float _panMinX = -DefaultPanLimitX;
    private float _panMaxX = DefaultPanLimitX;
    private float _panMinY = -DefaultPanLimitY;
    private float _panMaxY = DefaultPanLimitY;

    public float Angle { get; private set; }
    public float Zoom { get; private set; }
    public float PanX { get; private set; }
    public float PanY { get; private set; }
    public bool HoloMode { get; private set; }

    public void SetPanBounds(float minX, float maxX, float minY, float maxY)
    {
        if (!float.IsFinite(minX) || !float.IsFinite(maxX) || !float.IsFinite(minY) || !float.IsFinite(maxY))
            return;
        if (minX > maxX || minY > maxY)
            return;
        _panMinX = minX;
        _panMaxX = maxX;
        _panMinY = minY;
        _panMaxY = maxY;
        PanX = Math.Clamp(PanX, _panMinX, _panMaxX);
        PanY = Math.Clamp(PanY, _panMinY, _panMaxY);
    }

    public void AdjustPan(float deltaX, float deltaY)
    {
        if (!float.IsFinite(deltaX) || !float.IsFinite(deltaY))
            return;
        PanX = Math.Clamp(PanX + deltaX, _panMinX, _panMaxX);
        PanY = Math.Clamp(PanY + deltaY, _panMinY, _panMaxY);
    }

    public void PanKeys(float horizontal, float vertical, float delta)
    {
        if (!float.IsFinite(horizontal) || !float.IsFinite(vertical) || !float.IsFinite(delta) || delta <= 0f)
            return;
        AdjustPan(horizontal * KeyPanPerSecond * delta, vertical * KeyPanPerSecond * delta);
    }

    public bool ToggleHoloMode()
    {
        HoloMode = !HoloMode;
        return HoloMode;
    }

    public void Tick(float delta)
    {
        if (!float.IsFinite(delta) || delta <= 0f || !limits.AllowRotation)
            return;
        if (_idle < SpinDelaySeconds)
            _idle += delta;
        else
            Turn(_direction * SpinRadiansPerSecond * delta);
    }

    public void Drag(float pixelsRight, float pixelsDown)
    {
        if (!float.IsFinite(pixelsRight) || !float.IsFinite(pixelsDown))
            return;
        _idle = 0f;
        if (limits.AllowRotation && pixelsRight != 0f)
            Turn(-pixelsRight * TurnPerPixel);
        Zoom = Math.Max(Math.Min(Zoom + pixelsDown * ZoomPerPixel, limits.ZoomMax), limits.ZoomMin);
    }

    private void Turn(float step)
    {
        const float radians = MathF.PI / 180f;
        if (step < 0f && limits.TurnMinDegrees > -180f)
            step = Math.Max(step, limits.TurnMinDegrees * radians - Angle);
        if (step > 0f && limits.TurnMaxDegrees < 180f)
            step = Math.Min(step, limits.TurnMaxDegrees * radians - Angle);
        if (MathF.Abs(step) < 1e-6f)
            _direction = -_direction;
        else
            Angle += step;
    }
}
