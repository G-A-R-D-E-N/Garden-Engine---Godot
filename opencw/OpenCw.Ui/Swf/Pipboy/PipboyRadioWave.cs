using System;
using OpenCommonwealth.Services.Ui.PipBoy;

namespace OpenCommonwealth.Services.Ui.Swf;

public readonly record struct PipboyCrtSettings(
    double ScanlineCount,
    double ScanlineStrength,
    double VignetteStrength,
    double PhosphorGlow,
    double RollSpeed,
    double RollStrength)
{
    public static readonly PipboyCrtSettings Default = new(
        ScanlineCount: 240.0,
        ScanlineStrength: 0.14,
        VignetteStrength: 0.22,
        PhosphorGlow: 0.06,
        RollSpeed: 0.08,
        RollStrength: 0.05);

    public PipboyCrtSettings Clamped() => new(
        TerminalCrtOverlayConfig.ClampFinite(ScanlineCount, 60.0, 720.0, Default.ScanlineCount),
        TerminalCrtOverlayConfig.ClampFinite(ScanlineStrength, 0.0, 0.35, Default.ScanlineStrength),
        TerminalCrtOverlayConfig.ClampFinite(VignetteStrength, 0.0, 0.5, Default.VignetteStrength),
        TerminalCrtOverlayConfig.ClampFinite(PhosphorGlow, 0.0, 0.2, Default.PhosphorGlow),
        TerminalCrtOverlayConfig.ClampFinite(RollSpeed, 0.0, 1.0, Default.RollSpeed),
        TerminalCrtOverlayConfig.ClampFinite(RollStrength, 0.0, 0.2, Default.RollStrength));
}

public static class PipboyRadioWave
{
    public const string WaveNode = "RadioWave_mc";
    public const string DeadNode = "DeadWave_mc";
    public const int SampleCount = 48;
    public const double WaveWidth = 260.0;
    public const double BaseAmplitude = 24.0;
    public const double MinScaleY = 0.25;
    public const double MaxScaleY = 1.0;

    public static bool IsLive(RadioModel radio) =>
        (radio.InRange || radio.Tape is not null) && !radio.Muted;

    public static double AmplitudeScale(double phaseSeconds, bool active, bool muted)
    {
        if (!active || muted || !double.IsFinite(phaseSeconds))
            return 0.0;
        var envelope = 0.5 + 0.3 * Math.Sin(phaseSeconds * 3.7) + 0.2 * Math.Sin(phaseSeconds * 7.3 + 0.9);
        return Math.Clamp(MinScaleY + envelope * (MaxScaleY - MinScaleY), MinScaleY, MaxScaleY);
    }

    public static void Sample(double phaseSeconds, bool active, bool muted, Span<double> output)
    {
        if (output.IsEmpty)
            return;
        if (!active || muted || !double.IsFinite(phaseSeconds))
        {
            output.Clear();
            return;
        }
        var denom = Math.Max(1, output.Length - 1);
        for (int i = 0; i < output.Length; i++)
        {
            var u = (double)i / denom;
            var window = Math.Sin(u * Math.PI);
            var carrier = Math.Sin(u * Math.PI * 6.0 + phaseSeconds * 9.5) * 0.62
                + Math.Sin(u * Math.PI * 13.0 - phaseSeconds * 15.0) * 0.26
                + Math.Sin(u * Math.PI * 21.0 + phaseSeconds * 23.0) * 0.12;
            output[i] = Math.Clamp(carrier * window, -1.0, 1.0);
        }
    }

    public static void Apply(SwfBindings bindings, RadioModel radio)
    {
        if (IsLive(radio))
        {
            bindings.Hide.Remove(WaveNode);
            bindings.Show.Add(WaveNode);
            bindings.Show.Remove(DeadNode);
            bindings.Hide.Add(DeadNode);
            return;
        }
        bindings.Show.Remove(WaveNode);
        bindings.Hide.Add(WaveNode);
        bindings.Hide.Remove(DeadNode);
        bindings.Show.Add(DeadNode);
    }
}
