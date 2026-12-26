using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public class AcousticRecordsTests
{
    private static FakeRecordReader Reader()
    {
        var records = new FakeRecordReader();
        var revb = records.Add("000001:Test.esm", "REVB");
        revb.Scalars[AcousticRecords.DecayTimePath] = "2400";
        revb.Scalars[AcousticRecords.HfDecayRatioPath] = "60";
        revb.Scalars[AcousticRecords.ReflectionsPath] = "-12";
        revb.Scalars[AcousticRecords.ReverbLevelPath] = "-6";
        revb.Scalars[AcousticRecords.DiffusionPath] = "75";
        revb.Scalars[AcousticRecords.DensityPath] = "80";
        revb.Scalars[AcousticRecords.EarlyDelayPath] = "18";
        revb.Scalars[AcousticRecords.LateDelayPath] = "42";
        var space = records.Add("000002:Test.esm", "ASPC");
        space.Scalars[AcousticRecords.AcousticSpaceIsInteriorPath] = "1";
        space.Scalars[AcousticRecords.AcousticSpaceWeatherAttenuationPath] = "300";
        space.Scalars[AcousticRecords.AcousticSpaceLoopingSoundPath] = "000003:Test.esm";
        space.Scalars[AcousticRecords.AcousticSpaceEnvironmentTypePath] = "000001:Test.esm";
        records.Add("000003:Test.esm", "SNDR");
        var cell = records.Add("000004:Test.esm", "CELL");
        cell.Scalars["CELL\\AcousticSpace"] = "000002:Test.esm";
        var sopm = records.Add("000005:Test.esm", "SOPM");
        sopm.Scalars[AcousticRecords.StaticAttenuationPath] = "-1200";
        sopm.Scalars[AcousticRecords.FadeOutStartPath] = (70 * WorldScale.Fo4UnitsPerMeter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        sopm.Scalars[AcousticRecords.FadeOutEndPath] = (140 * WorldScale.Fo4UnitsPerMeter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var sndr = records.Add("000006:Test.esm", "SNDR");
        sndr.Scalars[AcousticRecords.OutputModelPath] = "000005:Test.esm";
        return records;
    }

    [Fact]
    public void Reverb_reads_canonical_fo4_fields()
    {
        var facts = AcousticRecords.ReverbOf(Reader(), "000001:Test.esm");
        Assert.NotNull(facts);
        Assert.Equal(2400, facts!.DecayMs);
        Assert.Equal(60, facts.DecayHfRatioHundredths);
        Assert.Equal(-12, facts.ReflectionsDb);
        Assert.Equal(-6, facts.ReverbLevelDb);
        Assert.Equal(75, facts.DiffusionPercent);
        Assert.Equal(80, facts.DensityPercent);
        Assert.Equal(18, facts.EarlyDelayMs);
        Assert.Equal(42, facts.LateDelayMs);
    }

    [Fact]
    public void Legacy_reverb_names_still_read()
    {
        var records = new FakeRecordReader();
        var revb = records.Add("0010:Test.esm", "REVB");
        revb.Scalars["REVB\\DecayTime"] = "1200";
        revb.Scalars["REVB\\DecayHFRatio"] = "50";
        revb.Scalars["REVB\\ReverbAmp"] = "-3";
        revb.Scalars["REVB\\ReflectDelay"] = "10";
        revb.Scalars["REVB\\ReverbDelay"] = "30";
        var facts = AcousticRecords.ReverbOf(records, "0010:Test.esm");
        Assert.NotNull(facts);
        Assert.Equal(-3, facts!.ReverbLevelDb);
        Assert.Equal(10, facts.EarlyDelayMs);
        Assert.Equal(30, facts.LateDelayMs);
    }

    [Fact]
    public void Acoustic_space_resolves_reverb_and_loop()
    {
        var space = AcousticRecords.Of(Reader(), "000002:Test.esm");
        Assert.NotNull(space);
        Assert.True(space!.IsInterior);
        Assert.Equal(3.0, space.WeatherAttenuationDb);
        Assert.Equal("000003:Test.esm", space.LoopingSound);
        Assert.NotNull(space.Reverb);
        var mix = ReverbMix.From(space.Reverb!);
        Assert.InRange(mix.RoomSize, 0f, 1f);
        Assert.Equal(42f, mix.PredelayMs);
    }

    [Fact]
    public void Cell_link_resolves_acoustic_space()
    {
        Assert.NotNull(AcousticRecords.FromCell(Reader(), "000004:Test.esm"));
        Assert.Equal("000002:Test.esm", AcousticRecords.FromCell(Reader(), "000004:Test.esm")!.Key);
    }

    [Fact]
    public void Sopm_static_attenuation_and_distances_read_as_meters()
    {
        var records = Reader();
        var profile = AcousticRecords.ProfileOf(records, "000005:Test.esm");
        Assert.NotNull(profile);
        Assert.Equal(-12f, profile!.Value.StaticAttenuationDb);
        var range = AcousticRecords.OcclusionRangeOf(records, "000006:Test.esm");
        Assert.NotNull(range);
        Assert.Equal(70f, range!.Value.FullMeters, 3);
        Assert.Equal(140f, range.Value.MaxMeters, 3);
    }

    [Fact]
    public void Missing_decay_or_non_revb_yields_no_reverb()
    {
        var records = new FakeRecordReader();
        records.Add("0020:Test.esm", "REVB");
        Assert.Null(AcousticRecords.ReverbOf(records, "0020:Test.esm"));
        Assert.Null(AcousticRecords.ReverbOf(records, "0009:Test.esm"));
        Assert.Null(AcousticRecords.Of(records, "0020:Test.esm"));
    }

    [Fact]
    public void Occlusion_profile_scales_static_attenuation_and_blocked_muffle()
    {
        var open = SoundOcclusionRules.Mix(0f, 5000f, -6f, OcclusionProfile.FromStaticAttenuation(-12f));
        Assert.Equal(-12f, open.VolumeOffsetDb);
        Assert.Equal(-6f, open.FilterDb);
        Assert.Equal(5000f, open.CutoffHz, 1);
        var blocked = SoundOcclusionRules.Mix(1f, 5000f, -6f, OcclusionProfile.FromStaticAttenuation(-12f));
        Assert.Equal(-20f, blocked.VolumeOffsetDb);
        Assert.Equal(800f, blocked.CutoffHz, 1);
    }

    [Fact]
    public void Positive_static_attenuation_is_clamped_to_zero()
    {
        var mix = SoundOcclusionRules.Mix(0f, 5000f, 0f, OcclusionProfile.FromStaticAttenuation(9f));
        Assert.Equal(0f, mix.VolumeOffsetDb);
    }
}
