using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Records;

public static class ObjectTemplateWeapons
{
    private const string TemplateIncludeCountPath = "NPC_\\ObjectTemplateIncludeCount";
    private const string TemplateDefaultPath = "NPC_\\ObjectTemplateDefault";
    private const string TemplateParentPath = "NPC_\\ObjectTemplateParentCombinationIndex";
    private const string TemplateIncludeModPath = "NPC_\\ObjectTemplateIncludeMod";
    private const string TemplateIncludeDontUseAllPath = "NPC_\\ObjectTemplateIncludeDontUseAll";
    private const string OmodIncludeCountPath = "OMOD\\IncludeCount";
    private const string OmodIncludeModPath = "OMOD\\IncludeMod";
    private const string OmodIncludeDontUseAllPath = "OMOD\\IncludeDontUseAll";
    private const ushort ForcedInventoryProperty = 1;
    private const byte AddFunction = 2;
    private const int MaxDepth = 8;

    public static IReadOnlyList<string> Read(IRecordReader reader, string npcKey, string refKey, ulong seed, Func<string, string, int, string?>? element = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var found = new List<string>();
        var source = Source(reader, npcKey, refKey, Flag(reader, "Traits"), "NPC_\\TemplateActorTraits")
            ?? Source(reader, npcKey, refKey, Flag(reader, "Inventory"), "NPC_\\TemplateActorInventory");
        if (source is null
            || reader.List(source, TemplateIncludeCountPath) is not { } counts
            || reader.List(source, TemplateDefaultPath) is not { } defaults
            || reader.List(source, TemplateParentPath) is not { } parents
            || defaults.Count != counts.Count || parents.Count != counts.Count) return found;
        var combination = Enumerable.Range(0, counts.Count).FirstOrDefault(i => IsSet(defaults[i]) && parents[i] == "-1");
        foreach (var (mod, pickOne) in Includes(reader, source, TemplateIncludeModPath, TemplateIncludeDontUseAllPath).Skip(counts.Take(combination).Sum(Count)).Take(Count(counts[combination])))
            Collect(reader, mod, pickOne, seed, 0, found, element);
        return found;
    }

    private static uint Flag(IRecordReader reader, string name) =>
        reader.SchemaValue(NpcRecordRows.Signature, NpcRecordRows.TemplateFlagsPath, name) is { } bit
            ? checked((uint)bit)
            : throw new InvalidOperationException($"Radicle's NPC_ schema has no template flag {name}.");

    private static string? Source(IRecordReader reader, string npcKey, string refKey, uint flag, string linkPath)
    {
        var current = npcKey;
        for (var hop = 0; hop <= MaxDepth; hop++)
        {
            if (reader.List(current, TemplateIncludeCountPath) is { Count: > 0 }) return current;
            if ((NpcRecordRows.TemplateFlags(reader, current) & flag) is not > 0) return null;
            var next = RecordRows.Link(reader, current, linkPath) ?? RecordRows.Format(reader.FormLinks(current, "TPLT").FirstOrDefault());
            if (next is not null && reader.Signature(next) == "LVLN") next = RadicleNpcInventoryRecords.LeveledTemplatePick?.Invoke(next, refKey);
            if (next is null) return null;
            current = next;
        }
        return null;
    }

    private static void Collect(IRecordReader reader, string? mod, bool pickOne, ulong seed, int depth, List<string> found, Func<string, string, int, string?>? element)
    {
        if (mod is null || depth >= MaxDepth || reader.Signature(mod) != "OMOD") return;
        foreach (var row in reader.OmodProperties(mod) ?? [])
            if (row is { Property: ForcedInventoryProperty, FunctionType: AddFunction, Value1Form: { } form } && RecordKey.Format(form) is var item && reader.Signature(item) == "WEAP")
                found.Add(item);
        var includes = OmodIncludes(reader, mod, element);
        for (var i = 0; i < includes.Count; i++)
        {
            var before = found.Count;
            var (child, childPicksOne) = includes[pickOne ? (int)((seed + (ulong)i) % (ulong)includes.Count) : i];
            Collect(reader, child, childPicksOne, seed, depth + 1, found, element);
            if (pickOne && found.Count > before) return;
        }
    }

    private static List<(string? Mod, bool PickOne)> Includes(IRecordReader reader, string id, string modPath, string dontUseAllPath)
    {
        if (reader.List(id, modPath) is not { } words || reader.List(id, dontUseAllPath) is not { } flags || flags.Count != words.Count) return [];
        return words.Select((word, i) => (Resolve(reader, id, word), IsSet(flags[i]))).ToList();
    }

    private static List<(string? Mod, bool PickOne)> OmodIncludes(IRecordReader reader, string id, Func<string, string, int, string?>? element)
    {
        if (reader.Scalar(id, OmodIncludeCountPath) is not { } text || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            return Includes(reader, id, OmodIncludeModPath, OmodIncludeDontUseAllPath);
        if (count == 0) return [];
        if (element is null) return Includes(reader, id, OmodIncludeModPath, OmodIncludeDontUseAllPath);
        return Enumerable.Range(0, count).Select(i => (Resolve(reader, id, element(id, OmodIncludeModPath, i)), IsSet(element(id, OmodIncludeDontUseAllPath, i) ?? ""))).ToList();
    }

    private static string? Resolve(IRecordReader reader, string id, string? word) =>
        uint.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var raw) ? reader.ResolveFormId(id, raw) : null;

    private static bool IsSet(string text) => text is "1" or "True";

    private static int Count(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : 0;
}
