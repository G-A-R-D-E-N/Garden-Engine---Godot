using System.Diagnostics;

namespace OpenCommonwealth.Launcher;

internal static class RadicleBuilder
{
    internal static bool Build(
        string projectDir,
        Action<string> log,
        Func<string?>? findCmake = null,
        Func<string, string, string, Action<string>, int>? runProcess = null,
        Func<string, Action<string>, bool>? tryDownloadPrebuilt = null)
    {
        _ = findCmake;
        _ = runProcess;

        bool loggedError = false;
        void LogAndTrack(string message)
        {
            if (message.StartsWith("[X]", StringComparison.Ordinal))
                loggedError = true;
            log(message);
        }

        Func<string, Action<string>, bool> prebuilt = tryDownloadPrebuilt
            ?? ((dir, l) => RadiclePrebuiltDownloader.TryDownload(dir, l));
        if (prebuilt(projectDir, LogAndTrack))
            return true;

        if (!loggedError)
        {
            string radicleDir = Path.Combine(projectDir, "native", "radicle");
            string? commit = RadiclePrebuiltDownloader.ReadPinnedCommit(radicleDir);
            string releaseHint = commit is not null
                ? $" ({RadiclePrebuiltDownloader.ReleaseTagForCommit(commit)})"
                : "";
            log($"[X] Pinned prebuilt Radicle release{releaseHint} is missing or could not be downloaded from {RadiclePrebuiltDownloader.ReleasesRepo}. DevLauncher does not compile Radicle locally.");
        }
        return false;
    }

    internal static void TouchNativeLibraryTimestamp(string radicleDir, Action<string> log)
    {
        string libName = OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so";
        string libPath = Path.Combine(radicleDir, "bin", libName);
        if (!File.Exists(libPath)) return;
        try
        {
            File.SetLastWriteTimeUtc(libPath, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[!] Could not update timestamp on {libPath}: {ex.Message}");
            Trace.WriteLine($"[GardenLauncher] Failed to update timestamp on {libPath}: {ex.Message}");
        }
    }
}
