using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth.Services.Ui.Workbench;

public sealed record ScrapRules(Func<double?> CountMultiplier, Func<string, double?> Global, Func<string, ItemState, bool> Equipped);

public sealed record ScrapPreview(IReadOnlyList<WorkshopMaterial> Yield, string Refusal)
{
    public string Question { get; init; } = string.Empty;

    public static ScrapPreview Refused(string reason) => new([], reason);
}

// Constraint: fails closed; null means the yield is unknown and nothing may be destroyed.
public static class ItemScrap
{
    private const string ListSignature = "FLST";
    private const string ListItemsPath = "FLST\\Items";
    private const string ComponentSignature = "CMPO";
    private const string ScalarPath = "CMPO\\ModScrapScalar";
    private const string UnscrappableKeyword = "UnscrappableObject";
    private const byte RemoveFunction = 1;

    public static bool? Unscrappable(IRecordReader reader, string itemId, IReadOnlyList<string> mods)
    {
        var before = reader.FailureCount;
        if (reader.FindEditorId(UnscrappableKeyword, "KYWD") is not { } keyword) return reader.FailureCount == before ? false : null;
        if (RecordRows.ItemKeywords(reader, itemId) is not { } keywords) return null;
        var found = keywords.Contains(keyword, StringComparer.OrdinalIgnoreCase);
        // Mods apply in order: a later row can take back what an earlier one added.
        foreach (var row in mods.SelectMany(mod => reader.OmodProperties(mod) ?? []))
            if (row.Value1Form is { } form && string.Equals(RecordKey.Format(form), keyword, StringComparison.OrdinalIgnoreCase))
                found = row.FunctionType != RemoveFunction;
        return reader.FailureCount == before ? found : null;
    }

    public static IReadOnlyList<WorkshopMaterial>? Yield(IRecordReader reader, string itemId, IReadOnlyList<string> mods, double multiplier, Func<string, double?> global)
    {
        var before = reader.FailureCount;
        if (Parts(reader, itemId, mods) is not { } parts) return null;
        var yields = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var (component, count) in parts)
        {
            var amount = Math.Floor(count * multiplier);
            var output = component;
            if (reader.Signature(component) == ComponentSignature)
            {
                if (RecordRows.Link(reader, component, ScalarPath) is { } scalar)
                {
                    if (global(scalar) is not { } value) return null;
                    amount = Math.Floor(amount * value);
                }
                output = RecordRows.Link(reader, component, RecordRows.ComponentScrapItemPath) ?? component;
            }
            if (amount >= 1) yields[output] = yields.GetValueOrDefault(output) + (long)amount;
        }
        if (reader.FailureCount != before) return null;
        return yields.Select(pair => new WorkshopMaterial(pair.Key, reader.Name(pair.Key) ?? reader.EditorId(pair.Key) ?? pair.Key, (int)Math.Min(pair.Value, int.MaxValue))).ToArray();
    }

    private static Dictionary<string, long>? Parts(IRecordReader reader, string itemId, IReadOnlyList<string> mods)
    {
        var sums = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var wanted = new HashSet<string>(mods, StringComparer.OrdinalIgnoreCase);
        var listed = false;
        foreach (var recipe in reader.Winners("COBJ"))
        {
            if (RecordRows.RecipeHeader(reader, recipe) is not { } header) continue;
            if (!wanted.Remove(header.Created))
            {
                if (listed || reader.Signature(header.Created) != ListSignature
                    || reader.List(header.Created, ListItemsPath)?.Any(row => string.Equals(RecordRows.Format(row), itemId, StringComparison.OrdinalIgnoreCase)) != true) continue;
                listed = true;
            }
            if (RecordRows.Components(reader, recipe, RecordRows.RecipeComponentObjectPath, RecordRows.RecipeComponentCountPath) is not { } components) return null;
            foreach (var part in components) sums[part.Id] = sums.GetValueOrDefault(part.Id) + part.Count;
        }
        return sums;
    }
}
