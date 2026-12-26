using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth.Services.Ui.Workbench;

// Constraint: fails closed; null means unknown (not a MISC item or unreadable), an empty list means it yields nothing.
public static class ScrapYield
{
    private const string MiscSignature = "MISC";
    public const string ObjectPath = RecordItems.ScrapObjectPath;
    public const string CountPath = RecordItems.ScrapCountPath;

    public static IReadOnlyList<WorkshopMaterial>? Of(IRecordReader reader, string itemId)
    {
        if (reader.Signature(itemId) != MiscSignature || RecordRows.Components(reader, itemId, ObjectPath, CountPath) is not { } parts) return null;
        var materials = FromParts(reader, parts.Where(part => part.Count > 0), out var oversized);
        return oversized ? null : materials;
    }

    internal static WorkshopMaterial[] FromParts(IRecordReader reader, IEnumerable<ComponentPart> parts, out bool oversized)
    {
        oversized = false;
        var materials = new List<WorkshopMaterial>();
        foreach (var group in parts.GroupBy(part => part.Id, StringComparer.OrdinalIgnoreCase))
        {
            var total = group.Sum(part => (long)part.Count);
            oversized |= total > int.MaxValue;
            materials.Add(new(group.Key, reader.Name(group.Key) ?? reader.EditorId(group.Key) ?? group.Key, (int)Math.Min(total, int.MaxValue)));
        }
        return materials.ToArray();
    }

    public static Dictionary<string, int>? PerComponent(IRecordReader reader, string itemId)
    {
        if (reader.Signature(itemId) != MiscSignature) return null;
        var parts = Of(reader, itemId) ?? throw new InvalidOperationException($"the components of {itemId} cannot be read");
        return parts.ToDictionary(part => part.Id, part => part.Needed, StringComparer.OrdinalIgnoreCase);
    }
}
