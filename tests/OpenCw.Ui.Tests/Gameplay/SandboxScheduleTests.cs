using System.Collections.Generic;
using OpenCommonwealth.Services.Furniture;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class SandboxScheduleTests
{
    private static readonly SandboxScheduleRules Rules = new(
        new SandboxWindow(22f, 2f, 6f, 8f),
        new SandboxWindow(7f, 7f, 1f, 1f),
        new SandboxWindow(12f, 12f, 1f, 1f),
        new SandboxWindow(18f, 18f, 1f, 1f));

    [Theory]
    [InlineData(1UL)]
    [InlineData(99UL)]
    [InlineData(123456789UL)]
    public void A_sleep_window_that_wraps_midnight_starts_between_its_two_hours(ulong seed)
    {
        var (start, end) = SandboxSchedule.WindowOn(Rules, seed, 3, SandboxActivity.Sleep);

        Assert.InRange(start, 3 * 24 + 22.0, 4 * 24 + 2.0);
        Assert.InRange(end - start, 6.0, 8.0);
        Assert.Equal((start, end), SandboxSchedule.WindowOn(Rules, seed, 3, SandboxActivity.Sleep));
    }

    [Fact]
    public void The_activity_is_the_one_in_progress_including_one_started_yesterday()
    {
        var (start, end) = SandboxSchedule.WindowOn(Rules, 7, 3, SandboxActivity.Sleep);

        Assert.Equal(SandboxActivity.Sleep, SandboxSchedule.ActivityAt(Rules, 7, 4 * 24 + 3.0));
        Assert.Equal(SandboxActivity.Sleep, SandboxSchedule.ActivityAt(Rules, 7, (start + end) / 2));
        Assert.Equal(SandboxActivity.Lunch, SandboxSchedule.ActivityAt(Rules, 7, 4 * 24 + 12.5));
        Assert.Null(SandboxSchedule.ActivityAt(Rules, 7, 4 * 24 + 15.0));
    }

    [Theory]
    [InlineData(SandboxActivity.Sleep, "bed")]
    [InlineData(SandboxActivity.Lunch, "chair")]
    public void An_activity_with_a_fitting_object_takes_only_that(SandboxActivity activity, string expected)
    {
        var spots = new List<string> { "bed", "chair", "marker" };

        SandboxSchedule.Narrow(spots, new SandboxNow(activity), s => s == "bed", s => s == "chair");

        Assert.Equal([expected], spots);
    }

    [Fact]
    public void Beds_are_left_alone_outside_the_sleep_activity()
    {
        var spots = new List<string> { "bed", "chair", "marker" };

        SandboxSchedule.Narrow(spots, new SandboxNow(null), s => s == "bed", s => s == "chair");

        Assert.Equal(["chair", "marker"], spots);
    }

    [Fact]
    public void A_step_lasts_longer_or_shorter_with_energy_and_varies_by_the_range()
    {
        float[] mult = [1f, 4f, 1f, 1f, 2f, 1f, 1f];
        float[] energy = [-0.01f, 0f, 0f, 0f, 0.01f, 0f, 0f];
        var rules = new SandboxStepRules(2f, 1f, 0.5f, mult, energy, 0f);

        Assert.Equal(1.0, rules.Hours(SandboxStep.Sitting, 50f, 0.5), 3);
        Assert.Equal(6.0, rules.Hours(SandboxStep.Wandering, 50f, 0.5), 3);
        Assert.Equal(4.0, rules.Hours(SandboxStep.Sleeping, 50f, 0.0), 3);
        Assert.Equal(12.0, rules.Hours(SandboxStep.Sleeping, 50f, 1.0), 3);
    }

    [Fact]
    public void Hours_come_from_game_settings()
    {
        var reader = new FakeRecordReader();
        string[] names =
        [
            "fSandboxSleepStartMin", "fSandboxSleepStartMax", "fSandboxSleepDurationMin", "fSandboxSleepDurationMax",
            "fSandboxBreakfastMin", "fSandboxBreakfastMax", "fSandboxLunchMin", "fSandboxLunchMax",
            "fSandboxDinnerMin", "fSandboxDinnerMax", "fSandboxMealDurationMin", "fSandboxMealDurationMax",
        ];
        for (int i = 0; i < names.Length; i++) reader.EngineDefaults[names[i]] = i;

        var rules = SandboxScheduleRules.Read(reader, out var missing);

        Assert.Empty(missing);
        Assert.Equal(new SandboxWindow(0f, 1f, 2f, 3f), rules!.Sleep);
        Assert.Equal(new SandboxWindow(8f, 9f, 10f, 11f), rules.Dinner);

        reader.EngineDefaults.Remove("fSandboxLunchMax");

        Assert.Null(SandboxScheduleRules.Read(reader, out missing));
        Assert.Equal("fSandboxLunchMax", Assert.Single(missing));
    }
}
