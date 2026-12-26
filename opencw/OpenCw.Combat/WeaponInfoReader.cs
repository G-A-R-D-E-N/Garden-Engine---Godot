using System;
using System.Globalization;

namespace OpenCommonwealth.Services.Combat
{
internal static class WeaponInfoReader
{
    private const string Prefix = "WEAP\\";
    private const string FlagsPath = "WEAP\\Flags";
    internal const string AutomaticName = "Automatic";
    internal const string NotPlayableName = "Not Playable";
    internal const string HasScopeName = "Has Scope";
    internal const string CritEffectOnDeathName = "Crit Effect - on Death";
    internal const string ChargingReloadName = "Charging Reload";
    internal const string ChargingAttackName = "Charging Attack";
    internal const string HoldInputToPowerName = "Hold Input To Power";
    internal const string BoltActionName = "Bolt Action";
    private const string ProjectileFlagsPath = "PROJ\\Flags";
    private const string GravityFlagName = "Gravity";
    private const string ProximityFlagName = "Proximity";
    private const string TimerFlagName = "Timer";
    private const string ExplosiveFlagName = "Explosive";

    internal static WeaponInfo Read(Func<string, string?> field, Func<string, string?> link, Func<string, double>? ammoDamage,
        Func<string, string, string?>? linkedField = null, Func<string, string, long?>? schemaFlag = null)
    {
        double D(string name) => Num(field(Prefix + name));
        double? Opt(string name) => Optional(field(Prefix + name));
        var ammo = link(Prefix + "Ammo");
        var flags = Flags(field(Prefix + "Flags"));
        var timing = Coded(D, Opt, ammo, ammoDamage, flags, schemaFlag);
        var aim = link(Prefix + "AimModel");
        var aimData = ReadAimModel(aim, linkedField);
        var zoom = link(Prefix + "Zoom");
        var overrideProjectile = link(Prefix + "OverrideProjectile");
        var resolvedProjectileKey = !string.IsNullOrWhiteSpace(overrideProjectile)
            ? overrideProjectile
            : ammo is not null && linkedField is not null ? linkedField(ammo, "AMMO\\Projectile") : null;
        return new WeaponInfo(
            new WeaponCore((int)D("AnimationType"), ammo, Count(field(Prefix + "Capacity")), D("BaseDamage"), D("Reach"), D("MaxRange"), Count(field(Prefix + "ProjectileCount")))
            {
                SecondaryDamage = D("SecondaryDamage"),
                MinRange = Optional(field(Prefix + "MinRange")),
                OutOfRangeDamageMult = Optional(field(Prefix + "OutOfRangeDamageMult")),
                Weight = D("Weight"),
                Value = D("Value"),
            },
            timing,
            new WeaponLinks(aimData?.Recoil, zoom, overrideProjectile, StaggerMagnitudeRules.Read(field, Prefix + "Stagger"))
            {
                AimModelKey = aim,
                AimConeMinDegrees = aimData?.ConeMinDegrees,
                AimConeMaxDegrees = aimData?.ConeMaxDegrees,
                AimConeIncreasePerShot = aimData?.ConeIncreasePerShot,
                AimConeDecreasePerSec = aimData?.ConeDecreasePerSec,
                AimConeDecreaseDelayMs = aimData?.ConeDecreaseDelayMs,
                AimConeSneakMult = aimData?.ConeSneakMult,
                AimConeIronSightsMultiplier = aimData?.ConeIronSightsMultiplier,
                AimBaseStability = aimData?.BaseStability,
                ZoomFovMultiplier = ReadAimFloat(zoom, "ZOOM\\FOVMultiplier", linkedField),
                ZoomCameraOffsetX = ReadSignedAimFloat(zoom, "ZOOM\\CameraOffsetX", linkedField),
                ZoomCameraOffsetY = ReadSignedAimFloat(zoom, "ZOOM\\CameraOffsetY", linkedField),
                ZoomCameraOffsetZ = ReadSignedAimFloat(zoom, "ZOOM\\CameraOffsetZ", linkedField),
                ZoomImageSpaceModifierKey = zoom is not null ? linkedField?.Invoke(zoom, "ZOOM\\ImageSpaceModifier") : null,
                AccuracyBonus = (byte)Math.Clamp(D("AccuracyBonus"), 0, byte.MaxValue),
                Projectile = ReadProjectile(resolvedProjectileKey, linkedField, schemaFlag),
                CritEffectKey = link(Prefix + "CritEffect"),
            });
    }

    internal static WeaponAimModelData? ReadAimModel(string? aim, Func<string, string, string?>? linkedField)
    {
        if (string.IsNullOrWhiteSpace(aim) || linkedField is null) return null;
        return new WeaponAimModelData(
            ReadRecoil(aim, linkedField),
            ReadAimFloat(aim, "AMDL\\ConeOfFireMinAngle", linkedField),
            ReadAimFloat(aim, "AMDL\\ConeOfFireMaxAngle", linkedField),
            ReadAimFloat(aim, "AMDL\\ConeOfFireIncreasePerShot", linkedField),
            ReadAimFloat(aim, "AMDL\\ConeOfFireDecreasePerSec", linkedField),
            ReadAimFloat(aim, "AMDL\\ConeOfFireDecreaseDelayMs", linkedField),
            ReadAimFloat(aim, "AMDL\\ConeOfFireSneakMult", linkedField),
            ReadAimFloat(aim, "AMDL\\ConeOfFireIronSightsMult", linkedField),
            ReadAimFloat(aim, "AMDL\\StabilityBaseStability", linkedField));
    }

    private static float? ReadAimFloat(string? aim, string path, Func<string, string, string?>? linkedField) =>
        aim is not null && float.TryParse(linkedField?.Invoke(aim, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) && value >= 0
            ? value
            : null;

    private static float? ReadSignedAimFloat(string? aim, string path, Func<string, string, string?>? linkedField) =>
        aim is not null && float.TryParse(linkedField?.Invoke(aim, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value)
            ? value
            : null;

    private static WeaponTiming Coded(Func<string, double> d, Func<string, double?> opt, string? ammo, Func<string, double>? ammoDamage, uint flags, Func<string, string, long?>? schemaFlag)
    {
        var animation = new WeaponAnimationTiming(d("AnimationFireSeconds"), d("AnimationReloadSeconds"), d("AnimationAttackSeconds"))
        {
            AttackDelaySeconds = d("AttackDelay"),
        };
        var critMult = opt("CritDamageMult") is { } cm && cm > 0 ? cm : 1.0;
        var critCharge = opt("CritChargeBonus") ?? 0.0;
        var performance = new WeaponPerformance(AmmoDamageOf(ammo, ammoDamage), d("Speed"), d("ActionPointCost"))
        {
            ReloadSpeed = d("ReloadSpeed"),
            CriticalDamageMult = critMult,
            CriticalChargeBonus = critCharge,
        };
        if (schemaFlag is null) return new WeaponTiming(new WeaponTimingInput(animation, performance, new WeaponTimingFlags()));
        var timingFlags = new WeaponTimingFlags(
            HasFlag(flags, schemaFlag, AutomaticName),
            HasFlag(flags, schemaFlag, NotPlayableName),
            HasFlag(flags, schemaFlag, HasScopeName),
            HasFlag(flags, schemaFlag, CritEffectOnDeathName))
        {
            ChargingReload = HasFlag(flags, schemaFlag, ChargingReloadName),
            ChargingAttack = HasFlag(flags, schemaFlag, ChargingAttackName),
            HoldInputToPower = HasFlag(flags, schemaFlag, HoldInputToPowerName),
            BoltAction = HasFlag(flags, schemaFlag, BoltActionName),
        };
        return new WeaponTiming(new WeaponTimingInput(animation, performance, timingFlags));
    }

    private static bool HasFlag(uint flags, Func<string, string, long?> schemaFlag, string name) =>
        schemaFlag("WEAP", FlagsPath + "\\" + name) is { } named && (flags & unchecked((uint)named)) != 0;

    private static double AmmoDamageOf(string? ammo, Func<string, double>? ammoDamage) =>
        ammo is null ? 0 : ammoDamage?.Invoke(ammo) ?? 0;

    private static ProjectileInfo? ReadProjectile(string? projectileKey, Func<string, string, string?>? linkedField, Func<string, string, long?>? schemaFlag = null)
    {
        if (string.IsNullOrWhiteSpace(projectileKey) || linkedField is null) return null;
        string? F(string name) => linkedField(projectileKey, "PROJ\\" + name);
        if (F("Type") is null && F("Speed") is null && F("Range") is null) return null;
        var speed = (float)Num(F("Speed"));
        var gravity = (float)Num(F("Gravity"));
        var range = (float)Num(F("Range"));
        var lifetime = (float)Num(F("Lifetime"));
        var force = (float)Num(F("Force"));
        var collisionRadius = (float)Num(F("CollisionRadius"));
        var proximity = (float)Num(F("ExplosionProximity"));
        var timer = (float)Num(F("ExplosionTimer"));
        var type = Flags(F("Type"));
        var flags = Flags(F("Flags"));
        var explosion = F("ExplosionType");
        var model = F("Model");
        var coneSpread = (float)Num(F("ConeSpread"));
        uint Mask(string name) => schemaFlag?.Invoke("PROJ", ProjectileFlagsPath + "\\" + name) is { } m ? unchecked((uint)m) : 0u;
        var gravityMask = Mask(GravityFlagName);
        var proximityMask = Mask(ProximityFlagName);
        var timerMask = Mask(TimerFlagName);
        var explosiveMask = Mask(ExplosiveFlagName);
        return new ProjectileInfo(
            projectileKey,
            new ProjectileMotion(speed, gravity, range, lifetime),
            new ProjectilePayload(force, collisionRadius, proximity, timer),
            new ProjectileMine(type, flags, string.IsNullOrWhiteSpace(explosion) ? null : explosion, string.IsNullOrWhiteSpace(model) ? null : model))
        {
            HasGravity = gravityMask != 0 ? ProjectileFlagMasks.Has(flags, gravityMask) : gravity > 0f,
            HasProximity = proximityMask != 0 ? ProjectileFlagMasks.Has(flags, proximityMask) : proximity > 0f,
            HasTimer = timerMask != 0 ? ProjectileFlagMasks.Has(flags, timerMask) : timer > 0f,
            HasExplosionFlag = explosiveMask != 0 ? ProjectileFlagMasks.Has(flags, explosiveMask) : !string.IsNullOrWhiteSpace(explosion),
            ConeSpread = coneSpread,
        };
    }

    private static WeaponRecoil? ReadRecoil(string? aim, Func<string, string, string?>? linkedField)
    {
        if (aim is null || linkedField is null) return null;
        string? F(string name) => linkedField(aim, "AMDL\\" + name);
        if (F("RecoilMinPerShot") is null && F("RecoilMaxPerShot") is null) return null;
        return new WeaponRecoil(Num(F("RecoilMinPerShot")), Num(F("RecoilMaxPerShot")), Num(F("RecoilHipMult")), (int)Num(F("RunawayRecoilShots")),
            new WeaponRecoilCurve(Num(F("RecoilDiminishSpringForce")), Num(F("RecoilDiminishSightsMult")), Num(F("RecoilArc")), Signed(F("RecoilArcRotate"))));
    }

    private static double? Optional(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;

    private static double Signed(string? text) => Optional(text) ?? 0;

    private static double Num(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v >= 0 ? v : 0;

    private static uint Flags(string? text)
    {
        if (uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unsigned)) return unsigned;
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var signed)) return unchecked((uint)signed);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) && value >= 0 && value <= uint.MaxValue
            ? (uint)value
            : 0u;
    }

    private static int Count(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v > 0
            ? (int)Math.Min(int.MaxValue, Math.Ceiling(v))
            : 0;
}
}
