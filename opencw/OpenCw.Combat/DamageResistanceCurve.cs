namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::OpenCommonwealth.Services.Ui.PipBoy;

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
    public const string RadiationExposureValue = "RadResistExposure";
    public const string RadiationIngestionValue = "RadResistIngestion";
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

    public DamageResistanceProfile ApplyDeltas(DamageResistanceProfile? delta) => delta is null
        ? this
        : new(Clean(ResistanceOf(DamageType.Ballistic) + Finite(delta.Ballistic)),
            Clean(ResistanceOf(DamageType.Energy) + Finite(delta.Energy)),
            Clean(ResistanceOf(DamageType.Radiation) + Finite(delta.Radiation)),
            Clean(ResistanceOf(DamageType.Poison) + Finite(delta.Poison)));

    internal static bool Same(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static double Finite(double value) => double.IsFinite(value) ? value : 0;

    internal static double Clean(double value) => double.IsFinite(value) && value > 0 ? value : 0;
}

public static class DamageResistanceBuffs
{
    public static DamageResistanceProfile AddBuffs(this DamageResistanceProfile profile, IReadOnlyDictionary<string, double>? buffs)
    {
        if (buffs is null || buffs.Count == 0) return profile;
        double ballistic = profile.ResistanceOf(DamageType.Ballistic);
        double energy = profile.ResistanceOf(DamageType.Energy);
        double radiation = profile.ResistanceOf(DamageType.Radiation);
        double poison = profile.ResistanceOf(DamageType.Poison);
        foreach (var (actorValue, amount) in buffs)
            Accumulate(actorValue, amount, ref ballistic, ref energy, ref radiation, ref poison);
        return new(DamageResistanceProfile.Clean(ballistic), DamageResistanceProfile.Clean(energy), DamageResistanceProfile.Clean(radiation), DamageResistanceProfile.Clean(poison));
    }

    public static void Accumulate(string? actorValue, double amount, ref double ballistic, ref double energy, ref double radiation, ref double poison)
    {
        if (!double.IsFinite(amount) || amount == 0) return;
        if (DamageResistanceProfile.Same(actorValue, DamageResistanceProfile.BallisticValue)) ballistic += amount;
        else if (DamageResistanceProfile.Same(actorValue, DamageResistanceProfile.EnergyValue)) energy += amount;
        else if (DamageResistanceProfile.Same(actorValue, DamageResistanceProfile.RadiationValue)) radiation += amount;
        else if (DamageResistanceProfile.Same(actorValue, DamageResistanceProfile.PoisonValue)) poison += amount;
    }
}

public sealed record DamageMitigationSettings(double? Coefficient = null, double? Exponent = null, double? MinMultiplier = null, double? MaxMultiplier = null)
{
    public const string CoefficientSetting = "fDamageResistanceCoeff";
    public const string CoefficientAliasSetting = "fPhysicalDamageCoeff";
    public const string ExponentSetting = "fDamageResistanceExp";
    public const string MinMultiplierSetting = "fDamageResistanceMin";
    public const string MaxMultiplierSetting = "fDamageResistanceMax";

    public bool HasCurve => Positive(Coefficient) is not null || Positive(Exponent) is not null || Bound(MinMultiplier, 0) > 0 || Bound(MaxMultiplier, 0) > 0;

    public double EffectiveCoefficient => Positive(Coefficient) ?? Math.Pow(new ArmorMitigationCurve().EffectiveBaseFactor, 1.0 / EffectiveExponent);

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
    public static DamageType? TypeOfResist(string? resistActorValue) =>
        DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.BallisticValue) ? DamageType.Ballistic
        : DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.EnergyValue) ? DamageType.Energy
        : DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.PoisonValue) ? DamageType.Poison
        : DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.RadiationValue) || DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.RadiationExposureValue) || DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.RadiationIngestionValue) ? DamageType.Radiation
        : null;

    public static double EffectiveResistance(double resistance, double armorPenetration)
    {
        if (double.IsPositiveInfinity(resistance)) return double.PositiveInfinity;
        if (!double.IsFinite(resistance) || resistance <= 0) return 0;
        var pen = double.IsFinite(armorPenetration) ? Math.Clamp(armorPenetration, 0.0, 1.0) : 0.0;
        return resistance * (1.0 - pen);
    }

    public static double Multiplier(double rawDamage, double resistance, DamageMitigationSettings? settings = null) =>
        Multiplier(rawDamage, resistance, settings, armorPenetration: 0.0);

    public static double Multiplier(double rawDamage, double resistance, DamageMitigationSettings? settings, double armorPenetration)
    {
        if (!double.IsFinite(rawDamage) || rawDamage <= 0) return 0;
        var effectiveResistance = EffectiveResistance(resistance, armorPenetration);
        if (settings is not { HasCurve: true })
        {
            if (double.IsPositiveInfinity(effectiveResistance)) return new ArmorMitigationCurve().Min;
            return ArmorMitigation.DamageMultiplier(rawDamage, effectiveResistance);
        }
        if (double.IsPositiveInfinity(effectiveResistance)) return settings.EffectiveMin;
        if (!double.IsFinite(effectiveResistance) || effectiveResistance <= 0) return 1.0;
        var multiplier = Math.Pow(rawDamage * settings.EffectiveCoefficient / effectiveResistance, settings.EffectiveExponent);
        return double.IsFinite(multiplier) ? Math.Clamp(multiplier, settings.EffectiveMin, settings.EffectiveMax) : settings.EffectiveMax;
    }

    public static double Mitigate(double rawDamage, DamageType type, DamageResistanceProfile? profile, DamageMitigationSettings? settings = null) =>
        Mitigate(rawDamage, type, profile, settings, armorPenetration: 0.0);

    public static double Mitigate(double rawDamage, DamageType type, DamageResistanceProfile? profile, DamageMitigationSettings? settings, double armorPenetration)
    {
        if (!double.IsFinite(rawDamage) || rawDamage <= 0) return 0;
        var mitigated = rawDamage * Multiplier(rawDamage, profile?.ResistanceOf(type) ?? 0, settings, armorPenetration);
        return double.IsFinite(mitigated) && mitigated > 0 ? mitigated : 0;
    }

    public static IReadOnlyList<TypedDamageChannel> Split(double amount, IReadOnlyList<TypedDamageChannel>? weights)
    {
        // Invariant: null weights are an untyped hit; empty weights mean the typed damage read failed, so nothing lands.
        if (weights is { Count: 0 }) return [];
        var total = 0.0;
        for (var i = 0; i < weights?.Count; i++) total += weights[i].Amount;
        if (!(total > 0) || !double.IsFinite(total)) return [new TypedDamageChannel(DamageType.Ballistic, amount)];
        var split = new TypedDamageChannel[weights!.Count];
        for (var i = 0; i < split.Length; i++) split[i] = weights[i] with { Amount = amount * weights[i].Amount / total };
        return split;
    }

    public static bool Hit(this PlayerVitalsTarget target, double amount, DamageSource source, IReadOnlyList<TypedDamageChannel>? weights, LimbKind? struck = null)
    {
        var landed = false;
        foreach (var channel in Split(amount, weights))
            landed |= target.Change(TrackedActorValue.Health, -channel.Amount, source, channel.Type, struck);
        return landed;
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
