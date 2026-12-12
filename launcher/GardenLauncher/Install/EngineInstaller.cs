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

    internal static string? Download(string root, string engineCfg, ref string engineDir, Action<string> log, bool requirePackages = true)
    {
        string? pinnedTag = EngineReleases.PinnedReleaseTag(root);
        string? pinnedSdk = VerifiedCheckoutSdk(root, pinnedTag, EngineReleases.PinnedSdkVersion(root), EngineReleases.WorkingTreeSdkVersion(root), FindEngine(engineCfg, engineDir), requirePackages, log);
        var release = EngineReleases.Resolve(EngineReleases.Project, pinnedTag, pinnedSdk, out string? error);
        if (release is null)
        {
            log($"[X] Couldn't read the Garden Godot release from GitHub ({EngineReleases.Project}): {error}");
            log("    Releases are published by CI on every green engine tag build of the godot repo;");
            log("    if none exist yet, ask a maintainer to run it.");
            return null;
        }
        return requirePackages
            ? InstallRelease(release, engineCfg, ref engineDir, log)
            : InstallCompatibleRelease(release, pinnedSdk, engineCfg, ref engineDir, log, "Pinned release");
    }

    internal static string? DownloadLatest(string root, string engineCfg, ref string engineDir, Action<string> log, EngineReleases.Release? latest = null)
    {
        string? error = null;
        latest ??= EngineReleases.Latest(EngineReleases.Project, out error);
        if (latest is null)
        {
            log($"[X] Couldn't read the latest Garden Godot release from GitHub ({EngineReleases.Project}): {error}");
            return null;
        }
        string? workingSdk = EngineReleases.WorkingTreeSdkVersion(root);
        string? baselineSdk = VerifiedCheckoutSdk(root, EngineReleases.PinnedReleaseTag(root), EngineReleases.PinnedSdkVersion(root), workingSdk, FindEngine(engineCfg, engineDir), false, log);
        string? csprojBaseline = workingSdk is not null && baselineSdk is not null && EngineReleases.IsNewerSdk(workingSdk, baselineSdk) ? workingSdk : baselineSdk ?? workingSdk;
        string? exe = InstallCompatibleRelease(latest, csprojBaseline, engineCfg, ref engineDir, log, "Latest release");
        if (exe is null) return null;
        string? syncError = SyncCheckoutNugetAndPin(root, exe, latest.Tag, latest.SdkVersion, log);
        if (syncError is not null) log("[!] Engine installed, but the checkout pins were not updated: " + syncError);
        return exe;
    }

    static string? VerifiedCheckoutSdk(string root, string? pinnedTag, string? committedSdk, string? workingSdk, string? existing, bool requirePackages, Action<string> log)
    {
        bool syncedOnDisk = workingSdk is not null
            && !string.Equals(workingSdk, committedSdk, StringComparison.OrdinalIgnoreCase)
            && IsCheckoutSyncedOnDisk(root, pinnedTag, workingSdk, existing, requirePackages);
        if (!syncedOnDisk && existing is null && workingSdk is not null && !string.Equals(workingSdk, committedSdk, StringComparison.OrdinalIgnoreCase))
            log($"[!] Ignoring uncommitted SDK {workingSdk} without an installed engine marker; resolving committed SDK.");
        return syncedOnDisk ? workingSdk : committedSdk ?? (existing is not null ? workingSdk : null);
    }

    static string? InstallCompatibleRelease(EngineReleases.Release release, string? baselineSdk, string engineCfg, ref string engineDir, Action<string> log, string label)
    {
        if (baselineSdk is not null && release.SdkVersion is not null && !IsCompatibleSdk(release.SdkVersion, baselineSdk, out string? preCheckReason))
        {
            log($"[X] {label} {release.Tag} (.NET SDK {release.SdkVersion}) {preCheckReason}; update refused.");
            return null;
        }
        return InstallRelease(release, engineCfg, ref engineDir, log, staging => ValidateStagedSdk(staging, release.Tag, baselineSdk, log, label));
    }

    internal static bool ValidateStagedSdk(string staging, string tag, string? baselineSdk, Action<string> log, string label = "Release")
    {
        if (baselineSdk is null) return true;
        string? stagedSdk = InstalledSdkVersion(Path.Combine(staging, EngineLocator.EngineExe), null);
        if (stagedSdk is null || IsCompatibleSdk(stagedSdk, baselineSdk, out string? stagedReason)) return true;
        log($"[X] {label} {tag} (.NET SDK {stagedSdk}) {stagedReason}; update refused.");
        return false;
    }

    static bool IsCompatibleSdk(string candidate, string baseline, out string? reason)
    {
        if (EngineReleases.IsDowngrade(candidate, baseline))
        {
            reason = $"would downgrade checkout .NET SDK {baseline}";
            return false;
        }
        if (!string.Equals(candidate, baseline, StringComparison.OrdinalIgnoreCase) && EngineReleases.CompareSdk(candidate, baseline) is null)
        {
            reason = $"cannot be compared with checkout .NET SDK {baseline}";
            return false;
        }
        reason = null;
        return true;
    }

    static string? InstallRelease(EngineReleases.Release release, string engineCfg, ref string engineDir, Action<string> log, Func<string, bool>? validateExtracted = null)
    {
        log($"Selected engine release: {release.Tag}");

        string? dest = EngineInstaller.ResolveDestination(engineDir, out string? destError);
        if (dest is null) { log("[X] " + destError); return null; }
        engineDir = dest;
        if (!FetchEngine(release, engineDir, log, validateExtracted)) return null;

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

    internal enum SyncState { NotSynced, Synced, Downgrade, MissingPackages }

    static readonly string[] SdkPackageIds = { "Godot.NET.Sdk", "Godot.SourceGenerators", "GodotSharp", "GodotSharpEditor" };

    static string NugetDir(string root) => Path.Combine(root, "nuget", "godot-double-precision");

    static bool IsCheckoutSyncedOnDisk(string root, string? pinnedTag, string workingSdk, string? existingExe, bool requirePackages = true)
    {
        if (string.IsNullOrWhiteSpace(pinnedTag) || existingExe is null) return false;
        string? committedTag = EngineReleases.CommittedReleaseTag(root);
        if (committedTag is not null && string.Equals(committedTag, pinnedTag, StringComparison.OrdinalIgnoreCase)) return false;
        string? installedTag = LauncherProcess.ReadFirstLine(Path.Combine(Path.GetDirectoryName(existingExe)!, ReleaseMarker));
        if (installedTag is null || !string.Equals(installedTag, pinnedTag, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(InstalledSdkVersion(existingExe, workingSdk), workingSdk, StringComparison.OrdinalIgnoreCase)) return false;
        if (!requirePackages) return true;
        string dir = NugetDir(root);
        return SdkPackageIds.All(id => File.Exists(Path.Combine(dir, $"{id}.{workingSdk}.nupkg")));
    }

    internal static SyncState CheckoutSyncState(string root, string godotExe, string? committedSdk, string? workingSdk)
    {
        if (workingSdk is null || committedSdk is null || string.Equals(workingSdk, committedSdk, StringComparison.OrdinalIgnoreCase)) return SyncState.NotSynced;
        string? installedTag = LauncherProcess.ReadFirstLine(Path.Combine(Path.GetDirectoryName(godotExe)!, ReleaseMarker));
        string? pinnedTag = EngineReleases.PinnedReleaseTag(root);
        if (installedTag is null || pinnedTag is null || !string.Equals(installedTag, pinnedTag, StringComparison.OrdinalIgnoreCase)) return SyncState.NotSynced;
        string? committedTag = EngineReleases.CommittedReleaseTag(root);
        if (committedTag is not null && string.Equals(committedTag, pinnedTag, StringComparison.OrdinalIgnoreCase)) return SyncState.NotSynced;
        if (!string.Equals(InstalledSdkVersion(godotExe, workingSdk), workingSdk, StringComparison.OrdinalIgnoreCase)) return SyncState.NotSynced;
        if (!IsCompatibleSdk(workingSdk, committedSdk, out _)) return SyncState.Downgrade;
        string dir = NugetDir(root);
        return SdkPackageIds.All(id => File.Exists(Path.Combine(dir, $"{id}.{workingSdk}.nupkg"))) ? SyncState.Synced : SyncState.MissingPackages;
    }

    internal static string? SyncCheckoutNugetAndPin(string root, string godotExe, string releaseTag, string? sdkVersion, Action<string> log)
    {
        var staged = new List<(string Temp, string Target)>();
        var backedUp = new List<(string Target, string? Backup)>();
        try
        {
            if (string.IsNullOrWhiteSpace(root) || !File.Exists(Path.Combine(root, "OpenCommonwealth.csproj"))) return "no OpenCommonwealth.csproj in the checkout";
            string? sdk = string.IsNullOrWhiteSpace(sdkVersion) ? InstalledSdkVersion(godotExe, null) : sdkVersion;
            if (sdk is null) return "couldn't tell which .NET SDK the engine ships";
            string source = Path.Combine(Path.GetDirectoryName(godotExe)!, "GodotSharp", "Tools", "nupkgs");
            var wanted = SdkPackageIds.Select(id => $"{id}.{sdk}.nupkg").ToList();
            string? missing = wanted.FirstOrDefault(n => !File.Exists(Path.Combine(source, n)));
            if (missing is not null) return $"the engine has no {missing} in {source}";

            string dest = NugetDir(root);
            RecoverOrphanedSyncArtifacts(root, dest);
            string csproj = Path.Combine(root, "OpenCommonwealth.csproj");
            byte[] prevCsproj = File.ReadAllBytes(csproj);
            bool bom = prevCsproj.Length >= 3 && prevCsproj[0] == 0xEF && prevCsproj[1] == 0xBB && prevCsproj[2] == 0xBF;
            string text = System.Text.Encoding.UTF8.GetString(prevCsproj, bom ? 3 : 0, prevCsproj.Length - (bom ? 3 : 0));
            var sdkAttr = System.Text.RegularExpressions.Regex.Match(text, @"(<Project\s+Sdk\s*=\s*[""']Godot\.NET\.Sdk/)[^""']+");
            if (!sdkAttr.Success) return "OpenCommonwealth.csproj has no Godot.NET.Sdk version to update";
            string existingSdk = sdkAttr.Groups[0].Value[sdkAttr.Groups[1].Value.Length..];
            if (!IsCompatibleSdk(sdk, existingSdk, out string? reason)) return $"release {releaseTag} (.NET SDK {sdk}) {reason}";

            Directory.CreateDirectory(dest);
            string token = Guid.NewGuid().ToString("N");
            foreach (string name in wanted)
            {
                string target = Path.Combine(dest, name);
                string temp = $"{target}.{token}.tmp";
                staged.Add((temp, target));
                File.Copy(Path.Combine(source, name), temp, true);
            }
            string releaseFile = Path.Combine(dest, "ENGINE_RELEASE");
            string releaseTemp = $"{releaseFile}.{token}.tmp";
            staged.Add((releaseTemp, releaseFile));
            File.WriteAllText(releaseTemp, releaseTag + "\n");

            string updated = text.Remove(sdkAttr.Index, sdkAttr.Length).Insert(sdkAttr.Index, sdkAttr.Groups[1].Value + sdk);
            string csprojTemp = $"{csproj}.{token}.tmp";
            staged.Add((csprojTemp, csproj));
            File.WriteAllText(csprojTemp, updated, new System.Text.UTF8Encoding(bom));

            foreach (var (temp, target) in staged)
            {
                string? backup = null;
                if (File.Exists(target))
                {
                    backup = $"{target}.{token}.bak";
                    File.Move(target, backup, true);
                }
                backedUp.Add((target, backup));
                File.Move(temp, target, true);
            }

            CleanupBackups(backedUp);
            log($"Checkout synced to {releaseTag} (.NET SDK {sdk}).");
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string? rollbackError = RollbackSync(backedUp);
            return rollbackError is null ? ex.Message : $"{ex.Message} (rollback failed: {rollbackError})";
        }
        finally
        {
            CleanupTemps(staged);
        }
    }

    internal static string? RollbackSync(List<(string Target, string? Backup)> backedUp)
    {
        string? firstError = null;
        for (int i = backedUp.Count - 1; i >= 0; i--)
        {
            var (target, backup) = backedUp[i];
            RunIoBestEffort(() =>
            {
                if (File.Exists(target)) File.Delete(target);
                if (backup is not null && File.Exists(backup)) File.Move(backup, target, true);
            }, ref firstError);
        }
        return firstError;
    }

    static void CleanupTemps(List<(string Temp, string Target)> staged)
    {
        string? ignored = null;
        foreach (var (temp, _) in staged)
            RunIoBestEffort(() => { if (File.Exists(temp)) File.Delete(temp); }, ref ignored);
    }

    static void CleanupBackups(List<(string Target, string? Backup)> backedUp)
    {
        string? ignored = null;
        foreach (var (_, backup) in backedUp)
            if (backup is not null) RunIoBestEffort(() => { if (File.Exists(backup)) File.Delete(backup); }, ref ignored);
    }

    static void RecoverOrphanedSyncArtifacts(string root, string dest)
    {
        string? ignored = null;
        RecoverDirectory(root, "OpenCommonwealth.csproj.", ref ignored);
        if (Directory.Exists(dest)) RecoverDirectory(dest, "", ref ignored);
    }

    static void RecoverDirectory(string dir, string prefix, ref string? ignored)
    {
        string? enumErr = null;
        RunIoBestEffort(() =>
        {
            foreach (string path in Directory.EnumerateFiles(dir, prefix + "*"))
            {
                string name = Path.GetFileName(path);
                if (HasSyncSuffix(name, ".tmp", out _)) RunIoBestEffort(() => File.Delete(path), ref enumErr);
                else if (HasSyncSuffix(name, ".bak", out string? targetName))
                {
                    string target = Path.Combine(dir, targetName!);
                    if (!Directory.Exists(target)) RunIoBestEffort(() => File.Move(path, target, true), ref enumErr);
                }
            }
        }, ref enumErr);
        ignored ??= enumErr;
    }

    static bool HasSyncSuffix(string name, string ext, out string? targetName)
    {
        targetName = null;
        int min = 1 + 32 + ext.Length;
        if (name.Length <= min || !name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return false;
        int tokenStart = name.Length - ext.Length - 32;
        if (name[tokenStart - 1] != '.') return false;
        for (int i = tokenStart; i < tokenStart + 32; i++)
            if (!Uri.IsHexDigit(name[i])) return false;
        targetName = name[..(tokenStart - 1)];
        return true;
    }

    static void RunIoBestEffort(Action action, ref string? firstError)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            firstError ??= ex.Message;
            System.Diagnostics.Trace.WriteLine("GardenLauncher: sync cleanup failed: " + ex.Message);
        }
    }

    internal static bool FetchEngine(EngineReleases.Release release, string dir, Action<string> log, Func<string, bool>? validateExtracted = null)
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
            if (validateExtracted is not null && !validateExtracted(staging)) return false;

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
