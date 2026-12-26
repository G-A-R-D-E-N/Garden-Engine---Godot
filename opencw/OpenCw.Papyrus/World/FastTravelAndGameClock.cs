namespace OpenCommonwealth.Services.Papyrus.World
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

public readonly record struct MapWaypointState(string ContextId, double X, double Y);

public readonly record struct MapMarkerState(bool Visible, bool CanTravel, bool Discovered = false);

public sealed class FastTravelState
{
    public const string SectionName = "fast-travel.json";
    public const int SectionVersion = 1;
    private readonly MapMarkerStore _markers;

    public FastTravelState(Func<string, MapMarkerState?> readMarker) => _markers = new MapMarkerStore(readMarker);

    public FastTravelState(Func<string, (bool Definitive, MapMarkerState? State)> tryReadMarker) => _markers = new MapMarkerStore(tryReadMarker);

    public bool Enabled { get; set; } = true;

    public bool SurvivalBlocked => OpenCommonwealth.Core.GameDifficulty.IsSurvival;

    public bool EffectiveEnabled => Enabled && !SurvivalBlocked;

    public MapWaypointState? Waypoint { get; private set; }

    public MapMarkerState? Marker(string key) => _markers.Marker(key);

    public bool AddToMap(string key, bool allowTravel) => _markers.AddToMap(key, allowTravel);

    public bool SetMarkerTravel(string key, bool enabled)
    {
        if (!enabled) OpenCommonwealth.Core.SurvivalGate.DisallowFastTravelDestination(key);
        return _markers.SetMarkerTravel(key, enabled);
    }

    public void SetAllMarkerVisibility(IEnumerable<string> keys, bool visible, bool canTravel)
    {
        foreach (var key in keys)
            _markers.SetVisibility(key, visible, canTravel);
    }

    public IEnumerable<string> KnownMarkerKeys => _markers.Entries.Select(pair => pair.Key).ToArray();

    public void SetSurvivalFastTravelAllowed(string key, bool allowed)
    {
        if (allowed) OpenCommonwealth.Core.SurvivalGate.AllowFastTravelDestination(key);
        else OpenCommonwealth.Core.SurvivalGate.DisallowFastTravelDestination(key);
    }

    public bool SetWaypoint(MapWaypointState? waypoint)
    {
        if (waypoint is not { } placed) { Waypoint = null; return true; }
        if (string.IsNullOrWhiteSpace(placed.ContextId) || !double.IsFinite(placed.X) || !double.IsFinite(placed.Y)) return false;
        Waypoint = placed;
        return true;
    }

    public bool Discover(string key) => _markers.Discover(key);

    public void Clear() { Enabled = true; _markers.Clear(); Waypoint = null; }

    public IReadOnlyDictionary<string, byte[]> Sections() =>
        FastTravelStatePersistence.Sections(Enabled, Waypoint, _markers.Entries);

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) { Clear(); return; }
        var parsed = FastTravelStatePersistence.Parse(payload);
        Clear();
        Enabled = parsed.Enabled;
        Waypoint = parsed.Waypoint;
        foreach (var (key, marker) in parsed.Markers) _markers.AddStored(key, marker);
    }
}

public interface IFastTravelNativeHost
{
    bool RequestTravel(string key);
    bool TravelAllowed();
    bool CanResolveAlias { get; }
    string? ResolveAlias(string quest, int alias);
    string? EligibilityRefusal() => null;
}

public sealed class FastTravelNativeCallbacks(Func<string, bool> requestTravel, Func<bool>? travelAllowed = null,
    Func<string, int, string?>? resolveAlias = null, Func<string?>? eligibilityRefusal = null) : IFastTravelNativeHost
{
    public bool RequestTravel(string key) => requestTravel(key);
    public bool TravelAllowed() => travelAllowed?.Invoke() ?? true;
    public bool CanResolveAlias => resolveAlias is not null;
    public string? ResolveAlias(string quest, int alias) => resolveAlias?.Invoke(quest, alias);
    public string? EligibilityRefusal() => eligibilityRefusal?.Invoke();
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
    { NoArgs(args); return PapyrusValue.FromBool(state.EffectiveEnabled && travelHost.TravelAllowed() && travelHost.EligibilityRefusal() is null); }
    private PapyrusValue Travel(PapyrusValue receiver, IReadOnlyList<PapyrusValue> args)
    {
        if (args.Count != 1) throw new InvalidOperationException("Game.FastTravel takes one destination reference");
        var key = Key(args[0]);
        if (state.SurvivalBlocked && OpenCommonwealth.Core.SurvivalGate.FastTravelRefusal(key) is { } survivalRefusal)
            throw new InvalidOperationException(survivalRefusal);
        if (travelHost.EligibilityRefusal() is { Length: > 0 } refusal) throw new InvalidOperationException(refusal);
        if (!travelHost.RequestTravel(key)) throw new InvalidOperationException($"fast travel destination {key} could not be scheduled");
        return PapyrusValue.None;
    }
    private PapyrusValue Add(PapyrusValue receiver, IReadOnlyList<PapyrusValue> args)
    { var flag = Flag(args, false); state.AddToMap(Key(receiver), flag); return PapyrusValue.None; }
    private PapyrusValue EnableMarker(PapyrusValue receiver, IReadOnlyList<PapyrusValue> args)
    { var flag = Flag(args, true); state.SetMarkerTravel(Key(receiver), flag); return PapyrusValue.None; }
    private PapyrusValue CanTravel(PapyrusValue receiver, IReadOnlyList<PapyrusValue> args)
    {
        NoArgs(args);
        var key = Key(receiver);
        return PapyrusValue.FromBool(OpenCommonwealth.Core.SurvivalGate.FastTravelRefusal(key) is null && state.Marker(key) is { CanTravel: true });
    }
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

public enum GameClockSkip
{
    None,
    Travelled,
    Waited,
}

public readonly record struct GameClockJump(double FromHours, double ToHours)
{
    public GameClockSkip Skip { get; init; }
}

public sealed class GameClock
{
    public static readonly DateOnly DefaultEpoch = new(2287, 10, 23);
    public const double DefaultStartHour = 10.0;
    public const double DefaultTimeScale = 1.0;
    public const double MinTimeScale = 0.01;
    public const double DefaultAcceleratedScale = 3600.0;
    public const double DefaultJumpThresholdHours = 0.25;

    private const double DaysPassedTolerance = 1e-6;

    private double _timeScale = DefaultTimeScale;
    private double _acceleratedScale = DefaultAcceleratedScale;
    private double _daysAnchor;
    private double _daysAnchorHours;

    public GameClock(DateOnly? epoch = null, double startHours = DefaultStartHour, double? daysPassed = null)
    {
        Epoch = epoch ?? DefaultEpoch;
        TotalHours = double.IsFinite(startHours) ? startHours : DefaultStartHour;
        if (daysPassed is { } days) SetDaysPassed(days);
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

    public double DaysPassed => DaysPassedAt(TotalHours);

    public int Weekday => (int)((Math.Floor(DaysPassed + 1e-9) % 7 + 7) % 7);

    public int PreviousWeekday => (Weekday + 6) % 7;

    public static bool IsDaysPassed(double days) => days >= 0 && days <= DateOnly.MaxValue.DayNumber;

    public static bool IsDaysPassedFor(double days, DateOnly epoch, double hours) =>
        IsDaysPassed(days) && days <= epoch.DayNumber + hours / 24.0 + DaysPassedTolerance;

    public static bool IsSupportedHours(DateOnly epoch, double hours)
    {
        var day = epoch.DayNumber + Math.Floor(hours / 24.0);
        return double.IsFinite(hours) && day >= DateOnly.MinValue.DayNumber && day <= DateOnly.MaxValue.DayNumber;
    }

    public static bool IsInRange(DateOnly epoch, double hours, double daysPassed) =>
        IsSupportedHours(epoch, hours) && IsDaysPassedFor(daysPassed, epoch, hours);

    public static double DerivedDaysPassed(double hours) => Math.Min(Math.Max(0.0, hours / 24.0), DateOnly.MaxValue.DayNumber);

    public void SetDaysPassed(double days)
    {
        if (!IsDaysPassedFor(days, Epoch, TotalHours)) return;
        AnchorDays(days);
    }

    public void RestoreState(double hours, double timeScale, double daysPassed)
    {
        MoveTo(hours);
        TimeScale = timeScale;
        AnchorDays(daysPassed);
    }

    private void AnchorDays(double days)
    {
        _daysAnchor = days;
        _daysAnchorHours = TotalHours;
    }

    public double CalendarHours => CalendarHoursAt(TotalHours);

    public double CalendarHoursAt(double totalHours) =>
        Epoch == DefaultEpoch ? totalHours : (Epoch.DayNumber - DefaultEpoch.DayNumber) * 24.0 + totalHours;

    public double AbsoluteHours => Epoch.DayNumber * 24.0 + TotalHours;

    public void Advance(double realSeconds)
    {
        if (Paused || Mode == GameClockMode.Fixed || !(realSeconds > 0.0)) return;
        MoveInRange(TotalHours + realSeconds * Rate / 3600.0);
    }

    public bool SetTimeOfDay(double hour) => MoveInRange(DayIndex * 24.0 + Wrap24(hour));

    public void SetDate(DateOnly date, double hour) => MoveInRange((date.DayNumber - Epoch.DayNumber) * 24.0 + hour);

    public void PassHours(long hours)
    {
        var target = TotalHours + hours;
        if (hours < 0 || !InRange(target))
            throw new ArgumentOutOfRangeException(nameof(hours), "the resulting game date is outside the supported range");
        MoveTo(target, GameClockSkip.Waited);
    }

    public bool Scrub(double deltaHours) =>
        MoveInRange(TotalHours + deltaHours, deltaHours > 0 ? GameClockSkip.Travelled : GameClockSkip.None);

    private double DaysPassedAt(double hours) => _daysAnchor + (hours - _daysAnchorHours) / 24.0;

    private bool InRange(double hours) => IsInRange(Epoch, hours, DaysPassedAt(hours));

    private bool MoveInRange(double hours, GameClockSkip skip = GameClockSkip.None)
    {
        if (!InRange(hours)) return false;
        MoveTo(hours, skip);
        return true;
    }

    private void MoveTo(double hours, GameClockSkip skip = GameClockSkip.None)
    {
        if (!double.IsFinite(hours)) return;
        double from = TotalHours;
        TotalHours = hours;
        if (Math.Abs(hours - from) > DefaultJumpThresholdHours || (skip != GameClockSkip.None && hours != from))
            Jumped?.Invoke(new GameClockJump(from, hours) { Skip = skip });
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
    private sealed record Payload(int Version, string Epoch, double Hours, double TimeScale, double? DaysPassed = null);

    public static IReadOnlyDictionary<string, byte[]> Sections(GameClock clock) => new Dictionary<string, byte[]>
    {
        [SectionName] = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new Payload(1, clock.Epoch.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), clock.TotalHours, clock.TimeScale, clock.DaysPassed))
    };

    public static (DateOnly Epoch, double Hours, double TimeScale, double DaysPassed)? Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var bytes)) return null;
        Payload? payload;
        try { payload = System.Text.Json.JsonSerializer.Deserialize<Payload>(bytes); }
        catch (System.Text.Json.JsonException ex) { throw new FormatException("invalid game clock", ex); }
        if (payload is null || payload.Version != 1 || !DateOnly.TryParseExact(payload.Epoch, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var epoch)
            || !double.IsFinite(payload.Hours) || !double.IsFinite(payload.TimeScale) || payload.TimeScale < GameClock.MinTimeScale
            || !GameClock.IsSupportedHours(epoch, payload.Hours))
            throw new FormatException("invalid game clock state");
        var daysPassed = payload.DaysPassed ?? GameClock.DerivedDaysPassed(payload.Hours);
        if (!GameClock.IsDaysPassedFor(daysPassed, epoch, payload.Hours)) throw new FormatException("invalid game clock state");
        return (epoch, payload.Hours, payload.TimeScale, daysPassed);
    }

    public static void Restore(GameClock clock, (DateOnly Epoch, double Hours, double TimeScale, double DaysPassed) saved)
    {
        var target = (saved.Epoch.DayNumber - clock.Epoch.DayNumber) * 24.0 + saved.Hours;
        clock.RestoreState(target, saved.TimeScale, saved.DaysPassed);
    }
}

}
