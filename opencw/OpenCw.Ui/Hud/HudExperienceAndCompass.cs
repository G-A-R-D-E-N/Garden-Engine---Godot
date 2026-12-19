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

    public const string LegendaryKeyword = "EncTypeLegendary";

    public static bool IsLegendary(IRecordReader reader, string npcId) =>
        reader.FindEditorId(LegendaryKeyword, "KYWD") is { } keyword && reader.FormLinks(npcId, "KWDA").Contains(keyword, StringComparer.OrdinalIgnoreCase);
}

public static class HudEffectIcon
{
    public const int None = 1;
    public const int Disease = 50;
    public const int Hunger = 52;
    public const int Thirst = 53;
    public const int Chems = 54;
    public const int Max = 59;

    public static readonly int[] Used = { Disease, Hunger, Thirst, Chems };
}

public enum CrosshairState
{
    Hidden,
    Default,
    Sneaking,
    Hostile,
    Friendly,
    Interactable,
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

public readonly record struct CompassMarker(string Id, double Bearing, CompassMarkerKind Kind, bool Pinned = false, double Distance = double.NaN, bool Discovered = true)
{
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
        return new CompassMarker(Id, CompassModel.Bearing(dx, dz), CompassMarkerKind.Custom, true);
    }
}

public readonly record struct InteractionPrompt(string Verb, string Target, string KeyLabel, double HoldProgress, string Icon = "", string Notice = "");

public readonly record struct AmmoReadout(bool HasWeapon, int Clip, int Reserve, bool Infinite);

public readonly record struct CompassTick(double Position, string? Label, double Alpha, bool Major);

public readonly record struct CompassMarkerView(string Id, CompassMarkerKind Kind, double Position, double Alpha, bool Pinned, double Distance = double.NaN, bool Discovered = true);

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
        foreach (var marker in markers)
        {
            if (!double.IsFinite(marker.Bearing)) continue;
            double delta = Delta(marker.Bearing, heading);
            double distance = Math.Abs(delta);
            bool inRange = _visible.Contains(marker.Id) ? distance <= half + Hysteresis : distance <= half;
            if (inRange)
            {
                _scratch.Add(marker.Id);
                _pinSide.Remove(marker.Id);
                double position = Math.Clamp(delta / half, -1, 1);
                _views.Add(new CompassMarkerView(marker.Id, marker.Kind, position, EdgeFade(position), false, marker.Distance, marker.Discovered));
            }
            else if (marker.Pinned)
            {
                int side = delta < 0 ? -1 : 1;
                if (_pinSide.TryGetValue(marker.Id, out int previous) && distance >= 180 - Hysteresis) side = previous;
                _pinSide[marker.Id] = side;
                _pinnedNow.Add(marker.Id);
                _views.Add(new CompassMarkerView(marker.Id, marker.Kind, side, 1, true, marker.Distance, marker.Discovered));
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

public readonly record struct CompassTarget(string Id, double X, double Z, CompassMarkerKind Kind, bool Pinned = false, bool Discovered = true);

public static class CompassMarkerProjection
{
    public const string LocationMaxSetting = "fHUDCompassLocationMaxDist";
    public const string HostileBaseSetting = "fPerceptionCompassBase";
    public const string HostileMultSetting = "fPerceptionCompassMult";
    public const string SurvivalHostileBaseSetting = "fSurvivalPerceptionCompassBase";
    public const string SurvivalHostileMultSetting = "fSurvivalPerceptionCompassMult";

    public static double? HostileRange(IRecordReader reader, double perception, bool survival)
    {
        var range = GmstSettings.Float(reader, survival ? SurvivalHostileBaseSetting : HostileBaseSetting, float.NaN)
            + GmstSettings.Float(reader, survival ? SurvivalHostileMultSetting : HostileMultSetting, float.NaN) * perception;
        return double.IsFinite(range) && range > 0 ? range : null;
    }

    public static double? LocationRange(IRecordReader reader)
    {
        try
        {
            var range = GmstSettings.Float(reader, LocationMaxSetting, float.NaN);
            return float.IsFinite(range) && range > 0 ? range : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public static List<CompassMarker> Project(double fromX, double fromZ, IEnumerable<CompassTarget> targets, double? locationRange)
    {
        var markers = new List<CompassMarker>();
        foreach (var target in targets)
            Add(markers, fromX, fromZ, target, locationRange);
        return markers;
    }

    public static List<CompassMarker> ProjectLocations(double fromX, double fromZ, IEnumerable<MapMarker> locations, double? locationRange, Func<string, CompassTarget?>? resolve = null)
    {
        var markers = new List<CompassMarker>();
        foreach (var location in locations)
            Add(markers, fromX, fromZ, AsTarget(location, resolve), locationRange);
        return markers;
    }

    public static List<CompassMarker> ProjectQuests(double fromX, double fromZ, IEnumerable<CompassTarget> targets) =>
        Project(fromX, fromZ, targets, null);

    public static void ProjectQuestsInto(double fromX, double fromZ, IReadOnlyList<CompassTarget> targets, List<CompassMarker> into)
    {
        for (int i = 0; i < targets.Count; i++)
            Add(into, fromX, fromZ, targets[i], null);
    }

    public static void ProjectLocationsInto(double fromX, double fromZ, IReadOnlyList<MapMarker> locations, double? locationRange, List<CompassMarker> into, Func<string, CompassTarget?>? resolve = null)
    {
        for (int i = 0; i < locations.Count; i++)
            Add(into, fromX, fromZ, AsTarget(locations[i], resolve), locationRange);
    }

    private static CompassTarget? AsTarget(MapMarker location, Func<string, CompassTarget?>? resolve) =>
        resolve?.Invoke(location.Id) ?? new CompassTarget(location.Id, location.X, location.Y, CompassMarker.KindOfMapMarker(location), false, location.Discovered);

    private static void Add(List<CompassMarker> markers, double fromX, double fromZ, CompassTarget? target, double? locationRange)
    {
        if (target is not { } found || !double.IsFinite(fromX) || !double.IsFinite(fromZ) || !double.IsFinite(found.X) || !double.IsFinite(found.Z)) return;
        double dx = found.X - fromX;
        double dz = found.Z - fromZ;
        double distance = Math.Sqrt(dx * dx + dz * dz);
        if (!double.IsFinite(distance)) return;
        bool isLocation = found.Kind is CompassMarkerKind.Location or CompassMarkerKind.LocationUndiscovered;
        if (isLocation && locationRange is { } range && double.IsFinite(range) && range > 0 && distance > range) return;
        markers.Add(new CompassMarker(found.Id, CompassModel.Bearing(dx, dz), found.Kind, found.Pinned, distance, found.Discovered));
    }
}
