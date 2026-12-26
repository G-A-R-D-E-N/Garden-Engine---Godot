using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Ui.Records;

public static class ActorFootstepSets
{
    public static string? Of(IRecordReader reader, string? npc, string race, IEnumerable<string> worn)
    {
        var skin = (npc is null ? null : reader.FormLinks(npc, "WNAM").FirstOrDefault()) ?? reader.FormLinks(race, "WNAM").FirstOrDefault();
        var races = reader.FormLinks(race, "RNAM").Append(race).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var armor in skin is null ? worn : worn.Append(skin))
        {
            if (reader.Signature(armor) != "ARMO") continue;
            var addons = reader.FormLinks(armor, "MODL");
            if (addons.Count == 0 && reader.FormLinks(armor, "TNAM") is [var template, ..]) addons = reader.FormLinks(template, "MODL");
            foreach (var addon in addons)
                if (reader.FormLinks(addon, "RNAM").Concat(reader.FormLinks(addon, "MODL")).Any(races.Contains)
                    && reader.FormLinks(addon, "SNDD") is [var set, ..])
                    return set;
        }
        return null;
    }

    public static IReadOnlyList<string> OutfitItems(IRecordReader reader, string? outfit, uint level, ulong seed)
    {
        if (outfit is null || reader.Signature(outfit) != "OTFT") return [];
        var items = reader.FormLinks(outfit, NpcLootPlan.OutfitItemsLink).Take(NpcLootPlan.MaxItemRuns).Select(id => new InventoryStack(id, 1));
        return new RadicleContainerRecords(reader, level).Expand(items, seed.ToString("X16", CultureInfo.InvariantCulture))
            .Select(stack => stack.Id).ToArray();
    }
}
