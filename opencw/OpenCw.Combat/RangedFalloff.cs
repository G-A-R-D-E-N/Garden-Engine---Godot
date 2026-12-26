using System;
using System.Linq;

namespace OpenCommonwealth.Services.Combat;

public sealed record RangedFalloffProfile(WeaponInfo Weapon, Func<double> RangeFactor)
{
    public double? Multiplier(double distance) => RangedFalloff.Multiplier(Weapon, distance, RangeFactor());
}

public static class RangedFalloff
{
    public static bool AppliesTo(WeaponInfo weapon) => weapon.Kind == WeaponKind.Ranged && !StrengthDamage.SwungGun(weapon);

    public static double? Multiplier(WeaponInfo weapon, double distance, double rangeFactor = 1)
    {
        if (!AppliesTo(weapon)) return 1;
        if (weapon.Core.MinRange is not { } minimum || weapon.Core.OutOfRangeDamageMult is not { } outside) return null;
        var near = minimum * rangeFactor;
        var far = weapon.MaxRange * rangeFactor;
        if (distance <= near) return 1;
        if (distance >= far) return outside;
        return outside + (1 - outside) * ((far - distance) / (far - near));
    }

    public static double ShotCastRangeUnits(double maxRange, double? projectileRange, double rangeFactor = 1.0)
    {
        var factor = double.IsFinite(rangeFactor) && rangeFactor > 0 ? rangeFactor : 1.0;
        var falloffEnd = double.IsFinite(maxRange) && maxRange > 0 ? maxRange * factor : 0.0;
        var projectile = projectileRange is { } range && double.IsFinite(range) && range > 0 ? range : 0.0;
        return Math.Max(falloffEnd, projectile);
    }

    public static WeaponInfo Applied(WeaponInfo weapon, double multiplier) => multiplier == 1 ? weapon : weapon with
    {
        Core = weapon.Core with { BaseDamage = weapon.BaseDamage * multiplier },
        Timing = weapon.Timing with { Performance = weapon.Timing.Performance with { AmmoDamage = weapon.AmmoDamage * multiplier } },
        Typed = [.. weapon.Typed.Select(entry => entry with { Amount = entry.Amount * multiplier })],
    };
}
