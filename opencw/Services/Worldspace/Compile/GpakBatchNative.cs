using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Materials.OpenPbr;
using GodotArray = Godot.Collections.Array;
using GodotDict = Godot.Collections.Dictionary;

namespace OpenCommonwealth.Services.Worldspace;

public readonly record struct GpakBatchEntry(string Path, byte[] Bytes, bool Compress);

public static class GpakBatchNative
{
    private const string PackBatchMethod = "pack_gpak_batch_v1";
    public const long MaxBatchInputBytes = 256L * 1024 * 1024;

    private static readonly Lazy<bool> _hasPackBatch =
        new(() => GardenBakerConverterBridge.ProbeBakerMethod(PackBatchMethod));

    public static bool SupportsPackGpakBatch() => _hasPackBatch.Value;

    public static Dictionary<string, object> BuildOptions(string mountPrefix, int zstdLevel, bool isDelta = false, int maxThreads = 0) => new()
    {
        ["mount_prefix"] = mountPrefix,
        ["is_delta"] = isDelta,
        ["zstd_level"] = zstdLevel,
        ["max_threads"] = maxThreads,
    };

    public static Dictionary<string, object> BuildEntryDict(GpakBatchEntry entry) => new()
    {
        ["path"] = entry.Path,
        ["bytes"] = entry.Bytes,
        ["compress"] = entry.Compress,
    };

    public static bool TryPackFiles(
        string outputPath,
        string mountPrefix,
        int zstdLevel,
        IReadOnlyList<(string Entry, string FilePath, bool Compress)> files)
    {
        if (!SupportsPackGpakBatch() || !WithinByteLimit(files)) return false;
        var entries = LoadEntries(files);
        if (entries == null) return false;
        return TryPackEntries(outputPath, mountPrefix, zstdLevel, entries);
    }

    public static bool TryPackEntries(
        string outputPath,
        string mountPrefix,
        int zstdLevel,
        IReadOnlyList<GpakBatchEntry> entries)
    {
        if (!SupportsPackGpakBatch() || entries.Count == 0) return false;
        try
        {
            var rawEntries = BuildEntryArray(entries);
            var options = GardenBakerConverterBridge.ToGodotDict(BuildOptions(mountPrefix, zstdLevel));
            var baker = Engine.GetSingleton(GardenBakerConverterBridge.BakerSingletonName);
            var result = baker.Call(PackBatchMethod, rawEntries, outputPath, options).AsGodotDictionary();
            return ReadPackOk(result, outputPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            GardenLog.Warn($"[GpakBatchNative] Falling back to GpakWriter for '{outputPath}': {ex.Message}");
            return false;
        }
    }

    private static bool WithinByteLimit(IReadOnlyList<(string Entry, string FilePath, bool Compress)> files)
    {
        long total = 0;
        for (int i = 0; i < files.Count; i++)
        {
            long length = new FileInfo(files[i].FilePath).Length;
            if (length > MaxBatchInputBytes - total) return false;
            total += length;
        }
        return true;
    }

    private static List<GpakBatchEntry>? LoadEntries(IReadOnlyList<(string Entry, string FilePath, bool Compress)> files)
    {
        var entries = new List<GpakBatchEntry>(files.Count);
        try
        {
            for (int i = 0; i < files.Count; i++)
                entries.Add(new GpakBatchEntry(files[i].Entry, File.ReadAllBytes(files[i].FilePath), files[i].Compress));
            return entries;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GardenLog.Warn($"[GpakBatchNative] Falling back to GpakWriter after read failure: {ex.Message}");
            return null;
        }
    }

    private static GodotArray BuildEntryArray(IReadOnlyList<GpakBatchEntry> entries)
    {
        var array = new GodotArray();
        for (int i = 0; i < entries.Count; i++)
            array.Add(GardenBakerConverterBridge.ToGodotDict(BuildEntryDict(entries[i])));
        return array;
    }

    private static bool ReadPackOk(GodotDict result, string outputPath)
    {
        if (result.TryGetValue("ok", out var okVar) && okVar.AsBool()) return true;
        string msg = result.TryGetValue("error_message", out var errVar) ? errVar.AsString() : "unknown error";
        GardenLog.Warn($"[GpakBatchNative] pack_gpak_batch_v1 returned error for '{outputPath}': {msg}");
        return false;
    }
}
