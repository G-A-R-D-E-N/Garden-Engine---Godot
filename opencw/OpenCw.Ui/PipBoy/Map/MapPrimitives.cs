namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;

public enum MapView { World, Local }

public enum MapAction { FastTravel, PlaceMarker, SwitchView, Legend }

public enum MapChoiceAction { Travel, Decline, PlaceMarker, MoveMarker, RemoveMarker }

public sealed record MapWaypoint(string ContextId, double X, double Y);

public readonly record struct TravelVerdict(bool Allowed, string? Reason = null)
{
    public static TravelVerdict Yes => new(true);

    public static TravelVerdict No(string? reason = null) => new(false, reason);
}

public sealed record MapChoiceOption(string Label, MapChoiceAction Action);

public sealed record MapChoice(string Prompt, string? Reason, IReadOnlyList<MapChoiceOption> Options, int CancelIndex,
                               string? MarkerId, double X, double Y, int Generation);

public sealed record MapBounds(double MinX, double MinY, double MaxX, double MaxY)
{
    public double Width => MaxX - MinX;

    public double Height => MaxY - MinY;
}

public sealed record MapMarker(string Id, string Name, string Type, double X, double Y, bool Discovered = true,
                               bool CanFastTravel = false, int Icon = 0, bool Visible = false, bool ShowAllHidden = false, bool CanTravelTo = false,
                               bool Cleared = false)
{
    public bool OnMap => Visible || Discovered;

    public bool OnMapList => OnMap && !ShowAllHidden;
}

public sealed record FastTravelRequest(string MarkerId, double X, double Y);

public readonly record struct MapLabelBox(double X, double Y);

public static class MapMarkerKinds
{
    private static readonly HashSet<string> NeverTravel = new() { "door", "quest", "questdoor", "player", "powerarmor" };

    public static string Normalize(string? type) => (type ?? string.Empty).Replace("_", "").Replace(" ", "").ToLowerInvariant();

    public static bool IsWaypoint(string? type) => Normalize(type) == "waypoint";

    public static bool IsNeverTravelTarget(string? type) => NeverTravel.Contains(Normalize(type));
}

public enum MapGlyph
{
    Location,
    LocationUndiscovered,
    SettlementOwned,
    SettlementRaider,
    Quest,
    Door,
    PowerArmor,
    Waypoint,
    Player,
}

public sealed record MapLegendEntry(MapGlyph Glyph, string Word);

public static class MapGlyphs
{
    private static readonly Dictionary<string, MapGlyph> Table = new()
    {
        ["location"] = MapGlyph.Location,
        ["settlement"] = MapGlyph.SettlementOwned,
        ["settlementowned"] = MapGlyph.SettlementOwned,
        ["raider"] = MapGlyph.SettlementRaider,
        ["raiders"] = MapGlyph.SettlementRaider,
        ["settlementraider"] = MapGlyph.SettlementRaider,
        ["quest"] = MapGlyph.Quest,
        ["questdoor"] = MapGlyph.Quest,
        ["door"] = MapGlyph.Door,
        ["powerarmor"] = MapGlyph.PowerArmor,
        ["waypoint"] = MapGlyph.Waypoint,
        ["player"] = MapGlyph.Player,
    };

    private static readonly Dictionary<MapGlyph, string> Words = new()
    {
        [MapGlyph.Location] = "LOCATION",
        [MapGlyph.LocationUndiscovered] = "UNDISCOVERED",
        [MapGlyph.SettlementOwned] = "SETTLEMENT",
        [MapGlyph.SettlementRaider] = "RAIDERS",
        [MapGlyph.Quest] = "QUEST",
        [MapGlyph.Door] = "DOOR",
        [MapGlyph.PowerArmor] = "POWER ARMOR",
        [MapGlyph.Waypoint] = "MARKER",
        [MapGlyph.Player] = "YOU",
    };

    private static readonly HashSet<string> EdgeKinds = new() { "quest", "questdoor", "waypoint" };

    public static MapGlyph Of(MapMarker marker)
    {
        var glyph = Table.GetValueOrDefault(MapMarkerKinds.Normalize(marker.Type), MapGlyph.Location);
        return glyph == MapGlyph.Location && !marker.Discovered ? MapGlyph.LocationUndiscovered : glyph;
    }

    public static string Word(MapGlyph glyph) => Words[glyph];

    public static bool IsEdgeClamped(string? type) => EdgeKinds.Contains(MapMarkerKinds.Normalize(type));

    public static double Scale(MapView view, double t, bool selected)
    {
        var (min, max) = (view, selected) switch
        {
            (MapView.Local, false) => (2.0, 1.5),
            (MapView.Local, true) => (2.5, 1.875),
            (_, false) => (2.0, 0.5),
            _ => (2.5, 0.625),
        };
        return min + Math.Clamp(t, 0, 1) * (max - min);
    }

    public static IReadOnlyList<MapLegendEntry> Legend(IEnumerable<MapMarker> drawn, bool waypoint, bool player)
    {
        var glyphs = drawn.Select(Of).ToHashSet();
        if (waypoint) glyphs.Add(MapGlyph.Waypoint);
        if (player) glyphs.Add(MapGlyph.Player);
        return glyphs.OrderBy(glyph => glyph).Select(glyph => new MapLegendEntry(glyph, Word(glyph))).ToArray();
    }
}

public static class QuestMapMarkers
{
    public static (double X, double Y) FromScene(double sceneX, double sceneZ, double unit) => (sceneX / unit, sceneZ / unit);

    public static string MarkerId(string targetId) => "quest:" + targetId;

    public static MapMarker Marker(string targetId, string name, bool door, double sceneX, double sceneZ, double unit)
    {
        var (x, y) = FromScene(sceneX, sceneZ, unit);
        return new MapMarker(MarkerId(targetId), name, door ? "questdoor" : "quest", x, y);
    }

    public static string? MapTargetFor(string questId, IEnumerable<(string Id, string Quest)> targets)
    {
        foreach (var (id, quest) in targets)
            if (string.Equals(quest, questId, StringComparison.OrdinalIgnoreCase))
                return MarkerId(id);
        return null;
    }
}
}
