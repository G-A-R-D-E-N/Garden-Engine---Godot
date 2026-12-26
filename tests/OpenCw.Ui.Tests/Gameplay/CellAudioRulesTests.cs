using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class CombatMusicRulesTests
{
    static void Near(double expected, double actual, int digits = 3) => Assert.True(Math.Abs(expected - actual) < Math.Pow(10, -digits), $"expected {expected} got {actual}");

    static CombatMusicRules Rules(float combatFade = 2f, float exploreFade = 4f, float calm = 3f) => new(combatFade, exploreFade, calm);

    [Fact]
    public void Starts_in_explore_with_combat_silent()
    {
        var rules = Rules();
        Assert.Equal(1f, rules.ExploreGain);
        Assert.Equal(0f, rules.CombatGain);
        Assert.False(rules.Fighting);
        Assert.False(rules.CombatLive);
    }

    [Fact]
    public void Threat_raises_combat_started_once()
    {
        var rules = Rules();
        Assert.Equal(CombatMusicEvents.CombatStarted, rules.Step(0.1f, true));
        Assert.Equal(CombatMusicEvents.None, rules.Step(0.1f, true));
        Assert.True(rules.CombatLive);
    }

    [Fact]
    public void Crossfade_uses_each_types_own_fade_length()
    {
        var rules = Rules(combatFade: 2f, exploreFade: 4f);
        rules.Step(1f, true);
        Near(0.5f, rules.CombatGain);
        Near(0.75f, rules.ExploreGain);
        rules.Step(1f, true);
        Near(1f, rules.CombatGain);
        Near(0.5f, rules.ExploreGain);
    }

    [Fact]
    public void Gains_clamp_at_the_targets()
    {
        var rules = Rules();
        rules.Step(100f, true);
        Assert.Equal(1f, rules.CombatGain);
        Assert.Equal(0f, rules.ExploreGain);
    }

    [Fact]
    public void Combat_holds_through_the_calm_delay()
    {
        var rules = Rules(calm: 3f);
        rules.Step(10f, true);
        rules.Step(2.9f, false);
        Assert.True(rules.Fighting);
        Assert.Equal(1f, rules.CombatGain);
        rules.Step(0.2f, false);
        Assert.False(rules.Fighting);
    }

    [Fact]
    public void Threat_during_the_calm_delay_restarts_the_count()
    {
        var rules = Rules(calm: 3f);
        rules.Step(10f, true);
        rules.Step(2.5f, false);
        rules.Step(0.1f, true);
        rules.Step(2.5f, false);
        Assert.True(rules.Fighting);
    }

    [Fact]
    public void Release_fires_only_after_the_combat_fade_out_finishes()
    {
        var rules = Rules(combatFade: 2f, exploreFade: 2f, calm: 1f);
        rules.Step(10f, true);
        Assert.Equal(CombatMusicEvents.None, rules.Step(1f, false));
        Assert.Equal(CombatMusicEvents.CombatReleased, rules.Step(1f, false));
        Assert.False(rules.CombatLive);
        Near(1f, rules.ExploreGain);
        Assert.Equal(CombatMusicEvents.None, rules.Step(1f, false));
    }

    [Fact]
    public void Threat_while_fading_out_keeps_the_live_track_without_a_second_start()
    {
        var rules = Rules(combatFade: 2f, exploreFade: 2f, calm: 0f);
        rules.Step(10f, true);
        rules.Step(1f, false);
        Assert.True(rules.CombatLive);
        Assert.Equal(CombatMusicEvents.None, rules.Step(0.5f, true));
        Assert.True(rules.CombatLive);
        Assert.True(rules.Fighting);
    }

    [Fact]
    public void Zero_fade_switches_at_once()
    {
        var rules = Rules(combatFade: 0f, exploreFade: 0f, calm: 0f);
        Assert.Equal(CombatMusicEvents.CombatStarted, rules.Step(0f, true));
        Assert.Equal(1f, rules.CombatGain);
        Assert.Equal(0f, rules.ExploreGain);
        Assert.Equal(CombatMusicEvents.CombatReleased, rules.Step(0f, false));
        Assert.Equal(1f, rules.ExploreGain);
    }

    [Fact]
    public void Negative_delta_is_ignored()
    {
        var rules = Rules();
        rules.Step(-5f, true);
        Assert.Equal(0f, rules.CombatGain);
        Assert.Equal(1f, rules.ExploreGain);
    }

    [Fact]
    public void Explore_fade_can_follow_a_cell_change_mid_combat()
    {
        var rules = Rules(combatFade: 2f, exploreFade: 4f, calm: 0f);
        rules.Step(10f, true);
        rules.ExploreFadeSeconds = 1f;
        rules.Step(0.5f, false);
        Near(0.5f, rules.ExploreGain);
    }

    [Fact]
    public void Volume_maps_unit_gain_to_base_and_silence_to_the_floor()
    {
        Near(-8f, CombatMusicRules.VolumeDb(-8f, 1f));
        Assert.Equal(CombatMusicRules.SilentDb, CombatMusicRules.VolumeDb(-8f, 0f));
        Near(-14.02f, CombatMusicRules.VolumeDb(-8f, 0.5f));
        Near(-8f, CombatMusicRules.VolumeDb(-8f, 4f));
    }
}

public class SurfaceGridTests
{
    static void Near(double expected, double actual, int digits = 6) => Assert.True(Math.Abs(expected - actual) < Math.Pow(10, -digits), $"expected {expected} got {actual}");

    [Fact]
    public void Locate_splits_world_units_into_cell_and_vertex()
    {
        var spot = SurfaceGrid.Locate(4096 + 256, 128);
        Assert.Equal((1, 0), (spot.GridX, spot.GridY));
        Near(2.0, spot.Col);
        Near(1.0, spot.Row);
    }

    [Fact]
    public void Locate_floors_negative_coordinates_into_the_cell_below()
    {
        var spot = SurfaceGrid.Locate(-64, -4096);
        Assert.Equal((-1, -1), (spot.GridX, spot.GridY));
        Near(31.5, spot.Col);
        Near(0.0, spot.Row);
    }

    [Fact]
    public void Nearest_clamps_to_the_grid_edge()
    {
        Assert.Equal(SurfaceGrid.Vertices * SurfaceGrid.Vertices - 1, SurfaceGrid.Nearest(new SurfaceGrid.Spot(0, 0, 32.4, 32.4)));
        Assert.Equal(2 * SurfaceGrid.Vertices + 3, SurfaceGrid.Nearest(new SurfaceGrid.Spot(0, 0, 2.6, 2.4)));
    }

    [Fact]
    public void Height_interpolates_between_the_four_corners()
    {
        var heights = new float[SurfaceGrid.Vertices * SurfaceGrid.Vertices];
        heights[0] = 0f;
        heights[1] = 100f;
        heights[SurfaceGrid.Vertices] = 200f;
        heights[SurfaceGrid.Vertices + 1] = 300f;
        Near(150.0, SurfaceGrid.HeightAt(heights, new SurfaceGrid.Spot(0, 0, 0.5, 0.5)));
        Near(300.0, SurfaceGrid.HeightAt(heights, new SurfaceGrid.Spot(0, 0, 1, 1)));
    }

    [Fact]
    public void Height_at_the_far_edge_does_not_read_out_of_range()
    {
        var heights = Enumerable.Repeat(5f, SurfaceGrid.Vertices * SurfaceGrid.Vertices).ToArray();
        Near(5.0, SurfaceGrid.HeightAt(heights, new SurfaceGrid.Spot(0, 0, 32, 32)));
        Near(5.0, SurfaceGrid.HeightAt(heights, new SurfaceGrid.Spot(0, 0, 40, -3)));
    }

    [Fact]
    public void Ground_gate_accepts_near_and_rejects_far_points()
    {
        Assert.True(SurfaceGrid.OnGround(100, 90, 20));
        Assert.False(SurfaceGrid.OnGround(100, 60, 20));
        Assert.False(SurfaceGrid.OnGround(10, 60, 20));
    }
}

public class FootstepRulesTests
{
    [Fact]
    public void Jump_cues_play_only_on_jump_and_landing()
    {
        Assert.True(FootstepRules.TagFits(FootstepCategory.Jumping, "JumpUp"));
        Assert.False(FootstepRules.TagFits(FootstepCategory.Jumping, "FootLeft"));
        Assert.True(FootstepRules.TagFits(FootstepCategory.Landing, "jumpdown"));
        Assert.False(FootstepRules.TagFits(FootstepCategory.Walking, "JumpUp"));
        Assert.False(FootstepRules.TagFits(FootstepCategory.Running, "JumpDown"));
        Assert.True(FootstepRules.TagFits(FootstepCategory.Walking, null));
        Assert.True(FootstepRules.MayUseAnyTag(FootstepCategory.Landing));
        Assert.False(FootstepRules.MayUseAnyTag(FootstepCategory.Walking));
    }

    [Fact]
    public void A_step_tag_listed_only_for_another_gait_is_still_found()
    {
        Assert.Equal(FootstepCategory.Sneaking, FootstepRules.ListedCategory(FootstepCategory.Sneaking, _ => true));
        Assert.Equal(FootstepCategory.Walking, FootstepRules.ListedCategory(FootstepCategory.Running, listed => listed == FootstepCategory.Walking));
        Assert.Equal(FootstepCategory.Sprinting, FootstepRules.ListedCategory(FootstepCategory.Walking, listed => listed == FootstepCategory.Sprinting));
        Assert.Null(FootstepRules.ListedCategory(FootstepCategory.Running, _ => false));
    }

    [Fact]
    public void Category_prefers_sneak_then_sprint_then_walk_then_run()
    {
        Assert.Equal(FootstepCategory.Sneaking, FootstepRules.CategoryOf(true, true, true));
        Assert.Equal(FootstepCategory.Sprinting, FootstepRules.CategoryOf(false, true, true));
        Assert.Equal(FootstepCategory.Walking, FootstepRules.CategoryOf(false, false, true));
        Assert.Equal(FootstepCategory.Running, FootstepRules.CategoryOf(false, false, false));
    }

    [Fact]
    public void Interval_keeps_the_existing_player_cadence()
    {
        Assert.Equal(0.32, FootstepRules.IntervalSeconds(FootstepCategory.Sprinting));
        Assert.Equal(0.7, FootstepRules.IntervalSeconds(FootstepCategory.Sneaking));
        Assert.Equal(0.48, FootstepRules.IntervalSeconds(FootstepCategory.Walking));
        Assert.Equal(0.48, FootstepRules.IntervalSeconds(FootstepCategory.Running));
    }

    static int? Step(IReadOnlyList<(int? Material, int? Impact)> pairs, int? material, Dictionary<int, int>? parents = null) =>
        FootstepRules.PickStepImpact(pairs, material, m => (parents ?? new()).TryGetValue(m, out var p) ? p : null);

    [Fact]
    public void Known_material_picks_its_entry() =>
        Assert.Equal(20, Step([(1, 10), (2, 20)], 2));

    [Fact]
    public void Material_walks_the_parent_chain() =>
        Assert.Equal(10, Step([(1, 10), (2, 20)], 5, new() { [5] = 1 }));

    [Fact]
    public void Unmatched_material_falls_back_to_the_first_entry() =>
        Assert.Equal(10, Step([(1, 10), (2, 20)], 9));

    [Fact]
    public void Unknown_material_uses_the_first_entry() =>
        Assert.Equal(10, Step([(1, 10), (2, 20)], null));

    [Fact]
    public void Empty_set_picks_nothing() =>
        Assert.Null(Step([], 2));
}

public class SoundSnapshotStackTests
{
    [Fact]
    public void TrySelectWinner_picks_highest_priority_with_newest_winning_ties()
    {
        var stack = new SoundSnapshotStack();
        stack.SyncSession(1);
        stack.SetActive("first", true);
        stack.SetActive("second", true);
        stack.SetActive("high", true);

        var priorities = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["first"] = 10.0,
            ["second"] = 10.0,
            ["high"] = 25.0,
        };

        Assert.True(stack.TrySelectWinner(
            k => priorities.ContainsKey(k) ? (true, k) : (false, ""),
            k => priorities[k],
            out string winner));
        Assert.Equal("high", winner);

        stack.SetActive("high", true);
        stack.SetActive("HIGH", false);
        Assert.Equal(3, stack.Active.Count);
        stack.SetActive("HIGH", false);
        Assert.True(stack.TrySelectWinner(
            k => priorities.ContainsKey(k) ? (true, k) : (false, ""),
            k => priorities[k],
            out string tiedWinner));
        Assert.Equal("second", tiedWinner);
    }

    [Fact]
    public void A_restored_list_survives_the_first_session_sync_and_not_the_next_session()
    {
        var stack = new SoundSnapshotStack();
        stack.Restore(["snapA", "snapA"]);
        stack.SyncSession(1);
        Assert.Equal(2, stack.Active.Count);
        Assert.Equal(1, stack.Restores);

        stack.SyncSession(2);
        Assert.Empty(stack.Active);
    }

    [Fact]
    public void Transition_moves_linearly_from_the_current_value_and_releases_unlisted_categories()
    {
        var mix = new Dictionary<string, double>();
        void Set(string category, double value) => mix[category] = value;
        var transition = new SnapshotTransition();

        transition.Start(new Dictionary<string, double> { ["fx"] = 0.0 }, 2);
        transition.Step(1, Set);
        Assert.Equal(0.5, mix["fx"], 6);

        transition.Start(new Dictionary<string, double> { ["voice"] = 0.5 }, 2);
        transition.Step(1, Set);
        Assert.Equal(0.75, mix["fx"], 6);
        Assert.Equal(0.75, mix["voice"], 6);

        transition.Step(5, Set);
        Assert.Equal(1.0, mix["fx"]);
        Assert.Equal(0.5, mix["voice"]);
        Assert.False(transition.Active);
    }

    [Fact]
    public void Transition_reset_stops_the_transition_and_increments_the_version()
    {
        var transition = new SnapshotTransition();
        transition.Start(new Dictionary<string, double> { ["fx"] = 0.0 }, 2);
        int before = transition.Version;

        transition.Reset();

        Assert.False(transition.Active);
        Assert.Equal(before + 1, transition.Version);
    }
}

public sealed class AmbientSoundRulesTests
{
    [Fact]
    public void Region_sound_follows_weather_flags_chance_and_fade()
    {
        Assert.True(AmbientSoundRules.WeatherAllows(0, 4));
        Assert.True(AmbientSoundRules.WeatherAllows(4, null));
        Assert.True(AmbientSoundRules.WeatherAllows(5, 4));
        Assert.False(AmbientSoundRules.WeatherAllows(1, 4));
        Assert.True(AmbientSoundRules.Rolls(1f, 0.999));
        Assert.False(AmbientSoundRules.Rolls(0f, 0));
        Assert.Equal(0.5f, AmbientSoundRules.Fade(0f, true, 1f, 2f));
        Assert.Equal(0f, AmbientSoundRules.Fade(0.25f, false, 1f, 2f));
        var gated = new SoundShotFacts("child", ["a.wav"], Gate: "child");
        Assert.True(AmbientSoundRules.HasGate(new SoundShotFacts("parent", [], Children: [gated])));
        Assert.False(AmbientSoundRules.HasGate(new SoundShotFacts("plain", ["a.wav"])));
    }

    [Fact]
    public void Loop_change_reopens_only_when_the_requirement_differs()
    {
        var facts = new SoundShotFacts("000001:Test.esm", ["a.xwm"]);
        AmbientSound[] regional = [new(facts)];
        AmbientSound[] acoustic = [new(facts, Loop: true)];
        Assert.True(AmbientSoundRules.LoopChanged(true, false, regional));
        Assert.True(AmbientSoundRules.LoopChanged(false, false, acoustic));
        Assert.False(AmbientSoundRules.LoopChanged(true, true, regional));
        Assert.False(AmbientSoundRules.LoopChanged(true, false, acoustic));
    }

    [Fact]
    public void Pick_TriesEveryRuleThatSharesADescriptor()
    {
        var facts = new SoundShotFacts("000001:Test.esm", ["a.xwm"]);
        AmbientSound[] rules = [new(facts, 1u), new(facts, 4u, 0f), new(facts, 4u)];
        Assert.Same(rules[2], AmbientSoundRules.Pick(rules, 4u, new Random(1)));
        Assert.Null(AmbientSoundRules.Pick(rules, 2u, new Random(1)));
    }
}
}
