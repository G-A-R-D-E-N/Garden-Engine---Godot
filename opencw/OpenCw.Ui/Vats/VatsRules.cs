namespace OpenCommonwealth.Services.Ui.Vats
{
public static class VatsAssumptions
{
    public const float ConservativeWeaponAccuracy = 0f;
    public const float ConservativePerception = 1f;

    public static int? ApCost(double weaponCost) =>
        double.IsFinite(weaponCost) && weaponCost > 0 && weaponCost <= int.MaxValue - 1 ? (int)Math.Ceiling(weaponCost) : null;
}
}

namespace OpenCommonwealth.Services.Ui.Vats
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Records;

internal static class VatsRuleFallbacks
{
    internal const float WeaponBaseTerm = 0.007f;
    internal const float PerceptionTerm = 0.035f;
    internal const float BodyPartTerm = 0.031f;
    internal const float BipedalArmCount = 2f;
    internal const double CriticalScale = 2.0;
    internal const double SneakScale = 2.0;
}

public sealed record VatsSneakSettings
{
    public const string AttackMultiplierSetting = "fDamageSneakAttackMult";
    public const string AttackBonusMultiplierSetting = "fCombatSneakAttackBonusMult";
    public const string DamageBonusSneakingMultiplierSetting = "fCombatDamageBonusSneakingMult";
    public const string GunMultiplierSetting = "fCombatSneakGunMult";
    public const string MeleeApMultiplierSetting = "fActionPointsVATSMeleeMult";

    public double AttackMultiplier { get; init; } = VatsRuleFallbacks.SneakScale;

    public double AttackBonusMultiplier { get; init; }

    public double DamageBonusSneakingMultiplier { get; init; } = 1.0;

    public double GunMultiplier { get; init; } = VatsRuleFallbacks.SneakScale;

    public double MeleeApMultiplier { get; init; } = 1.0;

    public bool MeleeApMultiplierRead { get; init; }

    public static VatsSneakSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var fallback = new VatsSneakSettings();
        var meleeAp = GmstSettings.FloatOrNull(reader, MeleeApMultiplierSetting);
        return new VatsSneakSettings
        {
            AttackMultiplier = GmstSettings.Float(reader, AttackMultiplierSetting, (float)fallback.AttackMultiplier),
            AttackBonusMultiplier = GmstSettings.Float(reader, AttackBonusMultiplierSetting, (float)fallback.AttackBonusMultiplier),
            DamageBonusSneakingMultiplier = GmstSettings.Float(reader, DamageBonusSneakingMultiplierSetting, (float)fallback.DamageBonusSneakingMultiplier),
            GunMultiplier = GmstSettings.Float(reader, GunMultiplierSetting, (float)fallback.GunMultiplier),
            MeleeApMultiplier = meleeAp ?? (float)fallback.MeleeApMultiplier,
            MeleeApMultiplierRead = meleeAp is not null,
        };
    }

    public double SneakMultiplier(bool gun)
    {
        var value = gun ? GunMultiplier : AttackMultiplier;
        return double.IsFinite(value) && value > 0 ? value : VatsRuleFallbacks.SneakScale;
    }

    public double SneakBonusMultiplier =>
        double.IsFinite(AttackBonusMultiplier) && AttackBonusMultiplier > 0 ? AttackBonusMultiplier : 0;

    public double? MeleeApCost(double weaponApCost) =>
        MeleeApMultiplierRead && double.IsFinite(MeleeApMultiplier) && MeleeApMultiplier > 0
            && double.IsFinite(weaponApCost) && weaponApCost > 0
            ? weaponApCost * MeleeApMultiplier
            : null;

    public VatsDamageBreakdown Damage(double baseDamage, VatsBodyPart? part, bool gun, VatsShotModifiers? modifiers = null) =>
        VatsDamageCalculator.Compute(
            baseDamage,
            part,
            (modifiers ?? new VatsShotModifiers()) with { IsSneakAttack = true, SneakMultiplier = SneakMultiplier(gun) });
}

public sealed record VatsChanceSettings
{
    public const string FloatPath = GmstSettings.FloatPath;

    public float PartVisibilityMax { get; init; } = 0.8f;
    public float NonActorBodyTerm { get; init; } = 100f;
    public float ArmConditionBase { get; init; } = 0.2f;
    public float ArmConditionMult { get; init; } = 0.8f;
    public float WeaponDistanceMultiplier { get; init; } = 1f;
    public float DistanceTermMin { get; init; } = 0.01f;
    public float ConeDistanceMaxDegrees { get; init; } = 20f;
    public float ConeDistanceMult { get; init; } = 400f;
    public float ConeDistanceOffset { get; init; } = 300f;
    public float ConeDistanceBonus { get; init; } = 0.8f;
    public float WeaponBaseMultiplier { get; init; } = VatsRuleFallbacks.WeaponBaseTerm;
    public float PerceptionMultiplier { get; init; } = VatsRuleFallbacks.PerceptionTerm;
    public float DistanceMultiplier { get; init; } = 1f;
    public float BodyPartMultiplier { get; init; } = VatsRuleFallbacks.BodyPartTerm;
    public float WeaponPerceptionOffset { get; init; } = 0f;
    public float DistanceOffset { get; init; } = 0.001f;
    public float BodyPartOffset { get; init; } = 0f;
    public float Offset { get; init; } = 0f;

    public static VatsChanceSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = new VatsChanceSettings();
        return new VatsChanceSettings
        {
            PartVisibilityMax = GmstSettings.Float(reader, "fVATSChancePartVisibilityMax", d.PartVisibilityMax),
            NonActorBodyTerm = GmstSettings.Float(reader, "fVATSChanceNonActorBodyTerm", d.NonActorBodyTerm),
            ArmConditionBase = GmstSettings.Float(reader, "fVATSChanceArmConditionBase", d.ArmConditionBase),
            ArmConditionMult = GmstSettings.Float(reader, "fVATSChanceArmConditionMult", d.ArmConditionMult),
            WeaponDistanceMultiplier = GmstSettings.Float(reader, "fVATSChanceWeaponDistanceMultiplier", d.WeaponDistanceMultiplier),
            DistanceTermMin = GmstSettings.Float(reader, "fVATSChanceDistanceTermMin", d.DistanceTermMin),
            ConeDistanceMaxDegrees = GmstSettings.Float(reader, "fVATSChanceConeDistanceMaxDegrees", d.ConeDistanceMaxDegrees),
            ConeDistanceMult = GmstSettings.Float(reader, "fVATSChanceConeDistanceMult", d.ConeDistanceMult),
            ConeDistanceOffset = GmstSettings.Float(reader, "fVATSChanceConeDistanceOffset", d.ConeDistanceOffset),
            ConeDistanceBonus = GmstSettings.Float(reader, "fVATSChanceConeDistanceBonus", d.ConeDistanceBonus),
            WeaponBaseMultiplier = GmstSettings.Float(reader, "fVATSChanceWeaponBaseMultiplier", d.WeaponBaseMultiplier),
            PerceptionMultiplier = GmstSettings.Float(reader, "fVATSChancePerceptionMultiplier", d.PerceptionMultiplier),
            DistanceMultiplier = GmstSettings.Float(reader, "fVATSChanceDistanceMultiplier", d.DistanceMultiplier),
            BodyPartMultiplier = GmstSettings.Float(reader, "fVATSChanceBodyPartMultiplier", d.BodyPartMultiplier),
            WeaponPerceptionOffset = GmstSettings.Float(reader, "fVATSChanceWeaponPerceptionOffset", d.WeaponPerceptionOffset),
            DistanceOffset = GmstSettings.Float(reader, "fVATSChanceDistanceOffset", d.DistanceOffset),
            BodyPartOffset = GmstSettings.Float(reader, "fVATSChanceBodyPartOffset", d.BodyPartOffset),
            Offset = GmstSettings.Float(reader, "fVATSChanceOffset", d.Offset),
        };
    }
}

public readonly record struct VatsChanceInput(
    float Distance,
    int WeaponType,
    float WeaponMaxRange,
    float? AimModelMaxConeDegrees,
    float WeaponAccuracy,
    float Perception,
    int CrippledArmCount,
    float PartVisibility,
    byte? PartToHitChance);

public static class VatsChance
{
    public const int FirstRangedWeaponType = 7;

    public const float ArmPenaltyPerCrippledArm = 1f / VatsRuleFallbacks.BipedalArmCount;
    public const float MinimumChance = 0.01f;

    public static float? Fraction(VatsChanceSettings s, in VatsChanceInput i)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (i.WeaponType < FirstRangedWeaponType)
            return null;
        var visibility = s.PartVisibilityMax > 0f ? i.PartVisibility / s.PartVisibilityMax : 1f;
        visibility = Math.Min(Math.Max(visibility, 0f), 1f);
        var distance = float.IsPositiveInfinity(i.Distance) ? 0f : i.Distance;
        var body = i.PartToHitChance is { } toHit ? toHit : s.NonActorBodyTerm;
        var arm = Math.Max(1f - i.CrippledArmCount * ArmPenaltyPerCrippledArm, 0f) * s.ArmConditionMult + s.ArmConditionBase;
        var term = DistanceTerm(s, distance, i.WeaponMaxRange);
        if (i.AimModelMaxConeDegrees is { } cone)
            term += ConeBonus(s, distance, cone);
        var weapon = s.PerceptionMultiplier * i.Perception + s.WeaponBaseMultiplier * i.WeaponAccuracy + s.WeaponPerceptionOffset;
        var chance = weapon * (arm * visibility) * (s.BodyPartMultiplier * body + s.BodyPartOffset) * (s.DistanceMultiplier * term + s.DistanceOffset) + s.Offset;
        if (!(chance >= MinimumChance))
            return 0f;
        return chance > 1f ? 1f : chance;
    }

    public static int Percent(float fraction) => (int)MathF.Round(fraction * 100f, MidpointRounding.AwayFromZero);

    public static float? FractionWithPerk(VatsChanceSettings s, in VatsChanceInput i, double perkFactor)
    {
        if (Fraction(s, i) is not { } fraction) return null;
        var adjusted = fraction * (float.IsFinite((float)perkFactor) && perkFactor >= 0 ? perkFactor : 1.0);
        return (float)Math.Clamp(adjusted, 0.0, 1.0);
    }

    private static float DistanceTerm(VatsChanceSettings s, float distance, float maxRange)
    {
        if (!(maxRange > 0f) || !(s.WeaponDistanceMultiplier > 0f))
            return 1f;
        var t = 1f - distance / (s.WeaponDistanceMultiplier * maxRange);
        return t > 1f ? 1f : Math.Max(t, s.DistanceTermMin);
    }

    private static float ConeBonus(VatsChanceSettings s, float distance, float maxConeDegrees)
    {
        var cone = Math.Min(Math.Max(maxConeDegrees / s.ConeDistanceMaxDegrees, 0f), 1f);
        var range = (1f - cone) * s.ConeDistanceMult + s.ConeDistanceOffset;
        if (!(range > 0f))
            return 0f;
        return Math.Min(Math.Max(1f - distance / range, 0f), 1f) * s.ConeDistanceBonus;
    }
}
}

namespace OpenCommonwealth.Services.Ui.Vats
{
using global::System;
using global::OpenCommonwealth.Simulation.Services;

public sealed record VatsShotModifiers(
    double PartMultiplier = 1.0,
    bool IsCritical = false,
    double CriticalMultiplier = VatsRuleFallbacks.CriticalScale,
    double BonusCriticalDamage = 0.0,
    bool IsSneakAttack = false,
    double SneakMultiplier = VatsRuleFallbacks.SneakScale,
    double BonusMultiplier = 1.0);

public readonly record struct VatsDamageBreakdown(
    double BaseDamage,
    double PartDamage,
    double CriticalBonusDamage,
    double FinalDamage);

public static class VatsDamageCalculator
{
    private static readonly VatsShotModifiers DefaultModifiers = new();

    public static double EffectivePartMultiplier(float damageMult) =>
        float.IsFinite(damageMult) && damageMult > 0f ? damageMult : 1.0;

    public static VatsDamageBreakdown Compute(double baseDamage, VatsBodyPart? part, VatsShotModifiers? modifiers = null)
    {
        var sanitizedBase = double.IsFinite(baseDamage) && baseDamage > 0.0 ? baseDamage : 0.0;
        var mods = modifiers ?? DefaultModifiers;
        var partMultiplier = part is { } bodyPart ? EffectivePartMultiplier(bodyPart.DamageMult) : 1.0;
        partMultiplier *= PositiveOrOne(mods.PartMultiplier);
        var damage = sanitizedBase * partMultiplier;
        if (mods.IsSneakAttack && double.IsFinite(mods.SneakMultiplier) && mods.SneakMultiplier > 0.0)
            damage *= mods.SneakMultiplier;
        if (double.IsFinite(mods.BonusMultiplier) && mods.BonusMultiplier >= 0.0)
            damage *= mods.BonusMultiplier;
        var partDamage = Saturate(damage);
        var criticalBonus = 0.0;
        if (mods.IsCritical && partDamage > 0.0)
        {
            var criticalMultiplier = double.IsFinite(mods.CriticalMultiplier) && mods.CriticalMultiplier >= 1.0
                ? mods.CriticalMultiplier
                : 2.0;
            var bonusCritical = double.IsFinite(mods.BonusCriticalDamage) && mods.BonusCriticalDamage > 0.0
                ? mods.BonusCriticalDamage
                : 0.0;
            criticalBonus = Saturate(partDamage * (criticalMultiplier - 1.0) + bonusCritical);
        }
        var finalDamage = Saturate(partDamage + criticalBonus);
        return new VatsDamageBreakdown(sanitizedBase, partDamage, criticalBonus, finalDamage);
    }

    public static VatsDamageBreakdown Compute(double baseDamage, VatsBodyPart? part, CriticalHitSettings settings, WeaponCriticalFacts weapon, VatsShotModifiers? modifiers = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(weapon);
        var mods = modifiers ?? new VatsShotModifiers();
        if (!settings.IsValid || !weapon.IsValid)
            return Compute(baseDamage, part, mods with { IsCritical = false, BonusMultiplier = 1.0 });
        var sourced = mods with
        {
            CriticalMultiplier = CriticalHitService.CritDamageMultiplier(settings, weapon),
            BonusMultiplier = (double.IsFinite(mods.BonusMultiplier) && mods.BonusMultiplier >= 0.0 ? mods.BonusMultiplier : 1.0)
                * CriticalHitService.VatsDamageScale(settings, attackerIsPlayer: true),
        };
        return Compute(baseDamage, part, sourced);
    }

    private static double PositiveOrOne(double value) => double.IsFinite(value) && value > 0.0 ? value : 1.0;

    private static double Saturate(double value)
    {
        if (double.IsNaN(value) || value <= 0.0)
            return 0.0;
        return double.IsPositiveInfinity(value) ? double.MaxValue : value;
    }
}
}
