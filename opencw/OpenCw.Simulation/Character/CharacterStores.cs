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

    private readonly int[] _spent = new int[ProgressionCatalog.SpecialAttributeCount];

    private XpCurve _curve = XpCurve.Default;

    public static PlayerExperience Current { get; } = new();

    public event Action? Changed;

    public event Action<long>? Gained;

    public long Total { get; private set; }

    public bool IsEmpty => Total == 0 && _spent.All(v => v == 0);

    public IReadOnlyList<int> Spent => _spent;

    public void SpendAttribute(int column)
    {
        if (column < 0 || column >= _spent.Length) return;
        _spent[column]++;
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
        Set(0);
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (IsEmpty) return new Dictionary<string, byte[]>();
        var row = new JsonObject { [TotalKey] = Total, [SpentKey] = new JsonArray(_spent.Select(v => (JsonNode)v).ToArray()) };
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
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("player experience is malformed", ex); }
        }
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

    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);

    public static PlayerSettlements Current { get; } = new();

    public bool IsEmpty => _names.Count == 0;

    public IReadOnlyList<KnownSettlement> All =>
        _names.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new KnownSettlement(pair.Key, pair.Value)).ToArray();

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
        var rows = new JsonArray(All.Select(known => (JsonNode)new JsonObject { ["id"] = known.Id, ["name"] = known.Name }).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, string>(StringComparer.Ordinal);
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

    public static readonly IReadOnlyList<(string Key, string Label)> Counters =
        [(Kills, "Actors killed"), (LocksPicked, "Locks picked")];

    private readonly Dictionary<string, long> _counts = new(StringComparer.Ordinal);

    public static PlayerStats Current { get; } = new();

    public bool IsEmpty => _counts.Count == 0;

    public long Count(string key) => _counts.TryGetValue(key, out var count) ? count : 0;

    public bool Add(string key, long amount = 1)
    {
        if (amount <= 0 || !Counters.Any(counter => counter.Key == key)) return false;
        _counts[key] = Count(key) + amount;
        return true;
    }

    public void Clear() => _counts.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_counts.Count == 0) return new Dictionary<string, byte[]>();
        var row = new JsonObject();
        foreach (var (key, count) in _counts.OrderBy(pair => pair.Key, StringComparer.Ordinal)) row[key] = count;
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(row.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, long>(StringComparer.Ordinal);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                foreach (var (key, node) in JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("player stats are not an object"))
                {
                    var count = node is null ? throw new FormatException("player stat is empty") : node.GetValue<long>();
                    if (count < 0) throw new FormatException("player stat is negative");
                    if (count > 0 && Counters.Any(counter => counter.Key == key)) held[key] = count;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("player stats are malformed", ex); }
        }
        _counts.Clear();
        foreach (var (key, count) in held) _counts[key] = count;
    }
}
