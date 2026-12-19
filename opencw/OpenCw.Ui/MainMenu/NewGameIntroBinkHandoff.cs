using System;
using System.IO;

namespace OpenCommonwealth.Services.Ui.MainMenuFlow;

public static class NewGameIntroBinkHandoff
{
    private static readonly object Gate = new();
    private static string? _playedIntroVideoPath;

    public static bool HasPendingIntroDedupe
    {
        get
        {
            lock (Gate)
                return _playedIntroVideoPath is not null;
        }
    }

    public static void RecordPlayed(string? videoPath = null)
    {
        lock (Gate)
        {
            _playedIntroVideoPath = string.IsNullOrWhiteSpace(videoPath)
                ? BinkMediaLocator.IntroRelativePath
                : NormalizePath(videoPath);
        }
    }

    public static void Clear()
    {
        lock (Gate)
            _playedIntroVideoPath = null;
    }

    public static bool TryConsumeDuplicate(string? requestedFileName, string? resolvedVideoPath = null, bool isNewGameBink = false)
    {
        lock (Gate)
        {
            if (_playedIntroVideoPath is null)
                return false;

            if (!MatchesIntro(_playedIntroVideoPath, requestedFileName, resolvedVideoPath, isNewGameBink))
                return false;

            _playedIntroVideoPath = null;
            return true;
        }
    }

    private static bool MatchesIntro(string playedVideoPath, string? requestedFileName, string? resolvedVideoPath, bool isNewGameBink)
    {
        var relative = BinkMediaLocator.ScriptVideoRelativePath(requestedFileName);
        if (string.Equals(relative, BinkMediaLocator.IntroRelativePath, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(resolvedVideoPath)
            && string.Equals(NormalizePath(resolvedVideoPath), playedVideoPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return isNewGameBink
            && relative is not null
            && relative.EndsWith("/Intro.bk2", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string path)
    {
        var trimmed = path.Trim().Replace('\\', '/');
        try
        {
            return Path.GetFullPath(trimmed).Replace('\\', '/');
        }
        catch (Exception)
        {
            return trimmed;
        }
    }
}
