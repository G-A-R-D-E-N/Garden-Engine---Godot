namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;

public enum DamageType
{
    Ballistic,
    Energy,
    Radiation,
    Poison,
}

public sealed record TypedDamageChannel(DamageType Type, double Amount);

public sealed record DamageResistanceProfile(double Ballistic = 0, double Energy = 0, double Radiation = 0, double Poison = 0)
{
    public const string BallisticValue = "DamageResist";
    public const string EnergyValue = "EnergyResist";
    public const string RadiationValue = "RadResist";
    public const string PoisonValue = "PoisonResist";

    public static DamageResistanceProfile Zero { get; } = new();

    public double ResistanceOf(DamageType type) => Clean(type switch
    {
        DamageType.Ballistic => Ballistic,
        DamageType.Energy => Energy,
        DamageType.Radiation => Radiation,
        _ => Poison,
    });

    public DamageResistanceProfile Plus(DamageResistanceProfile? other) => other is null
        ? this
        : new(ResistanceOf(DamageType.Ballistic) + other.ResistanceOf(DamageType.Ballistic),
            ResistanceOf(DamageType.Energy) + other.ResistanceOf(DamageType.Energy),
            ResistanceOf(DamageType.Radiation) + other.ResistanceOf(DamageType.Radiation),
            ResistanceOf(DamageType.Poison) + other.ResistanceOf(DamageType.Poison));

    public DamageResistanceProfile AddBuffs(IReadOnlyDictionary<string, double>? buffs)
    {
        if (buffs is null || buffs.Count == 0) return this;
        var total = this;
        foreach (var (actorValue, amount) in buffs)
        {
            if (!double.IsFinite(amount) || amount == 0) continue;
            total = total.Plus(FromBuff(actorValue, amount));
        }
        return total;
    }

    private static DamageResistanceProfile? FromBuff(string? actorValue, double amount)
    {
        if (Same(actorValue, BallisticValue)) return new(Ballistic: amount);
        if (Same(actorValue, EnergyValue)) return new(Energy: amount);
        if (Same(actorValue, RadiationValue)) return new(Radiation: amount);
        return Same(actorValue, PoisonValue) ? new(Poison: amount) : null;
    }

    private static bool Same(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static double Clean(double value) => double.IsFinite(value) && value > 0 ? value : 0;
}

public sealed record DamageMitigationSettings(double? Coefficient = null, double? Exponent = null, double? MinMultiplier = null, double? MaxMultiplier = null)
{
    public const string CoefficientSetting = "fDamageResistanceCoeff";
    public const string CoefficientAliasSetting = "fPhysicalDamageCoeff";
    public const string ExponentSetting = "fDamageResistanceExp";
    public const string MinMultiplierSetting = "fDamageResistanceMin";
    public const string MaxMultiplierSetting = "fDamageResistanceMax";

    public bool HasCurve => Positive(Coefficient) is not null || Positive(Exponent) is not null || Bound(MinMultiplier, 0) > 0 || Bound(MaxMultiplier, 0) > 0;

    public double EffectiveCoefficient => Positive(Coefficient) ?? new ArmorMitigationCurve().EffectiveBaseFactor;

    public double EffectiveExponent => Positive(Exponent) ?? new ArmorMitigationCurve().EffectiveExponent;

    public double EffectiveMin => Bound(MinMultiplier, new ArmorMitigationCurve().Min);

    public double EffectiveMax
    {
        get
        {
            var ceiling = Bound(MaxMultiplier, new ArmorMitigationCurve().Max);
            return ceiling < EffectiveMin ? EffectiveMin : ceiling;
        }
    }

    public ArmorMitigationCurve? ArmorCurve => HasCurve
        ? new ArmorMitigationCurve(EffectiveCoefficient, EffectiveExponent, EffectiveMin, EffectiveMax)
        : null;

    public static DamageMitigationSettings Read(Func<string, string?>? gmstFloat)
    {
        if (gmstFloat is null) return new DamageMitigationSettings();
        return new DamageMitigationSettings(
            Number(gmstFloat(CoefficientSetting)) ?? Number(gmstFloat(CoefficientAliasSetting)),
            Number(gmstFloat(ExponentSetting)),
            Number(gmstFloat(MinMultiplierSetting)),
            Number(gmstFloat(MaxMultiplierSetting)));
    }

    private static double? Positive(double? value) => value is { } number && double.IsFinite(number) && number > 0 ? number : null;

    private static double Bound(double? value, double fallback) =>
        value is { } number && double.IsFinite(number) && number > 0 && number <= 1 ? number : fallback;

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value > 0 ? value : null;
}

public static class DamageResistanceCurve
{
    public static double Multiplier(double rawDamage, double resistance, DamageMitigationSettings? settings = null)
    {
        if (!double.IsFinite(rawDamage) || rawDamage <= 0) return 0;
        if (settings is not { HasCurve: true })
        {
            if (double.IsPositiveInfinity(resistance)) return new ArmorMitigationCurve().Min;
            return ArmorMitigation.DamageMultiplier(rawDamage, resistance);
        }
        if (double.IsPositiveInfinity(resistance)) return settings.EffectiveMin;
        if (!double.IsFinite(resistance) || resistance <= 0) return 1.0;
        var multiplier = Math.Pow(rawDamage * settings.EffectiveCoefficient / resistance, settings.EffectiveExponent);
        return double.IsFinite(multiplier) ? Math.Clamp(multiplier, settings.EffectiveMin, settings.EffectiveMax) : settings.EffectiveMax;
    }

    public static double Mitigate(double rawDamage, DamageType type, DamageResistanceProfile? profile, DamageMitigationSettings? settings = null)
    {
        if (!double.IsFinite(rawDamage) || rawDamage <= 0) return 0;
        var mitigated = rawDamage * Multiplier(rawDamage, profile?.ResistanceOf(type) ?? 0, settings);
        return double.IsFinite(mitigated) && mitigated > 0 ? mitigated : 0;
    }

    public static double MitigateChannels(IReadOnlyList<TypedDamageChannel>? channels, DamageResistanceProfile? profile, DamageMitigationSettings? settings = null)
    {
        if (channels is null) return 0;
        var total = 0.0;
        foreach (var channel in channels)
        {
            if (channel is null) continue;
            var mitigated = Mitigate(channel.Amount, channel.Type, profile, settings);
            if (double.IsFinite(mitigated)) total += mitigated;
        }
        return total;
    }
}
}
