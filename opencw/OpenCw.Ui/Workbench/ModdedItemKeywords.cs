using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Workbench;

public static class ModdedItemKeywords
{
    private const byte SetFunction = 0;
    private const byte RemoveFunction = 1;
    private const byte AddFunction = 2;
    private const ushort NpcKeywordsProperty = 0;

    // Invariant: null when the item's keywords or a mod row cannot be read; mods apply in ascending OMOD priority order, filtering strictly to the item's Keywords property.
    public static bool? Has(IRecordReader reader, string itemId, IReadOnlyList<string> mods, string keyword)
    {
        var before = reader.FailureCount;
        if (RecordRows.ItemKeywords(reader, itemId) is not { } keywords) return null;
        var keywordProperty = KeywordPropertyFor(reader.Signature(itemId));
        var set = new HashSet<string>(keywords, StringComparer.OrdinalIgnoreCase);
        var ordered = ObjectModMath.SortByPriority(mods, mod =>
            byte.TryParse(reader.Scalar(mod, "OMOD\\Priority"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority)
                ? priority
                : (byte)0);
        foreach (var row in ordered.SelectMany(mod => reader.OmodProperties(mod) ?? []))
        {
            if (keywordProperty is { } expected && row.Property != expected)
                continue;
            if (row.Value1Form is not { } form)
                continue;
            var formKey = RecordKey.Format(form);
            if (row.FunctionType == SetFunction)
            {
                set.Clear();
                set.Add(formKey);
            }
            else if (row.FunctionType == RemoveFunction)
            {
                set.Remove(formKey);
            }
            else if (row.FunctionType == AddFunction)
            {
                set.Add(formKey);
            }
        }
        return reader.FailureCount == before ? set.Contains(keyword) : null;
    }

    private static ushort? KeywordPropertyFor(string? signature)
    {
        if (string.Equals(signature, "WEAP", StringComparison.OrdinalIgnoreCase))
            return WeaponProperty.Keywords;
        if (string.Equals(signature, "ARMO", StringComparison.OrdinalIgnoreCase))
            return ArmorProperty.Keywords;
        if (string.Equals(signature, "NPC_", StringComparison.OrdinalIgnoreCase))
            return NpcKeywordsProperty;
        return null;
    }
}
