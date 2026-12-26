using System;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.MainMenuFlow;

public static class BootMedia
{
    public const string IntroSetting = "sIntroSequence:General";
    public const string MusicSetting = "sMainMenuMusic:General";
    public const string PlayMusicSetting = "bPlayMainMenuMusic:General";

    private const string DataPrefix = "Data/";

    public static bool MayPlay(bool launchAllowed, string displayServer) =>
        launchAllowed && !string.Equals(displayServer, "headless", StringComparison.Ordinal);

    public static string? IntroVideo() => EngineSettingDefaults.Text(IntroSetting);

    public static string? MenuMusic() =>
        EngineSettingDefaults.Whole(PlayMusicSetting) is { } play && play != 0
            ? SoundPath(EngineSettingDefaults.Text(MusicSetting))
            : null;

    private static string? SoundPath(string? setting)
    {
        if (setting is null) return null;
        var path = setting.Replace('\\', '/').TrimStart('/');
        if (path.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase)) path = path[DataPrefix.Length..];
        return path.Length > 0 ? path : null;
    }
}
