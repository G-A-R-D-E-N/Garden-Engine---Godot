using OpenCommonwealth.Services.Compression;

namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct AudioNativeOutcomeInput(
    bool NativeOk,
    long Total,
    long Done,
    long Failed,
    string FirstError,
    long FallbackCount,
    IReadOnlyList<string> FallbackEntries,
    string FallbackDetail);

public readonly record struct AudioNativeOutcome(
    long Failed,
    string FirstError,
    long HandedBack,
    int ExitCode);

public readonly record struct AudioStampPublishRequest(
    string OutDir,
    string AudioStamp,
    bool Partial,
    StageProgressData FinalProgress,
    IReadOnlyList<string> WrittenChunks);

public static class AudioPackPublish
{
    public const string StageKey = "audio";
    public const string StagingDirPrefix = ".audio_stage_";
    private const string BackupDirPrefix = ".backup_";

    public static AudioNativeOutcome AccountNativeOutcome(in AudioNativeOutcomeInput input)
    {
        long handedBack = Math.Max(input.FallbackCount, input.FallbackEntries.Count);
        string firstError = input.FirstError;
        if (handedBack > 0 && firstError.Length == 0)
        {
            firstError = input.FallbackEntries.Count > 0
                ? $"{input.FallbackEntries[0]}: {input.FallbackDetail}"
                : input.FallbackDetail;
        }
        (long failed, firstError) = ConvertStageBatchExit.AccountForNativeBatch(
            input.NativeOk, input.Total, input.Done, input.Failed, firstError, StageKey);
        failed = Math.Max(failed, handedBack);
        int exitCode = handedBack > 0 ? 1 : ConvertStageBatchExit.ExitCode(failed, input.Done);
        return new AudioNativeOutcome(failed, firstError, handedBack, exitCode);
    }

    public static bool FinalizePublishedPacks(
        in AudioStampPublishRequest request,
        Action<string>? warn = null,
        Action<string>? logErr = null)
    {
        if (!request.Partial)
        {
            if (!PruneStalePacks(request.OutDir, request.WrittenChunks, warn))
            {
                const string note = "an older audio pack could not be removed; close the game and convert again";
                logErr?.Invoke(note);
                StageProgress.Write(request.OutDir, StageKey, request.FinalProgress with
                {
                    Running = false,
                    Failed = Math.Max(1, request.FinalProgress.Failed),
                    Note = note,
                });
                return false;
            }
            if (!string.IsNullOrEmpty(request.AudioStamp))
                File.WriteAllText(AudioCacheLayout.PackStampPath(request.OutDir), request.AudioStamp);
        }
        StageProgress.Write(request.OutDir, StageKey, request.FinalProgress with { Running = false });
        return true;
    }

    public static bool IsUpToDate(
        bool force,
        bool partial,
        string outDir,
        string packPath,
        string fingerprint,
        string audioStamp,
        Func<string, bool, bool> verifyPack)
    {
        if (force || partial)
            return false;
        if (HasRetainedBackupsInOutput(outDir))
            return false;
        var packs = GpakCacheDiscovery.DiscoverStagePacks(outDir, StageKey);
        if (packs.Count == 0 && File.Exists(packPath))
            packs = [packPath];
        if (packs.Count == 0)
            return false;
        if (!StageProgress.IsComplete(StageProgress.Read(outDir, StageKey), fingerprint))
            return false;
        string stampPath = AudioCacheLayout.PackStampPath(outDir);
        if (!File.Exists(stampPath))
            return false;
        if (!string.Equals(File.ReadAllText(stampPath).Trim(), audioStamp, StringComparison.Ordinal))
            return false;
        for (int i = 0; i < packs.Count; i++)
        {
            if (!verifyPack(packs[i], false))
                return false;
        }
        return true;
    }

    public static bool PartialOverlayAllowed(string outDir, string audioStamp)
    {
        if (HasRetainedBackupsInOutput(outDir))
            return false;
        string stampPath = AudioCacheLayout.PackStampPath(outDir);
        return !File.Exists(stampPath)
            || string.Equals(File.ReadAllText(stampPath).Trim(), audioStamp, StringComparison.Ordinal);
    }

    public static bool PruneStalePacks(string outDir, IEnumerable<string> writtenChunks, Action<string>? warn = null)
    {
        string outRoot = Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootPacks = GpakCacheDiscovery.DiscoverStagePacks(outDir, StageKey)
            .Where(p => string.Equals(Path.GetDirectoryName(Path.GetFullPath(p)), outRoot, StringComparison.OrdinalIgnoreCase));
        return GpakCacheDiscovery.DeleteAllBut(rootPacks, writtenChunks, warn);
    }

    public static string[] CommitStagedChunks(
        string outDir,
        IReadOnlyList<string> stagedChunks,
        Action<string>? warn = null,
        Action? afterMoveBeforeCleanup = null)
    {
        if (stagedChunks.Count == 0)
            return [];

        PublishSignal.Announce();
        string backupRoot = Path.GetDirectoryName(Path.GetFullPath(stagedChunks[0])) ?? outDir;
        string backupDir = Path.Combine(backupRoot, BackupDirPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backupDir);
        var applied = new List<(string Target, string? Backup)>(stagedChunks.Count);
        var published = new string[stagedChunks.Count];
        try
        {
            for (int i = 0; i < stagedChunks.Count; i++)
            {
                string source = stagedChunks[i];
                string fileName = Path.GetFileName(source);
                string target = Path.Combine(outDir, fileName);
                if (File.Exists(target))
                {
                    string backupPath = Path.Combine(backupDir, $"{i}_{fileName}.bak");
                    File.Move(target, backupPath, overwrite: true);
                    applied.Add((target, backupPath));
                    File.Move(source, target, overwrite: false);
                }
                else
                {
                    File.Move(source, target, overwrite: false);
                    applied.Add((target, null));
                }
                published[i] = target;
            }
            afterMoveBeforeCleanup?.Invoke();
            TryDeleteDirectory(backupDir, warn);
            return published;
        }
        catch
        {
            if (RollbackStagedChunks(applied, warn))
                TryDeleteDirectory(backupDir, warn);
            else
                warn?.Invoke($"rollback incomplete; backup files retained at '{backupDir}'");
            throw;
        }
    }

    public static bool HasRetainedBackupsInOutput(string outDir)
    {
        if (string.IsNullOrWhiteSpace(outDir) || !Directory.Exists(outDir))
            return false;
        foreach (string stageDir in Directory.EnumerateDirectories(outDir, StagingDirPrefix + "*"))
        {
            if (HasRetainedBackups(stageDir))
                return true;
        }
        return false;
    }

    public static void CleanupRetainedStagingDirs(string outDir, string? excludeDir = null, Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(outDir) || !Directory.Exists(outDir))
            return;
        string? excluded = string.IsNullOrWhiteSpace(excludeDir) ? null : Path.GetFullPath(excludeDir);
        foreach (string stageDir in Directory.EnumerateDirectories(outDir, StagingDirPrefix + "*"))
        {
            if (excluded is not null && string.Equals(Path.GetFullPath(stageDir), excluded, StringComparison.OrdinalIgnoreCase))
                continue;
            if (HasRetainedBackups(stageDir))
                TryDeleteDirectory(stageDir, warn);
        }
    }

    public static bool HasRetainedBackups(string stagingDir) =>
        !string.IsNullOrWhiteSpace(stagingDir)
        && Directory.Exists(stagingDir)
        && Directory.EnumerateDirectories(stagingDir, BackupDirPrefix + "*").Any();

    private static bool RollbackStagedChunks(
        List<(string Target, string? Backup)> applied,
        Action<string>? warn)
    {
        bool allRestored = true;
        for (int i = applied.Count - 1; i >= 0; i--)
        {
            var (target, backup) = applied[i];
            try
            {
                if (backup is not null)
                    File.Move(backup, target, overwrite: true);
                else if (File.Exists(target))
                    File.Delete(target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                allRestored = false;
                warn?.Invoke($"could not roll back '{target}': {ex.Message}");
            }
        }
        return allRestored;
    }

    public static void TryDeleteDirectory(string path, Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"could not remove staging directory '{path}': {ex.Message}");
        }
    }
}
