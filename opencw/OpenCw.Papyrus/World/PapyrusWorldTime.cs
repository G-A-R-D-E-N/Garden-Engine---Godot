namespace OpenCommonwealth.Services.Papyrus.World
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

public readonly record struct GameCalendarMove(double FromHours, double ToHours);

public sealed record GameClockStart(DateOnly? Epoch, double? Hour, double? TimeScale, double? DaysPassed, IReadOnlyList<string> Missing);

public sealed class GameCalendar
{
    public const string YearId = "GameYear";
    public const string MonthId = "GameMonth";
    public const string DayId = "GameDay";
    public const string HourId = "GameHour";
    public const string DaysPassedId = "GameDaysPassed";
    public const string TimeScaleId = "TimeScale";
    public const string SectionName = "calendar.json";
    public const int SectionVersion = 1;
    public const int YearBase = 2000;
    public const double MinTimeScale = 0.01;
    public static readonly IReadOnlyList<string> GlobalIds = [YearId, MonthId, DayId, HourId, DaysPassedId, TimeScaleId];

    private double _timeScale;
    private double _daysAnchor;
    private double _daysAnchorHours;

    public GameCalendar(DateOnly epoch, double startHour, double timeScale, double? daysPassed = null)
    {
        if (!IsHour(startHour)) throw new ArgumentOutOfRangeException(nameof(startHour), startHour, "the start hour is not a time of day");
        if (!IsTimeScale(timeScale)) throw new ArgumentOutOfRangeException(nameof(timeScale), timeScale, "the time scale is out of range");
        Epoch = epoch;
        TotalHours = startHour;
        _timeScale = timeScale;
        if (daysPassed is { } days)
        {
            if (!OpenCommonwealth.Services.Lighting.GameClock.IsDaysPassedFor(days, epoch, startHour)) throw new ArgumentOutOfRangeException(nameof(daysPassed), daysPassed, "the days passed are out of range");
            AnchorDays(days);
        }
    }

    public static GameCalendar Following(OpenCommonwealth.Services.Lighting.GameClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var calendar = new GameCalendar(clock.Epoch, clock.HourOfDay, clock.TimeScale);
        calendar.TotalHours = clock.TotalHours;
        calendar.AnchorDays(clock.DaysPassed);
        return calendar;
    }

    public event Action<GameCalendarMove>? Moved;

    public DateOnly Epoch { get; private set; }

    public double TotalHours { get; private set; }

    public bool Paused { get; set; }

    public double TimeScale
    {
        get => _timeScale;
        set => _timeScale = IsTimeScale(value) ? value : _timeScale;
    }

    public int DayIndex => (int)Math.Floor(TotalHours / 24.0);

    public double HourOfDay => TotalHours - DayIndex * 24.0;

    public DateOnly Date => Epoch.AddDays(DayIndex);

    public int Year => Date.Year;

    public int Month => Date.Month;

    public int Day => Date.Day;

    public double DaysPassed => DaysPassedAt(TotalHours);

    public static GameClockStart ReadStart(Func<string, double?> global)
    {
        ArgumentNullException.ThrowIfNull(global);
        var missing = new List<string>();
        var year = global(YearId);
        var month = global(MonthId);
        var day = global(DayId);
        var epoch = EpochOf(year, month, day);
        if (epoch is null) missing.AddRange([YearId, MonthId, DayId]);
        var hour = Usable(HourId, IsHour);
        var scale = Usable(TimeScaleId, IsTimeScale);
        var days = Usable(DaysPassedId, OpenCommonwealth.Services.Lighting.GameClock.IsDaysPassed);
        return new GameClockStart(epoch, hour, scale, days, missing);

        double? Usable(string id, Func<double, bool> valid)
        {
            if (global(id) is { } value && valid(value)) return value;
            missing.Add(id);
            return null;
        }
    }

    public static DateOnly? EpochOf(double? year, double? month, double? day)
    {
        if (Whole(year) is not { } y || Whole(month) is not { } m || Whole(day) is not { } d || y < 1) return null;
        if (y < 1000) y += YearBase;
        if (y > 9999 || m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(y, m)) return null;
        return new DateOnly(y, m, d);
    }

    public void Advance(double realSeconds)
    {
        if (Paused || !(realSeconds > 0) || !double.IsFinite(realSeconds)) return;
        MoveTo(TotalHours + realSeconds * TimeScale / 3600.0);
    }

    public bool Skip(double hours)
    {
        if (!double.IsFinite(hours) || hours < 0) throw new ArgumentOutOfRangeException(nameof(hours), hours, "game time only skips forward");
        return MoveTo(TotalHours + hours);
    }

    public void Follow(double totalHours) => MoveTo(totalHours);

    public IReadOnlyList<(string Id, double Value)> Globals() =>
    [
        (YearId, Year - YearBase), (MonthId, Month), (DayId, Day),
        (HourId, HourOfDay), (DaysPassedId, DaysPassed), (TimeScaleId, TimeScale),
    ];

    public int Publish(Action<string, double> sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        var globals = Globals();
        foreach (var (id, value) in globals) sink(id, value);
        return globals.Count;
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        var root = new JsonObject
        {
            ["version"] = SectionVersion,
            ["epoch"] = Epoch.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["hours"] = TotalHours,
            ["timescale"] = TimeScale,
            ["days"] = DaysPassed,
        };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return;
        DateOnly epoch;
        double hours, scale, days;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("the calendar is not an object");
            if ((int?)root["version"] != SectionVersion) throw new FormatException("unsupported calendar version");
            epoch = DateOnly.ParseExact(root["epoch"]?.GetValue<string>() ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture);
            hours = root["hours"]?.GetValue<double>() ?? double.NaN;
            scale = root["timescale"]?.GetValue<double>() ?? double.NaN;
            days = root["days"]?.GetValue<double>() ?? OpenCommonwealth.Services.Lighting.GameClock.DerivedDaysPassed(hours);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("the calendar is malformed", ex); }
        if (!double.IsFinite(scale) || scale < MinTimeScale || !OpenCommonwealth.Services.Lighting.GameClock.IsInRange(epoch, hours, days))
            throw new FormatException("the calendar row is out of range");
        Epoch = epoch;
        TimeScale = scale;
        TotalHours = hours;
        AnchorDays(days);
    }

    private void AnchorDays(double days)
    {
        _daysAnchor = days;
        _daysAnchorHours = TotalHours;
    }

    private static bool IsHour(double value) => double.IsFinite(value) && value >= 0 && value < 24;

    private static bool IsTimeScale(double value) => double.IsFinite(value) && value >= MinTimeScale;

    private double DaysPassedAt(double hours) => _daysAnchor + (hours - _daysAnchorHours) / 24.0;

    private bool InRange(double hours) => OpenCommonwealth.Services.Lighting.GameClock.IsInRange(Epoch, hours, DaysPassedAt(hours));

    private bool MoveTo(double hours)
    {
        if (!InRange(hours)) return false;
        if (hours == TotalHours) return true;
        var from = TotalHours;
        TotalHours = hours;
        Moved?.Invoke(new GameCalendarMove(from, hours));
        return true;
    }

    private static int? Whole(double? value) =>
        value is { } v && double.IsFinite(v) && Math.Abs(v - Math.Round(v)) < 1e-6 && Math.Abs(v) < 1e6 ? (int)Math.Round(v) : null;
}
}

namespace OpenCommonwealth.Services.Papyrus.World
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

public enum TimeSkipKind
{
    Wait,
    Sleep,
}

public sealed class TimeSkip
{
    public const string WaitRegistration = "PlayerWait";
    public const string SleepRegistration = "PlayerSleep";
    public const int MaxMenuHours = 24;
    public const double DefaultHoursPerRealSecond = 8.0;

    private readonly GameCalendar _calendar;
    private readonly Func<TimeSkipKind, string?>? _refusal;
    private readonly Func<TimeSkipKind, PapyrusValue, string?>? _bedRefusal;
    private readonly Action? _bedSaveRequested;
    private readonly TimeSkipEvents _events;
    private double _hoursPerRealSecond = DefaultHoursPerRealSecond;

    public TimeSkip(GameCalendar calendar, EventRegistrations registrations, IScriptHost host,
        Func<TimeSkipKind, string?>? refusal = null,
        Func<TimeSkipKind, PapyrusValue, string?>? bedRefusal = null,
        Action? bedSaveRequested = null)
    {
        _calendar = calendar;
        _refusal = refusal;
        _bedRefusal = bedRefusal;
        _bedSaveRequested = bedSaveRequested;
        _events = new TimeSkipEvents(registrations, host);
    }

    public TimeSkipKind? Active { get; private set; }

    public PapyrusValue Bed { get; private set; }

    public double StartDays { get; private set; }

    public double EndDays { get; private set; }

    public double RemainingHours { get; private set; }

    public int Delivered => _events.Delivered;

    public int Failed => _events.Failed;

    public double HoursPerRealSecond
    {
        get => _hoursPerRealSecond;
        set => _hoursPerRealSecond = double.IsFinite(value) && value > 0 ? value : DefaultHoursPerRealSecond;
    }

    public event Action<TimeSkipKind, bool>? Finished;

    public static string? HoursRefusal(double hours) =>
        !double.IsFinite(hours) || hours < 1 || hours > MaxMenuHours ? $"the hours must be between 1 and {MaxMenuHours}" : null;

    public string? Begin(TimeSkipKind kind, double hours, PapyrusValue bed = default)
    {
        if (Active is { } running) return $"a {running.ToString().ToLowerInvariant()} is already running";
        if (HoursRefusal(hours) is { } hoursReason) return hoursReason;
        if (_refusal?.Invoke(kind) is { Length: > 0 } reason) return reason;
        if (_bedRefusal?.Invoke(kind, bed) is { Length: > 0 } bedReason) return bedReason;
        Active = kind;
        Bed = kind == TimeSkipKind.Sleep ? bed : PapyrusValue.None;
        RemainingHours = hours;
        StartDays = _calendar.DaysPassed;
        EndDays = StartDays + hours / 24.0;
        _events.RaiseStart(kind, StartDays, EndDays, Bed);
        return null;
    }

    public bool Step(double realSeconds)
    {
        if (Active is null || !(realSeconds > 0) || !double.IsFinite(realSeconds)) return false;
        var hours = Math.Min(RemainingHours, realSeconds * _hoursPerRealSecond);
        RemainingHours -= hours;
        if (!MoveCalendar(hours))
        {
            Finish(true);
            return true;
        }
        if (Active is null || RemainingHours > 1e-9) return false;
        Finish(false);
        return true;
    }

    private bool MoveCalendar(double hours)
    {
        try { return _calendar.Skip(hours); }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    public bool Interrupt()
    {
        if (Active is null) return false;
        Finish(true);
        return true;
    }

    public void Cancel()
    {
        Active = null;
        Bed = PapyrusValue.None;
        RemainingHours = 0;
    }

    private void Finish(bool interrupted)
    {
        var kind = Active!.Value;
        var bed = Bed;
        Cancel();
        _events.RaiseStop(kind, interrupted, bed);
        if (kind == TimeSkipKind.Sleep && !interrupted) _bedSaveRequested?.Invoke();
        Finished?.Invoke(kind, interrupted);
    }
}
}
