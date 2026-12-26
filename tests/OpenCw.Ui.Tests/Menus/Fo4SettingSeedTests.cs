using OpenCommonwealth.Services.Ui.Settings;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class Fo4SettingSeedTests
{
    private static Func<string, object?> Game(params (string Name, object Value)[] values) =>
        name => values.FirstOrDefault(entry => entry.Name == name).Value;

    private static SettingsModel Model(InMemoryFileStore store) => new(DefaultSettingDefs.All, store);

    [Fact]
    public void UnstoredOptionsStartFromTheGameValues()
    {
        var model = Model(new InMemoryFileStore());

        model.SeedFromGame(Game(("iDifficulty:GamePlay", 6L), ("bGamePadRumble:Controls", 0L),
            ("fAutosaveEveryXMins:SaveGame", 15.0), ("bDisableAutoSave:SaveGame", 1L), ("bSaveOnWait:MainMenu", 0L)));

        Assert.Equal("survival", model.AppliedValue("gameplay.difficulty").Text);
        Assert.False(model.Value("controls.vibration").Flag);
        Assert.Equal("15", model.AppliedValue("gameplay.autosave_interval").Text);
        Assert.False(model.AppliedValue("gameplay.autosave").Flag);
        Assert.False(model.AppliedValue("gameplay.save_on_wait").Flag);
        Assert.False(model.IsDirty());
    }

    [Fact]
    public void StoredChoiceWinsAndUntouchedGameValuesAreNotWritten()
    {
        var store = new InMemoryFileStore();
        var first = Model(store);
        first.SeedFromGame(Game(("bGamePadRumble:Controls", 0L), ("iDifficulty:GamePlay", 0L)));
        first.Set("gameplay.difficulty", SettingValue.Choice("hard"));
        first.Apply();

        var second = Model(store);
        second.SeedFromGame(Game(("bGamePadRumble:Controls", 1L), ("iDifficulty:GamePlay", 1L), ("bGeneralSubtitles:Interface", 0L)));

        Assert.Equal("hard", second.AppliedValue("gameplay.difficulty").Text);
        Assert.True(second.AppliedValue("controls.vibration").Flag);
        Assert.False(second.AppliedValue("display.general_subtitles").Flag);
        Assert.DoesNotContain("controls.vibration", store.Files[SettingsModel.FileName]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GameValuesReadDuringADisplayRevertCountdownAreSeeded(bool keep)
    {
        var store = new InMemoryFileStore();
        var first = Model(store);
        first.Set("display.mode", SettingValue.Choice("fullscreen"));
        first.Apply();
        first.KeepChanges();

        var model = Model(store);
        model.ResetToDefaults(SettingCategory.Display);
        model.Apply();
        Assert.True(model.RevertPending);

        model.SeedFromGame(Game(("bGamePadRumble:Controls", 0L)));
        if (keep) model.KeepChanges();
        else model.RevertRisky();

        Assert.False(model.AppliedValue("controls.vibration").Flag);
        Assert.False(model.Value("controls.vibration").Flag);
        Assert.Equal(keep ? "borderless" : "fullscreen", model.AppliedValue("display.mode").Text);
        Assert.DoesNotContain("controls.vibration", store.Files[SettingsModel.FileName]);
    }

    [Fact]
    public void InvertLookIsLeftToTheGameSettingsStore()
    {
        var model = Model(new InMemoryFileStore());

        var changed = model.SeedFromGame(Game(("bInvertYValues:Controls", 1L)));

        Assert.Empty(changed);
        Assert.False(model.AppliedValue("controls.invert_y").Flag);
    }

    [Fact]
    public void ValuesTheMenuCannotShowKeepTheMenuDefault()
    {
        var model = Model(new InMemoryFileStore());

        var changed = model.SeedFromGame(Game(("iDifficulty:GamePlay", 9L), ("fAutosaveEveryXMins:SaveGame", 7.0)));

        Assert.Empty(changed);
        Assert.Equal("normal", model.AppliedValue("gameplay.difficulty").Text);
        Assert.Equal("10", model.AppliedValue("gameplay.autosave_interval").Text);
    }
}

}
