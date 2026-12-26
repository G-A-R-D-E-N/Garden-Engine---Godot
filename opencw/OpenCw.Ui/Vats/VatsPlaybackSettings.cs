namespace OpenCommonwealth.Services.Ui.Vats
{
    using global::System;
    using global::OpenCommonwealth.Services.Ui.Records;
    using global::OpenCommonwealth.Services.Ui.Trade;

public sealed class VatsPlaybackSettings
{
    public const string MenuTimeScaleSetting = "fVATSTimeMultTargetSelect";
    public const string PlaybackTimeScaleSetting = "fVATSPlaybackTimeScale";
    public const string TargetUpdateSetting = "fVATSTargetUpdateSec";
    public const string ShotBurstTimeSetting = "fVATSShotBurstTime";
    public const string MaxEngageDistanceSetting = "fVATSMaxEngageDistance";
    public const string CriticalChargeBaseSetting = "fVATSCriticalChargeBase";
    public const string CriticalChargeMultSetting = "fVATSCriticalChargeMult";

    public VatsPlaybackSettings(double menuTimeScale, double playbackTimeScale, double targetUpdateSeconds, double shotBurstSeconds, double maxEngageDistance, double criticalChargeBase, double criticalChargeMult, double criticalDamageMultiplier, double bonusCriticalDamage, int maxBankedCrits)
    {
        MenuTimeScale = SanitiseTimeScale(menuTimeScale);
        PlaybackTimeScale = SanitiseTimeScale(playbackTimeScale);
        TargetUpdateSeconds = SanitiseNonNegative(targetUpdateSeconds, 0.0);
        ShotBurstSeconds = SanitiseNonNegative(shotBurstSeconds, 0.0);
        MaxEngageDistance = SanitiseNonNegative(maxEngageDistance, 0.0);
        CriticalChargeBase = SanitiseNonNegative(criticalChargeBase, 0.0);
        CriticalChargeMult = double.IsFinite(criticalChargeMult) && criticalChargeMult > 0.0 ? criticalChargeMult : 1.0;
        CriticalDamageMultiplier = double.IsFinite(criticalDamageMultiplier) && criticalDamageMultiplier >= 1.0 ? criticalDamageMultiplier : 1.0;
        BonusCriticalDamage = SanitiseNonNegative(bonusCriticalDamage, 0.0);
        MaxBankedCrits = Math.Clamp(maxBankedCrits, 1, VatsCritMeter.AbsoluteMaxBanked);
    }

    public double MenuTimeScale { get; }
    public double PlaybackTimeScale { get; }
    public double TargetUpdateSeconds { get; }
    public double ShotBurstSeconds { get; }
    public double MaxEngageDistance { get; }
    public double CriticalChargeBase { get; }
    public double CriticalChargeMult { get; }
    public double CriticalDamageMultiplier { get; }
    public double BonusCriticalDamage { get; }
    public int MaxBankedCrits { get; }
    public double CriticalThreshold => CriticalChargeBase * CriticalChargeMult;
    public bool HasTimeScale => (MenuTimeScale > 0.0 && MenuTimeScale < 1.0) || (PlaybackTimeScale > 0.0 && PlaybackTimeScale < 1.0);
    public double ShotIntervalSeconds => ShotBurstSeconds > 0.0 ? ShotBurstSeconds : TargetUpdateSeconds;

    public static VatsPlaybackSettings Defaults => new(0.0, 0.0, 0.0, 0.0, 0.0, VatsCritMeter.DefaultThreshold, 1.0, 1.0, 0.0, VatsCritMeter.DefaultMaxBanked);

    public static VatsPlaybackSettings Read(IRecordReader reader) => ReadWithDefaults(reader, static _ => null);

    public static VatsPlaybackSettings ReadWithDefaults(IRecordReader reader, Func<string, double?> engineDefault)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(engineDefault);
        var d = Defaults;
        return new VatsPlaybackSettings(
            GmstSettings.Float(reader, MenuTimeScaleSetting, (float)(engineDefault(MenuTimeScaleSetting) ?? d.MenuTimeScale)),
            GmstSettings.Float(reader, PlaybackTimeScaleSetting, (float)d.PlaybackTimeScale),
            GmstSettings.Float(reader, TargetUpdateSetting, (float)d.TargetUpdateSeconds),
            GmstSettings.Float(reader, ShotBurstTimeSetting, (float)d.ShotBurstSeconds),
            GmstSettings.Float(reader, MaxEngageDistanceSetting, (float)d.MaxEngageDistance),
            GmstSettings.Float(reader, CriticalChargeBaseSetting, (float)d.CriticalChargeBase),
            GmstSettings.Float(reader, CriticalChargeMultSetting, (float)d.CriticalChargeMult),
            d.CriticalDamageMultiplier,
            d.BonusCriticalDamage,
            d.MaxBankedCrits);
    }

    public static VatsPlaybackSettings Read(IRecordReader reader, IBarterPerkSource? perks)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var baseSettings = Read(reader);
        return WithPerks(baseSettings, perks);
    }

    public static VatsPlaybackSettings WithPerks(VatsPlaybackSettings settings, IBarterPerkSource? perks)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (perks is null)
            return settings;
        var critMult = Scaled(perks, VatsPerkEntryPoints.ModCriticalDamageMult, settings.CriticalDamageMultiplier);
        var maxBanked = settings.MaxBankedCrits + Scaled(perks, VatsPerkEntryPoints.ModBankedCriticals, 0.0);
        return new VatsPlaybackSettings(
            settings.MenuTimeScale, settings.PlaybackTimeScale, settings.TargetUpdateSeconds, settings.ShotBurstSeconds,
            settings.MaxEngageDistance, settings.CriticalChargeBase, settings.CriticalChargeMult, critMult, settings.BonusCriticalDamage,
            (int)Math.Round(Math.Min(maxBanked, VatsCritMeter.AbsoluteMaxBanked)));
    }

    public VatsPlaybackSettings Mastered(double criticalDamageMultiplier, double bonusCriticalDamage, int maxBankedCrits, double criticalThreshold)
    {
        var threshold = SanitiseNonNegative(criticalThreshold, CriticalChargeBase);
        return new VatsPlaybackSettings(
            MenuTimeScale, PlaybackTimeScale, TargetUpdateSeconds, ShotBurstSeconds, MaxEngageDistance,
            threshold, 1.0, criticalDamageMultiplier, bonusCriticalDamage, maxBankedCrits);
    }

    private static double Scaled(IBarterPerkSource perks, byte entryPoint, double fallback)
    {
        var value = PlayerPerkValues.Apply(perks, entryPoint, fallback);
        return double.IsFinite(value) ? value : fallback;
    }

    private static double SanitiseTimeScale(double value) => double.IsFinite(value) && value > 0.0 ? Math.Min(value, 1.0) : 0.0;

    private static double SanitiseNonNegative(double value, double fallback) => double.IsFinite(value) && value >= 0.0 ? value : fallback;
}

public static class VatsPerkEntryPoints
{
    public const byte ModCriticalChance = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModCriticalChance;
    public const byte ModCriticalDamageMult = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModCriticalDamageMult;
    public const byte ModVatsAttackActionPoints = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModVatsAttackActionPoints;
    public const byte ModVatsPenetration = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModVatsPenetration;
    public const byte ModVatsActionPointRestoreChance = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModVatsActionPointRestoreChance;
    public const byte ModVatsCriticalFillChance = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModVatsCriticalFillChance;
    public const byte ModVatsConcentratedFireHitChance = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModVatsConcentratedFireHitChance;
    public const byte ModBankedCriticals = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModBankedCriticals;
    public const byte SetVatsGunFuNumTargetsForCrits = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.SetVatsGunFuNumTargetsForCrits;
    public const byte ModVatsReloadActionPoints = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModVatsReloadActionPoints;
    public const byte ModCriticalCharge = 0x77;
    public const byte ModVatsHeadHitChance = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModVatsHeadHitChance;
    public const byte ModVatsHitChance = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModVatsHitChance;
    public const byte ModWeaponAttackCone = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModWeaponAttackCone;
    public const byte ModVatsConcentratedFireDamageMult = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModVatsConcentratedFireDamageMult;
    public const byte ModVatsGunFu2ndTargetDmgMult = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModVatsGunFu2ndTargetDmgMult;
    public const byte ModVatsGunFu3rdTargetDmgMult = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModVatsGunFu3rdTargetDmgMult;
    public const byte ModVatsMeleeMaxDistance = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModVatsMeleeMaxDistance;
    public const byte ApplyVatsCriticalHitSpell = OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ApplyVatsCriticalHitSpell;
}

public sealed class VatsTimeScale
{
    private readonly Func<double> _get;
    private readonly Action<double> _set;
    private double _captured = double.NaN;
    private bool _active;

    public VatsTimeScale(Func<double> get, Action<double> set)
    {
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        _get = get;
        _set = set;
    }

    public bool IsActive => _active;

    public double Current => _get();

    public void Apply(VatsPlaybackSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var scale = Resolve(settings);
        if (scale > 0.0)
            Set(scale);
    }

    public void Set(double scale)
    {
        if (!double.IsFinite(scale) || scale <= 0.0)
            return;
        if (!_active)
        {
            _captured = _get();
            _active = true;
        }
        _set(scale);
    }

    public void Restore()
    {
        if (!_active)
            return;
        _active = false;
        var restore = double.IsFinite(_captured) && _captured > 0.0 ? _captured : 1.0;
        _captured = double.NaN;
        _set(restore);
    }

    public static double Resolve(VatsPlaybackSettings settings) => settings.MenuTimeScale > 0.0 ? settings.MenuTimeScale : settings.PlaybackTimeScale;
}
}
