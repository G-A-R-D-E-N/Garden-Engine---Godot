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
    public const string HkxAnimationsPackFileName = "Fallout4 - Animations.gpak";
    public const string Ba2AnimationsPackFileName = "Fallout4 - Animations_ba2.gpak";
    private const int AnimPackWaveSize = 256;

    public static string AnimationPackFileName(string stage) =>
        string.Equals(stage, "ba2", StringComparison.OrdinalIgnoreCase)
            ? Ba2AnimationsPackFileName
            : HkxAnimationsPackFileName;

    public static string AnimationVirtualPath(string relativePath) =>
        CachePathCase.Spell(relativePath).Replace('\\', '/').TrimStart('/');

    public static bool TryRunAudioPack(
        ConvertStageMain.StageRunContext ctx,
        (List<string> Roots, List<string>? Archives, string? Failure, Fo4ArchiveConfig Config) assets,
        out int exitCode)
    {
        exitCode = 0;
        if (!GardenBakerAudioBridge.SupportsBa2AudioBatchToGpak())
            return false;

        string packPath = AudioCacheLayout.BasePackPath(ctx.OutDir);
        if (ConvertStageMain.IsAudioPackUpToDate(ctx, packPath))
        {
            GD.Print($"[convert_stage] audio: {packPath} is already up to date");
            return true;
        }

        Directory.CreateDirectory(ctx.OutDir);
        string mountPrefix = AudioCacheLayout.MountPrefix(ctx.RawOut);
        using var writer = new GpakWriter();
        var openErr = writer.Open(packPath, AudioCacheLayout.DefaultMaxChunkBytes, mountPrefix, isDelta: false);
        if (openErr != Error.Ok)
        {
            GD.PrintErr($"[convert_stage] audio: failed to open {packPath}: {openErr}");
            exitCode = 1;
            return true;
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

        long total = cppResult.Total;
        long done = cppResult.Done;
        long failed = cppResult.Failed;
        string firstError = cppResult.FirstError;

        if (cppResult.FallbackEntries.Length > 0)
        {
            GD.Print($"[convert_stage] audio (cpp): falling back to C# decode for {cppResult.FallbackEntries.Length:N0} exotic entry(ies)");
            ProcessAudioFallbackEntries(assets, cppResult.FallbackEntries, codec, writer, ref done, ref failed, ref firstError);
        }

        (failed, firstError) = ConvertStageBatchExit.AccountForNativeBatch(cppResult.Ok, total, done, failed, firstError, "audio");
        GD.Print($"[convert_stage] audio (cpp): finished {done:N0}/{total:N0}, {failed:N0} failed, {cppResult.BytesWritten / 1048576.0:F1} MB in {cppResult.ElapsedMs} ms");
        var finalProgress = new StageProgressData(done, total, failed, false) { Scope = scope, Note = firstError, Fingerprint = ctx.Fingerprint, Cursor = total };
        int batchExit = ConvertStageBatchExit.ExitCode(failed, done);
        exitCode = ConvertStageMain.FinalizeAudioPack(ctx, writer, packPath, batchExit, finalProgress);
        return true;
    }

    private static void ProcessAudioFallbackEntries(
        (List<string> Roots, List<string>? Archives, string? Failure, Fo4ArchiveConfig Config) assets,
        string[] fallbackEntries,
        AudioCompressionMode codec,
        GpakWriter writer,
        ref long done,
        ref long failed,
        ref string firstError)
    {
        using var resolver = Radicle.Interop.AssetResolver.OpenRoots(assets.Roots, assets.Archives ?? []);
        for (int i = 0; i < fallbackEntries.Length; i++)
        {
            string entry = fallbackEntries[i];
            try
            {
                string? virtualPath = AudioCacheLayout.VirtualGfuzPath(entry);
                if (string.IsNullOrEmpty(virtualPath))
                    throw new InvalidDataException($"invalid virtual path for '{entry}'");
                byte[] raw = resolver.Read(entry.Replace('/', '\\'))
                    ?? throw new FileNotFoundException(entry);
                byte[] encoded = ConvertStageMain.EncodeAudioEntry(entry, raw, codec);
                var err = writer.AddBytes(virtualPath, encoded, GpakWriter.CompressionMode.Raw);
                if (err != Error.Ok)
                    throw new IOException($"gpak add '{virtualPath}': {err}");
                done++;
            }
            catch (Exception ex)
            {
                failed++;
                if (firstError.Length == 0) firstError = $"{entry}: {ex.Message}";
                GD.PrintErr($"[convert_stage] audio fallback: {entry} failed: {ex.Message}");
            }
        }
    }

    private readonly record struct AnimPackItem(string VirtualPath, bool IsSkeleton, string Entry, List<string>? SkeletonCandidates, List<string>? AllSkeletons);

    public static bool TryRunAnimationsPack(
        ConvertStageMain.StageRunContext ctx,
        List<string> entries,
        Func<string, byte[]?> read,
        out int exitCode)
    {
        exitCode = 0;
        if (ctx.Partial || !GardenBakerAudioBridge.SupportsResourcesBatchToGpak())
            return false;

        string packFileName = AnimationPackFileName(ctx.Args.Stage);
        string packPath = Path.Combine(ctx.OutDir, packFileName);
        if (!ctx.Args.Force
            && StageProgress.IsComplete(StageProgress.Read(ctx.OutDir, ctx.Args.Stage), ctx.Fingerprint)
            && File.Exists(packPath)
            && GpakArchive.Verify(packPath, verifyBlobs: false)
            && LooseScenesPresent(ctx.OutDir, ctx.Args.Stage))
        {
            GD.Print($"[convert_stage] {ctx.Args.Stage}: {packPath} is already up to date");
            return true;
        }

        var items = BuildAnimationPackItems(ctx.Args, entries, read);
        Directory.CreateDirectory(ctx.OutDir);
        string mountPrefix = AudioCacheLayout.MountPrefix(ctx.RawOut);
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

        var tally = new AnimTally();
        try
        {
            PackAnimationWaves(ctx, items, read, writer, tally);
        }
        catch
        {
            writer.Abort();
            StageProgress.Write(ctx.OutDir, ctx.Args.Stage, new StageProgressData(tally.Done, items.Count, tally.SourceGaps + Math.Max(1, tally.Failed - tally.SourceGaps), false) { Note = tally.FirstError, Fingerprint = ctx.Fingerprint, SourceGaps = tally.SourceGaps });
            throw;
        }

        File.WriteAllLines(LooseSceneListPath(ctx.OutDir, ctx.Args.Stage), items.Where(i => i.IsSkeleton).Select(i => i.VirtualPath));
        exitCode = FinalizeAnimationPack(ctx, writer, packPath, items.Count, tally);
        return true;
    }

    private static string LooseSceneListPath(string outDir, string stage) => Path.Combine(outDir, $".anim_loose_scenes_{stage}.txt");

    private static string LoosePath(string outDir, string virtualPath) =>
        Path.Combine(outDir, virtualPath.Replace('/', Path.DirectorySeparatorChar));

    private static bool LooseScenesPresent(string outDir, string stage)
    {
        string list = LooseSceneListPath(outDir, stage);
        return File.Exists(list) && File.ReadLines(list).All(v => File.Exists(LoosePath(outDir, v)));
    }

    internal readonly record struct HkxPlan(List<string> AllSkeletons, List<string> Skeletons, List<string> Clips);

    internal static HkxPlan PlanHkx(List<string> entries, Func<string, bool> owned, Func<string, byte[]?> read)
    {
        var hkx = entries.Where(e => e.EndsWith(".hkx", StringComparison.Ordinal)).ToList();
        var kinds = new HkxItemKind[hkx.Count];
        var readLock = new object();
        var options = new ParallelOptions { MaxDegreeOfParallelism = ConvertStageMain.ComputeWorkerCount(System.Environment.ProcessorCount) };
        Parallel.For(0, hkx.Count, options, i =>
        {
            byte[]? bytes;
            lock (readLock) bytes = read(hkx[i]);
            kinds[i] = HkxKindRules.Classify(hkx[i], ObjectsOf(hkx[i], bytes));
        });
        var plan = new HkxPlan([], [], []);
        for (int i = 0; i < hkx.Count; i++)
        {
            if (kinds[i] == HkxItemKind.Skeleton) plan.AllSkeletons.Add(hkx[i]);
            if (kinds[i] == HkxItemKind.NotAnItem || !owned(hkx[i])) continue;
            (kinds[i] == HkxItemKind.Skeleton ? plan.Skeletons : plan.Clips).Add(hkx[i]);
        }
        return plan;
    }

    private static HkxObjects ObjectsOf(string entry, byte[]? bytes)
    {
        if (bytes is null) return default;
        try
        {
            var file = Radicle.Interop.HkxFile.FromBytes(bytes);
            return new HkxObjects(file.Skeleton is not null, file.Animation is not null, file.Project is not null, file.Character is not null, file.Behavior is not null);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidDataException)
        {
            GD.PrintErr($"[convert_stage] {entry}: Radicle could not read its objects, so its file name decides its role: {ex.Message}");
            return default;
        }
    }

    internal static string? ChooseSkeleton(IReadOnlyList<string> candidates, IReadOnlyList<string> allSkeletons, byte[] clipFile, Func<string, byte[]> skeletonFile)
    {
        if (candidates.Count == 1) return candidates[0];
        return SkeletonTieBreak.Choose(candidates, allSkeletons, BindingOf(clipFile, candidates.Count == 0), path => IdentityOf(path, skeletonFile));
    }

    private static ClipBinding BindingOf(byte[] clipFile, bool noCandidates)
    {
        var file = Radicle.Interop.HkxFile.FromBytes(clipFile);
        return file.Binding is { } binding
            ? new ClipBinding(binding.OriginalSkeletonName, Array.ConvertAll(binding.TransformTrackToBoneIndices, i => (int)i))
            : throw MissingBinding(noCandidates, file.BindingError);
    }

    internal static Exception MissingBinding(bool noCandidates, string? bindingError) =>
        noCandidates && bindingError is null
            ? new ConvertStageMain.SourceGapException("no skeleton shares the clip's folder and the clip has no animation binding to find one by name")
            : new InvalidDataException($"Radicle read no animation binding from the clip: {bindingError ?? "no reason given"}");

    private static readonly ConcurrentDictionary<string, byte> ReportedUnreadable = new(StringComparer.Ordinal);

    private static SkeletonIdentity? IdentityOf(string path, Func<string, byte[]> skeletonFile)
    {
        try
        {
            var skeleton = Radicle.Interop.HkxFile.FromBytes(skeletonFile(path)).Skeleton
                ?? throw new InvalidDataException("Radicle found no skeleton in it");
            return new SkeletonIdentity(skeleton.Name, skeleton.Bones.Length);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidDataException or InvalidOperationException or FileNotFoundException)
        {
            if (ReportedUnreadable.TryAdd(path, 0))
                GD.PrintErr($"[convert_stage] skeleton candidate {path} is skipped, it cannot be read: {ex.Message}");
            return null;
        }
    }

    private static List<AnimPackItem> BuildAnimationPackItems(ConvertStageMain.Args a, List<string> entries, Func<string, byte[]?> read)
    {
        bool owned(string e) => !string.IsNullOrEmpty(a.Ba2) || ((ConvertStageMain.ActorOf(e) == "character") == (a.Stage == "hkx"));
        var plan = PlanHkx(entries, owned, read);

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
                return (bytes, RadicleHkxPlain.Skeleton(bytes));
            })).Value;

        int workers = ConvertStageMain.ComputeWorkerCount(System.Environment.ProcessorCount);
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

    private sealed class AnimTally
    {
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
                    AddAnimationEntry(item, decoded[i].Payload!, outDir, vpaths, resources);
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

    private static void AddAnimationEntry(in AnimPackItem item, object payload, string outDir, List<string> vpaths, List<Resource> resources)
    {
        Resource res = BuildAnimationResource(item, payload);
        if (!item.IsSkeleton)
        {
            vpaths.Add(item.VirtualPath);
            resources.Add(res);
            return;
        }
        using (res)
            ConvertStageMain.SaveResource(res, LoosePath(outDir, item.VirtualPath));
    }

    private static Resource BuildAnimationResource(in AnimPackItem item, object payload)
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
        if (batchExit != 0 || writer.GetEntryCount() == 0)
        {
            writer.Abort();
            StageProgress.Write(ctx.OutDir, ctx.Args.Stage, finalProgress);
            return batchExit;
        }

        var finishErr = writer.Finish();
        if (finishErr != Error.Ok)
        {
            GD.PrintErr($"[convert_stage] {ctx.Args.Stage}: failed to finish {packPath}: {finishErr}");
            writer.Abort();
            StageProgress.Write(ctx.OutDir, ctx.Args.Stage, finalProgress with { Failed = tally.Failed + 1, Note = $"finish failed: {finishErr}" });
            return 1;
        }

        StageProgress.Write(ctx.OutDir, ctx.Args.Stage, finalProgress);
        GD.Print($"[convert_stage] {ctx.Args.Stage} (cpp-gpak): wrote {writer.GetEntryCount():N0} entries ({writer.GetUniqueBlobCount():N0} unique blobs, {writer.GetTotalUncompressedBytes():N0} bytes) across {writer.GetWrittenChunks().Length} chunk(s) at {packPath}");
        return 0;
    }
}
