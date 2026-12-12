using System;
using System.Collections.Generic;
using OmodPropertyEntry = global::Radicle.Interop.OmodPropertyEntry;
using OmodValueType = global::Radicle.Interop.OmodValueType;

namespace OpenCommonwealth.Services.Combat;

public interface IObjectModRecords
{
    IReadOnlyList<OmodPropertyEntry>? Properties(string modKey);

    OmodModProperties? Mod(string modKey) => Properties(modKey) is { } rows ? new OmodModProperties(null, rows) : null;
}

public sealed record OmodModProperties(string? FormType, IReadOnlyList<OmodPropertyEntry> Rows);

public static class WeaponProperty
{
    public const ushort Reach = 1;
    public const ushort MaxRange = 3;
    public const ushort AmmoCapacity = 12;
    public const ushort IsAutomatic = 25;
    public const ushort AttackDamage = 28;
    public const ushort NumProjectiles = 51;
    public const ushort HasScope = 48;
    public const ushort ZoomData = 67;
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

    public static WeaponInfo Apply(WeaponInfo info, IEnumerable<OmodPropertyEntry> rows)
    {
        foreach (var row in rows)
        {
            info = row.Property switch
            {
                WeaponProperty.AttackDamage => info with { BaseDamage = Number(info.BaseDamage, row) },
                WeaponProperty.Reach => info with { Reach = Number(info.Reach, row) },
                WeaponProperty.MaxRange => info with { MaxRange = Number(info.MaxRange, row) },
                WeaponProperty.AmmoCapacity => info with { Capacity = ToInt(Number(info.Capacity, row)) },
                WeaponProperty.NumProjectiles => info with { ProjectileCount = ToInt(Number(info.ProjectileCount, row)) },
                WeaponProperty.IsAutomatic when row.Kind == OmodValueType.Bool => info with { Flags = Flag(info.Flags, AutomaticFlag, row) },
                WeaponProperty.HasScope when row.Kind == OmodValueType.Bool => info with { Flags = Flag(info.Flags, HasScopeFlag, row) },
                WeaponProperty.ZoomData when row.Form is { } zoom && row.FunctionType == 0 => info with { ZoomKey = zoom.ToString() },
                _ => info,
            };
        }
        return info;
    }

    private static double Number(double current, OmodPropertyEntry row)
    {
        double value;
        switch (row.Kind)
        {
            case OmodValueType.Int:
                value = row.IntValue!.Value;
                if (row.FunctionType == 1) return current;
                break;
            case OmodValueType.Float:
                value = row.FloatValue!.Value;
                if (row.FunctionType == 1) return Clean(current * (1 + value));
                break;
            default:
                return current;
        }
        return row.FunctionType switch { 0 => Clean(value), 2 => Clean(current + value), _ => current };
    }

    private static int ToInt(double v) => (int)Math.Min(int.MaxValue, Math.Round(v, MidpointRounding.AwayFromZero));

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
