using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Materials.OpenPbr;

namespace OpenCommonwealth;

internal static class ConvertStageAnimPackV1
{
    internal const int MaxV1Items = AnimationBakerWavePlan.MaxWaveItems;
    internal const long MaxV1EstimatedBytes = AnimationBakerWavePlan.MaxWaveEstimatedBytes;
    private const string TempSuffix = ".v1.tmp";

    public static bool TryRun(
        ConvertStageMain.StageRunContext ctx,
        List<ConvertStageCppBatch.AnimPackItem> items,
        Func<string, byte[]?> read,
        string packPath,
        string mountPrefix,
        out int exitCode)
    {
        exitCode = 0;
        if (items.Count > MaxV1Items)
        {
            GD.Print($"[convert_stage] {ctx.Args.Stage} (cpp-gpak-v1): {items.Count:N0} items exceeds cap {MaxV1Items:N0}; falling back to wave pack");
            return false;
        }

        var decoded = DecodeAllAnimationItems(items, read, ConvertStageMain.WorkerCount(ctx.Guard), out bool exceededBudget);
        if (exceededBudget)
        {
            GD.Print($"[convert_stage] {ctx.Args.Stage} (cpp-gpak-v1): decoded batch exceeds {MaxV1EstimatedBytes / (1024 * 1024)} MB cap; falling back to wave pack");
            return false;
        }

        var tally = new ConvertStageCppBatch.AnimTally();
        var clipEntries = new List<AnimGpakBatchEntry>(items.Count);
        var pendingSkeletons = new List<(ConvertStageCppBatch.AnimPackItem Item, object Payload)>();
        long packedEstimate = 0;
        for (int i = 0; i < items.Count; i++)
        {
            if (TryCollectV1Entry(ctx.Args.Stage, items[i], decoded[i], clipEntries, pendingSkeletons, tally, ref packedEstimate, out bool needsFallback))
                continue;
            if (needsFallback)
                return false;
        }

        if (clipEntries.Count == 0)
            return false;

        GD.Print($"[convert_stage] {ctx.Args.Stage} (cpp-gpak-v1): packing {clipEntries.Count:N0} clip(s) into {packPath}");
        StageProgress.Write(ctx.OutDir, ctx.Args.Stage, new StageProgressData(0, items.Count, 0, true) { Fingerprint = ctx.Fingerprint });
        File.Delete(AnimationCacheLayout.CurrentSceneListPath(ctx.OutDir, ctx.Args.Stage));

        string tempPackPath = packPath + TempSuffix;
        var stagedSkeletons = new List<(string VirtualPath, string TempPath, string FinalPath)>(pendingSkeletons.Count);
        var opts = new GpakBatchOptions { MountPrefix = mountPrefix, IsDelta = false, ZstdLevel = 3, MaxThreads = 0 };
        try
        {
            DeleteIfExists(tempPackPath);
            if (!GardenAnimLooseCacheBridge.TryPackAnimationBatchToGpakV1(clipEntries, out var batchRes, tempPackPath, opts))
            {
                DeleteIfExists(tempPackPath);
                GD.PrintErr($"[convert_stage] {ctx.Args.Stage} (cpp-gpak-v1): falling back to wave pack: {batchRes.ErrorMessage}");
                return false;
            }

            StagePendingSkeletons(ctx.OutDir, ctx.Args.Stage, pendingSkeletons, stagedSkeletons, tally);
            tally.Done += batchRes.EntryCount;
            int batchExit = ConvertStageBatchExit.ExitCode(Math.Max(0, tally.Failed - tally.SourceGaps), tally.Done);
            var finalProgress = new StageProgressData(tally.Done, items.Count, tally.Failed, false)
            {
                Note = tally.FirstError,
                Fingerprint = ctx.Fingerprint,
                Cursor = items.Count,
                SourceGaps = tally.SourceGaps,
            };
            if (batchExit != 0)
            {
                DeleteStagedSkeletons(stagedSkeletons);
                DeleteIfExists(tempPackPath);
                DeleteIfExists(packPath);
                StageProgress.Write(ctx.OutDir, ctx.Args.Stage, finalProgress);
                exitCode = Math.Max(1, batchExit);
                return true;
            }

            PublishSignal.Announce();
            File.Move(tempPackPath, packPath, overwrite: true);
            CommitStagedSkeletons(stagedSkeletons, tally.LooseScenes);
            ConvertStageCppBatch.RetireLooseScenes(ctx.OutDir, ctx.Args.Stage, tally.LooseScenes, tally.Failed);
            ConvertStageCppBatch.WriteLooseSceneList(AnimationCacheLayout.CurrentSceneListPath(ctx.OutDir, ctx.Args.Stage), tally.LooseScenes);
            StageProgress.Write(ctx.OutDir, ctx.Args.Stage, finalProgress);
            GD.Print($"[convert_stage] {ctx.Args.Stage} (cpp-gpak-v1): wrote {batchRes.EntryCount:N0} entries ({batchRes.BlobCount:N0} unique blobs, {batchRes.UncompressedBytes:N0} bytes, {batchRes.ThreadCountUsed} threads) at {packPath}");
            exitCode = 0;
            return true;
        }
        catch
        {
            DeleteStagedSkeletons(stagedSkeletons);
            DeleteIfExists(tempPackPath);
            StageProgress.Write(ctx.OutDir, ctx.Args.Stage, new StageProgressData(tally.Done, items.Count, tally.SourceGaps + Math.Max(1, tally.Failed - tally.SourceGaps), false)
            {
                Note = tally.FirstError,
                Fingerprint = ctx.Fingerprint,
                SourceGaps = tally.SourceGaps,
            });
            throw;
        }
        finally
        {
            DeleteStagedSkeletons(stagedSkeletons);
            DeleteIfExists(tempPackPath);
        }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    private static void DeleteStagedSkeletons(List<(string VirtualPath, string TempPath, string FinalPath)> staged)
    {
        for (int i = 0; i < staged.Count; i++)
            DeleteIfExists(staged[i].TempPath);
    }

    private static void CommitStagedSkeletons(
        List<(string VirtualPath, string TempPath, string FinalPath)> staged,
        List<string> saved)
    {
        for (int i = 0; i < staged.Count; i++)
        {
            var (vpath, tempPath, finalPath) = staged[i];
            File.Move(tempPath, finalPath, overwrite: true);
            saved.Add(vpath);
        }
    }

    internal static long EstimateClipBytes(PlainClip clip) =>
        AnimationBakerWavePlan.EstimateClipBytes(
            clip.Tracks?.Length ?? 0,
            clip.KeyCount,
            clip.Events?.Length ?? 0,
            clip.RootMotion?.Deltas?.Length ?? 0);

    private static (object? Payload, Exception? Error)[] DecodeAllAnimationItems(
        List<ConvertStageCppBatch.AnimPackItem> items,
        Func<string, byte[]?> read,
        int workers,
        out bool exceededBudget)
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

        var decoded = new (object? Payload, Exception? Error)[items.Count];
        long estimatedBytes = 0;
        int overCap = 0;
        Parallel.For(0, items.Count, new ParallelOptions { MaxDegreeOfParallelism = workers }, (i, loopState) =>
        {
            if (loopState.IsStopped) return;
            var item = items[i];
            try
            {
                if (item.IsSkeleton)
                {
                    decoded[i] = (Skeleton(item.Entry).Plain, null);
                }
                else
                {
                    var clip = ReadLocked(item.Entry) ?? throw new FileNotFoundException(item.Entry);
                    var skelEntry = ConvertStageCppBatch.ChooseSkeleton(item.SkeletonCandidates!, item.AllSkeletons!, clip, c => Skeleton(c).File);
                    if (skelEntry == null) throw new ConvertStageMain.SourceGapException($"no skeleton for {item.Entry}");
                    var (file, plain) = Skeleton(skelEntry);
                    var plainClip = RadicleHkxPlain.Clip(file, clip, false);
                    // Soft cap: in-flight workers may briefly overshoot MaxV1EstimatedBytes until loopState.Stop() halts new decodes.
                    long totalBytes = System.Threading.Interlocked.Add(ref estimatedBytes, EstimateClipBytes(plainClip));
                    if (totalBytes > MaxV1EstimatedBytes)
                    {
                        System.Threading.Interlocked.Exchange(ref overCap, 1);
                        loopState.Stop();
                        return;
                    }
                    decoded[i] = ((plainClip, plain.BoneNames), null);
                }
            }
            catch (Exception ex) { decoded[i] = (null, ex); }
        });
        exceededBudget = overCap != 0;
        return decoded;
    }

    private static bool TryCollectV1Entry(
        string stage,
        in ConvertStageCppBatch.AnimPackItem item,
        (object? Payload, Exception? Error) decoded,
        List<AnimGpakBatchEntry> clipEntries,
        List<(ConvertStageCppBatch.AnimPackItem Item, object Payload)> pendingSkeletons,
        ConvertStageCppBatch.AnimTally tally,
        ref long packedEstimate,
        out bool needsFallback)
    {
        needsFallback = false;
        if (decoded.Error is { } err)
        {
            tally.Failed++;
            if (ConvertStageMain.IsSourceGap(err)) tally.SourceGaps++;
            if (tally.FirstError.Length == 0) tally.FirstError = $"{item.VirtualPath}: {err.Message}";
            GD.PrintErr($"[convert_stage] {stage}: {item.VirtualPath} failed: {err.Message}");
            return true;
        }
        if (item.IsSkeleton)
        {
            pendingSkeletons.Add((item, decoded.Payload!));
            return true;
        }

        var (plainClip, boneNames) = ((PlainClip, string[]))decoded.Payload!;
        packedEstimate += EstimateClipBytes(plainClip);
        if (packedEstimate > MaxV1EstimatedBytes)
        {
            needsFallback = true;
            return false;
        }
        if (!TryBuildAnimGpakClipEntry(item.VirtualPath, plainClip, boneNames, out var entry, out string? error, out needsFallback))
        {
            if (needsFallback) return false;
            tally.Failed++;
            if (tally.FirstError.Length == 0) tally.FirstError = $"{item.VirtualPath}: {error}";
            GD.PrintErr($"[convert_stage] {stage}: {item.VirtualPath} build failed: {error}");
            return true;
        }
        clipEntries.Add(entry);
        return true;
    }

    private static void StagePendingSkeletons(
        string outDir,
        string stage,
        List<(ConvertStageCppBatch.AnimPackItem Item, object Payload)> pendingSkeletons,
        List<(string VirtualPath, string TempPath, string FinalPath)> staged,
        ConvertStageCppBatch.AnimTally tally)
    {
        foreach (var (item, payload) in pendingSkeletons)
        {
            string finalPath = ConvertStageCppBatch.LoosePath(outDir, item.VirtualPath);
            string tempPath = finalPath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)
                ? finalPath[..^5] + ".v1.tmp.tscn"
                : finalPath + ".v1.tmp.tscn";
            try
            {
                DeleteIfExists(tempPath);
                using Resource res = ConvertStageCppBatch.BuildAnimationResource(item, payload);
                ConvertStageMain.SaveResource(res, tempPath);
                staged.Add((item.VirtualPath, tempPath, finalPath));
                tally.Done++;
            }
            catch (Exception ex)
            {
                DeleteIfExists(tempPath);
                tally.Failed++;
                if (tally.FirstError.Length == 0) tally.FirstError = $"{item.VirtualPath}: {ex.Message}";
                GD.PrintErr($"[convert_stage] {stage}: {item.VirtualPath} build failed: {ex.Message}");
            }
        }
    }

    // Constraint: AnimGpakClipSpec.Length stays raw clip.Length to match PlainRigBuilder.Clip and baker_anim_gpak.cpp:401-402
    // (out_len defaults to 1.0 when length == 0, while key spacing divides raw length by key_count - 1).
    internal static bool TryBuildAnimGpakClipEntry(
        string virtualPath,
        PlainClip clip,
        string[] boneNames,
        out AnimGpakBatchEntry entry,
        out string? error,
        out bool needsFallback,
        bool allowEmptyTracks = false)
    {
        entry = default;
        error = null;
        needsFallback = false;
        if (clip.KeyCount < 1 || !float.IsFinite(clip.Length) || clip.Length < 0f)
        {
            error = "Plain clip has no keys or an invalid length.";
            return false;
        }
        if (clip.Tracks.Length == 0 && !allowEmptyTracks)
        {
            needsFallback = true;
            return false;
        }
        int trackCount = clip.Tracks.Length;
        int keyCount = clip.KeyCount;
        var trackPaths = new string[trackCount];
        var translations = new Vector3[trackCount * keyCount];
        var rotations = new Vector4[trackCount * keyCount];
        var scales = new Vector3[trackCount * keyCount];
        for (int t = 0; t < trackCount; t++)
        {
            var track = clip.Tracks[t];
            if (track.Bone < 0 || track.Bone >= boneNames.Length)
            {
                error = $"Plain clip track binds bone {track.Bone} of {boneNames.Length}.";
                return false;
            }
            if (track.Translations.Length != keyCount || track.Rotations.Length != keyCount || track.Scales.Length != keyCount)
            {
                error = $"Plain clip track for bone {boneNames[track.Bone]} does not have {keyCount} keys.";
                return false;
            }
            trackPaths[t] = $"{PlainRigBuilder.SkeletonNodeName}:{boneNames[track.Bone]}";
            int baseIdx = t * keyCount;
            for (int k = 0; k < keyCount; k++)
            {
                var tr = track.Translations[k];
                var q = track.Rotations[k];
                var sc = track.Scales[k];
                if (!IsFinite(tr) || !IsFinite(q) || !IsFinite(sc))
                {
                    error = $"Plain clip track for bone {boneNames[track.Bone]} contains non-finite keys.";
                    return false;
                }
                translations[baseIdx + k] = tr;
                rotations[baseIdx + k] = new Vector4(q.X, q.Y, q.Z, q.W);
                scales[baseIdx + k] = sc;
            }
        }

        float outLen = clip.Length > 0f ? clip.Length : 1f;
        var meta = BuildClipMeta(clip, outLen, out error);
        if (meta == null) return false;

        var spec = new AnimGpakClipSpec(clip.Length, keyCount, 0, trackPaths, translations, rotations, scales, meta);
        entry = new AnimGpakBatchEntry(virtualPath, Clip: spec, Compress: true);
        return true;
    }

    private static bool IsFinite(Vector3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
    private static bool IsFinite(Quaternion q) => double.IsFinite(q.X) && double.IsFinite(q.Y) && double.IsFinite(q.Z) && double.IsFinite(q.W);

    private static Dictionary<string, object>? BuildClipMeta(PlainClip clip, float outLen, out string? error)
    {
        error = null;
        var events = new Godot.Collections.Array();
        foreach (var plain in clip.Events)
        {
            if (!float.IsFinite(plain.Time) || plain.Time < 0f || plain.Time > outLen)
            {
                error = "Plain clip event time is outside the clip.";
                return null;
            }
            events.Add(new Godot.Collections.Dictionary { ["time"] = plain.Time, ["name"] = plain.Name });
        }
        var meta = new Dictionary<string, object>(4, StringComparer.Ordinal)
        {
            [NpcAnimationEvents.EventsMeta] = events,
        };
        if (clip.RootMotion.Available)
        {
            meta[PlainRigBuilder.AuthoredSpeedMeta] = clip.RootMotion.MeanPlanarSpeed;
            meta[PlainRigBuilder.AuthoredTurnRateMeta] = clip.RootMotion.MeanTurnRate;
            meta[PlainRigBuilder.RootMotionMeta] = RootMotionMetaData.FromDeltas(clip.RootMotion.Deltas, clip.Length);
        }
        return meta;
    }
}
