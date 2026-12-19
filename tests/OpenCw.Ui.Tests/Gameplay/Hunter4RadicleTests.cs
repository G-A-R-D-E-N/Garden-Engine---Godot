using System;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public class Hunter4PowerArmorStompTests
{
    static void Gmst(FakeRecordReader reader, string id, string editorId, string value) =>
        reader.Add(id, "GMST", editorId).Scalars[PickpocketSettings.FloatPath] = value;

    [Fact]
    public void Stomp_reads_real_fall_GMSTs_from_records()
    {
        var reader = new FakeRecordReader();
        Gmst(reader, "000010:fo4.esm", "fJumpFallVelocityMin", "700");
        Gmst(reader, "000011:fo4.esm", "fJumpFallHeightMin", "600");
        Gmst(reader, "000012:fo4.esm", "fJumpFallHeightMult", "0.1");
        Gmst(reader, "000013:fo4.esm", "fJumpFallHeightExponent", "1.45");

        var settings = PowerArmorSettings.Read(reader);

        Assert.Equal(700d / WorldScale.UnitsPerMeter, settings.Stomp.MinFallSpeed, 6);
        Assert.Equal(0.1, settings.Stomp.DamagePerSpeed, 6);
        Assert.Equal(600, settings.Stomp.FallHeightMinUnits, 6);
        Assert.Equal(0.1, settings.Stomp.FallHeightMult, 6);
        Assert.Equal(1.45, settings.Stomp.FallHeightExponent, 6);
        Assert.Equal(0, PowerArmorStomp.Damage(settings.Stomp, settings.Stomp.MinFallSpeed, 0));
        var heightUnits = 700d;
        var excessHeight = heightUnits - 600;
        var expected = Math.Pow(excessHeight, 1.45) * 0.1;
        var speed = Math.Sqrt(2 * PowerArmorStomp.GravityMetersPerSecondSquared * (heightUnits / WorldScale.UnitsPerMeter));
        Assert.Equal(expected, PowerArmorStomp.Damage(settings.Stomp, speed, 0), 6);
        Assert.True(PowerArmorStomp.Damage(settings.Stomp, speed, 0) > 50);
        var legacy = Math.Pow(speed - settings.Stomp.MinFallSpeed, 1.45) * 0.1;
        Assert.True(legacy < 1);
    }

    [Fact]
    public void Stomp_reads_zero_radius_when_no_ESM_is_mounted()
    {
        var settings = PowerArmorSettings.Read(new FakeRecordReader());
        Assert.Equal(new PowerArmorStompSettings() with { Radius = 0 }, settings.Stomp);
        Assert.Equal(0, PowerArmorStomp.Damage(settings.Stomp, 10, 0));
    }
}

public class Hunter4GravityJumpTests
{
    static void Gmst(FakeRecordReader reader, string id, string editorId, string value) =>
        reader.Add(id, "GMST", editorId).Scalars[PickpocketSettings.FloatPath] = value;

    [Fact]
    public void Jump_height_reads_fJumpHeightMin_from_records()
    {
        var reader = new FakeRecordReader();
        Gmst(reader, "000020:fo4.esm", "fJumpHeightMin", "90");

        var jump = GravityAndJumpSettings.Read(reader, 1.0);

        Assert.True(jump.FromRecords);
        Assert.Equal(90d / WorldScale.UnitsPerMeter, jump.JumpHeightMeters, 6);
    }

    [Fact]
    public void Jump_height_keeps_existing_values_without_an_ESM()
    {
        var jump = GravityAndJumpSettings.Read(new FakeRecordReader(), 1.25);
        Assert.False(jump.FromRecords);
        Assert.Equal(1.25, jump.JumpHeightMeters, 6);
    }
}

public class Hunter4LoopVolumeTests
{
    sealed class Host : ISoundVariationHost
    {
        public int PickIndex(int count) => 0;
        public double NextVariationUnit() => 0;
        public double FrequencyFactor(int shift) => 1.0;
    }

    [Fact]
    public void Descriptor_attenuation_drives_loop_volume_without_hardcoded_offset()
    {
        var facts = new SoundShotFacts("000030:fo4.esm", ["Sound/Loop.wav"], AttenuationDb: 6, Looping: true);
        var shot = new SoundVariationPool().Plan(facts, new Host(), new SoundCategoryMix());
        Assert.NotNull(shot);
        Assert.Equal(-6f, shot!.Value.VolumeDb, 3);
        Assert.Equal(-6f, CellAudioTransition.AmbienceVolumeDb(shot), 3);
    }

    [Fact]
    public void Category_volume_scales_loop_volume_like_SNDR_path()
    {
        var mix = new SoundCategoryMix();
        mix.Define(new SoundCategoryFacts("CAT", null, 0.5));
        var facts = new SoundShotFacts("000031:fo4.esm", ["Sound/Loop.wav"], AttenuationDb: 0, Category: "CAT", Looping: true);
        var shot = new SoundVariationPool().Plan(facts, new Host(), mix);
        Assert.NotNull(shot);
        Assert.Equal(-6.0206f, shot!.Value.VolumeDb, 3);
        Assert.Equal(-6.0206f, CellAudioTransition.AmbienceVolumeDb(shot), 3);
    }

    [Fact]
    public void Zero_attenuation_plays_at_zero_db_not_minus_six()
    {
        var facts = new SoundShotFacts("000032:fo4.esm", ["Sound/Loop.wav"], AttenuationDb: 0, Looping: true);
        var shot = new SoundVariationPool().Plan(facts, new Host(), new SoundCategoryMix());
        Assert.NotNull(shot);
        Assert.Equal(0f, shot!.Value.VolumeDb, 3);
        Assert.Equal(0f, CellAudioTransition.AmbienceVolumeDb(shot), 3);
        Assert.Equal(0f, CellAudioTransition.AmbienceVolumeDb(null), 3);
    }
}
