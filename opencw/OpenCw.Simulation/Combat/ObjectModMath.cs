using System;
using System.Collections.Generic;
using OmodPropertyEntry = global::Radicle.Interop.OmodPropertyEntry;
using OmodValueType = global::Radicle.Interop.OmodValueType;

namespace OpenCommonwealth.Services.Combat;

public interface IObjectModRecords
{
    IReadOnlyList<OmodPropertyEntry>? Properties(string modKey);

    double? AmmoDamage(string ammoKey) => null;

    OmodModProperties? Mod(string modKey) => Properties(modKey) is { } rows ? new OmodModProperties(null, rows) : null;
}

public sealed record OmodModProperties(string? FormType, IReadOnlyList<OmodPropertyEntry> Rows);

public static class WeaponProperty
{
    public const ushort Speed = 0;
    public const ushort Reach = 1;
    public const ushort MaxRange = 3;
    public const ushort AmmoCapacity = 12;
    public const ushort Keywords = 31;
    public const ushort IsAutomatic = 25;
    public const ushort AttackDamage = 28;
    public const ushort NumProjectiles = 51;
    public const ushort HasScope = 48;
    public const ushort ZoomData = 67;
    public const ushort Ammo = 61;
    public const ushort Enchantments = 65;
    public const ushort ReloadSpeed = 76;
    public const ushort AttackActionPointCost = 79;
    public const ushort OverrideProjectile = 80;
    public const ushort AimModelMinConeDegrees = 83;
    public const ushort AimModelMaxConeDegrees = 84;
    public const ushort ActorValues = 94;
    public const ushort AimModelConeIronSightsMult = 96;
    public const ushort AimModelBaseStability = 97;
}

public static class ItemProperty
{
    public const ushort Weight = 0;
    public const ushort Value = 2;
}

public readonly record struct ItemFacts(double Weight, double Value);

public static class ObjectModMath
{
    private const uint AutomaticFlag = 1u << 15;
    private const uint HasScopeFlag = 1u << 21;

    public static double Fold(double current, IEnumerable<OmodPropertyEntry> rows, ushort property) =>
        Fold(current, rows, row => row.Property == property);

    public static double Fold(double current, IEnumerable<OmodPropertyEntry> rows, Func<OmodPropertyEntry, bool> match)
    {
        foreach (var row in rows)
            if (match(row)) current = Number(current, row);
        return current;
    }

    public static ItemFacts FoldItem(double weight, double value, IEnumerable<OmodPropertyEntry> rows, string? formType = null) =>
        new(Fold(weight, rows, row => IsItemRow(row, formType) && row.Property == ItemProperty.Weight),
            Fold(value, rows, row => IsItemRow(row, formType) && row.Property == ItemProperty.Value));

    public static IEnumerable<OmodPropertyEntry> RowsOf(IEnumerable<string> mods, IObjectModRecords? records) =>
        records is null ? [] : mods.SelectMany(mod => records.Properties(mod) ?? []);

    public static IEnumerable<OmodPropertyEntry> RowsFor(IEnumerable<string> mods, IObjectModRecords? records, string? formType) =>
        records is null ? [] : mods.SelectMany(mod => RowsOf(mod, records, formType));

    private static IEnumerable<OmodPropertyEntry> RowsOf(string mod, IObjectModRecords records, string? formType) =>
        records.Mod(mod) is { } entry && (formType is null || string.Equals(entry.FormType, formType, StringComparison.Ordinal))
            ? entry.Rows
            : [];

    private static bool IsItemRow(OmodPropertyEntry row, string? formType) =>
        string.Equals(formType, WeaponFormType, StringComparison.Ordinal) is var weapon && (weapon ? false : true)
        && row.Kind is OmodValueType.Int or OmodValueType.Float;

    public const string WeaponFormType = "1346454871";
    public const string ArmorFormType = "1330467393";

    public static WeaponInfo Apply(WeaponInfo info, IEnumerable<string> mods, IObjectModRecords records)
    {
        var modded = Apply(info, RowsOf(mods, records));
        if (modded.AmmoKey is not { } ammo || string.Equals(ammo, info.AmmoKey, StringComparison.OrdinalIgnoreCase)
            || records.AmmoDamage(ammo) is not { } damage)
            return modded;
        return modded with { Timing = modded.Timing with { Performance = modded.Timing.Performance with { AmmoDamage = damage } } };
    }

    public static WeaponInfo Apply(WeaponInfo info, IEnumerable<OmodPropertyEntry> rows)
    {
        foreach (var row in rows)
        {
            info = row.Property switch
            {
                WeaponProperty.AttackDamage => info with { Core = info.Core with { BaseDamage = Number(info.BaseDamage, row) } },
                WeaponProperty.Reach => info with { Core = info.Core with { Reach = Number(info.Reach, row) } },
                WeaponProperty.MaxRange => info with { Core = info.Core with { MaxRange = Number(info.MaxRange, row) } },
                WeaponProperty.AmmoCapacity => info with { Core = info.Core with { Capacity = ToInt(Number(info.Capacity, row)) } },
                WeaponProperty.NumProjectiles => info with { Core = info.Core with { ProjectileCount = ToInt(Number(info.ProjectileCount, row)) } },
                WeaponProperty.IsAutomatic when row.Kind == OmodValueType.Bool => info with { Timing = info.Timing with { Flags = info.Timing.Flags with { Automatic = Flag(info.Automatic, row) } } },
                WeaponProperty.HasScope when row.Kind == OmodValueType.Bool => info with { Timing = info.Timing with { Flags = info.Timing.Flags with { HasScope = Flag(info.HasScope, row) } } },
                WeaponProperty.ZoomData when row.Form is { } zoom && row.FunctionType == 0 => info with { Links = info.Links with { ZoomKey = zoom.ToString() } },
                _ => ApplyHandling(info, row),
            };
        }
        return info;
    }

    private static WeaponInfo ApplyHandling(WeaponInfo info, OmodPropertyEntry row) => row.Property switch
    {
        WeaponProperty.Speed => Performance(info, info.Timing.Performance with { Speed = Number(info.Speed, row) }),
        WeaponProperty.ReloadSpeed => Performance(info, info.Timing.Performance with { ReloadSpeed = Number(info.Timing.Performance.ReloadSpeed, row) }),
        WeaponProperty.AttackActionPointCost => Performance(info, info.Timing.Performance with { ActionPointCost = Number(info.ActionPointCost, row) }),
        WeaponProperty.Ammo when row.Form is { } ammo && row.FunctionType == 0 => info with { Core = info.Core with { AmmoKey = ammo.ToString() } },
        WeaponProperty.OverrideProjectile when row.Form is { } projectile && row.FunctionType == 0 => info with { Links = info.Links with { ProjectileKey = projectile.ToString() } },
        WeaponProperty.Enchantments when row.Form is not null && row.FunctionType is 0 or 2 => info with { Links = info.Links with { Enchantments = Listed(info.Links.Enchantments, row) } },
        WeaponProperty.Keywords when row.Form is not null && row.FunctionType is 0 or 2 => info with { Links = info.Links with { Keywords = Listed(info.Links.Keywords, row) } },
        WeaponProperty.ActorValues when row.Form is { } actorValue && row.FloatValue is { } amount && row.FunctionType == 2 => info with
        {
            Links = info.Links with { ActorValues = [.. info.Links.ActorValues, (actorValue.ToString(), amount)] },
        },
        WeaponProperty.AimModelMinConeDegrees => info with { Links = info.Links with { AimConeMinDegrees = ModFloat(info.AimConeMinDegrees, row) } },
        WeaponProperty.AimModelMaxConeDegrees => info with { Links = info.Links with { AimConeMaxDegrees = ModFloat(info.AimConeMaxDegrees, row) } },
        WeaponProperty.AimModelConeIronSightsMult => info with { Links = info.Links with { AimConeIronSightsMultiplier = ModFloat(info.AimConeIronSightsMultiplier, row) } },
        WeaponProperty.AimModelBaseStability => info with { Links = info.Links with { AimBaseStability = ModFloat(info.AimBaseStability, row) } },
        _ => info,
    };

    private static float? ModFloat(float? current, OmodPropertyEntry row)
    {
        if (current is not { } value && row.FunctionType != 0)
            return null;
        var next = Number(current ?? 0.0, row);
        return double.IsFinite(next) ? (float)next : current;
    }

    private static IReadOnlyList<string> Listed(IReadOnlyList<string> current, OmodPropertyEntry row) =>
        row.FunctionType == 0 ? [row.Form!.Value.ToString()] : [.. current, row.Form!.Value.ToString()];

    private static WeaponInfo Performance(WeaponInfo info, WeaponPerformance performance) =>
        info with { Timing = info.Timing with { Performance = performance } };

    private static double Number(double current, OmodPropertyEntry row)
    {
        double value;
        if (row.Kind == OmodValueType.Int)
        {
            if (row.IntValue is not { } intValue) return current;
            value = intValue;
            if (row.FunctionType == 1) return current;
        }
        else if (row.Kind == OmodValueType.Float)
        {
            if (row.FloatValue is not { } floatValue) return current;
            if (row.FunctionType == 0) return Clean(floatValue);
            if (!float.IsFinite(floatValue)) return current;
            value = floatValue;
            if (row.FunctionType == 1) return Clean(current * (1 + value));
        }
        else
        {
            return current;
        }
        if (row.FunctionType == 0) return Clean(value);
        if (row.FunctionType == 2) return Clean(current + value);
        return current;
    }

    private static int ToInt(double v) => double.IsFinite(v) && v > 0 ? (int)Math.Min(int.MaxValue, Math.Round(v, MidpointRounding.AwayFromZero)) : 0;

    private static double Clean(double v) => double.IsFinite(v) ? Math.Max(0, v) : 0;

    private static bool Flag(bool current, OmodPropertyEntry row)
    {
        var on = row.BoolValue == true;
        return row.FunctionType switch { 0 => on, 1 => current && on, 2 => current || on, _ => current };
    }

    private static uint Flag(uint flags, uint bit, OmodPropertyEntry row)
    {
        var on = row.BoolValue == true;
        var now = (flags & bit) != 0;
        var next = row.FunctionType switch { 0 => on, 1 => now && on, 2 => now || on, _ => now };
        return next ? flags | bit : flags & ~bit;
    }
}
