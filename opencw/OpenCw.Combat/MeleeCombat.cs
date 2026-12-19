namespace OpenCommonwealth.Services.Combat
{
using global::System;

public readonly record struct MeleeAttackTuning(double? DamageMultiplier = null, double? ActionPointCost = null)
{
    public double EffectiveDamageMultiplier => MeleeMath.PositiveOrNull(DamageMultiplier, 1d);
    public double EffectiveActionPointCost => MeleeMath.NonNegativeOrNull(ActionPointCost);
}

public readonly record struct MeleeBlockTuning(double? BlockAmount = null)
{
    public double EffectiveBlockAmount => MeleeMath.Clamp01(BlockAmount);
    public double EffectiveBlockDamageTakenMultiplier => 1d - EffectiveBlockAmount;
}

public readonly record struct MeleeShapeTuning(double? SneakAttackMultiplier = null, double? RangedSneakAttackMultiplier = null);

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

    // ponytail: the exe picks fCombatSneak*Mult by WEAP animation type; one melee value until the controller passes the type.
    public const string SneakAttackSettingId = "fCombatSneak1HSwordMult";
    public const string RangedSneakAttackSettingId = "fCombatSneakGunMult";
    public const string PowerAttackDamageSettingId = "fCombatPowerAttackDamageMult";
    public const string PowerAttackDamageFallbackSettingId = "fPowerAttackDamageMult";
    public const string PowerAttackStaminaSettingId = "fPowerAttackStaminaPenalty";
    public const string BlockAmountSettingId = "fBlockAmount";
    public const string BlockAmountMeleeSettingId = "fBlockAmountMelee";

    public static MeleeCombatSettings Read(Func<string, double?> setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return new MeleeCombatSettings(new MeleeCombatSettingsInput(
            new MeleeAttackTuning(First(setting, PowerAttackDamageSettingId, PowerAttackDamageFallbackSettingId), First(setting, PowerAttackStaminaSettingId)),
            new MeleeBlockTuning(First(setting, BlockAmountMeleeSettingId, BlockAmountSettingId)),
            new MeleeShapeTuning(
                First(setting, SneakAttackSettingId),
                First(setting, RangedSneakAttackSettingId))));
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
    public double EffectiveBlockAmount => Block.EffectiveBlockAmount;
    public double EffectiveBlockDamageTakenMultiplier => Block.EffectiveBlockDamageTakenMultiplier;
    public double EffectiveSneakAttackMultiplier => MeleeMath.PositiveOrNull(SneakAttackMultiplier, 1d);
    public double EffectiveRangedSneakAttackMultiplier => MeleeMath.PositiveOrNull(RangedSneakAttackMultiplier, EffectiveSneakAttackMultiplier);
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

public readonly record struct MeleeBlockOutcome(double Damage, bool Blocked);

public readonly record struct MeleeStrike(double BaseDamage, bool PowerAttack, bool SneakAttack);

/* Constraint: a raised guard reduces melee damage only. */
public enum DamageSource { Melee, Ranged, Explosion, Hazard, Other }

public readonly record struct MeleeBlockInput(double RawDamage, bool Blocking, DamageSource Source);

public readonly record struct MeleeSwingInput(double BaseDamage, bool PowerAttack, bool SneakAttack, MeleeCombatSettings? Settings = null);

public static class MeleeCombat
{
    public static double PowerAttackDamage(double baseDamage, MeleeCombatSettings? settings = null) =>
        Scaled(baseDamage, (settings ?? MeleeCombatSettings.Default).EffectivePowerAttackDamageMultiplier);

    public static double PowerAttackChargeSeconds(double weaponAttackSeconds) =>
        double.IsFinite(weaponAttackSeconds) && weaponAttackSeconds > 0 ? weaponAttackSeconds : 0d;

    public static double PowerAttackApCost(double weaponActionPointCost, MeleeCombatSettings? settings = null)
    {
        if (double.IsFinite(weaponActionPointCost) && weaponActionPointCost > 0)
        {
            return weaponActionPointCost;
        }
        return (settings ?? MeleeCombatSettings.Default).EffectivePowerAttackApCost;
    }

    public static bool CanBlock(DamageSource source) => source == DamageSource.Melee;

    public static MeleeBlockOutcome ResolveBlock(MeleeBlockInput input, MeleeCombatSettings? settings = null)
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
        return new MeleeBlockOutcome(input.RawDamage * shape.EffectiveBlockDamageTakenMultiplier, true);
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
            damage *= shape.EffectiveSneakAttackMultiplier;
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
}
