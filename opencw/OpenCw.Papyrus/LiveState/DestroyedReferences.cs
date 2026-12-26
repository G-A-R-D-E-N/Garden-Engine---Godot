using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Papyrus.LiveState;

public sealed class DestroyedReferences
{
    public const string SectionName = "interaction.destroyed.json";

    private readonly ConcurrentDictionary<string, bool> _refs = new(StringComparer.OrdinalIgnoreCase);

    public static DestroyedReferences Current { get; } = new();

    public bool IsEmpty => _refs.IsEmpty;

    public bool Contains(string refKey) => !string.IsNullOrWhiteSpace(refKey) && _refs.ContainsKey(refKey.Trim());

    public void Set(string refKey, bool destroyed)
    {
        if (destroyed) _refs[refKey] = true;
        else _refs.TryRemove(refKey, out _);
    }

    public void Clear() => _refs.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_refs.IsEmpty) return new Dictionary<string, byte[]>();
        var rows = new JsonArray(_refs.Keys.OrderBy(key => key, StringComparer.OrdinalIgnoreCase).Select(key => (JsonNode?)JsonValue.Create(key)).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        _refs.Clear();
        if (!sections.TryGetValue(SectionName, out var payload)) return;
        try
        {
            if (JsonNode.Parse(Encoding.UTF8.GetString(payload)) is not JsonArray rows) return;
            foreach (var node in rows)
                if (node is JsonValue value && value.TryGetValue<string>(out var refKey) && !string.IsNullOrWhiteSpace(refKey)) _refs[refKey] = true;
        }
        catch (JsonException)
        {
            _refs.Clear();
        }
    }
}
