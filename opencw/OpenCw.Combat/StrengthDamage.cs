using System;

namespace OpenCommonwealth.Services.Combat;

public readonly record struct DerivedStrengthDamage(double Melee, double Unarmed);

public static class StrengthDamage
{
    private const int HandToHand = 0;
    private const int FirstMelee = 1;
    private const int LastMelee = 6;
    private const int Gun = 9;

    public static bool SwungGun(WeaponInfo weapon) => weapon.AnimationType == Gun && weapon.AmmoKey is null;

    public static bool Multiplies(WeaponInfo weapon) => weapon.AnimationType is >= FirstMelee and <= LastMelee || SwungGun(weapon);

    public static bool Uses(WeaponInfo weapon) => weapon.AnimationType == HandToHand || Multiplies(weapon);

    public static WeaponInfo Applied(WeaponInfo weapon, DerivedStrengthDamage derived)
    {
        var physical = SwungGun(weapon) ? weapon.Core.SecondaryDamage : weapon.BaseDamage;
        if (weapon.AnimationType == HandToHand) physical += derived.Unarmed;
        if (Multiplies(weapon)) physical *= 1 + derived.Melee;
        physical = Math.Max(0, physical);
        return physical == weapon.BaseDamage ? weapon : weapon with { Core = weapon.Core with { BaseDamage = physical } };
    }
}
