using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Ui.Character;

public sealed class PlayerExperience
{
    public const string SectionName = "player.xp.json";
    private const string TotalKey = "total";
    private const string SpentKey = "spent";
    private const string PerkSpentKey = "perkSpent";

    private readonly int[] _spent = new int[ProgressionCatalog.SpecialAttributeCount];

    private XpCurve _curve = XpCurve.Default;

    public static PlayerExperience Current { get; } = new();

    public event Action? Changed;

    public event Action<long>? Gained;

    public long Total { get; private set; }

    public bool IsEmpty
    {
        get
        {
            if (Total != 0) return false;
            if (SpentOnPerks != 0) return false;
            for (int i = 0; i < _spent.Length; i++)
            {
                if (_spent[i] != 0) return false;
            }
            return true;
        }
    }

    public IReadOnlyList<int> Spent => _spent;

    public int SpentOnPerks { get; private set; }

    public void SpendAttribute(int column)
    {
        if (column < 0 || column >= _spent.Length) return;
        _spent[column]++;
        Changed?.Invoke();
    }

    public void SpendPerkPoint()
    {
        if (SpentOnPerks >= ProgressionCurve.MaxPerkPoints) return;
        SpentOnPerks++;
        Changed?.Invoke();
    }

    public int Level { get; private set; } = 1;

    public double Progress => _curve.Progress(Total, Level);

    public XpCurve Curve
    {
        get => _curve;
        set
        {
            if (value == _curve) return;
            _curve = value;
            Level = _curve.LevelAt(Total);
            Changed?.Invoke();
        }
    }

    public bool Add(long amount)
    {
        if (amount <= 0) return false;
        Total = amount > long.MaxValue - Total ? long.MaxValue : Total + amount;
        Level = _curve.LevelAt(Total);
        Gained?.Invoke(amount);
        Changed?.Invoke();
        return true;
    }

    public void Clear()
    {
        Array.Clear(_spent, 0, _spent.Length);
        SpentOnPerks = 0;
        Set(0);
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (IsEmpty) return new Dictionary<string, byte[]>();
        var spent = new JsonArray();
        for (int i = 0; i < _spent.Length; i++) spent.Add(_spent[i]);
        var row = new JsonObject { [TotalKey] = Total, [SpentKey] = spent, [PerkSpentKey] = SpentOnPerks };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(row.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var total = 0L;
        var spent = new int[_spent.Length];
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var row = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("player experience is not an object");
                total = (row[TotalKey] ?? throw new FormatException("player experience has no total")).GetValue<long>();
                if (total < 0) throw new FormatException("player experience is negative");
                if (row[SpentKey] is JsonArray rows)
                    for (var i = 0; i < spent.Length && i < rows.Count; i++)
                        spent[i] = Math.Clamp(rows[i]?.GetValue<int>() ?? 0, 0, 255);
                SpentOnPerks = row[PerkSpentKey] is { } perkSpent
                    ? Math.Clamp(perkSpent.GetValue<int>(), 0, ProgressionCurve.MaxPerkPoints) : 0;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("player experience is malformed", ex); }
        }
        if (!sections.TryGetValue(SectionName, out _)) SpentOnPerks = 0;
        Array.Copy(spent, _spent, spent.Length);
        Set(total);
    }

    private void Set(long total)
    {
        Total = total;
        Level = _curve.LevelAt(total);
        Changed?.Invoke();
    }
}

public sealed record KnownSettlement(string Id, string Name);

public sealed class PlayerSettlements
{
    public const string SectionName = "player.settlements.json";

    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    public static PlayerSettlements Current { get; } = new();

    public bool IsEmpty => _names.Count == 0;

    public IReadOnlyList<KnownSettlement> All
    {
        get
        {
            if (_names.Count == 0) return Array.Empty<KnownSettlement>();
            var keys = new string[_names.Count];
            _names.Keys.CopyTo(keys, 0);
            Array.Sort(keys, StringComparer.OrdinalIgnoreCase);
            var list = new KnownSettlement[keys.Length];
            for (int i = 0; i < keys.Length; i++) list[i] = new KnownSettlement(keys[i], _names[keys[i]]);
            return list;
        }
    }

    public bool Note(string id, string name)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) return false;
        _names[id] = name;
        return true;
    }

    public void Clear() => _names.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_names.Count == 0) return new Dictionary<string, byte[]>();
        var all = All;
        var rows = new JsonArray();
        for (int i = 0; i < all.Count; i++)
            rows.Add(new JsonObject { ["id"] = all[i].Id, ["name"] = all[i].Name });
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                foreach (var node in JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray ?? throw new FormatException("player settlements are not a list"))
                {
                    var id = node?["id"]?.GetValue<string>();
                    var name = node?["name"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) throw new FormatException("player settlement row is malformed");
                    held[id] = name;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("player settlements are malformed", ex); }
        }
        _names.Clear();
        foreach (var (id, name) in held) _names[id] = name;
    }
}

public sealed class PlayerStats
{
    public const string SectionName = "player.stats.json";
    public const string Kills = "kills";
    public const string LocksPicked = "locks_picked";
    public const string ScriptedPrefix = "script:";
    // Bounds what scripts can add to the save file.
    public const int MaxStats = 1024;
    public const int MaxStatNameLength = 128;

    public static readonly IReadOnlyList<(string Key, string Label)> Counters =
        [(Kills, "Actors killed"), (LocksPicked, "Locks picked")];

    // Stat names reach scripts in any case.
    private readonly Dictionary<string, long> _counts = new(StringComparer.OrdinalIgnoreCase);

    public static PlayerStats Current { get; } = new();

    public bool IsEmpty => _counts.Count == 0;

    public long Count(string key) => _counts.TryGetValue(key, out var count) ? count : 0;

    public bool Add(string key, long amount = 1)
    {
        if (amount <= 0 || !IsKnownCounter(key)) return false;
        var current = Count(key);
        _counts[key] = current > long.MaxValue - amount ? long.MaxValue : current + amount;
        return true;
    }

    public bool AddScripted(string name, long amount)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxStatNameLength) return false;
        var key = ScriptedPrefix + name;
        if (!_counts.ContainsKey(key) && _counts.Count >= MaxStats) return false;
        var current = Count(key);
        var next = amount > 0 && current > long.MaxValue - amount ? long.MaxValue : Math.Max(0, current + amount);
        if (next == 0) _counts.Remove(key);
        else _counts[key] = next;
        return true;
    }

    public long Scripted(string name) => Count(ScriptedPrefix + name);

    public IEnumerable<(string Key, string Label)> Rows() =>
        Counters.Concat(_counts.Keys.Where(key => key.StartsWith(ScriptedPrefix, StringComparison.Ordinal))
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(key => (key, key[ScriptedPrefix.Length..])));

    private static bool IsKnownCounter(string key)
    {
        if (key.StartsWith(ScriptedPrefix, StringComparison.Ordinal)) return key.Length > ScriptedPrefix.Length;
        for (int i = 0; i < Counters.Count; i++)
        {
            if (Counters[i].Key == key) return true;
        }
        return false;
    }

    public void Clear() => _counts.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_counts.Count == 0) return new Dictionary<string, byte[]>();
        var keys = new string[_counts.Count];
        _counts.Keys.CopyTo(keys, 0);
        Array.Sort(keys, StringComparer.Ordinal);
        var row = new JsonObject();
        for (int i = 0; i < keys.Length; i++) row[keys[i]] = _counts[keys[i]];
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(row.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                foreach (var (key, node) in JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("player stats are not an object"))
                {
                    var count = node is null ? throw new FormatException("player stat is empty") : node.GetValue<long>();
                    if (count < 0) throw new FormatException("player stat is negative");
                    if (count > 0 && IsKnownCounter(key)) held[key] = count;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("player stats are malformed", ex); }
        }
        _counts.Clear();
        foreach (var (key, count) in held) _counts[key] = count;
    }
}
