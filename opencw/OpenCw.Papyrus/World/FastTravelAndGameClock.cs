namespace OpenCommonwealth.Services.Papyrus.World
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

public readonly record struct MapMarkerState(bool Visible, bool CanTravel);

public sealed class FastTravelState(Func<string, MapMarkerState?> readMarker)
{
    public const string SectionName = "fast-travel.json";
    public const int SectionVersion = 1;
    private readonly Dictionary<string, MapMarkerState> _markers = new(StringComparer.OrdinalIgnoreCase);
    public bool Enabled { get; set; } = true;

    public MapMarkerState? Marker(string key) => _markers.TryGetValue(key, out var state) ? state : readMarker(key);

    public bool AddToMap(string key, bool allowTravel)
    {
        if (Marker(key) is not { } marker) return false;
        _markers[key] = marker with { Visible = true, CanTravel = allowTravel };
        return true;
    }

    public bool SetMarkerTravel(string key, bool enabled)
    {
        if (Marker(key) is not { } marker) return false;
        _markers[key] = marker with { CanTravel = enabled };
        return true;
    }

    public void Clear() { Enabled = true; _markers.Clear(); }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        var markers = new JsonArray();
        foreach (var (key, marker) in _markers.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            markers.Add(new JsonObject { ["key"] = key, ["visible"] = marker.Visible, ["travel"] = marker.CanTravel });
        var root = new JsonObject { ["version"] = SectionVersion, ["enabled"] = Enabled, ["markers"] = markers };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) { Clear(); return; }
        var markers = new Dictionary<string, MapMarkerState>(StringComparer.OrdinalIgnoreCase);
        bool enabled;
        try
        {
            var root = JsonNode.Parse(payload) as JsonObject ?? throw new FormatException("fast travel state is not an object");
            if ((int?)root["version"] != SectionVersion) throw new FormatException("unsupported fast travel state version");
            enabled = root["enabled"]?.GetValue<bool>() ?? throw new FormatException("missing fast travel enabled flag");
            var rows = root["markers"] as JsonArray ?? throw new FormatException("missing map markers");
            foreach (var node in rows)
            {
                var row = node as JsonObject ?? throw new FormatException("invalid map marker");
                var key = row["key"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(key) || !markers.TryAdd(key, new MapMarkerState(
                    row["visible"]?.GetValue<bool>() ?? throw new FormatException("missing marker visibility"),
                    row["travel"]?.GetValue<bool>() ?? throw new FormatException("missing marker travel flag"))))
                    throw new FormatException("invalid or duplicate map marker key");
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("fast travel state is malformed", ex); }
        Clear();
        Enabled = enabled;
        foreach (var (key, marker) in markers) _markers.Add(key, marker);
    }
}

public interface IFastTravelNativeHost
{
    bool RequestTravel(string key);
    bool TravelAllowed();
    bool CanResolveAlias { get; }
    string? ResolveAlias(string quest, int alias);
}

public sealed class FastTravelNativeCallbacks(Func<string, bool> requestTravel, Func<bool>? travelAllowed = null,
    Func<string, int, string?>? resolveAlias = null) : IFastTravelNativeHost
{
    public bool RequestTravel(string key) => requestTravel(key);
    public bool TravelAllowed() => travelAllowed?.Invoke() ?? true;
    public bool CanResolveAlias => resolveAlias is not null;
    public string? ResolveAlias(string quest, int alias) => resolveAlias?.Invoke(quest, alias);
}

public sealed class FastTravelNativeAdapters(IScriptHost host, EvidenceGate gate, FastTravelState state,
    IFastTravelNativeHost travelHost)
{
    public FastTravelNativeAdapters(IScriptHost host, EvidenceGate gate, FastTravelState state,
        Func<string, bool> requestTravel, Func<bool>? travelAllowed = null, Func<string, int, string?>? resolveAlias = null)
        : this(host, gate, state, new FastTravelNativeCallbacks(requestTravel, travelAllowed, resolveAlias)) { }

    public const string SystemKey = "system.fast_travel";
    private static NativeBinding.Native Native(string script, string name, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body) =>
        new(NativeBinding.Family("fast-travel", SystemKey, script, name), body);

    public AdapterReport Bind()
    {
        var game = NativeBinding.Bind(host, gate, SystemKey, "bound to fast travel state and movement request", NativeTargetKind.Static, null,
            Native("Game", "EnableFastTravel", Enable), Native("Game", "IsFastTravelEnabled", IsEnabled), Native("Game", "FastTravel", Travel));
        var marker = NativeBinding.Bind(host, gate, SystemKey, "bound to map marker state", NativeTargetKind.EngineObject, null,
            Native("ObjectReference", "AddToMap", Add), Native("ObjectReference", "CanFastTravelToMarker", CanTravel),
            Native("ObjectReference", "CanFastTravelToMapMarker", CanTravel),
            Native("ObjectReference", "EnableFastTravel", EnableMarker));
        return new AdapterReport(game.Natives.Concat(marker.Natives).ToArray(), game.Bound + marker.Bound, game.Unbound + marker.Unbound);
    }

    private static bool Flag(IReadOnlyList<PapyrusValue> args, bool fallback)
    {
        if (args.Count > 1 || (args.Count == 1 && args[0].Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("expected an optional bool");
        return args.Count == 0 ? fallback : args[0].Flag;
    }
    private static void NoArgs(IReadOnlyList<PapyrusValue> args)
    {
        if (args.Count != 0) throw new InvalidOperationException("expected no arguments");
    }
    private string Key(PapyrusValue value) => EnableNativeAdapters.RefKey(value, travelHost.CanResolveAlias ? travelHost.ResolveAlias : null);
    private PapyrusValue Enable(PapyrusValue receiver, IReadOnlyList<PapyrusValue> args) { state.Enabled = Flag(args, true); return PapyrusValue.None; }
    private PapyrusValue IsEnabled(PapyrusValue receiver, IReadOnlyList<PapyrusValue> args)
    { NoArgs(args); return PapyrusValue.FromBool(state.Enabled && travelHost.TravelAllowed()); }
    private PapyrusValue Travel(PapyrusValue receiver, IReadOnlyList<PapyrusValue> args)
    {
        if (args.Count != 1) throw new InvalidOperationException("Game.FastTravel takes one destination reference");
        var key = Key(args[0]);
        if (!travelHost.RequestTravel(key)) throw new InvalidOperationException($"fast travel destination {key} could not be scheduled");
        return PapyrusValue.None;
    }
    private PapyrusValue Add(PapyrusValue receiver, IReadOnlyList<PapyrusValue> args)
    { var flag = Flag(args, false); state.AddToMap(Key(receiver), flag); return PapyrusValue.None; }
    private PapyrusValue EnableMarker(PapyrusValue receiver, IReadOnlyList<PapyrusValue> args)
    { var flag = Flag(args, true); state.SetMarkerTravel(Key(receiver), flag); return PapyrusValue.None; }
    private PapyrusValue CanTravel(PapyrusValue receiver, IReadOnlyList<PapyrusValue> args)
    { NoArgs(args); return PapyrusValue.FromBool(state.Marker(Key(receiver)) is { CanTravel: true }); }
}
}

namespace OpenCommonwealth.Services.Lighting
{

public enum GameClockMode
{
    Running,
    Fixed,
    Accelerated,
}

public readonly record struct GameClockJump(double FromHours, double ToHours);

public sealed class GameClock
{
    public static readonly DateOnly DefaultEpoch = new(2287, 10, 23);
    public const double DefaultStartHour = 10.0;
    public const double DefaultTimeScale = 1.0;
    public const double MinTimeScale = 0.01;
    public const double DefaultAcceleratedScale = 3600.0;
    public const double DefaultJumpThresholdHours = 0.25;

    private double _timeScale = DefaultTimeScale;
    private double _acceleratedScale = DefaultAcceleratedScale;

    public GameClock(DateOnly? epoch = null, double startHours = DefaultStartHour)
    {
        Epoch = epoch ?? DefaultEpoch;
        TotalHours = double.IsFinite(startHours) ? startHours : DefaultStartHour;
    }

    public event Action<GameClockJump>? Jumped;

    public DateOnly Epoch { get; }

    public double TotalHours { get; private set; }

    public bool Paused { get; set; }

    public GameClockMode Mode { get; set; } = GameClockMode.Running;

    public double TimeScale
    {
        get => _timeScale;
        set => _timeScale = double.IsFinite(value) ? Math.Max(MinTimeScale, value) : DefaultTimeScale;
    }

    public double AcceleratedScale
    {
        get => _acceleratedScale;
        set => _acceleratedScale = double.IsFinite(value) ? Math.Max(MinTimeScale, value) : DefaultAcceleratedScale;
    }

    public double Rate => Mode == GameClockMode.Accelerated ? _acceleratedScale : _timeScale;

    public int DayIndex => (int)Math.Floor(TotalHours / 24.0);

    public double HourOfDay => TotalHours - DayIndex * 24.0;

    public DateOnly Date => Epoch.AddDays(DayIndex);

    public double CalendarHours => CalendarHoursAt(TotalHours);

    public double CalendarHoursAt(double totalHours) =>
        Epoch == DefaultEpoch ? totalHours : (Epoch.DayNumber - DefaultEpoch.DayNumber) * 24.0 + totalHours;

    public void Advance(double realSeconds)
    {
        if (Paused || Mode == GameClockMode.Fixed || !(realSeconds > 0.0)) return;
        MoveTo(TotalHours + realSeconds * Rate / 3600.0);
    }

    public void SetTimeOfDay(double hour) => MoveTo(DayIndex * 24.0 + Wrap24(hour));

    public void SetDate(DateOnly date, double hour) => MoveTo((date.DayNumber - Epoch.DayNumber) * 24.0 + hour);

    public void PassHours(long hours)
    {
        var target = TotalHours + hours;
        var day = Epoch.DayNumber + Math.Floor(target / 24.0);
        if (hours < 0 || !double.IsFinite(target) || day < DateOnly.MinValue.DayNumber || day > DateOnly.MaxValue.DayNumber)
            throw new ArgumentOutOfRangeException(nameof(hours), "the resulting game date is outside the supported range");
        MoveTo(target);
    }

    public void Scrub(double deltaHours) => MoveTo(TotalHours + deltaHours);

    private void MoveTo(double hours)
    {
        if (!double.IsFinite(hours)) return;
        double from = TotalHours;
        TotalHours = hours;
        if (Math.Abs(hours - from) > DefaultJumpThresholdHours) Jumped?.Invoke(new GameClockJump(from, hours));
    }

    private static double Wrap24(double hour)
    {
        double w = hour % 24.0;
        return w < 0.0 ? w + 24.0 : w;
    }
}

public static class GameClockSave
{
    public const string SectionName = "game-clock.json";
    private sealed record Payload(int Version, string Epoch, double Hours, double TimeScale);

    public static IReadOnlyDictionary<string, byte[]> Sections(GameClock clock) => new Dictionary<string, byte[]>
    {
        [SectionName] = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new Payload(1, clock.Epoch.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), clock.TotalHours, clock.TimeScale))
    };

    public static (DateOnly Epoch, double Hours, double TimeScale)? Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var bytes)) return null;
        Payload? payload;
        try { payload = System.Text.Json.JsonSerializer.Deserialize<Payload>(bytes); }
        catch (System.Text.Json.JsonException ex) { throw new FormatException("invalid game clock", ex); }
        if (payload is null || payload.Version != 1 || !DateOnly.TryParseExact(payload.Epoch, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var epoch)
            || !double.IsFinite(payload.Hours) || !double.IsFinite(payload.TimeScale) || payload.TimeScale < GameClock.MinTimeScale
            || epoch.DayNumber + Math.Floor(payload.Hours / 24) < DateOnly.MinValue.DayNumber
            || epoch.DayNumber + Math.Floor(payload.Hours / 24) > DateOnly.MaxValue.DayNumber)
            throw new FormatException("invalid game clock state");
        return (epoch, payload.Hours, payload.TimeScale);
    }

    public static void Restore(GameClock clock, (DateOnly Epoch, double Hours, double TimeScale) saved)
    {
        var target = (saved.Epoch.DayNumber - clock.Epoch.DayNumber) * 24.0 + saved.Hours;
        clock.Scrub(target - clock.TotalHours);
        clock.TimeScale = saved.TimeScale;
    }
}

}
