using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCommonwealth.Services.Ui.Records;

public static class NpcOutfitSwap
{
    private const uint HeadSlots = 0x7;

    public static bool NeedsRedress(bool enabled, string worn, string? wanted) =>
        enabled && !string.Equals(worn, wanted ?? "", StringComparison.OrdinalIgnoreCase);

    public static NpcVisual? Dress(IRecordSource source, Record npc, NpcVisual visual, string outfit, uint level, ulong seed)
    {
        var env = source.Environment;
        var reader = new RadicleRecordReader(source);
        if (visual.Race is not { } race || reader.Signature(outfit) != "OTFT") return null;

        var links = reader.FormLinks(outfit, NpcLootPlan.OutfitItemsLink);
        int itemCount = links.Count < NpcLootPlan.MaxItemRuns ? links.Count : NpcLootPlan.MaxItemRuns;
        var items = new InventoryStack[itemCount];
        for (int i = 0; i < itemCount; i++) items[i] = new InventoryStack(links[i], 1);

        var expanded = new RadicleContainerRecords(source, level).Expand(items, seed.ToString("X16", CultureInfo.InvariantCulture));
        var armors = new List<ArmorAddons>(expanded.Count);
        for (int i = 0; i < expanded.Count; i++)
        {
            if (ReadArmor(env, race, visual.Female, expanded[i].Id) is { } addons) armors.Add(addons);
        }

        var traits = RecordKey.Format(env.NpcTemplateSource(npc, NpcTemplateSlot.Traits).Source);
        var traitLinks = reader.FormLinks(traits, "WNAM");
        string? skin = traitLinks.Count > 0 ? traitLinks[0] : null;
        if (skin is null)
        {
            var raceLinks = reader.FormLinks(RecordKey.Format(race), "WNAM");
            if (raceLinks.Count > 0) skin = raceLinks[0];
        }
        return Apply(visual, skin is null ? null : ReadArmor(env, race, visual.Female, skin), armors);
    }

    private static ArmorAddons? ReadArmor(RadicleEnvironment env, FormKey race, bool female, string id) =>
        RecordKey.TryParse(id, out var plugin, out var local) && env.Winner(new FormKey(plugin, local)) is { } record && env.Info(record).Signature == "ARMO"
            ? env.ArmorAddons(record, race, female, false)
            : null;

    /* Constraint: keeps Radicle's own rules (npc_visual.cpp): clothes hide the skin parts they overlap, and a FaceGen head replaces every head-slot part. */
    public static NpcVisual Apply(NpcVisual visual, ArmorAddons? skin, IReadOnlyList<ArmorAddons> outfit)
    {
        uint covered = 0u;
        for (int i = 0; i < outfit.Count; i++) covered |= outfit[i].MatchedSlots;

        bool faceGen = false;
        var existing = visual.Parts;
        for (int i = 0; i < existing.Count; i++)
        {
            if (existing[i].Source == NpcVisualSource.FaceGen) { faceGen = true; break; }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parts = new List<NpcVisualPart>(existing.Count);
        AddMatchingSource(parts, seen, existing, NpcVisualSource.FaceGen);
        if (skin is not null)
        {
            for (int i = 0; i < skin.Parts.Count; i++)
            {
                var part = skin.Parts[i];
                if ((part.BipedSlots & covered) == 0 && (!faceGen || (part.BipedSlots & HeadSlots) == 0) && seen.Add(part.MeshEntry))
                    parts.Add(part with { Source = NpcVisualSource.Skin });
            }
        }
        for (int i = 0; i < outfit.Count; i++)
        {
            var armorParts = outfit[i].Parts;
            for (int j = 0; j < armorParts.Count; j++)
            {
                var part = armorParts[j];
                if ((!faceGen || (part.BipedSlots & HeadSlots) == 0) && seen.Add(part.MeshEntry))
                    parts.Add(part with { Source = NpcVisualSource.Outfit });
            }
        }
        AddMatchingSource(parts, seen, existing, NpcVisualSource.ObjectTemplate);
        return visual with { Parts = parts };
    }

    private static void AddMatchingSource(
        List<NpcVisualPart> dest,
        HashSet<string> seen,
        IReadOnlyList<NpcVisualPart> source,
        NpcVisualSource kind)
    {
        for (int i = 0; i < source.Count; i++)
        {
            var part = source[i];
            if (part.Source == kind && seen.Add(part.MeshEntry)) dest.Add(part);
        }
    }
}
