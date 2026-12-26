namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.PipBoy;

public enum DamageType
{
    Ballistic,
    Energy,
    Radiation,
    Poison,
    Fire,
    Frost,
    Electric,
}

public sealed record TypedDamageChannel(DamageType Type, double Amount);

public sealed record DamageResistanceProfile(double Ballistic = 0, double Energy = 0, double Radiation = 0, double Poison = 0, double Fire = 0, double Frost = 0, double Electric = 0)
{
    public const string BallisticValue = "DamageResist";
    public const string EnergyValue = "EnergyResist";
    public const string FireValue = "FireResist";
    public const string FrostValue = "FrostResist";
    public const string ElectricValue = "ElectricResist";
    public const string RadiationExposureValue = "RadResistExposure";
    public const string RadiationIngestionValue = "RadResistIngestion";
    public const string PoisonValue = "PoisonResist";

    public static DamageResistanceProfile Zero { get; } = new();

    public double ResistanceOf(DamageType type) => Clean(type switch
    {
        DamageType.Ballistic => Ballistic,
        DamageType.Energy => Energy,
        DamageType.Radiation => Radiation,
        DamageType.Fire => Fire,
        DamageType.Frost => Frost,
        DamageType.Electric => Electric,
        _ => Poison,
    });

    public DamageResistanceProfile Plus(DamageResistanceProfile? other) => other is null
        ? this
        : new(ResistanceOf(DamageType.Ballistic) + other.ResistanceOf(DamageType.Ballistic),
            ResistanceOf(DamageType.Energy) + other.ResistanceOf(DamageType.Energy),
            ResistanceOf(DamageType.Radiation) + other.ResistanceOf(DamageType.Radiation),
            ResistanceOf(DamageType.Poison) + other.ResistanceOf(DamageType.Poison),
            ResistanceOf(DamageType.Fire) + other.ResistanceOf(DamageType.Fire),
            ResistanceOf(DamageType.Frost) + other.ResistanceOf(DamageType.Frost),
            ResistanceOf(DamageType.Electric) + other.ResistanceOf(DamageType.Electric));

    public DamageResistanceProfile ApplyDeltas(DamageResistanceProfile? delta) => delta is null
        ? this
        : new(Clean(ResistanceOf(DamageType.Ballistic) + Finite(delta.Ballistic)),
            Clean(ResistanceOf(DamageType.Energy) + Finite(delta.Energy)),
            Clean(ResistanceOf(DamageType.Radiation) + Finite(delta.Radiation)),
            Clean(ResistanceOf(DamageType.Poison) + Finite(delta.Poison)),
            Clean(ResistanceOf(DamageType.Fire) + Finite(delta.Fire)),
            Clean(ResistanceOf(DamageType.Frost) + Finite(delta.Frost)),
            Clean(ResistanceOf(DamageType.Electric) + Finite(delta.Electric)));

    internal static bool Same(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static double Finite(double value) => double.IsFinite(value) ? value : 0;

    internal static double Clean(double value) => double.IsFinite(value) && value > 0 ? value : 0;
}

public static class DamageResistanceBuffs
{
    public static DamageResistanceProfile With(this DamageResistanceProfile profile, string? actorValue, double amount)
    {
        if (!double.IsFinite(amount) || amount == 0 || DamageResistanceProfile.Same(actorValue, DamageResistanceProfile.RadiationIngestionValue)) return profile;
        return DamageResistanceCurve.TypeOfResist(actorValue) switch
        {
            DamageType.Ballistic => profile with { Ballistic = profile.Ballistic + amount },
            DamageType.Energy => profile with { Energy = profile.Energy + amount },
            DamageType.Radiation => profile with { Radiation = profile.Radiation + amount },
            DamageType.Poison => profile with { Poison = profile.Poison + amount },
            DamageType.Fire => profile with { Fire = profile.Fire + amount },
            DamageType.Frost => profile with { Frost = profile.Frost + amount },
            DamageType.Electric => profile with { Electric = profile.Electric + amount },
            _ => profile,
        };
    }
}

public sealed record ResistanceRule(float DamageFactor, float DamageBase, float ArmorFactor, float ArmorBase, float Exponent, float MaxShare, float MinShare)
{
    public float Share(float damage, float resistance)
    {
        if (!(resistance > 0)) return 1;
        var divisor = ArmorFactor * resistance + ArmorBase;
        var raw = divisor == 0 ? 0 : MathF.Pow((DamageFactor * damage + DamageBase) / divisor, Exponent);
        if (raw >= MaxShare) raw = MaxShare;
        return raw > MinShare ? raw : MinShare;
    }
}

public sealed record DamageMitigationSettings(
    ResistanceRule? Physical = null,
    ResistanceRule? Energy = null,
    ResistanceRule? Fire = null,
    ResistanceRule? Frost = null,
    ResistanceRule? Shock = null,
    ResistanceRule? Rads = null,
    ResistanceRule? Poison = null)
{
    public ResistanceRule? RuleFor(DamageType type) => type switch
    {
        DamageType.Ballistic => Physical,
        DamageType.Energy => Energy,
        DamageType.Fire => Fire,
        DamageType.Frost => Frost,
        DamageType.Electric => Shock,
        DamageType.Radiation => Rads,
        DamageType.Poison => Poison,
        _ => null,
    };

    public static string SettingName(string family, string part) => "f" + family + part;

    public static DamageMitigationSettings Read(Func<string, float?> setting, ICollection<string>? missing = null)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return new DamageMitigationSettings(
            Family("Physical", setting, missing),
            Family("Energy", setting, missing),
            Family("Fire", setting, missing),
            Family("Frost", setting, missing),
            Family("Shock", setting, missing),
            Family("Rads", setting, missing),
            Family("Poison", setting, missing));
    }

    private static ResistanceRule? Family(string family, Func<string, float?> setting, ICollection<string>? missing)
    {
        float? Value(string part)
        {
            var name = SettingName(family, part);
            var value = setting(name);
            if (value is null) missing?.Add(name);
            return value;
        }

        var damageFactor = Value("DamageFactor");
        var damageBase = Value("DamageBase");
        var armorFactor = Value("ArmorFactor");
        var armorBase = Value("ArmorBase");
        var exponent = Value("ArmorDmgReductionExp");
        var max = Value("MaxDamageReduction");
        var min = Value("MinDamageReduction");
        return damageFactor is { } df && damageBase is { } db && armorFactor is { } af && armorBase is { } ab
            && exponent is { } exp && max is { } high && min is { } low
            ? new ResistanceRule(df, db, af, ab, exp, high, low)
            : null;
    }
}

public static class DamageResistanceCurve
{
    public static DamageType? TypeOfResist(string? resistActorValue) =>
        DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.BallisticValue) ? DamageType.Ballistic
        : DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.EnergyValue) ? DamageType.Energy
        : DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.FireValue) ? DamageType.Fire
        : DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.FrostValue) ? DamageType.Frost
        : DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.ElectricValue) ? DamageType.Electric
        : DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.PoisonValue) ? DamageType.Poison
        : DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.RadiationExposureValue) || DamageResistanceProfile.Same(resistActorValue, DamageResistanceProfile.RadiationIngestionValue) ? DamageType.Radiation
        : null;

    public static double EffectiveResistance(double resistance, double armorPenetration)
    {
        if (double.IsPositiveInfinity(resistance)) return double.PositiveInfinity;
        if (!double.IsFinite(resistance) || resistance <= 0) return 0;
        var pen = double.IsFinite(armorPenetration) ? Math.Clamp(armorPenetration, 0.0, 1.0) : 0.0;
        return resistance * (1.0 - pen);
    }

    public static double Multiplier(DamageType type, double rawDamage, double resistance, DamageMitigationSettings? settings, double armorPenetration = 0.0)
    {
        if (!double.IsFinite(rawDamage) || rawDamage <= 0) return 0;
        if (settings?.RuleFor(type) is not { } rule) return 1;
        return rule.Share((float)rawDamage, (float)EffectiveResistance(resistance, armorPenetration));
    }

    public static double FlatShare(double resistance) =>
        resistance > 0 ? 1f - MathF.Min((float)resistance, 100f) / 100f : 1;

    public static double ShareAgainst(string? resistActorValue, double rawDamage, double resistance, DamageMitigationSettings? settings) =>
        TypeOfResist(resistActorValue) is { } type ? Multiplier(type, rawDamage, resistance, settings) : FlatShare(resistance);

    public static double Mitigate(double rawDamage, DamageType type, DamageResistanceProfile? profile, DamageMitigationSettings? settings = null) =>
        Mitigate(rawDamage, type, profile, settings, armorPenetration: 0.0);

    public static double Mitigate(double rawDamage, DamageType type, DamageResistanceProfile? profile, DamageMitigationSettings? settings, double armorPenetration)
    {
        if (!double.IsFinite(rawDamage) || rawDamage <= 0) return 0;
        var mitigated = rawDamage * Multiplier(type, rawDamage, profile?.ResistanceOf(type) ?? 0, settings, armorPenetration);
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

    public static double MitigateChannels(IReadOnlyList<TypedDamageChannel>? channels, DamageResistanceProfile? profile, DamageMitigationSettings? settings = null) =>
        MitigateChannels(channels, profile, settings, projectileCount: 1);

    // Combines total shot damage before armor mitigation, then divides per pellet.
    public static double MitigateChannels(IReadOnlyList<TypedDamageChannel>? channels, DamageResistanceProfile? profile, DamageMitigationSettings? settings, int projectileCount)
    {
        if (channels is null) return 0;
        var count = Math.Max(1, projectileCount);
        var total = 0.0;
        foreach (var channel in channels)
        {
            if (channel is null) continue;
            var mitigated = count > 1
                ? Mitigate(channel.Amount * count, channel.Type, profile, settings) / count
                : Mitigate(channel.Amount, channel.Type, profile, settings);
            if (double.IsFinite(mitigated)) total += mitigated;
        }
        return total;
    }

    public static double ReflectedDamage(double healthDamage, bool isMelee, double targetReflectDamageAv, Func<double, double>? perkModifier = null)
    {
        if (!isMelee || !double.IsFinite(healthDamage) || healthDamage <= 0) return 0;
        var clamped = double.IsFinite(targetReflectDamageAv) ? Math.Min(targetReflectDamageAv, 100.0) : 0.0;
        var percent = clamped * 0.01;
        if (perkModifier is not null)
        {
            var adjusted = perkModifier(percent);
            if (double.IsFinite(adjusted)) percent = adjusted;
        }
        return percent > 0 ? percent * healthDamage : 0;
    }
}
}
