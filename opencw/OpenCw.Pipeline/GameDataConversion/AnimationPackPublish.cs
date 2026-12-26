namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct StagedAnimationFile(string VirtualPath, string StagedPath, string FinalPath);

public sealed record AnimationCommitRequest(
    string OutDir,
    string Stage,
    string StagingDir,
    IReadOnlyList<StagedAnimationFile> Chunks,
    IReadOnlyList<StagedAnimationFile> Skeletons);

public sealed record AnimationStagingCleanupOptions(
    string? ExcludeDir = null,
    TimeSpan? MinAgeWithoutLock = null,
    bool IncludeRetainedBackups = false,
    DateTime? NowUtc = null,
    Action<string>? Warn = null);

public static class AnimationPackPublish
{
    public const string StagingDirPrefix = ".anim_stage_";
    public const string OwnerLockFileSuffix = ".lock";
    public const string ResumeDirSuffix = "_resume";
    public static readonly TimeSpan DefaultMinUnlockedStagingAge = TimeSpan.FromHours(1);
    private const string BackupDirPrefix = ".backup_";

    public static string StagingLockPath(string stagingDir) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagingDir)) + OwnerLockFileSuffix;

    public static string? PreStageExcludedDir(string outDir, string stage, bool force, bool partial) =>
        !force || partial
            ? Path.Combine(outDir, $"{StagingDirPrefix}{stage}{ResumeDirSuffix}")
            : null;

    public static bool ShouldIncludeRetainedBackupsOnPublish(long failed) => failed == 0;
    private const string StampPrefix = "v2:";
    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    public static string InputStampPath(string outDir, string stage) =>
        Path.Combine(outDir, $".anim_input_stamp_{stage}");

    public static string ComputeInputStamp(IReadOnlyList<string> looseRoots, IReadOnlyList<string> archives)
    {
        ulong hash = FnvOffsetBasis;
        MixString(ref hash, "anim-v2");
        for (int i = 0; i < looseRoots.Count; i++)
        {
            MixString(ref hash, looseRoots[i]);
            MixLooseHkxStats(ref hash, looseRoots[i]);
        }
        MixString(ref hash, "@ba2");
        for (int i = 0; i < archives.Count; i++)
            MixFileStat(ref hash, archives[i]);
        return $"{StampPrefix}{hash:x16}";
    }

    public static bool InputStampMatches(string outDir, string stage, string expectedStamp)
    {
        if (string.IsNullOrEmpty(expectedStamp))
            return false;
        string path = InputStampPath(outDir, stage);
        return File.Exists(path)
            && string.Equals(File.ReadAllText(path).Trim(), expectedStamp, StringComparison.Ordinal);
    }

    public static bool HasOlderStamp(string outDir, string stage)
    {
        string path = InputStampPath(outDir, stage);
        return File.Exists(path) && !File.ReadAllText(path).StartsWith(StampPrefix, StringComparison.Ordinal);
    }

    public static void WriteInputStamp(string outDir, string stage, string stamp)
    {
        string path = InputStampPath(outDir, stage);
        WriteAtomicBytes(path, System.Text.Encoding.UTF8.GetBytes(stamp));
    }

    public static bool TryResolveSafeOutputPath(string outDir, string virtualPath, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(virtualPath) || Path.IsPathRooted(virtualPath))
            return false;
        string candidate = AnimationCacheLayout.LooseScenePath(outDir, virtualPath);
        if (!PathContainment.IsInside(outDir, candidate))
            return false;
        string resolved = Path.GetFullPath(candidate);
        string root = Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!TryVerifyNoReparsePoints(resolved, root, comparison))
            return false;
        fullPath = resolved;
        return true;
    }

    private static bool TryVerifyNoReparsePoints(string fullPath, string root, StringComparison comparison)
    {
        try
        {
            EnsureNoReparsePoint(fullPath, root, comparison);
            if (File.Exists(fullPath) && (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                return false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static void MixLooseHkxStats(ref ulong hash, string looseRoot)
    {
        if (!Directory.Exists(looseRoot))
            return;
        try
        {
            var files = EnumerateLooseHkxFiles(looseRoot)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p, StringComparer.Ordinal)
                .ToList();
            for (int i = 0; i < files.Count; i++)
                MixFileStat(ref hash, files[i]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            hash ^= 0xfd;
            hash *= FnvPrime;
        }
    }

    private static IEnumerable<string> EnumerateLooseHkxFiles(string looseRoot) =>
        FindChildDirsIgnoreCase(looseRoot, "meshes")
            .SelectMany(meshesDir => FindChildDirsIgnoreCase(meshesDir, "actors"))
            .SelectMany(actorsDir => Directory.EnumerateFiles(actorsDir, "*", SearchOption.AllDirectories))
            .Where(file => file.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> FindChildDirsIgnoreCase(string parentDir, string targetName)
    {
        foreach (string dir in Directory.EnumerateDirectories(parentDir))
        {
            if (string.Equals(Path.GetFileName(dir), targetName, StringComparison.OrdinalIgnoreCase))
                yield return dir;
        }
    }

    private static void MixString(ref ulong hash, string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            hash ^= value[i];
            hash *= FnvPrime;
        }
        hash ^= 0xff;
        hash *= FnvPrime;
    }

    private static void MixFileStat(ref ulong hash, string path)
    {
        MixString(ref hash, path);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return;
            hash ^= (ulong)info.Length;
            hash *= FnvPrime;
            hash ^= (ulong)info.LastWriteTimeUtc.Ticks;
            hash *= FnvPrime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            hash ^= 0xfe;
            hash *= FnvPrime;
        }
    }

    public static bool HasRetainedBackups(string stagingDir)
    {
        if (!Directory.Exists(stagingDir))
            return false;
        return Directory.EnumerateDirectories(stagingDir, BackupDirPrefix + "*").Any();
    }

    public static FileStream? TryAcquireStagingLock(string stagingDir)
    {
        if (string.IsNullOrWhiteSpace(stagingDir))
            return null;
        try
        {
            string lockPath = StagingLockPath(stagingDir);
            string? parent = Path.GetDirectoryName(lockPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void ReleaseUniqueStagingLock(string stagingDir, FileStream? lockHandle, Action<string>? warn = null)
    {
        lockHandle?.Dispose();
        if (string.IsNullOrWhiteSpace(stagingDir))
            return;
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagingDir));
        if (full.EndsWith(ResumeDirSuffix, StringComparison.OrdinalIgnoreCase))
            return;
        string lockPath = full + OwnerLockFileSuffix;
        try
        {
            if (File.Exists(lockPath))
                File.Delete(lockPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"could not remove staging lock '{lockPath}': {ex.Message}");
        }
    }

    public static int CleanupStaleStagingDirs(
        string outDir,
        string stage,
        AnimationStagingCleanupOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(outDir) || string.IsNullOrWhiteSpace(stage) || !Directory.Exists(outDir))
            return 0;
        if (!string.Equals(Path.GetFileName(stage), stage, StringComparison.Ordinal))
            return 0;

        var opts = options ?? new AnimationStagingCleanupOptions();
        string? excluded = string.IsNullOrWhiteSpace(opts.ExcludeDir) ? null : Path.GetFullPath(opts.ExcludeDir);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        TimeSpan minAge = opts.MinAgeWithoutLock is { } age && age >= TimeSpan.Zero ? age : DefaultMinUnlockedStagingAge;
        DateTime nowUtc = opts.NowUtc ?? DateTime.UtcNow;
        string pattern = StagingDirPrefix + stage + "_*";
        int removed = 0;

        foreach (string candidate in Directory.EnumerateDirectories(outDir, pattern))
        {
            if (excluded is not null && string.Equals(Path.GetFullPath(candidate), excluded, comparison))
                continue;
            if (TryRemoveStaleStagingDir(candidate, opts.IncludeRetainedBackups, minAge, nowUtc, opts.Warn))
                removed++;
        }
        return removed;
    }

    private static bool TryRemoveStaleStagingDir(
        string dir,
        bool includeRetainedBackups,
        TimeSpan minAge,
        DateTime nowUtc,
        Action<string>? warn)
    {
        string lockPath = StagingLockPath(dir);
        bool hadLockFile = File.Exists(lockPath);
        if (!hadLockFile && !CanInspectAndAgeOutLegacyDir(dir, includeRetainedBackups, minAge, nowUtc, warn))
            return false;

        FileStream? held = TryAcquireStagingLock(dir);
        if (held is null)
            return false;

        bool removed = false;
        try
        {
            if (!Directory.Exists(dir))
                return false;
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                return false;
            if (!includeRetainedBackups && HasRetainedBackups(dir))
                return false;
            if (!hadLockFile && nowUtc - LatestActivityUtc(dir) < minAge)
                return false;

            // Delete while holding the sibling lock so no concurrent run can acquire this dir mid-removal.
            AudioPackPublish.TryDeleteDirectory(dir, warn);
            removed = !Directory.Exists(dir);
            return removed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"could not inspect staging directory '{dir}': {ex.Message}");
            return false;
        }
        finally
        {
            if (removed || !hadLockFile)
                ReleaseUniqueStagingLock(dir, held, warn);
            else
                held.Dispose();
            if (!removed && !hadLockFile)
                TryDeleteEmptyLockFile(dir, lockPath, warn);
        }
    }

    private static bool CanInspectAndAgeOutLegacyDir(
        string dir,
        bool includeRetainedBackups,
        TimeSpan minAge,
        DateTime nowUtc,
        Action<string>? warn)
    {
        try
        {
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                return false;
            if (!includeRetainedBackups && HasRetainedBackups(dir))
                return false;
            return nowUtc - LatestActivityUtc(dir) >= minAge;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"could not inspect staging directory '{dir}': {ex.Message}");
            return false;
        }
    }

    private static void TryDeleteEmptyLockFile(string dir, string lockPath, Action<string>? warn)
    {
        if (!dir.EndsWith(ResumeDirSuffix, StringComparison.OrdinalIgnoreCase))
            return;
        try
        {
            if (File.Exists(lockPath) && new FileInfo(lockPath).Length == 0)
                File.Delete(lockPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"could not remove unused staging lock '{lockPath}': {ex.Message}");
        }
    }

    private static DateTime LatestActivityUtc(string dir)
    {
        DateTime latest = Directory.GetLastWriteTimeUtc(dir);
        try
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(dir))
            {
                DateTime entryTime = File.Exists(entry)
                    ? File.GetLastWriteTimeUtc(entry)
                    : Directory.GetLastWriteTimeUtc(entry);
                if (entryTime > latest)
                    latest = entryTime;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MaxValue;
        }
        return latest;
    }

    public static string[] CommitStagedOutputs(AnimationCommitRequest request, Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        PublishSignal.Announce();
        string backupDir = Path.Combine(request.StagingDir, BackupDirPrefix + Guid.NewGuid().ToString("N"));
        var backups = new List<(string FinalPath, string BackupPath, bool Existed)>(request.Chunks.Count + request.Skeletons.Count);
        bool committed = false;
        try
        {
            Directory.CreateDirectory(backupDir);
            MoveStagedSet(request.Chunks, backupDir, backups);
            MoveStagedSet(request.Skeletons, backupDir, backups);
            committed = true;
            return request.Chunks.Select(c => c.FinalPath).ToArray();
        }
        finally
        {
            bool rollbackOk = committed || RollbackMoves(backups, warn);
            if (rollbackOk)
                AudioPackPublish.TryDeleteDirectory(backupDir, warn);
            else
                warn?.Invoke($"rollback incomplete; retaining backup directory '{backupDir}'");
        }
    }

    public static bool HasExistingOutputs(string outDir, string stage)
    {
        if (GpakCacheDiscovery.PackFamily(outDir, AnimationCacheLayout.PackFileName(stage)).Count > 0)
            return true;
        return HasNonEmptyFile(AnimationCacheLayout.CurrentSceneListPath(outDir, stage))
            || HasNonEmptyFile(AnimationCacheLayout.LooseSceneListPath(outDir, stage));
    }

    private static bool HasNonEmptyFile(string path) =>
        new FileInfo(path) is { Exists: true, Length: > 0 };

    public static bool AllowEmptyFullRun(string outDir, string stage) =>
        string.Equals(stage, GardenConvertCli.Ba2StageKey, StringComparison.OrdinalIgnoreCase)
        && !HasExistingOutputs(outDir, stage);

    public static bool PruneStaleChunks(string outDir, string stage, IEnumerable<string> keepChunks, Action<string>? warn = null)
    {
        var existing = GpakCacheDiscovery.PackFamily(outDir, AnimationCacheLayout.PackFileName(stage));
        var kept = keepChunks.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool removedAll = true;
        foreach (string path in existing)
        {
            if (kept.Contains(Path.GetFullPath(path)))
                continue;
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                removedAll = false;
                warn?.Invoke($"could not remove obsolete animation chunk '{path}': {ex.Message}");
            }
        }
        return removedAll;
    }

    public static void RetireLooseScenes(string outDir, string stage, IReadOnlyCollection<string> saved, long failed)
    {
        if (failed != 0)
            return;
        string list = AnimationCacheLayout.LooseSceneListPath(outDir, stage);
        if (File.Exists(list))
        {
            DeleteObsoleteScenes(outDir, list, saved);
        }
        WriteSceneList(list, saved);
    }

    public static void WriteSceneList(string listPath, IEnumerable<string> scenes)
    {
        string? dir = Path.GetDirectoryName(listPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        string temp = $"{listPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllLines(temp, scenes);
            File.Move(temp, listPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    public static void WriteAtomicBytes(string path, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(bytes);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        string temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static void MoveStagedSet(
        IReadOnlyList<StagedAnimationFile> files,
        string backupDir,
        List<(string FinalPath, string BackupPath, bool Existed)> backups)
    {
        for (int i = 0; i < files.Count; i++)
        {
            StagedAnimationFile item = files[i];
            string? dir = Path.GetDirectoryName(item.FinalPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string backupPath = Path.Combine(backupDir, $"{backups.Count:D6}_{Path.GetFileName(item.FinalPath)}");
            bool existed = File.Exists(item.FinalPath);
            if (existed)
                File.Move(item.FinalPath, backupPath, overwrite: true);
            backups.Add((item.FinalPath, backupPath, existed));
            File.Move(item.StagedPath, item.FinalPath, overwrite: true);
        }
    }

    private static bool RollbackMoves(
        List<(string FinalPath, string BackupPath, bool Existed)> backups,
        Action<string>? warn)
    {
        bool ok = true;
        for (int i = backups.Count - 1; i >= 0; i--)
        {
            var (finalPath, backupPath, existed) = backups[i];
            try
            {
                if (existed)
                    File.Move(backupPath, finalPath, overwrite: true);
                else if (File.Exists(finalPath))
                    File.Delete(finalPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ok = false;
                warn?.Invoke($"rollback failed for '{finalPath}': {ex.Message}");
            }
        }
        return ok;
    }

    private static void DeleteObsoleteScenes(string outDir, string listPath, IReadOnlyCollection<string> saved)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var current = new HashSet<string>(
            saved.Select(p => Path.GetFullPath(AnimationCacheLayout.LooseScenePath(outDir, p))),
            (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string root = Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var obsolete = new List<string>();
        foreach (string path in File.ReadLines(listPath))
        {
            if (Path.IsPathRooted(path) || !path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
                continue;
            string full = Path.GetFullPath(AnimationCacheLayout.LooseScenePath(outDir, path));
            if (!full.StartsWith(root, comparison) || current.Contains(full))
                continue;
            EnsureNoReparsePoint(full, root, comparison);
            obsolete.Add(full);
        }
        foreach (string full in obsolete)
            File.Delete(full);
    }

    private static void EnsureNoReparsePoint(string fullPath, string root, StringComparison comparison)
    {
        string trimmedRoot = Path.TrimEndingDirectorySeparator(root);
        for (string? dir = Path.GetDirectoryName(fullPath); dir != null; dir = Path.GetDirectoryName(dir))
        {
            if (string.Equals(Path.TrimEndingDirectorySeparator(dir), trimmedRoot, comparison))
                break;
            if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Refusing to retire a scene through a reparse point: {dir}");
        }
    }
}
