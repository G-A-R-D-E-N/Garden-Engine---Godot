using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Papyrus.Host
{
public sealed class RadicleLeveledFormSource : IFormListSource, ILeveledListSource
{
    private readonly IRecordEnvironment _env;
    private readonly Func<string, double?>? _globalOverlay;
    private readonly Lazy<int?> _respawn;
    private readonly Lazy<int?> _respawnCleared;
    private readonly Lazy<int?> _maxLevelDifference;
    private readonly Lazy<float?> _levelScaling;

    public RadicleLeveledFormSource(IRecordEnvironment env, Func<string, double?>? globalOverlay = null)
    {
        _env = env ?? throw new ArgumentNullException(nameof(env));
        _globalOverlay = globalOverlay;
        _respawn = new(() => BaseGmst(_env, "iHoursToRespawnCell"));
        _respawnCleared = new(() => BaseGmst(_env, "iHoursToRespawnCellCleared"));
        _maxLevelDifference = new(() => BaseGmst(_env, "iMaxPlayerLevelDiff"));
        _levelScaling = new(() => ReadFloatGmst(_env, "fEncounterZoneLevelMult") ?? ReadFloatGmst(_env, "fLevelScalingMult"));
    }

    private static float? ReadFloatGmst(IRecordEnvironment env, string editorId) =>
        env.FindEditorId(editorId, "GMST") is { } record
        && float.TryParse(env.GetField(record, "GMST\\FloatValue"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
        && float.IsFinite(value)
            ? value
            : null;

    public const int MaxEntries = 255;
    public const int MaxListItems = 65535;

    private static readonly string[] ZoneFlagNames = { "Never Resets", "Match PC Below Minimum Level", "Disable Combat Boundary", "Workshop" };

    private readonly ConcurrentDictionary<string, IReadOnlyList<string>?> _formLists = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LeveledListInfo?> _leveled = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, EncounterZoneInfo?> _zones = new(StringComparer.OrdinalIgnoreCase);

    public int? HoursToRespawnCell =>
        Natives.Mcm.McmPapyrusNatives.GameSettingResolver?.TryGetInt("iHoursToRespawnCell") ?? _respawn.Value;

    public int? HoursToRespawnCellCleared =>
        Natives.Mcm.McmPapyrusNatives.GameSettingResolver?.TryGetInt("iHoursToRespawnCellCleared") ?? _respawnCleared.Value;

    public float? LevelScalingMult => _levelScaling.Value;

    public float? RespawnHoursMult => ResolveRespawnHoursMult(_env, _globalOverlay, cleared: false);

    public float? RespawnHoursMultCleared => ResolveRespawnHoursMult(_env, _globalOverlay, cleared: true);

    public int? MaxLevelDifference =>
        Natives.Mcm.McmPapyrusNatives.GameSettingResolver?.TryGetInt("iMaxPlayerLevelDiff") ?? _maxLevelDifference.Value;

    public float? DifficultyLevelMult(EncounterDifficultyModifier modifier) => ResolveDifficultyMult(_env, modifier);

    public static float? ResolveDifficultyMult(IRecordEnvironment env, EncounterDifficultyModifier modifier)
    {
        string? gmst = null;
        if (modifier == EncounterDifficultyModifier.Easy) gmst = "fLeveledActorMultEasy";
        else if (modifier == EncounterDifficultyModifier.Medium) gmst = "fLeveledActorMultMedium";
        else if (modifier == EncounterDifficultyModifier.Hard) gmst = "fLeveledActorMultHard";
        else if (modifier == EncounterDifficultyModifier.VeryHard) gmst = "fLeveledActorMultVeryHard";
        return gmst is null ? 1f : ReadFloatGmst(env, gmst);
    }

    public static EncounterDifficultyModifier ReadDifficultyModifier(IRecordEnvironment env, string? placedRefKey)
    {
        if (string.IsNullOrWhiteSpace(placedRefKey) || ToKey(placedRefKey) is not { } key || env.Winner(key) is not { } record)
            return EncounterDifficultyModifier.None;
        try
        {
            var raw = env.GetField(record, "ACHR\\LevelModifier");
            if (Number(raw) is { } num)
            {
                if (num == 0) return EncounterDifficultyModifier.Easy;
                if (num == 1) return EncounterDifficultyModifier.Medium;
                if (num == 2) return EncounterDifficultyModifier.Hard;
                if (num == 3) return EncounterDifficultyModifier.VeryHard;
            }
            if (string.Equals(raw, "Easy", StringComparison.OrdinalIgnoreCase)) return EncounterDifficultyModifier.Easy;
            if (string.Equals(raw, "Medium", StringComparison.OrdinalIgnoreCase)) return EncounterDifficultyModifier.Medium;
            if (string.Equals(raw, "Hard", StringComparison.OrdinalIgnoreCase)) return EncounterDifficultyModifier.Hard;
            if (string.Equals(raw, "VeryHard", StringComparison.OrdinalIgnoreCase) || string.Equals(raw, "Very Hard", StringComparison.OrdinalIgnoreCase)) return EncounterDifficultyModifier.VeryHard;
        }
        catch (RadicleException)
        {
            return EncounterDifficultyModifier.None;
        }
        return EncounterDifficultyModifier.None;
    }

    public static float? ResolveRespawnHoursMult(IRecordEnvironment env, Func<string, double?>? globalOverlay = null, bool cleared = false)
    {
        if (!OpenCommonwealth.Core.GameDifficulty.IsSurvival) return 1f;
        if (cleared)
            return ReadGlobalFloat(env, "HC_Rule_RespawnMultCleared", globalOverlay)
                ?? ReadGlobalFloat(env, "HC_Rule_CellRespawnMultCleared", globalOverlay)
                ?? ReadFloatGmst(env, "fRespawnMultCleared")
                ?? 4f;
        return ReadGlobalFloat(env, "HC_Rule_RespawnMult", globalOverlay)
            ?? ReadGlobalFloat(env, "HC_Rule_CellRespawnMult", globalOverlay)
            ?? ReadFloatGmst(env, "fRespawnMult")
            ?? 5f;
    }

    private static float? ReadGlobalFloat(IRecordEnvironment env, string editorId, Func<string, double?>? globalOverlay)
    {
        if (env.FindEditorId(editorId, "GLOB") is not { } record) return null;
        var formKey = env.Info(record).FormKey;
        var value = globalOverlay?.Invoke(formKey.ToString()) ?? env.GlobalValue(formKey);
        return value is { } v && double.IsFinite(v) && v > 0 ? (float)v : null;
    }

    public IReadOnlyList<string>? BaseForms(string listKey) => _formLists.GetOrAdd(listKey, key =>
    {
        if (RecordWith(key, "FLST") is not { } record) return null;
        var forms = new List<string>();
        foreach (var resolved in _env.FormLinks(record, "LNAM"))
        {
            if (RuntimeFormKey.Normalize(resolved.ToString()) is not { } form) continue;
            forms.Add(form);
            if (forms.Count >= MaxListItems) break;
        }
        return forms;
    });

    public double? GlobalValue(string globalKey)
    {
        if (_globalOverlay?.Invoke(globalKey) is { } live && double.IsFinite(live))
            return live;
        if (RecordWith(globalKey, "GLOB") is not { } record) return null;
        return double.TryParse(_env.GetField(record, "GLOB\\Value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : null;
    }

    // Every Radicle FO4 schema path List() reads (opencw/native/radicle/src/Radicle/schema/fallout4/fields.json).
    // LVLG = {sig}\UseGlobal; LVSG = LVLI\EpicLootChance; COED = LVLI\EntryOwner/EntryOwnerData/EntryCondition (LVLI only).
    public static IReadOnlyList<string> SchemaPaths(string sig)
    {
        var paths = new List<string>
        {
            $"{sig}\\EntryLevel", $"{sig}\\EntryReference", $"{sig}\\MaxCount", $"{sig}\\UseGlobal",
            $"{sig}\\FilterKeyword", $"{sig}\\FilterChance", $"{sig}\\Flags", $"{sig}\\ChanceNone",
        };
        if (sig == "LVLI")
            paths.AddRange(new[] { "LVLI\\EpicLootChance", "LVLI\\EntryOwner", "LVLI\\EntryOwnerData", "LVLI\\EntryCondition" });
        return paths;
    }

    // Optional parity fields must never take down the whole list: an unknown/invalid path surfaces as RadicleException.
    private string? Optional(Record record, string path, int? index = null)
    {
        try { return _env.GetField(record, path, index ?? 0); }
        catch (RadicleException) { return null; }
    }

    public LeveledListInfo? List(string listKey) => _leveled.GetOrAdd(listKey, key =>
    {
        if (RecordOf(key) is not { } found || found.Signature is not ("LVLI" or "LVLN")) return null;
        var sig = found.Signature;
        var isItem = sig == "LVLI";
        var levels = new List<int>();
        var entryForms = new List<string>();
        var entryCounts = new List<int>();
        var entryChanceNone = new List<int>();
        var hasAnyEntryForm = false;
        var hasAnyEntryChance = false;
        for (var i = 0; i < MaxEntries && _env.GetField(found.Record, $"{sig}\\EntryLevel", i) is { } text; i++)
        {
            levels.Add(Number(text) ?? 0);
            var normalized = RuntimeFormKey.Normalize(Optional(found.Record, $"{sig}\\EntryReference", i)) ?? string.Empty;
            if (normalized.Length > 0) hasAnyEntryForm = true;
            entryForms.Add(normalized);
            entryCounts.Add(Math.Max(1, Number(Optional(found.Record, $"{sig}\\EntryCount", i)) ?? 1));
            var entryChance = Math.Clamp(Number(Optional(found.Record, $"{sig}\\EntryChanceNone", i)) ?? 0, 0, 100);
            if (entryChance > 0) hasAnyEntryChance = true;
            entryChanceNone.Add(entryChance);
        }
        var maxCount = Math.Max(0, Number(Optional(found.Record, $"{sig}\\MaxCount")) ?? 0);
        var chanceGlobal = RuntimeFormKey.Normalize(Optional(found.Record, $"{sig}\\UseGlobal"));
        var epicGlobal = isItem ? RuntimeFormKey.Normalize(Optional(found.Record, "LVLI\\EpicLootChance")) : null;
        var maxLevelDiff = Math.Max(0, Number(Optional(found.Record, $"{sig}\\MaxLevelDifference")) ?? 0);
        var overrideName = isItem ? Optional(found.Record, "LVLI\\OverrideName") : null;
        string? epicKeyword = null;
        List<LeveledKeywordChance>? keywordChances = null;
        for (var i = 0; i < MaxEntries && Optional(found.Record, $"{sig}\\FilterKeyword", i) is { } kwText; i++)
        {
            var kw = RuntimeFormKey.Normalize(kwText) ?? kwText.Trim();
            var chance = Number(Optional(found.Record, $"{sig}\\FilterChance", i)) ?? 0;
            if (!string.IsNullOrWhiteSpace(kw))
                (keywordChances ??= new List<LeveledKeywordChance>()).Add(new LeveledKeywordChance(kw, chance));
        }
        List<LeveledEntryExtraData?>? extraData = null;
        if (isItem)
        {
            for (var i = 0; i < levels.Count; i++)
            {
                var owner = RuntimeFormKey.Normalize(Optional(found.Record, "LVLI\\EntryOwner", i));
                var ownerData = Number(Optional(found.Record, "LVLI\\EntryOwnerData", i)) ?? 0;
                var rank = owner is not null && RecordOf(owner) is { Signature: "FACT" } ? ownerData : 0;
                var condText = Optional(found.Record, "LVLI\\EntryCondition", i);
                var hasCond = double.TryParse(condText, NumberStyles.Float, CultureInfo.InvariantCulture, out var cond) && double.IsFinite(cond);
                if (owner is not null || rank != 0 || hasCond)
                {
                    extraData ??= new List<LeveledEntryExtraData?>(Enumerable.Repeat<LeveledEntryExtraData?>(null, levels.Count));
                    extraData[i] = new LeveledEntryExtraData(owner, rank, hasCond ? Math.Clamp(cond, 0.0, 1.0) : 1.0);
                }
            }
        }
        return new LeveledListInfo(
            isItem ? LeveledListKind.Item : LeveledListKind.Actor,
            (LeveledListFlags)(Number(_env.GetField(found.Record, $"{sig}\\Flags")) ?? 0),
            Number(_env.GetField(found.Record, $"{sig}\\ChanceNone")) ?? 0,
            levels,
            maxCount,
            chanceGlobal,
            epicGlobal,
            keywordChances,
            extraData,
            hasAnyEntryForm ? entryForms : null,
            maxLevelDiff,
            string.IsNullOrWhiteSpace(overrideName) ? null : overrideName,
            epicKeyword,
            hasAnyEntryChance ? entryChanceNone : null,
            entryCounts.Count > 0 ? entryCounts : null);
    });

    public LeveledPickCountOutcome Pick(string listKey, uint level, ulong seed, LeveledFlagsOverride flags) =>
        ToKey(listKey) is { } key
            ? _env.LeveledPickCount(key, Math.Clamp(level, 1u, ushort.MaxValue), seed, 1, flags)
            : new LeveledPickCountOutcome(LeveledPickReason.ListMissing, 0, 0, 0, Array.Empty<FormKey>(), Array.Empty<ushort>());

    public EncounterZoneInfo? Zone(string zoneKey) => _zones.GetOrAdd(zoneKey, key =>
    {
        if (RecordWith(key, "ECZN") is not { } record) return null;
        return new EncounterZoneInfo(RuntimeFormKey.Normalize(key) ?? key, Number(_env.GetField(record, "ECZN\\MinLevel")) ?? 0,
            Number(_env.GetField(record, "ECZN\\MaxLevel")) ?? 0, (EncounterZoneFlags)Flags(_env.GetField(record, "ECZN\\Flags"), ZoneFlagNames));
    });

    private Record? RecordWith(string key, string signature) => RecordOf(key) is { } found && found.Signature == signature ? found.Record : null;

    private (Record Record, string Signature)? RecordOf(string key) =>
        ToKey(key) is { } form && _env.Winner(form) is { } record ? (record, _env.Info(record).Signature) : null;

    private static FormKey? ToKey(string key)
    {
        if (RuntimeFormKey.Normalize(key) is not { } normalized) return null;
        if (normalized.StartsWith("Dynamic:", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("Built:", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("Dropped:", StringComparison.OrdinalIgnoreCase))
            return null;
        var split = normalized.IndexOf(':');
        if (split <= 0 || split == normalized.Length - 1) return null;
        var local = uint.Parse(normalized.AsSpan(0, split), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (local > 0xFFFFFFu) return null;
        return new FormKey(normalized[(split + 1)..], local);
    }

    private static int? BaseGmst(IRecordEnvironment env, string editorId) =>
        env.FindEditorId(editorId, "GMST") is { } record ? Number(env.GetField(record, "GMST\\IntegerValue")) : null;

    internal static int? Number(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(trimmed.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) ? hex : null;
        return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    internal static int Flags(string? text, IReadOnlyList<string> names)
    {
        if (Number(text) is { } value) return value;
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var bits = 0;
        foreach (var part in text.Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            for (var bit = 0; bit < names.Count; bit++)
                if (string.Equals(part, names[bit], StringComparison.OrdinalIgnoreCase)) bits |= 1 << bit;
        return bits;
    }
}

public sealed record SavedInstanceId(int Kind, string Base, string Discriminator, string Script)
{
    public string Name => $"{Script} on {Base}{(Discriminator.Length > 0 ? ":" + Discriminator : "")}";
}

public sealed record SavedReference(SavedInstanceId Holder, string Variable, string Type, string State, SavedInstanceId Target, bool Nested)
{
    public string Name => $"{Holder.Name}.{Variable} -> {Target.Name}{(Nested ? " (inside an array or struct)" : "")}";
}

public static class StateReferences
{
    private const int MaxDepth = 64;

    public static IReadOnlyList<SavedReference> Scan(string blob)
    {
        if (JsonNode.Parse(blob) is not JsonObject root || root["instances"] is not JsonArray instances) return Array.Empty<SavedReference>();
        var pool = root["pool"] as JsonArray ?? new JsonArray();
        var ids = instances.Select(Identity).ToArray();
        var found = new List<SavedReference>();
        for (var index = 0; index < instances.Count; ++index)
        {
            if (ids[index] is not { } holder || instances[index]?["variables"] is not JsonArray variables) continue;
            foreach (var pair in variables)
            {
                if (pair is not JsonArray { Count: 2 } entry || entry[0] is not JsonValue name || !name.TryGetValue<string>(out var variable)) continue;
                Visit(entry[1], holder, variable, 0, ids, pool, new HashSet<int>(), found);
            }
        }
        return found;
    }

    // Copies the retained instances `carried` picks into a fresh capture, so saving before they bind again keeps them.
    public static (string Blob, IReadOnlyList<ulong> Engine) Carry(string current, string retained, Func<SavedInstanceId, bool> carried,
        IReadOnlyDictionary<ulong, ulong> remap, IEnumerable<SavedReference> unbound)
    {
        var root = JsonNode.Parse(current)!.AsObject();
        var old = JsonNode.Parse(retained)!.AsObject();
        JsonArray instances = root["instances"]!.AsArray(), pool = root["pool"]!.AsArray(), engine = root["engine"]!.AsArray();
        JsonArray oldInstances = old["instances"]!.AsArray(), oldPool = old["pool"]!.AsArray();

        var live = new Dictionary<SavedInstanceId, int>();
        for (var index = 0; index < instances.Count; ++index)
            if (Identity(instances[index]) is { } id) live[Folded(id)] = index;
        var target = new int?[oldInstances.Count];
        var copies = new List<(JsonNode Source, int At)>();
        for (var index = 0; index < oldInstances.Count; ++index)
        {
            if (Identity(oldInstances[index]) is not { } id) continue;
            var present = live.TryGetValue(Folded(id), out var at);
            if (present) target[index] = at;
            if (!carried(id)) continue;
            if (!present)
            {
                at = instances.Count;
                instances.Add((JsonNode?)null);
                target[index] = live[Folded(id)] = at;
            }
            copies.Add((oldInstances[index]!, at));
        }

        var pooled = new Dictionary<int, int>();
        JsonNode Copy(JsonNode value)
        {
            var node = value.DeepClone().AsObject();
            switch (Text(node["t"]))
            {
                case "o" when Number(node["i"]) is { } i:
                    if (i >= 0 && i < target.Length && target[i] is { } moved) node["i"] = moved;
                    else node.Remove("i");
                    break;
                case "e":
                    if (!ulong.TryParse(Text(node["h"]), NumberStyles.None, CultureInfo.InvariantCulture, out var saved)
                        || !remap.TryGetValue(saved, out var handle)) return new JsonObject { ["t"] = "n" };
                    var text = handle.ToString(CultureInfo.InvariantCulture);
                    node["h"] = text;
                    if (!engine.Any(listed => Text(listed) == text)) engine.Add((JsonNode?)JsonValue.Create(text));
                    break;
                case "a" or "st" when Number(node["r"]) is { } slot:
                    node["r"] = Pooled(slot);
                    break;
            }
            return node;
        }

        int Pooled(int slot)
        {
            if (pooled.TryGetValue(slot, out var at)) return at;
            at = pooled[slot] = pool.Count;
            pool.Add((JsonNode?)null);
            var entry = oldPool[slot]!.DeepClone().AsObject();
            if (entry["e"] is JsonArray elements)
                for (var i = 0; i < elements.Count; ++i) elements[i] = Copy(elements[i]!);
            if (entry["m"] is JsonArray members)
                foreach (var member in members) member![1] = Copy(member[1]!);
            pool[at] = entry;
            return at;
        }

        foreach (var (source, at) in copies)
        {
            var instance = source.DeepClone().AsObject();
            foreach (var pair in instance["variables"]!.AsArray()) pair![1] = Copy(pair[1]!);
            instances[at] = instance;
        }

        foreach (var reference in unbound)
        {
            if (reference.Nested || !live.TryGetValue(Folded(reference.Holder), out var holder)
                || !live.TryGetValue(Folded(reference.Target), out var to)) continue;
            foreach (var pair in instances[holder]!["variables"]!.AsArray())
                if (string.Equals(Text(pair![0]), reference.Variable, StringComparison.OrdinalIgnoreCase) && Text(pair[1]!["t"]) == "n")
                    pair[1] = new JsonObject { ["t"] = "o", ["i"] = to, ["type"] = reference.Type, ["state"] = reference.State };
        }

        // Radicle's reader takes no short escapes such as \n.
        var blob = Regex.Replace(root.ToJsonString(), @"\\(.)", match => match.Groups[1].Value switch
        {
            "b" => @"\u0008",
            "t" => @"\u0009",
            "n" => @"\u000a",
            "f" => @"\u000c",
            "r" => @"\u000d",
            _ => match.Value,
        });
        return (blob, engine.Select(handle => ulong.Parse(Text(handle), CultureInfo.InvariantCulture)).ToArray());
    }

    private static SavedInstanceId Folded(SavedInstanceId id) => id with { Script = id.Script.ToLowerInvariant() };

    private static void Visit(JsonNode? value, SavedInstanceId holder, string variable, int depth, SavedInstanceId?[] ids, JsonArray pool, HashSet<int> seen, List<SavedReference> found)
    {
        if (value is not JsonObject node || node["t"] is not JsonValue tag || !tag.TryGetValue<string>(out var kind)) return;
        if (kind == "o")
        {
            if (Number(node["i"]) is { } target && target >= 0 && target < ids.Length && ids[target] is { } id)
                found.Add(new SavedReference(holder, variable, Text(node["type"]), Text(node["state"]), id, depth > 0));
            return;
        }
        if (depth >= MaxDepth || kind is not ("a" or "st") || Number(node["r"]) is not { } slot || slot < 0 || slot >= pool.Count || !seen.Add(slot)) return;
        if (pool[slot] is not JsonObject entry) return;
        if (entry["e"] is JsonArray elements)
            foreach (var element in elements) Visit(element, holder, variable, depth + 1, ids, pool, seen, found);
        if (entry["m"] is JsonArray members)
            foreach (var member in members)
                if (member is JsonArray { Count: 2 } pair) Visit(pair[1], holder, variable, depth + 1, ids, pool, seen, found);
    }

    private static SavedInstanceId? Identity(JsonNode? node)
    {
        if (node?["owner"] is not JsonObject owner || Number(owner["kind"]) is not { } kind) return null;
        var script = Text(node["script"]);
        return script.Length == 0 ? null : new SavedInstanceId(kind, Text(owner["base"]), Text(owner["disc"]), script);
    }

    private static int? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
}
}

namespace OpenCommonwealth.Services.Papyrus.Records
{
using System;
using System.Collections.Generic;
using Radicle.Interop;

public readonly record struct ArmorBipedSlotFacts(bool HasBod2, uint FirstPersonFlags);

public sealed record QuestStructureFacts(QuestStoredStructure Structure, bool ObjectivesSupported, IReadOnlyList<int> ObjectiveIndices);

public interface IRecordEnvironment
{
    Record? Winner(FormKey key);
    RecordInfo Info(Record record);
    string? GetField(Record record, string path, int index = 0);
    bool TryListSize(Record record, string path, out int size);
    Record? FindEditorId(string editorId, string? signature = null);
    IReadOnlyList<Record> LiveWinnersOf(string signature);
    FormKey? ResolveFormId(Record record, uint rawFormId);
    SceneFragmentsResult SceneFragments(Record record);
    Scene SceneRecord(Record record);
    CellInfo CellRecord(Record record);
    RecordContainer ContainerRecord(Record record);
    Package PackageRecord(Record record);
    PlacedReference PlacedReference(Record record);
    LocationRefTypes LocationRefTypes(Record record);
    ArmorBipedSlotFacts ArmorBipedSlots(Record record);
    bool TryScripts(Record record, out IReadOnlyList<VmadScriptInfo> scripts);
    IReadOnlyList<RadicleTypedCondition> ConditionParameters(Record record, IReadOnlyList<RadicleCondition> rows);
    IReadOnlyList<ConditionInput> ConditionInputs(Record record, IReadOnlyList<RadicleCondition> rows, IConditionLiveState state);
    LeveledPickCountOutcome LeveledPickCount(FormKey key, uint level, ulong seed, uint count, LeveledFlagsOverride flags);
    Weather WeatherRecord(Record record);
    float? WeatherVolatilityMult(Record record);
    Climate ClimateRecord(Record record);
    IReadOnlyList<RegionWeather> RegionWeathers(Record record);
    double? GlobalConstantValue(FormKey global);
    double? GlobalValue(FormKey global);
    string? SceneActionTypeName(ushort type);
    IReadOnlyList<EnvQuestBulkRow> ReadQuestBulk();
    QuestRuntimeData ReadQuestRuntime(FormKey quest);
    IReadOnlyList<QuestRuntimePropertyEntry> ReadQuestProperties(FormKey quest);
    QuestStructureFacts? ReadQuestStructure(FormKey quest);
    void BindRuntimeFormData(PapyrusRuntime runtime, Func<PapyrusObjectRef, FormKey?> formKeyOf, Func<FormKey, ulong?> objectFor);
    FormKey? PrimaryModelMaterialSwap(Record record);
    float? PrimaryModelColorRemappingIndex(Record record);
    FormKey? PlacedMaterialSwap(Record record);
    IReadOnlyList<FormKey> FormLinks(Record record, string subrecord);
    FormKey? ResolveCell(string id);
    IReadOnlyList<StaticPart> StaticCollection(Record record);
    IReadOnlyList<MaterialSubstitution> MaterialSwap(Record record);
    bool GetRecordFlag(Record record, string path);
    BendableSpline BendableSpline(Record record);
    TextureSetInfo TextureSet(Record record);
    IReadOnlyList<RecordReferenceHit> ReferencedBy(FormKey key);
    IReadOnlyList<PluginInfo> Plugins { get; }
}
}
