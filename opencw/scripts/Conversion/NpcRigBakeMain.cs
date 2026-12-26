using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

public partial class NpcRigBakeMain : Node
{
    public int Baked { get; private set; }
    public int Skipped { get; private set; }
    public int Unbakeable { get; private set; }

    private sealed class BatchCounts
    {
        public int Baked;
        public int Skipped;
        public int Unbakeable;
        public int Regressed;
        public int Errors;
        public int ShapeSplitWarnings;
        public long ElapsedMs;
    }

    private sealed record ChunkBakeContext(
        string RadicleLibPath,
        int Workers,
        long MaxMemoryMb,
        bool EffectiveSkip,
        HashSet<string> SpawnedKeys,
        BatchCounts Counts,
        Dictionary<string, IReadOnlyList<Dictionary<string, object>>?> SkeletonBonesCache,
        string? EyeStamp);

    public readonly record struct FileSnapshot(bool Exists, long Length, long LastWriteUtcTicks);

    public sealed class Args
    {
        public string? ManifestArg;
        public int CenterX, CenterY, Radius = -1;
        public bool CenterSet;
        public readonly List<string> Scenes = new();
        public readonly List<string> Expect = new();
        public readonly List<string> Npcs = new();
        public string? Mo2;
        public string? Profile;
        public string? DataFolder;
        public string? CacheRoot;
        public bool SkipExisting;
        public bool AllNpcs;
        public int Limit;
        public int Passes = 1;
        public int Workers;
        public string? Error;
    }

    public static Args ParseArgs(string[] raw)
    {
        var a = new Args();
        string? parseError = OptionSet.Parse(raw, a, onUnknown: token => a.Error ??= $"unknown argument {token}.");
        a.Error ??= parseError;
        if (a.Error == null && a.ManifestArg == null && a.Scenes.Count == 0 && a.Npcs.Count == 0 && !a.AllNpcs) a.Error = "give --manifest, --scenes, --npc, and/or --all-npcs.";
        if (a.Error == null && (a.Radius >= 0 || a.CenterSet) && a.ManifestArg == null) a.Error = "--center/--radius need --manifest.";
        if (a.Error == null && a.Radius >= 0 != a.CenterSet) a.Error = "--center and --radius go together.";
        return a;
    }

    private static readonly CliOptionSet<Args> OptionSet = BuildOptionSet();

    private static CliOptionSet<Args> BuildOptionSet() =>
        new CliOptionSet<Args>()
            .String("--manifest", (a, v) => a.ManifestArg = v, "--manifest is missing its value.")
            .String("--scenes", (a, v) => a.Scenes.AddRange(Split(v)), "--scenes is missing its value.")
            .String("--expect", (a, v) => a.Expect.AddRange(Split(v)), "--expect is missing its value.")
            .String("--npc", (a, v) => a.Npcs.AddRange(Split(v)), "--npc is missing its value.")
            .String("--mo2", (a, v) => a.Mo2 = v, "--mo2 is missing its value.")
            .String("--profile", (a, v) => a.Profile = v, "--profile is missing its value.")
            .String("--data-folder", (a, v) => a.DataFolder = v, "--data-folder is missing its value.")
            .String("--cache-root", (a, v) => a.CacheRoot = v, "--cache-root is missing its value.")
            .Flag("--skip-existing", a => a.SkipExisting = true)
            .Flag("--all-npcs", a => a.AllNpcs = true)
            .Int("--limit", (a, v) => a.Limit = v, "--limit expects a non-negative integer.", min: 0)
            .String("--parent-pid", (_, _) => { })
            .String("--max-memory-mb", (_, _) => { })
            .Int("--passes", (a, v) => a.Passes = v, "--passes expects an integer of 1 or more.", min: 1)
            .Int("--workers", (a, v) => a.Workers = v, "--workers expects an integer of 1 or more.", min: 1)
            .Int("--threads", (a, v) => a.Workers = v, "--threads expects an integer of 1 or more.", min: 1)
            .Int("--radius", (a, v) => a.Radius = v, "--radius expects a non-negative integer.", min: 0)
            .IntPair("--center", (a, x, y) => { a.CenterX = x; a.CenterY = y; a.CenterSet = true; }, "--center expects x,y, e.g. 4,-3.");

    private static string[] Split(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static List<string> ManifestScenes(string manifestJson, string manifestDir, int centerX, int centerY, int radius)
    {
        if (WorldspaceManifest.Parse(manifestJson, out var error) is not { } manifest)
            throw new InvalidDataException($"invalid manifest: {error}");
        return manifest.CellScenePaths(centerX, centerY, radius)
            .Select(scene => Path.Combine(manifestDir, scene))
            .ToList();
    }

    public override void _Ready()
    {
        NpcStrandHair.HairDisabled = true;
        var raw = OS.GetCmdlineUserArgs();
        ChildGuard.Start(raw);
        int code;
        try { code = Run(ParseArgs(raw), ChildGuard.Parse(raw)); }
        catch (Exception ex) { GD.PrintErr($"[NpcBake] {ex}"); code = 1; }
        finally { TextureService.Shutdown(); }
        GetTree().Quit(code);
    }

    private (int Markers, int Spawned)? BakeScene(string path, HashSet<string> spawnedKeys, HashSet<string> markerKeys)
    {
        using var packed = ResourceLoader.Load<PackedScene>(path);
        if (packed?.Instantiate<Node3D>() is not { } root) return null;
        try { AddChild(root); }
        catch (Exception ex) { GD.PrintErr($"[NpcBake] {path}: {ex.Message}"); root.Free(); return null; }
        var found = new List<Node3D>();
        foreach (var node in GetTree().GetNodesInGroup(NpcPuppetSpawner.MarkerGroup))
            if (node is Node3D m && root.IsAncestorOf(m)) found.Add(m);
        foreach (var m in found) markerKeys.Add(m.GetMeta(NpcPuppetSpawner.BaseKeyMeta, "").AsString());
        int enabled = found.Count(ActorEnableState.IsEnabled);
        int n = NpcPuppetSpawner.SpawnCell(root);
        if (root.GetNodeOrNull(NpcPuppetSpawner.PuppetsName) is { } puppets)
            foreach (var puppet in puppets.GetChildren())
            {
                spawnedKeys.Add(puppet.GetMeta(NpcPuppetSpawner.BaseKeyMeta, "").AsString());
                spawnedKeys.Add(puppet.GetMeta(NpcPuppetSpawner.ResolvedMeta, "").AsString());
            }
        GD.Print($"[NpcBake] {Path.GetFileName(path)}: {n} of {enabled} enabled marker(s) spawned ({found.Count} total).");
        RemoveChild(root);
        root.Free();
        return (enabled, n);
    }

    private int Run(Args a, ChildGuardOptions guard)
    {
        if (a.Error != null) { GD.PrintErr($"[NpcBake] {a.Error}"); return 2; }
        if (!string.IsNullOrWhiteSpace(a.CacheRoot))
            ProjectSettings.SetSetting("garden/assets/cache_root", ProjectSettings.GlobalizePath(a.CacheRoot));
        var source = EnsureRecordsLoaded(a);
        var spawnedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var markerKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        NifSkinConverter.ResetSplitSegmentSkipCount();
        NifSkinConverter.SuppressSplitSegmentWarnings = true;
        try
        {
            string? recordsStamp = source is not null && ConvertFingerprint.Records(source) is { } records ? ConvertFingerprint.Stamp(records) : null;
            int npcFailed = BakeDirectNpcs(a, ConvertCacheProbe.EyeRigStamp(recordsStamp), spawnedKeys);
            int allNpcTotal = 0;
            if (a.AllNpcs)
            {
                var outcome = BakeAllNpcs(a, guard, recordsStamp, spawnedKeys, out allNpcTotal);
                if (outcome == AllNpcsOutcome.Paused)
                    return ChildExit.ChunkDone;
                if (outcome == AllNpcsOutcome.Failed)
                    return 1;
            }
            var scenes = CollectScenes(a);
            var results = RunScenePasses(a, scenes, spawnedKeys, markerKeys, out int loadFailed);
            int markers = results.Values.Sum(r => r.Markers), spawned = results.Values.Sum(r => r.Spawned);
            var missing = ReportExpected(a.Expect, spawnedKeys, markerKeys);
            int splitSkips = NifSkinConverter.SplitSegmentSkipCount;
            if (splitSkips > 0)
                GD.Print($"[NpcBake] NifSkinConverter: {splitSkips} split/remapped shape(s) skipped body segment attachment.");
            GD.Print($"[NpcBake] SUMMARY cells={scenes.Count} npcs={a.Npcs.Count} allNpcs={allNpcTotal} npcFailed={npcFailed} loadFailed={loadFailed} markers={markers} spawned={spawned} expectMissing={missing.Count}");
            return (scenes.Count == 0 && a.Npcs.Count == 0 && !a.AllNpcs) || npcFailed > 0 || loadFailed > 0 || missing.Count > 0 ? 1 : 0;
        }
        finally
        {
            NifSkinConverter.SuppressSplitSegmentWarnings = false;
        }
    }

    private static GameDataSource? EnsureRecordsLoaded(Args a)
    {
        if (GameLoader.ActiveRecords != null) return null;
        var source = GameDataSource.Resolve(a.Mo2, a.Profile, a.DataFolder, ToolPaths.Fallout4Root);
        if (source != null)
        {
            source.Load();
            GameLoader.ApplyAssetRoots(ConvertStageMain.AssetRoots(source));
        }
        else GameLoader.BuildEnvironment();
        return source;
    }

    private static List<string> CollectScenes(Args a)
    {
        var scenes = new List<string>();
        if (a.ManifestArg != null)
            scenes.AddRange(ManifestScenes(File.ReadAllText(a.ManifestArg), Path.GetDirectoryName(Path.GetFullPath(a.ManifestArg))!, a.CenterX, a.CenterY, a.Radius));
        scenes.AddRange(a.Scenes);
        return scenes;
    }

    private Dictionary<string, (int Markers, int Spawned)> RunScenePasses(Args a, List<string> scenes, HashSet<string> spawnedKeys, HashSet<string> markerKeys, out int loadFailed)
    {
        var results = new Dictionary<string, (int Markers, int Spawned)>();
        loadFailed = 0;
        for (int pass = 1; pass <= a.Passes && scenes.Count > 0; pass++)
        {
            var todo = scenes.Where(path => !results.TryGetValue(path, out var r) || r.Spawned < r.Markers).ToList();
            if (todo.Count == 0) break;
            NpcPuppetSpawner.ResetBakeState();
            loadFailed = 0;
            int gained = 0;
            foreach (var path in todo)
            {
                if (BakeScene(path, spawnedKeys, markerKeys) is not { } now) { GD.PrintErr($"[NpcBake] cannot load {path}"); loadFailed++; continue; }
                int before = results.TryGetValue(path, out var prev) ? prev.Spawned : -1;
                gained += Math.Max(0, now.Spawned - Math.Max(before, 0));
                results[path] = (now.Markers, Math.Max(now.Spawned, before));
            }
            GD.Print($"[NpcBake] pass {pass}: {todo.Count} cell(s), {gained} more spawned.");
            if (gained == 0 && pass > 1) break;
        }
        return results;
    }

    private static List<string> ReportExpected(List<string> expected, HashSet<string> spawnedKeys, HashSet<string> markerKeys)
    {
        foreach (var k in expected)
        {
            string markerState = markerKeys.Contains(k) ? "present" : "absent";
            string puppetState = spawnedKeys.Contains(k) ? "spawned" : "not spawned";
            GD.Print($"[NpcBake] expect {k}: marker {markerState}, puppet {puppetState}.");
        }
        return expected.Where(k => !spawnedKeys.Contains(k)).ToList();
    }

    private const int AllNpcsChunkSize = 128;

    private enum AllNpcsOutcome
    {
        Completed,
        Paused,
        Failed,
    }

    private AllNpcsOutcome BakeAllNpcs(Args a, ChildGuardOptions guard, string? recordsStamp, HashSet<string> spawnedKeys, out int totalNpcs)
    {
        totalNpcs = 0;
        if (GameLoader.ActiveRecords is not { } records)
        {
            GD.PrintErr("[NpcBake] --all-npcs: active Radicle records are not loaded.");
            return AllNpcsOutcome.Failed;
        }
        NpcRigBatchBridge.EnsureSupported();
        string? radicleLibPath = RadicleNativePath.ResolveLibraryPath();
        if (string.IsNullOrWhiteSpace(radicleLibPath))
        {
            GD.PrintErr("[NpcBake] --all-npcs: Radicle native library path could not be resolved.");
            return AllNpcsOutcome.Failed;
        }
        var keys = CollectAllNpcKeys(new RadicleRecordReader(records));
        totalNpcs = keys.Count;
        int targetCount = a.Limit > 0 ? Math.Min(a.Limit, totalNpcs) : totalNpcs;
        GD.Print($"[NpcBake] --all-npcs: {targetCount:N0} of {totalNpcs:N0} winning NPC_ records queued (workers={a.Workers}).");
        string? expectedStamp = ResolveAllNpcsStamp(a, recordsStamp, out string stampAbs, out bool effectiveSkip);
        string resumeAbs = stampAbs + ".resume";
        string resumeStamp = ConvertCacheProbe.AllNpcsResumeStamp(recordsStamp);
        var (startIndex, priorRegressed) = ReadResumeState(resumeAbs, resumeStamp, targetCount);
        if (startIndex > 0)
            GD.Print($"[NpcBake] --all-npcs: resuming from index {startIndex}/{targetCount} (prior regressed={priorRegressed}).");
        NpcPuppetSpawner.ResetBakeState();

        var counts = new BatchCounts { Regressed = priorRegressed };
        var skeletonCache = new Dictionary<string, IReadOnlyList<Dictionary<string, object>>?>(StringComparer.OrdinalIgnoreCase);
        var ctx = new ChunkBakeContext(radicleLibPath, a.Workers, guard.MaxMemoryMb, effectiveSkip, spawnedKeys, counts, skeletonCache, ConvertCacheProbe.EyeRigStamp(recordsStamp));
        var outcome = ProcessAllNpcChunks(keys, startIndex, targetCount, ctx, out int nextIndex);
        Baked += counts.Baked;
        Skipped += counts.Skipped;
        Unbakeable += counts.Unbakeable;

        if (outcome == AllNpcsOutcome.Paused)
        {
            WriteResumeState(resumeAbs, resumeStamp, nextIndex, counts.Regressed);
            return outcome;
        }
        if (outcome == AllNpcsOutcome.Completed)
        {
            DeleteResumeIndex(resumeAbs);
            if (a.Limit <= 0 && counts.Regressed == 0 && counts.Errors == 0 && expectedStamp is { } stamp)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(stampAbs)!);
                File.WriteAllText(stampAbs, stamp);
            }
        }
        return outcome;
    }

    private static List<(Radicle.Interop.FormKey Key, string Formatted)> CollectAllNpcKeys(RadicleRecordReader records) =>
        records.Winners("NPC_")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(formatted => formatted, StringComparer.OrdinalIgnoreCase)
            .Select(formatted => GameLoader.TryParseKey(formatted, out var fk) ? (Key: fk, Formatted: formatted) : default)
            .Where(item => !string.IsNullOrEmpty(item.Formatted))
            .ToList();

    private static (int StartIndex, int Regressed) ReadResumeState(string resumeAbs, string resumeStamp, int targetCount)
    {
        if (!File.Exists(resumeAbs)) return (0, 0);
        var lines = File.ReadAllLines(resumeAbs);
        if (lines.Length < 2) return (0, 0);
        if (!string.Equals(lines[0], resumeStamp, StringComparison.Ordinal)) return (0, 0);
        if (!int.TryParse(lines[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) || idx <= 0 || idx >= targetCount)
            return (0, 0);
        int regressed = lines.Length >= 3 && int.TryParse(lines[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) && r > 0 ? r : 0;
        return (idx, regressed);
    }

    private static void WriteResumeState(string resumeAbs, string resumeStamp, int nextIndex, int regressed)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(resumeAbs)!);
        File.WriteAllText(resumeAbs, $"{resumeStamp}\n{nextIndex}\n{regressed}\n");
    }

    private static void DeleteResumeIndex(string resumeAbs)
    {
        if (File.Exists(resumeAbs))
            File.Delete(resumeAbs);
    }

    private static string? ResolveAllNpcsStamp(Args a, string? recordsStamp, out string stampAbs, out bool effectiveSkip)
    {
        string rootAbs = !string.IsNullOrWhiteSpace(a.CacheRoot)
            ? ProjectSettings.GlobalizePath(a.CacheRoot)
            : ProjectSettings.GlobalizePath("user://garden/cache");
        stampAbs = Path.Combine(rootAbs, ConvertCacheProbe.AllNpcsStampFile);
        bool loadOrderChanged = recordsStamp is not null
            && File.Exists(stampAbs)
            && !File.ReadAllText(stampAbs).StartsWith(recordsStamp + "\n", StringComparison.Ordinal);
        effectiveSkip = a.SkipExisting && !loadOrderChanged;
        if (loadOrderChanged)
            GD.Print("[NpcBake] --all-npcs: load order changed; ignoring --skip-existing to rebuild stale rigs.");
        return ConvertCacheProbe.AllNpcsStamp(recordsStamp);
    }

    private static AllNpcsOutcome ProcessAllNpcChunks(
        List<(Radicle.Interop.FormKey Key, string Formatted)> keys,
        int startIndex,
        int targetCount,
        ChunkBakeContext ctx,
        out int nextIndex)
    {
        int index = startIndex;
        var counts = ctx.Counts;
        while (index < targetCount)
        {
            if (PauseForMemoryCeiling(index, targetCount, counts, ctx.MaxMemoryMb))
            {
                nextIndex = index;
                return counts.Errors > 0 ? AllNpcsOutcome.Failed : AllNpcsOutcome.Paused;
            }
            var chunkSpecs = CollectNpcChunkSpecs(keys, ref index, targetCount, ctx);
            if (chunkSpecs.Count == 0)
                continue;
            if (!BakeNpcChunk(ctx, chunkSpecs))
            {
                nextIndex = index;
                return AllNpcsOutcome.Failed;
            }
            GD.Print($"[NpcBake] --all-npcs progress {index}/{targetCount} (baked={counts.Baked}, skipped={counts.Skipped}, unbakeable={counts.Unbakeable}, {ChildGuard.WorkingSetMb():N0} MB)");
        }
        nextIndex = index;
        if (counts.Errors > 0)
        {
            GD.PrintErr($"[NpcBake] --all-npcs: {counts.Errors} NPC(s) hit retryable errors; stage not complete.");
            return AllNpcsOutcome.Failed;
        }
        GD.Print(
            $"[NpcBake] --all-npcs finished via C++ GardenTextureBaker.bake_npc_rigs_batch: " +
            $"baked={counts.Baked}, skipped={counts.Skipped}, unbakeable={counts.Unbakeable}, " +
            $"regressed={counts.Regressed}, shapeSplitWarnings={counts.ShapeSplitWarnings}, errors={counts.Errors}, elapsed={counts.ElapsedMs} ms.");
        return AllNpcsOutcome.Completed;
    }

    private static List<NpcRigBatchSpec> CollectNpcChunkSpecs(
        List<(Radicle.Interop.FormKey Key, string Formatted)> keys,
        ref int index,
        int targetCount,
        ChunkBakeContext ctx)
    {
        var specs = new List<NpcRigBatchSpec>(Math.Min(AllNpcsChunkSize, targetCount - index));
        while (index < targetCount && specs.Count < AllNpcsChunkSize)
        {
            var (key, npcKey) = keys[index++];
            if (ctx.EffectiveSkip && SkipsNpc(npcKey, !NpcBakeQueue.NeedsBake(npcKey, 0), () => LeftForGame(key, ctx.EyeStamp), ctx.SpawnedKeys))
            {
                ctx.Counts.Skipped++;
                continue;
            }
            if (TryCollectNpcSpec(key, npcKey, ctx.SkeletonBonesCache, out var retryError) is { } spec)
                specs.Add(spec);
            else if (retryError != null)
            {
                GD.PrintErr($"[NpcBake] {npcKey}: {retryError}");
                ctx.Counts.Errors++;
            }
            else
            {
                ctx.Counts.Unbakeable++;
                if (NpcRigSharing.HasAnySceneFor(key))
                    ctx.Counts.Regressed++;
            }
        }
        return specs;
    }

    private static bool BakeNpcChunk(ChunkBakeContext ctx, List<NpcRigBatchSpec> specs)
    {
        var counts = ctx.Counts;
        var preBakeSnapshots = CaptureFileSnapshots(specs);
        var result = NpcRigBatchBridge.BakeBatch(ctx.RadicleLibPath, specs, ctx.Workers);
        var bakedKeys = StampBakedSpecs(specs, result, preBakeSnapshots, ctx.EyeStamp, ctx.SpawnedKeys);
        counts.Baked += bakedKeys.Count;
        counts.Skipped += result.Skipped;
        counts.Unbakeable += result.Unbakeable;
        counts.Errors += result.Errors.Length;
        counts.ShapeSplitWarnings += result.ShapeSplitWarnings;
        counts.ElapsedMs += result.ElapsedMs;
        foreach (var spec in specs)
            if (!bakedKeys.Contains(spec.NpcKey) && spec.FormKey is { } fk && NpcRigSharing.HasAnySceneFor(fk))
                counts.Regressed++;
        foreach (var err in result.Errors)
            GD.PrintErr($"[NpcBake] C++ batch error: {err}");
        if (!HasBatchFailure(specs.Count, bakedKeys.Count, result.Unbakeable, result))
            return true;
        GD.PrintErr($"[NpcBake] --all-npcs chunk failed: errors={result.Errors.Length}, queued={specs.Count}, baked={bakedKeys.Count}, unbakeable={result.Unbakeable}.");
        return false;
    }

    private static bool PauseForMemoryCeiling(int index, int targetCount, BatchCounts counts, long maxMemoryMb)
    {
        if (counts.Baked <= 0 || !ChildGuard.NearCeiling(ChildGuard.WorkingSetMb(), maxMemoryMb))
            return false;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        if (!ChildGuard.NearCeiling(ChildGuard.WorkingSetMb(), maxMemoryMb))
            return false;
        GD.Print($"[NpcBake] --all-npcs paused at {index}/{targetCount} (baked={counts.Baked}, skipped={counts.Skipped}, unbakeable={counts.Unbakeable}); restarting to release memory ({ChildGuard.WorkingSetMb():N0} MB).");
        return true;
    }

    public static bool HasBatchFailure(int queuedSpecs, int stampedBaked, int totalUnbakeable, NpcRigBatchResult result)
    {
        if (result.Errors.Length > 0)
            return true;
        if (queuedSpecs > 0 && stampedBaked == 0 && totalUnbakeable > 0)
            return true;
        return false;
    }

    public static IReadOnlyList<Dictionary<string, object>>? TryLoadSkeletonBones(
        string skeletonEntry,
        Dictionary<string, IReadOnlyList<Dictionary<string, object>>?> cache,
        out string? retryError,
        Func<string, byte[]?>? readEntry = null,
        Func<byte[], PlainSkeleton>? decodeSkeleton = null,
        Action<string>? logError = null,
        Func<IReadOnlyList<string>?>? getIndexFailures = null)
    {
        retryError = null;
        if (string.IsNullOrWhiteSpace(skeletonEntry))
            return null;
        if (cache.TryGetValue(skeletonEntry, out var cached))
            return cached;
        try
        {
            var bytes = (readEntry ?? Ba2ExtractorService.ReadEntry)(skeletonEntry);
            if (bytes is not { Length: > 0 })
            {
                cache[skeletonEntry] = null;
                return null;
            }
            var plain = decodeSkeleton != null ? decodeSkeleton(bytes) : RadicleHkxPlain.Skeleton(bytes);
            var bones = NpcRigBatchBridge.BuildSkeletonBoneEntries(plain);
            cache[skeletonEntry] = bones;
            return bones;
        }
        catch (FileNotFoundException ex)
        {
            var indexFailures = getIndexFailures != null ? getIndexFailures() : TextureService.IndexFailures;
            if (indexFailures is { Count: > 0 })
            {
                retryError = $"skeleton '{skeletonEntry}' not found, but {indexFailures.Count} archive/root index failure(s) were recorded ({indexFailures[0]}); retry.";
                return null;
            }
            logError?.Invoke($"[NpcBake] failed to decode skeleton '{skeletonEntry}': {ex.Message}");
            cache[skeletonEntry] = null;
            return null;
        }
        catch (IOException ex)
        {
            retryError = $"failed to read skeleton '{skeletonEntry}': {ex.Message}; retry.";
            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
        {
            logError?.Invoke($"[NpcBake] failed to decode skeleton '{skeletonEntry}': {ex.Message}");
            cache[skeletonEntry] = null;
            return null;
        }
    }

    private static NpcRigBatchSpec? TryCollectNpcSpec(
        Radicle.Interop.FormKey key,
        string npcKey,
        Dictionary<string, IReadOnlyList<Dictionary<string, object>>?> skeletonCache,
        out string? retryError)
    {
        retryError = null;
        if (!NpcRigBaker.TryCollectBakePlan(key, npcKey, 0, 1, null, out var plan) || plan.Entries.Count == 0)
            return null;
        var skeletonBones = TryLoadSkeletonBones(plan.SkeletonEntry, skeletonCache, out retryError, logError: GD.PrintErr);
        if (retryError != null)
            return null;
        if (skeletonBones is not { Count: > 0 })
        {
            GD.Print($"[NpcBake] {npcKey}: skeleton '{plan.SkeletonEntry}' has no decoded bones; NPC is unbakeable.");
            return null;
        }
        string outputAbs = ProjectSettings.GlobalizePath(plan.ScenePath);
        string? outDir = Path.GetDirectoryName(outputAbs);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);
        var faceGenEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in plan.Visual.Parts)
            if (part.Source == Radicle.Interop.NpcVisualSource.FaceGen && !string.IsNullOrEmpty(part.MeshEntry))
                faceGenEntries.Add(NpcHeadParts.NormalizeMeshEntry(part.MeshEntry));
        var parts = new List<NpcRigPartSpec>(plan.Entries.Count);
        for (int i = 0; i < plan.Entries.Count; i++)
        {
            string entry = plan.Entries[i];
            if (!TextureService.TryResolveNif(entry, out var resolved, out var extractError) || resolved == null)
            {
                if (extractError != null)
                    retryError = $"part NIF '{entry}' is in an archive but extraction failed ({extractError}); retry.";
                else if (TextureService.IndexFailures is { Count: > 0 } indexFailures)
                    retryError = $"part NIF '{entry}' not found, but {indexFailures.Count} archive/root index failure(s) were recorded ({indexFailures[0]}); retry.";
                else
                    GD.Print($"[NpcBake] {npcKey}: part NIF '{entry}' is in no archive or loose files; NPC is unbakeable.");
                return null;
            }
            var headTex = plan.FaceGen?.TextureSetFor(entry);
            bool isHeadPart = headTex != null || faceGenEntries.Contains(NpcHeadParts.NormalizeMeshEntry(entry));
            parts.Add(new NpcRigPartSpec(
                NifPath: resolved,
                MaterialPath: null,
                IsHeadPart: isHeadPart));
        }
        var skinTint = plan.Visual.SkinTint is { Length: >= 3 } st ? st : null;
        var clips = NpcIdleClipConverter.ResolveClips(
            NpcClipSet.FromVisual(plan.Visual),
            plan.SkeletonEntry,
            plan.Visual.Female,
            plan.RaceRows);
        NpcIdle.Ensure(clips, plan.SkeletonEntry, "", "");
        var nodeMetadata = new Dictionary<string, object>(4, StringComparer.Ordinal)
        {
            [NpcPuppetMeta.IdleMeta] = clips.Idle ?? "",
            [NpcPuppetMeta.ClipsMeta] = clips.Serialize(),
            [NpcPuppetMeta.SkeletonMeta] = plan.SkeletonEntry,
            [NpcPuppetMeta.StubsMeta] = string.Join('\n', plan.Visual.Stubs),
        };

        return new NpcRigBatchSpec(
            NpcKey: npcKey,
            OutputPath: outputAbs,
            SkeletonPath: plan.SkeletonEntry,
            Parts: parts,
            Race: plan.Visual.RaceEditorId ?? "",
            Female: plan.Visual.Female,
            Scale: 1.0f,
            SkeletonBones: skeletonBones,
            SkinTint: skinTint,
            HairTint: plan.HairTint,
            GodotScenePath: plan.ScenePath,
            NodeMetadata: nodeMetadata,
            FormKey: key);
    }

    public static Dictionary<string, FileSnapshot> CaptureFileSnapshots(IReadOnlyList<NpcRigBatchSpec> specs)
    {
        var snapshots = new Dictionary<string, FileSnapshot>(specs.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (File.Exists(spec.OutputPath))
            {
                var info = new FileInfo(spec.OutputPath);
                snapshots[spec.NpcKey] = new FileSnapshot(true, info.Length, info.LastWriteTimeUtc.Ticks);
            }
            else
            {
                snapshots[spec.NpcKey] = new FileSnapshot(false, 0, 0);
            }
        }
        return snapshots;
    }

    public static HashSet<string> ResolveBakedKeys(
        IReadOnlyList<NpcRigBatchSpec> specs,
        NpcRigBatchResult result,
        IReadOnlyDictionary<string, FileSnapshot>? preBakeSnapshots)
    {
        var baked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (result.HasBakedKeys)
        {
            var reported = new HashSet<string>(result.BakedKeys ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                if (reported.Contains(spec.NpcKey) && File.Exists(spec.OutputPath))
                    baked.Add(spec.NpcKey);
            }
            return baked;
        }

        if (preBakeSnapshots == null)
            return baked;

        for (int i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (!File.Exists(spec.OutputPath))
                continue;
            if (!preBakeSnapshots.TryGetValue(spec.NpcKey, out var before) || !before.Exists)
            {
                baked.Add(spec.NpcKey);
                continue;
            }
            var after = new FileInfo(spec.OutputPath);
            if (after.Length != before.Length || after.LastWriteTimeUtc.Ticks != before.LastWriteUtcTicks)
                baked.Add(spec.NpcKey);
        }
        return baked;
    }

    private static HashSet<string> StampBakedSpecs(
        IReadOnlyList<NpcRigBatchSpec> specs,
        NpcRigBatchResult result,
        IReadOnlyDictionary<string, FileSnapshot> preBakeSnapshots,
        string? eyeStamp,
        HashSet<string> spawnedKeys)
    {
        var bakedKeys = ResolveBakedKeys(specs, result, preBakeSnapshots);
        for (int i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (!bakedKeys.Contains(spec.NpcKey))
                continue;
            if (!string.IsNullOrWhiteSpace(spec.GodotScenePath))
            {
                NpcRigSharing.InvalidateScene(spec.GodotScenePath);
                bool complete = GpakRigPackStore.EveryPartHasMaterial(spec.Parts.Select(p => p.MaterialPath));
                if (complete)
                    NpcRigSharing.StampScene(spec.GodotScenePath);
                else if (eyeStamp != null)
                    File.WriteAllText(spec.OutputPath + ConvertCacheProbe.RigLeftForGameSuffix, eyeStamp);
                if (complete && spec.FormKey is { } fk)
                {
                    if (spec.GodotScenePath == NpcRigSharing.SharedPath(fk))
                        NpcRigSharing.RetireSeeded(fk);
                    else
                        NpcRigSharing.RetireShared(fk);
                }
            }
            spawnedKeys.Add(spec.NpcKey);
        }
        return bakedKeys;
    }

    public static bool SkipsNpc(string npcKey, bool baked, Func<bool> leftForGame, HashSet<string> spawnedKeys)
    {
        if (!baked) return leftForGame();
        spawnedKeys.Add(npcKey);
        return true;
    }

    private static bool LeftForGame(Radicle.Interop.FormKey key, string? eyeStamp) =>
        Array.Exists(new[] { NpcRigSharing.SharedPath(key), NpcRigSharing.SeededPath(key, 0) },
            path => ConvertCacheProbe.RigLeftForGame(ProjectSettings.GlobalizePath(path), eyeStamp));

    private int BakeDirectNpcs(Args a, string? eyeStamp, HashSet<string> spawnedKeys)
    {
        if (a.Npcs.Count == 0) return 0;
        NpcRigBatchBridge.EnsureSupported();
        string? radicleLibPath = RadicleNativePath.ResolveLibraryPath();
        if (string.IsNullOrWhiteSpace(radicleLibPath))
        {
            GD.PrintErr("[NpcBake] Radicle native library path could not be resolved.");
            return a.Npcs.Count;
        }
        NpcPuppetSpawner.ResetBakeState();
        int failed = 0;
        int skipped = 0;
        var specs = new List<NpcRigBatchSpec>(a.Npcs.Count);
        var skeletonCache = new Dictionary<string, IReadOnlyList<Dictionary<string, object>>?>(StringComparer.OrdinalIgnoreCase);
        foreach (var npcKey in a.Npcs)
        {
            if (!GameLoader.TryParseKey(npcKey, out var key) || Path.GetFileName(key.Plugin) != key.Plugin)
            {
                GD.PrintErr($"[NpcBake] invalid NPC form key '{npcKey}'.");
                failed++;
                continue;
            }
            if (a.SkipExisting && SkipsNpc(npcKey, !NpcBakeQueue.NeedsBake(npcKey, 0), () => LeftForGame(key, eyeStamp), spawnedKeys))
            {
                GD.Print($"[NpcBake] {npcKey} already baked or left for the game; skipped.");
                skipped++;
                continue;
            }
            if (TryCollectNpcSpec(key, npcKey, skeletonCache, out _) is { } spec)
                specs.Add(spec);
            else
            {
                GD.PrintErr($"[NpcBake] {npcKey}: failed to collect NPC rig spec.");
                failed++;
            }
        }
        if (specs.Count > 0)
        {
            var preBakeSnapshots = CaptureFileSnapshots(specs);
            var result = NpcRigBatchBridge.BakeBatch(radicleLibPath, specs, a.Workers);
            var bakedKeys = StampBakedSpecs(specs, result, preBakeSnapshots, eyeStamp, spawnedKeys);
            Baked += bakedKeys.Count;
            Skipped += skipped + result.Skipped;
            Unbakeable += result.Unbakeable;
            foreach (var spec in specs)
            {
                if (bakedKeys.Contains(spec.NpcKey))
                    GD.Print($"[NpcBake] {spec.NpcKey} -> {spec.OutputPath}.");
                else
                {
                    GD.PrintErr($"[NpcBake] {spec.NpcKey}: C++ bake did not emit {spec.OutputPath}.");
                    failed++;
                }
            }
            foreach (var err in result.Errors)
                GD.PrintErr($"[NpcBake] C++ batch error: {err}");
            if (result.Errors.Length > 0 && failed == 0)
                failed = result.Errors.Length;
        }
        else
        {
            Skipped += skipped;
        }
        return failed;
    }
}
