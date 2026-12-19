using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Combat
{
public interface IEffectTarget
{
    bool IsDead { get; }

    bool Tracks(TrackedActorValue actorValue);

    bool Change(TrackedActorValue actorValue, double amount);

    bool Change(TrackedActorValue actorValue, double amount, DamageType? type) => Change(actorValue, amount);
}

internal static class VitalsActorValues
{
    internal static string Name(TrackedActorValue value) => value.ToString();
}

public enum WeaponKind { Other, Melee, Ranged, Thrown, Mine }

internal static class WeaponKindRules
{
    internal static WeaponKind Of(int animationType) =>
        animationType is >= 0 and <= 6 ? WeaponKind.Melee
        : animationType is >= 7 and <= 9 ? WeaponKind.Ranged
        : animationType == 10 ? WeaponKind.Thrown
        : animationType == 11 ? WeaponKind.Mine
        : WeaponKind.Other;
}

public sealed record WeaponRecoilCurve(double DiminishSpringForce, double DiminishSightsMult, double Arc, double ArcRotate);

public sealed record WeaponRecoil(double MinPerShot, double MaxPerShot, double HipMult, int RunawayShots, WeaponRecoilCurve Curve)
{
    public double DiminishSpringForce => Curve.DiminishSpringForce;
    public double DiminishSightsMult => Curve.DiminishSightsMult;
    public double Arc => Curve.Arc;
    public double ArcRotate => Curve.ArcRotate;

    public double Magnitude(double t) => Math.Min(MinPerShot, MaxPerShot) + Math.Abs(MaxPerShot - MinPerShot) * Math.Clamp(double.IsFinite(t) ? t : 0, 0, 1);

    public double PitchKickRadians(double t, bool aiming) =>
        Magnitude(t) * (aiming || HipMult <= 0 ? 1 : HipMult) * Math.PI / 180;
}

public sealed record WeaponCore(
    int AnimationType, string? AmmoKey, int Capacity, double BaseDamage, double Reach, double MaxRange, int ProjectileCount)
{
    public WeaponKind Kind => WeaponKindRules.Of(AnimationType);
}

public sealed record WeaponAnimationTiming
{
    public WeaponAnimationTiming(double fireSeconds, double reloadSeconds, double attackSeconds)
    {
        FireSeconds = fireSeconds;
        ReloadSeconds = reloadSeconds;
        AttackSeconds = attackSeconds;
    }

    public double FireSeconds { get; init; }

    public double ReloadSeconds { get; init; }

    public double AttackSeconds { get; init; }
}

public sealed record WeaponPerformance
{
    public WeaponPerformance(double ammoDamage, double speed, double actionPointCost)
    {
        AmmoDamage = ammoDamage;
        Speed = speed;
        ActionPointCost = actionPointCost;
    }

    public double AmmoDamage { get; init; }

    public double Speed { get; init; }

    public double ActionPointCost { get; init; }

    public double ReloadSpeed { get; init; }
}

public sealed record WeaponTimingFlags
{
    public WeaponTimingFlags(bool automatic = false, bool notPlayable = false, bool hasScope = false)
    {
        Automatic = automatic;
        NotPlayable = notPlayable;
        HasScope = hasScope;
    }

    public bool Automatic { get; init; }

    public bool NotPlayable { get; init; }

    public bool HasScope { get; init; }

    public static WeaponTimingFlags None { get; } = new();
}

public sealed record WeaponTiming
{
    public WeaponTiming(WeaponAnimationTiming animation, WeaponPerformance performance, WeaponTimingFlags? flags = null)
    {
        Animation = animation;
        Performance = performance;
        Flags = flags ?? new WeaponTimingFlags();
        Input = new WeaponTimingInput(Animation, Performance, Flags);
    }

    public WeaponTiming(WeaponTimingInput timing)
        : this(timing.Animation, timing.Performance, timing.Flags)
    {
    }

    public WeaponAnimationTiming Animation { get; init; }

    public WeaponPerformance Performance { get; init; }

    public WeaponTimingFlags Flags { get; init; }

    public WeaponTimingInput Input { get; init; }

    public double FireSeconds => Animation.FireSeconds;

    public double ReloadSeconds => Animation.ReloadSeconds;

    public double AttackSeconds => Animation.AttackSeconds;

    public double AmmoDamage => Performance.AmmoDamage;

    public double Speed => Performance.Speed;

    public double ActionPointCost => Performance.ActionPointCost;

    public bool Automatic => Flags.Automatic;

    public bool NotPlayable => Flags.NotPlayable;

    public bool HasScope => Flags.HasScope;

    public double Scaled(double seconds) => double.IsFinite(Speed) && Speed > 0 ? seconds / Speed : seconds;

    public double ReloadDurationSeconds => Performance.ReloadSpeed is var rate && double.IsFinite(rate) && rate > 0
        ? Scaled(ReloadSeconds) / rate
        : Scaled(ReloadSeconds);
}

public sealed record WeaponLinks(WeaponRecoil? Recoil, string? ZoomKey, string? ProjectileKey, int StaggerMagnitude = 0)
{
    public IReadOnlyList<string> Enchantments { get; init; } = [];

    public IReadOnlyList<string> Keywords { get; init; } = [];

    public IReadOnlyList<(string ActorValue, double Amount)> ActorValues { get; init; } = [];

    public float? AimConeMinDegrees { get; init; }

    public float? AimConeMaxDegrees { get; init; }

    public float? AimConeIronSightsMultiplier { get; init; }

    public float? AimBaseStability { get; init; }
}

public sealed record WeaponTypedDamage(string TypeKey, double Amount);

public sealed record WeaponInfo(WeaponCore Core, WeaponTiming Timing, WeaponLinks Links)
{
    public IReadOnlyList<WeaponTypedDamage> Typed { get; init; } = [];
    public double TypedDamage => Typed.Sum(entry => entry.Amount);
    public int AnimationType => Core.AnimationType;
    public string? AmmoKey => Core.AmmoKey;
    public int Capacity => Core.Capacity;
    public double BaseDamage => Core.BaseDamage;
    public double Reach => Core.Reach;
    public double MaxRange => Core.MaxRange;
    public int ProjectileCount => Core.ProjectileCount;
    public string? ProjectileKey => Links.ProjectileKey;
    public int StaggerMagnitude => Links.StaggerMagnitude;
    public WeaponRecoil? Recoil => Links.Recoil;
    public float? AimConeMinDegrees => Links.AimConeMinDegrees;
    public float? AimConeMaxDegrees => Links.AimConeMaxDegrees;
    public float? AimConeIronSightsMultiplier => Links.AimConeIronSightsMultiplier;
    public float? AimBaseStability => Links.AimBaseStability;
    public string? ZoomKey => Links.ZoomKey;
    public bool Automatic => Timing.Automatic;
    public bool NotPlayable => Timing.NotPlayable;
    public bool HasScope => Timing.HasScope;

    public WeaponKind Kind => Core.Kind;
    public bool CanReload => Kind == WeaponKind.Ranged && Capacity > 0;

    public double FireSeconds => Timing.FireSeconds;
    public double ReloadSeconds => Timing.ReloadSeconds;
    public double AttackSeconds => Timing.AttackSeconds;
    public double AmmoDamage => Timing.AmmoDamage;
    public double Speed => Timing.Speed;
    public double ActionPointCost => Timing.ActionPointCost;

    public double Scaled(double seconds) => Timing.Scaled(seconds);

    public double ReloadDurationSeconds => Timing.ReloadDurationSeconds;

    public int Pellets => Math.Max(1, Core.ProjectileCount);

    public static WeaponInfo Read(Func<string, string?> field, Func<string, string?> link, Func<string, double>? ammoDamage = null,
        Func<string, string, string?>? linkedField = null, Func<string, string, long?>? schemaFlag = null) =>
        WeaponInfoReader.Read(field, link, ammoDamage, linkedField, schemaFlag);
}

public sealed record WeaponTimingInput(WeaponAnimationTiming Animation, WeaponPerformance Performance, WeaponTimingFlags Flags)
{
    public static WeaponTimingInput Of(WeaponTiming timing) => new(timing.Animation, timing.Performance, timing.Flags);
}

public static class WeaponReach
{
    public const string SettingId = "fCombatDistance";

    public static double? Meters(double reach, double combatDistance, double unitsPerMeter)
    {
        var meters = reach * combatDistance / unitsPerMeter;
        return double.IsFinite(meters) && meters > 0 ? meters : null;
    }
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
public sealed record ConsumableEffect(string EffectId, double Magnitude, int Duration, bool Conditional = false, bool ConditionsMet = false);

public enum LimbKind
{
    Head,
    LeftArm,
    RightArm,
    LeftLeg,
    RightLeg,
}

public sealed record LimbCondition(double Fraction, bool Crippled = false);
}
