namespace OpenCommonwealth.Services.Ui.Swf;

using OpenCommonwealth.Services.Ui.Hud;

public static class HudCompassArt
{
    public const string Parent = "BottomCenterGroup_mc/CompassWidget_mc";
    public const double HalfWidth = 152;
    public const string DirectionSymbol = "DirectionMarkerWidget";
    public const string MarkerSymbol = "CompassMarkerWidget";
    public const string DirectionTemplate = "compass_dir";
    public const string LocationSymbol = "LandmarkMarker";
    public const double MarkerY = 0;

    public static readonly SwfSpriteText EmptyLabel = new("", -30, 5.75, 64, 29.05, 19, true);
    private static readonly SwfSpriteText LabelN = EmptyLabel with { Text = "N" };
    private static readonly SwfSpriteText LabelE = EmptyLabel with { Text = "E" };
    private static readonly SwfSpriteText LabelS = EmptyLabel with { Text = "S" };
    private static readonly SwfSpriteText LabelW = EmptyLabel with { Text = "W" };

    private static readonly string[] MarkerTemplateNames = BuildMarkerTemplateNames();
    private static readonly string[] DiscoveredLocationTemplates = BuildLocationTemplates(true);
    private static readonly string[] UndiscoveredLocationTemplates = BuildLocationTemplates(false);

    private static string[] BuildMarkerTemplateNames()
    {
        var values = Enum.GetValues<CompassMarkerKind>();
        int max = 0;
        for (int i = 0; i < values.Length; i++)
            if ((int)values[i] > max) max = (int)values[i];
        var names = new string[max + 1];
        for (int i = 0; i < values.Length; i++)
        {
            int idx = (int)values[i];
            if (idx >= 0) names[idx] = "compass_mark" + idx;
        }
        return names;
    }

    private static string[] BuildLocationTemplates(bool discovered)
    {
        var symbols = PipboyMapArt.Symbols;
        var names = new string[symbols.Count];
        var fallback = MarkerTemplate(discovered ? CompassMarkerKind.Location : CompassMarkerKind.LocationUndiscovered);
        var suffix = discovered ? "_0" : "_1";
        for (int i = 0; i < symbols.Count; i++)
        {
            var symbol = symbols[i];
            names[i] = symbol == LocationSymbol ? fallback : "compass_loc_" + symbol + suffix;
        }
        return names;
    }
    public static string MarkerTemplate(CompassMarkerKind kind)
    {
        int idx = (int)kind;
        return (uint)idx < (uint)MarkerTemplateNames.Length && MarkerTemplateNames[idx] is { } name
            ? name
            : "compass_mark" + idx;
    }

    public static string LocationSymbolOf(int icon) =>
        (uint)icon < (uint)PipboyMapArt.Symbols.Count ? PipboyMapArt.Symbols[icon] : LocationSymbol;

    public static string LocationTemplate(int icon, bool discovered)
    {
        var table = discovered ? DiscoveredLocationTemplates : UndiscoveredLocationTemplates;
        if ((uint)icon < (uint)table.Length)
            return table[icon];
        return MarkerTemplate(discovered ? CompassMarkerKind.Location : CompassMarkerKind.LocationUndiscovered);
    }

    public const string MarkerIconClip = "MarkerIcon_mc";
    public const string DistanceField = "MarkerIcon_mc/Distance_tf";
    public const int MaxDistanceMeters = 99;
    public const double ElevationHideDistanceMeters = 100;
    private static readonly string[] MarkerNested = [MarkerIconClip];
    private static readonly IReadOnlyDictionary<string, SwfCloneSet>[] ElevationOnlyOverrides = BuildElevationOnlyOverrides();
    private static readonly IReadOnlyDictionary<string, SwfCloneSet>[,] DistanceOverrides = BuildDistanceOverrides();

    private static IReadOnlyDictionary<string, SwfCloneSet>[] BuildElevationOnlyOverrides()
    {
        var table = new IReadOnlyDictionary<string, SwfCloneSet>[3];
        for (int frame = 0; frame < 3; frame++)
            table[frame] = new Dictionary<string, SwfCloneSet> { [MarkerIconClip] = new SwfCloneSet(Frame: frame) };
        return table;
    }

    private static IReadOnlyDictionary<string, SwfCloneSet>[,] BuildDistanceOverrides()
    {
        var table = new IReadOnlyDictionary<string, SwfCloneSet>[3, MaxDistanceMeters + 2];
        for (int frame = 0; frame < 3; frame++)
        {
            var frameSet = new SwfCloneSet(Frame: frame);
            for (int meters = 0; meters <= MaxDistanceMeters; meters++)
                table[frame, meters] = new Dictionary<string, SwfCloneSet>
                {
                    [MarkerIconClip] = frameSet,
                    [DistanceField] = new SwfCloneSet(Text: SwfBindings.Number(meters, 2)),
                };
            table[frame, MaxDistanceMeters + 1] = new Dictionary<string, SwfCloneSet>
            {
                [MarkerIconClip] = frameSet,
                [DistanceField] = new SwfCloneSet(Text: ""),
            };
        }
        return table;
    }

    public static int MarkerFrame(CompassMarkerKind kind) => kind switch
    {
        CompassMarkerKind.Objective => 0,
        CompassMarkerKind.Custom => 2,
        CompassMarkerKind.Friendly => 3,
        CompassMarkerKind.Hostile => 5,
        CompassMarkerKind.LocationUndiscovered => 1,
        CompassMarkerKind.QuestDoor => 1,
        _ => 0,
    };

    public static int ElevationFrame(CompassMarkerView marker, bool powerArmor)
    {
        if (powerArmor) return 0;
        if (marker.Kind is CompassMarkerKind.Objective or CompassMarkerKind.QuestDoor
            && double.IsFinite(marker.Distance) && marker.Distance >= ElevationHideDistanceMeters)
            return 0;
        return marker.Elevation switch
        {
            CompassElevation.Above => 1,
            CompassElevation.Below => 2,
            _ => 0,
        };
    }

    public static bool ShowsDistance(CompassMarkerKind kind) =>
        kind is CompassMarkerKind.Objective or CompassMarkerKind.QuestDoor or CompassMarkerKind.Custom;

    public static string DistanceText(CompassMarkerView marker, bool powerArmor)
    {
        if (powerArmor || !ShowsDistance(marker.Kind) || !double.IsFinite(marker.Distance) || marker.Distance < 0)
            return "";
        var meters = (int)marker.Distance;
        return meters <= MaxDistanceMeters ? SwfBindings.Number(meters, 2) : "";
    }

    public static IEnumerable<SwfTemplate> Templates()
    {
        yield return new SwfTemplate(DirectionTemplate, DirectionSymbol, null, 0);
        foreach (var kind in Enum.GetValues<CompassMarkerKind>())
        {
            bool isLocation = kind is CompassMarkerKind.Location or CompassMarkerKind.LocationUndiscovered;
            yield return isLocation
                ? new SwfTemplate(MarkerTemplate(kind), LocationSymbol, null, MarkerFrame(kind))
                : new SwfTemplate(MarkerTemplate(kind), MarkerSymbol, null, MarkerFrame(kind), WithText: true, Frames: MarkerNested);
        }
        var symbols = PipboyMapArt.Symbols;
        for (int i = 0; i < symbols.Count; i++)
        {
            var symbol = symbols[i];
            if (symbol == LocationSymbol)
                continue;
            yield return new SwfTemplate(DiscoveredLocationTemplates[i], symbol, null, 0);
            yield return new SwfTemplate(UndiscoveredLocationTemplates[i], symbol, null, 1);
        }
    }

    public static double PixelOffset(double position) => Math.Clamp(position, -1, 1) * HalfWidth;

    public static string MarkerTemplate(CompassMarkerView view)
    {
        if (view.Kind is CompassMarkerKind.Location or CompassMarkerKind.LocationUndiscovered)
            return LocationTemplate(view.Icon, view.Kind == CompassMarkerKind.Location && view.Discovered);
        return MarkerTemplate(view.Kind);
    }

    public static void Add(SwfBindings bindings, CompassModel model, bool powerArmor = false, uint? hostileRgb = null)
    {
        var hostileColor = hostileRgb ?? (HudPalette.Standard.Hostile >> 8);
        var ticks = model.Ticks;
        for (int i = 0; i < ticks.Count; i++)
        {
            var tick = ticks[i];
            SwfSpriteText? label = tick.Label switch
            {
                "N" => LabelN,
                "E" => LabelE,
                "S" => LabelS,
                "W" => LabelW,
                _ => null,
            };
            if (label is null) continue;
            bindings.Sprites.Add(new SwfSprite(DirectionTemplate, Parent, PixelOffset(tick.Position), -0.5, tick.Alpha, label));
        }
        var markers = model.Markers;
        for (int i = 0; i < markers.Count; i++)
            AddMarker(bindings, markers[i], powerArmor, hostileColor);
    }

    private static void AddMarker(SwfBindings bindings, CompassMarkerView marker, bool powerArmor, uint hostileColor)
    {
        if (marker.Kind is CompassMarkerKind.Location or CompassMarkerKind.LocationUndiscovered)
        {
            bindings.Sprites.Add(new SwfSprite(MarkerTemplate(marker), Parent, PixelOffset(marker.Position), MarkerY, marker.Alpha, Scale: marker.Scale));
            return;
        }
        int frame = ElevationFrame(marker, powerArmor);
        IReadOnlyDictionary<string, SwfCloneSet> overrides;
        if (!ShowsDistance(marker.Kind))
        {
            overrides = ElevationOnlyOverrides[frame];
        }
        else
        {
            int slot = !powerArmor && double.IsFinite(marker.Distance) && marker.Distance >= 0 && (int)marker.Distance <= MaxDistanceMeters
                ? (int)marker.Distance
                : MaxDistanceMeters + 1;
            overrides = DistanceOverrides[frame, slot];
        }
        bindings.Sprites.Add(new SwfSprite(MarkerTemplate(marker), Parent, PixelOffset(marker.Position), MarkerY, marker.Alpha, Scale: marker.Scale, Overrides: overrides, Rgb: marker.Kind == CompassMarkerKind.Hostile ? hostileColor : null));
    }
}
