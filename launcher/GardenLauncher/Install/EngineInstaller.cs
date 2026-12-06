namespace OpenCommonwealth.Launcher;

internal static class EngineInstaller
{
    internal const string NestedName = "GardenGodot";
    internal const string ReleaseMarker = ".engine-release";
    internal static readonly string ReleaseAsset = OperatingSystem.IsWindows()
        ? "godot-4.8.0-dev-double-mono-win64.zip"
        : "godot-4.8.0-dev-double-mono-linux64.zip";

    internal static bool Owned(string dir) =>
        !Directory.Exists(dir)
        || !Directory.EnumerateFileSystemEntries(dir).Any()
        || File.Exists(Path.Combine(dir, ReleaseMarker))
        || File.Exists(Path.Combine(dir, ".installed-from"));

    internal static string? ResolveDestination(string dir, out string? error)
    {
        error = null;
        if (Owned(dir)) return dir;
        string nested = Path.Combine(dir, NestedName);
        if (Owned(nested)) return nested;
        error = $"{nested} already exists and isn't a Garden engine install; choose another folder.";
        return null;
    }

    internal static string UniqueSibling(string dir, string kind)
    {
        string basePath = dir.TrimEnd('\\', '/');
        string candidate;
        do candidate = $"{basePath}.{kind}-{Guid.NewGuid():N}";
        while (Directory.Exists(candidate) || File.Exists(candidate));
        return candidate;
    }

    internal static string? Swap(string staging, string dest, Action<string>? log = null)
    {
        if (!Owned(dest)) return $"{dest} isn't a Garden engine install, so it was left alone.";
        string? previous = null;
        try
        {
            if (Directory.Exists(dest))
            {
                if (Directory.EnumerateFileSystemEntries(dest).Any())
                {
                    previous = UniqueSibling(dest, "previous");
                    Directory.Move(dest, previous);
                }
                else Directory.Delete(dest);
            }
            Directory.Move(staging, dest);
        }
        catch (Exception ex)
        {
            if (previous is not null && Directory.Exists(previous))
            {
                if (Directory.Exists(dest) || File.Exists(dest)) return $"couldn't swap in the new engine: {ex.Message}. Previous engine remains at {previous}; restore it manually.";
                try { Directory.Move(previous, dest); }
                catch (Exception rollback) { return $"couldn't swap in the new engine: {ex.Message}. Previous engine remains at {previous}; restore it manually: {rollback.Message}"; }
            }
            return "couldn't swap in the new engine (is the editor still running?): " + ex.Message;
        }
        if (previous is not null) try { Directory.Delete(previous, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { (log ?? (m => System.Diagnostics.Trace.WriteLine("GardenLauncher: " + m)))($"[!] The new engine is installed, but the old one couldn't be removed from {previous}: {ex.Message}"); }
        return null;
    }

    internal static string? FindEngine(string engineCfg, string engineDir0)
    {
        string? env = Environment.GetEnvironmentVariable("OC_GODOT")?.Trim().Trim('"');
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
        string? saved = LauncherProcess.ReadFirstLine(engineCfg);
        if (saved is not null && File.Exists(saved)) return saved;
        string local = Path.Combine(engineDir0, EngineLocator.EngineExe);
        return File.Exists(local) ? local : null;
    }

    internal static string? InstalledSdkVersion(string godot, string? want)
    {
        try
        {
            string dir = Path.Combine(Path.GetDirectoryName(godot)!, "GodotSharp", "Tools", "nupkgs");
            var found = Directory.EnumerateFiles(dir, "Godot.NET.Sdk.*.nupkg")
                .Select(p => Path.GetFileName(p)["Godot.NET.Sdk.".Length..^".nupkg".Length]).ToList();
            return found.Contains(want ?? "") ? want : found.FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static string? Download(string root, string engineCfg, ref string engineDir, Action<string> log)
    {
        string? pinnedTag = EngineReleases.PinnedReleaseTag(root);
        string? pinnedSdk = EngineReleases.PinnedSdkVersion(root);
        var release = EngineReleases.Resolve(EngineReleases.Project, pinnedTag, pinnedSdk, out string? error);
        if (release is null)
        {
            log($"[X] Couldn't read the Garden Godot release from GitHub ({EngineReleases.Project}): {error}");
            log("    Releases are published by CI on every green engine tag build of the godot repo;");
            log("    if none exist yet, ask a maintainer to run it.");
            return null;
        }
        log($"Selected engine release: {release.Tag}");

        string? dest = EngineInstaller.ResolveDestination(engineDir, out string? destError);
        if (dest is null) { log("[X] " + destError); return null; }
        engineDir = dest;
        if (!FetchEngine(release, engineDir, log)) return null;

        string exe = Path.Combine(engineDir, EngineLocator.EngineExe);
        if (File.Exists(exe))
        {
            if (!OperatingSystem.IsWindows()) LauncherProcess.MakeExecutable(exe);
            LauncherProcess.Save(engineCfg, exe);
            return exe;
        }
        log($"[X] {ReleaseAsset} unpacked but has no {EngineLocator.EngineExe} in it.");
        return null;
    }

    internal static bool FetchEngine(EngineReleases.Release release, string dir, Action<string> log)
    {
        string staging = UniqueSibling(dir, "staging");
        try { Directory.CreateDirectory(staging); }
        catch (Exception ex) { log("[X] Couldn't prepare the staging folder: " + ex.Message); return false; }

        bool swapped = false;
        try
        {
            string zip = Path.Combine(staging, ReleaseAsset);
            string? error = EngineReleases.Download(release, ReleaseAsset, zip);
            if (error is not null) { log($"[X] Download failed: {error}"); return false; }
            log("Extracting…");
            if (!LauncherProcess.Extract(zip, staging)) { log($"[X] Could not unzip {ReleaseAsset}."); return false; }
            LauncherProcess.TryDelete(zip);
            if (!File.Exists(Path.Combine(staging, EngineLocator.EngineExe))) { log($"[X] {ReleaseAsset} unpacked but has no {EngineLocator.EngineExe} in it."); return false; }
            File.WriteAllText(Path.Combine(staging, ReleaseMarker), release.Tag + Environment.NewLine);

            string? swapError = Swap(staging, dir, log);
            if (swapError is not null) { log("[X] " + swapError); return false; }
            swapped = true;
            return true;
        }
        catch (Exception ex) { log("[X] Engine install failed: " + ex.Message); return false; }
        finally
        {
            if (!swapped)
            {
                try { Directory.Delete(staging, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine("GardenLauncher: couldn't remove the staging folder: " + ex.Message); }
            }
        }
    }
}
