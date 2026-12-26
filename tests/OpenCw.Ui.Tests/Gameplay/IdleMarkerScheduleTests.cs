using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class IdleMarkerScheduleTests
{
    [Fact]
    public void SelectNext_handles_missing_marker_empty_idles_and_unplayable_fallback()
    {
        var schedule = new IdleMarkerSchedule();
        schedule.Configure(hasMarker: false, idleCount: 2, runInSequence: true, doOnce: false, idleTimer: 2f);
        var missing = schedule.SelectNext(_ => 0, _ => throw new InvalidOperationException(), _ => true);
        Assert.Null(missing.Idle);
        Assert.Equal("the anchor is not an idle marker", missing.Reason);
        Assert.False(schedule.Started);

        schedule.Configure(hasMarker: true, idleCount: 0, runInSequence: true, doOnce: false, idleTimer: 2f);
        var empty = schedule.SelectNext(_ => 0, _ => throw new InvalidOperationException(), _ => true);
        Assert.Null(empty.Idle);
        Assert.Equal("the idle marker lists no idles", empty.Reason);

        schedule.Configure(hasMarker: true, idleCount: -3, runInSequence: true, doOnce: false, idleTimer: 2f);
        Assert.Equal("the idle marker lists no idles", schedule.SelectNext(_ => 0, _ => "x", _ => true).Reason);

        var tried = new List<string>();
        schedule.Configure(hasMarker: true, idleCount: 2, runInSequence: true, doOnce: false, idleTimer: 2f);
        var none = schedule.SelectNext(_ => 0, i => $"idle_{i}", key => { tried.Add(key); return false; });
        Assert.Null(none.Idle);
        Assert.Equal("no idle of the marker could be played", none.Reason);
        Assert.Equal(new[] { "idle_0", "idle_1" }, tried);
        Assert.False(schedule.Started);
    }

    [Fact]
    public void SelectNext_supports_sequential_wraparound_and_clamped_random_picks()
    {
        var seq = new IdleMarkerSchedule();
        seq.Configure(hasMarker: true, idleCount: 3, runInSequence: true, doOnce: false, idleTimer: 3f);
        Assert.Equal("k0", seq.SelectNext(_ => 2, i => $"k{i}", _ => true).Idle);
        Assert.True(seq.Started);
        Assert.Equal("k2", seq.SelectNext(_ => 0, i => $"k{i}", key => key != "k1").Idle);
        Assert.Equal("k0", seq.SelectNext(_ => 0, i => $"k{i}", _ => true).Idle);

        var rnd = new IdleMarkerSchedule();
        rnd.Configure(hasMarker: true, idleCount: 3, runInSequence: false, doOnce: true, idleTimer: null);
        Assert.Equal("k0", rnd.SelectNext(_ => -5, i => $"k{i}", _ => true).Idle);
        Assert.Equal("k2", rnd.SelectNext(_ => 99, i => $"k{i}", _ => true).Idle);
    }

    [Fact]
    public void IsReplayDue_respects_playing_doOnce_invalid_timers_and_reset()
    {
        var schedule = new IdleMarkerSchedule();
        schedule.Configure(hasMarker: true, idleCount: 1, runInSequence: true, doOnce: false, idleTimer: 2.0f);
        Assert.Equal("k0", schedule.SelectNext(_ => 0, _ => "k0", _ => true).Idle);
        Assert.False(schedule.IsReplayDue(3.0f, playing: true));
        Assert.False(schedule.IsReplayDue(1.5f, playing: false));
        Assert.True(schedule.IsReplayDue(0.5f, playing: false));

        schedule.Reset();
        Assert.False(schedule.Started);
        Assert.False(schedule.IsReplayDue(5.0f, playing: false));
        Assert.Equal("the anchor is not an idle marker", schedule.SelectNext(_ => 0, _ => "k0", _ => true).Reason);

        schedule.Configure(hasMarker: true, idleCount: 1, runInSequence: true, doOnce: true, idleTimer: 1.0f);
        Assert.Equal("k0", schedule.SelectNext(_ => 0, _ => "k0", _ => true).Idle);
        Assert.False(schedule.IsReplayDue(5.0f, playing: false));

        foreach (float? badTimer in new float?[] { null, 0f, -1f, float.NaN })
        {
            schedule.Configure(hasMarker: true, idleCount: 1, runInSequence: true, doOnce: false, idleTimer: badTimer);
            Assert.Equal("k0", schedule.SelectNext(_ => 0, _ => "k0", _ => true).Idle);
            Assert.False(schedule.IsReplayDue(5.0f, playing: false));
        }
    }

    [Fact]
    public void A_refused_replay_is_tried_again_after_the_marker_timer()
    {
        var schedule = new IdleMarkerSchedule();
        schedule.Configure(hasMarker: true, idleCount: 1, runInSequence: true, doOnce: false, idleTimer: 2f);
        schedule.SelectNext(_ => 0, _ => "k0", _ => true);
        Assert.True(schedule.IsReplayDue(2f, playing: false));

        Assert.Null(schedule.SelectNext(_ => 0, _ => "k0", _ => false).Idle);

        Assert.False(schedule.IsReplayDue(1f, playing: false));
        Assert.True(schedule.IsReplayDue(1f, playing: false));
    }

    [Fact]
    public void Status_note_formatters_preserve_exact_package_messages()
    {
        Assert.Equal(
            "[Package] npc: stub, pkg has no furniture slot at its anchor and no Sit pose clip; standing at the anchor.",
            IdleMarkerSchedule.FormatMissingAnchorNote("npc", "pkg", "Sit"));
        Assert.Equal(
            "[Package] npc: pkg plays idle marker idle idle_0.",
            IdleMarkerSchedule.FormatPlayedNote("npc", "pkg", "idle_0"));
        Assert.Equal(
            "[Package] npc: stub, pkg idle marker has no playable idle (empty); using the Use pose clip.",
            IdleMarkerSchedule.FormatNoIdleNote("npc", "pkg", "empty", "Use", posed: true));
        Assert.Equal(
            "[Package] npc: stub, pkg idle marker has no playable idle (empty); standing at the anchor.",
            IdleMarkerSchedule.FormatNoIdleNote("npc", "pkg", "empty", "Use", posed: false));
    }
}
