using System;

namespace OpenCommonwealth;

public sealed class CameraShakeImpulse
{
    private double _strength;
    private double _duration;
    private double _elapsed;

    public double Amplitude => _duration > 0 ? _strength * Math.Max(0, 1 - _elapsed / _duration) : 0;
    public double Elapsed => _elapsed;

    public void Start(double strength, double duration)
    {
        if (!double.IsFinite(strength) || !double.IsFinite(duration) || strength <= 0) return;
        _strength = Math.Clamp(strength, 0, 1);
        _duration = duration > 0 ? duration : 0.5;
        _elapsed = 0;
    }

    public void Tick(double seconds)
    {
        if (double.IsFinite(seconds) && seconds > 0)
            _elapsed = Math.Min(_duration, _elapsed + seconds);
    }
}
