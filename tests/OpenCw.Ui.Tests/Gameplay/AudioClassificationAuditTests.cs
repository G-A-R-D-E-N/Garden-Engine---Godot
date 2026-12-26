using System;
using OpenCommonwealth.Services.Audio;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class AudioClassificationAuditTests
{
    [Fact]
    public void SpatialPolicyStrictlySeparatesDiegeticAndNonDiegeticClasses()
    {
        Assert.True(AudioSpatialPolicy.IsRayTraced(AudioSpatialClass.DiegeticWorld));
        Assert.False(AudioSpatialPolicy.IsRayTraced(AudioSpatialClass.NonDiegeticMusic));
        Assert.False(AudioSpatialPolicy.IsRayTraced(AudioSpatialClass.NonDiegeticUi));
        Assert.False(AudioSpatialPolicy.IsRayTraced(AudioSpatialClass.NonDiegeticPipBoy));
        Assert.False(AudioSpatialPolicy.IsRayTraced(AudioSpatialClass.NonDiegeticVoice2D));
        Assert.False(AudioSpatialPolicy.IsRayTraced(AudioSpatialClass.NonDiegeticUnderwater));

        Assert.True(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.DiegeticWorld, AudioBusNames.Effects, true, out _));
        Assert.True(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.DiegeticWorld, AudioBusNames.Voice, true, out _));
        Assert.False(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.DiegeticWorld, AudioBusNames.Music, true, out _));
        Assert.False(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.DiegeticWorld, AudioBusNames.Ui, true, out _));
        Assert.False(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.DiegeticWorld, AudioBusNames.PipBoy, true, out _));

        Assert.True(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.NonDiegeticMusic, AudioBusNames.Music, false, out _));
        Assert.True(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.NonDiegeticUi, AudioBusNames.Ui, false, out _));
        Assert.True(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.NonDiegeticPipBoy, AudioBusNames.PipBoy, false, out _));
        Assert.True(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.NonDiegeticVoice2D, AudioBusNames.Voice2D, false, out _));
        Assert.True(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.NonDiegeticUnderwater, AudioBusNames.Underwater, false, out _));

        Assert.False(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.NonDiegeticMusic, AudioBusNames.Effects, false, out _));
        Assert.False(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.NonDiegeticUi, AudioBusNames.Effects, false, out _));
        Assert.False(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.NonDiegeticPipBoy, AudioBusNames.Voice, false, out _));
        Assert.False(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.NonDiegeticVoice2D, AudioBusNames.Voice, false, out _));
        Assert.False(AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.NonDiegeticUi, AudioBusNames.Ui, true, out _));
    }

    [Fact]
    public void DiegeticAndBypassBusSetsAreDisjointAndConsistentWithBusFor()
    {
        foreach (var diegetic in AudioBusNames.DiegeticBuses)
        {
            Assert.True(AudioSpatialPolicy.IsDiegeticBus(diegetic));
            Assert.False(AudioSpatialPolicy.IsBypassBus(diegetic));
            Assert.DoesNotContain(diegetic, AudioBusNames.BypassBuses);
        }

        foreach (var bypass in AudioBusNames.BypassBuses)
        {
            Assert.True(AudioSpatialPolicy.IsBypassBus(bypass));
            Assert.False(AudioSpatialPolicy.IsDiegeticBus(bypass));
            var classified = AudioSpatialPolicy.ClassifyBypassBus(bypass);
            Assert.False(AudioSpatialPolicy.IsRayTraced(classified));
            Assert.Equal(bypass, AudioSpatialPolicy.BusFor(classified));
            Assert.True(AudioSpatialPolicy.TryValidateEmitter(classified, bypass, is3D: false, out _));
            Assert.False(AudioSpatialPolicy.TryValidateEmitter(classified, bypass, is3D: true, out _));
        }

        Assert.Equal(AudioBusNames.Effects, AudioSpatialPolicy.BusFor(AudioSpatialClass.DiegeticWorld, isVoice: false));
        Assert.Equal(AudioBusNames.Voice, AudioSpatialPolicy.BusFor(AudioSpatialClass.DiegeticWorld, isVoice: true));
    }

    [Fact]
    public void TelemetryTracksNonDiegeticBypassCountsWithoutCountingDiegeticWorld()
    {
        var telemetry = new AudioRayTelemetry();
        telemetry.RecordNonDiegeticBypass(AudioSpatialClass.DiegeticWorld);
        Assert.Equal(0, telemetry.NonDiegeticBypassCount);

        telemetry.RecordNonDiegeticBypass(AudioSpatialClass.NonDiegeticMusic);
        telemetry.RecordNonDiegeticBypass(AudioSpatialClass.NonDiegeticUi);
        telemetry.RecordNonDiegeticBypass(AudioSpatialClass.NonDiegeticPipBoy);
        Assert.Equal(3, telemetry.NonDiegeticBypassCount);

        telemetry.Reset();
        Assert.Equal(0, telemetry.NonDiegeticBypassCount);
    }
}
