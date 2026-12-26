using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Papyrus.LiveState;

public sealed record DestructionState(double Health, string BaseKey, int SwapStage = -1);

public sealed class DestructionStore
{
    public const string SectionName = "native.destruction.json";

    private readonly ConcurrentDictionary<string, DestructionState> _refs = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEmpty => _refs.IsEmpty;

    public DestructionState? Of(string refKey) => _refs.GetValueOrDefault(refKey);

    public IReadOnlyList<KeyValuePair<string, DestructionState>> All() => _refs.ToArray();

    public void Set(string refKey, DestructionState state) => _refs[refKey] = state;

    public bool Remove(string refKey) => _refs.TryRemove(refKey, out _);

    public void Clear() => _refs.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_refs.IsEmpty) return new Dictionary<string, byte[]>();
        var root = new JsonObject(_refs.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase)
            .Select(row => new KeyValuePair<string, JsonNode?>(row.Key, new JsonArray(JsonValue.Create(row.Value.Health), JsonValue.Create(row.Value.BaseKey), JsonValue.Create(row.Value.SwapStage)))));
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var rows = new Dictionary<string, DestructionState>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("destruction state is not an object");
                foreach (var row in root) rows[row.Key] = State(row.Value);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
            {
                throw new FormatException("destruction state is malformed: " + ex.Message, ex);
            }
        }
        _refs.Clear();
        foreach (var row in rows) _refs[row.Key] = row.Value;
    }

    private static DestructionState State(JsonNode? node) =>
        node is JsonArray { Count: 3 } row
        && row[0] is JsonValue first && first.TryGetValue<double>(out var health) && double.IsFinite(health) && health >= 0
        && row[1] is JsonValue second && second.TryGetValue<string>(out var baseKey)
        && row[2] is JsonValue third && third.TryGetValue<int>(out var swap) && swap >= -1
            ? new DestructionState(health, baseKey, swap)
            : throw new FormatException("destruction state row is malformed");
}
