using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class ThreadedPreloadDrainTests
{
    [Fact]
    public void Abandon_deduplicates_case_insensitively_and_ignores_blank_paths()
    {
        var queue = new ThreadedPreloadDrainQueue();
        Assert.False(queue.Abandon(""));
        Assert.False(queue.Abandon("   "));
        Assert.True(queue.Abandon("user://cells/cell_0_0.nav.scn"));
        Assert.False(queue.Abandon("USER://CELLS/CELL_0_0.NAV.SCN"));
        Assert.Equal(1, queue.Count);
        Assert.True(queue.Contains("user://cells/cell_0_0.nav.scn"));
    }

    [Fact]
    public void Reclaim_removes_matching_abandoned_path_for_live_reuse()
    {
        var queue = new ThreadedPreloadDrainQueue();
        queue.Abandon("user://rigs/npc_a.scn");
        queue.Abandon("user://rigs/npc_b.scn");

        Assert.True(queue.Reclaim("USER://RIGS/NPC_A.SCN"));
        Assert.False(queue.Reclaim("user://rigs/npc_a.scn"));
        Assert.Equal(1, queue.Count);
        Assert.False(queue.Contains("user://rigs/npc_a.scn"));
        Assert.True(queue.Contains("user://rigs/npc_b.scn"));
    }

    [Fact]
    public void Drain_disposes_loaded_drops_failed_and_retains_in_progress()
    {
        var queue = new ThreadedPreloadDrainQueue();
        queue.Abandon("user://loaded.scn");
        queue.Abandon("user://inprogress.scn");
        queue.Abandon("user://failed.scn");

        var statuses = new Dictionary<string, ThreadedLoadPollStatus>(StringComparer.OrdinalIgnoreCase)
        {
            ["user://loaded.scn"] = ThreadedLoadPollStatus.Loaded,
            ["user://inprogress.scn"] = ThreadedLoadPollStatus.InProgress,
            ["user://failed.scn"] = ThreadedLoadPollStatus.FailedOrInvalid,
        };
        var disposed = new List<string>();

        int drained = queue.Drain(path => statuses[path], disposed.Add);

        Assert.Equal(2, drained);
        Assert.Single(disposed);
        Assert.Equal("user://loaded.scn", disposed[0]);
        Assert.Equal(1, queue.Count);
        Assert.True(queue.Contains("user://inprogress.scn"));

        statuses["user://inprogress.scn"] = ThreadedLoadPollStatus.Loaded;
        int secondDrain = queue.Drain(path => statuses[path], disposed.Add);

        Assert.Equal(1, secondDrain);
        Assert.Equal(2, disposed.Count);
        Assert.Equal("user://inprogress.scn", disposed[1]);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void Clear_empties_pending_abandoned_paths()
    {
        var queue = new ThreadedPreloadDrainQueue();
        queue.Abandon("user://a.scn");
        queue.Abandon("user://b.scn");
        queue.Clear();
        Assert.Equal(0, queue.Count);
        Assert.False(queue.Contains("user://a.scn"));
    }
}

public sealed class SanctuaryPlacementRulesTests
{
    [Fact]
    public void AdvanceWait_IsTimedOut_and_ShouldProbeFloor_follow_loading_and_timeout_rules()
    {
        Assert.Equal(10.0, OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.AdvanceWait(10.0, 2.5, cellStillLoading: true), 5);
        Assert.Equal(12.5, OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.AdvanceWait(10.0, 2.5, cellStillLoading: false), 5);
        Assert.Equal(10.0, OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.AdvanceWait(10.0, -1.0, cellStillLoading: false), 5);

        Assert.False(OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.IsTimedOut(89.9));
        Assert.True(OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.IsTimedOut(90.0));
        Assert.False(OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.ShouldProbeFloor(false, false));
        Assert.True(OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.ShouldProbeFloor(true, false));
        Assert.True(OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.ShouldProbeFloor(false, true));
    }

    [Fact]
    public void NeedsFallRecovery_and_formatting_helpers_handle_boundaries()
    {
        Assert.False(OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.NeedsFallRecovery(true, false, false, -500.0, 0.0, 50f));
        Assert.False(OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.NeedsFallRecovery(false, true, false, -500.0, 0.0, 50f));
        Assert.True(OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.NeedsFallRecovery(false, false, true, 0.0, 0.0, 50f));
        Assert.True(OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.NeedsFallRecovery(false, false, false, -51.0, 0.0, 50f));
        Assert.False(OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.NeedsFallRecovery(false, false, false, -49.0, 0.0, 50f));

        Assert.Equal(
            "No floor found. Quit and restart the game to try again.",
            OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.FormatStartupFailure("No floor found."));
        Assert.Equal(
            "timed out (3 cells resident, 2 queued, 1 in flight, cell_0_0, 12s wall)",
            OpenCommonwealth.Services.Worldspace.SanctuaryPlacementRules.FormatPlacementFailure("timed out", 3, 2, 1, "cell_0_0", 12.4));
    }
}
