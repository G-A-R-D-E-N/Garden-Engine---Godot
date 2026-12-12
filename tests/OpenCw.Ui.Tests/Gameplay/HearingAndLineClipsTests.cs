using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Audio;
using Xunit;

namespace OpenCw.Ui.Tests;

public class HearingAndLineClipsTests
{
    [Theory]
    [InlineData(2f, 7f, 7f, 2f)]
    [InlineData(30f, 214f, 214f, 30f)]
    [InlineData(0f, 21f, 21f, 10f)]
    [InlineData(null, null, 40f, 10f)]
    [InlineData(null, 0f, 40f, 10f)]
    public void A_sound_is_heard_as_far_as_its_output_model_says(float? full, float? max, float wantMax, float wantUnit)
    {
        Assert.Equal((wantMax, wantUnit), HearingDistance.Of(full, max, 40f));
    }

    [Fact]
    public void A_held_line_keeps_its_clip_and_can_replay_it()
    {
        var clips = new LineClips<object, string>();
        var line = new object();
        clips.Set(line, "first");
        clips.Set(line, "second");
        GC.Collect();

        Assert.True(clips.TryGetValue(line, out var clip));
        Assert.True(clips.TryGetValue(line, out _));
        Assert.Equal("second", clip);
        GC.KeepAlive(line);
    }

    [Fact]
    public void A_dropped_line_releases_its_clip()
    {
        var clips = new LineClips<object, byte[]>();
        var clip = AddAndDrop(clips);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(clip.IsAlive);
        GC.KeepAlive(clips);
    }

    [Fact]
    public void Clear_forgets_every_line()
    {
        var clips = new LineClips<object, string>();
        var line = new object();
        clips.Set(line, "clip");

        clips.Clear();

        Assert.False(clips.TryGetValue(line, out _));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference AddAndDrop(LineClips<object, byte[]> clips)
    {
        var clip = new byte[1024];
        clips.Set(new object(), clip);
        return new WeakReference(clip);
    }
}

public class PerceptionFootstepTrackerTests
{
    [Fact]
    public void Step_accumulates_stride_and_emits_at_threshold_with_computed_speed()
    {
        var tracker = new OpenCommonwealth.PerceptionFootstepTracker();
        Assert.False(tracker.Step(0f, 0f, 0.25, out _));
        Assert.False(tracker.Step(0.9f, 0f, 0.25, out _));
        Assert.Equal(0.9f, tracker.AccumulatedStride, 4);

        Assert.True(tracker.Step(1.8f, 0f, 0.25, out float speed));
        Assert.Equal(3.6f, speed, 3);
        Assert.Equal(0f, tracker.AccumulatedStride, 4);
    }

    [Fact]
    public void Step_resets_stride_on_teleport_and_ignores_invalid_inputs()
    {
        var tracker = new OpenCommonwealth.PerceptionFootstepTracker();
        Assert.False(tracker.Step(0f, 0f, 0.1, out _));
        Assert.False(tracker.Step(1.0f, 0f, 0.1, out _));
        Assert.Equal(1.0f, tracker.AccumulatedStride, 4);

        Assert.False(tracker.Step(10.0f, 0f, 0.1, out _));
        Assert.Equal(0f, tracker.AccumulatedStride, 4);

        Assert.False(tracker.Step(float.NaN, 0f, 0.1, out _));
        Assert.False(tracker.Step(11.0f, 0f, 0.0, out _));
        Assert.False(tracker.Step(12.0f, 0f, double.NaN, out _));
    }

    [Theory]
    [InlineData(0.5f, OpenCommonwealth.FootstepGait.Sneak, 2f)]
    [InlineData(1.5f, OpenCommonwealth.FootstepGait.Sneak, 2f)]
    [InlineData(3.0f, OpenCommonwealth.FootstepGait.Walk, 8f)]
    [InlineData(5.0f, OpenCommonwealth.FootstepGait.Run, 16f)]
    [InlineData(float.NaN, OpenCommonwealth.FootstepGait.Sneak, 2f)]
    public void ClassifyGait_and_SelectLoudness_map_speed_bands(float speed, OpenCommonwealth.FootstepGait expectedGait, float expectedLoudness)
    {
        Assert.Equal(expectedGait, OpenCommonwealth.PerceptionFootstepTracker.ClassifyGait(speed));
        Assert.Equal(expectedLoudness, OpenCommonwealth.PerceptionFootstepTracker.SelectLoudness(speed, 2f, 8f, 16f));
    }
}
