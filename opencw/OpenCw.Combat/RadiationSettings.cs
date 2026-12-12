using System;
using System.Globalization;

namespace OpenCommonwealth.Services.Combat;

public static class RadiationSettings
{
    public const string RadsDamageFactorSetting = "fRadsDamageFactor";
    public const string RadiationHealthCurveSetting = "fRadiationHealthCurve";
    public const string RadsMaxDamageReductionSetting = "fRadsMaxDamageReduction";
    public const string RadsScaleSetting = "fRadsScale";

    public const double VanillaRadsDamageFactor = 0.15;
    public const double VanillaRadiationHealthCurve = 1;
    public const double VanillaRadsMaxDamageReduction = 0.99;
    public const double VanillaRadsScale = 1000;

    private static double _factor = VanillaRadsDamageFactor;
    private static double _curve = VanillaRadiationHealthCurve;
    private static double _maxReduction = VanillaRadsMaxDamageReduction;
    private static double _scale = VanillaRadsScale;

    public static double RadsDamageFactor => _factor;

    public static double RadiationHealthCurve => _curve;

    public static double RadsMaxDamageReduction => _maxReduction;

    public static double RadsScale => _scale;

    public static RadiationValues CurrentValues => new(_factor, _curve, _maxReduction, _scale);

    public static RadiationValues VanillaValues => new(VanillaRadsDamageFactor, VanillaRadiationHealthCurve, VanillaRadsMaxDamageReduction, VanillaRadsScale);

    public static double RadiationCeiling(double rads)
    {
        if (!double.IsFinite(rads) || rads <= 0) return 1;
        var reduction = Math.Min(RadsMaxDamageReduction, RadsDamageFactor * rads / RadsScale);
        return Math.Clamp(1 - reduction, 0, 1);
    }

    public static bool Set(double? factor, double? curve) => Set(factor, curve, _maxReduction, _scale);

    public static bool Set(double? factor, double? curve, double? maxReduction, double? scale)
    {
        if (factor is not { } f || !double.IsFinite(f) || f < 0) return false;
        if (curve is not { } c || !double.IsFinite(c) || c < 0) return false;
        if (maxReduction is not { } m || !double.IsFinite(m) || m < 0 || m > 1) return false;
        _factor = f;
        _curve = c;
        _maxReduction = m;
        _scale = scale is { } s && double.IsFinite(s) && s > 0 ? s : VanillaRadsScale;
        return true;
    }

    public static void Reset()
    {
        _factor = VanillaRadsDamageFactor;
        _curve = VanillaRadiationHealthCurve;
        _maxReduction = VanillaRadsMaxDamageReduction;
        _scale = VanillaRadsScale;
    }

    public static bool Load(Func<string, string?> findGmValue)
    {
        ArgumentNullException.ThrowIfNull(findGmValue);
        var factor = Parse(findGmValue(RadsDamageFactorSetting));
        var curve = Parse(findGmValue(RadiationHealthCurveSetting));
        var maxReduction = Parse(findGmValue(RadsMaxDamageReductionSetting));
        var scale = Parse(findGmValue(RadsScaleSetting));
        if (Set(factor, curve, maxReduction, scale)) return true;
        Reset();
        return false;
    }

    private static double? Parse(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
}

public readonly struct RadiationValues
{
    public RadiationValues(double radsDamageFactor, double radiationHealthCurve, double radsMaxDamageReduction, double radsScale)
    {
        RadsDamageFactor = radsDamageFactor;
        RadiationHealthCurve = radiationHealthCurve;
        RadsMaxDamageReduction = radsMaxDamageReduction;
        RadsScale = radsScale;
    }

    public double RadsDamageFactor { get; }

    public double RadiationHealthCurve { get; }

    public double RadsMaxDamageReduction { get; }

    public double RadsScale { get; }
}
