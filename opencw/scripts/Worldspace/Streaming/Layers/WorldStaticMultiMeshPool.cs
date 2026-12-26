using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Godot;

namespace OpenCommonwealth;

public sealed class WorldStaticMultiMeshPool
{
    public const string PoolNodeName = "__WorldStaticBatchPool";
    public const float BaselineClusterSizeMetres = 256.0f;
    public const float DefaultClusterSizeMetres = 128.0f;
    public const float ShadowCasterClusterSizeMetres = 24.0f;
    public const float ReferenceShadowCasterClusterSizeMetres = 24.0f;
    private const string PooledNodePrefix = "__WorldStaticBatch_";

    private static readonly ConditionalWeakTable<Node3D, WorldStaticMultiMeshPool> Pools = new();
    private static bool? _enabledOverride;

    private readonly Node3D _host;
    private readonly Node3D _poolRoot;
    private readonly Dictionary<PoolBucketKey, PoolBucket> _buckets = new();
    private readonly Dictionary<ulong, List<PoolBucketKey>> _cellBuckets = new();
    private readonly Queue<PoolBucketKey> _dirtyQueue = new();
    private int _nextNodeId;
    private bool _disposed;

    public static bool Enabled
    {
        get => _enabledOverride ?? !string.Equals(System.Environment.GetEnvironmentVariable("OPENCW_WORLD_MULTIMESH_POOL"), "0", StringComparison.Ordinal);
        set => _enabledOverride = value;
    }

    public static float ClusterSizeFor(Services.Lighting.LightingTier tier, bool castsShadow, bool unranged)
    {
        if (castsShadow)
            return unranged && tier == Services.Lighting.LightingTier.Baseline
                ? BaselineClusterSizeMetres
                : unranged && tier != Services.Lighting.LightingTier.Reference
                    ? ShadowCasterClusterSizeMetres
                    : ReferenceShadowCasterClusterSizeMetres;
        return tier == Services.Lighting.LightingTier.Baseline || (unranged && tier != Services.Lighting.LightingTier.Reference)
            ? BaselineClusterSizeMetres
            : DefaultClusterSizeMetres;
    }

    public static (int X, int Z) SpatialClusterOf(Vector3 origin, float clusterSizeM = DefaultClusterSizeMetres)
    {
        float inv = 1.0f / Math.Max(clusterSizeM, 1.0f);
        return ((int)MathF.Floor((float)origin.X * inv), (int)MathF.Floor((float)origin.Z * inv));
    }

    private WorldStaticMultiMeshPool(Node3D host)
    {
        _host = host;
        _poolRoot = new Node3D { Name = PoolNodeName };
        _poolRoot.TreeExiting += OnPoolRootExiting;
        host.AddChild(_poolRoot);
    }

    public static void ShowWholeForMap(Node3D host, Action<Node> showWhole)
    {
        if (!GodotObject.IsInstanceValid(host)) return;
        if (!Pools.TryGetValue(host, out var pool) || pool._disposed) return;
        pool.FlushDirty(0.0);
        if (GodotObject.IsInstanceValid(pool._poolRoot))
            showWhole(pool._poolRoot);
    }

    internal static void ReleaseCell(Node3D host, Node3D cellRoot)
    {
        if (!GodotObject.IsInstanceValid(host) || !GodotObject.IsInstanceValid(cellRoot)) return;
        if (!Pools.TryGetValue(host, out var pool) || pool._disposed) return;
        pool.UnregisterCell(cellRoot.GetInstanceId(), restoreVisibility: true);
    }

    public static bool HasDirtyForHost(Node3D host) =>
        GodotObject.IsInstanceValid(host)
        && Pools.TryGetValue(host, out var pool)
        && !pool._disposed
        && pool._dirtyQueue.Count > 0;

    public static void FlushDirtyForHost(Node3D host, double budgetMs)
    {
        if (!GodotObject.IsInstanceValid(host)) return;
        if (!Pools.TryGetValue(host, out var pool) || pool._disposed) return;
        pool.FlushDirty(budgetMs);
    }

    internal static CellBatchStats RegisterCell(
        Node3D host,
        Node3D cellRoot,
        Dictionary<CellStaticMultiMeshBatcher.BatchKey, List<(MeshInstance3D Mesh, Transform3D LocalTransform)>> groups,
        int eligible,
        int clamped)
    {
        if (!GodotObject.IsInstanceValid(host) || !GodotObject.IsInstanceValid(cellRoot))
            return new CellBatchStats(eligible, 0, 0, clamped);

        var pool = GetOrCreate(host);
        if (pool._disposed)
            return new CellBatchStats(eligible, 0, 0, clamped);

        return pool.AddCellGroups(cellRoot, groups, eligible, clamped);
    }

    private static WorldStaticMultiMeshPool GetOrCreate(Node3D host)
    {
        if (Pools.TryGetValue(host, out var existing) && !existing._disposed && GodotObject.IsInstanceValid(existing._poolRoot))
            return existing;

        var created = new WorldStaticMultiMeshPool(host);
        Pools.AddOrUpdate(host, created);
        return created;
    }

    private CellBatchStats AddCellGroups(
        Node3D cellRoot,
        Dictionary<CellStaticMultiMeshBatcher.BatchKey, List<(MeshInstance3D Mesh, Transform3D LocalTransform)>> groups,
        int eligible,
        int clamped)
    {
        ulong cellId = cellRoot.GetInstanceId();
        if (_cellBuckets.ContainsKey(cellId))
            return new CellBatchStats(eligible, 0, 0, clamped);

        Transform3D cellToHost = cellRoot.Transform;
        var touched = new List<PoolBucketKey>(groups.Count);
        var touchedSet = new HashSet<PoolBucketKey>();

        var tier = Lighting.LightingQuality.Settings.Tier;
        foreach (var (batchKey, items) in groups)
        {
            bool castsShadow = batchKey.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off;
            bool unranged = batchKey.VisBeginDm <= 0 && batchKey.VisEndDm <= 0;
            float clusterSize = ClusterSizeFor(tier, castsShadow, unranged);
            int clusterSizeKey = (int)clusterSize;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                Transform3D hostXform = cellToHost * item.LocalTransform;
                var (cx, cz) = SpatialClusterOf(hostXform.Origin, clusterSize);
                var bucketKey = new PoolBucketKey(batchKey, cx, cz, clusterSizeKey);

                if (!_buckets.TryGetValue(bucketKey, out var bucket))
                {
                    bucket = new PoolBucket(batchKey);
                    _buckets[bucketKey] = bucket;
                }
                bucket.Entries.Add(new PoolEntry(cellId, item.Mesh, hostXform));
                if (touchedSet.Add(bucketKey))
                    touched.Add(bucketKey);
            }
        }

        if (touched.Count == 0)
            return new CellBatchStats(eligible, 0, 0, clamped);

        _cellBuckets[cellId] = touched;
        cellRoot.TreeExiting += () => UnregisterCell(cellId);

        int batched = 0;
        for (int i = 0; i < touched.Count; i++)
        {
            var bucketKey = touched[i];
            var bucket = _buckets[bucketKey];
            MarkDirty(bucketKey, bucket);
            if (bucket.Entries.Count >= 2)
                batched += bucket.Entries.Count;
        }
        return new CellBatchStats(eligible, batched, 0, clamped);
    }

    private void UnregisterCell(ulong cellId, bool restoreVisibility = false)
    {
        if (!_cellBuckets.Remove(cellId, out var keys))
            return;
        if (_disposed || !GodotObject.IsInstanceValid(_poolRoot) || !_poolRoot.IsInsideTree())
            return;

        List<MeshInstance3D>? toRestore = restoreVisibility ? new List<MeshInstance3D>() : null;
        for (int i = 0; i < keys.Count; i++)
        {
            var bucketKey = keys[i];
            if (!_buckets.TryGetValue(bucketKey, out var bucket))
                continue;
            RemoveCellEntries(bucket, cellId, toRestore);
            if (bucket.Entries.Count == 0)
            {
                bucket.Dirty = false;
                FreeBucketNode(bucket);
                _buckets.Remove(bucketKey);
            }
            else if (toRestore == null && bucket.Entries.Count >= 2)
            {
                MarkDirty(bucketKey, bucket);
            }
            else
            {
                bucket.Dirty = false;
                RebuildBucket(bucket);
            }
        }
        if (toRestore != null)
        {
            for (int i = 0; i < toRestore.Count; i++)
            {
                if (GodotObject.IsInstanceValid(toRestore[i]))
                    toRestore[i].Visible = true;
            }
        }
    }

    private void MarkDirty(PoolBucketKey key, PoolBucket bucket)
    {
        if (bucket.Dirty)
            return;
        bucket.Dirty = true;
        _dirtyQueue.Enqueue(key);
    }

    private void FlushDirty(double budgetMs)
    {
        if (_dirtyQueue.Count == 0 || _disposed || !GodotObject.IsInstanceValid(_poolRoot) || !_poolRoot.IsInsideTree())
            return;
        bool unbounded = budgetMs <= 0.0;
        long startTicks = unbounded ? 0 : Stopwatch.GetTimestamp();
        int rebuilt = 0;
        while (_dirtyQueue.Count > 0 && (unbounded || rebuilt == 0 || Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds < budgetMs))
        {
            var bucketKey = _dirtyQueue.Dequeue();
            if (!_buckets.TryGetValue(bucketKey, out var bucket) || !bucket.Dirty)
                continue;
            bucket.Dirty = false;
            RebuildBucket(bucket);
            if (bucket.Entries.Count == 0)
            {
                FreeBucketNode(bucket);
                _buckets.Remove(bucketKey);
            }
            rebuilt++;
        }
    }

    private static void RemoveCellEntries(PoolBucket bucket, ulong cellId, List<MeshInstance3D>? toRestore)
    {
        var entries = bucket.Entries;
        int write = 0;
        for (int read = 0; read < entries.Count; read++)
        {
            var entry = entries[read];
            if (entry.CellId == cellId)
            {
                if (toRestore != null && GodotObject.IsInstanceValid(entry.Mesh))
                    toRestore.Add(entry.Mesh);
                continue;
            }
            if (GodotObject.IsInstanceValid(entry.Mesh))
                entries[write++] = entry;
        }
        if (write < entries.Count)
            entries.RemoveRange(write, entries.Count - write);
    }

    private void RebuildBucket(PoolBucket bucket)
    {
        var entries = bucket.Entries;
        PruneInvalidEntries(entries);
        if (entries.Count < 2)
        {
            FreeBucketNode(bucket);
            if (entries.Count == 1 && GodotObject.IsInstanceValid(entries[0].Mesh))
                entries[0].Mesh.Visible = true;
            return;
        }

        int count = entries.Count;
        var buffer = new float[count * 12];
        for (int i = 0; i < count; i++)
        {
            var entry = entries[i];
            CellStaticMultiMeshBatcher.WriteTransform(buffer, i * 12, in entry.HostTransform);
            if (entry.Mesh.Visible)
                entry.Mesh.Visible = false;
        }

        var first = entries[0].Mesh;
        if (bucket.Node != null && GodotObject.IsInstanceValid(bucket.Node) && bucket.Node.Multimesh != null)
        {
            var mm = bucket.Node.Multimesh;
            mm.InstanceCount = count;
            mm.Buffer = buffer;
            CellStaticMultiMeshBatcher.ApplyPaddedVisibilityRange(bucket.Node, first.VisibilityRangeBegin, first.VisibilityRangeEnd);
            return;
        }

        var mmi = CellStaticMultiMeshBatcher.CreateMultiMeshNode(first, bucket.Key, buffer, count, PooledNodePrefix + (_nextNodeId++));
        bucket.Node = mmi;
        _poolRoot.AddChild(mmi);
    }

    private static void PruneInvalidEntries(List<PoolEntry> entries)
    {
        int write = 0;
        for (int read = 0; read < entries.Count; read++)
            if (GodotObject.IsInstanceValid(entries[read].Mesh))
                entries[write++] = entries[read];
        if (write < entries.Count)
            entries.RemoveRange(write, entries.Count - write);
    }

    private static void FreeBucketNode(PoolBucket bucket)
    {
        if (bucket.Node != null)
        {
            if (GodotObject.IsInstanceValid(bucket.Node))
                bucket.Node.QueueFree();
            bucket.Node = null;
        }
    }

    private void OnPoolRootExiting()
    {
        _disposed = true;
        _dirtyQueue.Clear();
        _buckets.Clear();
        _cellBuckets.Clear();
        Pools.Remove(_host);
    }

    private readonly record struct PoolBucketKey(CellStaticMultiMeshBatcher.BatchKey Key, int ClusterX, int ClusterZ, int ClusterSizeMetres);

    private readonly struct PoolEntry
    {
        public readonly ulong CellId;
        public readonly MeshInstance3D Mesh;
        public readonly Transform3D HostTransform;

        public PoolEntry(ulong cellId, MeshInstance3D mesh, Transform3D hostTransform)
        {
            CellId = cellId;
            Mesh = mesh;
            HostTransform = hostTransform;
        }
    }

    private sealed class PoolBucket
    {
        public readonly CellStaticMultiMeshBatcher.BatchKey Key;
        public readonly List<PoolEntry> Entries = new(4);
        public MultiMeshInstance3D? Node;
        public bool Dirty;

        public PoolBucket(CellStaticMultiMeshBatcher.BatchKey key) => Key = key;
    }
}
