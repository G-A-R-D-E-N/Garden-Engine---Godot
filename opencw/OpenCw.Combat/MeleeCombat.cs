namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;

public readonly record struct MeleeAttackTuning(
    double? DamageMultiplier = null,
    double? ActionPointCost = null,
    double? BashActionPointCost = null,
    double? AttackWeaponWeightBase = null,
    double? AttackWeaponWeightMult = null,
    double? PowerAttackPenalty = null)
{
    public double EffectiveDamageMultiplier => MeleeMath.PositiveOrNull(DamageMultiplier, 1d);
    public double EffectiveActionPointCost => MeleeMath.NonNegativeOrNull(ActionPointCost);
    public double? EffectiveBashActionPointCost => BashActionPointCost is { } value && double.IsFinite(value) && value >= 0 ? value : null;
    public bool HasDrainFormula => AttackWeaponWeightBase is { } b && double.IsFinite(b)
        && AttackWeaponWeightMult is { } m && double.IsFinite(m)
        && PowerAttackPenalty is { } p && double.IsFinite(p) && p > 0;
}

public readonly record struct MeleeBlockTuning(
    double? ArmorRatingBase = null,
    double? ArmorRatingMax = null,
    double? WeaponBase = null,
    double? WeaponScaling = null,
    double? MaxResistance = null)
{
    public const string ArmorRatingBaseSettingId = "fArmorRatingBase";
    public const string ArmorRatingMaxSettingId = "fArmorRatingMax";
    public const string WeaponBaseSettingId = "fBlockWeaponBase";
    public const string WeaponScalingSettingId = "fBlockWeaponScaling";
    public const string MaxResistanceSettingId = "fPlayerMaxBlockResistance";

    public bool IsComplete => ArmorRatingBase is not null && ArmorRatingMax is not null && WeaponBase is not null && WeaponScaling is not null && MaxResistance is not null;

    public double Fraction(double weaponDamage, double blockValue = 0d, Func<double, double>? perk = null)
    {
        if (ArmorRatingBase is not { } low || ArmorRatingMax is not { } high || WeaponBase is not { } floor || WeaponScaling is not { } scale || MaxResistance is not { } cap)
            return 0d;
        var skill = (high - low) * blockValue / 100d + low;
        var raw = skill * weaponDamage * scale + floor;
        if (perk is not null) raw = perk(raw);
        var capped = Math.Min(raw, cap);
        // Invariant: a cap above 1 puts every result in percentages, whatever one hit computes to.
        return MeleeMath.Clamp01(cap > 1d ? capped / 100d : capped);
    }
}

public readonly record struct MeleeShapeTuning(double? SneakAttackMultiplier = null, double? RangedSneakAttackMultiplier = null, IReadOnlyList<double?>? SneakByAnimationType = null);

public sealed record MeleeCombatSettings
{
    public MeleeCombatSettings(MeleeAttackTuning attack = default, MeleeBlockTuning block = default, MeleeShapeTuning shape = default)
    {
        Attack = attack;
        Block = block;
        Shape = shape;
    }

    public MeleeCombatSettings(MeleeCombatSettingsInput input)
    {
        Attack = input.Attack;
        Block = input.Block;
        Shape = input.Shape;
    }

    public MeleeAttackTuning Attack { get; }
    public MeleeBlockTuning Block { get; }
    public MeleeShapeTuning Shape { get; }

    public double? SneakAttackMultiplier => Shape.SneakAttackMultiplier;
    public double? RangedSneakAttackMultiplier => Shape.RangedSneakAttackMultiplier;

    public static MeleeCombatSettings Default { get; } = new();

    public const string SneakAttackSettingId = "fCombatSneak1HSwordMult";
    public const string RangedSneakAttackSettingId = "fCombatSneakGunMult";

    // Invariant: the index is the WEAP animation type.
    public static IReadOnlyList<string> SneakSettingIds { get; } =
    [
        "fCombatSneakHandMult", SneakAttackSettingId, "fCombatSneak1HDaggerMult", "fCombatSneak1HAxeMult",
        "fCombatSneak1HMaceMult", "fCombatSneak2HSwordMult", "fCombatSneak2HAxeMult", "fCombatSneakBowMult",
        "fCombatSneakStaffMult", RangedSneakAttackSettingId, "fCombatSneakGrenadeMult", "fCombatSneakMineMult",
    ];

    public const string PowerAttackDamageSettingId = "fCombatPowerAttackDamageMult";
    public const string PowerAttackDamageFallbackSettingId = "fPowerAttackDamageMult";
    public const string PowerAttackStaminaSettingId = "fPowerAttackStaminaPenalty";
    public const string PowerAttackActionPointsPenaltySettingId = "fPowerAttackActionPointsPenalty";
    public const string AttackWeaponBaseSettingId = "fActionPointsAttackWeaponBase";
    public const string AttackWeaponMultSettingId = "fActionPointsAttackWeaponMult";
    public const string BashActionPointsSettingId = "fActionPointsBashBase";
    public const string PowerAttackApMultSettingId = "fActionPointsPowerAttackMult";
    public const string RunAndGunApMultSettingId = "fActionPointsRunAndGunMult";

    public static MeleeCombatSettings Read(Func<string, double?> setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return new MeleeCombatSettings(new MeleeCombatSettingsInput(
            new MeleeAttackTuning(
                First(setting, PowerAttackDamageSettingId, PowerAttackDamageFallbackSettingId),
                First(setting, PowerAttackStaminaSettingId),
                First(setting, BashActionPointsSettingId),
                First(setting, AttackWeaponBaseSettingId),
                First(setting, AttackWeaponMultSettingId),
                First(setting, PowerAttackActionPointsPenaltySettingId, PowerAttackStaminaSettingId)),
            new MeleeBlockTuning(
                First(setting, MeleeBlockTuning.ArmorRatingBaseSettingId),
                First(setting, MeleeBlockTuning.ArmorRatingMaxSettingId),
                First(setting, MeleeBlockTuning.WeaponBaseSettingId),
                First(setting, MeleeBlockTuning.WeaponScalingSettingId),
                First(setting, MeleeBlockTuning.MaxResistanceSettingId)),
            new MeleeShapeTuning(
                First(setting, SneakAttackSettingId),
                First(setting, RangedSneakAttackSettingId),
                [.. SneakSettingIds.Select(id => First(setting, id))])));
    }

    private static double? First(Func<string, double?> setting, params string[] names)
    {
        foreach (var name in names)
        {
            if (setting(name) is { } value && double.IsFinite(value))
            {
                return value;
            }
        }
        return null;
    }

    public double EffectivePowerAttackDamageMultiplier => Attack.EffectiveDamageMultiplier;
    public double EffectivePowerAttackApCost => Attack.EffectiveActionPointCost;
    public double EffectiveSneakAttackMultiplier => MeleeMath.PositiveOrNull(SneakAttackMultiplier, 1d);
    public double EffectiveRangedSneakAttackMultiplier => MeleeMath.PositiveOrNull(RangedSneakAttackMultiplier, EffectiveSneakAttackMultiplier);

    public double SneakMultiplier(int? animationType, bool ranged)
    {
        if (animationType is not { } type || Shape.SneakByAnimationType is not { } table)
            return ranged ? EffectiveRangedSneakAttackMultiplier : EffectiveSneakAttackMultiplier;
        return type >= 0 && type < table.Count ? MeleeMath.PositiveOrNull(table[type], 1d) : 1d;
    }
}

public readonly record struct MeleeCombatSettingsInput(MeleeAttackTuning Attack, MeleeBlockTuning Block, MeleeShapeTuning Shape)
{
    public static MeleeCombatSettingsInput Default => new(default, default, default);
}

internal static class MeleeMath
{
    public static double PositiveOrNull(double? value, double fallback) =>
        value is { } number && double.IsFinite(number) && number > 0 ? number : fallback;

    public static double NonNegativeOrNull(double? value) =>
        value is { } number && double.IsFinite(number) && number >= 0 ? number : 0d;

    public static double Clamp01(double? value) =>
        value is { } number && double.IsFinite(number) ? Math.Clamp(number, 0d, 1d) : 0d;
}

public enum PowerAttackDirection { Standing, Forward, Sprint, Left, Right, Backward }

public readonly record struct MeleeBlockOutcome(double Damage, bool Blocked, bool Parried = false);

public readonly record struct MeleeStrike(double BaseDamage, bool PowerAttack, bool SneakAttack, int? AnimationType = null, PowerAttackDirection Direction = PowerAttackDirection.Standing);

/* Constraint: a raised guard reduces melee damage only. */
public enum DamageSource { Melee, Ranged, Explosion, Hazard, Other }

public readonly record struct MeleeBlockInput(double RawDamage, bool Blocking, DamageSource Source, double WeaponDamage = 0d);

public readonly record struct MeleeSwingInput(double BaseDamage, bool PowerAttack, bool SneakAttack, MeleeCombatSettings? Settings = null);

public static class MeleeCombat
{
    public const double DefaultParryWindowSeconds = 0.25;

    public static double DirectionalPowerAttackMultiplier(PowerAttackDirection direction) =>
        direction == PowerAttackDirection.Forward ? 1.15
        : direction == PowerAttackDirection.Sprint ? 1.35
        : direction == PowerAttackDirection.Left || direction == PowerAttackDirection.Right ? 1.05
        : direction == PowerAttackDirection.Backward ? 0.9
        : 1.0;

    public static MeleeBlockOutcome ResolveTimedBlock(
        MeleeBlockInput input,
        double blockRaisedSeconds,
        double parryWindowSeconds = DefaultParryWindowSeconds,
        MeleeCombatSettings? settings = null,
        Func<double, double>? perkModifier = null)
    {
        var baseOutcome = ResolveBlock(input, settings, perkModifier);
        bool canParry = baseOutcome.Blocked
            && input.Source == DamageSource.Melee
            && double.IsFinite(blockRaisedSeconds)
            && blockRaisedSeconds >= 0d
            && blockRaisedSeconds <= parryWindowSeconds;
        if (!canParry) return baseOutcome;
        return new MeleeBlockOutcome(baseOutcome.Damage * 0.5, Blocked: true, Parried: true);
    }

    public static double PowerAttackDamage(double baseDamage, MeleeCombatSettings? settings = null) =>
        Scaled(baseDamage, (settings ?? MeleeCombatSettings.Default).EffectivePowerAttackDamageMultiplier);

    public static double PowerAttackChargeSeconds(double weaponAttackSeconds) =>
        double.IsFinite(weaponAttackSeconds) && weaponAttackSeconds > 0 ? weaponAttackSeconds : 0d;

    public static double PowerAttackApCost(double weaponActionPointCost, MeleeCombatSettings? settings = null, Func<double, double>? perkModifier = null)
    {
        var cost = double.IsFinite(weaponActionPointCost) && weaponActionPointCost > 0
            ? weaponActionPointCost
            : (settings ?? MeleeCombatSettings.Default).EffectivePowerAttackApCost;
        if (perkModifier is not null && cost > 0)
        {
            var modified = perkModifier(cost);
            if (double.IsFinite(modified)) cost = Math.Max(0d, modified);
        }
        return cost;
    }

    public static double CalcPowerAttackApDrain(
        double weaponWeight,
        double weightMult,
        double weightBase,
        double staminaPenalty,
        double attackApMult = 1.0,
        Func<double, double>? perkModifier = null)
    {
        var w = double.IsFinite(weaponWeight) && weaponWeight > 0 ? weaponWeight : 1.0;
        var ap = (weightMult * w + weightBase) * staminaPenalty;
        if (!double.IsFinite(ap) || ap < 0) ap = 0;
        if (perkModifier is not null)
        {
            var modified = perkModifier(ap);
            if (double.IsFinite(modified)) ap = Math.Max(0.0, modified);
        }
        var mult = double.IsFinite(attackApMult) && attackApMult >= 0 ? attackApMult : 1.0;
        return ap * mult;
    }

    public static double BashApCost(double weaponActionPointCost, MeleeCombatSettings? settings = null) =>
        (settings ?? MeleeCombatSettings.Default).Attack.EffectiveBashActionPointCost ?? PowerAttackApCost(weaponActionPointCost, settings);

    public static bool CanBlock(DamageSource source) => source == DamageSource.Melee;

    public static MeleeBlockOutcome ResolveBlock(MeleeBlockInput input, MeleeCombatSettings? settings = null, Func<double, double>? perk = null)
    {
        var blocking = input.Blocking && CanBlock(input.Source);
        if (!IsUsable(input.RawDamage) || input.RawDamage <= 0)
        {
            return new MeleeBlockOutcome(0, blocking);
        }
        if (!blocking)
        {
            return new MeleeBlockOutcome(input.RawDamage, false);
        }
        var shape = settings ?? MeleeCombatSettings.Default;
        return new MeleeBlockOutcome(input.RawDamage * (1d - shape.Block.Fraction(input.WeaponDamage, perk: perk)), true);
    }

    public static double SneakDamage(double baseDamage, bool attackerUndetected, MeleeCombatSettings? settings = null)
    {
        if (!IsUsable(baseDamage) || baseDamage <= 0)
        {
            return 0;
        }
        if (!attackerUndetected)
        {
            return baseDamage;
        }
        return Scaled(baseDamage, (settings ?? MeleeCombatSettings.Default).EffectiveSneakAttackMultiplier);
    }

    public static double AttackDamage(MeleeStrike strike, MeleeCombatSettings? settings = null)
    {
        if (!IsUsable(strike.BaseDamage) || strike.BaseDamage <= 0)
        {
            return 0;
        }
        var shape = settings ?? MeleeCombatSettings.Default;
        var damage = strike.BaseDamage;
        if (strike.PowerAttack)
        {
            damage *= shape.EffectivePowerAttackDamageMultiplier;
        }
        if (strike.SneakAttack)
        {
            damage *= shape.SneakMultiplier(strike.AnimationType, ranged: false);
        }
        return damage;
    }

    public static double AttackDamage(MeleeSwingInput input) =>
        AttackDamage(new MeleeStrike(input.BaseDamage, input.PowerAttack, input.SneakAttack), input.Settings);

    public static double AttackDamage(double baseDamage, bool powerAttack, bool sneakAttack, MeleeCombatSettings? settings = null) =>
        AttackDamage(new MeleeStrike(baseDamage, powerAttack, sneakAttack), settings);

    private static double Scaled(double baseDamage, double multiplier) =>
        IsUsable(baseDamage) && baseDamage > 0 ? baseDamage * multiplier : 0;

    private static bool IsUsable(double value) => double.IsFinite(value);
}

public enum NpcMeleeDecision
{
    Swing,
    PowerAttack,
    Bash,
    Block,
    CounterAttack,
    StaggerPunish,
}

public readonly record struct NpcMeleeTacticInput(
    bool TargetBlocking,
    bool TargetStaggered,
    bool TargetAttacking,
    bool SelfStaggered,
    bool CounterWindowActive,
    bool CanBash,
    bool CanBlock,
    bool CanPowerAttack,
    double Roll,
    float BlockWhenStaggeredMult = 1f,
    float AttackStaggeredMult = 1f,
    float PowerAttackBlockingMult = 1f,
    float BashChanceMult = 1f,
    float PowerAttackChanceMult = 1f);

/// <summary>Selects NPC melee combat actions (block, bash, power attack, counter, stagger punish).</summary>
public static class NpcMeleeTactics
{
    public static NpcMeleeDecision Choose(in NpcMeleeTacticInput input)
    {
        double roll = double.IsFinite(input.Roll) ? Math.Clamp(input.Roll, 0.0, 0.999999) : 0.5;
        if (input.SelfStaggered)
        {
            float blockChance = Math.Clamp(0.45f * Sanitize(input.BlockWhenStaggeredMult), 0f, 0.95f);
            if (input.CanBlock && roll < blockChance) return NpcMeleeDecision.Block;
            return input.CanBash ? NpcMeleeDecision.Bash : NpcMeleeDecision.Swing;
        }
        if (input.CounterWindowActive)
            return input.CanPowerAttack && roll < 0.6 ? NpcMeleeDecision.PowerAttack : NpcMeleeDecision.CounterAttack;
        if (input.TargetStaggered)
        {
            float punishChance = Math.Clamp(0.65f * Sanitize(input.AttackStaggeredMult), 0f, 0.95f);
            if (roll < punishChance)
                return input.CanPowerAttack ? NpcMeleeDecision.StaggerPunish : NpcMeleeDecision.Swing;
        }
        if (input.TargetBlocking)
        {
            float bashChance = input.CanBash ? Math.Clamp(0.4f * Sanitize(input.BashChanceMult), 0f, 0.85f) : 0f;
            float powerChance = input.CanPowerAttack ? Math.Clamp(0.4f * Sanitize(input.PowerAttackBlockingMult), 0f, 0.85f) : 0f;
            if (roll < bashChance) return NpcMeleeDecision.Bash;
            if (roll < bashChance + powerChance) return NpcMeleeDecision.PowerAttack;
        }
        if (input.TargetAttacking && input.CanBlock)
        {
            if (input.CanBash && roll < Math.Clamp(0.18f * Sanitize(input.BashChanceMult), 0f, 0.6f))
                return NpcMeleeDecision.Bash;
            if (roll < 0.52) return NpcMeleeDecision.Block;
        }
        if (input.CanPowerAttack && roll < Math.Clamp(0.22f * Sanitize(input.PowerAttackChanceMult), 0f, 0.75f))
            return NpcMeleeDecision.PowerAttack;
        return NpcMeleeDecision.Swing;
    }

    private static float Sanitize(float value) => float.IsFinite(value) && value >= 0f ? Math.Clamp(value, 0f, 4f) : 1f;
}
}
