using OpenCommonwealth.Services.Audio;
using Xunit;

namespace OpenCw.Ui.Tests;

public class SoundOcclusionRulesTests
{
    [Fact]
    public void Open_path_keeps_the_voice_unchanged()
    {
        var mix = SoundOcclusionRules.Mix(0f, 5000f, -24f);
        Assert.Equal(5000f, mix.CutoffHz, 1);
        Assert.Equal(-24f, mix.FilterDb);
        Assert.Equal(0f, mix.VolumeOffsetDb);
    }

    [Fact]
    public void Blocked_path_muffles_and_drops_volume()
    {
        var mix = SoundOcclusionRules.Mix(1f, 5000f, -24f);
        Assert.Equal(SoundOcclusionRules.BlockedCutoffHz, mix.CutoffHz, 1);
        Assert.Equal(-24f + SoundOcclusionRules.BlockedFilterExtraDb, mix.FilterDb);
        Assert.Equal(SoundOcclusionRules.BlockedVolumeDb, mix.VolumeOffsetDb);
    }

    [Fact]
    public void Halfway_cutoff_sits_between_the_ends()
    {
        var mix = SoundOcclusionRules.Mix(0.5f, 5000f, -24f);
        Assert.InRange(mix.CutoffHz, SoundOcclusionRules.BlockedCutoffHz, 5000f);
        Assert.Equal(SoundOcclusionRules.BlockedVolumeDb / 2f, mix.VolumeOffsetDb);
    }

    [Fact]
    public void Cutoff_already_below_the_blocked_value_is_not_raised() =>
        Assert.Equal(300f, SoundOcclusionRules.Mix(1f, 300f, -24f).CutoffHz, 1);

    [Fact]
    public void Amount_outside_range_or_not_finite_is_clamped()
    {
        Assert.Equal(SoundOcclusionRules.Mix(1f, 5000f, -24f), SoundOcclusionRules.Mix(7f, 5000f, -24f));
        Assert.Equal(SoundOcclusionRules.Mix(0f, 5000f, -24f), SoundOcclusionRules.Mix(float.NaN, 5000f, -24f));
    }

    [Fact]
    public void Target_follows_the_ray_result()
    {
        Assert.Equal(1f, SoundOcclusionRules.Target(true));
        Assert.Equal(0f, SoundOcclusionRules.Target(false));
    }

    [Fact]
    public void Step_moves_at_the_fade_rate_and_stops_at_the_target()
    {
        float half = SoundOcclusionRules.Step(0f, 1f, SoundOcclusionRules.FadeSeconds / 2f);
        Assert.Equal(0.5f, half, 3);
        Assert.Equal(1f, SoundOcclusionRules.Step(half, 1f, 10f));
        Assert.Equal(0f, SoundOcclusionRules.Step(0.2f, 0f, 10f));
        Assert.Equal(0.5f, SoundOcclusionRules.Step(0.5f, 0.5f, 1f));
    }

    [Fact]
    public void Step_ignores_negative_time() =>
        Assert.Equal(0.4f, SoundOcclusionRules.Step(0.4f, 1f, -1f));

    [Fact]
    public void Probe_stops_short_of_the_source()
    {
        Assert.Equal(10f - SoundOcclusionRules.SourceClearance, SoundOcclusionRules.ProbeLength(10f, 40f), 3);
        Assert.Equal(0f, SoundOcclusionRules.ProbeLength(0.2f, 40f));
    }

    [Fact]
    public void Actor_voices_are_probed_above_their_feet() =>
        Assert.InRange(SoundOcclusionRules.ActorLiftMeters, 0.5f, 1.6f);

    [Fact]
    public void Probe_skips_sources_beyond_max_distance_but_not_unbounded_ones()
    {
        Assert.Equal(0f, SoundOcclusionRules.ProbeLength(50f, 40f));
        Assert.True(SoundOcclusionRules.ProbeLength(500f, 0f) > 0f);
        Assert.Equal(0f, SoundOcclusionRules.ProbeLength(float.NaN, 0f));
    }

    [Fact]
    public void Underwater_low_pass_runs_from_open_to_closed()
    {
        Assert.Equal(SoundOcclusionRules.UnderwaterOpenHz, SoundOcclusionRules.LowPassCutoff(0f, 600f), 1);
        Assert.Equal(600f, SoundOcclusionRules.LowPassCutoff(1f, 600f), 1);
        Assert.InRange(SoundOcclusionRules.LowPassCutoff(0.5f, 600f), 600f, SoundOcclusionRules.UnderwaterOpenHz);
    }
}

public class LoopRulesTests
{
    [Fact]
    public void Looping_descriptor_never_repeats() =>
        Assert.False(LoopRules.Repeats(true, 5f, 10f));

    [Fact]
    public void Non_looping_descriptor_with_a_window_repeats() =>
        Assert.True(LoopRules.Repeats(false, 5f, 10f));

    [Fact]
    public void Missing_or_empty_window_does_not_repeat()
    {
        Assert.False(LoopRules.Repeats(false, null, null));
        Assert.False(LoopRules.Repeats(false, 0f, 0f));
        Assert.False(LoopRules.Repeats(false, -3f, -1f));
        Assert.False(LoopRules.Repeats(false, float.NaN, float.PositiveInfinity));
    }

    [Fact]
    public void Delay_spans_the_window()
    {
        Assert.Equal(5f, LoopRules.RepeatDelay(5f, 15f, 0.0));
        Assert.Equal(15f, LoopRules.RepeatDelay(5f, 15f, 1.0));
        Assert.Equal(10f, LoopRules.RepeatDelay(5f, 15f, 0.5));
    }

    [Fact]
    public void Inverted_window_collapses_to_its_minimum() =>
        Assert.Equal(8f, LoopRules.RepeatDelay(8f, 2f, 0.9));

    [Fact]
    public void Negative_and_bad_values_are_clamped()
    {
        Assert.Equal(0f, LoopRules.RepeatDelay(-4f, -1f, 0.5));
        Assert.Equal(6f, LoopRules.RepeatDelay(6f, float.NaN, 0.5));
        Assert.Equal(10f, LoopRules.RepeatDelay(5f, 15f, double.NaN));
        Assert.Equal(15f, LoopRules.RepeatDelay(5f, 15f, 9.0));
    }

    [Fact]
    public void Admit_picks_the_nearest_in_range_up_to_the_free_slots()
    {
        var picked = LoopRules.Admit([("far", 70f), ("near", 5f), ("mid", 30f), ("out", 200f)], 2);
        Assert.Equal(new[] { "near", "mid" }, picked);
    }

    [Fact]
    public void Admit_with_no_free_slots_or_nothing_in_range_is_empty()
    {
        Assert.Empty(LoopRules.Admit([("a", 1f)], 0));
        Assert.Empty(LoopRules.Admit([("a", LoopRules.HearMeters + 1f), ("b", float.NaN)], 4));
    }

    [Fact]
    public void Admit_respects_per_candidate_authored_reach()
    {
        var picked = LoopRules.Admit(
        [
            ("defaultOut", LoopRules.HearMeters + 10f, 0f),
            ("wideIn", 120f, 150f),
            ("wideOut", 160f, 150f),
            ("infinite", 500f, float.PositiveInfinity),
            ("shortOut", 50f, 30f),
            ("shortIn", 20f, 30f),
        ], 4);
        Assert.Equal(new[] { "shortIn", "wideIn", "infinite" }, picked);
    }

    [Fact]
    public void Drop_has_hysteresis_over_the_hear_range()
    {
        Assert.False(LoopRules.ShouldDrop(LoopRules.HearMeters + 1f));
        Assert.True(LoopRules.ShouldDrop(LoopRules.DropMeters + 1f));
        Assert.True(LoopRules.ShouldDrop(float.NaN));
    }
}

public sealed class SoundMarkerEmitterRulesTests
{
    [Fact]
    public void Sound_markers_are_bound_before_other_references_in_their_given_order() =>
        Assert.Equal(["marker a", "marker b", "object a", "object b"], SoundMarkerEmitterRules.MarkersFirst(
            ["object a", "marker a", "object b", "marker b"], name => name.StartsWith("marker", System.StringComparison.Ordinal)));

    [Fact]
    public void One_shot_leaf_of_a_looping_marker_does_not_loop_its_stream()
    {
        Assert.True(SoundMarkerEmitterRules.StreamLoops(SoundMarkerMode.Loop, shotLooping: true, anyLooping: true));
        Assert.False(SoundMarkerEmitterRules.StreamLoops(SoundMarkerMode.Loop, shotLooping: false, anyLooping: true));
        Assert.True(SoundMarkerEmitterRules.StreamLoops(SoundMarkerMode.Loop, shotLooping: false, anyLooping: false));
        Assert.False(SoundMarkerEmitterRules.StreamLoops(SoundMarkerMode.Repeat, shotLooping: true, anyLooping: true));
    }

    [Fact]
    public void BuildVoiceConfigResolvesRangeDefaultsPolyphonyAndGapTimer()
    {
        var defaults = SoundMarkerEmitterRules.BuildVoiceConfig(null, null, SoundMarkerMode.Once, stackable: false, hasGate: false);
        Assert.Equal(SoundMarkerEmitterRules.DefaultMaxDistance, defaults.MaxDistance);
        Assert.Equal(SoundMarkerEmitterRules.DefaultUnitSize, defaults.UnitSize);
        Assert.Equal(1, defaults.MaxPolyphony);
        Assert.False(defaults.NeedsGapTimer);

        var unranged = SoundMarkerEmitterRules.BuildVoiceConfig(0f, 0f, SoundMarkerMode.Once, stackable: false, hasGate: false);
        Assert.Equal(SoundMarkerEmitterRules.DefaultMaxDistance, unranged.MaxDistance);

        var nonPositiveUnit = SoundMarkerEmitterRules.BuildVoiceConfig(32f, -5f, SoundMarkerMode.Repeat, stackable: true, hasGate: false);
        Assert.Equal(32f, nonPositiveUnit.MaxDistance);
        Assert.Equal(SoundMarkerEmitterRules.DefaultUnitSize, nonPositiveUnit.UnitSize);
        Assert.Equal(SoundMarkerEmitterRules.StackablePolyphony, nonPositiveUnit.MaxPolyphony);
        Assert.True(nonPositiveUnit.NeedsGapTimer);

        var gated = SoundMarkerEmitterRules.BuildVoiceConfig(24f, 18f, SoundMarkerMode.Loop, stackable: false, hasGate: true);
        Assert.Equal(24f, gated.MaxDistance);
        Assert.Equal(18f, gated.UnitSize);
        Assert.True(gated.NeedsGapTimer);
    }

    [Fact]
    public void UnpauseAndGateRetryGuardsMatchEmitterSemantics()
    {
        Assert.True(SoundMarkerEmitterRules.ShouldStartOnUnpause(started: false, SoundMarkerMode.Loop, canProcess: true));
        Assert.False(SoundMarkerEmitterRules.ShouldStartOnUnpause(started: true, SoundMarkerMode.Loop, canProcess: true));
        Assert.False(SoundMarkerEmitterRules.ShouldStartOnUnpause(started: false, SoundMarkerMode.Repeat, canProcess: true));
        Assert.False(SoundMarkerEmitterRules.ShouldStartOnUnpause(started: false, SoundMarkerMode.Once, canProcess: false));

        Assert.Equal(4.5, SoundMarkerEmitterRules.ResolveGateRetryDelay(SoundMarkerMode.Repeat, 4.5));
        Assert.Equal(SoundMarkerEmitterRules.GateRetrySeconds, SoundMarkerEmitterRules.ResolveGateRetryDelay(SoundMarkerMode.Loop, 4.5));
    }

    [Fact]
    public void MixUpdateAndVolumeScalingHandleZeroNaNPlayingAndLoopRestart()
    {
        Assert.Equal(SoundMarkerMixAction.Stop, SoundMarkerEmitterRules.EvaluateMixUpdate(0.0, true, SoundMarkerMode.Loop, true));
        Assert.Equal(SoundMarkerMixAction.Stop, SoundMarkerEmitterRules.EvaluateMixUpdate(double.NaN, true, SoundMarkerMode.Loop, true));
        Assert.Equal(SoundMarkerMixAction.UpdateVolume, SoundMarkerEmitterRules.EvaluateMixUpdate(0.5, true, SoundMarkerMode.Once, false));
        Assert.Equal(SoundMarkerMixAction.RestartLoop, SoundMarkerEmitterRules.EvaluateMixUpdate(0.5, false, SoundMarkerMode.Loop, true));
        Assert.Equal(SoundMarkerMixAction.None, SoundMarkerEmitterRules.EvaluateMixUpdate(0.5, false, SoundMarkerMode.Loop, false));
        Assert.Equal(SoundMarkerMixAction.None, SoundMarkerEmitterRules.EvaluateMixUpdate(0.5, false, SoundMarkerMode.Once, true));

        Assert.Equal(-6f, SoundMarkerEmitterRules.ComputeScaledVolumeDb(-6f, 1.0, 1.0, -80f), 4);
        Assert.Equal(-26f, SoundMarkerEmitterRules.ComputeScaledVolumeDb(-6f, 0.1, 1.0, -80f), 3);
        Assert.Equal(-80f, SoundMarkerEmitterRules.ComputeScaledVolumeDb(-70f, 0.001, 1.0, -80f), 4);
    }
}
