namespace OpenCommonwealth.Services.Ui.Vats
{
public static class VatsAssumptions
{
    public const float ConservativeWeaponAccuracy = 0f;
    public const float ConservativePerception = 1f;

    public static int? ApCost(double weaponCost, bool godMode = false) =>
        godMode
            ? 0
            : double.IsFinite(weaponCost) && weaponCost > 0 && weaponCost <= int.MaxValue - 1 ? (int)Math.Ceiling(weaponCost) : null;
}
}

namespace OpenCommonwealth.Services.Ui.Vats
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::OpenCommonwealth.Services.Combat;
using global::OpenCommonwealth.Services.Ui.Records;

internal static class VatsRuleFallbacks
{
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

    public float PartVisibilityMax { get; init; }
    public float NonActorBodyTerm { get; init; }
    public float ArmConditionBase { get; init; }
    public float ArmConditionMult { get; init; }
    public float WeaponDistanceMultiplier { get; init; }
    public float DistanceTermMin { get; init; }
    public float ConeDistanceMaxDegrees { get; init; }
    public float ConeDistanceMult { get; init; }
    public float ConeDistanceOffset { get; init; }
    public float ConeDistanceBonus { get; init; }
    public float WeaponBaseMultiplier { get; init; }
    public float PerceptionMultiplier { get; init; }
    public float DistanceMultiplier { get; init; }
    public float BodyPartMultiplier { get; init; }
    public float WeaponPerceptionOffset { get; init; }
    public float DistanceOffset { get; init; }
    public float BodyPartOffset { get; init; }
    public float Offset { get; init; }
    public float? MeleeChanceToHit { get; init; }
    public float? MeleeMaxDistance { get; init; }
    public float MaxChance { get; init; } = VatsMenuModel.DefaultMaxChance;

    public static VatsChanceSettings? Read(IRecordReader reader, Func<string, double?> engineDefault, Action<string>? unread = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(engineDefault);
        var missing = new List<string>();
        float Need(string name)
        {
            if (Setting(reader, engineDefault, name) is { } value) return value;
            missing.Add(name);
            return 0f;
        }

        var settings = new VatsChanceSettings
        {
            PartVisibilityMax = Need("fVATSChancePartVisibilityMax"),
            NonActorBodyTerm = Need("fVATSChanceNonActorBodyTerm"),
            ArmConditionBase = Need("fVATSChanceArmConditionBase"),
            ArmConditionMult = Need("fVATSChanceArmConditionMult"),
            WeaponDistanceMultiplier = Need("fVATSChanceWeaponDistanceMultiplier"),
            DistanceTermMin = Need("fVATSChanceDistanceTermMin"),
            ConeDistanceMaxDegrees = Need("fVATSChanceConeDistanceMaxDegrees"),
            ConeDistanceMult = Need("fVATSChanceConeDistanceMult"),
            ConeDistanceOffset = Need("fVATSChanceConeDistanceOffset"),
            ConeDistanceBonus = Need("fVATSChanceConeDistanceBonus"),
            WeaponBaseMultiplier = Need("fVATSChanceWeaponBaseMultiplier"),
            PerceptionMultiplier = Need("fVATSChancePerceptionMultiplier"),
            DistanceMultiplier = Need("fVATSChanceDistanceMultiplier"),
            BodyPartMultiplier = Need("fVATSChanceBodyPartMultiplier"),
            WeaponPerceptionOffset = Need("fVATSChanceWeaponPerceptionOffset"),
            DistanceOffset = Need("fVATSChanceDistanceOffset"),
            BodyPartOffset = Need("fVATSChanceBodyPartOffset"),
            Offset = Need("fVATSChanceOffset"),
            MeleeChanceToHit = Setting(reader, engineDefault, "fVATSMeleeChanceToHit"),
            MeleeMaxDistance = Setting(reader, engineDefault, "fVATSMeleeMaxDistance"),
            MaxChance = Need("fVATSMaxChance"),
        };
        if (missing.Count == 0) return settings;
        unread?.Invoke(string.Join(", ", missing));
        return null;
    }

    private static float? Setting(IRecordReader reader, Func<string, double?> engineDefault, string name) =>
        GmstSettings.FloatOrNull(reader, name)
        ?? (engineDefault(name) is { } value && double.IsFinite(value) ? (float)value : null);
}

public readonly record struct VatsMeleeTargetState(
    bool IsSwimming = false,
    bool HasInteraction = false,
    bool InteractionFlagSet = false,
    int SitSleepState = 0)
{
    public bool IsUnreachable =>
        IsSwimming || ((HasInteraction || InteractionFlagSet) && (!InteractionFlagSet || SitSleepState != 0));
}

public static class VatsAwareness
{
    public const string PerkDefaultObject = "VATSWeakSpotPerk";

    public static bool HasPerk(IRecordReader? reader, Func<string, int> rankOf)
    {
        ArgumentNullException.ThrowIfNull(rankOf);
        if (reader is null)
            return false;
        var dfob = reader.FindEditorId(PerkDefaultObject, "DFOB");
        if (dfob is null)
            return false;
        var perk = RecordRows.Link(reader, dfob, "DFOB\\Object");
        return perk is not null && rankOf(perk) > 0;
    }

    public static IReadOnlyList<VatsResistance> ResistancesOf(DamageResistanceProfile? profile)
    {
        if (profile is null)
            return [];
        var rows = new List<VatsResistance>(4);
        Add(rows, "DMG", profile.Ballistic);
        Add(rows, "ENG", profile.Energy);
        Add(rows, "RAD", profile.Radiation);
        Add(rows, "PSN", profile.Poison);
        return rows;
    }

    private static void Add(List<VatsResistance> rows, string label, double value)
    {
        if (double.IsPositiveInfinity(value))
        {
            rows.Add(new VatsResistance(label, "0", Immune: true));
            return;
        }
        if (!double.IsFinite(value))
            return;
        var rounded = (int)value;
        if (rounded != 0)
            rows.Add(new VatsResistance(label, rounded.ToString(CultureInfo.InvariantCulture)));
    }
}

public sealed record VatsWeaponAccuracySettings
{
    public float ConeOfFireNormMin { get; init; }
    public float ConeOfFireNormMax { get; init; } = 20f;
    public float ConeOfFireWeight { get; init; } = 0.6f;
    public float RecoilNormMin { get; init; }
    public float RecoilNormMax { get; init; } = 30f;
    public float RecoilWeight { get; init; } = 0.2f;
    public float FovNormMin { get; init; }
    public float FovNormMax { get; init; } = 12f;
    public float FovWeight { get; init; } = 0.4f;
    public float MeleeChanceToHit { get; init; } = 1f;

    public static VatsWeaponAccuracySettings Read(IRecordReader reader, Func<string, double?> engineDefault)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(engineDefault);
        var d = new VatsWeaponAccuracySettings();
        float Get(string name, float fallback) =>
            GmstSettings.FloatOrNull(reader, name)
            ?? (engineDefault(name) is { } v && double.IsFinite(v) ? (float)v : fallback);
        return new VatsWeaponAccuracySettings
        {
            ConeOfFireNormMin = Get("fWeaponAccuracyConeOfFireNormalizationMin", d.ConeOfFireNormMin),
            ConeOfFireNormMax = Get("fWeaponAccuracyConeOfFireNormalizationMax", d.ConeOfFireNormMax),
            ConeOfFireWeight = Get("fWeaponAccuracyConeOfFireWeight", d.ConeOfFireWeight),
            RecoilNormMin = Get("fWeaponAccuracyRecoilNormalizationMin", d.RecoilNormMin),
            RecoilNormMax = Get("fWeaponAccuracyRecoilNormalizationMax", d.RecoilNormMax),
            RecoilWeight = Get("fWeaponAccuracyRecoilWeight", d.RecoilWeight),
            FovNormMin = Get("fWeaponAccuracyFOVNormalizationMin", d.FovNormMin),
            FovNormMax = Get("fWeaponAccuracyFOVNormalizationMax", d.FovNormMax),
            FovWeight = Get("fWeaponAccuracyFOVWeight", d.FovWeight),
            MeleeChanceToHit = Get("fVATSMeleeChanceToHit", d.MeleeChanceToHit),
        };
    }
}

public sealed record VatsWeaponAccuracyInput
{
    public bool HasAimModel { get; init; }
    public float MinConeDegrees { get; init; }
    public float MaxConeDegrees { get; init; }
    public float IronSightsMultiplier { get; init; } = 1f;
    public float RecoilMinPerShot { get; init; }
    public float RecoilMaxPerShot { get; init; }
    public int RunawayRecoilShots { get; init; }
    public float ShotsPerSecond { get; init; }
    public float ZoomFovMultiplier { get; init; } = 1f;
    public byte AccuracyBonus { get; init; }
    public float ConePerkModifier { get; init; } = 1f;
    public bool IsMelee { get; init; }
}

public static class VatsWeaponAccuracy
{
    public static float Compute(VatsWeaponAccuracySettings s, VatsWeaponAccuracyInput i)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(i);
        if (!i.HasAimModel)
            return i.IsMelee ? s.MeleeChanceToHit : 0f;
        var modifier = float.IsFinite(i.ConePerkModifier) ? i.ConePerkModifier : 1f;
        var cone = (i.MinConeDegrees + i.MaxConeDegrees) * i.IronSightsMultiplier * modifier;
        var coneScore = 1f - Normalize(cone, s.ConeOfFireNormMin, s.ConeOfFireNormMax);
        var shots = i.RunawayRecoilShots > 0 ? (float)i.RunawayRecoilShots : 1f;
        var recoil = (i.RecoilMaxPerShot + i.RecoilMinPerShot) * i.ShotsPerSecond / shots;
        var recoilScore = 1f - Normalize(recoil, s.RecoilNormMin, s.RecoilNormMax);
        var viewScore = Normalize(i.ZoomFovMultiplier, s.FovNormMin, s.FovNormMax);
        return s.ConeOfFireWeight * coneScore
            + s.RecoilWeight * recoilScore
            + s.FovWeight * viewScore
            + i.AccuracyBonus * 0.01f;
    }

    private static float Normalize(float value, float minimum, float maximum)
    {
        var span = maximum - minimum;
        if (!float.IsFinite(value) || !float.IsFinite(span) || span == 0f)
            return 0f;
        var fraction = (value - minimum) / span;
        if (fraction > 0f)
            return fraction >= 1f ? 1f : fraction;
        return 0f;
    }
}

public readonly record struct VatsChanceInput(
    float Distance,
    int WeaponType,
    float WeaponMaxRange,
    float? AimModelMinConeDegrees,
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

    public static bool IsHeadPart(byte partType) => partType is 1 or 5;

    public static int DisplayCap(VatsChanceSettings s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return float.IsFinite(s.MaxChance)
            ? Math.Clamp((int)MathF.Round(s.MaxChance, MidpointRounding.AwayFromZero), 0, 100)
            : VatsMenuModel.DefaultMaxChance;
    }

    public static float? MeleeFraction(
        VatsChanceSettings s,
        float distance,
        float? maxDistanceOverride = null,
        VatsMeleeTargetState targetState = default,
        double perkFactor = 1.0)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.MeleeChanceToHit is null || s.MeleeMaxDistance is null)
            return null;
        var maxDistance = maxDistanceOverride ?? s.MeleeMaxDistance.Value;
        if (!float.IsFinite(maxDistance) || maxDistance < 0f)
            maxDistance = 0f;
        if (targetState.IsUnreachable || !(distance <= maxDistance))
            return 0f;
        var chance = WithPerk(s.MeleeChanceToHit.Value, perkFactor);
        if (!(chance >= MinimumChance))
            return 0f;
        return chance > 1f ? 1f : chance;
    }

    public static float? Fraction(VatsChanceSettings s, in VatsChanceInput i) =>
        FractionWithPerks(s, i, null);

    public static int Percent(float fraction) => (int)MathF.Round(fraction * 100f, MidpointRounding.AwayFromZero);

    public static float? FractionWithPerk(VatsChanceSettings s, in VatsChanceInput i, double perkFactor)
    {
        var factor = double.IsFinite(perkFactor) && perkFactor >= 0 ? perkFactor : 1.0;
        return FractionWithPerks(s, i, chance => chance * factor);
    }

    public static float? FractionWithPerks(VatsChanceSettings s, in VatsChanceInput i, Func<double, double>? applyPerks)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (i.WeaponType < FirstRangedWeaponType)
            return null;
        var chance = ComputeUnclamped(s, i, out var visibility);
        if (visibility > 0f && applyPerks is not null)
        {
            var adjusted = applyPerks(chance);
            if (double.IsFinite(adjusted))
                chance = (float)adjusted;
        }
        return ClampChance(chance);
    }

    public static float WithPerk(float fraction, double perkFactor)
    {
        var adjusted = fraction * (float.IsFinite((float)perkFactor) && perkFactor >= 0 ? perkFactor : 1.0);
        return (float)Math.Clamp(adjusted, 0.0, 1.0);
    }

    private static float ComputeUnclamped(VatsChanceSettings s, in VatsChanceInput i, out float visibility)
    {
        visibility = s.PartVisibilityMax > 0f ? i.PartVisibility / s.PartVisibilityMax : 1f;
        visibility = Math.Min(Math.Max(visibility, 0f), 1f);
        var distance = float.IsPositiveInfinity(i.Distance) ? 0f : i.Distance;
        var body = i.PartToHitChance is { } toHit ? toHit : s.NonActorBodyTerm;
        var arm = Math.Max(1f - i.CrippledArmCount * ArmPenaltyPerCrippledArm, 0f) * s.ArmConditionMult + s.ArmConditionBase;
        var term = DistanceTerm(s, distance, i.WeaponMaxRange);
        if (i.AimModelMinConeDegrees is { } cone)
            term += ConeBonus(s, distance, cone);
        var weapon = s.PerceptionMultiplier * i.Perception + s.WeaponBaseMultiplier * i.WeaponAccuracy + s.WeaponPerceptionOffset;
        return weapon * (arm * visibility) * (s.BodyPartMultiplier * body + s.BodyPartOffset) * (s.DistanceMultiplier * term + s.DistanceOffset) + s.Offset;
    }

    private static float ClampChance(float chance)
    {
        if (!(chance >= MinimumChance))
            return 0f;
        return chance > 1f ? 1f : chance;
    }

    private static float DistanceTerm(VatsChanceSettings s, float distance, float maxRange)
    {
        if (!(maxRange > 0f) || !(s.WeaponDistanceMultiplier > 0f))
            return 1f;
        var t = 1f - distance / (s.WeaponDistanceMultiplier * maxRange);
        return t > 1f ? 1f : Math.Max(t, s.DistanceTermMin);
    }

    private static float ConeBonus(VatsChanceSettings s, float distance, float minConeDegrees)
    {
        var cone = Math.Min(Math.Max(minConeDegrees / s.ConeDistanceMaxDegrees, 0f), 1f);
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

public static class VatsPartVisibility
{
    private static readonly (float X, float Y)[] SamplePattern =
    [
        (0f, 0f),
        (1f, 0f),
        (-1f, 0f),
        (0f, 1f),
        (0f, -1f),
    ];

    public static int SampleCount => SamplePattern.Length;

    public static float Fraction(Func<float, float, bool> isSampleVisible, float radiusMeters)
    {
        ArgumentNullException.ThrowIfNull(isSampleVisible);
        if (!float.IsFinite(radiusMeters) || radiusMeters <= 0f)
            return isSampleVisible(0f, 0f) ? 1f : 0f;
        var visible = 0;
        for (var i = 0; i < SamplePattern.Length; i++)
        {
            var (dx, dy) = SamplePattern[i];
            if (isSampleVisible(dx * radiusMeters, dy * radiusMeters))
                visible++;
        }
        return (float)visible / SamplePattern.Length;
    }
}

public enum ActionPointsAction
{
    HandToHand = 0,
    Melee1H = 1,
    Melee2H = 2,
    Ranged = 4,
    Reload = 5,
}

public static class VatsActionPoints
{
    public static ActionPointsAction ActionForWeapon(int animationType)
    {
        if (animationType == 0) return ActionPointsAction.HandToHand;
        if (animationType is >= 1 and <= 4) return ActionPointsAction.Melee1H;
        if (animationType is 5 or 6) return ActionPointsAction.Melee2H;
        if (animationType is >= 7 and <= 9) return ActionPointsAction.Ranged;
        return ActionPointsAction.Melee1H;
    }

    public static double Adjust(
        ActionPointsAction action,
        double baseActionPoints,
        bool inVats,
        bool specialAttack = false,
        bool godMode = false,
        double vatsMeleeMult = 1.0,
        double powerAttackMult = 1.0,
        double runAndGunMult = 1.0,
        Func<double, double>? reloadPerk = null)
    {
        if (godMode) return 0.0;
        var result = double.IsFinite(baseActionPoints) && baseActionPoints > 0.0 ? baseActionPoints : 0.0;
        switch (action)
        {
            case ActionPointsAction.Reload:
                if (inVats)
                {
                    var factor = reloadPerk?.Invoke(1.0) ?? 1.0;
                    if (!double.IsFinite(factor) || factor < 0.0) factor = 1.0;
                    result *= factor;
                }
                break;
            case ActionPointsAction.HandToHand:
            case ActionPointsAction.Melee1H:
            case ActionPointsAction.Melee2H:
                if (specialAttack && double.IsFinite(powerAttackMult) && powerAttackMult > 0.0)
                    result *= powerAttackMult;
                if (inVats && double.IsFinite(vatsMeleeMult) && vatsMeleeMult > 0.0)
                    result *= vatsMeleeMult;
                break;
        }
        if (!inVats && double.IsFinite(runAndGunMult) && runAndGunMult > 0.0)
            result *= runAndGunMult;
        return double.IsFinite(result) && result >= 0.0 ? result : 0.0;
    }
}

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
        var basePartDamage = sanitizedBase * partMultiplier;
        var damage = basePartDamage;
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
            // Critical bonus (critMult - 1) * base is additive with sneak/bonus multipliers, not multiplying sneak.
            criticalBonus = Saturate(basePartDamage * (criticalMultiplier - 1.0) + bonusCritical);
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
        return Compute(baseDamage, part, mods with { CriticalMultiplier = CriticalHitService.CritDamageMultiplier(settings, weapon) });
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
