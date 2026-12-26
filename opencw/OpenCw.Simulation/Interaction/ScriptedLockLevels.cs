using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Interaction;

public sealed class ScriptedLockLevels
{
    public const string SectionName = "interaction.locklevels.json";

    private readonly Dictionary<string, int> _levels = new(StringComparer.OrdinalIgnoreCase);

    public static ScriptedLockLevels Current { get; private set; } = new();

    public static event Action<string?>? Changed;

    public static ScriptedLockLevels Begin()
    {
        Current = new();
        Changed?.Invoke(null);
        return Current;
    }

    public IEnumerable<string> References => _levels.Keys;

    public bool TryGet(string refKey, out int level) => _levels.TryGetValue(refKey, out level);

    public void Set(string refKey, int level, int? recordLevel)
    {
        bool changed;
        if (recordLevel == level)
        {
            changed = _levels.Remove(refKey);
        }
        else
        {
            changed = !_levels.TryGetValue(refKey, out var existing) || existing != level;
            _levels[refKey] = level;
        }
        if (changed) NotifyChanged(refKey);
    }

    public void Clear(string refKey)
    {
        if (_levels.Remove(refKey)) NotifyChanged(refKey);
    }

    public bool IsEmpty => _levels.Count == 0;

    public void Clear()
    {
        if (_levels.Count == 0) return;
        _levels.Clear();
        NotifyChanged(null);
    }

    private void NotifyChanged(string? refKey)
    {
        if (ReferenceEquals(this, Current)) Changed?.Invoke(refKey);
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_levels.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonObject(_levels.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)JsonValue.Create(pair.Value))));
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        bool hadAny = _levels.Count > 0;
        _levels.Clear();
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                if (JsonNode.Parse(Encoding.UTF8.GetString(payload)) is JsonObject root)
                {
                    foreach (var (refKey, node) in root)
                        if (node is JsonValue value && value.TryGetValue<int>(out var level) && level >= 0) _levels[refKey] = level;
                }
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                _levels.Clear();
            }
        }
        if (hadAny || _levels.Count > 0) NotifyChanged(null);
    }
}

