using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Editor.Forms;

public sealed record ObjectWindowRecord(
    FormKey Key,
    string Signature,
    string EditorId,
    string DisplayName,
    string PluginName,
    bool IsModified = false,
    bool IsOverride = false)
{
    public string Category => ObjectWindowIndex.Categorize(Signature);
}

public sealed record ObjectWindowFilter(
    string Query = "",
    string? Category = null,
    string? Signature = null,
    string? PluginName = null,
    bool ModifiedOnly = false,
    int Limit = 0);

public sealed record ObjectWindowSignatureNode(string Signature, int Count);

public sealed record ObjectWindowCategoryNode(
    string Category,
    int TotalCount,
    IReadOnlyList<ObjectWindowSignatureNode> Signatures);

/// <summary>
/// Categorized Creation Kit-style Object Window index supporting fast fuzzy search,
/// category/signature tree aggregation, plugin filtering, and modified-only filtering.
/// </summary>
public sealed class ObjectWindowIndex
{
    public const string CategoryActors = "Actors";
    public const string CategoryAudio = "Audio";
    public const string CategoryCharacter = "Character";
    public const string CategoryItems = "Items";
    public const string CategoryMagic = "Magic";
    public const string CategoryMiscellaneous = "Miscellaneous";
    public const string CategorySpecialEffect = "SpecialEffect";
    public const string CategoryWorldObjects = "WorldObjects";
    public const string CategoryWorldData = "WorldData";

    public static readonly IReadOnlyList<string> CategoryOrder =
    [
        CategoryActors,
        CategoryAudio,
        CategoryCharacter,
        CategoryItems,
        CategoryMagic,
        CategoryMiscellaneous,
        CategorySpecialEffect,
        CategoryWorldObjects,
        CategoryWorldData,
    ];

    private static readonly Dictionary<string, string> SignatureToCategory = new(StringComparer.OrdinalIgnoreCase)
    {
        // Actors
        ["NPC_"] = CategoryActors,
        ["LVLN"] = CategoryActors,
        ["RACE"] = CategoryActors,
        ["CLAS"] = CategoryActors,
        ["FACT"] = CategoryActors,
        ["BPTD"] = CategoryActors,
        ["HDPT"] = CategoryActors,
        ["AVIF"] = CategoryActors,
        ["IDLE"] = CategoryActors,
        ["IDLM"] = CategoryActors,
        ["AACT"] = CategoryActors,
        ["MOVT"] = CategoryActors,
        ["AORU"] = CategoryActors,
        ["BNDS"] = CategoryActors,

        // Audio
        ["SOUN"] = CategoryAudio,
        ["SNDR"] = CategoryAudio,
        ["SNCT"] = CategoryAudio,
        ["SOPM"] = CategoryAudio,
        ["MUSC"] = CategoryAudio,
        ["MUST"] = CategoryAudio,
        ["ASPC"] = CategoryAudio,
        ["REVB"] = CategoryAudio,

        // Character
        ["QUST"] = CategoryCharacter,
        ["DIAL"] = CategoryCharacter,
        ["INFO"] = CategoryCharacter,
        ["DLBR"] = CategoryCharacter,
        ["DLVW"] = CategoryCharacter,
        ["SCEN"] = CategoryCharacter,
        ["PACK"] = CategoryCharacter,
        ["CSTY"] = CategoryCharacter,
        ["CAMS"] = CategoryCharacter,
        ["CPTH"] = CategoryCharacter,
        ["RELA"] = CategoryCharacter,
        ["OTFT"] = CategoryCharacter,
        ["ARMA"] = CategoryCharacter,
        ["TXST"] = CategoryCharacter,

        // Items
        ["WEAP"] = CategoryItems,
        ["ARMO"] = CategoryItems,
        ["AMMO"] = CategoryItems,
        ["MISC"] = CategoryItems,
        ["KEYM"] = CategoryItems,
        ["ALCH"] = CategoryItems,
        ["INGR"] = CategoryItems,
        ["BOOK"] = CategoryItems,
        ["NOTE"] = CategoryItems,
        ["SCRL"] = CategoryItems,
        ["OMOD"] = CategoryItems,
        ["LVLI"] = CategoryItems,
        ["CMPO"] = CategoryItems,
        ["COBJ"] = CategoryItems,

        // Magic
        ["MGEF"] = CategoryMagic,
        ["SPEL"] = CategoryMagic,
        ["ENCH"] = CategoryMagic,
        ["PERK"] = CategoryMagic,
        ["EXPL"] = CategoryMagic,
        ["PROJ"] = CategoryMagic,
        ["HAZD"] = CategoryMagic,

        // Miscellaneous
        ["FLST"] = CategoryMiscellaneous,
        ["GLOB"] = CategoryMiscellaneous,
        ["GMST"] = CategoryMiscellaneous,
        ["KYWD"] = CategoryMiscellaneous,
        ["LGTM"] = CategoryMiscellaneous,
        ["MESG"] = CategoryMiscellaneous,
        ["TERM"] = CategoryMiscellaneous,
        ["VTYP"] = CategoryMiscellaneous,
        ["IMGS"] = CategoryMiscellaneous,
        ["IMAD"] = CategoryMiscellaneous,
        ["COLO"] = CategoryMiscellaneous,
        ["CURV"] = CategoryMiscellaneous,
        ["DFOB"] = CategoryMiscellaneous,
        ["DMGT"] = CategoryMiscellaneous,
        ["EQUP"] = CategoryMiscellaneous,
        ["FSTP"] = CategoryMiscellaneous,
        ["FSTS"] = CategoryMiscellaneous,
        ["GDRY"] = CategoryMiscellaneous,
        ["INNR"] = CategoryMiscellaneous,
        ["IPCT"] = CategoryMiscellaneous,
        ["IPDS"] = CategoryMiscellaneous,
        ["LENS"] = CategoryMiscellaneous,
        ["MATO"] = CategoryMiscellaneous,
        ["MSWP"] = CategoryMiscellaneous,
        ["RFCT"] = CategoryMiscellaneous,
        ["SMBN"] = CategoryMiscellaneous,
        ["SMEN"] = CategoryMiscellaneous,
        ["SMQN"] = CategoryMiscellaneous,
        ["TACT"] = CategoryMiscellaneous,
        ["TRNS"] = CategoryMiscellaneous,

        // SpecialEffect
        ["EFSH"] = CategorySpecialEffect,
        ["ADDN"] = CategorySpecialEffect,
        ["DEBR"] = CategorySpecialEffect,
        ["ARTO"] = CategorySpecialEffect,
        ["SPGD"] = CategorySpecialEffect,
        ["WATR"] = CategorySpecialEffect,
        ["CLMT"] = CategorySpecialEffect,
        ["WTHR"] = CategorySpecialEffect,

        // WorldObjects
        ["ACTI"] = CategoryWorldObjects,
        ["CONT"] = CategoryWorldObjects,
        ["DOOR"] = CategoryWorldObjects,
        ["FURN"] = CategoryWorldObjects,
        ["GRAS"] = CategoryWorldObjects,
        ["LIGH"] = CategoryWorldObjects,
        ["MSTT"] = CategoryWorldObjects,
        ["SCOL"] = CategoryWorldObjects,
        ["STAT"] = CategoryWorldObjects,
        ["TREE"] = CategoryWorldObjects,
        ["FLOR"] = CategoryWorldObjects,
        ["PKIN"] = CategoryWorldObjects,
        ["REFR"] = CategoryWorldObjects,
        ["ACHR"] = CategoryWorldObjects,
        ["PGRE"] = CategoryWorldObjects,
        ["PHZD"] = CategoryWorldObjects,

        // WorldData
        ["CELL"] = CategoryWorldData,
        ["WRLD"] = CategoryWorldData,
        ["LAND"] = CategoryWorldData,
        ["NAVM"] = CategoryWorldData,
        ["REGN"] = CategoryWorldData,
        ["LCTN"] = CategoryWorldData,
        ["ECZN"] = CategoryWorldData,
        ["ZOOM"] = CategoryWorldData,
    };

    private readonly List<ObjectWindowRecord> _records = [];

    public int Count => _records.Count;

    public IReadOnlyList<ObjectWindowRecord> AllRecords => _records;

    public static string Categorize(string? signature)
    {
        if (string.IsNullOrWhiteSpace(signature))
            return CategoryMiscellaneous;
        return SignatureToCategory.TryGetValue(signature.Trim(), out var category)
            ? category
            : CategoryMiscellaneous;
    }

    public static IReadOnlyList<string> SignaturesInCategory(string category) =>
        SignatureToCategory
            .Where(kv => string.Equals(kv.Value, category, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .OrderBy(sig => sig, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public void Add(ObjectWindowRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _records.Add(record);
    }

    public void AddRange(IEnumerable<ObjectWindowRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        foreach (var record in records)
        {
            if (record is not null)
                _records.Add(record);
        }
    }

    public bool Remove(FormKey key, string pluginName)
    {
        ArgumentNullException.ThrowIfNull(pluginName);
        var removed = false;
        for (var i = _records.Count - 1; i >= 0; i--)
        {
            var r = _records[i];
            if (r.Key.Equals(key) && string.Equals(r.PluginName, pluginName, StringComparison.OrdinalIgnoreCase))
            {
                _records.RemoveAt(i);
                removed = true;
            }
        }
        return removed;
    }

    public void SetModified(FormKey key, bool isModified)
    {
        for (var i = 0; i < _records.Count; i++)
        {
            if (_records[i].Key.Equals(key))
                _records[i] = _records[i] with { IsModified = isModified };
        }
    }

    public void Clear() => _records.Clear();

    public IReadOnlyList<string> DistinctPlugins() =>
        _records
            .Select(r => r.PluginName)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public IReadOnlyList<ObjectWindowCategoryNode> BuildTree(string? pluginFilter = null, bool modifiedOnly = false)
    {
        var grouped = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var category in CategoryOrder)
            grouped[category] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var record in _records)
        {
            if (modifiedOnly && !record.IsModified)
                continue;
            if (!string.IsNullOrWhiteSpace(pluginFilter) &&
                !string.Equals(record.PluginName, pluginFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            var category = record.Category;
            if (!grouped.TryGetValue(category, out var sigCounts))
            {
                sigCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                grouped[category] = sigCounts;
            }

            var sig = record.Signature.ToUpperInvariant();
            sigCounts[sig] = sigCounts.TryGetValue(sig, out var existing) ? existing + 1 : 1;
        }

        var nodes = new List<ObjectWindowCategoryNode>(CategoryOrder.Count);
        foreach (var category in CategoryOrder)
        {
            var sigCounts = grouped[category];
            var sigNodes = sigCounts
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new ObjectWindowSignatureNode(kv.Key, kv.Value))
                .ToArray();
            var total = sigNodes.Sum(s => s.Count);
            nodes.Add(new ObjectWindowCategoryNode(category, total, sigNodes));
        }

        return nodes;
    }

    public IReadOnlyList<ObjectWindowRecord> Search(ObjectWindowFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var query = filter.Query?.Trim() ?? string.Empty;
        var hasQuery = query.Length > 0;
        var hasCategory = !string.IsNullOrWhiteSpace(filter.Category);
        var hasSignature = !string.IsNullOrWhiteSpace(filter.Signature);
        var hasPlugin = !string.IsNullOrWhiteSpace(filter.PluginName);

        var matches = new List<(ObjectWindowRecord Record, int Score)>();

        foreach (var record in _records)
        {
            if (filter.ModifiedOnly && !record.IsModified)
                continue;
            if (hasCategory && !string.Equals(record.Category, filter.Category, StringComparison.OrdinalIgnoreCase))
                continue;
            if (hasSignature && !string.Equals(record.Signature, filter.Signature, StringComparison.OrdinalIgnoreCase))
                continue;
            if (hasPlugin && !string.Equals(record.PluginName, filter.PluginName, StringComparison.OrdinalIgnoreCase))
                continue;

            var score = 0;
            if (hasQuery)
            {
                score = ScoreRecord(record, query);
                if (score <= 0)
                    continue;
            }

            matches.Add((record, score));
        }

        IEnumerable<ObjectWindowRecord> ordered = hasQuery
            ? matches
                .OrderByDescending(m => m.Score)
                .ThenBy(m => m.Record.EditorId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.Record.Key.LocalId)
                .Select(m => m.Record)
            : matches
                .OrderBy(m => m.Record.EditorId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.Record.Signature, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.Record.Key.LocalId)
                .Select(m => m.Record);

        if (filter.Limit > 0)
            ordered = ordered.Take(filter.Limit);

        return ordered.ToArray();
    }

    public static int ScoreRecord(ObjectWindowRecord record, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return 1;

        var keyText = record.Key.ToString();
        var hexId = record.Key.LocalId.ToString("X6");

        var best = 0;
        best = Math.Max(best, ScoreText(record.EditorId, query, exactBonus: 1000, prefixBonus: 700, containsBonus: 450, fuzzyBonus: 200));
        best = Math.Max(best, ScoreText(record.DisplayName, query, exactBonus: 900, prefixBonus: 620, containsBonus: 400, fuzzyBonus: 170));
        best = Math.Max(best, ScoreText(keyText, query, exactBonus: 950, prefixBonus: 680, containsBonus: 430, fuzzyBonus: 120));
        best = Math.Max(best, ScoreText(hexId, query, exactBonus: 920, prefixBonus: 650, containsBonus: 410, fuzzyBonus: 0));
        return best;
    }

    private static int ScoreText(string? candidate, string query, int exactBonus, int prefixBonus, int containsBonus, int fuzzyBonus)
    {
        if (string.IsNullOrEmpty(candidate))
            return 0;

        if (string.Equals(candidate, query, StringComparison.OrdinalIgnoreCase))
            return exactBonus;

        if (candidate.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            return prefixBonus - Math.Min(candidate.Length - query.Length, 100);

        var idx = candidate.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
            return containsBonus - Math.Min(idx * 2, 100);

        if (fuzzyBonus <= 0)
            return 0;

        return IsSubsequence(query, candidate, out var spread)
            ? Math.Max(1, fuzzyBonus - Math.Min(spread, fuzzyBonus - 1))
            : 0;
    }

    private static bool IsSubsequence(string needle, string haystack, out int spread)
    {
        spread = 0;
        var ni = 0;
        var firstMatch = -1;
        var lastMatch = -1;

        for (var hi = 0; hi < haystack.Length && ni < needle.Length; hi++)
        {
            if (char.ToUpperInvariant(haystack[hi]) == char.ToUpperInvariant(needle[ni]))
            {
                if (firstMatch < 0) firstMatch = hi;
                lastMatch = hi;
                ni++;
            }
        }

        if (ni != needle.Length)
            return false;

        spread = Math.Max(0, (lastMatch - firstMatch + 1) - needle.Length);
        return true;
    }
}
