using OpenCommonwealth.Services.Audio;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class OutputModelTests
{
    private static readonly FadeCurve Falling = new(1f, 0.5f, 0.2f, 0f);
    private static readonly FadeCurve Rising = new(0f, 0.2f, 0.5f, 1f);

    [Theory]
    [InlineData(5f, 1f)]
    [InlineData(10f, 1f)]
    [InlineData(20f, 0.5f)]
    [InlineData(25f, 0.35f)]
    [InlineData(30f, 0.2f)]
    [InlineData(40f, 0f)]
    [InlineData(90f, 0f)]
    public void Fade_out_follows_the_four_curve_points(float meters, float gain) =>
        Assert.Equal(gain, new DistanceFade(0f, 0f, default, 10f, 40f, Falling).GainAt(meters), 3);

    [Theory]
    [InlineData(5f, 0f)]
    [InlineData(20f, 0.2f)]
    [InlineData(40f, 1f)]
    [InlineData(100f, 1f)]
    public void Fade_in_keeps_a_distant_layer_silent_up_close(float meters, float gain) =>
        Assert.Equal(gain, new DistanceFade(10f, 40f, Rising, 0f, 0f, default).GainAt(meters), 3);

    [Theory]
    [InlineData(5f)]
    [InlineData(20f)]
    [InlineData(40f)]
    public void Max_distance_gives_the_engine_the_wanted_gain(float meters)
    {
        var fade = new DistanceFade(0f, 0f, default, 10f, 40f, Falling);
        float max = fade.MaxDistanceFor(meters);
        float engine = max > 0f ? MathF.Max(0f, 1f - meters / max) : 1f;
        Assert.Equal(fade.GainAt(meters), engine, 3);
    }

    [Fact]
    public void A_silent_fade_in_stays_silent_right_next_to_the_listener() =>
        Assert.Equal(0.0005f, new DistanceFade(10f, 40f, Rising, 0f, 0f, default).MaxDistanceFor(0.0005f), 6);

    [Theory]
    [InlineData("0", false)]
    [InlineData("1", true)]
    [InlineData("0x41", true)]
    [InlineData("Attenuates With Distance|Applies Doppler", true)]
    [InlineData("Applies Doppler", false)]
    public void Attenuation_flag_reads_numbers_and_names(string flags, bool attenuates) =>
        Assert.Equal(attenuates, OutputModel.Attenuates(flags));

    [Fact]
    public void Missing_flags_are_unknown() => Assert.Null(OutputModel.Attenuates(null));
}
