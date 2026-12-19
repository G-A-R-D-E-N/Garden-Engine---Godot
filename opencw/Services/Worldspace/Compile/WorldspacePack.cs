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
    /// Mounts all .gpak archives in <paramref name="cacheRootAbs"/> except the target worldspace pack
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

        int mounted = 0;
        for (int i = 0; i < packs.Count; i++)
        {
            string packPath = packs[i];
            if (WorldspacePackLayout.IsWorldspacePack(packPath, worldspaceDirName))
                continue;
            Error err = GpakArchive.Mount(packPath, replaceFiles: true, mountPrefixOverride: prefix);
            if (err == Error.Ok)
                mounted++;
            else
                GardenLog.Warn($"[WorldspacePack] Failed to mount '{packPath}' (prefix '{prefix}'): {err}");
        }

        if (mounted > 0)
            GardenLog.Info($"[WorldspacePack] Mounted {mounted} .gpak archive(s) from '{cacheRootAbs}' at '{prefix}'.");
    }

    /// <summary>
    /// Restores finished files from an existing <c>world_&lt;lowername&gt;.gpak</c> into the loose working
    /// folder so a resumed worldspace compile can skip already-built cells, terrain LOD, HLOD, water, and climate.
    /// </summary>
    public static bool Unpack(string cacheRootRes, string cacheRootAbs, string worldspaceDirName)
    {
        string pack = WorldspacePackLayout.PackPath(cacheRootAbs, worldspaceDirName);
        if (!File.Exists(pack))
            return true;
        if (!GpakArchive.Verify(pack, verifyBlobs: false))
        {
            GardenLog.Error($"{pack} is damaged. Delete it and run the worldspace compiler with --force to rebuild '{worldspaceDirName}'.");
            return false;
        }

        string unpackPrefix = GpakCacheMounts.NormalizeMountPrefix(cacheRootRes)
            + WorldspacePackLayout.UnpackFolder
            + worldspaceDirName.Trim().ToLowerInvariant() + "/";
        string? mountSource = StageResumeCopy(pack);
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

        SortedDictionary<string, string> files = Collect(cacheRootAbs, wsFolder, worldspaceDirName, out string? packedClimateAbs);
        if (files.Count == 0)
            return true;

        string pack = WorldspacePackLayout.PackPath(cacheRootAbs, worldspaceDirName);
        string mountPrefix = GpakCacheMounts.NormalizeMountPrefix(cacheRootRes);
        if (!WritePack(pack, mountPrefix, files))
            return false;
        if (!GpakArchive.Verify(pack, verifyBlobs: true))
        {
            GardenLog.Error($"{pack} failed verification after writing; '{worldspaceDirName}' stays as loose files and will be packed on the next run.");
            return false;
        }

        GardenLog.Info($"Packed {files.Count} file(s) for '{worldspaceDirName}' into {pack}.");
        CleanupLooseOutputs(wsFolder, packedClimateAbs, worldspaceDirName);
        return true;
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
        out string? packedClimateAbs)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(wsFolder, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            if (WorldspacePackLayout.EntryFor(worldspaceDirName, wsFolder, file) is not { } entry)
                continue;
            files[entry] = file;
        }

        string climateAbs = WorldspacePackLayout.ClimateFilePath(cacheRootAbs, worldspaceDirName);
        if (File.Exists(climateAbs))
        {
            files[WorldspacePackLayout.ClimateEntry(worldspaceDirName)] = climateAbs;
            packedClimateAbs = climateAbs;
        }
        else
        {
            packedClimateAbs = null;
        }
        return files;
    }

    private static bool WritePack(string pack, string mountPrefix, SortedDictionary<string, string> files)
    {
        using var writer = new GpakWriter();
        Error err = writer.Open(pack, 0, mountPrefix, isDelta: false, zstdLevel: ZstdLevel);
        if (err != Error.Ok)
        {
            GardenLog.Error($"Could not start {pack}: {err}; the worldspace stays as loose files.");
            return false;
        }
        try
        {
            foreach (var (entry, file) in files)
            {
                GpakWriter.CompressionMode mode = WorldspacePackLayout.IsSeekableBinary(entry)
                    ? GpakWriter.CompressionMode.Raw
                    : GpakWriter.CompressionMode.Zstd;
                Error addErr = writer.AddFile(entry, file, mode);
                if (addErr != Error.Ok)
                    throw new IOException($"GpakWriter.AddFile returned {addErr} for '{entry}'.");
            }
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

    private static void CleanupLooseOutputs(string wsFolder, string? packedClimateAbs, string worldspaceDirName)
    {
        try
        {
            Directory.Delete(wsFolder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GardenLog.Warn($"Could not remove loose worldspace folder '{wsFolder}' after packing '{worldspaceDirName}': {ex.Message}");
        }
        if (packedClimateAbs == null)
            return;
        try
        {
            File.Delete(packedClimateAbs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GardenLog.Warn($"Could not remove loose climate file '{packedClimateAbs}' after packing '{worldspaceDirName}': {ex.Message}");
        }
    }
}
