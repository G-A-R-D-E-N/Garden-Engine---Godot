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

public sealed record WeaponAimModelData(
    WeaponRecoil? Recoil,
    float? ConeMinDegrees,
    float? ConeMaxDegrees,
    float? ConeIncreasePerShot,
    float? ConeDecreasePerSec,
    float? ConeDecreaseDelayMs,
    float? ConeSneakMult,
    float? ConeIronSightsMultiplier,
    float? BaseStability);

public sealed record WeaponRecoil(double MinPerShot, double MaxPerShot, double HipMult, int RunawayShots, WeaponRecoilCurve Curve)
{
    public double DiminishSpringForce => Curve.DiminishSpringForce;
    public double DiminishSightsMult => Curve.DiminishSightsMult;
    public double Arc => Curve.Arc;
    public double ArcRotate => Curve.ArcRotate;

    public double Magnitude(double t) => Math.Min(MinPerShot, MaxPerShot) + Math.Abs(MaxPerShot - MinPerShot) * Math.Clamp(double.IsFinite(t) ? t : 0, 0, 1);

    public double PitchKickRadians(double t, bool aiming) =>
        Magnitude(t) * (aiming || HipMult <= 0 ? 1 : HipMult) * Math.PI / 180;

    public (double PitchRadians, double YawRadians) KickRadians(double tMagnitude, double tAngle, bool aiming)
    {
        var magnitude = PitchKickRadians(tMagnitude, aiming);
        var angleT = Math.Clamp(double.IsFinite(tAngle) ? tAngle : 0.5, 0.0, 1.0);
        var halfArc = double.IsFinite(Arc) && Arc > 0 ? Arc * 0.5 : 0.0;
        var rotate = double.IsFinite(ArcRotate) ? ArcRotate : 0.0;
        var directionRadians = (rotate + (angleT * 2.0 - 1.0) * halfArc) * Math.PI / 180.0;
        return (magnitude * Math.Cos(directionRadians), -magnitude * Math.Sin(directionRadians));
    }
}

public sealed record WeaponCore(
    int AnimationType, string? AmmoKey, int Capacity, double BaseDamage, double Reach, double MaxRange, int ProjectileCount)
{
    public double SecondaryDamage { get; init; }
    public WeaponKind Kind => WeaponKindRules.Of(AnimationType);

    public double? MinRange { get; init; }

    public double? OutOfRangeDamageMult { get; init; }

    public double Weight { get; init; }

    public double Value { get; init; }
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

    public double AttackDelaySeconds { get; init; }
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

    public double CriticalDamageMult { get; init; } = 1.0;

    public double CriticalChargeBonus { get; init; }
}

public sealed record WeaponTimingFlags
{
    public WeaponTimingFlags(bool automatic = false, bool notPlayable = false, bool hasScope = false, bool critEffectOnDeath = false)
    {
        Automatic = automatic;
        NotPlayable = notPlayable;
        HasScope = hasScope;
        CritEffectOnDeath = critEffectOnDeath;
    }

    public bool Automatic { get; init; }

    public bool NotPlayable { get; init; }

    public bool HasScope { get; init; }

    public bool CritEffectOnDeath { get; init; }

    public bool ChargingReload { get; init; }

    public bool ChargingAttack { get; init; }

    public bool HoldInputToPower { get; init; }

    public bool BoltAction { get; init; }

    public bool ReloadSingle { get; init; }

    public int BurstCount { get; init; } = 1;

    public bool RepeatableSingleFire { get; init; }

    public bool ChargeAttack { get; init; }

    public bool DisableShells { get; init; }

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

    public double AttackDelaySeconds => Animation.AttackDelaySeconds;

    // Automatic weapons use FireSeconds; semi-auto uses max(AttackDelaySeconds, FireSeconds).
    public double EffectiveFireSeconds
    {
        get
        {
            var fire = double.IsFinite(FireSeconds) && FireSeconds > 0 ? FireSeconds : 0.0;
            if (Automatic) return fire;
            var delay = double.IsFinite(AttackDelaySeconds) && AttackDelaySeconds > 0 ? AttackDelaySeconds : 0.0;
            return Math.Max(delay, fire);
        }
    }

    public double AmmoDamage => Performance.AmmoDamage;

    public double Speed => Performance.Speed;

    public double ActionPointCost => Performance.ActionPointCost;

    public double CriticalDamageMult => Performance.CriticalDamageMult;

    public double CriticalChargeBonus => Performance.CriticalChargeBonus;

    public bool Automatic => Flags.Automatic;

    public bool NotPlayable => Flags.NotPlayable;

    public bool HasScope => Flags.HasScope;

    public bool CritEffectOnDeath => Flags.CritEffectOnDeath;

    public bool ChargingReload => Flags.ChargingReload;

    public bool ChargingAttack => Flags.ChargingAttack;

    public bool HoldInputToPower => Flags.HoldInputToPower;

    public bool BoltAction => Flags.BoltAction;

    public bool ReloadSingle => Flags.ReloadSingle;

    public int BurstCount => Flags.BurstCount > 1 ? Flags.BurstCount : 1;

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

    public float? ZoomFovMultiplier { get; init; }

    public float? ZoomCameraOffsetX { get; init; }

    public float? ZoomCameraOffsetY { get; init; }

    public float? ZoomCameraOffsetZ { get; init; }

    public string? ZoomImageSpaceModifierKey { get; init; }

    public byte AccuracyBonus { get; init; }

    public ProjectileInfo? Projectile { get; init; }

    public string? CritEffectKey { get; init; }

    public string? AimModelKey { get; init; }

    public float? AimConeIncreasePerShot { get; init; }

    public float? AimConeDecreasePerSec { get; init; }

    public float? AimConeDecreaseDelayMs { get; init; }

    public float? AimConeSneakMult { get; init; }

    public int? SoundLevel { get; init; }

    public float? SoundLevelMult { get; init; }

    public string? AttackSound { get; init; }

    public string? AttackSound2D { get; init; }

    public string? AttackFailSound { get; init; }

    public string? ImpactDataSet { get; init; }

    public string? BlockBashImpactData { get; init; }

    public string? BlockBashMaterial { get; init; }

    public IReadOnlyList<string> MaterialSwaps { get; init; } = [];

    public float? ColorRemappingIndex { get; init; }

    public float? FullPowerSeconds { get; init; }

    public float? MinPowerPerShot { get; init; }

    public float? SightedTransitionSeconds { get; init; }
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
    public double SecondaryDamage => Core.SecondaryDamage;
    public double Weight => Core.Weight;
    public double Reach => Core.Reach;
    public double MaxRange => Core.MaxRange;
    public int ProjectileCount => Core.ProjectileCount;
    public string? ProjectileKey => Links.ProjectileKey;
    public ProjectileInfo? Projectile => Links.Projectile;
    public int StaggerMagnitude => Links.StaggerMagnitude;
    public WeaponRecoil? Recoil => Links.Recoil;
    public float? AimConeMinDegrees => Links.AimConeMinDegrees;
    public float? AimConeMaxDegrees => Links.AimConeMaxDegrees;
    public float? AimConeIronSightsMultiplier => Links.AimConeIronSightsMultiplier;
    public float? AimBaseStability => Links.AimBaseStability;
    public float? ZoomFovMultiplier => Links.ZoomFovMultiplier;
    public byte AccuracyBonus => Links.AccuracyBonus;
    public string? CritEffectKey => Links.CritEffectKey;
    public string? ZoomKey => Links.ZoomKey;
    public bool Automatic => Timing.Automatic;
    public bool NotPlayable => Timing.NotPlayable;
    public bool HasScope => Timing.HasScope;
    public bool CritEffectOnDeath => Timing.CritEffectOnDeath;
    public bool ChargingReload => Timing.ChargingReload;
    public bool ChargingAttack => Timing.ChargingAttack;
    public bool HoldInputToPower => Timing.HoldInputToPower;
    public bool BoltAction => Timing.BoltAction;
    public bool ReloadSingle => Timing.ReloadSingle;
    public int BurstCount => Timing.BurstCount;
    public string? ZoomImageSpaceModifierKey => Links.ZoomImageSpaceModifierKey;

    public WeaponKind Kind => Core.Kind;
    public bool CanReload => Kind == WeaponKind.Ranged && Capacity > 0;

    public double FireSeconds => Timing.FireSeconds;
    public double AttackDelaySeconds => Timing.AttackDelaySeconds;
    public double EffectiveFireSeconds => Timing.EffectiveFireSeconds;
    public double ReloadSeconds => Timing.ReloadSeconds;
    public double AttackSeconds => Timing.AttackSeconds;
    public double AmmoDamage => Timing.AmmoDamage;
    public double Speed => Timing.Speed;
    public double ActionPointCost => Timing.ActionPointCost;
    public double CriticalDamageMult => Timing.CriticalDamageMult;
    public double CriticalChargeBonus => Timing.CriticalChargeBonus;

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

public static class PelletSpread
{
    public static double ConeDegrees(float? minDegrees, float? maxDegrees, float? ironSightsMultiplier, bool aiming)
    {
        var cone = aiming
            ? (minDegrees ?? maxDegrees ?? 0) * Finite(ironSightsMultiplier, 1)
            : maxDegrees ?? minDegrees ?? 0;
        return double.IsFinite(cone) && cone > 0 ? cone : 0;
    }

    public static (double YawDegrees, double PitchDegrees)[] Offsets(int count, double coneDegrees, Func<double> unit)
    {
        var offsets = new (double YawDegrees, double PitchDegrees)[Math.Max(1, count)];
        if (!(coneDegrees > 0) || !double.IsFinite(coneDegrees)) return offsets;
        for (var i = 0; i < offsets.Length; i++)
        {
            var radius = coneDegrees * Math.Sqrt(Math.Clamp(unit(), 0, 1));
            var angle = Math.Clamp(unit(), 0, 1) * 2 * Math.PI;
            offsets[i] = (radius * Math.Cos(angle), radius * Math.Sin(angle));
        }
        return offsets;
    }

    private static double Finite(float? value, double fallback) =>
        value is { } v && float.IsFinite(v) && v > 0 ? v : fallback;
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
public sealed record ConsumableEffect(string EffectId, double Magnitude, int Duration, bool Conditional = false, bool ConditionsMet = false)
{
    public int Index { get; init; } = -1;

    public bool Inactive { get; init; }
}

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
