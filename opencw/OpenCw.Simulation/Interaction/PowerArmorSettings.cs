namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;
public sealed record PowerArmorJetpackSettings
{
    public bool Enabled { get; init; }
    public double ThrustInitial { get; init; }
    public double ThrustSustained { get; init; }
    public double TimeToSustained { get; init; }
    public double DrainInitial { get; init; }
    public double DrainSustained { get; init; }
    public double MinFuelRequired { get; init; }
    public bool InitialOnlyOnTakeoff { get; init; }
}

public sealed record PowerArmorStompSettings(
    bool Enabled = true,
    double MinFallSpeed = 6.5,
    double Radius = 3,
    double DamagePerSpeed = 5,
    double FallHeightMinUnits = 0,
    double FallHeightMult = 0,
    double FallHeightExponent = 0);

public sealed record PowerArmorLimbRule(double DamageFactor, double DamageBase, double ArmorFactor, double ArmorBase,
    double Exponent, double MinReduction, double MaxReduction, double CriticalPercent = 0)
{
    public double CriticalFraction => CriticalPercent > 1 ? CriticalPercent / 100 : CriticalPercent;

    public double PieceDamage(double hit, double resistance)
    {
        if (!(hit > 0) || !double.IsFinite(hit)) return 0;
        if (resistance == 0) return hit;
        var divisor = ArmorFactor * resistance + ArmorBase;
        var reduction = 1 - Math.Pow((DamageFactor * hit + DamageBase) / (divisor == 0 ? 1 : divisor), Exponent);
        var damage = (1 - Math.Max(MinReduction, Math.Min(MaxReduction, reduction))) * hit;
        return double.IsFinite(damage) && damage > 0 ? damage : 0;
    }

    public static PowerArmorLimbRule? Read(IRecordReader reader)
    {
        double? Value(string name) => GmstSettings.FloatOrNull(reader, name) is { } value ? Math.Round((double)value, 6) : null;
        if (Value("fPowerArmorLimbDamageFactor") is not { } damageFactor || Value("fPowerArmorLimbDamageBase") is not { } damageBase
            || Value("fPowerArmorLimbArmorFactor") is not { } armorFactor || Value("fPowerArmorLimbArmorBase") is not { } armorBase
            || Value("fPowerArmorLimbArmorDmgReductionExp") is not { } exponent
            || Value("fPowerArmorLimbMinDamageReduction") is not { } min || Value("fPowerArmorLimbMaxDamageReduction") is not { } max)
        {
            global::System.Diagnostics.Trace.TraceWarning("[PowerArmor] an fPowerArmorLimb* game setting is missing; hits do not wear pieces.");
            return null;
        }
        return new(damageFactor, damageBase, armorFactor, armorBase, exponent, min, max, Value("fPowerArmorCriticalDamagePercent") ?? 0);
    }
}

public sealed record PowerArmorSettings
{
    public static readonly PowerArmorSettings Default = new();

    public double PartDamageMultiplier { get; init; } = 1;

    public bool PowerLossWalkOnly { get; init; } = true;

    public PowerArmorJetpackSettings Jetpack { get; init; } = new();

    public PowerArmorStompSettings Stomp { get; init; } = new();

    public PowerArmorLimbRule? Limb { get; init; }

    public const string FallVelocityMinSetting = "fJumpFallVelocityMin";

    public const string FallHeightMinSetting = "fJumpFallHeightMin";

    public const string FallHeightMultSetting = "fJumpFallHeightMult";

    public const string FallHeightExponentSetting = "fJumpFallHeightExponent";

    public const string PartDamageMultiplierSetting = "fPowerArmorPCArmorDamageMultiplier";

    public const string JetpackThrustInitialSetting = "fJetpackThrustInitial";

    public const string JetpackThrustSustainedSetting = "fJetpackThrustSustained";

    public const string JetpackTimeToSustainedSetting = "fJetpackTimeToSustained";

    public const string JetpackDrainInitialSetting = "fJetpackDrainInital";

    public const string JetpackDrainSustainedSetting = "fJetpackDrainSustained";

    public const string JetpackMinFuelRequiredSetting = "fJetpackMinFuelRequired";

    public const string JetpackInitialThrustOnlyOnTakeoffSetting = "bJetpackInitialThrustOnlyOnTakeoff";

    private const string GmstBooleanPath = "GMST\\BooleanValue";

    private const int GmstPrecisionDigits = 6;

    private static double RoundGmst(double? value, double fallback = 0) =>
        value is { } number ? Math.Round(number, GmstPrecisionDigits) : fallback;

    public static PowerArmorSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var s = new PowerArmorStompSettings();
        var missing = new global::System.Collections.Generic.List<string>();
        double? Lookup(string name)
        {
            var value = GmstSettings.FloatOrNull(reader, name);
            if (value is null) missing.Add(name);
            return value;
        }
        double? LookupBoolOrIntOrFloat(string name)
        {
            double? value = ReadBoolGmst(reader, name)
                ?? (GmstSettings.Int(reader, name) is { } intVal ? intVal : GmstSettings.FloatOrNull(reader, name));
            if (value is null) missing.Add(name);
            return value;
        }
        double ValueOr(string name, double fallback)
        {
            if (Lookup(name) is { } value) return RoundGmst(value);
            global::System.Diagnostics.Trace.TraceWarning($"[PowerArmor] GMST '{name}' absent or unparsable; using fallback {fallback}.");
            return RoundGmst(fallback);
        }
        var stomp = ReadStomp(Lookup, out var hasFallSettings);

        var jetpack = ReadJetpack(Lookup, LookupBoolOrIntOrFloat, out var hasJetpackSettings);

        var partDamageMultiplier = ValueOr(PartDamageMultiplierSetting, 1);
        if (missing.Count > 0)
            global::System.Diagnostics.Trace.TraceWarning($"[PowerArmor] GMST rows absent or unparsable: {string.Join(", ", missing)}. Verified fall GMSTs {FallVelocityMinSetting}, {FallHeightMinSetting}, {FallHeightMultSetting}, {FallHeightExponentSetting} drive stomp when present with radius {(hasFallSettings ? s.Radius : 0)}; unverified jetpack GMSTs {JetpackThrustInitialSetting}, {JetpackThrustSustainedSetting}, {JetpackTimeToSustainedSetting}, {JetpackDrainInitialSetting}, {JetpackDrainSustainedSetting}, {JetpackMinFuelRequiredSetting}, {JetpackInitialThrustOnlyOnTakeoffSetting} fall back to {(hasJetpackSettings ? "zero thrust/drain values" : "jetpack disabled with zero defaults")}; stomp defaults (speed {s.MinFallSpeed}, damagePerSpeed {s.DamagePerSpeed}) only when fall GMSTs are absent.");
        return new()
        {
            PartDamageMultiplier = partDamageMultiplier,
            Jetpack = jetpack,
            Stomp = stomp,
            Limb = PowerArmorLimbRule.Read(reader),
        };
    }

    private static double? ReadBoolGmst(IRecordReader reader, string name)
    {
        if (reader.FindEditorId(name, GmstSettings.Signature) is not { } id) return null;
        var raw = reader.Scalar(id, GmstBooleanPath);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (bool.TryParse(raw, out var flag)) return flag ? 1 : 0;
        if (int.TryParse(raw, global::System.Globalization.NumberStyles.Integer, global::System.Globalization.CultureInfo.InvariantCulture, out var intFlag))
            return intFlag;
        return null;
    }

    private static PowerArmorStompSettings ReadStomp(Func<string, double?> lookup, out bool hasFallSettings)
    {
        var s = new PowerArmorStompSettings();
        var fallVelocityMinUnits = lookup(FallVelocityMinSetting);
        var fallHeightMult = lookup(FallHeightMultSetting);
        var fallHeightMinUnits = lookup(FallHeightMinSetting);
        var fallHeightExponent = lookup(FallHeightExponentSetting);
        hasFallSettings = fallVelocityMinUnits is not null || fallHeightMult is not null;
        return s with
        {
            MinFallSpeed = hasFallSettings && fallVelocityMinUnits is { } velocity
                ? RoundGmst(velocity / WorldScale.UnitsPerMeter)
                : s.MinFallSpeed,
            Radius = hasFallSettings ? s.Radius : 0,
            DamagePerSpeed = hasFallSettings ? RoundGmst(fallHeightMult, s.DamagePerSpeed) : s.DamagePerSpeed,
            FallHeightMinUnits = hasFallSettings ? RoundGmst(fallHeightMinUnits, s.FallHeightMinUnits) : s.FallHeightMinUnits,
            FallHeightMult = hasFallSettings ? RoundGmst(fallHeightMult, s.FallHeightMult) : s.FallHeightMult,
            FallHeightExponent = hasFallSettings ? RoundGmst(fallHeightExponent, s.FallHeightExponent) : s.FallHeightExponent,
        };
    }

    private static PowerArmorJetpackSettings ReadJetpack(Func<string, double?> lookup, Func<string, double?> lookupBool, out bool hasJetpackSettings)
    {
        var jetpackThrustInitial = lookup(JetpackThrustInitialSetting);
        hasJetpackSettings = jetpackThrustInitial is not null;
        return new PowerArmorJetpackSettings
        {
            Enabled = hasJetpackSettings,
            ThrustInitial = RoundGmst(jetpackThrustInitial),
            ThrustSustained = RoundGmst(lookup(JetpackThrustSustainedSetting)),
            TimeToSustained = RoundGmst(lookup(JetpackTimeToSustainedSetting)),
            DrainInitial = RoundGmst(lookup(JetpackDrainInitialSetting)),
            DrainSustained = RoundGmst(lookup(JetpackDrainSustainedSetting)),
            MinFuelRequired = RoundGmst(lookup(JetpackMinFuelRequiredSetting)),
            InitialOnlyOnTakeoff = RoundGmst(lookupBool(JetpackInitialThrustOnlyOnTakeoffSetting)) != 0,
        };
    }
}
}
