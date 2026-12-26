using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Core;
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

    public int Version { get; private set; }

    public IReadOnlyDictionary<string, int> Overrides => _ranks;

    public static string Normalise(string faction) =>
        RecordKey.TryParse(faction?.Trim(), out var plugin, out var local) ? RecordKey.Format(plugin, local) : faction?.Trim() ?? string.Empty;

    public bool SetRank(string faction, int rank)
    {
        var key = Normalise(faction);
        if (key.Length == 0 || rank < 0) return false;
        _ranks[key] = rank;
        Version++;
        return true;
    }

    public bool Leave(string faction)
    {
        var key = Normalise(faction);
        if (key.Length == 0) return false;
        _ranks[key] = NotMember;
        Version++;
        return true;
    }

    public void Clear()
    {
        _ranks.Clear();
        Version++;
    }

    public IReadOnlyDictionary<FormKey, int> Merge(IReadOnlyDictionary<FormKey, int>? baseMemberships) => Overlay(baseMemberships, _ranks);

    internal static IReadOnlyDictionary<FormKey, int> Overlay(IReadOnlyDictionary<FormKey, int>? baseMemberships, IReadOnlyDictionary<string, int> changes)
    {
        var merged = new Dictionary<string, KeyValuePair<FormKey, int>>(StringComparer.OrdinalIgnoreCase);
        if (baseMemberships is not null)
            foreach (var pair in baseMemberships) merged[RecordKey.Format(pair.Key)] = pair;
        foreach (var (faction, rank) in changes)
        {
            if (rank < 0) merged.Remove(faction);
            else if (RecordKey.TryParse(faction, out var plugin, out var local)) merged[faction] = new KeyValuePair<FormKey, int>(new FormKey(plugin, local), rank);
        }
        var result = new Dictionary<FormKey, int>(merged.Count);
        foreach (var pair in merged.Values) result.Add(pair.Key, pair.Value);
        return result;
    }

    public int Rank(string faction, IReadOnlyDictionary<FormKey, int>? baseMemberships)
    {
        var key = Normalise(faction);
        if (key.Length == 0) return NotMember;
        if (_ranks.TryGetValue(key, out var changed)) return changed;
        if (baseMemberships is null) return NotMember;
        foreach (var pair in baseMemberships)
            if (string.Equals(RecordKey.Format(pair.Key), key, StringComparison.OrdinalIgnoreCase)) return pair.Value;
        return NotMember;
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_ranks.Count == 0) return new Dictionary<string, byte[]>();
        var keys = new string[_ranks.Count];
        _ranks.Keys.CopyTo(keys, 0);
        Array.Sort(keys, StringComparer.Ordinal);
        var rows = new JsonArray();
        for (int i = 0; i < keys.Length; i++)
            rows.Add(new JsonObject { ["faction"] = keys[i], ["rank"] = _ranks[keys[i]] });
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
        Version++;
    }
}

public sealed class ActorFactions
{
    public const string SectionName = "actor.factions.json";
    public const int SectionVersion = 1;
    public const int RelationsSectionVersion = 2;
    public const int NotMember = PlayerFactions.NotMember;

    private readonly Dictionary<string, Dictionary<string, int>> _rows = new(StringComparer.OrdinalIgnoreCase);

    public ActorFactions(FactionStances? stances = null) => Stances = stances ?? new FactionStances();

    public static ActorFactions Current { get; } = new(FactionStances.Current);

    public FactionStances Stances { get; }

    public int Version { get; private set; }

    public bool IsEmpty => _rows.Count == 0 && Stances.IsEmpty;

    public bool HasChanges(string actor)
    {
        lock (_rows) return _rows.ContainsKey(PlayerFactions.Normalise(actor));
    }

    public bool SetRank(string actor, string faction, int rank)
    {
        var key = PlayerFactions.Normalise(faction);
        if (string.IsNullOrWhiteSpace(actor) || key.Length == 0 || rank < 0) return false;
        lock (_rows)
        {
            Row(actor)[key] = rank;
            Version++;
        }
        return true;
    }

    public bool Leave(string actor, string faction)
    {
        var key = PlayerFactions.Normalise(faction);
        if (string.IsNullOrWhiteSpace(actor) || key.Length == 0) return false;
        lock (_rows)
        {
            Row(actor)[key] = NotMember;
            Version++;
        }
        return true;
    }

    public bool LeaveAll(string actor, IReadOnlyDictionary<FormKey, int> baseMemberships)
    {
        if (string.IsNullOrWhiteSpace(actor)) return false;
        lock (_rows)
        {
            var row = Row(actor);
            foreach (var faction in baseMemberships.Keys) row[PlayerFactions.Normalise(RecordKey.Format(faction))] = NotMember;
            foreach (var key in new List<string>(row.Keys)) row[key] = NotMember;
            Version++;
        }
        return true;
    }

    public void Clear()
    {
        Stances.Clear();
        lock (_rows)
        {
            _rows.Clear();
            Version++;
        }
    }

    /* Requires: writes, Merge, Sections and IsEmpty are main thread only; dialogue workers call Changed, so it and every write lock. */
    public int? Changed(string actor, string faction)
    {
        lock (_rows)
            return _rows.TryGetValue(PlayerFactions.Normalise(actor), out var row) && row.TryGetValue(PlayerFactions.Normalise(faction), out var changed) ? changed : null;
    }

    public IReadOnlyDictionary<FormKey, int> Merge(string actor, IReadOnlyDictionary<FormKey, int> baseMemberships) =>
        _rows.TryGetValue(PlayerFactions.Normalise(actor), out var row) ? PlayerFactions.Overlay(baseMemberships, row) : baseMemberships;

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
        if (IsEmpty) return new Dictionary<string, byte[]>();
        var actors = new string[_rows.Count];
        _rows.Keys.CopyTo(actors, 0);
        Array.Sort(actors, StringComparer.Ordinal);
        var rows = new JsonArray();
        for (int i = 0; i < actors.Length; i++)
        {
            string actorKey = actors[i];
            var map = _rows[actorKey];
            var factions = new string[map.Count];
            map.Keys.CopyTo(factions, 0);
            Array.Sort(factions, StringComparer.Ordinal);
            for (int j = 0; j < factions.Length; j++)
            {
                string factionKey = factions[j];
                rows.Add(new JsonObject { ["actor"] = actorKey, ["faction"] = factionKey, ["rank"] = map[factionKey] });
            }
        }
        var relations = new JsonArray();
        foreach (var (from, to, stance) in Stances.Rows())
            relations.Add(new JsonObject { ["from"] = from, ["to"] = to, ["stance"] = stance.ToString() });
        var root = new JsonObject { ["version"] = relations.Count == 0 ? SectionVersion : RelationsSectionVersion, ["rows"] = rows };
        if (relations.Count > 0) root["relations"] = relations;
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static Dictionary<string, Dictionary<string, int>> Parse(IReadOnlyDictionary<string, byte[]> sections) => Parse(sections, out _);

    private static Dictionary<string, Dictionary<string, int>> Parse(IReadOnlyDictionary<string, byte[]> sections, out List<(string From, string To, FactionStance Stance)> relations)
    {
        relations = [];
        var held = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        if (!sections.TryGetValue(SectionName, out var payload)) return held;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("actor factions are not an object");
            if ((int?)root["version"] is not (SectionVersion or RelationsSectionVersion)) throw new FormatException("unsupported actor factions version");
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
            if (root["relations"] is { } relationList)
                foreach (var node in relationList as JsonArray ?? throw new FormatException("actor faction relations have no list"))
                    relations.Add(ReadRelation(node));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("actor factions are malformed", ex); }
        return held;
    }

    private static (string From, string To, FactionStance Stance) ReadRelation(JsonNode? node)
    {
        var from = node?["from"]?.GetValue<string>();
        var to = node?["to"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)
            || !Enum.TryParse<FactionStance>(node?["stance"]?.GetValue<string>(), out var stance) || !Enum.IsDefined(stance))
            throw new FormatException("faction relation row is malformed");
        return (PlayerFactions.Normalise(from), PlayerFactions.Normalise(to), stance);
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = Parse(sections, out var relations);
        Stances.Replace(relations);
        lock (_rows)
        {
            _rows.Clear();
            foreach (var (actor, row) in held) _rows[actor] = row;
            Version++;
        }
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
        var keys = new string[_values.Count];
        _values.Keys.CopyTo(keys, 0);
        Array.Sort(keys, StringComparer.Ordinal);
        var rows = new JsonArray();
        for (int i = 0; i < keys.Length; i++)
            rows.Add(new JsonObject { ["global"] = keys[i], ["value"] = _values[keys[i]] });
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
