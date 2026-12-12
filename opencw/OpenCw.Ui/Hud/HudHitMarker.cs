namespace OpenCommonwealth.Services.Ui.Hud
{
using System;

public sealed class HudHitMarker
{
    public const double FrameRate = 30;
    public const int FirstFrame = 3;
    public const int LastFrame = 19;

    private double _elapsed = double.PositiveInfinity;

    public double Scale { get; set; } = 1;

    public int? Frame => _elapsed < Seconds ? Math.Min(LastFrame, FirstFrame + (int)(_elapsed * FrameRate)) : null;

    public static double Seconds => (LastFrame - FirstFrame + 1) / FrameRate;

    public void Start() => _elapsed = 0;

    public void Tick(double dt)
    {
        if (dt > 0 && _elapsed < Seconds)
            _elapsed += dt;
    }
}
}
