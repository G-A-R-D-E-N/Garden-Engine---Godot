using System;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

namespace OpenCw.Ui.Tests.Devices;

public sealed class PipBoyCrtAndRadioWaveTests
{
    [Fact]
    public void RadioWave_sample_is_flat_when_idle_or_muted_and_oscillates_when_active()
    {
        var buf = new double[PipboyRadioWave.SampleCount];
        PipboyRadioWave.Sample(1.25, active: false, muted: false, buf);
        Assert.All(buf, v => Assert.Equal(0.0, v));

        PipboyRadioWave.Sample(1.25, active: true, muted: true, buf);
        Assert.All(buf, v => Assert.Equal(0.0, v));

        PipboyRadioWave.Sample(1.25, active: true, muted: false, buf);
        Assert.All(buf, v => Assert.InRange(v, -1.0, 1.0));
        Assert.Contains(buf, v => Math.Abs(v) > 0.1);

        var later = new double[PipboyRadioWave.SampleCount];
        PipboyRadioWave.Sample(2.5, active: true, muted: false, later);
        Assert.NotEqual(buf, later);
    }

    [Fact]
    public void RadioWave_apply_drives_wave_visibility_for_playing_muted_and_idle()
    {
        var model = new RadioModel([new RadioStation("dcr", "Diamond City Radio", "Music")]);
        var idle = new SwfBindings();
        PipboyRadioWave.Apply(idle, model);
        Assert.Contains(PipboyRadioWave.WaveNode, idle.Hide);
        Assert.Contains(PipboyRadioWave.DeadNode, idle.Show);

        model.Play("dcr");
        var live = new SwfBindings();
        PipboyRadioWave.Apply(live, model);
        Assert.Contains(PipboyRadioWave.WaveNode, live.Show);
        Assert.Contains(PipboyRadioWave.DeadNode, live.Hide);
        Assert.InRange(PipboyRadioWave.AmplitudeScale(1.0, true, false), PipboyRadioWave.MinScaleY, PipboyRadioWave.MaxScaleY);

        model.ToggleMute();
        var muted = new SwfBindings();
        PipboyRadioWave.Apply(muted, model);
        Assert.Contains(PipboyRadioWave.WaveNode, muted.Hide);
        Assert.Contains(PipboyRadioWave.DeadNode, muted.Show);
        Assert.Equal(0.0, PipboyRadioWave.AmplitudeScale(1.0, true, true));
    }

    [Fact]
    public void CrtSettings_clamps_shader_parameters_to_legible_bounds()
    {
        var clamped = new PipboyCrtSettings(2000, 0.99, 1.5, 0.9, 5.0, 0.8).Clamped();
        Assert.Equal(720.0, clamped.ScanlineCount);
        Assert.Equal(0.35, clamped.ScanlineStrength);
        Assert.Equal(0.5, clamped.VignetteStrength);
        Assert.Equal(0.2, clamped.PhosphorGlow);
        Assert.Equal(1.0, clamped.RollSpeed);
        Assert.Equal(0.2, clamped.RollStrength);

        var nan = double.NaN;
        Assert.Equal(PipboyCrtSettings.Default, new PipboyCrtSettings(nan, nan, nan, nan, nan, nan).Clamped());
    }
}
