using System;

namespace OpenCommonwealth.Services.Ui.Hud;

public readonly record struct LoadingLimits(float TurnMinDegrees, float TurnMaxDegrees, float ZoomMin, float ZoomMax);

public sealed class LoadingMotion(LoadingLimits limits)
{
    private const float SpinRadiansPerSecond = 0.08f;
    private const float TurnPerPixel = 0.1f / 60f;
    private const float ZoomPerPixel = 0.025f / 60f;
    private const float SpinDelaySeconds = 1f;

    private float _direction = -1f;
    private float _idle = SpinDelaySeconds;

    public float Angle { get; private set; }
    public float Zoom { get; private set; }

    public void Tick(float delta)
    {
        if (!float.IsFinite(delta) || delta <= 0f)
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
        if (pixelsRight != 0f)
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
