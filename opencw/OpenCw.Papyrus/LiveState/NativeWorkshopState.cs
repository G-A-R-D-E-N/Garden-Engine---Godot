using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Papyrus.LiveState;

public sealed record RepeaterEntry(string Transmitter, double InnerRadius, double OuterRadius, bool UnlimitedRange);

public sealed class NativeWorkshopState
{
    public const string SectionName = "native.workshop.json";

    private readonly WorkshopResourceOwnership _resources = new();
    private readonly Dictionary<string, RepeaterEntry> _repeaters = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEmpty => _resources.IsEmpty && _repeaters.Count == 0;

    public IReadOnlyList<string> ResourcesOf(string workshop) => _resources.KeysOf(workshop);

    public void SetResources(string workshop, IReadOnlyDictionary<string, OwnedResource> owned) => _resources.Set(workshop, owned);

    public string? PublishResources(string workshop, IReadOnlyDictionary<string, double> totals, Func<string, double?, bool> write, Func<string, ActorValueMark?> read) =>
        _resources.Publish(workshop, totals, write, read);

    public RepeaterEntry? RepeaterOf(string repeater) => _repeaters.GetValueOrDefault(repeater);

    public void SetRepeater(string repeater, RepeaterEntry? entry)
    {
        if (entry is null) _repeaters.Remove(repeater);
        else _repeaters[repeater] = entry;
    }

    public void Clear()
    {
        _resources.Clear();
        _repeaters.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (IsEmpty) return new Dictionary<string, byte[]>();
        var root = new JsonObject
        {
            ["resources"] = _resources.ToJson(),
            ["repeaters"] = new JsonArray(_repeaters.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase).Select(row => (JsonNode?)new JsonArray(
                JsonValue.Create(row.Key), JsonValue.Create(row.Value.Transmitter), JsonValue.Create(row.Value.InnerRadius),
                JsonValue.Create(row.Value.OuterRadius), JsonValue.Create(row.Value.UnlimitedRange))).ToArray()),
        };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var resources = new Dictionary<string, Dictionary<string, OwnedResource>>(StringComparer.OrdinalIgnoreCase);
        var repeaters = new Dictionary<string, RepeaterEntry>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("native workshop state is not an object");
                resources = WorkshopResourceOwnership.Parse(root["resources"]);
                foreach (var row in root["repeaters"]?.AsArray() ?? new JsonArray())
                    repeaters[Key(row!.AsArray()[0])] = Entry(row.AsArray());
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException or ArgumentOutOfRangeException)
            {
                throw new FormatException("native workshop state is malformed: " + ex.Message, ex);
            }
        }
        Clear();
        _resources.Replace(resources);
        foreach (var row in repeaters) _repeaters[row.Key] = row.Value;
    }

    private static string Key(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : throw new FormatException("native workshop state key is malformed");

    private static RepeaterEntry Entry(JsonArray row)
    {
        if (row.Count != 5 || row[2] is not JsonValue inner || row[3] is not JsonValue outer || row[4] is not JsonValue unlimited
            || !inner.TryGetValue<double>(out var innerRadius) || !outer.TryGetValue<double>(out var outerRadius) || !unlimited.TryGetValue<bool>(out var flag)
            || !double.IsFinite(innerRadius) || !double.IsFinite(outerRadius))
            throw new FormatException("native workshop state repeater row is malformed");
        return new RepeaterEntry(Key(row[1]), innerRadius, outerRadius, flag);
    }
}
