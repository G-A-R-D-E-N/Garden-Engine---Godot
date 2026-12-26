using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Offscreen;
using Xunit;

namespace OpenCommonwealth.Tests.Gameplay;

public class OffscreenActorsTests
{
    private sealed class Seen : IOffscreenUpdate
    {
        public List<(string Ref, double Elapsed)> Calls { get; } = new();

        public void Update(OffscreenActor actor, double nowHours) => Calls.Add((actor.RefKey, nowHours - actor.UpdatedHours));
    }

    private static OffscreenActor Actor(string refKey) => new()
    {
        RefKey = refKey,
        BaseKey = "base",
        NpcKey = "base",
        Cell = "cell",
        UpdatedHours = 1,
    };

    [Fact]
    public void Update_takes_turns_and_resumes_where_the_frame_budget_stopped()
    {
        var actors = new OffscreenActors();
        for (var i = 0; i < 5; i++) actors.Put(Actor($"a{i}"));
        var seen = new Seen();

        var first = actors.Update(1, 2, seen);
        var frame = 2ul;
        while (seen.Calls.Count < 5 && frame < 10) actors.Update(frame++, 2, seen);

        Assert.InRange(first, 1, PackageRefreshFrameBudget.MaxRefreshesPerFrame);
        Assert.Equal(new[] { "a0", "a1", "a2", "a3", "a4" }, seen.Calls.ConvertAll(call => call.Ref));
        Assert.All(seen.Calls, call => Assert.Equal(1, call.Elapsed));
        Assert.Equal(0, actors.Update(20, 2, seen));
    }

    [Fact]
    public void Remove_keeps_the_turn_order_of_the_rest()
    {
        var actors = new OffscreenActors();
        actors.Put(Actor("a"));
        var seen = new Seen();
        actors.Update(1, 2, seen);
        actors.Put(Actor("b"));
        actors.Put(Actor("c"));

        Assert.True(actors.Remove("A"));
        Assert.False(actors.Remove("a"));
        actors.Update(2, 3, seen);

        Assert.Equal("b", seen.Calls[1].Ref);
        Assert.Equal(2, actors.Count);
    }

    [Fact]
    public void Movement_time_uses_the_hour_of_day_scaled_to_real_seconds()
    {
        Assert.Equal(360, OffscreenTravel.MovementSeconds(23, 25, 20), 6);
        Assert.Equal(360, OffscreenTravel.MovementSeconds(23, 73, 20), 6);
    }

    [Fact]
    public void Advance_walks_the_route_and_changes_cell_at_a_door()
    {
        var actor = Actor("a");
        OffscreenTravel.SetRoute(actor,
        [
            new OffscreenStop(100, 0, 0, "A", null, false),
            new OffscreenStop(500, 0, 0, "B", null, true),
            new OffscreenStop(600, 0, 0, "B", null, false),
        ], "package", goalRadius: 10);
        actor.Cell = "A";

        OffscreenTravel.Advance(actor, 50);
        Assert.Equal((50f, "A", 0), (actor.X, actor.Cell, actor.Step));

        OffscreenTravel.Advance(actor, 100);
        Assert.Equal((550f, "B", 2), (actor.X, actor.Cell, actor.Step));

        Assert.Equal(960, OffscreenTravel.Advance(actor, 1000), 3);
        Assert.Equal((590f, "B", 3), (actor.X, actor.Cell, actor.Step));
        Assert.True(OffscreenTravel.Within(actor, new OffscreenStop(600, 0, 0, "B", null, false), 10));
        Assert.False(OffscreenTravel.Within(actor, new OffscreenStop(590, 0, 0, "C", null, false), 10));
    }

    [Fact]
    public void Missed_keeps_must_complete_windows_that_fell_since_last_processed()
    {
        const uint must = OffscreenPackages.MustComplete;
        var schedules = new[]
        {
            new OffscreenSchedule("any-hour", must, -1, -1, -1, -1),
            new OffscreenSchedule("noon", must, -1, -1, -1, 12),
            new OffscreenSchedule("eight", must, -1, -1, -1, 8),
            new OffscreenSchedule("running", must, -1, -1, -1, 7),
            new OffscreenSchedule("later-weekday", must, -1, 5, -1, 1),
            new OffscreenSchedule("optional", 0, -1, -1, -1, 6),
        };
        var day = new DateOnly(2287, 10, 23);

        Assert.Equal(new[] { "eight", "any-hour" }, OffscreenPackages.Missed(schedules, day, 0, day, 2, 9.5, "running"));
        Assert.Equal(new[] { "eight", "noon", "any-hour" }, OffscreenPackages.Missed(schedules, day.AddDays(-1), 0, day, 2, 9.5, "running"));
        Assert.Equal(new[] { "any-hour" }, OffscreenPackages.Missed(schedules, day, 8.5, day, 2, 9.5, "running"));
        OffscreenSchedule[] halfPast = [new("half-past", must, -1, -1, -1, 8, 30)];
        Assert.Empty(OffscreenPackages.Missed(halfPast, day, 0, day, 2, 8.25, "running"));
        Assert.Equal(new[] { "half-past" }, OffscreenPackages.Missed(halfPast, day, 0, day, 2, 8.5, "running"));
    }

    [Fact]
    public void Must_complete_keeps_until_the_scheduled_end_unless_a_check_is_forced()
    {
        var eightToTen = new PackageKeeping(OffscreenPackages.MustComplete, 8, 0, 120, true, false);

        Assert.Equal(PackageHold.Keep, OffscreenPackages.Hold(eightToTen, 8, 12, reached: false, forced: false));
        Assert.Equal(PackageHold.Keep, OffscreenPackages.Hold(eightToTen, 8, 9, reached: true, forced: false));
        Assert.Equal(PackageHold.Release, OffscreenPackages.Hold(eightToTen, 8, 10, reached: true, forced: false));
        Assert.Equal(PackageHold.Release, OffscreenPackages.Hold(eightToTen, 8, 7, reached: true, forced: false));
        Assert.Equal(PackageHold.Release, OffscreenPackages.Hold(eightToTen, 8, 9, reached: true, forced: true));

        Assert.Equal(PackageHold.Release, OffscreenPackages.Hold(eightToTen, 8, 33, reached: true, forced: false));
        var oncePerDay = eightToTen with { CanFinish = true, Flags = OffscreenPackages.MustComplete | OffscreenPackages.OncePerDay };
        Assert.Equal(PackageHold.ReleaseAndMark, OffscreenPackages.Hold(oncePerDay, 8, 10, reached: true, forced: false));

        var pastMidnight = eightToTen with { Hour = 22, DurationMinutes = 240, NeedsDone = false, Flags = OffscreenPackages.MustComplete | OffscreenPackages.OncePerDay };
        Assert.Equal(PackageHold.Keep, OffscreenPackages.Hold(pastMidnight, 22, 23, reached: false, forced: false));
        Assert.Equal(PackageHold.Keep, OffscreenPackages.Hold(pastMidnight, 22, 26, reached: false, forced: false));
        Assert.Equal(PackageHold.ReleaseAndMark, OffscreenPackages.Hold(pastMidnight, 22, 27, reached: false, forced: false));

        var tenToNoon = eightToTen with { Hour = 10, NeedsDone = false };
        Assert.Equal(PackageHold.Keep, OffscreenPackages.Hold(tenToNoon, -14, -13, reached: false, forced: false));
        Assert.Equal(PackageHold.Release, OffscreenPackages.Hold(tenToNoon, -14, -11, reached: false, forced: false));
    }

    [Fact]
    public void Must_complete_without_a_duration_and_must_reach_wait_for_the_actor()
    {
        var walk = new PackageKeeping(OffscreenPackages.MustComplete | OffscreenPackages.OncePerDay, -1, -1, 0, true, true);
        Assert.Equal(PackageHold.Keep, OffscreenPackages.Hold(walk, 8, 9, reached: false, forced: true));
        Assert.Equal(PackageHold.ReleaseAndMark, OffscreenPackages.Hold(walk, 8, 9, reached: true, forced: false));
        Assert.Equal(PackageHold.Release, OffscreenPackages.Hold(walk with { CanFinish = false }, 8, 9, reached: false, forced: false));

        var reach = new PackageKeeping(OffscreenPackages.MustReachLocation, -1, -1, 0, true, false);
        Assert.Equal(PackageHold.Keep, OffscreenPackages.Hold(reach, 8, 9, reached: false, forced: false));
        Assert.Equal(PackageHold.Release, OffscreenPackages.Hold(reach, 8, 9, reached: false, forced: true));
        Assert.Equal(PackageHold.Release, OffscreenPackages.Hold(reach, 8, 9, reached: true, forced: false));
    }

    [Fact]
    public void Once_per_day_marks_last_one_day()
    {
        var marks = new DailyMarks();
        marks.Add("a", "first", 4);
        Assert.True(marks.Has("A", "FIRST", 4));
        Assert.False(marks.Has("a", "first", 5));

        marks.Add("a", "second", 5);
        Assert.Equal("a|second", Assert.Single(marks.All));
    }

    [Fact]
    public void Clock_jumps_say_whether_time_was_waited_or_travelled()
    {
        var clock = new GameClock();
        var skips = new List<GameClockSkip>();
        clock.Jumped += jump => skips.Add(jump.Skip);

        clock.PassHours(2);
        clock.Scrub(1);
        clock.Scrub(-1);
        clock.SetTimeOfDay(20);
        clock.Scrub(0.1);

        Assert.Equal(new[] { GameClockSkip.Waited, GameClockSkip.Travelled, GameClockSkip.None, GameClockSkip.None, GameClockSkip.Travelled }, skips);
    }

    [Fact]
    public void Records_round_trip_through_the_save_section()
    {
        var actor = Actor("a");
        (actor.X, actor.Worldspace, actor.Package, actor.Run) = (12.5f, "world", "package", true);
        actor.Keeping = new PackageKeeping(OffscreenPackages.MustComplete, 8, 30, 120, true, false);
        var marks = new DailyMarks();
        marks.Add("a", "once", 4);
        OffscreenTravel.SetRoute(actor, [new OffscreenStop(1, 2, 3, "B", null, true)], "package", goalRadius: 5);

        var state = OffscreenSave.Read(OffscreenSave.Sections([actor], marks));
        var read = Assert.Single(state.Actors);

        Assert.Equal(("a", 12.5f, "world", "package", true, 5f, 1.0),
            (read.RefKey, read.X, read.Worldspace, read.Package, read.Run, read.GoalRadius, read.UpdatedHours));
        Assert.Equal(actor.Route, read.Route);
        Assert.Equal(actor.Keeping, read.Keeping);
        Assert.Equal((4, "a|once"), (state.MarkDay, Assert.Single(state.Marks)));
        Assert.Empty(OffscreenSave.Sections([], new DailyMarks()));
        Assert.Throws<FormatException>(() => OffscreenSave.Read(new Dictionary<string, byte[]> { [OffscreenSave.SectionName] = "{}"u8.ToArray() }));
    }
}
