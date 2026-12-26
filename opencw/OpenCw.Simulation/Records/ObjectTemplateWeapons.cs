using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Physics;
using Radicle.Interop;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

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
    private const int MaxDepth = 8;

    public static NpcOmodResult ReadTemplate(IRecordReader reader, string npcKey, string refKey, ulong seed, Func<string, string, int, string?>? element = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var mods = new List<string>();
        var choices = ActorTemplateChoices.Current;
        var source = Source(reader, choices.Root(npcKey, refKey, NpcTemplateSlot.Traits), refKey, Flag(reader, "Traits"), "NPC_\\TemplateActorTraits")
            ?? Source(reader, choices.Root(npcKey, refKey, NpcTemplateSlot.Inventory), refKey, Flag(reader, "Inventory"), "NPC_\\TemplateActorInventory");
        if (source is null
            || reader.List(source, TemplateIncludeCountPath) is not { } counts
            || reader.List(source, TemplateDefaultPath) is not { } defaults
            || reader.List(source, TemplateParentPath) is not { } parents
            || defaults.Count != counts.Count || parents.Count != counts.Count)
            return new NpcOmodResult();
        var combination = Enumerable.Range(0, counts.Count).FirstOrDefault(i => IsSet(defaults[i]) && parents[i] == "-1");
        element ??= IndexedElement(reader);
        foreach (var (mod, pickOne) in Includes(reader, source, TemplateIncludeModPath, TemplateIncludeDontUseAllPath).Skip(counts.Take(combination).Sum(Count)).Take(Count(counts[combination])))
            CollectMods(reader, mod, pickOne, seed, 0, mods, element);
        var ordered = ObjectModMath.SortByPriority(mods, mod => DamageResistanceRecords.ReadOmodPriority(reader, mod));
        var rows = ordered.SelectMany(mod => reader.OmodProperties(mod) ?? []);
        return NpcObjectModEvaluator.Apply(new NpcOmodResult(), rows);
    }

    public static IReadOnlyList<string> Read(IRecordReader reader, string npcKey, string refKey, ulong seed, Func<string, string, int, string?>? element = null)
    {
        var result = ReadTemplate(reader, npcKey, refKey, seed, element);
        return result.ForcedInventory.Where(item => reader.Signature(item) == "WEAP").ToList();
    }

    public static IReadOnlyList<InventoryStack> CorpseKit(IRecordReader reader, string npcKey, string refKey, IEnumerable<InventoryStack> present, Func<string, string, int, string?>? element = null)
    {
        ArgumentNullException.ThrowIfNull(present);
        var held = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var stack in present.Where(stack => stack.Count > 0))
            held[stack.Id] = held.GetValueOrDefault(stack.Id) + stack.Count;
        var kit = new List<InventoryStack>();
        foreach (var weapon in Read(reader, npcKey, refKey, NpcPickBodyRules.SeedFor(refKey), element).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (held.TryAdd(weapon, 1)) kit.Add(new InventoryStack(weapon, 1));
            if (RecordRows.Link(reader, weapon, "WEAP\\Ammo") is not { } ammo || reader.Signature(ammo) != "AMMO") continue;
            var capacityText = reader.Scalar(weapon, "WEAP\\Capacity");
            if (!int.TryParse(capacityText, NumberStyles.None, CultureInfo.InvariantCulture, out var capacity)) continue;
            var missing = capacity - held.GetValueOrDefault(ammo);
            if (missing <= 0) continue;
            held[ammo] = capacity;
            kit.Add(new InventoryStack(ammo, missing));
        }
        return kit;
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

    private static bool CollectMods(IRecordReader reader, string? mod, bool pickOne, ulong seed, int depth, List<string> collected, Func<string, string, int, string?>? element)
    {
        if (mod is null || depth >= MaxDepth || reader.Signature(mod) != "OMOD") return false;
        collected.Add(mod);
        var foundWeapon = (reader.OmodProperties(mod) ?? []).Any(row =>
            row is { Property: NpcOmodProperty.ForcedInventory, FunctionType: 2, Value1Form: { } form }
            && reader.Signature(RecordKey.Format(form)) == "WEAP");
        var includes = OmodIncludes(reader, mod, element);
        for (var i = 0; i < includes.Count; i++)
        {
            var (child, childPicksOne) = includes[pickOne ? (int)((seed + (ulong)i) % (ulong)includes.Count) : i];
            if (CollectMods(reader, child, childPicksOne, seed, depth + 1, collected, element))
            {
                foundWeapon = true;
                if (pickOne) return true;
            }
        }
        return foundWeapon;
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

    private static Func<string, string, int, string?>? IndexedElement(IRecordReader reader) =>
        RecordEnvironmentAdapter.Wrap(RadicleRecordReader.TryGetEnvironment(reader)) is { } env
            ? (id, path, index) => RecordKey.TryParse(id, out var plugin, out var local) && env.Winner(new FormKey(plugin, local)) is { } record
                ? env.GetField(record, path, index)
                : null
            : null;

    private static string? Resolve(IRecordReader reader, string id, string? word) =>
        uint.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var raw) ? reader.ResolveFormId(id, raw) : null;

    private static bool IsSet(string text) => text is "1" or "True";

    private static int Count(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : 0;
}
