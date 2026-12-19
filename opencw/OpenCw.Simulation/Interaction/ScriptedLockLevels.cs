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

    public static ScriptedLockLevels Begin() => Current = new();

    public bool TryGet(string refKey, out int level) => _levels.TryGetValue(refKey, out level);

    public void Set(string refKey, int level, int? recordLevel)
    {
        if (recordLevel == level) _levels.Remove(refKey);
        else _levels[refKey] = level;
    }

    public void Clear(string refKey) => _levels.Remove(refKey);

    public bool IsEmpty => _levels.Count == 0;

    public void Clear() => _levels.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_levels.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonObject(_levels.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)JsonValue.Create(pair.Value))));
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        _levels.Clear();
        if (!sections.TryGetValue(SectionName, out var payload)) return;
        try
        {
            if (JsonNode.Parse(Encoding.UTF8.GetString(payload)) is not JsonObject root) return;
            foreach (var (refKey, node) in root)
                if (node is JsonValue value && value.TryGetValue<int>(out var level) && level >= 0) _levels[refKey] = level;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            _levels.Clear();
        }
    }
}

