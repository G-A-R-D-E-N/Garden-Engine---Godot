using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Godot;
using OpenCommonwealth.Services.Materials.OpenPbr;
using GodotArray = Godot.Collections.Array;
using GodotDict = Godot.Collections.Dictionary;

namespace OpenCommonwealth.Services;

public readonly record struct WorldspaceExtResourceSpec(string Type, string Path, string Id);

public sealed record WorldspaceCellBatchEntry(
    string Stem,
    string RootName,
    string RootRawLines,
    IReadOnlyList<WorldspaceExtResourceSpec> ExtResources,
    IReadOnlyList<string> SubResources,
    IReadOnlyList<string> ExtraSections,
    string? FailureMarkerPath = null,
    string? FailureMarkerText = null);

public readonly record struct WorldspaceCellBatchError(string Stem, string Error);

public readonly record struct WorldspaceCellBatchResult(
    int Compiled,
    int Skipped,
    int Failed,
    int ThreadsUsed,
    long ElapsedMs,
    string[] CompiledStems,
    WorldspaceCellBatchError[] Errors);

public sealed class WorldspaceBatchErrorLookup
{
    private readonly Dictionary<string, string> _errorsByStem;
    private readonly HashSet<string> _compiledStems;
    private readonly string? _batchLevelError;
    private readonly bool _hasBatchFailures;

    internal WorldspaceBatchErrorLookup(WorldspaceCellBatchResult batchResult)
    {
        _errorsByStem = new Dictionary<string, string>(batchResult.Errors.Length, StringComparer.OrdinalIgnoreCase);
        List<string>? unstemmed = null;
        foreach (var err in batchResult.Errors)
        {
            if (!string.IsNullOrEmpty(err.Stem))
                _errorsByStem[err.Stem] = string.IsNullOrEmpty(err.Error) ? "batch write failed" : err.Error;
            else if (!string.IsNullOrEmpty(err.Error))
                (unstemmed ??= new List<string>()).Add(err.Error);
        }
        _batchLevelError = unstemmed is { Count: > 0 } ? string.Join("; ", unstemmed) : null;
        _hasBatchFailures = batchResult.Failed > 0;
        _compiledStems = new HashSet<string>(batchResult.CompiledStems, StringComparer.OrdinalIgnoreCase);
    }

    public string? ErrorFor(string stem)
    {
        if (_errorsByStem.TryGetValue(stem, out var specific))
            return specific;
        if (_batchLevelError != null && !_compiledStems.Contains(stem))
            return _batchLevelError;
        if (_hasBatchFailures && !_compiledStems.Contains(stem))
            return "batch write failed without a per-cell error message";
        return null;
    }
}

public static class WorldspaceBatchBridge
{
    public const string BakerSingletonName = GardenBakerConverterBridge.BakerSingletonName;
    public const string BakeWorldspaceCellsBatchMethod = "bake_worldspace_cells_batch";
    public const int DefaultChunkSize = 256;
    public const int MinThreads = 1;
    public const int MaxThreads = 64;
    public const int DefaultManifestCheckpointInterval = 5000;

    private static readonly Lazy<bool> _hasWorldspaceBatch =
        new(() => GardenBakerConverterBridge.ProbeBakerMethod(BakeWorldspaceCellsBatchMethod));

    public static bool IsAvailable() => _hasWorldspaceBatch.Value;

    public static WorldspaceBatchErrorLookup CreateErrorLookup(WorldspaceCellBatchResult batchResult) =>
        new(batchResult);

    public static int ResolveThreads(int requested) =>
        requested > 0
            ? Math.Clamp(requested, MinThreads, MaxThreads)
            : Math.Clamp(System.Environment.ProcessorCount, MinThreads, MaxThreads);

    public static bool ShouldPersistManifest(int compiledScenes, int lastWrittenAt, int interval = DefaultManifestCheckpointInterval) =>
        compiledScenes - lastWrittenAt >= Math.Max(1, interval);

    public static IReadOnlyList<IReadOnlyList<WorldspaceCellBatchEntry>> ChunkCells(
        IReadOnlyList<WorldspaceCellBatchEntry> cells,
        int chunkSize = DefaultChunkSize)
    {
        if (cells.Count == 0)
            return Array.Empty<IReadOnlyList<WorldspaceCellBatchEntry>>();

        int size = Math.Max(1, chunkSize);
        int chunkCount = (cells.Count + size - 1) / size;
        var chunks = new List<IReadOnlyList<WorldspaceCellBatchEntry>>(chunkCount);
        for (int offset = 0; offset < cells.Count; offset += size)
        {
            int count = Math.Min(size, cells.Count - offset);
            var chunk = new WorldspaceCellBatchEntry[count];
            for (int i = 0; i < count; i++)
                chunk[i] = cells[offset + i];
            chunks.Add(chunk);
        }
        return chunks;
    }

    public static Dictionary<string, object> BuildCellEntries(WorldspaceCellBatchEntry entry)
    {
        var extList = new List<Dictionary<string, object>>(entry.ExtResources.Count);
        for (int i = 0; i < entry.ExtResources.Count; i++)
        {
            var ext = entry.ExtResources[i];
            extList.Add(new Dictionary<string, object>(3, StringComparer.Ordinal)
            {
                ["type"] = ext.Type,
                ["path"] = ext.Path,
                ["id"] = ext.Id,
            });
        }

        var subList = new List<Dictionary<string, object>>(entry.SubResources.Count);
        for (int i = 0; i < entry.SubResources.Count; i++)
        {
            subList.Add(new Dictionary<string, object>(1, StringComparer.Ordinal)
            {
                ["raw_block"] = entry.SubResources[i],
            });
        }

        var extraSections = new string[entry.ExtraSections.Count];
        for (int i = 0; i < entry.ExtraSections.Count; i++)
            extraSections[i] = entry.ExtraSections[i];

        var dict = new Dictionary<string, object>(8, StringComparer.Ordinal)
        {
            ["stem"] = entry.Stem,
            ["root_name"] = string.IsNullOrEmpty(entry.RootName) ? "Cell" : entry.RootName,
            ["ext_resources"] = extList,
            ["sub_resources"] = subList,
            ["extra_sections"] = extraSections,
        };
        if (!string.IsNullOrEmpty(entry.RootRawLines))
            dict["root_raw_lines"] = entry.RootRawLines;
        if (!string.IsNullOrEmpty(entry.FailureMarkerPath))
            dict["failure_marker_path"] = entry.FailureMarkerPath!;
        if (!string.IsNullOrEmpty(entry.FailureMarkerText))
            dict["failure_marker_text"] = entry.FailureMarkerText!;
        return dict;
    }

    public static Dictionary<string, object> BuildBatchSpec(
        string outDir,
        IReadOnlyList<WorldspaceCellBatchEntry> cells,
        int threads = 0,
        bool overwrite = true)
    {
        var cellDicts = new List<Dictionary<string, object>>(cells.Count);
        for (int i = 0; i < cells.Count; i++)
            cellDicts.Add(BuildCellEntries(cells[i]));

        return new Dictionary<string, object>(4, StringComparer.Ordinal)
        {
            ["out_dir"] = outDir,
            ["threads"] = ResolveThreads(threads),
            ["overwrite"] = overwrite,
            ["cells"] = cellDicts,
        };
    }

    public static WorldspaceCellBatchResult BakeBatch(
        string outDir,
        IReadOnlyList<WorldspaceCellBatchEntry> cells,
        int threads = 0,
        bool overwrite = true,
        int chunkSize = DefaultChunkSize,
        Func<bool>? supportsProbe = null,
        Func<Dictionary<string, object>, IReadOnlyDictionary<string, object>>? invoker = null)
    {
        if (cells.Count == 0)
            return new WorldspaceCellBatchResult(0, 0, 0, 0, 0, Array.Empty<string>(), Array.Empty<WorldspaceCellBatchError>());

        bool available = supportsProbe != null ? supportsProbe() : IsAvailable();
        if (!available && invoker == null)
            return BakeBatchFallback(outDir, cells, overwrite);

        int resolvedThreads = ResolveThreads(threads);
        var chunks = ChunkCells(cells, chunkSize);
        int compiled = 0, skipped = 0, failed = 0, threadsUsed = 0;
        long elapsedMs = 0;
        var compiledStems = new List<string>(cells.Count);
        var errors = new List<WorldspaceCellBatchError>();

        for (int i = 0; i < chunks.Count; i++)
        {
            var spec = BuildBatchSpec(outDir, chunks[i], resolvedThreads, overwrite);
            var rawResult = invoker != null ? invoker(spec) : InvokeNativeBaker(spec);
            var parsed = ParseBatchResult(rawResult);
            compiled += parsed.Compiled;
            skipped += parsed.Skipped;
            failed += parsed.Failed;
            threadsUsed = Math.Max(threadsUsed, parsed.ThreadsUsed);
            elapsedMs += parsed.ElapsedMs;
            if (parsed.CompiledStems.Length > 0)
                compiledStems.AddRange(parsed.CompiledStems);
            if (parsed.Errors.Length > 0)
                errors.AddRange(parsed.Errors);
        }

        return new WorldspaceCellBatchResult(
            compiled, skipped, failed, threadsUsed, elapsedMs,
            compiledStems.ToArray(), errors.ToArray());
    }

    public static WorldspaceCellBatchResult ParseBatchResult(IReadOnlyDictionary<string, object> dict)
    {
        int compiled = GardenBakerConverterBridge.ReadInt(dict, "compiled");
        int skipped = GardenBakerConverterBridge.ReadInt(dict, "skipped");
        int failed = GardenBakerConverterBridge.ReadInt(dict, "failed");
        int threadsUsed = GardenBakerConverterBridge.ReadInt(dict, "threads_used");
        long elapsedMs = GardenBakerConverterBridge.ReadLong(dict, "elapsed_ms");
        string[] compiledStems = ReadStringArray(dict, "compiled_stems");
        WorldspaceCellBatchError[] errors = ReadErrors(dict, "errors");
        return new WorldspaceCellBatchResult(compiled, skipped, failed, threadsUsed, elapsedMs, compiledStems, errors);
    }

    public static string FormatSceneText(WorldspaceCellBatchEntry entry)
    {
        var sb = new StringBuilder();
        int loadSteps = entry.ExtResources.Count + entry.SubResources.Count + 1;
        sb.Append(string.Create(CultureInfo.InvariantCulture, $"[gd_scene load_steps={loadSteps} format=3]\n\n"));
        for (int i = 0; i < entry.ExtResources.Count; i++)
        {
            var ext = entry.ExtResources[i];
            sb.Append($"[ext_resource type=\"{ext.Type}\" path=\"{CellCompiler.EscapeString(ext.Path)}\" id=\"{ext.Id}\"]\n");
        }
        if (entry.SubResources.Count > 0)
        {
            sb.Append('\n');
            for (int i = 0; i < entry.SubResources.Count; i++)
            {
                var sr = entry.SubResources[i];
                sb.Append(sr);
                if (sr.Length > 0 && sr[^1] != '\n') sb.Append('\n');
            }
        }
        var rootName = string.IsNullOrEmpty(entry.RootName) ? "Cell" : entry.RootName;
        sb.Append($"\n[node name=\"{rootName}\" type=\"Node3D\"]\n");
        if (!string.IsNullOrEmpty(entry.RootRawLines))
        {
            sb.Append(entry.RootRawLines);
            if (entry.RootRawLines[^1] != '\n') sb.Append('\n');
        }
        sb.Append('\n');
        for (int i = 0; i < entry.ExtraSections.Count; i++)
            sb.Append(entry.ExtraSections[i]);
        return sb.ToString();
    }

    private static WorldspaceCellBatchResult BakeBatchFallback(
        string outDir,
        IReadOnlyList<WorldspaceCellBatchEntry> cells,
        bool overwrite)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Directory.CreateDirectory(outDir);
        ProcessTemp.SweepDeadInOnce(outDir, CellCompiler.TempSceneSuffix, unparsedIsLegacy: true);

        int compiled = 0, skipped = 0, failed = 0;
        var compiledStems = new List<string>(cells.Count);
        var errors = new List<WorldspaceCellBatchError>();

        for (int i = 0; i < cells.Count; i++)
        {
            var entry = cells[i];
            var outAbs = Path.Combine(outDir, $"{entry.Stem}.tscn");
            if (!overwrite && File.Exists(outAbs) && new FileInfo(outAbs).Length > 0)
            {
                skipped++;
                continue;
            }
            try
            {
                var text = FormatSceneText(entry);
                var tmp = ProcessTemp.PathFor(Path.Combine(outDir, entry.Stem), CellCompiler.TempSceneSuffix);
                File.WriteAllText(tmp, text);
                if (!string.IsNullOrEmpty(entry.FailureMarkerPath) && !string.IsNullOrEmpty(entry.FailureMarkerText))
                    File.WriteAllText(entry.FailureMarkerPath!, entry.FailureMarkerText!);
                ProcessTemp.MoveWithRetry(tmp, outAbs);
                if (!string.IsNullOrEmpty(entry.FailureMarkerPath) && string.IsNullOrEmpty(entry.FailureMarkerText) && File.Exists(entry.FailureMarkerPath!))
                    File.Delete(entry.FailureMarkerPath!);
                compiled++;
                compiledStems.Add(entry.Stem);
            }
            catch (Exception ex) when (ex is not CellCompileAbortedException)
            {
                failed++;
                errors.Add(new WorldspaceCellBatchError(entry.Stem, ex.Message));
            }
        }

        sw.Stop();
        return new WorldspaceCellBatchResult(compiled, skipped, failed, 1, sw.ElapsedMilliseconds, compiledStems.ToArray(), errors.ToArray());
    }

    private static Dictionary<string, object> InvokeNativeBaker(Dictionary<string, object> spec)
    {
        var baker = Engine.GetSingleton(BakerSingletonName);
        if (baker == null || !baker.HasMethod(BakeWorldspaceCellsBatchMethod))
            throw new NotSupportedException($"GardenTextureBaker.{BakeWorldspaceCellsBatchMethod} is not available in this Godot binary.");

        var godotSpec = GardenBakerConverterBridge.ToGodotDict(spec);
        var raw = baker.Call(BakeWorldspaceCellsBatchMethod, godotSpec).AsGodotDictionary();
        return ConvertGodotResult(raw);
    }

    private static Dictionary<string, object> ConvertGodotResult(GodotDict raw)
    {
        var result = new Dictionary<string, object>(raw.Count, StringComparer.Ordinal);
        foreach (var key in raw.Keys)
        {
            string k = key.AsString();
            var v = raw[key];
            result[k] = v.VariantType switch
            {
                Variant.Type.Int => v.AsInt64(),
                Variant.Type.Float => v.AsDouble(),
                Variant.Type.Bool => v.AsBool(),
                Variant.Type.String => v.AsString(),
                Variant.Type.PackedStringArray => v.AsStringArray(),
                Variant.Type.Array => ConvertVariantArray(v.AsGodotArray()),
                _ => v.ToString(),
            };
        }
        return result;
    }

    private static object ConvertVariantArray(GodotArray arr)
    {
        var list = new List<object>(arr.Count);
        for (int i = 0; i < arr.Count; i++)
        {
            var item = arr[i];
            if (item.VariantType == Variant.Type.Dictionary)
                list.Add(ConvertGodotResult(item.AsGodotDictionary()));
            else
                list.Add(item.AsString());
        }
        return list;
    }

    private static string[] ReadStringArray(IReadOnlyDictionary<string, object> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val == null)
            return Array.Empty<string>();
        if (val is string[] arr) return arr;
        if (val is IReadOnlyList<string> strList)
        {
            var copy = new string[strList.Count];
            for (int i = 0; i < strList.Count; i++) copy[i] = strList[i];
            return copy;
        }
        if (val is IReadOnlyList<object> objList)
        {
            var copy = new string[objList.Count];
            for (int i = 0; i < objList.Count; i++) copy[i] = Convert.ToString(objList[i]) ?? "";
            return copy;
        }
        return Array.Empty<string>();
    }

    private static WorldspaceCellBatchError[] ReadErrors(IReadOnlyDictionary<string, object> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val == null)
            return Array.Empty<WorldspaceCellBatchError>();
        if (val is WorldspaceCellBatchError[] typed) return typed;
        if (val is IReadOnlyList<object> list)
        {
            var errors = new List<WorldspaceCellBatchError>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is IReadOnlyDictionary<string, object> entry)
                    errors.Add(new WorldspaceCellBatchError(
                        GardenBakerConverterBridge.ReadString(entry, "stem"),
                        GardenBakerConverterBridge.ReadString(entry, "error")));
                else if (list[i] is string msg)
                    errors.Add(new WorldspaceCellBatchError("", msg));
            }
            return errors.ToArray();
        }
        if (val is IReadOnlyList<Dictionary<string, object>> dictList)
        {
            var errors = new WorldspaceCellBatchError[dictList.Count];
            for (int i = 0; i < dictList.Count; i++)
                errors[i] = new WorldspaceCellBatchError(
                    GardenBakerConverterBridge.ReadString(dictList[i], "stem"),
                    GardenBakerConverterBridge.ReadString(dictList[i], "error"));
            return errors;
        }
        return Array.Empty<WorldspaceCellBatchError>();
    }
}
