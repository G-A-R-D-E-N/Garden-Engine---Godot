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
    public const string LooseModPath = "OMOD\\LooseMod";

    public static readonly string[] Order = ["Weapons", "Apparel", "Aid", "Misc", Junk, Mods, "Ammo"];

    private static readonly ConditionalWeakTable<IRecordReader, HashSet<string>> LooseModsByReader = new();

    public static string Of(string? signature, IRecordReader? reader, string id)
    {
        if (signature != "MISC" || reader is null) return ItemRecordTypes.Category(signature);
        if (LooseMods(reader).Contains(id)) return Mods;
        return Components(reader, id) is { Count: > 0 } ? Junk : ItemRecordTypes.Category(signature);
    }

    public static IReadOnlyList<ItemStat>? Components(IRecordReader reader, string id) =>
        RecordRows.Components(reader, id, ScrapYield.ObjectPath, ScrapYield.CountPath) is { } parts
            ? ScrapYield.FromParts(reader, parts.Where(part => part.Count > 0), out _).Select(part => new ItemStat(part.Name, part.Needed)).ToArray()
            : null;

    public static IReadOnlyList<string> Sorted(IEnumerable<string> categories) =>
        categories.Distinct()
            .OrderBy(category => Array.IndexOf(Order, category) is var index and >= 0 ? index : Order.Length)
            .ThenBy(category => category, StringComparer.Ordinal)
            .ToArray();

    private static HashSet<string> LooseMods(IRecordReader reader) =>
        LooseModsByReader.GetValue(reader, static source =>
        {
            var mods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in source.Winners("OMOD"))
                if (RecordRows.Format(source.Scalar(mod, LooseModPath)) is { } loose)
                    mods.Add(loose);
            return mods;
        });
}
