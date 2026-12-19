using System;

namespace OpenCommonwealth;

public enum FootstepGait
{
    Sneak,
    Walk,
    Run,
}

public sealed class PerceptionFootstepTracker
{
    public const float StrideMetres = 1.6f;
    public const float SneakSpeed = 1.5f;
    public const float RunSpeed = 5f;
    public const float MaxFrameDistance = 4f;

    private bool _hasLast;
    private float _lastX;
    private float _lastZ;
    private float _stride;

    public float AccumulatedStride => _stride;

    public void Reset()
    {
        _hasLast = false;
        _lastX = 0f;
        _lastZ = 0f;
        _stride = 0f;
    }

    public bool Step(float x, float z, double delta, out float speed)
    {
        speed = 0f;
        if (!float.IsFinite(x) || !float.IsFinite(z))
            return false;

        if (!_hasLast)
        {
            _hasLast = true;
            _lastX = x;
            _lastZ = z;
            return false;
        }

        if (!double.IsFinite(delta) || delta <= 0.0)
            return false;

        float prevX = _lastX;
        float prevZ = _lastZ;
        _lastX = x;
        _lastZ = z;

        float dx = x - prevX;
        float dz = z - prevZ;
        float moved = MathF.Sqrt(dx * dx + dz * dz);
        if (!float.IsFinite(moved) || moved > MaxFrameDistance)
        {
            _stride = 0f;
            return false;
        }

        _stride += moved;
        if (_stride < StrideMetres)
            return false;

        _stride = 0f;
        double rawSpeed = moved / delta;
        speed = rawSpeed >= float.MaxValue ? float.MaxValue : (float)rawSpeed;
        return true;
    }

    public static FootstepGait ClassifyGait(float speed)
    {
        if (!float.IsFinite(speed) || speed <= SneakSpeed)
            return FootstepGait.Sneak;
        if (speed >= RunSpeed)
            return FootstepGait.Run;
        return FootstepGait.Walk;
    }

    public static float SelectLoudness(float speed, float sneakLoudness, float walkLoudness, float runLoudness)
    {
        FootstepGait gait = ClassifyGait(speed);
        if (gait == FootstepGait.Sneak)
            return sneakLoudness;
        if (gait == FootstepGait.Run)
            return runLoudness;
        return walkLoudness;
    }
}
