namespace OpenCommonwealth.Services.Ui.Swf;

using OpenCommonwealth.Services.Ui.PipBoy;

public static class PipboyMapArt
{
    public const string Movie = "Interface/Pipboy_MapPage.swf";
    public const string Holder = "WorldMapHolder_mc";
    public const string Terrain = Holder + "/TextureHolder_mc";
    public const string Markers = Holder + "/MarkerHolder_mc";
    public const string Selection = "SelectionInfo_mc";
    public const string SelectionName = Selection + "/Location_tf";
    public const string PlayerSymbol = "PlayerLocMarker";
    public const string WaypointSymbol = "PlayerSetMarker";
    public const string QuestSymbol = "QuestMarker";
    public const string QuestDoorSymbol = "QuestMarkerDoor";
    public const string UnknownSymbol = "POIMarker";
    public const double MaskX = 42.03;
    public const double MaskY = 71.765;
    public const double MaskWidth = 791.91;
    public const double MaskHeight = 552.47;
    public const double MarkerHolderY = 30;
    public const double SelectionX = 438;
    public const double SelectionY = 350;
    public const double SymbolHeight = 19;
    public const double MinHolderScale = 0.75;
    public const double MaxWorldHolderScale = 5;
    public const double MaxLocalHolderScale = 2;
    public const double CullMargin = 24;

    public static readonly IReadOnlyList<string> Symbols =
    [
        "CaveMarker", "CityMarker", "DiamondCityMarker", "EncampmentMarker", "FactoryMarker", "MonumentMarker", "MetroMarker", "MilitaryBaseMarker",
        "LandmarkMarker", "OfficeMarker", "TownRuinsMarker", "UrbanRuinsMarker", "SancHillsMarker", "SettlementMarker", "SewerMarker", "VaultMarker",
        "AirfieldMarker", "BunkerHillMarker", "CamperMarker", "CarMarker", "ChurchMarker", "CountryClubMarker", "CustomHouseMarker", "DriveInMarker",
        "ElevatedHighwayMarker", "FaneuilHallMarker", "FarmMarker", "FillingStationMarker", "ForestedMarker", "GoodneighborMarker", "GraveyardMarker", "HospitalMarker",
        "IndustrialDomeMarker", "IndustrialStacksMarker", "InstituteMarker", "IrishPrideMarker", "JunkyardMarker", "ObservatoryMarker", "PierMarker", "PondLakeMarker",
        "QuarryMarker", "RadioactiveAreaMarker", "RadioTowerMarker", "SalemMarker", "SchoolMarker", "ShipwreckMarker", "SubmarineMarker", "SwanPondMarker",
        "SynthHeadMarker", "TownMarker", "BoSMarker", "BrownstoneMarker", "BunkerMarker", "CastleMarker", "SkyscraperMarker", "LibertaliaMarker",
        "LowRiseMarker", "MinutemenMarker", "PoliceStationMarker", "PrydwenMarker", "RailroadFactionMarker", "RailroadMarker", "SatelliteMarker", "SentinelMarker",
        "USSConstitutionMarker", "MechanistMarker", "RaiderSettlementMarker", "VassalSettlementMarker", "PotentialVassalSettlementMarker", "BottlingPlantMarker", "GalacticMarker", "HubMarker",
        "KiddieKingdomMarker", "MonorailMarker", "RidesMarker", "SafariMarker", "WildWestMarker", "POIMarker", "DisciplesMarker", "OperatorsMarker",
        "PackMarker",
    ];

    public static readonly IReadOnlyList<string> Required = [Terrain, Markers, SelectionName];

    public static string Template(int icon, bool discovered) =>
        (icon >= 0 && icon < Symbols.Count ? Symbols[icon] : UnknownSymbol) + (discovered ? 0 : 1);

    public static string MarkerTemplate(MapMarker marker) => MapMarkerKinds.Normalize(marker.Type) switch
    {
        "quest" => QuestSymbol,
        "questdoor" => QuestDoorSymbol,
        _ => Template(marker.Icon, marker.Discovered),
    };

    public static IEnumerable<SwfTemplate> Templates()
    {
        foreach (var symbol in Symbols)
        {
            yield return new SwfTemplate(symbol + 0, symbol, null, 0);
            yield return new SwfTemplate(symbol + 1, symbol, null, 1);
        }
        yield return new SwfTemplate(PlayerSymbol, PlayerSymbol, null, 0);
        yield return new SwfTemplate(WaypointSymbol, WaypointSymbol, null, 0);
        yield return new SwfTemplate(QuestSymbol, QuestSymbol, null, 0);
        yield return new SwfTemplate(QuestDoorSymbol, QuestDoorSymbol, null, 0);
    }

    public static double MarkerScale(MapView view, double t, bool selected) =>
        MapGlyphs.Scale(view, t, selected) * (MinHolderScale + ((view == MapView.Local ? MaxLocalHolderScale : MaxWorldHolderScale) - MinHolderScale) * Math.Clamp(t, 0, 1));

    public static SwfBindings Unavailable(string text)
    {
        var b = new SwfBindings();
        b.Show.Add(Holder);
        b.Show.Add(Selection);
        b.Text[SelectionName] = text;
        return b;
    }

    public static SwfBindings Page(MapModel map, MapView view, double originX, double originY, double unitsPerPixel, MapWaypoint? waypoint = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        var b = new SwfBindings();
        b.Show.Add(Holder);
        b.Show.Add(Terrain);
        b.Show.Add(Markers);
        var t = map.ZoomT;
        (double X, double Y) Stage((double X, double Y) screen) => (originX + screen.X * unitsPerPixel, originY + screen.Y * unitsPerPixel);
        void Add(string template, (double X, double Y) screen, double scale, double rotation = 0)
        {
            var (x, y) = Stage(screen);
            b.Sprites.Add(new SwfSprite(template, Markers, x, y - MarkerHolderY, 1, Scale: scale, Rotation: rotation));
        }
        bool Inside((double X, double Y) screen) =>
            screen.X >= -CullMargin && screen.Y >= -CullMargin && screen.X <= map.ViewWidth + CullMargin && screen.Y <= map.ViewHeight + CullMargin;
        var named = false;
        foreach (var marker in map.VisibleMarkers)
        {
            var screen = map.DisplayPosition(marker);
            if (!Inside(screen))
                continue;
            var selected = marker.Id == map.SelectedId;
            var scale = MarkerScale(view, t, selected);
            Add(MarkerTemplate(marker), screen, scale);
            if (!selected)
                continue;
            var (x, y) = Stage(screen);
            b.Text[SelectionName] = marker.Name;
            b.Place[Selection] = new SwfPlace(1, x - SelectionX, y + SymbolHeight * scale - SelectionY);
            named = true;
        }
        if (!named)
            b.Hide.Add(Selection);
        if (waypoint is not null)
        {
            var (x, y) = map.WorldToScreen(waypoint.X, waypoint.Y);
            Add(WaypointSymbol, MapCamera.ClampToEdge(x, y, map.ViewWidth, map.ViewHeight), MarkerScale(view, t, false));
        }
        if (map.PlayerX is { } px && map.PlayerY is { } py && map.WorldToScreen(px, py) is var player && Inside(player))
            Add(PlayerSymbol, player, MarkerScale(view, t, false), map.ScreenHeading);
        return b;
    }
}
