using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.GameDataConversion;

namespace OpenCommonwealth.Services.Worldspace;

public static class WorldspacePack
{
    private const int ZstdLevel = 3;
    private const int CopyBufferBytes = 1 << 20;

    /// <summary>
    /// Mounts all .gpak archives in <paramref name="cacheRootAbs"/> except the target worldspace's packs
    /// so the compiler reads mesh/texture/script packs without the old worldspace pack hiding fresh output.
    /// </summary>
    public static void MountOtherPacks(string cacheRootAbs, string cacheRootRes, string worldspaceDirName)
    {
        GpakCacheMounts.RegisterInspector();
        if (string.IsNullOrWhiteSpace(cacheRootAbs) || !Directory.Exists(cacheRootAbs))
            return;

        string prefix = GpakCacheMounts.NormalizeMountPrefix(cacheRootRes);
        IReadOnlyList<string> packs = GpakCacheDiscovery.DiscoverPacks(
            cacheRootAbs,
            warn: msg => GardenLog.Warn($"[WorldspacePack] {msg}"));

        var targetPacks = GpakCacheDiscovery.DiscoverWorldspacePacks(cacheRootAbs, worldspaceDirName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pending = MeshesResumeMarker.PendingPacks(cacheRootAbs);
        int mounted = 0;
        int aliases = 0;
        for (int i = 0; i < packs.Count; i++)
        {
            string packPath = packs[i];
            if (pending.Contains(Path.GetFullPath(packPath)) || targetPacks.Contains(packPath))
                continue;
            Error err = GpakArchive.Mount(packPath, replaceFiles: true, mountPrefixOverride: prefix);
            if (err != Error.Ok)
            {
                GardenLog.Warn($"[WorldspacePack] Failed to mount '{packPath}' (prefix '{prefix}'): {err}");
                continue;
            }
            mounted++;
            if (GpakCacheMounts.MountAtStoredPrefix(packPath, prefix) == true)
                aliases++;
        }

        if (mounted > 0)
            GardenLog.Info($"[WorldspacePack] Mounted {mounted} .gpak archive(s) from '{cacheRootAbs}' at '{prefix}'.");
        if (aliases > 0)
            GardenLog.Info($"[WorldspacePack] Mounted {aliases} relocated .gpak archive(s) at their original cache prefixes.");
    }

    /// <summary>
    /// Restores finished files from an existing <c>world_&lt;lowername&gt;.gpak</c> into the loose working
    /// folder so a resumed worldspace compile can skip already-built cells, terrain LOD, HLOD, water, and climate.
    /// </summary>
    public static bool Unpack(string cacheRootRes, string cacheRootAbs, string worldspaceDirName,
        (string Fingerprint, bool Rebuilds, string?[] WorldIds) load)
    {
        try
        {
            bool other = WorldspacePackLayout.PackIsFromAnotherLoadOrder(cacheRootAbs, worldspaceDirName, load.Fingerprint);
            string? unverified = null;
            if (load.Fingerprint.Length > 0)
            {
                if (WorldspacePackLayout.SetAsideStaleFolder(cacheRootAbs, worldspaceDirName, load.Fingerprint, keepUnmarked: true) is { } aside)
                    GardenLog.Warn($"[WorldspacePack] The loose '{worldspaceDirName}' world was built for another load order; it was moved to '{aside}'.");
                unverified = WorldspacePackLayout.SetAsideUnmarkedHlod(cacheRootAbs, worldspaceDirName);
                if (unverified != null)
                    GardenLog.Warn($"[WorldspacePack] Nothing shows which load order the loose HLOD of '{worldspaceDirName}' was built for; it was moved to '{unverified}'.");
                if (load.Rebuilds)
                    WorldspacePackLayout.MarkLoadOrder(cacheRootAbs, worldspaceDirName, load.Fingerprint);
                if (load.Rebuilds && other)
                {
                    WorldspacePackLayout.DropUnbackedHlodTokens(cacheRootAbs, worldspaceDirName, load.Fingerprint, load.WorldIds);
                    GardenLog.Warn($"[WorldspacePack] The '{worldspaceDirName}' pack was not built for this load order, so nothing is carried over from it.");
                    return true;
                }
            }
            if (other)
                GardenLog.Warn($"[WorldspacePack] This limited run resumes '{worldspaceDirName}' from a pack that was not built for this load order; the result is marked as another load order's so a full run rebuilds it.");
            else if (load.Fingerprint.Length > 0 && !WorldspacePackLayout.HasPackableData(WorldspacePackLayout.WorldspaceFolderPath(cacheRootAbs, worldspaceDirName)))
                WorldspacePackLayout.MarkLoadOrder(cacheRootAbs, worldspaceDirName, load.Fingerprint);
            bool restored = WorldspacePackLayout.RestoreMarked(cacheRootAbs, worldspaceDirName, other,
                () => Restore(cacheRootRes, cacheRootAbs, worldspaceDirName));
            if (restored || unverified != null)
                WorldspacePackLayout.DropUnbackedHlodTokens(cacheRootAbs, worldspaceDirName, load.Fingerprint, load.WorldIds);
            return restored;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            GardenLog.Error($"Could not prepare '{worldspaceDirName}' for this load order: {ex.Message}");
            return false;
        }
    }

    private static bool Restore(string cacheRootRes, string cacheRootAbs, string worldspaceDirName)
    {
        string pack = WorldspacePackLayout.PackPath(cacheRootAbs, worldspaceDirName);
        if (!File.Exists(pack))
            return true;
        string unpackPrefix = GpakCacheMounts.NormalizeMountPrefix(cacheRootRes)
            + WorldspacePackLayout.UnpackFolder
            + worldspaceDirName.Trim().ToLowerInvariant() + "/";
        string? mountSource;
        try
        {
            using var readLock = new FileStream(pack, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
            if (!GpakArchive.Verify(pack, verifyBlobs: false))
            {
                GardenLog.Error($"{pack} is damaged. Delete it and run the worldspace compiler with --force to rebuild '{worldspaceDirName}'.");
                return false;
            }
            if (!WorldspacePackLayout.NeedsRestore(cacheRootAbs, worldspaceDirName, GpakArchive.ListEntries(pack)))
                return true;
            mountSource = StageResumeCopy(pack);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GardenLog.Error($"Could not inspect resume pack '{pack}': {ex.Message}");
            return false;
        }
        if (mountSource == null)
            return false;
        Error err = GpakArchive.Mount(mountSource, replaceFiles: true, mountPrefixOverride: unpackPrefix);
        if (err != Error.Ok)
        {
            GardenLog.Error($"Could not mount {pack} at {unpackPrefix} for resume: {err}.");
            return false;
        }

        int restored = 0;
        foreach (string entry in GpakArchive.ListEntries(mountSource))
        {
            if (!WorldspacePackLayout.TryResolveRestoreTarget(cacheRootAbs, worldspaceDirName, entry, out string target))
            {
                GardenLog.Warn($"{pack} holds '{entry}', which is outside the '{worldspaceDirName}' worldspace scope; skipping.");
                continue;
            }
            if (File.Exists(target))
                continue;
            if (!RestoreEntry(unpackPrefix + entry, target))
                return false;
            restored++;
        }

        GardenLog.Info($"Restored {restored} file(s) from {WorldspacePackLayout.PackFileName(worldspaceDirName)} to resume '{worldspaceDirName}'.");
        return true;
    }

    /// <summary>
    /// Copies the existing pack to a process-scoped temp file before mounting for resume so
    /// <c>pack</c> itself is never held open by Godot's pack mount table when <see cref="Pack"/> overwrites it.
    /// </summary>
    private static string? StageResumeCopy(string pack)
    {
        string tempCopy = Path.Combine(
            Path.GetTempPath(),
            $"garden_ws_resume_{Path.GetFileNameWithoutExtension(pack)}_{System.Environment.ProcessId}.gpak.tmp");
        try
        {
            File.Copy(pack, tempCopy, overwrite: true);
            return tempCopy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GardenLog.Error($"Could not stage resume copy of '{pack}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Packs the compiled worldspace folder (and its climate resource if present) into
    /// <c>world_&lt;lowername&gt;.gpak</c>, verifies blobs, and removes the loose working folder.
    /// </summary>
    public static bool Pack(string cacheRootRes, string cacheRootAbs, string worldspaceDirName)
    {
        string wsFolder = WorldspacePackLayout.WorldspaceFolderPath(cacheRootAbs, worldspaceDirName);
        if (!Directory.Exists(wsFolder))
            return true;

        SortedDictionary<string, string> files;
        string? packedClimateAbs;
        using (PhaseTimer.Start("pack collect"))
            files = Collect(cacheRootAbs, wsFolder, worldspaceDirName, out packedClimateAbs);
        if (files.Count == 0)
            return true;

        string pack = WorldspacePackLayout.PackPath(cacheRootAbs, worldspaceDirName);
        string mountPrefix = GpakCacheMounts.NormalizeMountPrefix(cacheRootRes);
        bool written;
        using (PhaseTimer.Start("pack write"))
            written = WritePack(pack, mountPrefix, files);
        if (!written)
            return false;
        bool verified;
        using (PhaseTimer.Start("pack verify"))
            verified = GpakArchive.Verify(pack, verifyBlobs: true);
        if (!verified)
        {
            GardenLog.Error($"{pack} failed verification after writing; '{worldspaceDirName}' stays as loose files and will be packed on the next run.");
            return false;
        }

        GardenLog.Info($"Packed {files.Count} file(s) for '{worldspaceDirName}' into {pack}.");
        using (PhaseTimer.Start("pack cleanup"))
            return CleanupLooseOutputs(wsFolder, packedClimateAbs, worldspaceDirName);
    }

    private static bool RestoreEntry(string virtualPath, string targetAbs)
    {
        using var source = Godot.FileAccess.Open(virtualPath, Godot.FileAccess.ModeFlags.Read);
        if (source == null)
        {
            GardenLog.Error($"Could not read {virtualPath} from the worldspace pack: {Godot.FileAccess.GetOpenError()}.");
            return false;
        }

        string temp = targetAbs + ".unpack.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(targetAbs)!);
            long remaining = (long)source.GetLength();
            using (var output = new FileStream(temp, FileMode.Create, System.IO.FileAccess.Write, FileShare.None, CopyBufferBytes))
            {
                while (remaining > 0)
                {
                    int toRead = (int)Math.Min(remaining, CopyBufferBytes);
                    byte[] chunk = source.GetBuffer(toRead);
                    if (chunk.Length == 0)
                        throw new EndOfStreamException($"Unexpected EOF restoring '{virtualPath}' ({remaining} bytes remaining).");
                    output.Write(chunk, 0, chunk.Length);
                    remaining -= chunk.Length;
                }
            }
            File.Move(temp, targetAbs, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GardenLog.Error($"Could not restore {targetAbs} from the worldspace pack: {ex.Message}");
            return false;
        }
    }

    private static SortedDictionary<string, string> Collect(
        string cacheRootAbs,
        string wsFolder,
        string worldspaceDirName,
        out string? packedClimateAbs) =>
        WorldspacePackWriter.CollectFiles(cacheRootAbs, wsFolder, worldspaceDirName, out packedClimateAbs);

    private static bool WritePack(string pack, string mountPrefix, SortedDictionary<string, string> files)
    {
        if (TryWriteNative(pack, mountPrefix, files))
            return true;
        using var writer = new GpakWriter();
        Error err = writer.Open(pack, 0, mountPrefix, isDelta: false, zstdLevel: ZstdLevel);
        if (err != Error.Ok)
        {
            GardenLog.Error($"Could not start {pack}: {err}; the worldspace stays as loose files.");
            return false;
        }
        try
        {
            WorldspacePackWriter.EmitFiles(files, (entry, file, compress) =>
            {
                var mode = compress ? GpakWriter.CompressionMode.Zstd : GpakWriter.CompressionMode.Raw;
                Error addErr = writer.AddFile(entry, file, mode);
                if (addErr != Error.Ok)
                    throw new IOException($"GpakWriter.AddFile returned {addErr} for '{entry}'.");
            });
            Error finishErr = writer.Finish();
            if (finishErr != Error.Ok)
                throw new IOException($"GpakWriter.Finish returned {finishErr}.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            writer.Abort();
            GardenLog.Error($"Could not write {pack}: {ex.Message}; the worldspace stays as loose files.");
            return false;
        }
    }

    private static bool TryWriteNative(string pack, string mountPrefix, SortedDictionary<string, string> files)
    {
        if (!GpakBatchNative.SupportsPackGpakBatch())
            return false;
        var items = new List<(string Entry, string FilePath, bool Compress)>(files.Count);
        WorldspacePackWriter.EmitFiles(files, (entry, file, compress) => items.Add((entry, file, compress)));
        return GpakBatchNative.TryPackFiles(pack, mountPrefix, ZstdLevel, items);
    }

    private static bool CleanupLooseOutputs(string wsFolder, string? packedClimateAbs, string worldspaceDirName) =>
        WorldspacePackWriter.CleanupLooseOutputs(wsFolder, packedClimateAbs, worldspaceDirName, GardenLog.Warn);
}
