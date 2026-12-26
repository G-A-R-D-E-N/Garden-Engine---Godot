using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Idles;

public static class IdleGraphs
{
    private const ushort WeaponRole = 1;
    private const ushort FurnitureRole = 2;
    private const ushort ThirdPerson = 0;

    public static string? RaceProject(IReadOnlyList<Subrecord> subrecords, bool female)
    {
        var wanted = female ? "FNAM" : "MNAM";
        var marker = "";
        var inSection = false;
        foreach (var subrecord in subrecords)
        {
            if (subrecord.Signature == "NAM3") { inSection = true; continue; }
            if (!inSection) continue;
            if (subrecord.Signature is "MNAM" or "FNAM") marker = subrecord.Signature;
            else if (subrecord.Signature == "MODL")
            {
                if (marker != wanted) continue;
                var text = Encoding.Latin1.GetString(subrecord.Bytes).Split('\0')[0];
                return text.Length > 0 ? text : null;
            }
            else if (subrecord.Signature is not ("MODT" or "MODS" or "MODC" or "MODF")) return null;
        }
        return null;
    }

    public static IReadOnlyList<string> Known(string? root, IEnumerable<string> subgraphs) =>
        root is null ? [] : [root, .. subgraphs];

    public static IReadOnlyList<string> Subgraphs(
        IReadOnlyList<RaceSubgraphRow> rows,
        IReadOnlyCollection<FormKey?> actorKeywords,
        IReadOnlyCollection<FormKey?> weaponKeywords,
        bool inFurniture,
        bool firstPerson) =>
        rows.Where(row => row.BehaviorGraph is { Length: > 0 }
                && (firstPerson || row.Perspective == ThirdPerson)
                && row.ActorKeywords.All(k => k is null || actorKeywords.Contains(k))
                && (row.Role != FurnitureRole || inFurniture)
                && (row.Role != WeaponRole || row.TargetKeywords.All(k => k is null || weaponKeywords.Contains(k))))
            .Select(row => row.BehaviorGraph!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
