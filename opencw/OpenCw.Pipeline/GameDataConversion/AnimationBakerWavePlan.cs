using System.Numerics;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record AnimationTrackData(
    int Bone,
    Vector3[] Translations,
    Quaternion[] Rotations,
    Vector3[] Scales);

public sealed record AnimationEventData(float Time, string Name);

public sealed record AnimationRootMotionData(
    bool Available,
    float MeanPlanarSpeed,
    float MeanTurnRate,
    Vector4[] Deltas);

public sealed record AnimationClipData(
    float Length,
    int KeyCount,
    AnimationTrackData[] Tracks,
    AnimationEventData[] Events,
    AnimationRootMotionData RootMotion);

public readonly record struct AnimationWaveLimits(int MaxItems, long MaxEstimatedBytes)
{
    public static AnimationWaveLimits Default => new(
        AnimationBakerWavePlan.MaxWaveItems,
        AnimationBakerWavePlan.MaxWaveEstimatedBytes);
}

public readonly record struct AnimationClipBuildResult(
    GardenBakerAnimBatchEntry? Entry,
    string? Error)
{
    public bool Ok => Entry is not null;
}

public static class AnimationBakerWavePlan
{
    public const int MaxWaveItems = 1024;
    public const long MaxWaveEstimatedBytes = 256L * 1024 * 1024;
    public const string HumanSkeletonEntry = "meshes/actors/character/characterassets/skeleton.hkx";
    public const string HumanSkeletonScene = "meshes/actors/character/characterassets/skeleton.tscn";
    public const string EventsMeta = "behavior_events";
    public const string AuthoredSpeedMeta = "authored_speed";
    public const string AuthoredTurnRateMeta = "authored_turn_rate";
    public const string RootMotionMeta = "root_motion_deltas";

    private const long BytesPerTrackKey = 80;
    private const long BytesPerEventOverhead = 64;

    public static string SkeletonScenePath(string skeletonEntry) =>
        VirtualPath(Path.ChangeExtension(skeletonEntry, ".tscn"));

    public static string VirtualPath(string relativePath) =>
        CachePathCase.Spell(relativePath).Replace('\\', '/').TrimStart('/');

    public static string? ActorOf(string entry)
    {
        const string prefix = "meshes/actors/";
        if (!entry.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        int slash = entry.IndexOf('/', prefix.Length);
        return slash < 0 ? null : entry[prefix.Length..slash];
    }

    public static bool OwnedByStage(string entry, string stage, string? ba2Path) =>
        !string.IsNullOrEmpty(ba2Path)
        || ((ActorOf(entry) == "character") == string.Equals(stage, GardenConvertCli.HkxStageKey, StringComparison.OrdinalIgnoreCase));

    public static string ChunkPackFileName(string basePackFileName, int chunkIndex)
    {
        if (chunkIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(chunkIndex), "Chunk index must be non-negative.");
        if (chunkIndex == 0)
            return basePackFileName;
        string stem = Path.GetFileNameWithoutExtension(basePackFileName);
        return $"{stem}_{chunkIndex:D2}{GpakCacheDiscovery.Extension}";
    }

    public static long EstimateClipBytes(AnimationClipData clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        return EstimateClipBytes(
            clip.Tracks?.Length ?? 0,
            clip.KeyCount,
            clip.Events?.Length ?? 0,
            clip.RootMotion?.Deltas?.Length ?? 0);
    }

    public static long EstimateClipBytes(int trackCount, int keyCount, int eventCount, int rootDeltaCount)
    {
        long tracks = Math.Max(0, trackCount);
        long keys = Math.Max(0, keyCount);
        long trackBytes = tracks * keys * BytesPerTrackKey;
        long eventBytes = Math.Max(0, eventCount) * BytesPerEventOverhead;
        long rootBytes = Math.Max(0, rootDeltaCount) * 4L * sizeof(double);
        return trackBytes + eventBytes + rootBytes;
    }

    public static IReadOnlyList<List<T>> PartitionIntoWaves<T>(
        IReadOnlyList<T> items,
        Func<T, long> estimateBytes,
        AnimationWaveLimits limits)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(estimateBytes);
        if (limits.MaxItems < 1)
            throw new ArgumentOutOfRangeException(nameof(limits), "Wave item cap must be at least 1.");
        if (limits.MaxEstimatedBytes < 1)
            throw new ArgumentOutOfRangeException(nameof(limits), "Wave byte cap must be at least 1.");

        var waves = new List<List<T>>();
        if (items.Count == 0)
            return waves;

        var current = new List<T>(Math.Min(items.Count, limits.MaxItems));
        long currentBytes = 0;
        for (int i = 0; i < items.Count; i++)
        {
            T item = items[i];
            long itemBytes = Math.Max(0, estimateBytes(item));
            bool overCount = current.Count >= limits.MaxItems;
            bool overBytes = current.Count > 0 && currentBytes + itemBytes > limits.MaxEstimatedBytes;
            if (overCount || overBytes)
            {
                waves.Add(current);
                current = new List<T>(Math.Min(items.Count - i, limits.MaxItems));
                currentBytes = 0;
            }
            current.Add(item);
            currentBytes += itemBytes;
        }
        waves.Add(current);
        return waves;
    }

    private sealed class ClipKeyBuffers(int trackCount, int keyCount)
    {
        public string[] TrackPaths { get; } = new string[trackCount];
        public double[] Translations { get; } = new double[trackCount * keyCount * 3];
        public double[] Rotations { get; } = new double[trackCount * keyCount * 4];
        public double[] Scales { get; } = new double[trackCount * keyCount * 3];
    }

    public static AnimationClipBuildResult BuildClipEntry(
        string virtualPath,
        AnimationClipData clip,
        string[] boneNames)
    {
        if (string.IsNullOrWhiteSpace(virtualPath))
            return new AnimationClipBuildResult(null, "Virtual path is empty.");
        if (clip.KeyCount < 1 || !float.IsFinite(clip.Length) || clip.Length < 0f)
            return new AnimationClipBuildResult(null, "Plain clip has no keys or an invalid length.");

        int trackCount = clip.Tracks.Length;
        int keyCount = clip.KeyCount;
        var buffers = new ClipKeyBuffers(trackCount, keyCount);
        for (int t = 0; t < trackCount; t++)
        {
            string? trackError = TryFillTrack(clip.Tracks[t], boneNames, keyCount, out string path);
            if (trackError is not null)
                return new AnimationClipBuildResult(null, trackError);
            buffers.TrackPaths[t] = path;
            if (!TryCopyTrackKeys(clip.Tracks[t], t, keyCount, buffers))
                return new AnimationClipBuildResult(null, $"Plain clip track for bone {boneNames[clip.Tracks[t].Bone]} contains non-finite keys.");
        }

        float outLen = clip.Length > 0f ? clip.Length : 1f;
        var meta = BuildClipMeta(clip, outLen, out string? metaError);
        if (meta is null)
            return new AnimationClipBuildResult(null, metaError);

        var entry = new GardenBakerAnimBatchEntry
        {
            Path = virtualPath,
            Compress = false,
            Clip = new GardenBakerAnimClipSpec
            {
                Length = clip.Length,
                KeyCount = keyCount,
                LoopMode = 0,
                TrackPaths = buffers.TrackPaths,
                Translations = buffers.Translations,
                Rotations = buffers.Rotations,
                Scales = buffers.Scales,
                Meta = meta,
            },
        };
        return new AnimationClipBuildResult(entry, null);
    }

    private static string? TryFillTrack(
        AnimationTrackData track,
        string[] boneNames,
        int keyCount,
        out string path)
    {
        path = "";
        if (track.Bone < 0 || track.Bone >= boneNames.Length)
            return $"Plain clip track binds bone {track.Bone} of {boneNames.Length}.";
        if (track.Translations.Length != keyCount || track.Rotations.Length != keyCount || track.Scales.Length != keyCount)
            return $"Plain clip track for bone {boneNames[track.Bone]} does not have {keyCount} keys.";
        path = $"{AnimationSkeletonTscnWriter.SkeletonNodeName}:{boneNames[track.Bone]}";
        return null;
    }

    private static bool TryCopyTrackKeys(
        AnimationTrackData track,
        int trackIndex,
        int keyCount,
        ClipKeyBuffers buffers)
    {
        int baseKey = trackIndex * keyCount;
        for (int k = 0; k < keyCount; k++)
        {
            Vector3 tr = track.Translations[k];
            Quaternion q = track.Rotations[k];
            Vector3 sc = track.Scales[k];
            if (!IsFinite(tr) || !IsFinite(q) || !IsFinite(sc))
                return false;
            int idx3 = (baseKey + k) * 3;
            int idx4 = (baseKey + k) * 4;
            buffers.Translations[idx3] = tr.X;
            buffers.Translations[idx3 + 1] = tr.Y;
            buffers.Translations[idx3 + 2] = tr.Z;
            buffers.Rotations[idx4] = q.X;
            buffers.Rotations[idx4 + 1] = q.Y;
            buffers.Rotations[idx4 + 2] = q.Z;
            buffers.Rotations[idx4 + 3] = q.W;
            buffers.Scales[idx3] = sc.X;
            buffers.Scales[idx3 + 1] = sc.Y;
            buffers.Scales[idx3 + 2] = sc.Z;
        }
        return true;
    }

    private static Dictionary<string, object?>? BuildClipMeta(AnimationClipData clip, float outLen, out string? error)
    {
        error = null;
        var events = new List<Dictionary<string, object?>>(clip.Events.Length);
        foreach (var ev in clip.Events)
        {
            if (!float.IsFinite(ev.Time) || ev.Time < 0f || ev.Time > outLen)
            {
                error = "Plain clip event time is outside the clip.";
                return null;
            }
            events.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["time"] = ev.Time,
                ["name"] = ev.Name,
            });
        }
        var meta = new Dictionary<string, object?>(4, StringComparer.Ordinal)
        {
            [EventsMeta] = events,
        };
        if (clip.RootMotion.Available)
        {
            meta[AuthoredSpeedMeta] = clip.RootMotion.MeanPlanarSpeed;
            meta[AuthoredTurnRateMeta] = clip.RootMotion.MeanTurnRate;
            meta[RootMotionMeta] = PackRootMotionDeltas(clip.RootMotion.Deltas, clip.Length);
        }
        return meta;
    }

    private static float[] PackRootMotionDeltas(IReadOnlyList<Vector4> deltas, float lengthSeconds)
    {
        if (deltas is null || deltas.Count == 0 || !float.IsFinite(lengthSeconds) || lengthSeconds <= 0f)
            return [];
        var packed = new float[1 + (deltas.Count * 4)];
        packed[0] = lengthSeconds;
        for (int i = 0; i < deltas.Count; i++)
        {
            Vector4 d = deltas[i];
            if (!float.IsFinite(d.X) || !float.IsFinite(d.Y) || !float.IsFinite(d.Z) || !float.IsFinite(d.W))
                return [];
            int offset = 1 + (i * 4);
            packed[offset] = d.X;
            packed[offset + 1] = d.Y;
            packed[offset + 2] = d.Z;
            packed[offset + 3] = d.W;
        }
        return packed;
    }

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool IsFinite(Quaternion q) =>
        float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);
}
