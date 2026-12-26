using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.LiveState;

public sealed class NativeWorldState
{
    public const string SectionName = "native.world.json";

    private readonly Dictionary<string, HashSet<string>> _linked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _cleared = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _clearedAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dismembered = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _noTravelCells = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _publicCells = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _deaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _criticalStages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _persist = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _damage = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _keywordData = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _lockouts = new(StringComparer.OrdinalIgnoreCase);

    public static NativeWorldState Current { get; } = new();

    public NativeWorkshopState Workshop { get; } = new();

    public LocationRefTypeOverlay LocationRefs { get; } = new();

    public DestructionStore Destruction { get; } = new();

    public bool IsEmpty => _deaths.Count == 0 && _noTravelCells.Count == 0 && _publicCells.Count == 0 && _dismembered.Count == 0 && _criticalStages.Count == 0 && _taken.Count == 0 && _linked.Count == 0 && _cleared.Count == 0 && _persist.Count == 0 && _damage.Count == 0 && _keywordData.Count == 0 && _lockouts.Count == 0 && Workshop.IsEmpty && LocationRefs.IsEmpty && Destruction.IsEmpty;

    public bool PlayerOnElevator { get; private set; }

    public void SetPlayerOnElevator(bool onElevator) => PlayerOnElevator = onElevator;

    public bool IsCleared(string location) => _cleared.Contains(location);

    public double? ClearedAt(string location) => _clearedAt.TryGetValue(location, out var at) ? at : null;

    public void SetCleared(string location, bool cleared) => SetCleared(location, cleared, null);

    public void SetCleared(string location, bool cleared, double? gameHours)
    {
        if (cleared)
        {
            _cleared.Add(location);
            if (gameHours is { } at && double.IsFinite(at)) _clearedAt[location] = at;
        }
        else
        {
            _cleared.Remove(location);
            _clearedAt.Remove(location);
        }
    }

    public bool IsDismembered(string actor, string part) => part.Length > 0
        ? _dismembered.Contains(Row(actor, part))
        : _dismembered.Any(row => row.StartsWith(actor + "|", StringComparison.OrdinalIgnoreCase));

    public void SetDismembered(string actor, string part) => _dismembered.Add(Row(actor, part));

    public int CriticalStageOf(string actor) => (int)_criticalStages.GetValueOrDefault(actor);

    public void SetCriticalStage(string actor, int stage) => _criticalStages[actor] = stage;

    public bool FastTravelDisabledIn(string? cell) => cell is not null && _noTravelCells.Contains(RuntimeFormKey.Normalize(cell) ?? cell);

    public void SetCellFastTravel(string cell, bool enabled)
    {
        var key = RuntimeFormKey.Normalize(cell) ?? cell;
        if (enabled) _noTravelCells.Remove(key);
        else _noTravelCells.Add(key);
    }

    public bool? IsCellPublicOverride(string? cell) =>
        cell is not null && _publicCells.TryGetValue(RuntimeFormKey.Normalize(cell) ?? cell, out var isPublic) ? isPublic : null;

    public void SetCellPublic(string cell, bool isPublic)
    {
        var key = RuntimeFormKey.Normalize(cell) ?? cell;
        _publicCells[key] = isPublic;
    }

    // Constraint: one row per actor, so a death reported again after a load is not counted twice.
    public void RecordDeath(string baseKey, string actor) => _deaths.Add(Row(RuntimeFormKey.Normalize(baseKey) ?? baseKey, actor));

    public int DeadCount(string baseKey)
    {
        var prefix = (RuntimeFormKey.Normalize(baseKey) ?? baseKey) + "|";
        return _deaths.Count(row => row.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public bool PlayerHasTaken(string refKey) => _taken.Contains(refKey);

    public void SetPlayerHasTaken(string refKey, bool taken)
    {
        if (taken) _taken.Add(refKey);
        else _taken.Remove(refKey);
    }

    public void AddLinked(string location, string keyword, string target)
    {
        var key = Row(location, keyword);
        if (!_linked.TryGetValue(key, out var targets)) _linked[key] = targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        targets.Add(target);
    }

    public bool RemoveLinked(string location, string keyword, string target)
    {
        var key = Row(location, keyword);
        if (!_linked.TryGetValue(key, out var targets) || !targets.Remove(target)) return false;
        if (targets.Count == 0) _linked.Remove(key);
        return true;
    }

    public IReadOnlyList<string> LinkedOf(string location, string keyword) =>
        _linked.TryGetValue(Row(location, keyword), out var targets) ? targets.OrderBy(target => target, StringComparer.OrdinalIgnoreCase).ToArray() : [];

    public void SetPersistLocation(string refKey, string? location)
    {
        if (location is null) _persist.Remove(refKey);
        else _persist[refKey] = location;
    }

    public string? PersistLocationOf(string refKey) => _persist.GetValueOrDefault(refKey);

    public double DamageOf(string refKey) => _damage.GetValueOrDefault(refKey);

    public bool AddDamage(string refKey, double amount)
    {
        var total = DamageOf(refKey) + amount;
        if (!double.IsFinite(amount) || amount < 0 || !double.IsFinite(total)) return false;
        _damage[refKey] = total;
        return true;
    }

    public void ClearDamage(string refKey) => _damage.Remove(refKey);

    public double KeywordData(string location, string keyword) => _keywordData.GetValueOrDefault(Row(location, keyword));

    public void SetKeywordData(string location, string keyword, double value)
    {
        var key = Row(location, keyword);
        if (value != 0 || _keywordData.ContainsKey(key)) _keywordData[key] = value;
    }

    public double? TerminalLockoutEnd(string refKey) => _lockouts.TryGetValue(refKey, out var end) ? end : null;

    public void SetTerminalLockout(string refKey, double? endHours)
    {
        if (endHours is { } end && double.IsFinite(end)) _lockouts[refKey] = end;
        else _lockouts.Remove(refKey);
    }

    public void Clear()
    {
        ClearRows();
        Workshop.Clear();
        LocationRefs.Clear();
        Destruction.Clear();
    }

    private void ClearRows()
    {
        _linked.Clear();
        _cleared.Clear();
        _clearedAt.Clear();
        _taken.Clear();
        _dismembered.Clear();
        _noTravelCells.Clear();
        _publicCells.Clear();
        _deaths.Clear();
        _criticalStages.Clear();
        _persist.Clear();
        _damage.Clear();
        _keywordData.Clear();
        _lockouts.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        var sections = Workshop.Sections().Concat(LocationRefs.Sections()).Concat(Destruction.Sections()).ToDictionary(row => row.Key, row => row.Value);
        if (_deaths.Count == 0 && _noTravelCells.Count == 0 && _publicCells.Count == 0 && _dismembered.Count == 0 && _criticalStages.Count == 0 && _taken.Count == 0 && _linked.Count == 0 && _cleared.Count == 0 && _clearedAt.Count == 0 && _persist.Count == 0 && _damage.Count == 0 && _keywordData.Count == 0 && _lockouts.Count == 0) return sections;
        var root = new JsonObject
        {
            ["linked"] = new JsonArray(_linked.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase).SelectMany(row => row.Value.OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .Select(target => (JsonNode?)new JsonArray(JsonValue.Create(row.Key.Split('|')[0]), JsonValue.Create(row.Key.Split('|')[1]), JsonValue.Create(target)))).ToArray()),
            ["cleared"] = Strings(_cleared),
            ["clearedAt"] = Numbers(_clearedAt),
            ["damage"] = Numbers(_damage),
            ["persist"] = new JsonObject(_persist.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase).Select(row => new KeyValuePair<string, JsonNode?>(row.Key, JsonValue.Create(row.Value)))),
            ["keywordData"] = Numbers(_keywordData),
            ["taken"] = Strings(_taken),
            ["dismembered"] = Strings(_dismembered),
            ["noTravelCells"] = Strings(_noTravelCells),
            ["publicCells"] = new JsonObject(_publicCells.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase).Select(row => new KeyValuePair<string, JsonNode?>(row.Key, JsonValue.Create(row.Value)))),
            ["deaths"] = Strings(_deaths),
            ["criticalStages"] = Numbers(_criticalStages),
            ["lockouts"] = new JsonObject(_lockouts.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase).Select(row => new KeyValuePair<string, JsonNode?>(row.Key, JsonValue.Create(row.Value)))),
        };
        sections[SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString());
        return sections;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        Workshop.Apply(sections);
        LocationRefs.Apply(sections);
        Destruction.Apply(sections);
        if (!sections.TryGetValue(SectionName, out var payload))
        {
            ClearRows();
            return;
        }
        List<string[]> linked, cleared, taken, dismembered, noTravelCells, deaths;
        Dictionary<string, string> persist = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, double> damage = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, double> keywordData = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, double> criticalStages = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, double> lockouts = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, double> clearedAt = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, bool> publicCells = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("native world state is not an object");
            linked = Texts(root["linked"]?.AsArray(), 3);
            cleared = Texts(root["cleared"]?.AsArray(), 1);
            ReadNumbers(root, "clearedAt", clearedAt);
            taken = Texts(root["taken"]?.AsArray(), 1);
            dismembered = Texts(root["dismembered"]?.AsArray(), 1);
            noTravelCells = Texts(root["noTravelCells"]?.AsArray(), 1);
            if (root["publicCells"]?.AsObject() is { } pubRows)
                foreach (var row in pubRows)
                    publicCells[row.Key] = row.Value is JsonValue val && val.TryGetValue<bool>(out var flag)
                        ? flag : throw new FormatException("native world state publicCells row is malformed");
            deaths = Texts(root["deaths"]?.AsArray(), 1);
            ReadNumbers(root, "criticalStages", criticalStages);
            if (root["persist"]?.AsObject() is { } rows)
                foreach (var row in rows)
                    persist[row.Key] = Text(row.Value) ?? throw new FormatException("native world state persist row is malformed");
            ReadNumbers(root, "damage", damage);
            if (damage.Values.Any(amount => amount < 0)) throw new FormatException("native world state damage row is malformed");
            ReadNumbers(root, "keywordData", keywordData);
            if (root["lockouts"]?.AsObject() is { } locked)
                foreach (var row in locked)
                    lockouts[row.Key] = row.Value is JsonValue value && value.TryGetValue<double>(out var end) && double.IsFinite(end)
                        ? end : throw new FormatException("native world state lockout row is malformed");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new FormatException("native world state is malformed: " + ex.Message, ex);
        }
        ClearRows();
        foreach (var row in linked) AddLinked(row[0], row[1], row[2]);
        foreach (var row in cleared) _cleared.Add(row[0]);
        foreach (var row in clearedAt) _clearedAt[row.Key] = row.Value;
        foreach (var row in taken) _taken.Add(row[0]);
        foreach (var row in dismembered) _dismembered.Add(row[0]);
        foreach (var row in noTravelCells) _noTravelCells.Add(row[0]);
        foreach (var row in publicCells) _publicCells[row.Key] = row.Value;
        foreach (var row in deaths) _deaths.Add(row[0]);
        foreach (var row in criticalStages) _criticalStages[row.Key] = row.Value;
        foreach (var row in persist) _persist[row.Key] = row.Value;
        foreach (var row in lockouts) _lockouts[row.Key] = row.Value;
        foreach (var row in damage) _damage[row.Key] = row.Value;
        foreach (var row in keywordData) _keywordData[row.Key] = row.Value;
    }

    private static JsonArray Strings(HashSet<string> rows) =>
        new(rows.OrderBy(row => row, StringComparer.OrdinalIgnoreCase).Select(row => (JsonNode?)JsonValue.Create(row)).ToArray());

    private static JsonObject Numbers(Dictionary<string, double> rows) =>
        new(rows.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase).Select(row => new KeyValuePair<string, JsonNode?>(row.Key, JsonValue.Create(row.Value))));

    private static void ReadNumbers(JsonObject root, string name, Dictionary<string, double> target)
    {
        if (root[name]?.AsObject() is not { } rows) return;
        foreach (var row in rows)
            target[row.Key] = row.Value is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number)
                ? number : throw new FormatException($"native world state {name} row is malformed");
    }

    private static string Row(string location, string keyword) => location + "|" + keyword;

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static List<string[]> Texts(JsonArray? rows, int width)
    {
        var parsed = new List<string[]>();
        if (rows is null) return parsed;
        foreach (var row in rows)
        {
            JsonNode?[] cells = width == 1 ? new[] { row } : row is JsonArray array ? array.ToArray() : [];
            if (cells.Length != width || cells.Any(cell => Text(cell) is null))
                throw new FormatException("native world state row is malformed");
            parsed.Add(cells.Select(cell => Text(cell)!).ToArray());
        }
        return parsed;
    }
}
