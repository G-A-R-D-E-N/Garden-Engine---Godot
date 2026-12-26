using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Compression;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Ui.Ba2;

namespace OpenCommonwealth;

internal static class ConvertStageCppBatch
{
    public const string HkxAnimationsPackFileName = AnimationCacheLayout.HkxPackFileName;
    public const string Ba2AnimationsPackFileName = AnimationCacheLayout.Ba2PackFileName;
    private const int AnimPackWaveSize = 256;

    public static string AnimationPackFileName(string stage) => AnimationCacheLayout.PackFileName(stage);

    public static string AnimationVirtualPath(string relativePath) =>
        AnimationBakerWavePlan.VirtualPath(relativePath);

    public static int RunAudioPack(
        ConvertStageMain.StageRunContext ctx,
        (List<string> Roots, List<string>? Archives, string? Failure, Fo4ArchiveConfig Config) assets)
    {
        string packPath = AudioCacheLayout.BasePackPath(ctx.OutDir);
        if (ConvertStageMain.IsAudioPackUpToDate(ctx, packPath))
        {
            GD.Print($"[convert_stage] audio: {packPath} is already up to date");
            return 0;
        }

        if (!GardenBakerAudioBridge.SupportsBa2AudioBatchToGpak())
        {
            GD.PrintErr("[convert_stage] audio: this engine build has no native audio batch (pack_ba2_audio_batch_to_gpak); use an engine build that includes it");
            return 1;
        }

        Directory.CreateDirectory(ctx.OutDir);
        if (ctx.Partial)
        {
            if (!ConvertStageMain.PartialOverlayAllowed(ctx))
            {
                GD.PrintErr("[convert_stage] audio: the audio cache was built for another load order; run the full audio conversion for this load order before a limited or filtered run");
                return 1;
            }
            packPath = Path.Combine(ctx.OutDir, GpakCacheDiscovery.NextPackName(AudioCacheLayout.BasePackFileName,
                GpakCacheDiscovery.PackFamily(ctx.OutDir, AudioCacheLayout.BasePackFileName)));
        }

        string mountPrefix = AudioCacheLayout.MountPrefix(ctx.RawOut);
        using var writer = new GpakWriter();
        var openErr = writer.Open(packPath, AudioCacheLayout.DefaultMaxChunkBytes, mountPrefix, isDelta: false);
        if (openErr != Error.Ok)
        {
            GD.PrintErr($"[convert_stage] audio: failed to open {packPath}: {openErr}");
            return 1;
        }

        string scope = ctx.Partial ? "partial" : "all";
        var codec = AudioCacheLayout.ActiveCodec();
        string[] ba2Paths = (assets.Archives ?? []).Where(File.Exists).ToArray();
        string[] looseRoots = assets.Roots.Where(Directory.Exists).ToArray();
        var options = new Ba2AudioBatchOptions
        {
            Codec = codec,
            Filter = ctx.Args.Filter ?? "",
            Limit = ctx.Args.Limit,
            LooseRoots = looseRoots,
            WaveSize = 512,
            WavCompressionMode = GpakWriter.CompressionMode.Zstd,
            SkipNonGnrl = true,
        };

        GD.Print($"[convert_stage] audio (cpp): packing {ba2Paths.Length} BA2 archive(s) + {looseRoots.Length} loose root(s) into {packPath} (codec={codec})");
        StageProgress.Write(ctx.OutDir, "audio", new StageProgressData(0, 0, 0, true) { Scope = scope, Fingerprint = ctx.Fingerprint });

        var clock = Stopwatch.StartNew();
        long lastReportMs = 0;
        Ba2AudioBatchResult cppResult;
        try
        {
            cppResult = GardenBakerAudioBridge.PackBa2AudioBatchToGpak(
                ba2Paths,
                options,
                writer,
                (doneNow, totalNow, failedNow, bytesWritten) =>
                {
                    long ms = clock.ElapsedMilliseconds;
                    if (ms - lastReportMs < 2000 && doneNow < totalNow)
                        return;
                    lastReportMs = ms;
                    StageProgress.Write(ctx.OutDir, "audio", new StageProgressData(doneNow, totalNow, failedNow, true) { Scope = scope, Fingerprint = ctx.Fingerprint, Cursor = doneNow });
                    GD.Print($"[convert_stage] audio (cpp): {doneNow:N0}/{totalNow:N0} ({failedNow} failed, {bytesWritten / 1048576.0:F1} MB, {ChildGuard.WorkingSetMb():N0} MB)");
                });
        }
        catch
        {
            writer.Abort();
            throw;
        }

        var outcome = AudioPackPublish.AccountNativeOutcome(new AudioNativeOutcomeInput(
            cppResult.Ok,
            cppResult.Total,
            cppResult.Done,
            cppResult.Failed,
            cppResult.FirstError,
            cppResult.FallbackCount,
            cppResult.FallbackEntries,
            "the engine build still hands audio entries back for C# decode; use a newer engine build"));
        GD.Print($"[convert_stage] audio (cpp): finished {cppResult.Done:N0}/{cppResult.Total:N0}, {outcome.Failed:N0} failed, {cppResult.BytesWritten / 1048576.0:F1} MB in {cppResult.ElapsedMs} ms");
        var finalProgress = new StageProgressData(cppResult.Done, cppResult.Total, outcome.Failed, false) { Scope = scope, Note = outcome.FirstError, Fingerprint = ctx.Fingerprint, Cursor = cppResult.Total };
        if (outcome.HandedBack > 0)
            GD.PrintErr($"[convert_stage] audio: {outcome.HandedBack:N0} entr(ies) were handed back for C# decode; the pack is not published and the old one stays");
        return ConvertStageMain.FinalizeAudioPack(ctx, writer, packPath, outcome.ExitCode, finalProgress);
    }

    internal readonly record struct AnimPackItem(string VirtualPath, bool IsSkeleton, string Entry, List<string>? SkeletonCandidates, List<string>? AllSkeletons);

    public static bool TryRunAnimationsPack(
        ConvertStageMain.StageRunContext ctx,
        List<string> entries,
        Func<string, byte[]?> read,
        out int exitCode,
        out bool reused)
    {
        exitCode = 0;
        reused = false;
        if (ctx.Partial)
            return false;

        if (!GardenAnimLooseCacheBridge.SupportsPackAnimationBatchToGpakV1()
            && !GardenBakerAudioBridge.SupportsResourcesBatchToGpak())
            return false;

        GpakCacheMounts.RegisterInspector();
        string packFileName = AnimationPackFileName(ctx.Args.Stage);
        string packPath = Path.Combine(ctx.OutDir, packFileName);
        if (!ctx.Args.Force
            && StageProgress.Read(ctx.OutDir, ctx.Args.Stage) is { } progress
            && AnimationCacheLayout.IsCurrent(progress, ctx.Fingerprint)
            && AnimationCacheLayout.PackedOutputProblem(ctx.OutDir, ctx.Args.Stage, progress.Done) is null)
        {
            GD.Print($"[convert_stage] {ctx.Args.Stage}: {packPath} is already up to date");
            reused = true;
            return true;
        }

        var items = BuildAnimationPackItems(ctx.Args, entries, read, ConvertStageMain.WorkerCount(ctx.Guard));
        Directory.CreateDirectory(ctx.OutDir);
        string mountPrefix = AudioCacheLayout.MountPrefix(ctx.RawOut);
        if (GardenAnimLooseCacheBridge.SupportsPackAnimationBatchToGpakV1()
            && ConvertStageAnimPackV1.TryRun(ctx, items, read, packPath, mountPrefix, out exitCode))
            return true;

        if (!GardenBakerAudioBridge.SupportsResourcesBatchToGpak())
            return false;
        using var writer = new GpakWriter();
        var openErr = writer.Open(packPath, AudioCacheLayout.DefaultMaxChunkBytes, mountPrefix, isDelta: false);
        if (openErr != Error.Ok)
        {
            GD.PrintErr($"[convert_stage] {ctx.Args.Stage}: failed to open {packPath}: {openErr}");
            exitCode = 1;
            return true;
        }

        GD.Print($"[convert_stage] {ctx.Args.Stage} (cpp-gpak): packing {items.Count:N0} animation resource(s) into {packPath}");
        StageProgress.Write(ctx.OutDir, ctx.Args.Stage, new StageProgressData(0, items.Count, 0, true) { Fingerprint = ctx.Fingerprint });
        File.Delete(AnimationCacheLayout.CurrentSceneListPath(ctx.OutDir, ctx.Args.Stage));

        var tally = new AnimTally();
        try
        {
            PackAnimationWaves(ctx, items, read, writer, tally);
        }
        catch
        {
            writer.Abort();
            RecordLooseScenes(ctx.OutDir, ctx.Args.Stage, tally.LooseScenes);
            StageProgress.Write(ctx.OutDir, ctx.Args.Stage, new StageProgressData(tally.Done, items.Count, tally.SourceGaps + Math.Max(1, tally.Failed - tally.SourceGaps), false) { Note = tally.FirstError, Fingerprint = ctx.Fingerprint, SourceGaps = tally.SourceGaps });
            throw;
        }

        RecordLooseScenes(ctx.OutDir, ctx.Args.Stage, tally.LooseScenes);
        exitCode = FinalizeAnimationPack(ctx, writer, packPath, items.Count, tally);
        return true;
    }

    private static string LooseSceneListPath(string outDir, string stage) => AnimationCacheLayout.LooseSceneListPath(outDir, stage);

    internal static string LoosePath(string outDir, string virtualPath) =>
        AnimationCacheLayout.LooseScenePath(outDir, virtualPath);

    internal static bool LooseScenesPresent(string outDir, string stage)
    {
        string list = LooseSceneListPath(outDir, stage);
#pragma warning disable GRD004 // own scene list
        return File.Exists(list) && File.ReadLines(list).All(v => File.Exists(LoosePath(outDir, v)));
#pragma warning restore GRD004
    }

    internal static void RecordLooseScenes(string outDir, string stage, List<string> saved)
    {
        if (saved.Count == 0) return;
        string list = LooseSceneListPath(outDir, stage);
#pragma warning disable GRD004 // own scene list
        var previous = File.Exists(list) ? File.ReadAllLines(list) : Array.Empty<string>();
#pragma warning restore GRD004
        WriteLooseSceneList(list, previous.Concat(saved).Distinct(StringComparer.Ordinal));
    }

    internal static void RetireLooseScenes(string outDir, string stage, List<string> saved, long failed = 0) =>
        AnimationPackPublish.RetireLooseScenes(outDir, stage, saved, failed);

    internal static void WriteLooseSceneList(string list, IEnumerable<string> scenes) =>
        AnimationPackPublish.WriteSceneList(list, scenes);
    internal readonly record struct HkxPlan(List<string> AllSkeletons, List<string> Skeletons, List<string> Clips);

    internal static HkxPlan PlanHkx(List<string> entries, Func<string, bool> owned, Func<string, byte[]?> read, int workers)
    {
        var plan = HkxAnimationPlanning.Plan(entries, owned, read, msg => GD.PrintErr($"[convert_stage] {msg}"), workers);
        return new HkxPlan(plan.AllSkeletons, plan.Skeletons, plan.Clips);
    }

    internal static string? ChooseSkeleton(IReadOnlyList<string> candidates, IReadOnlyList<string> allSkeletons, byte[] clipFile, Func<string, byte[]> skeletonFile) =>
        HkxAnimationPlanning.ChooseSkeleton(candidates, allSkeletons, clipFile, path => IdentityOf(path, skeletonFile));

    internal static Exception MissingBinding(bool noCandidates, string? bindingError) =>
        HkxAnimationPlanning.MissingBinding(noCandidates, bindingError);

    private static readonly ConcurrentDictionary<string, byte> ReportedUnreadable = new(StringComparer.Ordinal);

    private static SkeletonIdentity? IdentityOf(string path, Func<string, byte[]> skeletonFile) =>
        HkxAnimationPlanning.TryReadIdentity(path, skeletonFile, ReportedUnreadable, msg => GD.PrintErr($"[convert_stage] {msg}"));

    private static List<AnimPackItem> BuildAnimationPackItems(ConvertStageMain.Args a, List<string> entries, Func<string, byte[]?> read, int workers)
    {
        bool owned(string e) => AnimationBakerWavePlan.OwnedByStage(e, a.Stage, a.Ba2);
        var plan = PlanHkx(entries, owned, read, workers);

        var items = new List<AnimPackItem>(plan.Skeletons.Count + plan.Clips.Count);
        foreach (var entry in plan.Skeletons)
        {
            string vpath = AnimationVirtualPath(ActorRigAssembly.SkeletonScenePath(entry, p => p));
            items.Add(new AnimPackItem(vpath, IsSkeleton: true, entry, SkeletonCandidates: null, AllSkeletons: null));
        }
        foreach (var entry in plan.Clips)
        {
            string vpath = AnimationVirtualPath(Path.ChangeExtension(entry, ".res"));
            var candidates = SkeletonMatch.CandidatesWithBaseFallback(entry, plan.AllSkeletons);
            items.Add(new AnimPackItem(vpath, IsSkeleton: false, entry, candidates, plan.AllSkeletons));
        }
        return items.OrderBy(i => i.VirtualPath, StringComparer.Ordinal).ToList();
    }

    private static void PackAnimationWaves(
        ConvertStageMain.StageRunContext ctx,
        List<AnimPackItem> items,
        Func<string, byte[]?> read,
        GpakWriter writer,
        AnimTally tally)
    {
        var readLock = new object();
        byte[]? ReadLocked(string entry) { lock (readLock) return read(entry); }
        var skeletonCache = new ConcurrentDictionary<string, Lazy<(byte[] File, PlainSkeleton Plain)>>(StringComparer.Ordinal);
        (byte[] File, PlainSkeleton Plain) Skeleton(string entry) =>
            skeletonCache.GetOrAdd(entry, key => new Lazy<(byte[] File, PlainSkeleton Plain)>(() =>
            {
                var bytes = ReadLocked(key) ?? throw new FileNotFoundException($"skeleton {key} is not in the game data");
                return (bytes, RadicleHkxPlain.TrySkeleton(bytes) ?? throw new ConvertStageMain.SourceGapException($"{key} holds no skeleton"));
            })).Value;

        int workers = ConvertStageMain.WorkerCount(ctx.Guard);
        var clock = Stopwatch.StartNew();
        for (int offset = 0; offset < items.Count; offset += AnimPackWaveSize)
        {
            int len = Math.Min(AnimPackWaveSize, items.Count - offset);
            var decoded = new (object? Payload, Exception? Error)[len];
            Parallel.For(0, len, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
            {
                var item = items[offset + i];
                try
                {
                    if (item.IsSkeleton)
                    {
                        decoded[i] = (Skeleton(item.Entry).Plain, null);
                    }
                    else
                    {
                        var clip = ReadLocked(item.Entry) ?? throw new FileNotFoundException(item.Entry);
                        var skelEntry = ChooseSkeleton(item.SkeletonCandidates!, item.AllSkeletons!, clip, c => Skeleton(c).File);
                        if (skelEntry == null) throw new ConvertStageMain.SourceGapException($"no skeleton for {item.Entry}");
                        var (file, plain) = Skeleton(skelEntry);
                        decoded[i] = ((RadicleHkxPlain.Clip(file, clip, false), plain.BoneNames), null);
                    }
                }
                catch (Exception ex) { decoded[i] = (null, ex); }
            });

            FlushAnimationWave(new AnimWave(ctx.Args.Stage, ctx.OutDir, items, offset, len, decoded), writer, tally);
            StageProgress.Write(ctx.OutDir, ctx.Args.Stage, new StageProgressData(tally.Done, items.Count, tally.Failed, true) { Note = tally.FirstError, Fingerprint = ctx.Fingerprint, Cursor = offset + len, SourceGaps = tally.SourceGaps });
            if ((offset + len) % (AnimPackWaveSize * 4) == 0 || offset + len == items.Count)
                GD.Print($"[convert_stage] {ctx.Args.Stage} (cpp-gpak): {tally.Done:N0}/{items.Count:N0} ({tally.Failed} failed, {tally.SourceGaps} unusable in the game files, {clock.Elapsed.TotalSeconds:F1}s, {ChildGuard.WorkingSetMb():N0} MB)");
        }
    }

    internal sealed class AnimTally
    {
        public readonly List<string> LooseScenes = [];
        public long Done;
        public long Failed;
        public long SourceGaps;
        public string FirstError = "";
    }

    private readonly record struct AnimWave(
        string Stage,
        string OutDir,
        List<AnimPackItem> Items,
        int Offset,
        int Len,
        (object? Payload, Exception? Error)[] Decoded);

    private static void FlushAnimationWave(
        in AnimWave wave,
        GpakWriter writer,
        AnimTally tally)
    {
        var (stage, outDir, items, offset, len, decoded) = wave;
        var vpaths = new List<string>(len);
        var resources = new List<Resource>(len);
        try
        {
            for (int i = 0; i < len; i++)
            {
                var item = items[offset + i];
                if (decoded[i].Error is { } err)
                {
                    tally.Failed++;
                    if (ConvertStageMain.IsSourceGap(err)) tally.SourceGaps++;
                    if (tally.FirstError.Length == 0) tally.FirstError = $"{item.VirtualPath}: {err.Message}";
                    GD.PrintErr($"[convert_stage] {stage}: {item.VirtualPath} failed: {err.Message}");
                    continue;
                }
                try
                {
                    AddAnimationEntry(item, decoded[i].Payload!, outDir, vpaths, resources, tally.LooseScenes);
                    if (item.IsSkeleton) tally.Done++;
                }
                catch (Exception ex)
                {
                    tally.Failed++;
                    if (tally.FirstError.Length == 0) tally.FirstError = $"{item.VirtualPath}: {ex.Message}";
                    GD.PrintErr($"[convert_stage] {stage}: {item.VirtualPath} build failed: {ex.Message}");
                }
            }

            if (resources.Count == 0) return;
            ResourcesBatchPackResult batchRes;
            try
            {
                batchRes = GardenBakerAudioBridge.PackResourcesBatchToGpak(
                    vpaths.ToArray(), resources, writer, GpakWriter.CompressionMode.Zstd);
            }
            catch (Exception ex)
            {
                tally.Failed += resources.Count;
                if (tally.FirstError.Length == 0) tally.FirstError = $"{stage}: native pack failed: {ex.Message}";
                GD.PrintErr($"[convert_stage] {stage}: native pack of {resources.Count:N0} resource(s) failed: {ex.Message}");
                throw;
            }
            var (waveFailed, waveError) = ConvertStageBatchExit.AccountForNativeBatch(
                batchRes.Ok, resources.Count, batchRes.Done, batchRes.Failed, batchRes.FirstError, stage);
            tally.Done += batchRes.Done;
            tally.Failed += waveFailed;
            if (waveFailed > 0 && tally.FirstError.Length == 0 && waveError.Length > 0)
                tally.FirstError = waveError;
            foreach (var packError in batchRes.Errors ?? Array.Empty<string>())
                GD.PrintErr($"[convert_stage] {stage}: {packError}");
        }
        finally
        {
            for (int i = 0; i < resources.Count; i++)
                resources[i].Dispose();
        }
    }

    internal static void SaveLooseScene(string path, Action save, List<string> saved)
    {
        save();
        saved.Add(path);
    }

    private static void AddAnimationEntry(in AnimPackItem item, object payload, string outDir, List<string> vpaths, List<Resource> resources, List<string> saved)
    {
        Resource res = BuildAnimationResource(item, payload);
        if (!item.IsSkeleton)
        {
            vpaths.Add(item.VirtualPath);
            resources.Add(res);
            return;
        }
        string path = item.VirtualPath;
        using (res)
            SaveLooseScene(path, () => ConvertStageMain.SaveResource(res, LoosePath(outDir, path)), saved);
    }

    internal static Resource BuildAnimationResource(in AnimPackItem item, object payload)
    {
        if (item.IsSkeleton)
        {
            var node = PlainRigBuilder.Skeleton((PlainSkeleton)payload);
            var packed = new PackedScene();
            var packErr = packed.Pack(node);
            node.Free();
            if (packErr != Error.Ok)
            {
                packed.Dispose();
                throw new IOException($"pack {item.Entry}: {packErr}");
            }
            return packed;
        }
        var (plainClip, boneNames) = ((PlainClip, string[]))payload;
        return PlainRigBuilder.Clip(plainClip, boneNames);
    }

    private static int FinalizeAnimationPack(
        ConvertStageMain.StageRunContext ctx,
        GpakWriter writer,
        string packPath,
        long total,
        AnimTally tally)
    {
        int batchExit = ConvertStageBatchExit.ExitCode(Math.Max(0, tally.Failed - tally.SourceGaps), tally.Done);
        var finalProgress = new StageProgressData(tally.Done, total, tally.Failed, false) { Note = tally.FirstError, Fingerprint = ctx.Fingerprint, Cursor = total, SourceGaps = tally.SourceGaps };
        if (batchExit != 0 || (writer.GetEntryCount() == 0 && tally.Failed > tally.SourceGaps))
        {
            writer.Abort();
            StageProgress.Write(ctx.OutDir, ctx.Args.Stage, finalProgress);
            return Math.Max(1, batchExit);
        }

        PublishSignal.Announce();
        var finishErr = writer.Finish();
        if (finishErr != Error.Ok)
        {
            GD.PrintErr($"[convert_stage] {ctx.Args.Stage}: failed to finish {packPath}: {finishErr}");
            writer.Abort();
            StageProgress.Write(ctx.OutDir, ctx.Args.Stage, finalProgress with { Failed = tally.Failed + 1, Note = $"finish failed: {finishErr}" });
            return 1;
        }

        RetireLooseScenes(ctx.OutDir, ctx.Args.Stage, tally.LooseScenes, tally.Failed);
        WriteLooseSceneList(AnimationCacheLayout.CurrentSceneListPath(ctx.OutDir, ctx.Args.Stage), tally.LooseScenes);
        StageProgress.Write(ctx.OutDir, ctx.Args.Stage, finalProgress);
        GD.Print($"[convert_stage] {ctx.Args.Stage} (cpp-gpak): wrote {writer.GetEntryCount():N0} entries ({writer.GetUniqueBlobCount():N0} unique blobs, {writer.GetTotalUncompressedBytes():N0} bytes) across {writer.GetWrittenChunks().Length} chunk(s) at {packPath}");
        return 0;
    }
}
