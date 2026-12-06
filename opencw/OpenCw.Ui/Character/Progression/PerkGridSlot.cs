using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCommonwealth.Services.Ui.Character;

public readonly record struct PerkSlot(int Column, int Amount);

public static class PerkGridSlot
{
    private const int GreaterThan = 2;
    private const int GreaterOrEqual = 3;

    private static readonly ushort?[] ValueFunctions =
        new[] { "GetBaseValue", "GetPermanentValue" }.Select(name => RadicleConditionFunctions.Id(name)).ToArray();

    public static PerkSlot? Read(IRecordReader reader, string perkId)
    {
        var id = RecordKey.TryParse(perkId, out _, out _) ? perkId : reader.FindEditorId(perkId, "PERK");
        if (id is null || reader.Signature(id) != "PERK" || reader.Conditions(id) is not { } rows)
            return null;
        return From(rows, PlayerSpecialRows.Ids.Select(name => reader.FindEditorId(name, "AVIF")).ToArray());
    }

    public static PerkSlot? From(IEnumerable<RecordCondition> rows, string?[] specialKeys)
    {
        foreach (var row in rows)
        {
            if (Array.IndexOf(ValueFunctions, (ushort?)row.Row.Function) < 0)
                continue;
            var key = row.Param1 is { } special ? RecordKey.Format(special) : null;
            var column = key is null ? -1 : Array.FindIndex(specialKeys, known => string.Equals(known, key, StringComparison.OrdinalIgnoreCase));
            var op = (row.Row.FlagsByte >> 5) & 7;
            var needed = BitConverter.Int32BitsToSingle(unchecked((int)row.Row.ComparisonRaw));
            if (column < 0 || !float.IsFinite(needed))
                return null;
            return new PerkSlot(column, op is GreaterThan or GreaterOrEqual ? (int)Math.Round(needed) : 0);
        }
        return null;
    }
}
