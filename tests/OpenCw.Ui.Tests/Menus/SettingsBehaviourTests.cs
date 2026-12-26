using OpenCommonwealth.Services.Ui.Settings;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class SettingsBehaviourTests
{
    [Fact]
    public void A_disabled_pipboy_save_interval_switches_the_pipboy_autosave_off()
    {
        var model = new SettingsModel(DefaultSettingDefs.All, new InMemoryFileStore());
        Assert.True(model.Set("gameplay.autosave_interval", SettingValue.Choice("off")));
        Assert.True(model.Set("gameplay.save_on_pipboy", SettingValue.Toggle(true)));
        model.Apply();

        var disabled = SettingsSnapshot.From(model.AppliedValue);
        Assert.False(disabled.SaveOnPipBoy);
        Assert.True(disabled.SaveOnRest);

        Assert.True(model.Set("gameplay.autosave_interval", SettingValue.Choice("15")));
        model.Apply();

        Assert.True(SettingsSnapshot.From(model.AppliedValue).SaveOnPipBoy);
    }

    [Fact]
    public void The_applied_dialogue_camera_toggle_reaches_the_snapshot()
    {
        var model = new SettingsModel(DefaultSettingDefs.All, new InMemoryFileStore());
        Assert.True(SettingsSnapshot.From(model.AppliedValue).DialogueCamera);
        Assert.True(model.Set("display.dialogue_camera", SettingValue.Toggle(false)));
        model.Apply();

        Assert.False(SettingsSnapshot.From(model.AppliedValue).DialogueCamera);
    }

    [Fact]
    public void The_grass_fade_slider_moves_the_fade_between_the_two_ini_distances()
    {
        var values = new Dictionary<string, double>
        {
            [GrassFadeRange.MinStartSetting] = 1000,
            [GrassFadeRange.MaxStartSetting] = 5000,
            [GrassFadeRange.FadeSetting] = 500,
        };
        var range = GrassFadeRange.Read(name => values.TryGetValue(name, out var value) ? value : null)!;

        Assert.Equal((30.0, 35.0), range.Metres(0.5, 100, 1000));
        Assert.Equal((20.0, 20.0), range.Metres(0.5, 100, 20));
        Assert.Equal((0.0, 0.0), range.Metres(0, 100, 1000));
        Assert.Null(GrassFadeRange.Read(_ => null));
    }

    [Fact]
    public void An_untouched_grass_fade_slider_leaves_the_quality_tier_in_charge()
    {
        var model = new SettingsModel(DefaultSettingDefs.All, new InMemoryFileStore());
        Assert.Null(GrassFadeRange.UserPosition(model.AppliedValue(GrassFadeRange.SettingId)));
        Assert.True(model.Set(GrassFadeRange.SettingId, SettingValue.Slider(0.25)));
        model.Apply();

        Assert.Equal(0.25, GrassFadeRange.UserPosition(model.AppliedValue(GrassFadeRange.SettingId)));
    }

    [Fact]
    public void Weapon_rumble_comes_from_the_weapon_record()
    {
        var reader = new FakeRecordReader();
        var scalars = reader.Add("000001:a.esm", "WEAP", "Gun").Scalars;
        scalars["WEAP\\RumbleLeftStrength"] = "0.5";
        scalars["WEAP\\RumbleRightStrength"] = "1.5";
        scalars["WEAP\\RumbleDuration"] = "0.25";

        Assert.Equal(new Rumble(0.5, 1, 0.25), Rumble.OfWeapon(reader, "000001:a.esm"));

        scalars["WEAP\\RumbleDuration"] = "0";
        Assert.Null(Rumble.OfWeapon(reader, "000001:a.esm"));
        Assert.Null(Rumble.From(0, 0, 1));
    }
}
}
