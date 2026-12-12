namespace OpenCommonwealth.Simulation.Services
{
    using global::System;
    using global::System.Globalization;
    using global::OpenCommonwealth.Services.Ui.Records;

public sealed record CriticalHitSettings(
    double MeterMax,
    double FillBase,
    double FillLuckMultiplier,
    double CritDamageMultiplier,
    double VatsDamageMultiplier,
    double PlayerDamageMultiplier,
    int MaxBanked)
{
    public bool IsValid =>
        double.IsFinite(MeterMax) && MeterMax > 0
        && double.IsFinite(FillBase) && FillBase >= 0
        && double.IsFinite(FillLuckMultiplier) && FillLuckMultiplier >= 0
        && double.IsFinite(CritDamageMultiplier) && CritDamageMultiplier >= 1
        && double.IsFinite(VatsDamageMultiplier) && VatsDamageMultiplier >= 0
        && double.IsFinite(PlayerDamageMultiplier) && PlayerDamageMultiplier >= 0
        && MaxBanked >= 1;

    public static CriticalHitSettings Read(IRecordReader reader) =>
        CriticalHitService.Read(reader);

    public static CriticalHitSettings Read(IRecordSource source) =>
        CriticalHitService.Read(new RadicleRecordReader(source));
}

public sealed record WeaponCriticalFacts(double DamageMultiplier, double ChargeMultiplier)
{
    public static readonly WeaponCriticalFacts None = new(1.0, 1.0);

    public bool IsValid =>
        double.IsFinite(DamageMultiplier) && DamageMultiplier > 0
        && double.IsFinite(ChargeMultiplier) && ChargeMultiplier > 0;
}

public static class CriticalHitService
{
    public const string MeterMaxSetting = "fVATSCritMeterMax";
    public const string FillBaseSetting = "fVATSCritMeterFillBase";
    public const string FillLuckSetting = "fVATSCritMeterFillLuckMult";
    public const string CritDamageSetting = "fVATSCritDamageMult";
    public const string VatsDamageSetting = "fVATSDamageMult";
    public const string PlayerDamageSetting = "fVATSPlayerDamageMult";
    public const string MaxBankedSetting = "iVATSMaxBankedCrits";
    public const string WeaponCritDamagePath = "WEAP\\CritDamageMult";
    public const string WeaponCritChargePath = "WEAP\\CritChargeBonus";

    private static readonly CriticalHitSettings Invalid = new(double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, 0);

    public static CriticalHitSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try
        {
            var settings = new CriticalHitSettings(
                Reading(reader, MeterMaxSetting),
                Reading(reader, FillBaseSetting),
                Reading(reader, FillLuckSetting),
                Reading(reader, CritDamageSetting),
                Reading(reader, VatsDamageSetting),
                Reading(reader, PlayerDamageSetting),
                GmstSettings.Int(reader, MaxBankedSetting) ?? 0);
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
        var facts = new WeaponCriticalFacts(
            double.IsFinite(damage) && damage > 0 ? damage : 1.0,
            double.IsFinite(charge) && charge > 0 ? charge : 1.0);
        return facts.IsValid ? facts : WeaponCriticalFacts.None;
    }

    public static double FillFraction(CriticalHitSettings settings, double luck, WeaponCriticalFacts weapon)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(weapon);
        if (!settings.IsValid || !weapon.IsValid || !double.IsFinite(luck) || luck < 0)
            return 0;
        var fill = (settings.FillBase + settings.FillLuckMultiplier * luck) * weapon.ChargeMultiplier;
        if (!double.IsFinite(fill) || fill <= 0)
            return 0;
        var fraction = fill / settings.MeterMax;
        return double.IsFinite(fraction) && fraction > 0 ? fraction : 0;
    }

    public static double ChargeForHit(CriticalHitSettings settings, double luck, WeaponCriticalFacts weapon, double damageDealt)
    {
        if (!double.IsFinite(damageDealt) || damageDealt <= 0)
            return 0;
        var charge = damageDealt * FillFraction(settings, luck, weapon) * settings.MeterMax;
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

    public static double VatsDamageScale(CriticalHitSettings settings, bool attackerIsPlayer)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.IsValid)
            return 1.0;
        var scale = attackerIsPlayer ? settings.PlayerDamageMultiplier : settings.VatsDamageMultiplier;
        return double.IsFinite(scale) && scale >= 0 ? scale : 1.0;
    }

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
