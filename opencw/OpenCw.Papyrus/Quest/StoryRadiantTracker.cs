using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.Papyrus.Quest;

public sealed record StoryRadiantState(
    IReadOnlyDictionary<string, double> LastStart,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> NodeStarts,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Released);

public sealed class StoryRadiantTracker
{
    public const string SectionName = "quests.storycooldowns.json";

    private readonly Dictionary<string, double> _lastStart = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, double>> _nodeStarts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _released = new(StringComparer.OrdinalIgnoreCase);

    public bool HasStarted(string node, FormKey quest) => LastStart(node, quest) is not null;

    public bool InCooldown(string node, FormKey quest, double hoursUntilReset, double now)
    {
        if (hoursUntilReset <= 0 || LastStart(node, quest) is not { } last) return false;
        if (double.IsNaN(now)) return true;
        if (!double.IsNaN(last)) return now - last < hoursUntilReset;
        NotePicked(node, quest, now);
        return true;
    }

    public void NotePicked(string node, FormKey quest, double now)
    {
        if (!_nodeStarts.TryGetValue(node, out var starts))
            _nodeStarts[node] = starts = new(StringComparer.OrdinalIgnoreCase);
        var key = quest.ToString();
        if (!double.IsNaN(now) || !starts.ContainsKey(key)) starts[key] = now;
    }

    public void ObserveClock(double now)
    {
        if (double.IsNaN(now)) return;
        foreach (var starts in _nodeStarts.Values.Append(_lastStart))
            foreach (var quest in starts.Where(pair => double.IsNaN(pair.Value)).Select(pair => pair.Key).ToArray())
                starts[quest] = now;
    }

    public void Forget(string node, FormKey quest)
    {
        var key = quest.ToString();
        if (_nodeStarts.TryGetValue(node, out var starts)) starts.Remove(key);
        if (_lastStart.ContainsKey(key)) Release(node, key);
    }

    private void Release(string node, string quest)
    {
        if (!_released.TryGetValue(node, out var quests))
            _released[node] = quests = new(StringComparer.OrdinalIgnoreCase);
        quests.Add(quest);
    }

    public void Clear()
    {
        _lastStart.Clear();
        _nodeStarts.Clear();
        _released.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        var sections = new Dictionary<string, byte[]>();
        if (_lastStart.Count == 0 && _nodeStarts.Values.All(starts => starts.Count == 0)) return sections;
        var released = new JsonObject(_released.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => KeyValuePair.Create(pair.Key,
                (JsonNode?)Names(pair.Value.OrderBy(quest => quest, StringComparer.OrdinalIgnoreCase)))));
        var nodeStarts = new JsonObject(_nodeStarts.Where(pair => pair.Value.Count > 0)
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)Times(pair.Value))));
        sections[SectionName] = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["lastStart"] = Times(_lastStart),
            ["running"] = new JsonArray(),
            ["nodeStarts"] = nodeStarts,
            ["released"] = released,
        }.ToJsonString());
        return sections;
    }

    public static StoryRadiantState Parse(IReadOnlyDictionary<string, byte[]> saved)
    {
        var lastStart = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var nodeStarts = new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
        var released = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var state = new StoryRadiantState(lastStart, nodeStarts, released);
        if (!saved.TryGetValue(SectionName, out var payload)) return state;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload))!.AsObject();
            ReadTimes(root["lastStart"]!.AsObject(), lastStart);
            if (root["nodeStarts"] is { } nodes)
                foreach (var (node, times) in nodes.AsObject())
                {
                    var starts = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    ReadTimes(times!.AsObject(), starts);
                    nodeStarts[node] = starts;
                }
            if (root["released"] is { } gone)
                foreach (var (node, quests) in gone.AsObject())
                    released[node] = ReadNames(quests!);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or NullReferenceException)
        {
            throw new FormatException("story cooldowns are not readable", error);
        }
        return state;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> saved)
    {
        var state = Parse(saved);
        Clear();
        foreach (var (quest, hours) in state.LastStart) _lastStart[quest] = hours;
        foreach (var (node, starts) in state.NodeStarts)
            _nodeStarts[node] = new Dictionary<string, double>(starts, StringComparer.OrdinalIgnoreCase);
        foreach (var (node, quests) in state.Released)
            _released[node] = new HashSet<string>(quests, StringComparer.OrdinalIgnoreCase);
    }

    private double? LastStart(string node, FormKey quest)
    {
        var key = quest.ToString();
        if (_nodeStarts.TryGetValue(node, out var starts) && starts.TryGetValue(key, out var own)) return own;
        if (_released.TryGetValue(node, out var gone) && gone.Contains(key)) return null;
        return _lastStart.TryGetValue(key, out var unplaced) ? unplaced : null;
    }

    private static JsonArray Names(IEnumerable<string> names) =>
        new(names.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray());

    private static string[] ReadNames(JsonNode source) =>
        source.AsArray().Select(name => name!.GetValue<string>()).ToArray();

    private static JsonObject Times(IReadOnlyDictionary<string, double> times) =>
        new(times.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => KeyValuePair.Create(pair.Key, double.IsFinite(pair.Value) ? (JsonNode?)JsonValue.Create(pair.Value) : null)));

    private static void ReadTimes(JsonObject source, Dictionary<string, double> into)
    {
        foreach (var (quest, hours) in source) into[quest] = hours?.GetValue<double>() ?? double.NaN;
    }
}
