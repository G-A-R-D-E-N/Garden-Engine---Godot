using System;
using System.Globalization;

namespace OpenCommonwealth.Core.Mods;

public enum HolsteredWeaponSlot
{
    Hidden = 0,
    HipRight = 1,
    HipLeft = 2,
    BackRifle = 3,
    BackHeavy = 4,
    BackMelee = 5,
}

/// <summary>
/// Native Classic Holstered Weapons (CHW) configuration and attachment-slot resolver
/// for displaying sheathed weapons on characters.
/// </summary>
public sealed record HolsteredWeaponConfig(
    bool Enabled = true,
    bool ShowInPowerArmor = false,
    bool ShowOnNpcs = true,
    double Scale = 1.0,
    double OffsetX = 0.0,
    double OffsetY = 0.0,
    double OffsetZ = 0.0)
{
    public const string SettingId = "gameplay.classic_holstered_weapons";

    public static HolsteredWeaponConfig Default { get; } = new();

    public HolsteredWeaponSlot ResolveSlot(string? weaponCategory, bool isWeaponDrawn, bool inPowerArmor)
    {
        if (!Enabled || isWeaponDrawn || (inPowerArmor && !ShowInPowerArmor) || string.IsNullOrWhiteSpace(weaponCategory))
            return HolsteredWeaponSlot.Hidden;

        return weaponCategory.Trim().ToUpperInvariant() switch
        {
            "PISTOL" or "ONEHANDPISTOL" or "REVOLVER" => HolsteredWeaponSlot.HipRight,
            "MELEE1H" or "ONEHANDMELEE" or "DAGGER" or "KNIFE" => HolsteredWeaponSlot.HipLeft,
            "MELEE2H" or "TWOHANDMELEE" => HolsteredWeaponSlot.BackMelee,
            "HEAVY" or "HEAVYWEAPON" or "MINIGUN" or "LAUNCHER" => HolsteredWeaponSlot.BackHeavy,
            "RIFLE" or "SHOTGUN" or "SMG" or "AUTOMATIC" or "SNIPER" => HolsteredWeaponSlot.BackRifle,
            _ => HolsteredWeaponSlot.BackRifle,
        };
    }

    public static HolsteredWeaponConfig ParseIni(string? iniText)
    {
        var cfg = Default;
        if (string.IsNullOrWhiteSpace(iniText))
            return cfg;

        foreach (var rawLine in iniText.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] is ';' or '#' or '[')
                continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;

            var key = line[..eq].Trim();
            var val = line[(eq + 1)..].Trim();

            if (key.Equals("EnableWeaponDisplay", StringComparison.OrdinalIgnoreCase) || key.Equals("bEnabled", StringComparison.OrdinalIgnoreCase))
                cfg = cfg with { Enabled = ParseBool(val, cfg.Enabled) };
            else if (key.Equals("ShowInPowerArmor", StringComparison.OrdinalIgnoreCase) || key.Equals("bShowInPowerArmor", StringComparison.OrdinalIgnoreCase))
                cfg = cfg with { ShowInPowerArmor = ParseBool(val, cfg.ShowInPowerArmor) };
            else if (key.Equals("ShowOnNPCs", StringComparison.OrdinalIgnoreCase) || key.Equals("bShowOnNPCs", StringComparison.OrdinalIgnoreCase))
                cfg = cfg with { ShowOnNpcs = ParseBool(val, cfg.ShowOnNpcs) };
            else if (key.Equals("fScale", StringComparison.OrdinalIgnoreCase) && double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0)
                cfg = cfg with { Scale = Math.Clamp(s, 0.25, 3.0) };
            else if (key.Equals("fOffsetX", StringComparison.OrdinalIgnoreCase) && double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var ox))
                cfg = cfg with { OffsetX = ox };
            else if (key.Equals("fOffsetY", StringComparison.OrdinalIgnoreCase) && double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var oy))
                cfg = cfg with { OffsetY = oy };
            else if (key.Equals("fOffsetZ", StringComparison.OrdinalIgnoreCase) && double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var oz))
                cfg = cfg with { OffsetZ = oz };
        }

        return cfg;
    }

    private static bool ParseBool(string value, bool fallback) => value.Trim().ToLowerInvariant() switch
    {
        "1" or "true" or "yes" or "on" => true,
        "0" or "false" or "no" or "off" => false,
        _ => fallback,
    };
}
