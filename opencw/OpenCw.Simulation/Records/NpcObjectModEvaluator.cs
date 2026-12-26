using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OmodPropertyEntry = global::Radicle.Interop.OmodPropertyEntry;

namespace OpenCommonwealth.Services.Ui.Records;

public static class NpcOmodProperty
{
    public const ushort Keywords = 0;
    public const ushort ForcedInventory = 1;
    public const ushort XpOffset = 2;
    public const ushort Enchantments = 3;
    public const ushort ColorRemappingIndex = 4;
    public const ushort MaterialSwaps = 5;
}

public sealed record NpcOmodResult
{
    public IReadOnlyList<string> Keywords { get; init; } = [];
    public IReadOnlyList<string> ForcedInventory { get; init; } = [];
    public double XpOffset { get; init; }
    public IReadOnlyList<string> Enchantments { get; init; } = [];
    public float? ColorRemappingIndex { get; init; }
    public IReadOnlyList<string> MaterialSwaps { get; init; } = [];
}

public static class NpcObjectModEvaluator
{
    public static NpcOmodResult Apply(NpcOmodResult basis, IEnumerable<OmodPropertyEntry> rows, int rank = 1) =>
        Apply(basis, rows.Select(row => new RankedOmodRow(row, rank)));

    public static NpcOmodResult Apply(NpcOmodResult basis, IEnumerable<RankedOmodRow> rows)
    {
        var current = basis;
        foreach (var entry in rows)
        {
            var row = entry.Row;
            var rank = entry.Rank;
            if (row.Property == NpcOmodProperty.Keywords)
            {
                current = current with { Keywords = ObjectModMath.ApplyFormList(current.Keywords, row) };
            }
            else if (row.Property == NpcOmodProperty.ForcedInventory)
            {
                current = current with { ForcedInventory = ObjectModMath.ApplyFormList(current.ForcedInventory, row) };
            }
            else if (row.Property == NpcOmodProperty.XpOffset)
            {
                current = current with { XpOffset = ObjectModMath.ApplySignedNumeric(current.XpOffset, basis.XpOffset, row, rank) };
            }
            else if (row.Property == NpcOmodProperty.Enchantments)
            {
                current = current with { Enchantments = ObjectModMath.ApplyFormList(current.Enchantments, row) };
            }
            else if (row.Property == NpcOmodProperty.ColorRemappingIndex)
            {
                var next = ObjectModMath.ApplyNumeric(current.ColorRemappingIndex ?? 0, basis.ColorRemappingIndex ?? 0, row, rank);
                current = current with { ColorRemappingIndex = double.IsFinite(next) ? (float)next : current.ColorRemappingIndex };
            }
            else if (row.Property == NpcOmodProperty.MaterialSwaps)
            {
                current = current with { MaterialSwaps = ObjectModMath.ApplyFormList(current.MaterialSwaps, row) };
            }
        }
        return current;
    }
}
