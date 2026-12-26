using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Papyrus.World;

internal static class FastTravelStatePersistence
{
    internal static IReadOnlyDictionary<string, byte[]> Sections(bool enabled, MapWaypointState? waypoint, IEnumerable<KeyValuePair<string, MapMarkerState>> entries)
    {
        var markers = new JsonArray();
        foreach (var (key, marker) in entries.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            markers.Add(MarkerRow(key, marker));
        var root = new JsonObject { ["version"] = FastTravelState.SectionVersion, ["enabled"] = enabled, ["markers"] = markers };
        if (waypoint is { } placed)
            root["waypoint"] = new JsonObject { ["context"] = placed.ContextId, ["x"] = placed.X, ["y"] = placed.Y };
        return new Dictionary<string, byte[]> { [FastTravelState.SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    private static JsonObject MarkerRow(string key, MapMarkerState marker) => new()
    {
        ["key"] = key,
        ["visible"] = marker.Visible,
        ["travel"] = marker.CanTravel,
        ["discovered"] = marker.Discovered,
    };

    internal sealed record Parsed(bool Enabled, MapWaypointState? Waypoint, Dictionary<string, MapMarkerState> Markers);

    internal static Parsed Parse(byte[] payload)
    {
        try
        {
            var root = JsonNode.Parse(payload) as JsonObject ?? throw new FormatException("fast travel state is not an object");
            if ((int?)root["version"] != FastTravelState.SectionVersion) throw new FormatException("unsupported fast travel state version");
            var enabled = root["enabled"]?.GetValue<bool>() ?? throw new FormatException("missing fast travel enabled flag");
            var rows = root["markers"] as JsonArray ?? throw new FormatException("missing map markers");
            var markers = new Dictionary<string, MapMarkerState>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in rows)
            {
                var row = node as JsonObject ?? throw new FormatException("invalid map marker");
                var key = row["key"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(key) || !markers.TryAdd(key, MarkerState(row)))
                    throw new FormatException("invalid or duplicate map marker key");
            }
            return new Parsed(enabled, ReadWaypoint(root), markers);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("fast travel state is malformed", ex); }
    }

    private static MapMarkerState MarkerState(JsonObject row) => new(
        row["visible"]?.GetValue<bool>() ?? throw new FormatException("missing marker visibility"),
        row["travel"]?.GetValue<bool>() ?? throw new FormatException("missing marker travel flag"),
        row["discovered"]?.GetValue<bool>() ?? false);

    private static MapWaypointState? ReadWaypoint(JsonObject root)
    {
        if (!root.ContainsKey("waypoint")) return null;
        var row = root["waypoint"] as JsonObject ?? throw new FormatException("invalid custom waypoint");
        var context = row["context"]?.GetValue<string>();
        var x = row["x"]?.GetValue<double>() ?? throw new FormatException("missing waypoint x");
        var y = row["y"]?.GetValue<double>() ?? throw new FormatException("missing waypoint y");
        if (string.IsNullOrWhiteSpace(context) || !double.IsFinite(x) || !double.IsFinite(y))
            throw new FormatException("invalid custom waypoint");
        return new MapWaypointState(context, x, y);
    }
}
