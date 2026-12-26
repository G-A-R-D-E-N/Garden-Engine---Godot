using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Furniture;

public enum SandboxActivity { Sleep, Breakfast, Lunch, Dinner }

public readonly record struct SandboxNow(SandboxActivity? Activity);

public enum SandboxStep { Sitting, Sleeping, EatStanding, EatSitting, Wandering, IdleMarker, Furniture }

public sealed record SandboxStepRules(float DurationBase, float EnergyMult, float RangeMult,
    IReadOnlyList<float> StepMult, IReadOnlyList<float> StepEnergyMult, float InterMarkerMinMeters)
{
    public static SandboxStepRules? Read(IRecordReader reader, out IReadOnlyList<string> missing)
    {
        var gaps = new List<string>();
        float Value(string name)
        {
            if (GmstSettings.FloatOrNull(reader, name) is { } value) return value;
            gaps.Add(name);
            return 0f;
        }
        var steps = Enum.GetNames<SandboxStep>();
        var rules = new SandboxStepRules(Value("fSandboxDurationBase"), Value("fSandboxEnergyMult"), Value("fSandboxDurationRangeMult"),
            Array.ConvertAll(steps, step => Value("fSandboxDurationMult" + step)),
            Array.ConvertAll(steps, step => Value("fSandboxEnergyMult" + step)),
            Value("fSandBoxInterMarkerMinDist") / WorldScale.Fo4UnitsPerMeter);
        missing = gaps;
        return gaps.Count == 0 ? rules : null;
    }

    public double Hours(SandboxStep step, float energy, double roll)
    {
        double middle = DurationBase * StepMult[(int)step] * (1.0 + EnergyMult * StepEnergyMult[(int)step] * energy);
        return Math.Max(0.0, middle * (1.0 + RangeMult * (2.0 * roll - 1.0)));
    }
}

public readonly record struct SandboxWindow(float StartMin, float StartMax, float DurationMin, float DurationMax);

public sealed record SandboxScheduleRules(SandboxWindow Sleep, SandboxWindow Breakfast, SandboxWindow Lunch, SandboxWindow Dinner)
{
    public static SandboxScheduleRules? Read(IRecordReader reader, out IReadOnlyList<string> missing)
    {
        var gaps = new List<string>();
        float Value(string name)
        {
            if (GmstSettings.FloatOrNull(reader, name) is { } value) return value;
            gaps.Add(name);
            return 0f;
        }
        SandboxWindow Meal(string meal) => new(Value($"fSandbox{meal}Min"), Value($"fSandbox{meal}Max"),
            Value("fSandboxMealDurationMin"), Value("fSandboxMealDurationMax"));
        var rules = new SandboxScheduleRules(
            new SandboxWindow(Value("fSandboxSleepStartMin"), Value("fSandboxSleepStartMax"),
                Value("fSandboxSleepDurationMin"), Value("fSandboxSleepDurationMax")),
            Meal("Breakfast"), Meal("Lunch"), Meal("Dinner"));
        missing = gaps;
        return gaps.Count == 0 ? rules : null;
    }
}

public static class SandboxSchedule
{
    private const double HoursPerDay = 24.0;

    // Invariant: a pure function of actor seed, day and activity, so a load or a cell reload gives the same routine.
    public static (double Start, double End) WindowOn(SandboxScheduleRules rules, ulong seed, long day, SandboxActivity activity)
    {
        var window = activity switch
        {
            SandboxActivity.Sleep => rules.Sleep,
            SandboxActivity.Breakfast => rules.Breakfast,
            SandboxActivity.Lunch => rules.Lunch,
            _ => rules.Dinner,
        };
        double span = window.StartMax - window.StartMin;
        if (span < 0) span += HoursPerDay;
        double start = day * HoursPerDay + window.StartMin + span * Roll(seed, day, activity, 0);
        double length = window.DurationMin + (window.DurationMax - window.DurationMin) * Roll(seed, day, activity, 1);
        return (start, start + Math.Max(0.0, length));
    }

    public static SandboxActivity? ActivityAt(SandboxScheduleRules rules, ulong seed, double totalHours)
    {
        long today = (long)Math.Floor(totalHours / HoursPerDay);
        SandboxActivity? active = null;
        double earliest = double.MaxValue;
        for (long day = today - 2; day <= today; day++)
        {
            foreach (var activity in Enum.GetValues<SandboxActivity>())
            {
                var (start, end) = WindowOn(rules, seed, day, activity);
                if (totalHours < start || totalHours >= end || start >= earliest) continue;
                earliest = start;
                active = activity;
            }
        }
        return active;
    }

    public static void Narrow<T>(List<T> spots, SandboxNow now, Predicate<T> bed, Predicate<T> seat)
    {
        var wanted = now.Activity switch
        {
            null => null,
            SandboxActivity.Sleep => bed,
            _ => seat,
        };
        if (wanted is not null && spots.Exists(wanted)) spots.RemoveAll(spot => !wanted(spot));
        else spots.RemoveAll(bed);
    }

    private static double Roll(ulong seed, long day, SandboxActivity activity, int draw)
    {
        ulong x = unchecked(seed + (ulong)(day * 8 + (long)activity * 2 + draw) * 0x9E3779B97F4A7C15UL);
        x = unchecked((x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL);
        x = unchecked((x ^ (x >> 27)) * 0x94D049BB133111EBUL);
        x ^= x >> 31;
        return (x >> 11) * (1.0 / (1UL << 53));
    }
}
