using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public static class InventoryCategories
{
    public const string Junk = "Junk";
    public const string Mods = "Mods";
    public const string LooseModPath = RecordItems.LooseModPath;

    public static readonly string[] Order = ["Weapons", "Apparel", "Aid", "Misc", Junk, Mods, "Ammo"];

    public static string Of(string? signature, IRecordReader? reader, string id) =>
        RecordItems.CategoryOf(reader, id, signature);

    public static IReadOnlyList<ItemStat>? Components(IRecordReader reader, string id) =>
        RecordRows.Components(reader, id, ScrapYield.ObjectPath, ScrapYield.CountPath) is { } parts
            ? ScrapYield.FromParts(reader, parts.Where(part => part.Count > 0), out _).Select(part => new ItemStat(part.Name, part.Needed)).ToArray()
            : null;

    public static IReadOnlyList<JunkComponent>? JunkComponents(IRecordReader reader, string id) =>
        RecordRows.Components(reader, id, ScrapYield.ObjectPath, ScrapYield.CountPath) is { } parts
            ? ScrapYield.FromParts(reader, parts.Where(part => part.Count > 0), out _).Select(part => new JunkComponent(part.Id, part.Name, part.Needed)).ToArray()
            : null;

    public static IReadOnlyList<string> Sorted(IEnumerable<string> categories) =>
        categories.Distinct()
            .OrderBy(category => Array.IndexOf(Order, category) is var index and >= 0 ? index : Order.Length)
            .ThenBy(category => category, StringComparer.Ordinal)
            .ToArray();
}
