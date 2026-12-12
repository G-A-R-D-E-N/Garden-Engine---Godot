using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Vfx;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class VfxParticleParityTests
{
    private const string ShaderKey = "0000A001:Fallout4.esm";
    private const string AddonKey = "0000A002:Fallout4.esm";
    private const string TargetKey = "0000A003:Fallout4.esm";
    private const string SoundKey = "00A004:Fallout4.esm";
    private const string LightKey = "00A005:Fallout4.esm";

    private static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        var shader = reader.Add(ShaderKey, "EFSH");
        shader.Scalars["EFSH\\FillColor"] = "0.25,0.5,0.75,0.8";
        shader.Scalars["EFSH\\EdgeColorRed"] = "0.1";
        shader.Scalars["EFSH\\EdgeColorGreen"] = "0.2";
        shader.Scalars["EFSH\\EdgeColorBlue"] = "0.3";
        shader.Scalars["EFSH\\EdgeColorAlpha"] = "0.9";
        shader.Scalars["EFSH\\EmissiveColor"] = "1.0,0.5,0.0";
        shader.Scalars["EFSH\\BaseAlpha"] = "0.6";
        shader.Scalars["EFSH\\BaseColorScale"] = "1.5";
        shader.Scalars["EFSH\\FalloffStartAngle"] = "0.2";
        shader.Scalars["EFSH\\FalloffStopAngle"] = "0.8";
        shader.Scalars["EFSH\\FalloffStartOpacity"] = "0.3";
        shader.Scalars["EFSH\\FalloffStopOpacity"] = "0.9";
        shader.Scalars["EFSH\\SoftDepth"] = "12.5";
        shader.Scalars["EFSH\\EmissiveMultiple"] = "2.5";
        shader.Scalars["EFSH\\FadeInDuration"] = "0.4";
        shader.Scalars["EFSH\\FadeOutDuration"] = "0.7";
        shader.Scalars["EFSH\\Duration"] = "5";
        shader.Scalars["EFSH\\Flags"] = "3";
        var addon = reader.Add(AddonKey, "ADDN");
        addon.Scalars["ADDN\\Model"] = @"Effects\AddonBurst.nif";
        addon.Scalars["ADDN\\NodeIndex"] = "7";
        addon.Scalars["ADDN\\Sound"] = "0000A004:Fallout4.esm";
        addon.Scalars["ADDN\\Light"] = "0000A005:Fallout4.esm";
        addon.Scalars["ADDN\\Flags"] = "5";
        addon.Scalars["ADDN\\MasterParticleCap"] = "128";
        return reader;
    }

    [Fact]
    public void EfshReadsFillEdgeEmissiveAlphaAndFadesFromRecord()
    {
        var record = EfshRecordReader.Read(Reader(), ShaderKey);
        Assert.NotNull(record);
        Assert.Equal(0.25, record.FillRed);
        Assert.Equal(0.5, record.FillGreen);
        Assert.Equal(0.75, record.FillBlue);
        Assert.Equal(0.8, record.FillAlpha);
        Assert.Equal(0.1, record.EdgeRed);
        Assert.Equal(0.2, record.EdgeGreen);
        Assert.Equal(0.3, record.EdgeBlue);
        Assert.Equal(0.9, record.EdgeAlpha);
        Assert.Equal(1.0, record.EmissiveRed);
        Assert.Equal(0.0, record.EmissiveBlue);
        Assert.Equal(0.6, record.Alpha);
        Assert.Equal(1.5, record.BaseColorScale);
        Assert.Equal(0.2, record.FalloffStartAngle);
        Assert.Equal(0.4, record.FadeInSeconds);
        Assert.Equal(0.7, record.FadeOutSeconds);
        Assert.Equal(5.0, record.DurationSeconds);
        Assert.Equal(3u, record.Flags);
        Assert.True(record.HasFlag(1u));
        Assert.False(record.HasFlag(4u));
        Assert.Equal(0.25, record.Parameters.FillRed);
        Assert.Equal(0.6, record.Parameters.Alpha);
    }

    [Fact]
    public void EfshRejectsNonEfshAndMissingRecords()
    {
        Assert.Null(EfshRecordReader.Read(Reader(), AddonKey));
        Assert.Null(EfshRecordReader.Read(Reader(), "0000FFFF:Fallout4.esm"));
        Assert.Null(EfshRecordReader.Read(null!, ShaderKey));
    }

    [Fact]
    public void AddonReadsModelNodeSoundLightAndCap()
    {
        var record = AddonNodeReader.Read(Reader(), AddonKey);
        Assert.NotNull(record);
        Assert.Equal(@"Effects\AddonBurst.nif", record.ModelPath);
        Assert.Equal(7u, record.NodeIndex);
        Assert.Equal(SoundKey, record.SoundKey);
        Assert.Equal(LightKey, record.LightKey);
        Assert.Equal(5u, record.Flags);
        Assert.Equal((ushort)128, record.MasterParticleCap);
        var playback = record.ToParticleEvent(TargetKey, new EngineVector3(1, 2, 3), new EngineVector3(0, 1, 0), 2.5);
        Assert.NotNull(playback);
        Assert.Equal(@"Effects\AddonBurst.nif", playback.ModelPath);
        Assert.Equal(AddonKey, playback.SourceRecordKey);
        Assert.Equal(TargetKey, playback.TargetRefKey);
        Assert.Equal(2.5, playback.DurationSeconds);
    }

    [Fact]
    public void AddonRejectsNonAddonAndNegativeDuration()
    {
        Assert.Null(AddonNodeReader.Read(Reader(), ShaderKey));
        var playback = AddonNodeReader.ParticlesFor(Reader(), AddonKey, TargetKey, default, default, -1.0);
        Assert.Null(playback);
    }

    [Fact]
    public void PlaybackServiceAppliesShaderExpiresAndStops()
    {
        var service = new VfxPlaybackService();
        Assert.True(service.PlayShader(Reader(), TargetKey, ShaderKey, 0.0));
        Assert.Equal(1, service.ActiveShaders);
        Assert.Equal(5.0, service.PlansFor(TargetKey)[0].DurationSeconds);
        Assert.Equal(0, service.Advance(4.9));
        Assert.Equal(1, service.ActiveShaders);
        Assert.Equal(1, service.Advance(0.2));
        Assert.Equal(0, service.ActiveShaders);
        Assert.True(service.PlayShader(Reader(), TargetKey, ShaderKey, 1.0));
        Assert.True(service.StopShader(TargetKey, ShaderKey));
        Assert.False(service.StopShader(TargetKey, ShaderKey));
    }

    [Fact]
    public void PlaybackServiceUsesCallerDurationAndTiming()
    {
        var service = new VfxPlaybackService();
        Assert.True(service.PlayShader(Reader(), TargetKey, ShaderKey, 2.0));
        Assert.Equal(2.0, service.PlansFor(TargetKey)[0].DurationSeconds);
        var timed = new VfxPlaybackService();
        var timing = new EffectShaderTiming(9.0, 0.1, 0.2, true);
        Assert.True(timed.PlayShader(Reader(), TargetKey, ShaderKey, timing));
        var plan = timed.PlansFor(TargetKey)[0];
        Assert.Equal(9.0, plan.DurationSeconds);
        Assert.Equal(0.1, plan.FadeInSeconds);
        Assert.Equal(0.2, plan.FadeOutSeconds);
        Assert.True(plan.RemoveOnExpire);
    }

    [Fact]
    public void PlaybackServicePlaysAddonBurstAndExpires()
    {
        var service = new VfxPlaybackService();
        Assert.True(service.PlayAddon(Reader(), AddonKey, TargetKey, new EngineVector3(1, 2, 3), new EngineVector3(0, 1, 0), 1.5));
        Assert.Equal(1, service.ActiveParticles);
        Assert.Equal(0, service.Advance(1.4));
        Assert.Equal(1, service.Advance(0.2));
        Assert.Equal(0, service.ActiveParticles);
        Assert.False(service.PlayAddon(Reader(), ShaderKey, TargetKey, default, default, 1.0));
    }

    [Fact]
    public void PlaybackServiceRejectsInvalidKeysAndDurations()
    {
        var service = new VfxPlaybackService();
        Assert.False(service.PlayShader(Reader(), "", ShaderKey, 1.0));
        Assert.False(service.PlayShader(Reader(), TargetKey, "", 1.0));
        Assert.False(service.PlayShader(Reader(), TargetKey, ShaderKey, -1.0));
        Assert.False(service.PlayAddon(Reader(), "", TargetKey, default, default, 1.0));
        Assert.Equal(0, service.Advance(-1.0));
        Assert.Equal(0, service.ActiveShaders);
        Assert.Equal(0, service.ActiveParticles);
    }
}
