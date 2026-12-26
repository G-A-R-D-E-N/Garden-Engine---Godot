using OpenCommonwealth.Services.Ui.Settings;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class VibrationSettingTests
{
    [Theory]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":1,\"values\":{\"controls.vibration\":\"no\"}}")]
    public void Unreadable_vibration_setting_loads_as_off(string text)
    {
        var store = new InMemoryFileStore();
        store.Files[SettingsModel.FileName] = text;

        var model = new SettingsModel(DefaultSettingDefs.All, store);
        model.SeedFromGame(key => key == "bGamePadRumble:Controls" ? 1L : null);

        Assert.False(model.AppliedValue("controls.vibration").Flag);
    }

    [Fact]
    public void Missing_settings_file_keeps_vibration_on()
    {
        Assert.True(new SettingsModel(DefaultSettingDefs.All, new InMemoryFileStore()).AppliedValue("controls.vibration").Flag);
    }
}
