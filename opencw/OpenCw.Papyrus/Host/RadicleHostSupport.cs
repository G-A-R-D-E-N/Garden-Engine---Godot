using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Papyrus.Host;
public sealed class RadicleLeveledFormSource(RadicleEnvironment env) : IFormListSource, ILeveledListSource
{
    public const int MaxEntries = 255;
    public const int MaxListItems = 65535;

    private static readonly string[] ZoneFlagNames = { "Never Resets", "Match PC Below Minimum Level", "Disable Combat Boundary", "Workshop" };

    private readonly ConcurrentDictionary<string, IReadOnlyList<string>?> _formLists = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LeveledListInfo?> _leveled = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, EncounterZoneInfo?> _zones = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<int?> _respawn = new(() => Gmst(env, "iHoursToRespawnCell"));
    private readonly Lazy<int?> _respawnCleared = new(() => Gmst(env, "iHoursToRespawnCellCleared"));

    public int? HoursToRespawnCell => _respawn.Value;

    public int? HoursToRespawnCellCleared => _respawnCleared.Value;

    public IReadOnlyList<string>? BaseForms(string listKey) => _formLists.GetOrAdd(listKey, key =>
    {
        if (RecordWith(key, "FLST") is not { } record) return null;
        var forms = new List<string>();
        var size = env.TryListSize(record, "FLST\\Items", out var counted) ? Math.Min(counted, MaxListItems) : MaxListItems;
        for (var i = 0; i < size && env.GetField(record, "FLST\\Items", i) is { } text; i++)
            if (RuntimeFormKey.Normalize(text) is { } form) forms.Add(form);
        return forms;
    });

    public LeveledListInfo? List(string listKey) => _leveled.GetOrAdd(listKey, key =>
    {
        if (RecordOf(key) is not { } found || found.Signature is not ("LVLI" or "LVLN")) return null;
        var sig = found.Signature;
        var levels = new List<int>();
        for (var i = 0; i < MaxEntries && env.GetField(found.Record, $"{sig}\\EntryLevel", i) is { } text; i++)
            levels.Add(Number(text) ?? 0);
        return new LeveledListInfo(sig == "LVLI" ? LeveledListKind.Item : LeveledListKind.Actor,
            (LeveledListFlags)(Number(env.GetField(found.Record, $"{sig}\\Flags")) ?? 0), Number(env.GetField(found.Record, $"{sig}\\ChanceNone")) ?? 0, levels);
    });

    public LeveledPickCountOutcome Pick(string listKey, uint level, ulong seed, LeveledFlagsOverride flags) =>
        ToKey(listKey) is { } key
            ? env.LeveledPickCount(key, Math.Clamp(level, 1u, ushort.MaxValue), seed, 1, flags)
            : new LeveledPickCountOutcome(LeveledPickReason.ListMissing, 0, 0, 0, Array.Empty<FormKey>(), Array.Empty<ushort>());

    public EncounterZoneInfo? Zone(string zoneKey) => _zones.GetOrAdd(zoneKey, key =>
    {
        if (RecordWith(key, "ECZN") is not { } record) return null;
        return new EncounterZoneInfo(RuntimeFormKey.Normalize(key) ?? key, Number(env.GetField(record, "ECZN\\MinLevel")) ?? 0,
            Number(env.GetField(record, "ECZN\\MaxLevel")) ?? 0, (EncounterZoneFlags)Flags(env.GetField(record, "ECZN\\Flags"), ZoneFlagNames));
    });

    private Record? RecordWith(string key, string signature) => RecordOf(key) is { } found && found.Signature == signature ? found.Record : null;

    private (Record Record, string Signature)? RecordOf(string key) =>
        ToKey(key) is { } form && env.Winner(form) is { } record ? (record, env.Info(record).Signature) : null;

    private static FormKey? ToKey(string key)
    {
        if (RuntimeFormKey.Normalize(key) is not { } normalized) return null;
        var split = normalized.IndexOf(':');
        return new FormKey(normalized[(split + 1)..], uint.Parse(normalized.AsSpan(0, split), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    private static int? Gmst(RadicleEnvironment env, string editorId) =>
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
