namespace OpenCommonwealth.Simulation.Services
{
    using global::System;
    using global::System.Globalization;
    using global::OpenCommonwealth.Services.Combat;
    using global::OpenCommonwealth.Services.Ui.Records;
    using global::OpenCommonwealth.Services.Ui.Vats;

public sealed record CriticalHitSettings(
    double MeterMax,
    double ChargeBase,
    double ChargeLuckMultiplier,
    double ChargeBonusMultiplier,
    double CritDamageMultiplier,
    int MaxBanked)
{
    public bool IsValid =>
        double.IsFinite(MeterMax) && MeterMax > 0
        && double.IsFinite(ChargeBase) && ChargeBase >= 0
        && double.IsFinite(ChargeLuckMultiplier) && ChargeLuckMultiplier >= 0
        && double.IsFinite(ChargeBonusMultiplier) && ChargeBonusMultiplier >= 0
        && double.IsFinite(CritDamageMultiplier) && CritDamageMultiplier >= 1
        && MaxBanked >= 1;
}

public sealed record WeaponCriticalFacts(double DamageMultiplier, double ChargeBonus, string? CritEffectKey = null, bool CritEffectOnDeath = false)
{
    public static readonly WeaponCriticalFacts None = new(1.0, 0.0);

    public bool IsValid =>
        double.IsFinite(DamageMultiplier) && DamageMultiplier > 0
        && double.IsFinite(ChargeBonus);

    public static WeaponCriticalFacts From(WeaponInfo weapon)
    {
        ArgumentNullException.ThrowIfNull(weapon);
        var facts = new WeaponCriticalFacts(
            double.IsFinite(weapon.CriticalDamageMult) && weapon.CriticalDamageMult > 0 ? weapon.CriticalDamageMult : 1.0,
            double.IsFinite(weapon.CriticalChargeBonus) ? weapon.CriticalChargeBonus : 0.0,
            weapon.CritEffectKey,
            weapon.CritEffectOnDeath);
        return facts.IsValid ? facts : None;
    }
}

public static class CriticalHitService
{
    public const string MeterMaxSetting = "fVATSCriticalChargeLimit";
    public const string ChargeBaseSetting = "fVATSCriticalChargeBase";
    public const string ChargeLuckSetting = "fVATSCriticalChargeMult";
    public const string ChargeBonusSetting = "fVATSCriticalChargeBonusMult";
    public const string WeaponCritDamagePath = "WEAP\\CritDamageMult";
    public const string WeaponCritChargePath = "WEAP\\CritChargeBonus";
    public const string WeaponCritEffectPath = "WEAP\\CritEffect";

    private static readonly CriticalHitSettings Invalid = new(double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, 0);

    public static double EffectiveLuck(double baseLuck, double buff)
    {
        var luck = baseLuck + buff;
        return Math.Max(0.0, double.IsFinite(luck) ? luck : 0.0);
    }

    public static CriticalHitSettings Read(IRecordReader reader, Func<string, double?> engineDefault)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(engineDefault);
        try
        {
            var settings = new CriticalHitSettings(
                Setting(reader, engineDefault, MeterMaxSetting),
                Setting(reader, engineDefault, ChargeBaseSetting),
                Setting(reader, engineDefault, ChargeLuckSetting),
                Setting(reader, engineDefault, ChargeBonusSetting),
                1.0,
                VatsCritMeter.DefaultMaxBanked);
            return settings.IsValid ? settings : Invalid;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Invalid;
        }
    }

    public static WeaponCriticalFacts WeaponOf(IRecordReader reader, string weaponKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(weaponKey) || reader.Signature(weaponKey) != "WEAP")
            return WeaponCriticalFacts.None;
        var damage = Reading(reader, weaponKey, WeaponCritDamagePath);
        var charge = Reading(reader, weaponKey, WeaponCritChargePath);
        var effect = RecordRows.Link(reader, weaponKey, WeaponCritEffectPath);
        var facts = new WeaponCriticalFacts(
            double.IsFinite(damage) && damage > 0 ? damage : 1.0,
            double.IsFinite(charge) ? charge : 0.0,
            effect);
        return facts.IsValid ? facts : WeaponCriticalFacts.None;
    }

    public static bool ShouldApplyCriticalEffect(bool isCritical, bool targetKilled, WeaponCriticalFacts weapon) =>
        isCritical && !string.IsNullOrWhiteSpace(weapon.CritEffectKey) && (!weapon.CritEffectOnDeath || targetKilled);

    public static double ChargeForHit(CriticalHitSettings settings, double luck, WeaponCriticalFacts weapon, double damageDealt)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(weapon);
        if (!settings.IsValid || !weapon.IsValid || !double.IsFinite(luck) || luck < 0 || !double.IsFinite(damageDealt) || damageDealt <= 0)
            return 0;
        var charge = settings.ChargeBase + settings.ChargeLuckMultiplier * luck + settings.ChargeBonusMultiplier * weapon.ChargeBonus;
        return double.IsFinite(charge) && charge > 0 ? charge : 0;
    }

    public static double CritDamageMultiplier(CriticalHitSettings settings, WeaponCriticalFacts weapon)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(weapon);
        if (!settings.IsValid || !weapon.IsValid)
            return 1.0;
        var combined = settings.CritDamageMultiplier * weapon.DamageMultiplier;
        return double.IsFinite(combined) && combined >= 1.0 ? combined : 1.0;
    }

    public static double CritBonusDamage(CriticalHitSettings settings, WeaponCriticalFacts weapon, double partDamage)
    {
        if (!double.IsFinite(partDamage) || partDamage <= 0)
            return 0;
        var bonus = partDamage * (CritDamageMultiplier(settings, weapon) - 1.0);
        return double.IsFinite(bonus) && bonus > 0 ? bonus : 0;
    }

    private static double Setting(IRecordReader reader, Func<string, double?> engineDefault, string editorId) =>
        Reading(reader, editorId) is var value && double.IsFinite(value) ? value : engineDefault(editorId) ?? double.NaN;

    private static double Reading(IRecordReader reader, string editorId)
    {
        var id = reader.FindEditorId(editorId, GmstSettings.Signature);
        return id is not null && double.TryParse(reader.Scalar(id, GmstSettings.FloatPath), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : double.NaN;
    }

    private static double Reading(IRecordReader reader, string id, string path) =>
        double.TryParse(reader.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : double.NaN;
}
}
