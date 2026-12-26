using System;
using System.Globalization;

namespace OpenCommonwealth.Services.Audio;

public readonly record struct FadeCurve(float First, float Second, float Third, float Fourth)
{
    public float At(float fraction)
    {
        float scaled = Math.Clamp(fraction, 0f, 1f) * 3f;
        int segment = Math.Min((int)scaled, 2);
        var (from, to) = segment switch { 0 => (First, Second), 1 => (Second, Third), _ => (Third, Fourth) };
        return Math.Clamp(from + (to - from) * (scaled - segment), 0f, 1f);
    }
}

public readonly record struct DistanceFade(float InStart, float InEnd, FadeCurve In, float OutStart, float OutEnd, FadeCurve Out)
{
    private const float FullGain = 0.999f;

    public bool IsNone => InEnd <= 0f && OutEnd <= 0f;

    public float Reach => OutEnd > 0f ? OutEnd : float.PositiveInfinity;

    public float GainAt(float meters)
    {
        float gain = 1f;
        if (OutEnd > 0f)
        {
            if (meters >= OutEnd) return 0f;
            if (meters > OutStart) gain = Out.At((meters - OutStart) / (OutEnd - OutStart));
        }
        if (InEnd > 0f && meters < InEnd)
            gain *= meters < InStart ? 0f : In.At((meters - InStart) / (InEnd - InStart));
        return gain;
    }

    public float MaxDistanceFor(float meters)
    {
        float gain = GainAt(meters);
        return gain >= FullGain ? 0f : meters / (1f - gain);
    }
}

public sealed record OutputModel(bool Positional, float ReverbSend, DistanceFade Fade)
{
    private const uint AttenuatesBit = 1;
    private const string AttenuatesName = "Attenuates With Distance";

    public static bool? Attenuates(string? flags)
    {
        if (string.IsNullOrWhiteSpace(flags)) return null;
        var text = flags.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
            return (hex & AttenuatesBit) != 0;
        if (uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bits))
            return (bits & AttenuatesBit) != 0;
        return text.Contains(AttenuatesName, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsPositional(string? type) =>
        type is null || (type.Trim() != "1" && !type.Contains("Defined Speaker", StringComparison.OrdinalIgnoreCase));
}
