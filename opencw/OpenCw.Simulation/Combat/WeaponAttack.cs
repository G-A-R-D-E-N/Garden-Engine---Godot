namespace OpenCommonwealth.Services.Combat
{
using global::System.Collections.Generic;
using global::System.Linq;

public enum WeaponState { None, Sheathed, Drawing, Ready, Attacking, Reloading, Sheathing }

public enum FireResult { Fired, NotReady, NoWeapon, Empty, Busy, Unsupported, NoActionPoints }

public enum AttackKind { Shot, Swing, Throw, Mine, Bash }

public sealed record WeaponAttack
{
    public required string WeaponKey { get; init; }
    public AttackKind Kind { get; init; }
    public double Damage { get; init; }
    public double AmmoDamage { get; init; }
    public int Pellets { get; init; }
    public float? AimConeMinDegrees { get; init; }
    public float? AimConeMaxDegrees { get; init; }
    public float? AimConeIronSightsMultiplier { get; init; }

    public double Reach { get; init; }
    public double MaxRange { get; init; }
    public WeaponRecoil? Recoil { get; init; }
    public int StaggerMagnitude { get; init; }
    public double SneakMult { get; init; } = 1.0;

    public IReadOnlyList<WeaponTypedDamage> Typed { get; init; } = [];

    public double ConeDegrees(bool aiming) => PelletSpread.ConeDegrees(AimConeMinDegrees, AimConeMaxDegrees, AimConeIronSightsMultiplier, aiming);

    public double TotalDamage => (Damage + AmmoDamage + Typed.Sum(entry => entry.Amount)) * SneakMult;

    public WeaponAttack Multiplied(double factor) =>
        this with { Damage = Damage * factor, AmmoDamage = AmmoDamage * factor, Typed = [.. Typed.Select(entry => entry with { Amount = entry.Amount * factor })] };

    public string? TargetKey { get; init; }
    public bool PowerAttack { get; init; }
    public bool SneakAttack { get; init; }
    public int? AnimationType { get; init; }
    internal double SneakPerkMultiplier { get; init; } = 1.0;
    internal double PerkFactor { get; init; } = 1.0;

    internal WeaponAttack Reperked(double factor, double sneakPerk)
    {
        var attack = (PerkFactor > 0 ? Multiplied(factor / PerkFactor) : this) with { PerkFactor = factor, SneakPerkMultiplier = sneakPerk };
        return SneakAttack ? attack with { SneakMult = SneakMult / SneakPerkMultiplier * sneakPerk } : attack;
    }

    public WeaponAttack ForTarget(string? targetKey, bool attackerUndetected, MeleeCombatSettings? settings = null)
    {
        var perkSneak = attackerUndetected && double.IsFinite(SneakPerkMultiplier) && SneakPerkMultiplier > 0 ? SneakPerkMultiplier : 1.0;
        if (Kind == AttackKind.Shot)
        {
            var baseSneak = attackerUndetected ? (settings ?? MeleeCombatSettings.Default).SneakMultiplier(AnimationType, ranged: true) : 1.0;
            return this with
            {
                SneakMult = baseSneak * perkSneak,
                SneakAttack = attackerUndetected,
                TargetKey = targetKey,
            };
        }
        if (Kind != AttackKind.Swing)
        {
            return this with { TargetKey = targetKey };
        }
        var shape = settings ?? MeleeCombatSettings.Default;
        var baseDamage = UnclassifiedBaseDamage(shape);
        var damage = MeleeCombat.AttackDamage(new MeleeStrike(baseDamage, PowerAttack, attackerUndetected, AnimationType), shape);
        var typed = MeleeCombat.AttackDamage(new MeleeStrike(1, PowerAttack, attackerUndetected, AnimationType), shape)
            / MeleeCombat.AttackDamage(new MeleeStrike(1, PowerAttack, SneakAttack, AnimationType), shape);
        return this with
        {
            Damage = damage,
            Typed = [.. Typed.Select(entry => entry with { Amount = entry.Amount * typed })],
            SneakMult = perkSneak,
            SneakAttack = attackerUndetected,
            TargetKey = targetKey,
        };
    }

    private double UnclassifiedBaseDamage(MeleeCombatSettings shape)
    {
        var damage = Damage;
        if (PowerAttack && shape.EffectivePowerAttackDamageMultiplier > 0)
        {
            damage /= shape.EffectivePowerAttackDamageMultiplier;
        }
        var sneak = shape.SneakMultiplier(AnimationType, ranged: false);
        if (SneakAttack && sneak > 0)
        {
            damage /= sneak;
        }
        return damage;
    }
}
}
