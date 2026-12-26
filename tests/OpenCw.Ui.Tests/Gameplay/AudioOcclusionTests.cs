using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public class AudioOcclusionTests
{
    static FakeRecordReader ReaderWith(string editorId, string path, string value)
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "GMST", editorId).Scalars[path] = value;
        return reader;
    }

    static OcclusionSettings Custom(float cutoff = 400f, float filter = -20f, float volume = -15f, float perBlocker = 0.5f, float fade = 0.6f) =>
        new(cutoff, filter, volume, perBlocker, fade);

    [Fact]
    public void GmstFloatValuesDriveOcclusionSettings()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "GMST", "fOcclusionCutoffHz").Scalars[GmstSettings.FloatPath] = "550";
        reader.Add("000002:a.esm", "GMST", "fOcclusionFilterDb").Scalars[GmstSettings.FloatPath] = "-1800";
        reader.Add("000003:a.esm", "GMST", "fOcclusionVolumeDb").Scalars[GmstSettings.FloatPath] = "-1000";
        reader.Add("000004:a.esm", "GMST", "fOcclusionAmountPerBlocker").Scalars[GmstSettings.FloatPath] = "0.4";
        reader.Add("000005:a.esm", "GMST", "fOcclusionFadeSeconds").Scalars[GmstSettings.FloatPath] = "0.9";

        var settings = OcclusionRecordSettings.Read(reader);

        Assert.Equal(550f, settings.CutoffHz, 3);
        Assert.Equal(-18f, settings.FilterExtraDb, 3);
        Assert.Equal(-10f, settings.VolumeDb, 3);
        Assert.Equal(0.4f, settings.PerBlocker, 3);
        Assert.Equal(0.9f, settings.FadeSeconds, 3);
    }

    [Fact]
    public void MissingGmstsKeepDefaults()
    {
        var settings = OcclusionRecordSettings.Read(new FakeRecordReader());

        Assert.Equal(OcclusionSettings.Default.CutoffHz, settings.CutoffHz);
        Assert.Equal(OcclusionSettings.Default.FilterExtraDb, settings.FilterExtraDb);
        Assert.Equal(OcclusionSettings.Default.VolumeDb, settings.VolumeDb);
        Assert.Equal(OcclusionSettings.Default.PerBlocker, settings.PerBlocker);
        Assert.Equal(OcclusionSettings.Default.FadeSeconds, settings.FadeSeconds);
    }

    [Fact]
    public void AlternateGmstsAreHonoured()
    {
        var settings = OcclusionRecordSettings.Read(ReaderWith("fSoundOcclusionCutoffHz", GmstSettings.FloatPath, "1200"));

        Assert.Equal(1200f, settings.CutoffHz, 3);
    }

    [Fact]
    public void IntegerGmstsFillInWhenFloatIsUnreadable()
    {
        var settings = OcclusionRecordSettings.Read(ReaderWith("fOcclusionCutoffHz", GmstSettings.IntegerPath, "900"));

        Assert.Equal(900f, settings.CutoffHz, 3);
    }

    [Fact]
    public void MixUsesRecordSettingsNotConstants()
    {
        var mix = SoundOcclusionRules.Mix(1f, 5000f, -24f, Custom());

        Assert.Equal(400f, mix.CutoffHz, 1);
        Assert.Equal(-44f, mix.FilterDb);
        Assert.Equal(-15f, mix.VolumeOffsetDb);
    }

    [Fact]
    public void HalfBlockedScalesByPerBlockerAmount()
    {
        Assert.Equal(0f, SoundOcclusionRules.AmountFor(0, Custom(perBlocker: 0.5f)));
        Assert.Equal(0.5f, SoundOcclusionRules.AmountFor(1, Custom(perBlocker: 0.5f)), 3);
        Assert.Equal(1f, SoundOcclusionRules.AmountFor(3, Custom(perBlocker: 0.5f)), 3);
        Assert.Equal(0f, SoundOcclusionRules.AmountFor(-1, Custom()));
    }

    [Fact]
    public void StepUsesRecordFadeSeconds()
    {
        float half = SoundOcclusionRules.Step(0f, 1f, 0.3f, Custom(fade: 0.6f));

        Assert.Equal(0.5f, half, 3);
    }

    [Fact]
    public void InvalidSettingsFallBackToDefaults()
    {
        var mix = SoundOcclusionRules.Mix(1f, 5000f, -24f, Custom(cutoff: float.NaN, filter: float.NaN, volume: float.NaN));

        Assert.Equal(SoundOcclusionRules.BlockedCutoffHz, mix.CutoffHz, 1);
        Assert.Equal(-24f + SoundOcclusionRules.BlockedFilterExtraDb, mix.FilterDb);
        Assert.Equal(SoundOcclusionRules.BlockedVolumeDb, mix.VolumeOffsetDb);
    }

    [Fact]
    public void AcousticSpaceInteriorFlagDistinguishesSpaces()
    {
        var interior = new AcousticSpaceState();
        interior.Enter(new AcousticSpaceFacts("hall", true, -3, null, null));
        var exterior = new AcousticSpaceState();
        exterior.Enter(new AcousticSpaceFacts("field", false, -3, null, null));

        Assert.True(interior.IsInterior);
        Assert.False(exterior.IsInterior);
    }

    [Fact]
    public void WeatherAttenuationAppliesOnlyOutside()
    {
        var exterior = new AcousticSpaceState();
        exterior.Enter(new AcousticSpaceFacts("field", false, 4, null, null));
        var interior = new AcousticSpaceState();
        interior.Enter(new AcousticSpaceFacts("hall", true, 4, null, null));

        Assert.Equal(-4, exterior.ExteriorWeatherAttenuationDb);
        Assert.Equal(0, interior.ExteriorWeatherAttenuationDb);
    }

    [Fact]
    public void GmstCustomizationPreservesPerSoundOcclusionProfile()
    {
        var profile = new OcclusionProfile(320f, -18f, -11f, -3f);
        var gmst = Custom(cutoff: 550f, filter: -14f, volume: -9f);

        var mix = SoundOcclusionRules.Mix(1f, 5000f, -24f, profile, gmst);

        Assert.Equal(320f, mix.CutoffHz, 1);
        Assert.Equal(-42f, mix.FilterDb);
        Assert.Equal(-14f, mix.VolumeOffsetDb);
    }
}
