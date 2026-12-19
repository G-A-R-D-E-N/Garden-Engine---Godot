using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;

namespace OpenCommonwealth;

public sealed class WorldStaticMultiMeshPool
{
    public const string PoolNodeName = "__WorldStaticBatchPool";
    public const float DefaultClusterSizeMetres = 128.0f;
    public const float ShadowCasterClusterSizeMetres = 32.0f;
    private const string PooledNodePrefix = "__WorldStaticBatch_";

    private static readonly ConditionalWeakTable<Node3D, WorldStaticMultiMeshPool> Pools = new();
    private static bool? _enabledOverride;

    private readonly Node3D _host;
    private readonly Node3D _poolRoot;
    private readonly Dictionary<PoolBucketKey, PoolBucket> _buckets = new();
    private readonly Dictionary<ulong, List<PoolBucketKey>> _cellBuckets = new();
    private int _nextNodeId;
    private bool _disposed;

    public static bool Enabled
    {
        get => _enabledOverride ?? !string.Equals(System.Environment.GetEnvironmentVariable("OPENCW_WORLD_MULTIMESH_POOL"), "0", StringComparison.Ordinal);
        set => _enabledOverride = value;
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
        if (GodotObject.IsInstanceValid(pool._poolRoot))
            showWhole(pool._poolRoot);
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
            float clusterSize = castsShadow
                ? ShadowCasterClusterSizeMetres
                : tier == Services.Lighting.LightingTier.Baseline || tier != Services.Lighting.LightingTier.Reference && unranged
                    ? 256.0f
                    : DefaultClusterSizeMetres;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                Transform3D hostXform = cellToHost * item.LocalTransform;
                var (cx, cz) = SpatialClusterOf(hostXform.Origin, clusterSize);
                var bucketKey = new PoolBucketKey(batchKey, cx, cz);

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
        int created = 0;
        for (int i = 0; i < touched.Count; i++)
        {
            var bucket = _buckets[touched[i]];
            bool hadNode = bucket.Node != null;
            RebuildBucket(bucket);
            if (bucket.Entries.Count >= 2)
            {
                batched += bucket.Entries.Count;
                if (!hadNode && bucket.Node != null)
                    created++;
            }
        }
        return new CellBatchStats(eligible, batched, created, clamped);
    }

    private void UnregisterCell(ulong cellId)
    {
        if (!_cellBuckets.Remove(cellId, out var keys))
            return;
        if (_disposed || !GodotObject.IsInstanceValid(_poolRoot) || !_poolRoot.IsInsideTree())
            return;

        for (int i = 0; i < keys.Count; i++)
        {
            var bucketKey = keys[i];
            if (!_buckets.TryGetValue(bucketKey, out var bucket))
                continue;
            RemoveCellEntries(bucket, cellId);
            if (bucket.Entries.Count == 0)
            {
                FreeBucketNode(bucket);
                _buckets.Remove(bucketKey);
            }
            else
            {
                RebuildBucket(bucket);
            }
        }
    }

    private static void RemoveCellEntries(PoolBucket bucket, ulong cellId)
    {
        var entries = bucket.Entries;
        int write = 0;
        for (int read = 0; read < entries.Count; read++)
        {
            var entry = entries[read];
            if (entry.CellId != cellId && GodotObject.IsInstanceValid(entry.Mesh))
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
        _buckets.Clear();
        _cellBuckets.Clear();
        Pools.Remove(_host);
    }

    private readonly record struct PoolBucketKey(CellStaticMultiMeshBatcher.BatchKey Key, int ClusterX, int ClusterZ);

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

        public PoolBucket(CellStaticMultiMeshBatcher.BatchKey key) => Key = key;
    }
}
