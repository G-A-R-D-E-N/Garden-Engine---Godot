using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed class LocationRefTypeOverlay
{
    private readonly Dictionary<string, Dictionary<string, string>> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _removed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _cleared = new(StringComparer.OrdinalIgnoreCase);

    public void SetLocRefType(string referenceKey, string locationKey, string? refTypeKey)
    {
        if (refTypeKey is null)
        {
            if (_entries.TryGetValue(referenceKey, out var existing))
            {
                existing.Remove(locationKey);
                if (existing.Count == 0) _entries.Remove(referenceKey);
            }
            if (!_removed.TryGetValue(referenceKey, out var removed))
                _removed[referenceKey] = removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            removed.Add(locationKey);
            return;
        }
        _removed.GetValueOrDefault(referenceKey)?.Remove(locationKey);
        if (!_entries.TryGetValue(referenceKey, out var locations))
            _entries[referenceKey] = locations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        locations[locationKey] = refTypeKey;
    }

    public void ClearFromOldLocations(string referenceKey)
    {
        _entries.Remove(referenceKey);
        _removed.Remove(referenceKey);
        _cleared.Add(referenceKey);
    }

    public bool Overrides(string referenceKey, string locationKey) =>
        _cleared.Contains(referenceKey)
        || (_entries.TryGetValue(referenceKey, out var locations) && locations.ContainsKey(locationKey))
        || (_removed.TryGetValue(referenceKey, out var removed) && removed.Contains(locationKey));

    public IReadOnlyList<string> RefsOf(string locationKey, string refTypeKey) =>
        _entries.Where(entry => entry.Value.TryGetValue(locationKey, out var type) && string.Equals(type, refTypeKey, StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.Key).ToArray();

    public IReadOnlyDictionary<string, string> LocationsOf(string referenceKey) =>
        _entries.TryGetValue(referenceKey, out var locations) ? locations : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public void Clear()
    {
        _entries.Clear();
        _removed.Clear();
        _cleared.Clear();
    }

    public const string SectionName = "native.locrefs.json";

    public bool IsEmpty => _entries.Count == 0 && _removed.Count == 0 && _cleared.Count == 0;

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (IsEmpty) return new Dictionary<string, byte[]>();
        var root = new JsonObject
        {
            ["entries"] = new JsonObject(_entries.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase).Select(row => new KeyValuePair<string, JsonNode?>(
                row.Key, new JsonObject(row.Value.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase).Select(entry => new KeyValuePair<string, JsonNode?>(entry.Key, JsonValue.Create(entry.Value))))))),
            ["removed"] = new JsonObject(_removed.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase).Select(row => new KeyValuePair<string, JsonNode?>(
                row.Key, new JsonArray(row.Value.OrderBy(key => key, StringComparer.OrdinalIgnoreCase).Select(key => (JsonNode?)JsonValue.Create(key)).ToArray())))),
            ["cleared"] = new JsonArray(_cleared.OrderBy(key => key, StringComparer.OrdinalIgnoreCase).Select(key => (JsonNode?)JsonValue.Create(key)).ToArray()),
        };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var entries = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var removed = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var cleared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("location reference type state is not an object");
                foreach (var row in root["entries"]?.AsObject() ?? new JsonObject())
                    entries[row.Key] = row.Value!.AsObject().ToDictionary(entry => entry.Key, entry => Text(entry.Value), StringComparer.OrdinalIgnoreCase);
                foreach (var row in root["removed"]?.AsObject() ?? new JsonObject())
                    removed[row.Key] = new HashSet<string>(row.Value!.AsArray().Select(Text), StringComparer.OrdinalIgnoreCase);
                foreach (var key in root["cleared"]?.AsArray() ?? new JsonArray())
                    cleared.Add(Text(key));
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException)
            {
                throw new FormatException("location reference type state is malformed: " + ex.Message, ex);
            }
        }
        Clear();
        foreach (var row in entries) _entries[row.Key] = row.Value;
        foreach (var row in removed) _removed[row.Key] = row.Value;
        _cleared.UnionWith(cleared);
    }

    private static string Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : throw new FormatException("location reference type state key is malformed");
}
