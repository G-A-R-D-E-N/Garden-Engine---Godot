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

    internal static WeaponInfo Read(Func<string, string?> field, Func<string, string?> link, Func<string, double>? ammoDamage,
        Func<string, string, string?>? linkedField = null, Func<string, string, long?>? schemaFlag = null)
    {
        double D(string name) => Num(field(Prefix + name));
        var ammo = link(Prefix + "Ammo");
        var flags = Flags(field(Prefix + "Flags"));
        var timing = Coded(D, ammo, ammoDamage, flags, schemaFlag);
        var aim = link(Prefix + "AimModel");
        return new WeaponInfo(
            new WeaponCore((int)D("AnimationType"), ammo, Count(field(Prefix + "Capacity")), D("BaseDamage"), D("Reach"), D("MaxRange"), Count(field(Prefix + "ProjectileCount"))),
            timing,
            new WeaponLinks(ReadRecoil(aim, linkedField), link(Prefix + "Zoom"), link(Prefix + "OverrideProjectile"), StaggerMagnitudeRules.Read(field, Prefix + "Stagger"))
            {
                AimConeMinDegrees = ReadAimFloat(aim, "AMDL\\ConeOfFireMinAngle", linkedField),
                AimConeMaxDegrees = ReadAimFloat(aim, "AMDL\\ConeOfFireMaxAngle", linkedField),
                AimConeIronSightsMultiplier = ReadAimFloat(aim, "AMDL\\ConeOfFireIronSightsMult", linkedField),
                AimBaseStability = ReadAimFloat(aim, "AMDL\\StabilityBaseStability", linkedField),
            });
    }

    private static float? ReadAimFloat(string? aim, string path, Func<string, string, string?>? linkedField) =>
        aim is not null && float.TryParse(linkedField?.Invoke(aim, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) && value >= 0
            ? value
            : null;

    private static WeaponTiming Coded(Func<string, double> d, string? ammo, Func<string, double>? ammoDamage, uint flags, Func<string, string, long?>? schemaFlag)
    {
        var animation = new WeaponAnimationTiming(d("AnimationFireSeconds"), d("AnimationReloadSeconds"), d("AnimationAttackSeconds"));
        var performance = new WeaponPerformance(AmmoDamageOf(ammo, ammoDamage), d("Speed"), d("ActionPointCost"))
        {
            ReloadSpeed = d("ReloadSpeed"),
        };
        if (schemaFlag is null) return new WeaponTiming(new WeaponTimingInput(animation, performance, new WeaponTimingFlags()));
        var timingFlags = new WeaponTimingFlags(
            HasFlag(flags, schemaFlag, AutomaticName), HasFlag(flags, schemaFlag, NotPlayableName), HasFlag(flags, schemaFlag, HasScopeName));
        return new WeaponTiming(new WeaponTimingInput(animation, performance, timingFlags));
    }

    private static bool HasFlag(uint flags, Func<string, string, long?> schemaFlag, string name) =>
        schemaFlag("WEAP", FlagsPath + "\\" + name) is { } named && (flags & unchecked((uint)named)) != 0;

    private static double AmmoDamageOf(string? ammo, Func<string, double>? ammoDamage) =>
        ammo is null ? 0 : ammoDamage?.Invoke(ammo) ?? 0;

    private static WeaponRecoil? ReadRecoil(string? aim, Func<string, string, string?>? linkedField)
    {
        if (aim is null || linkedField is null) return null;
        string? F(string name) => linkedField(aim, "AMDL\\" + name);
        if (F("RecoilMinPerShot") is null && F("RecoilMaxPerShot") is null) return null;
        return new WeaponRecoil(Num(F("RecoilMinPerShot")), Num(F("RecoilMaxPerShot")), Num(F("RecoilHipMult")), (int)Num(F("RunawayRecoilShots")),
            new WeaponRecoilCurve(Num(F("RecoilDiminishSpringForce")), Num(F("RecoilDiminishSightsMult")), Num(F("RecoilArc")), Signed(F("RecoilArcRotate"))));
    }

    private static double Signed(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : 0;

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
