using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

[Collection("EngineSettingSource")]
public class BootMediaTests
{
    [Theory]
    [InlineData(true, "Windows", true)]
    [InlineData(true, "headless", false)]
    [InlineData(false, "Windows", false)]
    public void OnlyAnAllowedLaunchWithADisplayPlays(bool allowed, string display, bool expected) =>
        Assert.Equal(expected, BootMedia.MayPlay(allowed, display));

    [Theory]
    [InlineData(@"\Data\Music\Special\Track.xwm", "Music/Special/Track.xwm")]
    [InlineData(@"data\Music\Track.xwm", "Music/Track.xwm")]
    [InlineData("Music/Track.wav", "Music/Track.wav")]
    public void TheMenuTrackIsTheSettingAsADataRelativePath(string setting, string expected) =>
        With(name => name == BootMedia.PlayMusicSetting ? 1L : name == BootMedia.MusicSetting ? setting : null,
            () => Assert.Equal(expected, BootMedia.MenuMusic()));

    [Theory]
    [InlineData(0L)]
    [InlineData(null)]
    public void TheMenuIsSilentUnlessMusicIsSwitchedOn(object? play) =>
        With(name => name == BootMedia.PlayMusicSetting ? play : name == BootMedia.MusicSetting ? "Music/Track.xwm" : null,
            () => Assert.Null(BootMedia.MenuMusic()));

    [Fact]
    public void WithoutASettingSourceNothingIsNamed()
    {
        var previous = EngineSettingDefaults.Source;
        EngineSettingDefaults.Source = null;
        try
        {
            Assert.Null(BootMedia.IntroVideo());
            Assert.Null(BootMedia.MenuMusic());
        }
        finally { EngineSettingDefaults.Source = previous; }
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("[General]\r\nsIntroSequence=\r\n", null)]
    [InlineData("[General]\r\nsIntroSequence=Other.bk2\r\n", "Other.bk2")]
    [InlineData("[General]\r\nsIntroSequence=Other.bk2\r\n", "Other.bk2", false)]
    public void TheUserIniOverridesTheExeIntro(string custom, string? fromUser, bool hasExe = true)
    {
        const string exeDefault = "Exe.bk2";
        var previous = EngineSettingDefaults.Source;
        var game = Directory.CreateTempSubdirectory("boot-media-").FullName;
        var variables = new (string Name, string? Value)[]
        {
            (Fo4IniPaths.DirectoryVariable, game),
            (Fo4IniPaths.PrefsVariable, null),
            (Fo4IniPaths.GardenPrefsVariable, Path.Combine(game, Fo4IniPaths.GardenPrefsFileName)),
        };
        var saved = Array.ConvertAll(variables, variable => Environment.GetEnvironmentVariable(variable.Name));
        try
        {
            if (hasExe) File.WriteAllText(Path.Combine(game, "Fallout4.exe"), string.Empty);
            File.WriteAllText(Path.Combine(game, "Fallout4Custom.ini"), custom);
            foreach (var (name, value) in variables) Environment.SetEnvironmentVariable(name, value);
            EngineSettingDefaults.UseGame(new[] { Path.Combine(game, "Data") },
                _ => name => name == BootMedia.IntroSetting ? exeDefault : null);

            Assert.Equal(custom.Length == 0 ? exeDefault : fromUser, BootMedia.IntroVideo());
        }
        finally
        {
            for (var i = 0; i < variables.Length; i++) Environment.SetEnvironmentVariable(variables[i].Name, saved[i]);
            EngineSettingDefaults.Source = previous;
            Directory.Delete(game, true);
        }
    }

    private static void With(Func<string, object?> source, Action check)
    {
        var previous = EngineSettingDefaults.Source;
        EngineSettingDefaults.Source = source;
        try { check(); }
        finally { EngineSettingDefaults.Source = previous; }
    }
}
