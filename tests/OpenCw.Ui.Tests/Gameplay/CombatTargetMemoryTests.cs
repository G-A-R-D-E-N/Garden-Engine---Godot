using System.Numerics;
using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class CombatTargetMemoryTests
{
    private static readonly CombatMemoryRules Rules = new()
    {
        KnownSeconds = 2f,
        KnownDistance = 5f,
        LostSeconds = 4f,
        RemoveSeconds = 30f,
        FleeingRemoveSeconds = 10f,
        CheckDistance = 1f,
        StateExpireSeconds = 6f,
    };

    private static readonly Vector3 Observer = new(0f, 0f, 0f);

    private static CombatTargetMemory Seen(Vector3 at)
    {
        var memory = new CombatTargetMemory(Rules, at, 0);
        memory.Update(Observer, at, sees: true, 0);
        return memory;
    }

    [Fact]
    public void JoinedMembersShareOneRecordAndItIsLostOnlyWhenNobodySees()
    {
        var groups = new CombatGroups();
        groups.Track("a", "player", Rules, new Vector3(10f, 0f, 0f));
        groups.Join("b", "a");
        groups.Track("b", "player", Rules, Vector3.Zero);
        groups.Update("a", "player", Observer, new Vector3(12f, 0f, 0f), sees: true);
        groups.Update("b", "player", Observer, new Vector3(30f, 0f, 0f), sees: false);

        var shared = groups.Find("b", "player")!;
        Assert.Same(groups.Find("a", "player"), shared);
        Assert.False(shared.Lost);
        Assert.Equal(new Vector3(12f, 0f, 0f), shared.LastKnownPosition);

        groups.Leave("a");
        groups.Update("b", "player", Observer, new Vector3(14f, 0f, 0f), sees: false);
        Assert.True(shared.Lost);
        Assert.Null(groups.Find("a", "player"));
    }

    [Fact]
    public void FleeingShortensRemovalOnlyWhenTheWholeGroupFlees()
    {
        var groups = new CombatGroups();
        groups.Track("a", "player", Rules, new Vector3(10f, 0f, 0f));
        groups.Join("b", "a");
        groups.Update("a", "player", Observer, new Vector3(10f, 0f, 0f), sees: true);
        groups.Update("a", "player", Observer, new Vector3(100f, 0f, 0f), sees: false);
        groups.Advance(1, 11);

        Assert.Equal(CombatMemoryState.Lost, groups.State("a", "player", fleeing: true));
        Assert.Equal(CombatMemoryState.Dropped, groups.State("b", "player", fleeing: true));
    }

    [Fact]
    public void A_sighting_revives_a_dropped_record_even_when_it_is_not_the_current_fight()
    {
        var groups = new CombatGroups();
        groups.Track("a", "dog", Rules, new Vector3(10f, 0f, 0f));
        groups.Advance(1, 10);
        groups.Update("a", "dog", Observer, new Vector3(30f, 0f, 0f), sees: false);
        groups.Advance(2, 100);
        Assert.Equal(CombatMemoryState.Dropped, groups.State("a", "dog", fleeing: false));

        groups.Sighted("a", "dog", new Vector3(20f, 0f, 0f), fighting: false);

        Assert.Equal(CombatMemoryState.Tracked, groups.State("a", "dog", fleeing: false));
        Assert.Equal(new Vector3(20f, 0f, 0f), groups.Find("a", "dog")!.LastKnownPosition);
    }

    [Fact]
    public void A_target_that_slips_out_of_sight_is_still_tracked_live_for_the_known_time()
    {
        var memory = Seen(new Vector3(10f, 0f, 0f));

        memory.Update(Observer, new Vector3(12f, 0f, 0f), sees: false, 1);
        Assert.Equal(new Vector3(12f, 0f, 0f), memory.LastKnownPosition);
        Assert.Equal(CombatMemoryState.Tracked, memory.State(1, fleeing: false));

        memory.Update(Observer, new Vector3(14f, 0f, 0f), sees: false, 3);
        Assert.Equal(new Vector3(12f, 0f, 0f), memory.LastKnownPosition);
        Assert.Equal(CombatMemoryState.Lost, memory.State(3, fleeing: false));
    }

    [Fact]
    public void A_target_that_gets_far_from_where_it_was_detected_is_not_tracked()
    {
        var memory = Seen(new Vector3(10f, 0f, 0f));

        memory.Update(Observer, new Vector3(20f, 0f, 0f), sees: false, 1);

        Assert.False(memory.Known);
        Assert.Equal(new Vector3(20f, 0f, 0f), memory.LastKnownPosition);
        Assert.Equal(CombatMemoryState.Lost, memory.State(1, fleeing: false));
    }

    [Fact]
    public void A_lost_target_is_dropped_after_the_remove_time_and_a_noise_restarts_it()
    {
        var memory = Seen(new Vector3(10f, 0f, 0f));
        memory.Update(Observer, new Vector3(30f, 0f, 0f), sees: false, 1);

        Assert.Equal(CombatMemoryState.Lost, memory.State(31, fleeing: false));
        Assert.Equal(CombatMemoryState.Dropped, memory.State(32, fleeing: false));

        memory.Report(new Vector3(25f, 0f, 0f), 20);

        Assert.Equal(CombatMemoryState.Lost, memory.State(50, fleeing: false));
        Assert.Equal(CombatMemoryState.Dropped, memory.State(31, fleeing: true));
    }

    [Fact]
    public void A_target_never_seen_is_lost_after_the_lost_time()
    {
        var memory = new CombatTargetMemory(Rules, new Vector3(10f, 0f, 0f), 0);

        memory.Update(Observer, new Vector3(10f, 0f, 0f), sees: false, 4);
        Assert.Equal(CombatMemoryState.Tracked, memory.State(4, fleeing: false));

        memory.Update(Observer, new Vector3(10f, 0f, 0f), sees: false, 5);
        Assert.Equal(CombatMemoryState.Lost, memory.State(5, fleeing: false));
    }

    [Fact]
    public void The_brain_searches_a_lost_target_and_gives_up_only_when_it_is_dropped()
    {
        var brain = new NpcCombatBrain(CombatTunables.Default);
        int lost = 0;
        brain.TargetLost += () => lost++;
        CombatSense Unseen(CombatMemoryState memory) => new("player", true, false, false, 10f, 1f, Memory: memory);
        brain.Engage("player");

        Assert.Equal(CombatPhase.Pursue, brain.Step(60f, Unseen(CombatMemoryState.Tracked), null).Phase);
        Assert.Equal(CombatPhase.Search, brain.Step(1f, Unseen(CombatMemoryState.Lost), null).Phase);
        Assert.Equal(CombatPhase.Search, brain.Step(60f, Unseen(CombatMemoryState.Lost), null).Phase);
        Assert.Equal(CombatPhase.Idle, brain.Step(1f, Unseen(CombatMemoryState.Dropped), null).Phase);
        Assert.Equal(1, lost);
    }

    [Fact]
    public void The_rules_come_from_game_settings_with_distances_in_metres()
    {
        var reader = new FakeRecordReader();
        string[] names =
        [
            "fCombatDetectionKnownTimeLimit", "fCombatDetectionKnownDistanceLimit", "fCombatDetectionLostTimeLimit",
            "fCombatDetectionLostRemoveTime", "fCombatDetectionFleeingLostRemoveTime",
            "fCombatDetectionLostCheckKnownDistance", "fDetectionStateExpireTime",
        ];
        foreach (var name in names) reader.EngineDefaults[name] = 699.9125;

        var rules = CombatMemoryRuleRecords.Read(reader, out var missing);

        Assert.Empty(missing);
        Assert.Equal(699.9125f, rules!.KnownSeconds, 3);
        Assert.Equal(10f, rules.KnownDistance, 3);
        Assert.Equal(10f, rules.CheckDistance, 3);

        reader.EngineDefaults.Remove("fCombatDetectionLostRemoveTime");

        Assert.Null(CombatMemoryRuleRecords.Read(reader, out missing));
        Assert.Equal("fCombatDetectionLostRemoveTime", Assert.Single(missing));
    }
}
