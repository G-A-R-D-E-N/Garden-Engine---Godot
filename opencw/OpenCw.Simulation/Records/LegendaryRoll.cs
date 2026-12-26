using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCommonwealth.Services.Ui.Records;

public sealed record LegendaryRules(double ChanceMultiplier, double GapMultiplier, int Rarity)
{
    public const string RaritySetting = "uLegendaryRarity";
    public const string ChanceSettingPrefix = "fDiffMultLegendaryChance_";
    public const string GapSettingPrefix = "fDiffMultLegendaryRarity_";

    private static readonly string[] Suffixes = ["VE", "E", "N", "H", "VH", "SV", "TSV"];

    public static LegendaryRules? Read(IRecordReader reader, int difficulty)
    {
        if (difficulty < 0 || difficulty >= Suffixes.Length) return null;
        var suffix = Suffixes[difficulty];
        return GmstSettings.IntValue(reader, RaritySetting) is { } rarity
            && GmstSettings.FloatValue(reader, ChanceSettingPrefix + suffix) is { } chance
            && GmstSettings.FloatValue(reader, GapSettingPrefix + suffix) is { } gap
            ? new LegendaryRules(chance, gap, rarity)
            : null;
    }
}

// Invariant: one counter for every actor, never saved; a failed draw does not reset it.
public sealed class LegendaryRoll
{
    public static LegendaryRoll Current { get; } = new();

    private int _sinceLast;

    public bool Roll(LegendaryRules rules, double? chancePercent, Func<int> draw)
    {
        _sinceLast++;
        if (_sinceLast <= (int)(rules.GapMultiplier * rules.Rarity) || chancePercent is not { } chance) return false;
        if (draw() >= chance * rules.ChanceMultiplier) return false;
        _sinceLast = 0;
        return true;
    }
}

public static class LegendaryTemplates
{
    public const string TemplatePath = "NPC_\\LegendaryTemplate";
    public const string ChancePath = "NPC_\\LegendaryChance";
    private const string ActorFlagsPath = "NPC_\\ConfigurationFlags";
    private const string PerTemplateFlag = "Calc For Each Template";
    private const string LeveledNpcSignature = "LVLN";
    public const string KeywordDefaultObject = "LegendaryNPCKeyword_DO";

    public static bool IsLegendary(IRecordReader reader, string npcKey, string refKey, Func<string, string, bool?>? scripted = null)
    {
        if (reader.FindEditorId(KeywordDefaultObject, "DFOB") is not { } dfob
            || RecordRows.Link(reader, dfob, "DFOB\\Object") is not { } keyword) return false;
        if (scripted?.Invoke(refKey, keyword) is { } changed) return changed;
        return reader.FormLinks(Owner(reader, npcKey, refKey, NpcTemplateSlot.Keywords), "KWDA").Contains(keyword, StringComparer.OrdinalIgnoreCase)
            || NpcRecordRows.Race(reader, Owner(reader, npcKey, refKey, NpcTemplateSlot.Traits)) is { } race
                && reader.FormLinks(race, "KWDA").Contains(keyword, StringComparer.OrdinalIgnoreCase);
    }

    private static string Owner(IRecordReader reader, string npcKey, string refKey, NpcTemplateSlot slot) =>
        RadicleNpcInventoryRecords.TemplateOwner(reader, npcKey, refKey, slot) ?? ActorTemplateChoices.Current.Root(npcKey, refKey, slot);

    public static bool Eligible(IRecordReader reader, string npcKey) =>
        NpcRecordRows.TemplateFlags(reader, npcKey) is > 0
        && reader.FormLinks(npcKey, "TPLT").Concat(reader.FormLinks(npcKey, "TPTA"))
            .Any(link => RecordKey.FormatNonZero(link) is { } key && reader.Signature(key) == LeveledNpcSignature);

    public static bool PicksPerTemplate(IRecordReader reader, string npcKey) =>
        reader.SchemaValue(NpcRecordRows.Signature, ActorFlagsPath, PerTemplateFlag) is { } bit
        && long.TryParse(reader.Scalar(npcKey, ActorFlagsPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags)
        && (flags & bit) != 0;

    public static Dictionary<NpcTemplateSlot, string> PerSlot(uint templateFlags, Func<NpcTemplateSlot, string?> pick)
    {
        var picks = new Dictionary<NpcTemplateSlot, string>();
        foreach (var slot in Enum.GetValues<NpcTemplateSlot>())
            if ((templateFlags & 1u << (int)slot) != 0 && pick(slot) is { } npc)
                picks[slot] = npc;
        return picks;
    }
}
