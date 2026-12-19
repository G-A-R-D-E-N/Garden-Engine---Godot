using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Interaction;

public sealed class ActorEnableOverrideStore
{
    public const string SectionName = "actor.enable.json";

    private readonly Dictionary<string, bool> _changed = new(StringComparer.OrdinalIgnoreCase);

    public int Version { get; private set; }

    public int Count => _changed.Count;

    public bool Any => _changed.Count > 0;

    public IReadOnlyDictionary<string, bool> Entries => _changed;

    public void Set(string normalizedKey, bool enabled)
    {
        if (!_changed.TryGetValue(normalizedKey, out bool held) || held != enabled)
            Version++;
        _changed[normalizedKey] = enabled;
    }

    public bool Clear(string normalizedKey, string rawKey)
    {
        bool removed = _changed.Remove(normalizedKey) | _changed.Remove(rawKey);
        if (removed)
            Version++;
        return removed;
    }

    public void ClearAll()
    {
        _changed.Clear();
        Version++;
    }

    public bool? StateOf(string normalizedKey, string rawKey)
    {
        if (_changed.TryGetValue(normalizedKey, out bool enabled))
            return enabled;
        if (_changed.TryGetValue(rawKey, out bool raw))
            return raw;
        return null;
    }

    public IReadOnlyDictionary<string, byte[]> SerializeSections()
    {
        if (_changed.Count == 0)
            return new Dictionary<string, byte[]>();

        var keys = new List<string>(_changed.Count);
        foreach (string key in _changed.Keys)
            keys.Add(key);
        keys.Sort(StringComparer.Ordinal);

        var rows = new JsonArray();
        for (int i = 0; i < keys.Count; i++)
        {
            string key = keys[i];
            rows.Add(new JsonObject
            {
                ["ref"] = key,
                ["enabled"] = _changed[key],
            });
        }

        return new Dictionary<string, byte[]>
        {
            [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()),
        };
    }

    public static Dictionary<string, bool> ParseSections(IReadOnlyDictionary<string, byte[]> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        var held = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (!sections.TryGetValue(SectionName, out byte[]? payload))
            return held;
        try
        {
            var array = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray
                ?? throw new FormatException("actor enable states are not a list");
            for (int i = 0; i < array.Count; i++)
            {
                JsonNode? node = array[i];
                string? key = node?["ref"]?.GetValue<string>();
                if (string.IsNullOrEmpty(key))
                    throw new FormatException("an actor enable state has no ref");
                bool enabled = node?["enabled"]?.GetValue<bool>()
                    ?? throw new FormatException("an actor enable state has no enabled flag");
                held[key] = enabled;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new FormatException("actor enable states are malformed", ex);
        }
        return held;
    }

    public void ApplySections(IReadOnlyDictionary<string, byte[]> sections)
    {
        Dictionary<string, bool> held = ParseSections(sections);
        _changed.Clear();
        Version++;
        foreach (var pair in held)
            _changed[pair.Key] = pair.Value;
    }
}
