using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenCommonwealth.Core;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class RigBakeFlightGateTests
{
    [Fact]
    public void Single_start_tracks_pending_count_and_notifies_on_complete()
    {
        var gate = new RigBakeFlightGate();
        bool? gotOk = null;
        bool? gotBaked = null;

        Assert.True(gate.TryJoinOrStart("res://rigs/player_male.tscn", (ok, baked) => { gotOk = ok; gotBaked = baked; }));
        Assert.Equal(1, gate.PendingCount);
        Assert.True(gate.IsInFlight("res://rigs/player_male.tscn"));

        gate.CompleteAndNotify("res://rigs/player_male.tscn", ok: true, baked: true);

        Assert.Equal(0, gate.PendingCount);
        Assert.False(gate.IsInFlight("res://rigs/player_male.tscn"));
        Assert.True(gotOk);
        Assert.True(gotBaked);
    }

    [Fact]
    public void Duplicate_and_case_insensitive_keys_deduplicate_work_and_notify_all_waiters()
    {
        var gate = new RigBakeFlightGate();
        var results = new List<(bool Ok, bool Baked)>();

        Assert.True(gate.TryJoinOrStart("res://rigs/player_prewar_female.tscn", (ok, baked) => results.Add((ok, baked))));
        Assert.False(gate.TryJoinOrStart("res://rigs/player_prewar_female.tscn", (ok, baked) => results.Add((ok, baked))));
        Assert.False(gate.TryJoinOrStart("RES://RIGS/PLAYER_PREWAR_FEMALE.TSCN", (ok, baked) => results.Add((ok, baked))));
        Assert.Equal(1, gate.PendingCount);

        gate.CompleteAndNotify("res://rigs/player_prewar_female.tscn", ok: true, baked: true);

        Assert.Equal(0, gate.PendingCount);
        Assert.Equal(3, results.Count);
        Assert.All(results, r => Assert.Equal((true, true), r));
    }

    [Fact]
    public void Distinct_rig_paths_run_independently_without_blocking_each_other()
    {
        var gate = new RigBakeFlightGate();
        int maleCalls = 0;
        int femaleCalls = 0;

        Assert.True(gate.TryJoinOrStart("res://rigs/player_male.tscn", (_, _) => maleCalls++));
        Assert.True(gate.TryJoinOrStart("res://rigs/player_female.tscn", (_, _) => femaleCalls++));
        Assert.Equal(2, gate.PendingCount);

        gate.CompleteAndNotify("res://rigs/player_male.tscn", ok: true, baked: false);
        Assert.Equal(1, gate.PendingCount);
        Assert.Equal(1, maleCalls);
        Assert.Equal(0, femaleCalls);

        gate.CompleteAndNotify("res://rigs/player_female.tscn", ok: true, baked: true);
        Assert.Equal(0, gate.PendingCount);
        Assert.Equal(1, femaleCalls);
    }

    [Fact]
    public void Failed_flight_clears_state_so_subsequent_retry_starts_fresh_bake()
    {
        var gate = new RigBakeFlightGate();
        bool? firstOk = null;
        bool? secondOk = null;

        Assert.True(gate.TryJoinOrStart("res://rigs/player_male.tscn", (ok, _) => firstOk = ok));
        gate.CompleteAndNotify("res://rigs/player_male.tscn", ok: false, baked: false);

        Assert.False(firstOk);
        Assert.Equal(0, gate.PendingCount);
        Assert.True(gate.TryJoinOrStart("res://rigs/player_male.tscn", (ok, _) => secondOk = ok));
        gate.CompleteAndNotify("res://rigs/player_male.tscn", ok: true, baked: true);
        Assert.True(secondOk);
    }

    [Fact]
    public async Task Concurrent_callers_for_same_key_start_exactly_one_worker_and_all_receive_completion()
    {
        var gate = new RigBakeFlightGate();
        int winners = 0;
        int notified = 0;
        using var startSignal = new ManualResetEventSlim(false);
        var tasks = new Task[16];

        for (int i = 0; i < tasks.Length; i++)
        {
            tasks[i] = Task.Run(() =>
            {
                startSignal.Wait();
                if (gate.TryJoinOrStart("res://rigs/player_prewar_male.tscn", (ok, baked) =>
                {
                    if (ok && baked) Interlocked.Increment(ref notified);
                }))
                {
                    Interlocked.Increment(ref winners);
                }
            });
        }

        startSignal.Set();
        await Task.WhenAll(tasks);

        Assert.Equal(1, winners);
        Assert.Equal(1, gate.PendingCount);

        gate.CompleteAndNotify("res://rigs/player_prewar_male.tscn", ok: true, baked: true);

        Assert.Equal(16, notified);
        Assert.Equal(0, gate.PendingCount);
    }
}
