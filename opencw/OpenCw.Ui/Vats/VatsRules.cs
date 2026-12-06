namespace OpenCommonwealth.Services.Ui.Vats
{
public static class VatsAssumptions
{
    public const float ConservativeWeaponAccuracy = 0f;
    public const float ConservativePerception = 1f;

    public const double ShotIntervalSeconds = 0.6;

    public static int? ApCost(double weaponCost) =>
        double.IsFinite(weaponCost) && weaponCost > 0 && weaponCost <= int.MaxValue - 1 ? (int)Math.Ceiling(weaponCost) : null;
}
}

namespace OpenCommonwealth.Services.Ui.Vats
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Records;

public sealed record VatsChanceSettings(
    float PartVisibilityMax = 0.8f,
    float NonActorBodyTerm = 100f,
    float ArmConditionBase = 0.2f,
    float ArmConditionMult = 0.8f,
    float WeaponDistanceMultiplier = 1f,
    float DistanceTermMin = 0.01f,
    float ConeDistanceMaxDegrees = 20f,
    float ConeDistanceMult = 400f,
    float ConeDistanceOffset = 300f,
    float ConeDistanceBonus = 0.8f,
    float WeaponBaseMultiplier = 0.007f,
    float PerceptionMultiplier = 0.035f,
    float DistanceMultiplier = 1f,
    float BodyPartMultiplier = 0.031f,
    float WeaponPerceptionOffset = 0f,
    float DistanceOffset = 0.001f,
    float BodyPartOffset = 0f,
    float Offset = 0f)
{
    public const string FloatPath = GmstSettings.FloatPath;

    public static VatsChanceSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = new VatsChanceSettings();
        return new VatsChanceSettings(
            GmstSettings.Float(reader, "fVATSChancePartVisibilityMax", d.PartVisibilityMax),
            GmstSettings.Float(reader, "fVATSChanceNonActorBodyTerm", d.NonActorBodyTerm),
            GmstSettings.Float(reader, "fVATSChanceArmConditionBase", d.ArmConditionBase),
            GmstSettings.Float(reader, "fVATSChanceArmConditionMult", d.ArmConditionMult),
            GmstSettings.Float(reader, "fVATSChanceWeaponDistanceMultiplier", d.WeaponDistanceMultiplier),
            GmstSettings.Float(reader, "fVATSChanceDistanceTermMin", d.DistanceTermMin),
            GmstSettings.Float(reader, "fVATSChanceConeDistanceMaxDegrees", d.ConeDistanceMaxDegrees),
            GmstSettings.Float(reader, "fVATSChanceConeDistanceMult", d.ConeDistanceMult),
            GmstSettings.Float(reader, "fVATSChanceConeDistanceOffset", d.ConeDistanceOffset),
            GmstSettings.Float(reader, "fVATSChanceConeDistanceBonus", d.ConeDistanceBonus),
            GmstSettings.Float(reader, "fVATSChanceWeaponBaseMultiplier", d.WeaponBaseMultiplier),
            GmstSettings.Float(reader, "fVATSChancePerceptionMultiplier", d.PerceptionMultiplier),
            GmstSettings.Float(reader, "fVATSChanceDistanceMultiplier", d.DistanceMultiplier),
            GmstSettings.Float(reader, "fVATSChanceBodyPartMultiplier", d.BodyPartMultiplier),
            GmstSettings.Float(reader, "fVATSChanceWeaponPerceptionOffset", d.WeaponPerceptionOffset),
            GmstSettings.Float(reader, "fVATSChanceDistanceOffset", d.DistanceOffset),
            GmstSettings.Float(reader, "fVATSChanceBodyPartOffset", d.BodyPartOffset),
            GmstSettings.Float(reader, "fVATSChanceOffset", d.Offset));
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

    public const float ArmPenaltyPerCrippledArm = 0.5f;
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
public sealed record VatsShotModifiers(
    double PartMultiplier = 1.0,
    bool IsCritical = false,
    double CriticalMultiplier = 2.0,
    double BonusCriticalDamage = 0.0,
    bool IsSneakAttack = false,
    double SneakMultiplier = 2.0,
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

    private static double PositiveOrOne(double value) => double.IsFinite(value) && value > 0.0 ? value : 1.0;

    private static double Saturate(double value)
    {
        if (double.IsNaN(value) || value <= 0.0)
            return 0.0;
        return double.IsPositiveInfinity(value) ? double.MaxValue : value;
    }
}
}
