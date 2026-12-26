using System.Collections.Generic;
using System;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Hud;

public sealed class HudExperience
{
    public const double PopupSeconds = 4;
    public const double FadeSeconds = 0.4;

    private double _time;
    private bool _known;
    private bool _gained;

    public int Level { get; private set; } = 1;

    public double Progress { get; private set; }

    public long LastGain { get; private set; }

    public bool LevelUp { get; private set; }

    public bool Active => _time > 0;

    public double Alpha => _time <= 0 ? 0 : Math.Min(1, _time / FadeSeconds);

    public void Sync(int level, double progress)
    {
        if (!double.IsFinite(progress))
            return;
        var next = Math.Max(1, level);
        if (_known && _gained && next > Level)
        {
            LevelUp = true;
            _time = PopupSeconds;
        }
        Level = next;
        Progress = Math.Clamp(progress, 0, 1);
        _known = true;
        _gained = false;
    }

    public void Gain(long amount)
    {
        if (amount <= 0)
            return;
        LastGain = amount;
        _gained = true;
        _time = PopupSeconds;
    }

    public void Tick(double dt)
    {
        if (!(dt > 0) || _time <= 0)
            return;
        _time = Math.Max(0, _time - dt);
        if (_time == 0)
            LevelUp = false;
    }
}

public sealed class HudLocation
{
    public const double ShowSeconds = 5;
    public const double FadeSeconds = 0.5;

    private double _time;
    private bool _seen;

    public string Name { get; private set; } = "";

    public double Alpha => _time <= 0 ? 0 : Math.Min(1, Math.Min(_time, ShowSeconds - _time) / FadeSeconds);

    public void Set(string? name)
    {
        var next = name?.Trim() ?? "";
        if (next == Name)
            return;
        Name = next;
        _time = next.Length > 0 && _seen ? ShowSeconds : 0;
        _seen |= next.Length > 0;
    }

    public void Announce(string? name)
    {
        Name = name?.Trim() ?? "";
        _time = Name.Length > 0 ? ShowSeconds : 0;
        _seen |= Name.Length > 0;
    }

    public void Tick(double dt)
    {
        if (dt > 0)
            _time = Math.Max(0, _time - dt);
    }
}

public static class HudEnemyRules
{
    public const string SkullSetting = "iHUDEnemyHealthSkullIconLevelDifference";

    public static int? ReadSkullDifference(IRecordReader reader)
    {
        try { return GmstSettings.Int(reader, SkullSetting); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public static bool ShowsSkull(int enemyLevel, int playerLevel, int? levelDifference) =>
        levelDifference is { } diff && enemyLevel - playerLevel >= diff;
}

public static class HudEffectIcon
{
    public const int None = 1;
    public const int Adrenaline = 49;
    public const int Disease = 50;
    public const int Sleep = 51;
    public const int Hunger = 52;
    public const int Thirst = 53;
    public const int Chems = 54;
    public const int Max = 59;

    public static readonly int[] Used = { Adrenaline, Disease, Sleep, Hunger, Thirst, Chems };

    public static int Classify(bool hostile, IEnumerable<string>? keywordEditorIds = null, bool isDiseaseSpell = false, string? actorValue = null)
    {
        if (isDiseaseSpell || string.Equals(actorValue, "Disease", StringComparison.OrdinalIgnoreCase))
            return Disease;
        if (keywordEditorIds is not null)
        {
            foreach (var raw in keywordEditorIds)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                if (raw.Contains("Disease", StringComparison.OrdinalIgnoreCase)) return Disease;
                if (raw.Contains("Hunger", StringComparison.OrdinalIgnoreCase)) return Hunger;
                if (raw.Contains("Thirst", StringComparison.OrdinalIgnoreCase)) return Thirst;
                if (raw.Contains("Sleep", StringComparison.OrdinalIgnoreCase) || raw.Contains("Fatigue", StringComparison.OrdinalIgnoreCase)) return Sleep;
                if (raw.Contains("Adrenaline", StringComparison.OrdinalIgnoreCase)) return Adrenaline;
            }
        }
        return hostile ? Disease : Chems;
    }
}

public enum CrosshairState
{
    Hidden,
    Default,
    Sneaking,
    Hostile,
    Friendly,
    Interactable,
    Command,
}

public enum CompassMarkerKind
{
    Objective,
    Location,
    Hostile,
    Friendly,
    Custom,
    LocationUndiscovered,
    QuestDoor,
}

public enum CompassElevation
{
    Level,
    Above,
    Below,
}

public readonly record struct CompassOrigin(double X, double Y, double Z);

public readonly record struct CompassLocationDisplay(
    double? MinPercentSize,
    double? MaxPercentSize,
    double? MinFadeAlpha,
    double? FadeStartDistance,
    double? FullAlphaDistance)
{
    public static CompassLocationDisplay Empty => default;

    public double ScaleOf(double distance, double? fallbackMaxDistance)
    {
        if (!IsNonNegative(distance) || !IsFinite(MinPercentSize) || !IsFinite(MaxPercentSize)) return 1;
        double minPct = MinPercentSize!.Value;
        double maxPct = MaxPercentSize!.Value;
        double maxDist = ResolveMaxDistance(fallbackMaxDistance);
        if (maxDist <= 0) return Math.Max(0, maxPct / 100.0);
        double maxDistSq = maxDist * maxDist;
        double t = 1.0 - Math.Min(distance * distance, maxDistSq) / maxDistSq;
        return Math.Max(0, ((maxPct - minPct) * t + minPct) / 100.0);
    }

    public double AlphaOf(double distance, double? fallbackMaxDistance)
    {
        if (!IsNonNegative(distance) || !IsFinite(MinFadeAlpha)) return 1;
        double minAlpha = MinFadeAlpha!.Value;
        double reveal = ResolveMaxDistance(fallbackMaxDistance);
        double full = NonNegativeOrZero(FullAlphaDistance);
        double revealSq = reveal * reveal;
        double fullSq = full * full;
        if (revealSq == fullSq) return 1;
        double distSq = Math.Min(distance * distance, revealSq);
        double pct = (distSq - revealSq) / (fullSq - revealSq) * (100.0 - minAlpha) + minAlpha;
        return Math.Clamp(pct, 0, 100) / 100.0;
    }

    public CompassLocationDisplay Scaled(double factor) => new(
        MinPercentSize,
        MaxPercentSize,
        MinFadeAlpha,
        FadeStartDistance * factor,
        FullAlphaDistance * factor);

    private double ResolveMaxDistance(double? fallbackMaxDistance)
    {
        double fade = NonNegativeOrZero(FadeStartDistance);
        return fade > 0 ? fade : NonNegativeOrZero(fallbackMaxDistance);
    }

    private static bool IsFinite(double? v) => v is { } x && double.IsFinite(x);

    private static bool IsNonNegative(double v) => double.IsFinite(v) && v >= 0;

    private static double NonNegativeOrZero(double? v) => IsFinite(v) ? Math.Max(0, v!.Value) : 0;
}

public readonly record struct CompassMarker(string Id, double Bearing, CompassMarkerKind Kind, bool Pinned = false, double Distance = double.NaN, bool Discovered = true)
{
    public int Icon { get; init; } = WorldMapFeed.UnknownIcon;

    public CompassElevation Elevation { get; init; } = CompassElevation.Level;

    public double Scale { get; init; } = 1;

    public double DistanceAlpha { get; init; } = 1;

    public static CompassMarkerKind KindOfMapMarker(MapMarker marker) =>
        MapMarkerKinds.Normalize(marker.Type) == "questdoor" ? CompassMarkerKind.QuestDoor
        : string.IsNullOrEmpty(marker.Type) || MapMarkerKinds.Normalize(marker.Type) == "location"
            ? marker.Discovered ? CompassMarkerKind.Location : CompassMarkerKind.LocationUndiscovered
        : CompassMarkerKind.Location;

    public static CompassMarkerKind KindOfQuestTarget(bool isDoor) =>
        isDoor ? CompassMarkerKind.QuestDoor : CompassMarkerKind.Objective;
}

public static class CompassCustomMarker
{
    public const string Id = "custom-waypoint";

    public const string WorldContext = "world";

    public static CompassMarker? Of(string? contextId, double waypointX, double waypointY, double playerX, double playerY)
    {
        if (!string.Equals(contextId, WorldContext, StringComparison.Ordinal) || !double.IsFinite(waypointX + waypointY + playerX + playerY))
            return null;
        var dx = waypointX - playerX;
        var dz = waypointY - playerY;
        if (dx * dx + dz * dz <= 0) return null;
        return new CompassMarker(Id, CompassModel.Bearing(dx, dz), CompassMarkerKind.Custom, true, Math.Sqrt(dx * dx + dz * dz));
    }
}

public readonly record struct InteractionPrompt(string Verb, string Target, string KeyLabel, double HoldProgress, string Icon = "", string Notice = "", string Detail = "");

public readonly record struct AmmoReadout(bool HasWeapon, int Clip, int Reserve, bool Infinite);

public readonly record struct CompassTick(double Position, string? Label, double Alpha, bool Major);

public readonly record struct CompassMarkerView(string Id, CompassMarkerKind Kind, double Position, double Alpha, bool Pinned, double Distance = double.NaN, bool Discovered = true)
{
    public int Icon { get; init; } = WorldMapFeed.UnknownIcon;

    public CompassElevation Elevation { get; init; } = CompassElevation.Level;

    public double Scale { get; init; } = 1;
}

public sealed class CompassModel
{
    private const double TickStep = 15;
    private const double FadeBand = 0.25;

    private static readonly string[] Names = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];

    private readonly List<CompassTick> _ticks = new();
    private readonly List<CompassMarkerView> _views = new();
    private readonly Dictionary<string, int> _pinSide = new();
    private readonly HashSet<string> _pinnedNow = new();
    private HashSet<string> _visible = new();
    private HashSet<string> _scratch = new();

    public CompassModel(double visibleSpanDegrees = 180, double hysteresisDegrees = 4)
    {
        if (!(visibleSpanDegrees > 0 && visibleSpanDegrees <= 360)) throw new ArgumentOutOfRangeException(nameof(visibleSpanDegrees));
        if (!(hysteresisDegrees >= 0)) throw new ArgumentOutOfRangeException(nameof(hysteresisDegrees));
        Span = visibleSpanDegrees;
        Hysteresis = hysteresisDegrees;
    }

    public double Span { get; }

    public double Hysteresis { get; }

    public IReadOnlyList<CompassTick> Ticks => _ticks;

    public IReadOnlyList<CompassMarkerView> Markers => _views;

    public static double Normalize360(double degrees)
    {
        if (!double.IsFinite(degrees)) return 0;
        double r = degrees % 360;
        if (r < 0) r += 360;
        return r >= 360 ? 0 : r;
    }

    public static double Bearing(double dx, double dz) => Normalize360(Math.Atan2(dx, -dz) * 180 / Math.PI);

    public static double Delta(double bearing, double heading)
    {
        double d = (bearing - heading) % 360;
        if (d >= 180) d -= 360;
        else if (d < -180) d += 360;
        return d;
    }

    public static int WholeDegrees(double heading) => (int)Math.Round(Normalize360(heading)) % 360;

    public static string Cardinal(double heading) => Names[(int)Math.Round(Normalize360(heading) / 45, MidpointRounding.AwayFromZero) % 8];

    public void Update(double heading, IReadOnlyList<CompassMarker> markers)
    {
        if (!double.IsFinite(heading)) heading = 0;
        double half = Span / 2;
        _ticks.Clear();
        _views.Clear();

        for (double bearing = 0; bearing < 360; bearing += TickStep)
        {
            double delta = Delta(bearing, heading);
            if (Math.Abs(delta) > half) continue;
            double position = delta / half;
            bool major = bearing % 45 == 0;
            _ticks.Add(new CompassTick(position, major ? Names[(int)(bearing / 45)] : null, EdgeFade(position), major));
        }

        _scratch.Clear();
        _pinnedNow.Clear();
        for (int i = 0; i < markers.Count; i++)
        {
            var marker = markers[i];
            if (!double.IsFinite(marker.Bearing)) continue;
            double delta = Delta(marker.Bearing, heading);
            double distance = Math.Abs(delta);
            bool inRange = _visible.Contains(marker.Id) ? distance <= half + Hysteresis : distance <= half;
            if (inRange)
            {
                _scratch.Add(marker.Id);
                _pinSide.Remove(marker.Id);
                double position = Math.Clamp(delta / half, -1, 1);
                double alpha = EdgeFade(position) * Math.Clamp(marker.DistanceAlpha, 0, 1);
                _views.Add(new CompassMarkerView(marker.Id, marker.Kind, position, alpha, false, marker.Distance, marker.Discovered)
                {
                    Icon = marker.Icon,
                    Elevation = marker.Elevation,
                    Scale = marker.Scale,
                });
            }
            else if (marker.Pinned)
            {
                int side = delta < 0 ? -1 : 1;
                if (_pinSide.TryGetValue(marker.Id, out int previous) && distance >= 180 - Hysteresis) side = previous;
                _pinSide[marker.Id] = side;
                _pinnedNow.Add(marker.Id);
                _views.Add(new CompassMarkerView(marker.Id, marker.Kind, side, Math.Clamp(marker.DistanceAlpha, 0, 1), true, marker.Distance, marker.Discovered)
                {
                    Icon = marker.Icon,
                    Elevation = marker.Elevation,
                    Scale = marker.Scale,
                });
            }
            else
            {
                _pinSide.Remove(marker.Id);
            }
        }

        foreach (string id in _pinSide.Keys)
        {
            if (!_pinnedNow.Contains(id)) _pinSide.Remove(id);
        }

        (_visible, _scratch) = (_scratch, _visible);
    }

    private static double EdgeFade(double position) => Math.Clamp((1 - Math.Abs(position)) / FadeBand, 0, 1);
}

public readonly record struct CompassTarget(string Id, double X, double Z, CompassMarkerKind Kind, bool Pinned = false, bool Discovered = true)
{
    public int Icon { get; init; } = WorldMapFeed.UnknownIcon;

    public double Y { get; init; } = double.NaN;
}

public static class CompassMarkerProjection
{
    public const string LocationMaxSetting = "fHUDCompassLocationMaxDist";
    public const string SurvivalLocationMaxSetting = "fSurvivalCompassLocationMaxDist";
    public const string ElevationThresholdSetting = "fQuestMarkerZDiffThreshold";
    public const string LocationMinPercentSizeSetting = "fMapMarkerMinPercentSize";
    public const string LocationMaxPercentSizeSetting = "fMapMarkerMaxPercentSize";
    public const string LocationMinFadeAlphaSetting = "fMapMarkerMinFadeAlpha";
    public const string LocationFadeStartSetting = "iMapMarkerFadeStartDistance";
    public const string LocationFullAlphaSetting = "iMapMarkerFullAlphaDistance";
    public const string HostileBaseSetting = "fPerceptionCompassBase";
    public const string HostileMultSetting = "fPerceptionCompassMult";
    public const string SurvivalHostileBaseSetting = "fSurvivalPerceptionCompassBase";
    public const string SurvivalHostileMultSetting = "fSurvivalPerceptionCompassMult";
    public const int MaxLocationMarkers = 15;
    public const int MaxHudMarkers = 48;

    public static double? HostileRange(IRecordReader reader, double perception, bool survival)
    {
        var range = GmstSettings.Float(reader, survival ? SurvivalHostileBaseSetting : HostileBaseSetting, float.NaN)
            + GmstSettings.Float(reader, survival ? SurvivalHostileMultSetting : HostileMultSetting, float.NaN) * perception;
        return double.IsFinite(range) && range > 0 ? range : null;
    }

    public static double? LocationRange(IRecordReader reader, bool survival = false) =>
        ReadPositiveFloat(reader, survival ? SurvivalLocationMaxSetting : LocationMaxSetting);

    public static double? ElevationThreshold(IRecordReader reader) =>
        ReadNonNegativeFloat(reader, ElevationThresholdSetting);

    public static CompassLocationDisplay LocationDisplay(IRecordReader reader)
    {
        try
        {
            double? minSize = ReadFiniteFloat(reader, LocationMinPercentSizeSetting);
            double? maxSize = ReadFiniteFloat(reader, LocationMaxPercentSizeSetting);
            double? minAlpha = ReadFiniteFloat(reader, LocationMinFadeAlphaSetting);
            double? fadeStart = GmstSettings.Int(reader, LocationFadeStartSetting) is { } fs && fs > 0 ? fs : null;
            double? fullAlpha = GmstSettings.Int(reader, LocationFullAlphaSetting) is { } fa && fa >= 0 ? fa : null;
            return new CompassLocationDisplay(minSize, maxSize, minAlpha, fadeStart, fullAlpha);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return CompassLocationDisplay.Empty; }
    }

    public static CompassElevation ElevationOf(double fromY, double targetY, double? threshold)
    {
        if (!double.IsFinite(fromY) || !double.IsFinite(targetY) || threshold is not { } limit || !double.IsFinite(limit) || limit < 0)
            return CompassElevation.Level;
        double dy = targetY - fromY;
        if (dy > limit) return CompassElevation.Above;
        if (dy < -limit) return CompassElevation.Below;
        return CompassElevation.Level;
    }

    public static List<CompassMarker> Project(double fromX, double fromZ, IEnumerable<CompassTarget> targets, double? locationRange)
    {
        var markers = new List<CompassMarker>();
        var origin = new CompassOrigin(fromX, double.NaN, fromZ);
        foreach (var target in targets)
            Add(markers, origin, target, locationRange, null);
        return markers;
    }

    public static List<CompassMarker> ProjectLocations(double fromX, double fromZ, IEnumerable<MapMarker> locations, double? locationRange, Func<string, CompassTarget?>? resolve = null)
    {
        var markers = new List<CompassMarker>();
        ProjectLocationsCore(new CompassOrigin(fromX, double.NaN, fromZ), locations, locationRange, CompassLocationDisplay.Empty, markers, resolve);
        return markers;
    }

    public static List<CompassMarker> ProjectQuests(double fromX, double fromZ, IEnumerable<CompassTarget> targets) =>
        Project(fromX, fromZ, targets, null);

    public static void ProjectQuestsInto(double fromX, double fromZ, IReadOnlyList<CompassTarget> targets, List<CompassMarker> into) =>
        ProjectQuestsInto(new CompassOrigin(fromX, double.NaN, fromZ), targets, null, into);

    public static void ProjectQuestsInto(CompassOrigin origin, IReadOnlyList<CompassTarget> targets, double? elevationThreshold, List<CompassMarker> into)
    {
        for (int i = 0; i < targets.Count && into.Count < MaxHudMarkers; i++)
            Add(into, origin, targets[i], null, elevationThreshold);
    }

    public static void ProjectLocationsInto(double fromX, double fromZ, IReadOnlyList<MapMarker> locations, double? locationRange, List<CompassMarker> into, Func<string, CompassTarget?>? resolve = null) =>
        ProjectLocationsCore(new CompassOrigin(fromX, double.NaN, fromZ), locations, locationRange, CompassLocationDisplay.Empty, into, resolve);

    public static void ProjectLocationsInto(CompassOrigin origin, IReadOnlyList<MapMarker> locations, double? locationRange, CompassLocationDisplay display, List<CompassMarker> into) =>
        ProjectLocationsCore(origin, locations, locationRange, display, into, null);

    private static void ProjectLocationsCore(CompassOrigin origin, IEnumerable<MapMarker> locations, double? locationRange, CompassLocationDisplay display, List<CompassMarker> into, Func<string, CompassTarget?>? resolve)
    {
        var candidates = new List<CompassMarker>();
        foreach (var location in locations)
        {
            if (BuildMarker(origin, AsTarget(location, resolve), locationRange, null, display) is { } marker)
                candidates.Add(marker);
        }
        candidates.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        int limit = Math.Min(MaxLocationMarkers, Math.Max(0, MaxHudMarkers - into.Count));
        int count = Math.Min(candidates.Count, limit);
        for (int i = 0; i < count; i++)
            into.Add(candidates[i]);
    }

    private static double? ReadPositiveFloat(IRecordReader reader, string name)
    {
        var value = ReadFiniteFloat(reader, name);
        return value is > 0 ? value : null;
    }

    private static double? ReadNonNegativeFloat(IRecordReader reader, string name)
    {
        var value = ReadFiniteFloat(reader, name);
        return value is >= 0 ? value : null;
    }

    private static double? ReadFiniteFloat(IRecordReader reader, string name)
    {
        try
        {
            var value = GmstSettings.Float(reader, name, float.NaN);
            return float.IsFinite(value) ? value : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private static CompassTarget? AsTarget(MapMarker location, Func<string, CompassTarget?>? resolve) =>
        resolve?.Invoke(location.Id) ?? new CompassTarget(location.Id, location.X, location.Y, CompassMarker.KindOfMapMarker(location), false, location.Discovered) { Icon = location.Icon };

    private static void Add(List<CompassMarker> markers, CompassOrigin origin, CompassTarget? target, double? locationRange, double? elevationThreshold)
    {
        if (markers.Count >= MaxHudMarkers) return;
        if (BuildMarker(origin, target, locationRange, elevationThreshold, CompassLocationDisplay.Empty) is { } marker)
            markers.Add(marker);
    }

    private static CompassMarker? BuildMarker(CompassOrigin origin, CompassTarget? target, double? locationRange, double? elevationThreshold, CompassLocationDisplay display)
    {
        if (target is not { } found || !double.IsFinite(origin.X) || !double.IsFinite(origin.Z) || !double.IsFinite(found.X) || !double.IsFinite(found.Z)) return null;
        double dx = found.X - origin.X;
        double dz = found.Z - origin.Z;
        double dy = found.Kind != CompassMarkerKind.Custom && double.IsFinite(origin.Y) && double.IsFinite(found.Y) ? found.Y - origin.Y : 0;
        double distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (!double.IsFinite(distance)) return null;
        bool isLocation = found.Kind is CompassMarkerKind.Location or CompassMarkerKind.LocationUndiscovered;
        if (isLocation && locationRange is { } range && double.IsFinite(range) && range > 0 && distance > range) return null;
        var elevation = found.Kind == CompassMarkerKind.Custom || isLocation
            ? CompassElevation.Level
            : ElevationOf(origin.Y, found.Y, elevationThreshold);
        double scale = isLocation ? display.ScaleOf(distance, locationRange) : 1;
        double distanceAlpha = isLocation ? display.AlphaOf(distance, locationRange) : 1;
        return new CompassMarker(found.Id, CompassModel.Bearing(dx, dz), found.Kind, found.Pinned, distance, found.Discovered)
        {
            Icon = found.Icon,
            Elevation = elevation,
            Scale = scale,
            DistanceAlpha = distanceAlpha,
        };
    }
}
