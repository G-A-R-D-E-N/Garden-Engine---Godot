using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Character;

public sealed class PlayerFactions
{
    public const string SectionName = "player.factions.json";
    public const int SectionVersion = 1;
    public const int NotMember = -1;

    private readonly Dictionary<string, int> _ranks = new(StringComparer.OrdinalIgnoreCase);

    public static PlayerFactions Current { get; } = new();

    public bool IsEmpty => _ranks.Count == 0;

    public IReadOnlyDictionary<string, int> Overrides => _ranks;

    public static string Normalise(string faction) =>
        RecordKey.TryParse(faction?.Trim(), out var plugin, out var local) ? RecordKey.Format(plugin, local) : faction?.Trim() ?? string.Empty;

    public bool SetRank(string faction, int rank)
    {
        var key = Normalise(faction);
        if (key.Length == 0 || rank < 0) return false;
        _ranks[key] = rank;
        return true;
    }

    public bool Leave(string faction)
    {
        var key = Normalise(faction);
        if (key.Length == 0) return false;
        _ranks[key] = NotMember;
        return true;
    }

    public void Clear() => _ranks.Clear();

    public IReadOnlyDictionary<FormKey, int> Merge(IReadOnlyDictionary<FormKey, int>? baseMemberships)
    {
        var merged = new Dictionary<string, KeyValuePair<FormKey, int>>(StringComparer.OrdinalIgnoreCase);
        if (baseMemberships is not null)
            foreach (var pair in baseMemberships) merged[RecordKey.Format(pair.Key)] = pair;
        foreach (var (faction, rank) in _ranks)
        {
            if (rank < 0) merged.Remove(faction);
            else if (RecordKey.TryParse(faction, out var plugin, out var local)) merged[faction] = new KeyValuePair<FormKey, int>(new FormKey(plugin, local), rank);
        }
        return merged.Values.ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    public int Rank(string faction, IReadOnlyDictionary<FormKey, int>? baseMemberships)
    {
        var key = Normalise(faction);
        foreach (var pair in Merge(baseMemberships))
            if (string.Equals(RecordKey.Format(pair.Key), key, StringComparison.OrdinalIgnoreCase)) return pair.Value;
        return NotMember;
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_ranks.Count == 0) return new Dictionary<string, byte[]>();
        var rows = new JsonArray(_ranks.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (JsonNode)new JsonObject { ["faction"] = pair.Key, ["rank"] = pair.Value }).ToArray());
        var root = new JsonObject { ["version"] = SectionVersion, ["factions"] = rows };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("player factions are not an object");
                if ((int?)root["version"] != SectionVersion) throw new FormatException("unsupported player factions version");
                foreach (var node in root["factions"] as JsonArray ?? throw new FormatException("player factions have no list"))
                {
                    var faction = node?["faction"]?.GetValue<string>();
                    var rank = node?["rank"]?.GetValue<int>();
                    if (string.IsNullOrWhiteSpace(faction) || rank is not >= NotMember) throw new FormatException("player faction row is malformed");
                    held[Normalise(faction)] = rank.Value;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("player factions are malformed", ex); }
        }
        _ranks.Clear();
        foreach (var (key, rank) in held) _ranks[key] = rank;
    }
}

public sealed class ActorFactions
{
    public const string SectionName = "actor.factions.json";
    public const int SectionVersion = 1;
    public const int NotMember = PlayerFactions.NotMember;

    private readonly Dictionary<string, Dictionary<string, int>> _rows = new(StringComparer.OrdinalIgnoreCase);

    public static ActorFactions Current { get; } = new();

    public bool IsEmpty => _rows.Count == 0;

    public bool SetRank(string actor, string faction, int rank)
    {
        var key = PlayerFactions.Normalise(faction);
        if (string.IsNullOrWhiteSpace(actor) || key.Length == 0 || rank < 0) return false;
        Row(actor)[key] = rank;
        return true;
    }

    public bool Leave(string actor, string faction)
    {
        var key = PlayerFactions.Normalise(faction);
        if (string.IsNullOrWhiteSpace(actor) || key.Length == 0) return false;
        Row(actor)[key] = NotMember;
        return true;
    }

    public void Clear() => _rows.Clear();

    public int? Changed(string actor, string faction) =>
        _rows.TryGetValue(PlayerFactions.Normalise(actor), out var row) && row.TryGetValue(PlayerFactions.Normalise(faction), out var changed) ? changed : null;

    public int Rank(string actor, string faction, IReadOnlyDictionary<FormKey, int> baseMemberships)
    {
        var key = PlayerFactions.Normalise(faction);
        if (Changed(actor, faction) is { } changed) return changed;
        foreach (var pair in baseMemberships)
            if (string.Equals(RecordKey.Format(pair.Key), key, StringComparison.OrdinalIgnoreCase)) return pair.Value;
        return NotMember;
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_rows.Count == 0) return new Dictionary<string, byte[]>();
        var rows = new JsonArray(_rows.OrderBy(pair => pair.Key, StringComparer.Ordinal).SelectMany(actor =>
            actor.Value.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (JsonNode)new JsonObject { ["actor"] = actor.Key, ["faction"] = pair.Key, ["rank"] = pair.Value })).ToArray());
        var root = new JsonObject { ["version"] = SectionVersion, ["rows"] = rows };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static Dictionary<string, Dictionary<string, int>> Parse(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        if (!sections.TryGetValue(SectionName, out var payload)) return held;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("actor factions are not an object");
            if ((int?)root["version"] != SectionVersion) throw new FormatException("unsupported actor factions version");
            foreach (var node in root["rows"] as JsonArray ?? throw new FormatException("actor factions have no list"))
            {
                var actor = node?["actor"]?.GetValue<string>();
                var faction = node?["faction"]?.GetValue<string>();
                var rank = node?["rank"]?.GetValue<int>();
                if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(faction) || rank is not >= NotMember) throw new FormatException("actor faction row is malformed");
                var key = PlayerFactions.Normalise(actor);
                if (!held.TryGetValue(key, out var row)) held[key] = row = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                row[PlayerFactions.Normalise(faction)] = rank.Value;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("actor factions are malformed", ex); }
        return held;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = Parse(sections);
        _rows.Clear();
        foreach (var (actor, row) in held) _rows[actor] = row;
    }

    private Dictionary<string, int> Row(string actor)
    {
        var key = PlayerFactions.Normalise(actor);
        if (!_rows.TryGetValue(key, out var row)) _rows[key] = row = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        return row;
    }
}

public sealed class GlobalVariables
{
    public const string SectionName = "globals.json";
    public const int SectionVersion = 1;

    private readonly Dictionary<string, double> _values = new(StringComparer.OrdinalIgnoreCase);

    public static GlobalVariables Current { get; } = new();

    public bool IsEmpty => _values.Count == 0;

    public bool Set(string global, double value)
    {
        var key = PlayerFactions.Normalise(global);
        if (key.Length == 0 || !double.IsFinite(value)) return false;
        _values[key] = value;
        return true;
    }

    public double? Mod(string global, double delta, double baseline = 0)
    {
        var key = PlayerFactions.Normalise(global);
        if (key.Length == 0 || !double.IsFinite(delta)) return null;
        var current = _values.TryGetValue(key, out var existing) ? existing : baseline;
        var updated = current + delta;
        if (!double.IsFinite(updated)) return null;
        _values[key] = updated;
        return updated;
    }

    public double? Get(string global) => _values.TryGetValue(PlayerFactions.Normalise(global), out var value) ? value : null;

    public void Clear() => _values.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_values.Count == 0) return new Dictionary<string, byte[]>();
        var rows = new JsonArray(_values.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (JsonNode)new JsonObject { ["global"] = pair.Key, ["value"] = pair.Value }).ToArray());
        var root = new JsonObject { ["version"] = SectionVersion, ["rows"] = rows };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static Dictionary<string, double> Parse(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (!sections.TryGetValue(SectionName, out var payload)) return held;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("global variables are not an object");
            if ((int?)root["version"] != SectionVersion) throw new FormatException("unsupported global variables version");
            foreach (var node in root["rows"] as JsonArray ?? throw new FormatException("global variables have no list"))
            {
                var global = node?["global"]?.GetValue<string>();
                var value = node?["value"]?.GetValue<double>();
                if (string.IsNullOrWhiteSpace(global) || value is not { } number || !double.IsFinite(number)) throw new FormatException("global variable row is malformed");
                held[PlayerFactions.Normalise(global)] = number;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("global variables are malformed", ex); }
        return held;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = Parse(sections);
        _values.Clear();
        foreach (var (global, value) in held) _values[global] = value;
    }
}
