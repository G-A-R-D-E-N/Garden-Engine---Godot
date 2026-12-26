using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PipBoyFlashlightTests
{
    private static FakeRecordReader ReaderWithLights()
    {
        var reader = new FakeRecordReader();
        var pip = reader.Add("000001:fo4.esm", "LIGH", "PipBoyLight");
        pip.Scalars[LightRows.RadiusPath] = "349";
        pip.Scalars[LightRows.RedPath] = "32";
        pip.Scalars[LightRows.GreenPath] = "255";
        pip.Scalars[LightRows.BluePath] = "64";
        pip.Scalars[LightRows.FlagsPath] = "0";
        pip.Scalars[LightRows.FalloffExponentPath] = "1.5";
        pip.Scalars[LightRows.FovPath] = "90";
        pip.Scalars[LightRows.FadePath] = "0.8";
        pip.Scalars[LightRows.ScalarPath] = "1";
        var head = reader.Add("000002:fo4.esm", "LIGH", "PowerArmorHeadlamp");
        head.Scalars[LightRows.RadiusPath] = "699";
        head.Scalars[LightRows.RedPath] = "255";
        head.Scalars[LightRows.GreenPath] = "240";
        head.Scalars[LightRows.BluePath] = "220";
        head.Scalars[LightRows.FlagsPath] = "16384";
        head.Scalars[LightRows.FalloffExponentPath] = "2";
        head.Scalars[LightRows.FovPath] = "120";
        head.Scalars[LightRows.FadePath] = "1";
        head.Scalars[LightRows.ScalarPath] = "1";
        reader.Add("000003:fo4.esm", "DFOB", "PipBoyLight_DO").Scalars["DFOB\\Object"] = "000001:fo4.esm";
        reader.Add("000004:fo4.esm", "DFOB", "PowerArmorLight_DO").Scalars["DFOB\\Object"] = "000002:fo4.esm";
        reader.Add("000010:fo4.esm", "GMST", "fPipboyEffectColorR").Scalars[PickpocketSettingsFloatPath()] = "0.2";
        reader.Add("000011:fo4.esm", "GMST", "fPipboyEffectColorG").Scalars[PickpocketSettingsFloatPath()] = "1";
        reader.Add("000012:fo4.esm", "GMST", "fPipboyEffectColorB").Scalars[PickpocketSettingsFloatPath()] = "0.4";
        reader.Add("000013:fo4.esm", "GMST", "fDetectionSneakLightRun").Scalars[PickpocketSettingsFloatPath()] = "2";
        return reader;
    }

    private static string PickpocketSettingsFloatPath() => "GMST\\FloatValue";

    [Fact]
    public void LightRecordDecodesRadiusColorFadeAndFalloff()
    {
        var profiles = PlayerLightProfiles.ReadAll(ReaderWithLights());
        Assert.True(profiles.PipBoy.Present);
        Assert.Equal(349u, profiles.PipBoy.Row.Radius);
        Assert.Equal((byte)32, profiles.PipBoy.Row.Red);
        Assert.Equal((byte)255, profiles.PipBoy.Row.Green);
        Assert.Equal(0.8f, profiles.PipBoy.Row.Fade, 5);
        Assert.Equal(1.5f, profiles.PipBoy.Row.FalloffExponent, 5);
        Assert.Equal(349f / WorldScale.Fo4UnitsPerMeter, profiles.PipBoy.RangeMeters, 4);
    }

    [Fact]
    public void PipBoyOmniSwitchesToPowerArmorSpot()
    {
        var profiles = PlayerLightProfiles.ReadAll(ReaderWithLights());
        var omni = PlayerLightProfiles.Select(profiles.PipBoy, profiles.Headlamp, true, false);
        var spot = PlayerLightProfiles.Select(profiles.PipBoy, profiles.Headlamp, true, true);
        var off = PlayerLightProfiles.Select(profiles.PipBoy, profiles.Headlamp, false, true);
        Assert.Equal(PlayerLightKind.Omni, omni.Kind);
        Assert.Equal(PlayerLightKind.Spot, spot.Kind);
        Assert.Equal(PlayerLightKind.Off, off.Kind);
        Assert.True(spot.Profile!.IsSpot);
        Assert.False(omni.Profile!.IsSpot);
        Assert.Equal(60f, spot.Profile.SpotAngleDegrees, 4);
    }

    [Fact]
    public void StealthLightContributionTurnsOnAndOffWithGmStMultiplier()
    {
        var profiles = PlayerLightProfiles.ReadAll(ReaderWithLights());
        Assert.True(profiles.PipBoy.Present);
        Assert.Equal(2f, profiles.Settings.DetectionSneakLight, 5);
        float off = PlayerLightProfiles.StealthLevel(profiles.PipBoy, profiles.Headlamp, profiles.Settings, false, false, 1f);
        float far = PlayerLightProfiles.StealthLevel(profiles.PipBoy, profiles.Headlamp, profiles.Settings, true, false, 20f);
        Assert.Equal(0f, off);
        Assert.Equal(0f, far);
        float nearDistance = profiles.PipBoy.RangeMeters * 0.5f;
        float withMultiplier = PlayerLightProfiles.StealthLevel(profiles.PipBoy, profiles.Headlamp, profiles.Settings, true, false, nearDistance);
        var unitSettings = new PlayerLightSettings(profiles.Settings.ColorR, profiles.Settings.ColorG, profiles.Settings.ColorB, 1f);
        float withoutMultiplier = PlayerLightProfiles.StealthLevel(profiles.PipBoy, profiles.Headlamp, unitSettings, true, false, nearDistance);
        Assert.True(withoutMultiplier > 0f);
        Assert.True(withMultiplier < 1f);
        Assert.Equal(2f * withoutMultiplier, withMultiplier, 2);
    }

    [Fact]
    public void PipBoyColorSettingsTintOmniButHeadlampKeepsRecordColor()
    {
        var profiles = PlayerLightProfiles.ReadAll(ReaderWithLights());
        var omniColor = PlayerLightProfiles.EffectiveColor(profiles.PipBoy, profiles.Settings, PlayerLightKind.Omni);
        var spotColor = PlayerLightProfiles.EffectiveColor(profiles.Headlamp, profiles.Settings, PlayerLightKind.Spot);
        Assert.Equal(0.2, omniColor.R, 4);
        Assert.Equal(1.0, omniColor.G, 4);
        Assert.Equal(255.0 / 255.0, spotColor.R, 4);
        Assert.Equal(240.0 / 255.0, spotColor.G, 4);
    }

    [Fact]
    public void MissingRecordsDegradeToOffWithNoStealthPenalty()
    {
        var reader = new FakeRecordReader();
        var profiles = PlayerLightProfiles.ReadAll(reader);
        Assert.False(profiles.PipBoy.Present);
        Assert.False(profiles.Headlamp.Present);
        Assert.Equal(PlayerLightKind.Off, PlayerLightProfiles.Select(profiles.PipBoy, profiles.Headlamp, true, false).Kind);
        Assert.Equal(PlayerLightKind.Off, PlayerLightProfiles.Select(profiles.PipBoy, profiles.Headlamp, true, true).Kind);
        Assert.Equal(0f, PlayerLightProfiles.StealthLevel(profiles.PipBoy, profiles.Headlamp, profiles.Settings, true, false, 1f));
        var nullProfiles = PlayerLightProfiles.ReadAll(null);
        Assert.False(nullProfiles.PipBoy.Present);
        Assert.Equal(0f, PlayerLightProfiles.StealthLevel(nullProfiles.PipBoy, nullProfiles.Headlamp, nullProfiles.Settings, true, true, 1f));
    }

    [Fact]
    public void MissingDataRowDegradesEvenWhenEditorIdExists()
    {
        var reader = new FakeRecordReader();
        reader.Add("000003:fo4.esm", "LIGH", "PipBoyLight");
        var profiles = PlayerLightProfiles.ReadAll(reader);
        Assert.False(profiles.PipBoy.Present);
        Assert.Equal(PlayerLightKind.Off, PlayerLightProfiles.Select(profiles.PipBoy, profiles.Headlamp, true, false).Kind);
    }

    [Fact]
    public void VanillaFallout4RecordsResolveDefaultPipboyAndHeadlampLights()
    {
        var reader = new FakeRecordReader();
        var pip = reader.Add("01ED2D:Fallout4.esm", "LIGH", "defaultPipboyLight");
        pip.Scalars[LightRows.RadiusPath] = "800";
        pip.Scalars[LightRows.RedPath] = "255";
        pip.Scalars[LightRows.GreenPath] = "255";
        pip.Scalars[LightRows.BluePath] = "255";
        pip.Scalars[LightRows.FlagsPath] = "1";
        pip.Scalars[LightRows.FadePath] = "1";
        pip.Scalars[LightRows.ScalarPath] = "1";

        var head = reader.Add("0B48A0:Fallout4.esm", "LIGH", "defaultPowerArmorHeadlampLight");
        head.Scalars[LightRows.RadiusPath] = "1420";
        head.Scalars[LightRows.RedPath] = "255";
        head.Scalars[LightRows.GreenPath] = "240";
        head.Scalars[LightRows.BluePath] = "220";
        head.Scalars[LightRows.FlagsPath] = "16417";
        head.Scalars[LightRows.FadePath] = "1";
        head.Scalars[LightRows.ScalarPath] = "1";

        reader.Add("0B34A7:Fallout4.esm", "DFOB", "PipboyLightOverride_DO").Scalars["DFOB\\Object"] = "0B48A0:Fallout4.esm";

        var profiles = PlayerLightProfiles.ReadAll(reader);
        Assert.True(profiles.PipBoy.Present);
        Assert.Equal("defaultPipboyLight", profiles.PipBoy.EditorId);
        Assert.Equal(800u, profiles.PipBoy.Row.Radius);
        Assert.False(profiles.PipBoy.IsSpot);

        Assert.True(profiles.Headlamp.Present);
        Assert.Equal("defaultPowerArmorHeadlampLight", profiles.Headlamp.EditorId);
        Assert.Equal(1420u, profiles.Headlamp.Row.Radius);
        Assert.True(profiles.Headlamp.IsSpot);
    }
}
