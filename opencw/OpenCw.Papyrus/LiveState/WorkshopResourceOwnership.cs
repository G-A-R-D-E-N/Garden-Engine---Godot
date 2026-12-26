using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Papyrus.LiveState;

public sealed record OwnedResource(double Written, double? Displaced, long? Revision);

public readonly record struct ActorValueMark(double Value, long Revision);

public sealed class WorkshopResourceOwnership
{
    private readonly Dictionary<string, Dictionary<string, OwnedResource>> _rows = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEmpty => _rows.Count == 0;

    public IReadOnlyList<string> KeysOf(string workshop) =>
        _rows.TryGetValue(workshop, out var keys) ? keys.Keys.ToArray() : Array.Empty<string>();

    public void Set(string workshop, IReadOnlyDictionary<string, OwnedResource> owned)
    {
        if (owned.Count == 0) _rows.Remove(workshop);
        else _rows[workshop] = new Dictionary<string, OwnedResource>(owned, StringComparer.OrdinalIgnoreCase);
    }

    public string? Publish(string workshop, IReadOnlyDictionary<string, double> totals, Func<string, double?, bool> write, Func<string, ActorValueMark?> read)
    {
        foreach (var row in totals)
            if (string.IsNullOrWhiteSpace(row.Key) || !double.IsFinite(row.Value)) return row.Key;
        var owned = _rows.TryGetValue(workshop, out var held) ? new Dictionary<string, OwnedResource>(held, StringComparer.OrdinalIgnoreCase) : new Dictionary<string, OwnedResource>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, mine) in owned.Where(row => !totals.TryGetValue(row.Key, out var total) || total == 0).ToArray())
        {
            if (Intact(mine, read(key)) && !write(key, mine.Displaced)) return Stop(workshop, owned, key);
            owned.Remove(key);
        }
        foreach (var (key, total) in totals.Where(row => row.Value != 0))
        {
            var live = read(key);
            var displaced = owned.TryGetValue(key, out var mine) && Intact(mine, live) ? mine.Displaced : live?.Value;
            if (!write(key, total)) return Stop(workshop, owned, key);
            owned[key] = new OwnedResource(total, displaced, read(key)?.Revision);
        }
        Set(workshop, owned);
        return null;
    }

    public void Clear() => _rows.Clear();

    public void Replace(Dictionary<string, Dictionary<string, OwnedResource>> rows)
    {
        _rows.Clear();
        foreach (var row in rows) _rows[row.Key] = row.Value;
    }

    public JsonObject ToJson() =>
        new(_rows.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase).Select(row => new KeyValuePair<string, JsonNode?>(
            row.Key, new JsonObject(row.Value.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase).Select(entry => new KeyValuePair<string, JsonNode?>(entry.Key, Json(entry.Value)))))));

    public static Dictionary<string, Dictionary<string, OwnedResource>> Parse(JsonNode? node) =>
        (node?.AsObject() ?? new JsonObject()).ToDictionary(
            row => row.Key, row => row.Value!.AsObject().ToDictionary(entry => entry.Key, entry => Owned(entry.Value), StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

    private static bool Intact(OwnedResource mine, ActorValueMark? live) =>
        live is { } now && now.Value == mine.Written && (mine.Revision is not { } revision || revision == now.Revision);

    private string Stop(string workshop, Dictionary<string, OwnedResource> owned, string key)
    {
        Set(workshop, owned);
        return key;
    }

    private static JsonNode Json(OwnedResource mine)
    {
        var row = new JsonObject { ["written"] = mine.Written };
        if (mine.Displaced is { } displaced) row["displaced"] = displaced;
        if (mine.Revision is { } revision) row["revision"] = revision;
        return row;
    }

    private static OwnedResource Owned(JsonNode? node) =>
        node is JsonObject row ? new OwnedResource(Amount(row["written"]) ?? throw Malformed(), Amount(row["displaced"]), Revision(row["revision"])) : throw Malformed();

    private static double? Amount(JsonNode? node) =>
        node is null ? null : node is JsonValue value && value.TryGetValue<double>(out var amount) && double.IsFinite(amount) ? (double?)amount : throw Malformed();

    private static long? Revision(JsonNode? node) =>
        node is null ? null : node is JsonValue value && value.TryGetValue<long>(out var revision) && revision >= 0 ? (long?)revision : throw Malformed();

    private static FormatException Malformed() => new("native workshop state resource row is malformed");
}
