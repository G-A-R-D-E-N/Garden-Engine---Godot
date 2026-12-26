namespace OpenCommonwealth.Services.Ui.Records
{
    using global::Radicle.Interop;

public readonly record struct CellOwner(FormKey Owner, int? Rank);

public static class CellOwnership
{
    public const string PowerArmorDefaultObjectEditorId = "PowerArmorKeyword_DO";
    public const string PowerArmorKeywordEditorId = FurnitureFrame.KeywordEditorId;

    // Requires: the CELL record is loaded; an absent or zero-local owner link is no owner.
    public static CellOwner? Read(RadicleEnvironment env, Record cell) => From(env.Cell(cell));

    public static CellOwner? From(CellInfo cell) =>
        cell.Owner is { LocalId: not 0 } owner ? new CellOwner(owner, cell.OwnerRank) : null;

    public static string? ResolvePowerArmorKeyword(IRecordReader reader)
    {
        if (reader.FindEditorId(PowerArmorDefaultObjectEditorId, "DFOB") is { } dfob
            && reader.Scalar(dfob, "DFOB\\Object") is { Length: > 0 } obj
            && RecordKey.TryParse(obj, out var plugin, out var local)
            && local != 0)
        {
            return RecordKey.Format(new FormKey(plugin, local));
        }
        return reader.FindEditorId(PowerArmorKeywordEditorId, "KYWD");
    }

    public static bool CanInherit(string? baseSignature, bool hasPowerArmorKeyword)
    {
        if (string.Equals(baseSignature, "ACTI", System.StringComparison.OrdinalIgnoreCase))
            return false;
        if (string.Equals(baseSignature, "FURN", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(baseSignature, "TERM", System.StringComparison.OrdinalIgnoreCase))
            return hasPowerArmorKeyword;
        return true;
    }

    public static bool CanInheritBaseType(string? baseType, bool hasPowerArmorKeyword)
    {
        if (string.Equals(baseType, "Activator", System.StringComparison.OrdinalIgnoreCase))
            return false;
        if (string.Equals(baseType, "Furniture", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(baseType, "Terminal", System.StringComparison.OrdinalIgnoreCase))
            return hasPowerArmorKeyword;
        return true;
    }
}
}

namespace OpenCommonwealth.Services.Ui.Records
{
    using global::System.Collections.Generic;
    using global::Radicle.Interop;

public sealed record RecipeRecord(string? Bench, string Created, IReadOnlyList<string> Categories, IReadOnlyList<ComponentPart> Components,
    int CreatedCount, IReadOnlyList<RecordCondition>? Conditions, string Description);
}

namespace OpenCommonwealth.Services.Ui.Records
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Globalization;
    using global::System.Linq;
    using global::System.Runtime.CompilerServices;

public sealed record ItemRecord(string Id, string Signature, string Name, int? Value, double? Weight, bool IsPlayable = true, bool SurvivalOnlyWeight = false)
{
    public double? CarryWeight => (Signature == "AMMO" || SurvivalOnlyWeight) && !OpenCommonwealth.Core.SurvivalGate.Active ? 0 : Weight;
}

public interface IItemRecords
{
    ItemRecord? Find(string id);

    string CategoryOf(ItemRecord item) => ItemRecordTypes.Category(item.Signature);
}

public sealed class RecordItems : IItemRecords
{
    public static readonly IReadOnlySet<string> ItemSignatures =
        new HashSet<string>(ItemRecordTypes.Core.Concat(ItemRecordTypes.Extra), StringComparer.Ordinal);

    public const string LooseModPath = "OMOD\\LooseMod";
    public const string ScrapObjectPath = "MISC\\ComponentObject";
    public const string ScrapCountPath = "MISC\\ComponentCount";
    private static readonly ConditionalWeakTable<IRecordReader, HashSet<string>> LooseModIndex = new();
    private const string StimpakDefaultObject = "StimpackObject_DO";
    private const string RepairKitDefaultObject = "RepairKitObject_DO";

    private readonly IRecordReader _reader;
    private readonly Dictionary<string, ItemRecord?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _survivalOnlyAlch;

    public RecordItems(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public ItemRecord? Find(string id)
    {
        if (_cache.TryGetValue(id, out var cached))
            return cached;
        var found = Read(id);
        _cache[id] = found;
        return found;
    }

    public string CategoryOf(ItemRecord item) => CategoryOf(_reader, item.Id, item.Signature);

    public static string CategoryOf(IRecordReader? reader, string id, string? signature)
    {
        if (signature != "MISC" || reader is null)
            return ItemRecordTypes.Category(signature);
        if (LooseMods(reader).Contains(id))
            return ItemRecordTypes.ModsCategory;
        if (RecordRows.Components(reader, id, ScrapObjectPath, ScrapCountPath) is { Count: > 0 } parts
            && parts.Any(part => part.Count > 0))
            return ItemRecordTypes.JunkCategory;
        return ItemRecordTypes.Category(signature);
    }

    private static HashSet<string> LooseMods(IRecordReader reader)
    {
        if (LooseModIndex.TryGetValue(reader, out var cached))
            return cached;
        var failures = reader.FailureCount;
        var mods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in reader.Winners("OMOD"))
            if (RecordRows.Format(reader.Scalar(mod, LooseModPath)) is { } loose)
                mods.Add(loose);
        if (reader.FailureCount == failures)
            LooseModIndex.AddOrUpdate(reader, mods);
        return mods;
    }

    private const uint HeaderNonPlayableFlag = 0x00000004u;
    private const uint WeaponNotPlayableFlag = 0x00100000u;
    private const uint AmmoNonPlayableFlag = 0x00000002u;

    private ItemRecord? Read(string id)
    {
        if (_reader.Signature(id) is not { } signature || !ItemSignatures.Contains(signature))
            return null;
        var (value, weight) = Values(id, signature);
        var playable = IsPlayableRecord(id, signature);
        var normalized = RecordKey.FormatNonZero(id);
        var survivalOnlyWeight = signature == "AMMO" || (signature == "ALCH" && normalized is not null && SurvivalOnlyAlch().Contains(normalized));
        return new ItemRecord(id, signature, _reader.Name(id) ?? _reader.EditorId(id) ?? id, value, weight, playable, survivalOnlyWeight);
    }

    private HashSet<string> SurvivalOnlyAlch()
    {
        if (_survivalOnlyAlch is not null) return _survivalOnlyAlch;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stimpak = DefaultObjectLink(StimpakDefaultObject);
        if (!string.IsNullOrWhiteSpace(stimpak)) set.Add(stimpak);
        var repairKit = DefaultObjectLink(RepairKitDefaultObject);
        if (!string.IsNullOrWhiteSpace(repairKit)) set.Add(repairKit);
        return _survivalOnlyAlch = set;
    }

    private string? DefaultObjectLink(string editorId) =>
        _reader.FindEditorId(editorId, "DFOB") is { } dfob ? RecordRows.Link(_reader, dfob, "DFOB\\Object") : null;

    private bool IsPlayableRecord(string id, string signature)
    {
        if (_reader.RecordFlags(id) is { } headerFlags && (headerFlags & HeaderNonPlayableFlag) != 0)
            return false;
        if (signature == "WEAP" && Unsigned(_reader.Scalar(id, "WEAP\\Flags")) is { } wf && (wf & WeaponNotPlayableFlag) != 0)
            return false;
        if (signature == "AMMO" && Unsigned(_reader.Scalar(id, "AMMO\\Flags")) is { } af && (af & AmmoNonPlayableFlag) != 0)
            return false;
        return true;
    }

    private static uint? Unsigned(string? text) =>
        uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private (int? Value, double? Weight) Values(string id, string signature)
    {
        var value = signature switch
        {
            "NOTE" => Clamped(_reader.Scalar(id, "NOTE\\Value")),
            "CMPO" => Clamped(_reader.Scalar(id, "CMPO\\AutoCalcValue")),
            _ => Whole(_reader.Scalar(id, signature + "\\Value")),
        };
        return (value, Real(_reader.Scalar(id, signature + "\\Weight")));
    }

    private static int? Whole(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static int? Clamped(string? text) =>
        ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? (int)Math.Min(value, (ulong)int.MaxValue) : null;

    private static double? Real(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}
}

namespace OpenCommonwealth.Services.Ui.Records
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Globalization;
    using global::System.Linq;
    using global::System.Runtime.CompilerServices;

public readonly record struct ComponentPart(string Id, uint Count);

public static class RecordRows
{
    public const string RecipeBenchPath = "COBJ\\WorkbenchKeyword";
    public const string RecipeCreatedPath = "COBJ\\CreatedObject";
    public const string RecipeCountPath = "COBJ\\CreatedObjectCount";
    public const string RecipeCategoryPath = "COBJ\\Category";
    public const string RecipeComponentObjectPath = "COBJ\\ComponentObject";
    public const string RecipeComponentCountPath = "COBJ\\ComponentCount";
    public const string RecipeDescriptionPath = "COBJ\\Description";
    public const string ComponentScrapItemPath = "CMPO\\ScrapItem";

    // Invariant: a link is null when the row is absent, empty, unparsable or has local id 0.
    public static string? Link(IRecordReader reader, string id, string path) =>
        Format(reader.Scalar(id, path));

    public static string? Format(string? text) => RecordKey.FormatNonZero(text);

    // Requires: the object and count rows are one counted array, so equal lengths; an empty link is dropped and an unparsable count makes the list unreadable (null).
    public static List<ComponentPart>? Components(IRecordReader reader, string id, string objectPath, string countPath)
    {
        if (reader.List(id, objectPath) is not { } objects || reader.List(id, countPath) is not { } counts || objects.Count != counts.Count) return null;
        var parts = new List<ComponentPart>();
        for (var i = 0; i < objects.Count; i++)
        {
            if (Format(objects[i]) is not { } component) continue;
            if (!uint.TryParse(counts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)) return null;
            parts.Add(new ComponentPart(component, count));
        }
        return parts;
    }

    public static (string? Bench, string Created)? RecipeHeader(IRecordReader reader, string id) =>
        Link(reader, id, RecipeCreatedPath) is { } created ? (Link(reader, id, RecipeBenchPath), created) : null;

    // Invariant: null when the header, components or categories are unreadable, so the caller skips the recipe; null Conditions are kept so the gate hides and counts it.
    public static RecipeRecord? RecipeBody(IRecordReader reader, string id)
    {
        if (RecipeHeader(reader, id) is not { } header
            || Components(reader, id, RecipeComponentObjectPath, RecipeComponentCountPath) is not { } components
            || reader.List(id, RecipeCategoryPath) is not { } categories) return null;
        var count = int.TryParse(reader.Scalar(id, RecipeCountPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var created) ? created : 1;
        return new RecipeRecord(header.Bench, header.Created, categories.Select(Format).OfType<string>().ToArray(), components, Math.Max(1, count), reader.RecipeConditions(id),
            reader.Text(id, RecipeDescriptionPath) ?? string.Empty);
    }

    // Requires: the item and count rows are one CNTO run, so equal lengths; a null or unparsable item or count makes the inventory unreadable (null), as the typed decode threw.
    public static List<InventoryStack>? NpcItems(IRecordReader reader, string id)
    {
        if (reader.List(id, "NPC_\\ItemObject") is not { } items || reader.List(id, "NPC_\\ItemCount") is not { } counts || items.Count != counts.Count) return null;
        var stacks = new List<InventoryStack>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            if (Format(items[i]) is not { } item || !int.TryParse(counts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)) return null;
            stacks.Add(new InventoryStack(item, count));
        }
        return stacks;
    }

    // Requires: the faction and rank rows are one SNAM run, so equal lengths; an empty faction or an unparsable rank makes the list unreadable (null), as the typed decode threw.
    public static List<(string Faction, int Rank)>? NpcFactions(IRecordReader reader, string id)
    {
        if (reader.List(id, "NPC_\\Faction") is not { } factions || reader.List(id, "NPC_\\FactionRank") is not { } ranks || factions.Count != ranks.Count) return null;
        var memberships = new List<(string Faction, int Rank)>(factions.Count);
        for (var i = 0; i < factions.Count; i++)
        {
            if (Format(factions[i]) is not { } faction || !int.TryParse(ranks[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rank)) return null;
            memberships.Add((faction, rank));
        }
        return memberships;
    }

    // Invariant: APPR is read through the row of the item's own signature; any other signature or an unreadable row has no slots.
    public static IReadOnlyList<string> AttachParentSlots(IRecordReader reader, string id)
    {
        var path = reader.Signature(id) switch { "ARMO" => "ARMO\\AttachParentSlots", "WEAP" => "WEAP\\AttachParentSlots", _ => null };
        return path is not null && reader.List(id, path) is { } slots ? slots.Select(Format).OfType<string>().ToArray() : [];
    }

    // Invariant: OMOD\AttachParentSlot rows are raw u32 words, resolved against the OMOD's own masters; a null, unparsable or unresolved word is dropped and an unreadable row is no slots.
    public static IReadOnlyList<string> ModAttachParentSlots(IRecordReader reader, string mod) =>
        reader.List(mod, "OMOD\\AttachParentSlot") is { } words
            ? words.Select(word => uint.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var raw) ? Format(reader.ResolveFormId(mod, raw)) : null).OfType<string>().ToArray()
            : [];

    // Invariant: null when the item is not an ARMO or WEAP or its keyword row is unreadable; null links are dropped.
    public static IReadOnlyList<string>? ItemKeywords(IRecordReader reader, string id) =>
        reader.Signature(id) switch { "ARMO" => "ARMO\\Keywords", "WEAP" => "WEAP\\Keywords", _ => null } is { } path && reader.List(id, path) is { } keywords
            ? keywords.Select(Format).OfType<string>().ToArray() : null;

    // Invariant: null when the target keyword row is unreadable; null links are dropped.
    public static IReadOnlyList<string>? ModTargetKeywords(IRecordReader reader, string mod) =>
        reader.List(mod, "OMOD\\TargetOMODKeywords") is { } keywords ? keywords.Select(Format).OfType<string>().ToArray() : null;

    // Requires: the keyword and reference lists are one XLKR array, so equal lengths; ACHR names its keyword row LinkedReferenceKeyword and REFR names it LinkedKeyword, and a row of the other signature fails.
    private static (IReadOnlyList<string> Keywords, IReadOnlyList<string> References)? LinkedRows(IRecordReader reader, string id)
    {
        var (keywordPath, referencePath) = reader.Signature(id) switch
        {
            "ACHR" => ("ACHR\\LinkedReferenceKeyword", "ACHR\\LinkedReference"),
            "REFR" => ("REFR\\LinkedKeyword", "REFR\\LinkedReference"),
            _ => (null, null),
        };
        if (keywordPath is null || referencePath is null
            || reader.List(id, keywordPath) is not { } keywords || reader.List(id, referencePath) is not { } references
            || keywords.Count != references.Count) return null;
        return (keywords, references);
    }

    public static List<(string Keyword, string Reference)> LinkedRefs(IRecordReader reader, string id)
    {
        var links = new List<(string Keyword, string Reference)>();
        if (LinkedRows(reader, id) is not { } rows) return links;
        for (var i = 0; i < rows.Keywords.Count; i++)
            if (Format(rows.Keywords[i]) is { } keyword && Format(rows.References[i]) is { } reference)
                links.Add((keyword, reference));
        return links;
    }

    // Invariant: the complement of LinkedRefs, the XLKR entries with no keyword (empty or zero-local) and a real reference, in link order.
    public static List<string> DefaultLinkedRefs(IRecordReader reader, string id)
    {
        var links = new List<string>();
        if (LinkedRows(reader, id) is not { } rows) return links;
        for (var i = 0; i < rows.Keywords.Count; i++)
            if (Format(rows.Keywords[i]) is null && Format(rows.References[i]) is { } reference)
                links.Add(reference);
        return links;
    }
}

public static class GmstSettings
{
    public const string Signature = "GMST";
    public const string FloatPath = "GMST\\FloatValue";
    public const string IntegerPath = "GMST\\IntegerValue";
    public const string StringPath = "GMST\\StringValue";
    public const string BooleanPath = "GMST\\BooleanValue";

    // Invariant: a plugin record wins, even an unparsable one; the exe default only fills a setting no plugin defines.
    public static float Float(IRecordReader reader, string editorId, float fallback) => FloatOrNull(reader, editorId) ?? fallback;

    public static bool Bool(IRecordReader reader, string editorId, bool fallback) => BoolOrNull(reader, editorId) ?? fallback;

    public static bool? BoolOrNull(IRecordReader reader, string editorId)
    {
        try
        {
            var failures = reader.FailureCount;
            if (reader.FindEditorId(editorId, Signature) is not { } id)
            {
                if (reader.FailureCount != failures) return null;
                var engine = EngineSettingDefaults.Whole(editorId) ?? (EngineSettingDefaults.Number(editorId) ?? reader.EngineDefault(editorId));
                return engine is { } v && double.IsFinite(v) ? v != 0.0 : null;
            }
            var raw = reader.Scalar(id, BooleanPath);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (bool.TryParse(raw, out var flag)) return flag;
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intFlag) ? intFlag != 0 : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static int? Int(IRecordReader reader, string editorId)
    {
        try
        {
            return IntValue(reader, editorId);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static int? IntValue(IRecordReader reader, string editorId)
    {
        if (Character.GameSettingOverrides.Current.GetInt(editorId) is { } overridden)
            return overridden;
        var failures = reader.FailureCount;
        if (reader.FindEditorId(editorId, Signature) is not { } id)
            return reader.FailureCount != failures ? null : EngineSettingDefaults.Whole(editorId) ?? (int?)reader.EngineDefault(editorId);
        return int.TryParse(reader.Scalar(id, IntegerPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    public static float? FloatOrNull(IRecordReader reader, string editorId)
    {
        try
        {
            return (float?)FloatValue(reader, editorId) is { } value && float.IsFinite(value) ? value : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static string? Text(IRecordReader reader, string editorId)
    {
        if (Character.GameSettingOverrides.Current.GetString(editorId) is { } overridden)
            return overridden.TrimEnd((char)0).Trim();
        try
        {
            var failures = reader.FailureCount;
            if (reader.FindEditorId(editorId, Signature) is { } id) return reader.Text(id, StringPath)?.TrimEnd((char)0).Trim();
            return reader.FailureCount != failures ? null : EngineSettingDefaults.Text(editorId);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static double? FloatValue(IRecordReader reader, string editorId)
    {
        if (Character.GameSettingOverrides.Current.GetFloat(editorId) is { } overridden && float.IsFinite(overridden))
            return overridden;
        var failures = reader.FailureCount;
        if (reader.FindEditorId(editorId, Signature) is not { } id)
            return reader.FailureCount != failures ? null : EngineSettingDefaults.Number(editorId) ?? reader.EngineDefault(editorId);
        return double.TryParse(reader.Scalar(id, FloatPath), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
    }
}
}

namespace OpenCommonwealth.Services.Ui.Records
{
    using global::System;
    using global::OpenCommonwealth.Services.Combat;

public static class PlayerVitalsSettings
{
    // Invariant: a coefficient no plugin record or exe setting carries keeps PlayerVitalsCurve.Default; the health base is the Health AVIF DefaultValue.
    public const string Signature = "AVIF";
    public const string HealthPerEnduranceSetting = "fAVDHealthStartEndMult";
    public const string HealthPerLevelSetting = "fHealthEnduranceOffset";
    public const string HealthPerLevelPerEnduranceSetting = "fHealthEnduranceMult";
    public const string ActionPointsBaseSetting = "fAVDActionPointsBase";
    public const string ActionPointsPerAgilitySetting = "fAVDActionPointsMult";
    public const string FloatPath = "AVIF\\DefaultValue";
    public const string HealthActorValue = "Health";
    public const string ActionPointsActorValue = "ActionPoints";

    public static PlayerVitalsCurve Read(IRecordReader reader) => Read(reader, out _);

    public static PlayerVitalsCurve Read(IRecordReader reader, out bool invalidDeclared)
    {
        invalidDeclared = false;
        var fallback = PlayerVitalsCurve.Default;
        try
        {
            var health = DefaultValue(reader, HealthActorValue);
            var actionPoints = DefaultValue(reader, ActionPointsActorValue);
            if (health < 0 || actionPoints < 0)
            {
                invalidDeclared = true;
                return fallback;
            }
            return fallback with
            {
                HealthBase = health > 0 ? health.Value : fallback.HealthBase,
                HealthPerEndurance = Coefficient(reader, HealthPerEnduranceSetting) ?? fallback.HealthPerEndurance,
                HealthPerLevelBase = Coefficient(reader, HealthPerLevelSetting) ?? fallback.HealthPerLevelBase,
                HealthPerLevelPerEndurance = Coefficient(reader, HealthPerLevelPerEnduranceSetting) ?? fallback.HealthPerLevelPerEndurance,
                ActionPointsBase = Coefficient(reader, ActionPointsBaseSetting) ?? (actionPoints > 0 ? actionPoints.Value : fallback.ActionPointsBase),
                ActionPointsPerAgility = Coefficient(reader, ActionPointsPerAgilitySetting) ?? fallback.ActionPointsPerAgility,
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            invalidDeclared = true;
            return fallback;
        }
    }

    private static double? Coefficient(IRecordReader reader, string editorId) =>
        GmstSettings.FloatOrNull(reader, editorId) is { } value && value >= 0 ? Math.Round((double)value, 6) : null;

    // Invariant: null unless the AVIF record resolves and its DefaultValue (NAM0) row is a finite float.
    public static double? DefaultValue(IRecordReader reader, string editorId)
    {
        try
        {
            return reader.FindEditorId(editorId, Signature) is { } id
                && double.TryParse(reader.Scalar(id, FloatPath), global::System.Globalization.NumberStyles.Float,
                    global::System.Globalization.CultureInfo.InvariantCulture, out var value)
                && double.IsFinite(value) ? value : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
}

namespace OpenCommonwealth.Services.Ui.Trade
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Linq;
    using global::OpenCommonwealth.Services.Ui.Records;

public sealed record NpcLootRuns(IReadOnlyList<InventoryStack> Carried, IReadOnlyList<InventoryStack> Worn, string? DeathItem);

public static class NpcLootPlan
{
    public const int MaxItemRuns = 4096;
    public const string DefaultOutfitLink = "DOFT";
    public const string DeathItemLink = "INAM";
    public const string OutfitItemsLink = "INAM";

    public static NpcLootRuns? Plan(
        string npc, IRecordReader reader, Func<string, string?> inventorySource, Func<string, IReadOnlyList<InventoryStack>?> ownRows)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(inventorySource);
        ArgumentNullException.ThrowIfNull(ownRows);
        if (inventorySource(npc) is not { } source || ownRows(source) is not { } carried) return null;
        return new NpcLootRuns(carried, Outfit(reader, source), First(reader, npc, DeathItemLink));
    }

    internal static IReadOnlyList<InventoryStack> Outfit(IRecordReader reader, string source)
    {
        if (First(reader, source, DefaultOutfitLink) is not { } outfit || reader.Signature(outfit) != "OTFT") return [];
        return reader.FormLinks(outfit, OutfitItemsLink).Take(MaxItemRuns).Select(item => new InventoryStack(item, 1)).ToList();
    }

    private static string? First(IRecordReader reader, string id, string subrecord) => reader.FormLinks(id, subrecord) is { Count: > 0 } links ? links[0] : null;

    public static IReadOnlyList<InventoryStack> Merge(params IEnumerable<InventoryStack>[] parts) =>
        ContainerContents.Expand(parts.SelectMany(part => part), string.Empty, _ => false, (_, _, _) => []);
}
}
