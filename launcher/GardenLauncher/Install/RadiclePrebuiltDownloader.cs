using System.Diagnostics;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using LibGit2Sharp;

namespace OpenCommonwealth.Launcher;

internal sealed record RadiclePrebuiltOptions
{
    public bool? IsWindows { get; init; }
    public Func<string, string?>? GetEnvironmentVariable { get; init; }
    public HttpMessageHandler? HttpHandler { get; init; }
    public Func<string?>? GetAuthToken { get; init; }
    public Func<string, string, Action<string>, bool>? EnsureSourceCheckout { get; init; }
    public Func<string, string, Action<string>, bool>? VerifyInstalled { get; init; }
    public Func<string, string, string, Action<string>, int>? RunProcess { get; init; }
}

internal static class RadiclePrebuiltDownloader
{
    internal const string ReleasesRepo = RadicleReleaseClient.ReleasesRepo;
    internal const string GardenToolsRepoUrl = "https://github.com/G-A-R-D-E-N/GardenTools.git";
    internal const string ForceBuildEnvVar = "GARDEN_RADICLE_FORCE_BUILD";
    internal const string CommitStampFileName = "radicle.commit";

    private static readonly Regex RadicleCommitPattern = new(
        @"set\s*\(\s*RADICLE_COMMIT\s+""?([0-9a-fA-F]{10,40})""?\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static string? ParseRadicleCommit(string cmakeListsContent)
    {
        if (string.IsNullOrWhiteSpace(cmakeListsContent)) return null;
        Match m = RadicleCommitPattern.Match(cmakeListsContent);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    internal static string? ReadPinnedCommit(string radicleDir)
    {
        string cmakePath = Path.Combine(radicleDir, "CMakeLists.txt");
        if (!File.Exists(cmakePath)) return null;
        try
        {
            return ParseRadicleCommit(File.ReadAllText(cmakePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"[GardenLauncher] Could not read {cmakePath}: {ex.Message}");
            return null;
        }
    }

    internal static string CommitStampPath(string radicleDir) =>
        Path.Combine(radicleDir, "bin", CommitStampFileName);

    internal static void WriteCommitStamp(string radicleDir, string commit)
    {
        string binDir = Path.Combine(radicleDir, "bin");
        Directory.CreateDirectory(binDir);
        File.WriteAllText(CommitStampPath(radicleDir), commit.Trim().ToLowerInvariant() + "\n", new UTF8Encoding(false));
    }

    internal static string? ReadCommitStamp(string radicleDir)
    {
        string stampPath = CommitStampPath(radicleDir);
        if (!File.Exists(stampPath)) return null;
        try
        {
            string raw = File.ReadAllText(stampPath).Trim().ToLowerInvariant();
            return raw.Length >= 10 ? raw : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"[GardenLauncher] Could not read {stampPath}: {ex.Message}");
            return null;
        }
    }

    internal static string ReleaseTagForCommit(string commit) =>
        $"radicle-{commit[..Math.Min(10, commit.Length)].ToLowerInvariant()}";

    internal static string AssetName(bool isWindows) =>
        isWindows ? "radicle-win64.zip" : "radicle-linux64.zip";

    internal static string NativeLibraryName(bool isWindows) =>
        isWindows ? "radicle.dll" : "libradicle.so";

    internal static bool TryDownload(
        string projectDir,
        Action<string> log,
        RadiclePrebuiltOptions? options = null)
    {
        string radicleDir = Path.Combine(projectDir, "native", "radicle");
        string? commit = ReadPinnedCommit(radicleDir);
        if (commit is null)
        {
            log("[X] Could not read pinned RADICLE_COMMIT from native/radicle/CMakeLists.txt.");
            return false;
        }

        if (options?.IsWindows is null && !OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
        {
            log("[X] No prebuilt Radicle release is available for this platform.");
            return false;
        }

        string shortSha = commit[..Math.Min(10, commit.Length)];
        string tag = ReleaseTagForCommit(commit);
        Func<string, string?> getEnv = options?.GetEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        if (string.Equals(getEnv(ForceBuildEnvVar)?.Trim(), "1", StringComparison.Ordinal))
        {
            log($"[!] {ForceBuildEnvVar}=1 is ignored because DevLauncher does not compile Radicle locally; downloading pinned prebuilt release {tag}.");
        }

        if (ShouldSkipPrebuilt(radicleDir, commit, options, out string? skipReason))
        {
            log($"[X] Cannot install prebuilt Radicle ({skipReason}). Clean or move native/radicle/src before updating. DevLauncher does not compile Radicle locally.");
            return false;
        }

        bool isWindows = options?.IsWindows ?? OperatingSystem.IsWindows();
        string assetName = AssetName(isWindows);
        string libName = NativeLibraryName(isWindows);

        string stagingDir = Path.Combine(Path.GetTempPath(), $"garden-radicle-{Guid.NewGuid():N}");
        BinInstallBackup? backup = null;
        bool committed = false;
        try
        {
            Directory.CreateDirectory(stagingDir);
            string zipPath = Path.Combine(stagingDir, assetName);
            string resolvedTag = tag;
            if (!RadicleReleaseClient.TryFetchReleaseArchive(tag, assetName, zipPath, options, out string? fetchError))
            {
                string fullTag = $"radicle-{commit.ToLowerInvariant()}";
                if (string.Equals(fetchError, "release not found", StringComparison.Ordinal) &&
                    !string.Equals(fullTag, tag, StringComparison.Ordinal) &&
                    RadicleReleaseClient.TryFetchReleaseArchive(fullTag, assetName, zipPath, options, out _))
                {
                    resolvedTag = fullTag;
                }
                else
                {
                    log($"[X] Pinned prebuilt Radicle release {tag} is missing or unavailable from {ReleasesRepo} ({fetchError}).");
                    return false;
                }
            }

            backup = CaptureBinBackup(radicleDir, libName, stagingDir);
            if (!ExtractNativeLibrary(zipPath, stagingDir, radicleDir, libName, out string? extractError))
            {
                log($"[X] Prebuilt Radicle archive for {shortSha} could not be unpacked ({extractError}).");
                return false;
            }

            string srcDir = Path.Combine(radicleDir, "src");
            Func<string, string, Action<string>, bool> ensureSource = options?.EnsureSourceCheckout
                ?? ((dir, sha, l) => EnsureRadicleSourceAtCommit(dir, sha, l, RadicleReleaseClient.ResolveToken(options), options?.RunProcess));
            if (!ensureSource(srcDir, commit, log))
            {
                log($"[X] Could not prepare Radicle source at {shortSha}.");
                return false;
            }

            WriteRadicleProps(radicleDir, srcDir);
            WriteCommitStamp(radicleDir, commit);
            RadicleBuilder.TouchNativeLibraryTimestamp(radicleDir, log);

            Func<string, string, Action<string>, bool> verify = options?.VerifyInstalled ?? VerifyInstalledRadicle;
            if (!verify(projectDir, radicleDir, log))
            {
                log($"[X] Prebuilt Radicle for {shortSha} failed ABI verification.");
                return false;
            }

            committed = true;
            log($"Prebuilt Radicle ({resolvedTag}) installed and verified.");
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log($"[X] Prebuilt Radicle download for {shortSha} failed ({ex.Message}).");
            return false;
        }
        finally
        {
            if (!committed && backup is not null)
                RestoreBinBackup(backup);
            TryDeleteDirectory(stagingDir);
        }
    }

    internal static bool ShouldSkipPrebuilt(
        string radicleDir,
        string expectedCommit,
        RadiclePrebuiltOptions? options,
        out string? reason)
    {
        _ = options;
        string srcDir = Path.Combine(radicleDir, "src");
        return HasLocalSourceEdits(srcDir, expectedCommit, out reason);
    }

    internal static bool HasLocalSourceEdits(string srcDir, string expectedCommit, out string? reason)
    {
        _ = expectedCommit;
        reason = null;
        if (!Directory.Exists(srcDir)) return false;

        bool hasGitEntry = Directory.Exists(Path.Combine(srcDir, ".git")) || File.Exists(Path.Combine(srcDir, ".git"));
        if (!hasGitEntry)
        {
            if (Directory.EnumerateFileSystemEntries(srcDir).Any())
            {
                reason = "local Radicle src directory exists without git metadata";
                return true;
            }
            return false;
        }

        try
        {
            if (!Repository.IsValid(srcDir))
            {
                reason = "local Radicle src git repository could not be inspected";
                return true;
            }

            using var repo = new Repository(srcDir);
            RepositoryStatus status = repo.RetrieveStatus(new StatusOptions
            {
                IncludeUntracked = true,
                IncludeIgnored = false,
            });
            if (status.IsDirty)
            {
                reason = "local Radicle src has uncommitted changes";
                return true;
            }

            return false;
        }
        catch (LibGit2SharpException ex)
        {
            Trace.WriteLine($"[GardenLauncher] Could not inspect Radicle src git status: {ex.Message}");
            reason = "local Radicle src git status could not be verified";
            return true;
        }
    }

    internal static void WriteRadicleProps(string radicleDir, string srcDir)
    {
        string binDir = Path.Combine(radicleDir, "bin");
        Directory.CreateDirectory(binDir);
        string normalized = srcDir.Replace('\\', '/');
        string escaped = SecurityElement.Escape(normalized) ?? normalized;
        string propsPath = Path.Combine(binDir, "Radicle.props");
        File.WriteAllText(
            propsPath,
            $"<Project><PropertyGroup><RadicleSourceDir>{escaped}</RadicleSourceDir></PropertyGroup></Project>\n");
    }

    internal static bool VerifyInstalledRadicle(string projectDir, string radicleDir, Action<string> log)
    {
        if (!LauncherChecks.ValidRadicle(projectDir, radicleDir, log))
            return false;

        RadicleAbiCheckResult check = RadicleRuntimeCheck.Check(projectDir);
        if (check.Status == RadicleAbiStatus.NeedsRadicleRebuild)
        {
            log($"[!] Prebuilt Radicle runtime check failed: {check.Message}");
            return false;
        }

        if (check.SourceAbi.HasValue && check.LibraryAbi.HasValue &&
            !check.LibraryAbi.Value.IsCompatibleWith(check.SourceAbi.Value))
        {
            log($"[!] Prebuilt Radicle ABI {check.LibraryAbi.Value} does not match c_api.h ABI {check.SourceAbi.Value}.");
            return false;
        }

        return true;
    }

    internal static bool EnsureRadicleSourceAtCommit(
        string srcDir,
        string commit,
        Action<string> log,
        string? authToken = null,
        Func<string, string, string, Action<string>, int>? runProcess = null)
    {
        if (Directory.Exists(srcDir) && Repository.IsValid(srcDir))
        {
            try
            {
                using var repo = new Repository(srcDir);
                string? headSha = repo.Head.Tip?.Sha;
                if (!string.IsNullOrEmpty(headSha) &&
                    headSha.StartsWith(commit, StringComparison.OrdinalIgnoreCase) &&
                    HasRadicleSourceHeader(srcDir))
                {
                    return true;
                }
            }
            catch (LibGit2SharpException ex)
            {
                Trace.WriteLine($"[GardenLauncher] Could not inspect Radicle src HEAD: {ex.Message}");
                return false;
            }

            string parentDir = Path.GetDirectoryName(srcDir) ?? Directory.GetCurrentDirectory();
            log($"Updating Radicle source to {commit[..Math.Min(10, commit.Length)]}…");
            if (RunGit($"-C \"{srcDir}\" fetch --depth 1 origin {commit}", parentDir, log, authToken, runProcess) != 0) return false;
            if (RunGit($"-C \"{srcDir}\" checkout --detach FETCH_HEAD", parentDir, log, null, runProcess) != 0) return false;
            return HasRadicleSourceHeader(srcDir);
        }

        if (HasRadicleSourceHeader(srcDir))
            return true;

        if (Directory.Exists(srcDir) && Directory.EnumerateFileSystemEntries(srcDir).Any())
            return false;

        string parent = Path.GetDirectoryName(srcDir) ?? Directory.GetCurrentDirectory();
        Directory.CreateDirectory(parent);
        string tempDir = Path.Combine(parent, $"src.prebuilt-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(tempDir);
            log($"Fetching Radicle source at {commit[..Math.Min(10, commit.Length)]}…");

            if (RunGit($"init \"{tempDir}\"", parent, log, null, runProcess) != 0) return false;
            if (RunGit($"-C \"{tempDir}\" remote add origin {GardenToolsRepoUrl}", parent, log, null, runProcess) != 0) return false;
            if (RunGit($"-C \"{tempDir}\" fetch --depth 1 origin {commit}", parent, log, authToken, runProcess) != 0) return false;
            if (RunGit($"-C \"{tempDir}\" checkout --detach FETCH_HEAD", parent, log, null, runProcess) != 0) return false;

            if (Directory.Exists(srcDir))
                Directory.Delete(srcDir, recursive: false);
            Directory.Move(tempDir, srcDir);
            return HasRadicleSourceHeader(srcDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[!] Could not place Radicle source at {srcDir}: {ex.Message}");
            return false;
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static int RunGit(
        string args,
        string workingDir,
        Action<string> log,
        string? authToken,
        Func<string, string, string, Action<string>, int>? runProcess)
    {
        if (runProcess is not null)
            return runProcess("git", args, workingDir, log);
        if (string.IsNullOrEmpty(authToken))
            return LauncherProcess.Run("git", args, workingDir, log);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                Arguments = args,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            string basic = Convert.ToBase64String(Encoding.ASCII.GetBytes($"x-access-token:{authToken}"));
            psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            psi.EnvironmentVariables["GIT_CONFIG_COUNT"] = "1";
            psi.EnvironmentVariables["GIT_CONFIG_KEY_0"] = "http.https://github.com/.extraheader";
            psi.EnvironmentVariables["GIT_CONFIG_VALUE_0"] = $"AUTHORIZATION: basic {basic}";
            using var p = Process.Start(psi);
            if (p is null) return -1;
            LauncherProcess.TrackChildProcess(p);
            try
            {
                p.OutputDataReceived += (_, e) => { if (e.Data is not null) log("    " + e.Data); };
                p.ErrorDataReceived += (_, e) => { if (e.Data is not null) log("    " + e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                return p.ExitCode;
            }
            finally
            {
                LauncherProcess.UntrackChildProcess(p);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log("[X] Couldn't run git: " + ex.Message);
            return -1;
        }
    }

    private static bool HasRadicleSourceHeader(string srcDir) =>
        File.Exists(Path.Combine(srcDir, "Radicle", "include", "fo4", "c_api.h")) ||
        File.Exists(Path.Combine(srcDir, "include", "fo4", "c_api.h"));

    private static bool ExtractNativeLibrary(
        string zipPath,
        string stagingDir,
        string radicleDir,
        string libName,
        out string? error)
    {
        error = null;
        try
        {
            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            ZipArchiveEntry? match = FindSafeLibraryEntry(archive, libName, out error);
            if (match is null)
                return false;

            string binDir = Path.Combine(radicleDir, "bin");
            Directory.CreateDirectory(binDir);
            string fullBinDir = Path.GetFullPath(binDir);
            if (!fullBinDir.EndsWith(Path.DirectorySeparatorChar))
                fullBinDir += Path.DirectorySeparatorChar;
            string destPath = Path.GetFullPath(Path.Combine(binDir, libName));
            if (!destPath.StartsWith(fullBinDir, StringComparison.OrdinalIgnoreCase))
            {
                error = "invalid extraction path";
                return false;
            }

            string stagedLib = Path.Combine(stagingDir, libName);
            using (Stream src = match.Open())
            using (FileStream dst = File.Create(stagedLib))
                src.CopyTo(dst);

            File.Copy(stagedLib, destPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            error = $"invalid zip archive ({ex.Message})";
            return false;
        }
    }

    private static ZipArchiveEntry? FindSafeLibraryEntry(ZipArchive archive, string libName, out string? error)
    {
        error = null;
        ZipArchiveEntry? found = null;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (IsUnsafeZipEntryPath(entry.FullName))
            {
                error = $"unsafe zip entry path: {entry.FullName}";
                return null;
            }
            if (found is null &&
                !entry.FullName.EndsWith('/') &&
                !entry.FullName.EndsWith('\\') &&
                string.Equals(Path.GetFileName(entry.FullName), libName, StringComparison.OrdinalIgnoreCase))
            {
                found = entry;
            }
        }

        if (found is null)
            error = $"archive does not contain {libName}";
        return found;
    }

    internal static bool IsUnsafeZipEntryPath(string fullName)
    {
        if (string.IsNullOrEmpty(fullName)) return true;
        if (fullName.Length >= 2 && fullName[1] == ':' && char.IsLetter(fullName[0]))
            return true;
        if (Path.IsPathRooted(fullName) || fullName.StartsWith('/') || fullName.StartsWith('\\'))
            return true;
        string[] parts = fullName.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Any(p => p == "..");
    }

    private sealed record BinInstallBackup(
        string LibPath,
        string? LibBackup,
        string PropsPath,
        string? PropsBackup,
        string CommitStampPath,
        string? CommitStampBackup);

    private static BinInstallBackup CaptureBinBackup(string radicleDir, string libName, string stagingDir)
    {
        string binDir = Path.Combine(radicleDir, "bin");
        string backupDir = Path.Combine(stagingDir, "backup");
        Directory.CreateDirectory(backupDir);

        string libPath = Path.Combine(binDir, libName);
        string? libBackup = null;
        if (File.Exists(libPath))
        {
            libBackup = Path.Combine(backupDir, libName);
            File.Copy(libPath, libBackup, overwrite: true);
        }

        string propsPath = Path.Combine(binDir, "Radicle.props");
        string? propsBackup = null;
        if (File.Exists(propsPath))
        {
            propsBackup = Path.Combine(backupDir, "Radicle.props");
            File.Copy(propsPath, propsBackup, overwrite: true);
        }

        string commitStampPath = Path.Combine(binDir, "radicle.commit");
        string? commitStampBackup = null;
        if (File.Exists(commitStampPath))
        {
            commitStampBackup = Path.Combine(backupDir, "radicle.commit");
            File.Copy(commitStampPath, commitStampBackup, overwrite: true);
        }

        return new BinInstallBackup(libPath, libBackup, propsPath, propsBackup, commitStampPath, commitStampBackup);
    }

    private static void RestoreBinBackup(BinInstallBackup backup)
    {
        RestoreSingleFile(backup.LibPath, backup.LibBackup);
        RestoreSingleFile(backup.PropsPath, backup.PropsBackup);
        RestoreSingleFile(backup.CommitStampPath, backup.CommitStampBackup);
    }

    private static void RestoreSingleFile(string targetPath, string? backupPath)
    {
        try
        {
            if (backupPath is not null && File.Exists(backupPath))
                File.Copy(backupPath, targetPath, overwrite: true);
            else if (File.Exists(targetPath))
                File.Delete(targetPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"[GardenLauncher] Could not restore {targetPath}: {ex.Message}");
        }
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"[GardenLauncher] Could not delete temp directory {dir}: {ex.Message}");
        }
    }
}
