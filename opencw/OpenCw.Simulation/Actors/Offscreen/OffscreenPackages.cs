namespace OpenCommonwealth.Services.Offscreen;

public readonly record struct OffscreenSchedule(string Package, uint Flags, int Month, int Weekday, int Date, int Hour, int Minute = -1);

public sealed record PackageKeeping(uint Flags, int Hour, int Minute, uint DurationMinutes, bool NeedsDone, bool CanFinish);

public enum PackageHold
{
    Keep,
    Release,
    ReleaseAndMark,
}

public sealed class DailyMarks
{
    private readonly HashSet<string> _marks = new(StringComparer.OrdinalIgnoreCase);

    public int Day { get; private set; }

    public IReadOnlyCollection<string> All => _marks;

    public void Add(string actor, string package, int day) => Load(day, [$"{actor}|{package}"]);

    public bool Has(string actor, string package, int day) => day == Day && _marks.Contains($"{actor}|{package}");

    public void Load(int day, IEnumerable<string> marks)
    {
        if (day != Day) _marks.Clear();
        Day = day;
        _marks.UnionWith(marks);
    }

    public void Clear() => _marks.Clear();
}

public static class OffscreenPackages
{
    public const uint MustReachLocation = 0x2;
    public const uint MustComplete = 0x4;
    public const uint OncePerDay = 0x400;

    public static PackageHold Hold(PackageKeeping package, double startedHours, double nowHours, bool reached, bool forced)
    {
        var finished = reached && package.CanFinish;
        var done = (package.Flags & OncePerDay) != 0 ? PackageHold.ReleaseAndMark : PackageHold.Release;
        if ((package.Flags & MustComplete) != 0)
        {
            if (package.DurationMinutes > 0)
            {
                if (forced) return PackageHold.Release;
                if (package.NeedsDone && !reached) return PackageHold.Keep;
                if (InWindow(package, startedHours, nowHours)) return PackageHold.Keep;
                return package.NeedsDone && !finished ? PackageHold.Release : done;
            }
            if (package.CanFinish) return finished ? done : PackageHold.Keep;
        }
        if ((package.Flags & MustReachLocation) != 0 && !forced && !reached) return PackageHold.Keep;
        return finished && package.DurationMinutes == 0 ? done : PackageHold.Release;
    }

    private static double OfDay(double hours) => hours - Math.Floor(hours / 24.0) * 24.0;

    private static bool InWindow(PackageKeeping package, double startedHours, double nowHours)
    {
        var startedOfDay = OfDay(startedHours);
        var start = package.Hour >= 0 ? package.Hour + Math.Max(package.Minute, 0) / 60.0 : startedOfDay;
        var end = start + package.DurationMinutes / 60.0;
        var begun = Math.Floor(startedHours / 24.0) * 24.0 + start;
        if (end > 23 && startedHours < begun && startedOfDay < end - 23) begun -= 24.0;
        if (nowHours - begun >= 24.0) return false;
        var hour = OfDay(nowHours);
        /* Invariant: an end past hour 23 wraps by 23, not 24. */
        return end > 23 ? hour >= start || hour < end - 23 : hour >= start && hour < end;
    }

    /* Invariant: the schedule fields compare as "not later than" each day since the actor was last processed; the weekday is always today's. */
    public static IReadOnlyList<string> Missed(IEnumerable<OffscreenSchedule> schedules, DateOnly last, double lastHour, DateOnly today, int weekday, double hour, string running)
    {
        bool Fell(OffscreenSchedule schedule)
        {
            if (schedule.Weekday >= 0 && schedule.Weekday > weekday) return false;
            double? start = schedule.Hour < 0 ? null : schedule.Hour + Math.Max(schedule.Minute, 0) / 60.0;
            for (var day = last; day <= today; day = day.AddDays(1))
            {
                if (schedule.Month > 0 && schedule.Month > day.Month) continue;
                if (schedule.Date > 0 && schedule.Date > day.Day) continue;
                if (start is not { } at || ((day != today || at <= hour) && (day != last || at > lastHour))) return true;
            }
            return false;
        }

        static int Order(int value, bool any) => any ? int.MaxValue : value;

        return schedules
            .Where(schedule => (schedule.Flags & MustComplete) != 0 && schedule.Package != running && Fell(schedule))
            .OrderBy(schedule => Order(schedule.Month, schedule.Month <= 0))
            .ThenBy(schedule => Order(schedule.Date, schedule.Date <= 0))
            .ThenBy(schedule => Order(schedule.Weekday, schedule.Weekday < 0))
            .ThenBy(schedule => Order(schedule.Hour, schedule.Hour < 0))
            .ThenBy(schedule => Math.Max(schedule.Minute, 0))
            .Select(schedule => schedule.Package)
            .ToArray();
    }
}
