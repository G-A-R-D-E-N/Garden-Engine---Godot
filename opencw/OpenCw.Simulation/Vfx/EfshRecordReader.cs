namespace OpenCommonwealth.Services.Vfx
{
using global::System;
using global::System.Globalization;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;

public sealed record EfshRecord
{
    public string Key { get; init; } = string.Empty;

    public double FillRed { get; init; } = 1.0;

    public double FillGreen { get; init; } = 1.0;

    public double FillBlue { get; init; } = 1.0;

    public double FillAlpha { get; init; } = 1.0;

    public double EdgeRed { get; init; }

    public double EdgeGreen { get; init; }

    public double EdgeBlue { get; init; }

    public double EdgeAlpha { get; init; } = 1.0;

    public double EmissiveRed { get; init; }

    public double EmissiveGreen { get; init; }

    public double EmissiveBlue { get; init; }

    public double Alpha { get; init; } = 1.0;

    public double BaseColorScale { get; init; } = 1.0;

    public double FalloffStartAngle { get; init; } = 1.0;

    public double FalloffStopAngle { get; init; } = 1.0;

    public double FalloffStartOpacity { get; init; } = 1.0;

    public double FalloffStopOpacity { get; init; } = 1.0;

    public double SoftDepth { get; init; }

    public double EmissiveMultiple { get; init; }

    public double FadeInSeconds { get; init; }

    public double FadeOutSeconds { get; init; }

    public double? DurationSeconds { get; init; }

    public uint Flags { get; init; }

    public EffectShaderParameters Parameters => new(
        BaseColorScale, FalloffStartAngle, FalloffStopAngle, FalloffStartOpacity, FalloffStopOpacity,
        SoftDepth, EmissiveMultiple, Flags,
        FillRed, FillGreen, FillBlue, FillAlpha,
        EdgeRed, EdgeGreen, EdgeBlue, EdgeAlpha,
        EmissiveRed, EmissiveGreen, EmissiveBlue, Alpha);

    public bool HasFlag(uint bit) => bit != 0 && (Flags & bit) == bit;
}

public static class EfshRecordReader
{
    public static EfshRecord? Read(IRecordReader reader, string effectShaderKey)
    {
        if (reader is null || string.IsNullOrWhiteSpace(effectShaderKey) || reader.Signature(effectShaderKey) != "EFSH") return null;
        var fill = Color(reader, effectShaderKey, "FillColor", "Fill", 1.0, 1.0, 1.0, 1.0);
        var edge = Color(reader, effectShaderKey, "EdgeColor", "Edge", 0.0, 0.0, 0.0, 1.0);
        var emissive = Color(reader, effectShaderKey, "EmissiveColor", "Emissive", 0.0, 0.0, 0.0, 1.0);
        var alpha = Number(reader, effectShaderKey, 1.0, "BaseAlpha", "Alpha");
        return new EfshRecord
        {
            Key = effectShaderKey,
            FillRed = fill.R,
            FillGreen = fill.G,
            FillBlue = fill.B,
            FillAlpha = fill.A,
            EdgeRed = edge.R,
            EdgeGreen = edge.G,
            EdgeBlue = edge.B,
            EdgeAlpha = edge.A,
            EmissiveRed = emissive.R,
            EmissiveGreen = emissive.G,
            EmissiveBlue = emissive.B,
            Alpha = alpha,
            BaseColorScale = Number(reader, effectShaderKey, 1.0, "BaseColorScale"),
            FalloffStartAngle = Number(reader, effectShaderKey, 1.0, "FalloffStartAngle"),
            FalloffStopAngle = Number(reader, effectShaderKey, 1.0, "FalloffStopAngle"),
            FalloffStartOpacity = Number(reader, effectShaderKey, 1.0, "FalloffStartOpacity"),
            FalloffStopOpacity = Number(reader, effectShaderKey, 1.0, "FalloffStopOpacity"),
            SoftDepth = Nonnegative(Number(reader, effectShaderKey, 0.0, "SoftDepth")),
            EmissiveMultiple = Nonnegative(Number(reader, effectShaderKey, 0.0, "EmissiveMultiple")),
            FadeInSeconds = Nonnegative(Number(reader, effectShaderKey, 0.0, "FadeInDuration", "FadeInTime", "FadeIn")),
            FadeOutSeconds = Nonnegative(Number(reader, effectShaderKey, 0.0, "FadeOutDuration", "FadeOutTime", "FadeOut")),
            DurationSeconds = Positive(Number(reader, effectShaderKey, 0.0, "Duration")),
            Flags = Unsigned(reader, effectShaderKey, "Flags"),
        };
    }

    private static (double R, double G, double B, double A) Color(IRecordReader reader, string id, string packedToken, string componentPrefix, double fr, double fg, double fb, double fa)
    {
        var red = NumberOrNull(reader, id, packedToken + "Red", componentPrefix + "Red");
        var green = NumberOrNull(reader, id, packedToken + "Green", componentPrefix + "Green");
        var blue = NumberOrNull(reader, id, packedToken + "Blue", componentPrefix + "Blue");
        var alpha = NumberOrNull(reader, id, packedToken + "Alpha", componentPrefix + "Alpha");
        if (red.HasValue || green.HasValue || blue.HasValue || alpha.HasValue)
            return (red ?? fr, green ?? fg, blue ?? fb, alpha ?? fa);
        var packed = VfxSchemaScalars.Scalar(reader, "EFSH", id, packedToken);
        return Packed(packed) ?? (fr, fg, fb, fa);
    }

    private static (double R, double G, double B, double A)? Packed(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split(new[] { ',', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is < 3 or > 4) return null;
        var values = new double[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value)) return null;
            values[i] = value;
        }
        return (values[0], values[1], values[2], parts.Length == 4 ? values[3] : 1.0);
    }

    private static double Number(IRecordReader reader, string id, double fallback, params string[] tokens) =>
        NumberOrNull(reader, id, tokens) ?? fallback;

    private static double? NumberOrNull(IRecordReader reader, string id, params string[] tokens)
    {
        var text = VfxSchemaScalars.Scalar(reader, "EFSH", id, tokens);
        return text is not null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
    }

    private static uint Unsigned(IRecordReader reader, string id, params string[] tokens)
    {
        var text = VfxSchemaScalars.Scalar(reader, "EFSH", id, tokens);
        return text is not null && uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0u;
    }

    private static double Nonnegative(double value) => value > 0 && double.IsFinite(value) ? value : 0.0;

    private static double? Positive(double value) => value > 0 && double.IsFinite(value) ? value : null;
}

internal static class VfxSchemaScalars
{
    internal static string? Scalar(IRecordReader reader, string signature, string id, params string[] tokens)
    {
        foreach (var token in tokens)
        {
            var path = SchemaPath(signature, token);
            if (path is not null && reader.Scalar(id, path) is { Length: > 0 } value) return value;
            var direct = signature + "\\" + token;
            if (reader.Scalar(id, direct) is { Length: > 0 } fallback) return fallback;
        }
        return null;
    }

    internal static string? Link(IRecordReader reader, string signature, string id, params string[] tokens) =>
        RecordRows.Format(Scalar(reader, signature, id, tokens));

    internal static string? SchemaPath(string signature, string token)
    {
        try
        {
            foreach (var entry in RecordFieldSchemaEx.For(signature))
                if (entry.Path.Contains(token, StringComparison.OrdinalIgnoreCase)) return entry.Path;
            return null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
    }
}
}
