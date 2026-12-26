using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.VGeo;

namespace OpenCommonwealth;

public sealed class NearFieldMdiPool : IDisposable
{
    private const int MaxMeshVertices = 16_384;
    private const int MaxActiveBuckets = 96;
    private const int MinItemsToCreateBucket = 4;
    private static readonly ConditionalWeakTable<Node3D, NearFieldMdiPool> Pools = new();
    private static readonly ConditionalWeakTable<Mesh, CachedSurface> SurfaceCache = new();
    private static readonly bool EnvDisabled = string.Equals(System.Environment.GetEnvironmentVariable("OPENCW_NEAR_FIELD_MDI"), "0", StringComparison.Ordinal);
    private static readonly string? HiZEnvValue = System.Environment.GetEnvironmentVariable(HlodTwoPassConfig.NearMdiHiZEnvVar);
    private static readonly StringName NearFieldSettingName = new("garden/lod/near_field_mdi");
    private static readonly StringName NearMdiHiZSettingName = new(HlodTwoPassConfig.NearMdiHiZProjectSetting);

    private sealed class NearDispatchJob
    {
        public readonly float[] Planes = new float[24];
        public readonly List<(NearFieldMdiBucket Bucket, int Clusters)> Snapshot = new();
        public Vector3 CamPos;
        public float ProjScale;
        public bool FrustumCull;
        public HlodHiZPyramid? HiZ;
    }

    private readonly Node3D _host;
    private readonly Rid _scenario;
    private readonly Dictionary<NearFieldMdiBucketKey, NearFieldMdiBucket> _buckets = new();
    private readonly Dictionary<ulong, List<NearFieldMdiBucket>> _cellBuckets = new();
    private readonly ConcurrentQueue<NearDispatchJob> _dispatchQueue = new();
    private readonly ConcurrentBag<NearDispatchJob> _dispatchPool = new();
    private Callable _dispatchCallable;
    private bool _hasDispatchCallable;
    private MeshletPageStreamer? _meshletStreamer;
    private const float HiZTeleportDistSq = 4.0f;
    private bool _disposed;
    private int _loggedBuckets = -1;
    private bool _hasLastCamPos;
    private Vector3 _lastCamPos;

    internal MeshletPageStreamer? MeshletStreamer => _meshletStreamer;

    internal void AttachMeshletStreamer(MeshletPageStreamer? streamer)
    {
        if (ReferenceEquals(_meshletStreamer, streamer)) return;
        _meshletStreamer?.Dispose();
        _meshletStreamer = streamer;
    }

    private sealed class CachedSurface
    {
        public Vector3[] Positions = Array.Empty<Vector3>();
        public Vector3[] Normals = Array.Empty<Vector3>();
        public float[] Tangents = Array.Empty<float>();
        public Vector2[] Uvs = Array.Empty<Vector2>();
        public Color[] Colors = Array.Empty<Color>();
        public int[] Indices = Array.Empty<int>();
        public bool Valid;
    }

    public static bool Enabled
    {
        get
        {
            if (EnvDisabled)
                return false;
            if (ProjectSettings.HasSetting(NearFieldSettingName)
                && !ProjectSettings.GetSetting(NearFieldSettingName).AsBool())
                return false;
            return HlodMegabuffer.IsEngineSupported && Lighting.LightingQuality.Settings.HlodGpuCull;
        }
    }

    public static bool HiZEnabled
    {
        get
        {
            if (!HlodMegabuffer.IsTwoPassHiZEnabled) return false;
            bool? setting = ProjectSettings.HasSetting(NearMdiHiZSettingName)
                ? ProjectSettings.GetSetting(NearMdiHiZSettingName).AsBool()
                : null;
            return HlodTwoPassConfig.ResolveNearMdiHiZEnabled(
                HiZEnvValue,
                setting,
                Enabled);
        }
    }

    private NearFieldMdiPool(Node3D host, Rid scenario)
    {
        _host = host;
        _scenario = scenario;
        host.TreeExiting += Dispose;
        host.VisibilityChanged += ApplyHostVisibility;
        if (MeshletPageStreamer.Enabled && MeshletPageStreamer.IsEngineSupported)
        {
            var streamer = new MeshletPageStreamer();
            _meshletStreamer = streamer;
            RenderingServer.CallOnRenderThread(Callable.From(() =>
            {
                if (_disposed || !ReferenceEquals(_meshletStreamer, streamer)) return;
                var rd = RenderingServer.GetRenderingDevice();
                string? initErr = rd == null ? "RenderingDevice unavailable" : streamer.InitOnRenderThread(rd);
                if (initErr != null)
                {
                    GD.PushWarning($"[NearFieldMdiPool] MeshletPageStreamer init failed: {initErr}");
                    streamer.Dispose();
                    if (ReferenceEquals(_meshletStreamer, streamer)) _meshletStreamer = null;
                }
            }));
        }
    }

    private void ApplyHostVisibility()
    {
        bool visible = _host.IsVisibleInTree();
        foreach (var b in _buckets.Values) b.SetVisible(visible);
    }

    internal static CellBatchStats RegisterCell(
        Node3D host,
        Node3D cellRoot,
        Dictionary<CellStaticMultiMeshBatcher.BatchKey, List<(MeshInstance3D Mesh, Transform3D LocalTransform)>> groups,
        int eligible,
        int clamped)
    {
        if (!Enabled || !GodotObject.IsInstanceValid(host) || !GodotObject.IsInstanceValid(cellRoot))
            return WorldStaticMultiMeshPool.RegisterCell(host, cellRoot, groups, eligible, clamped);

        var world = host.GetWorld3D();
        if (world == null || !world.Scenario.IsValid)
            return WorldStaticMultiMeshPool.RegisterCell(host, cellRoot, groups, eligible, clamped);

        var pool = GetOrCreate(host, world.Scenario);
        if (pool._disposed)
            return WorldStaticMultiMeshPool.RegisterCell(host, cellRoot, groups, eligible, clamped);

        return pool.AddCellGroups(cellRoot, groups, eligible, clamped);
    }

    public static void DispatchForHost(Node3D host, Camera3D? camera, HlodHiZPyramid? hiz = null)
    {
        if (!GodotObject.IsInstanceValid(host) || camera == null) return;
        if (!Pools.TryGetValue(host, out var pool) || pool._disposed) return;
        pool.DispatchAll(camera, hiz);
    }

    internal static void ReleaseCell(Node3D host, Node3D cellRoot)
    {
        if (!GodotObject.IsInstanceValid(host) || !GodotObject.IsInstanceValid(cellRoot)) return;
        if (!Pools.TryGetValue(host, out var pool) || pool._disposed) return;
        pool.UnregisterCell(cellRoot.GetInstanceId());
    }

    private static NearFieldMdiPool GetOrCreate(Node3D host, Rid scenario)
    {
        if (Pools.TryGetValue(host, out var existing) && !existing._disposed)
            return existing;
        var created = new NearFieldMdiPool(host, scenario);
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
        var byBucket = new Dictionary<NearFieldMdiBucketKey, (Material Mat, List<CellStaticMultiMeshBatcher.BatchKey> Keys, List<(MeshInstance3D Mesh, CachedSurface Surf, Transform3D Xform)> Items)>();
        var fallback = new Dictionary<CellStaticMultiMeshBatcher.BatchKey, List<(MeshInstance3D Mesh, Transform3D LocalTransform)>>(groups);

        foreach (var (batchKey, items) in groups)
        {
            if (items.Count == 0) continue;
            var first = items[0].Mesh;
            if (!TryExtractEligibleSurface(first, out var surf, out var mat)) continue;
            var bKey = new NearFieldMdiBucketKey(mat.GetRid().Id, first.Layers);
            if (!byBucket.TryGetValue(bKey, out var entry))
                byBucket[bKey] = entry = (mat, new List<CellStaticMultiMeshBatcher.BatchKey>(), new List<(MeshInstance3D, CachedSurface, Transform3D)>(items.Count));
            entry.Keys.Add(batchKey);
            for (int i = 0; i < items.Count; i++)
                entry.Items.Add((items[i].Mesh, surf, cellToHost * items[i].LocalTransform));
        }

        var usedBuckets = new List<NearFieldMdiBucket>();
        int mdiBatched = 0;
        int mdiCreated = 0;

        foreach (var (bKey, entry) in byBucket)
        {
            bool isNew = !_buckets.TryGetValue(bKey, out var bucket);
            if (isNew && (entry.Items.Count < MinItemsToCreateBucket || _buckets.Count >= MaxActiveBuckets))
                continue;

            if (isNew)
            {
                bucket = new NearFieldMdiBucket(_scenario, entry.Mat, bKey);
                bucket.SetVisible(_host.IsVisibleInTree());
                _buckets[bKey] = bucket;
            }
            if (PackAndUpload(bucket!, cellId, entry.Items))
            {
                usedBuckets.Add(bucket!);
                mdiBatched += entry.Items.Count;
                if (isNew) mdiCreated++;
                foreach (var key in entry.Keys) fallback.Remove(key);
                if (_meshletStreamer != null && _meshletStreamer.IsEnabled)
                {
                    for (int m = 0; m < entry.Items.Count; m++)
                    {
                        var item = entry.Items[m];
                        if (item.Mesh.Mesh != null)
                            EnqueuePlacementMeshletBuild(item.Mesh.Mesh.GetRid().Id, item.Surf.Positions, item.Surf.Indices, item.Xform);
                    }
                }
            }
            else
            {
                DisposeIfEmpty(bucket!);
            }
        }

        if (usedBuckets.Count > 0)
        {
            _cellBuckets[cellId] = usedBuckets;
            cellRoot.TreeExiting += () => UnregisterCell(cellId);
        }

        var fbStats = fallback.Count > 0
            ? WorldStaticMultiMeshPool.RegisterCell(_host, cellRoot, fallback, 0, 0)
            : new CellBatchStats(0, 0, 0, 0);
        return new CellBatchStats(eligible, mdiBatched + fbStats.BatchedMeshes, mdiCreated + fbStats.MultiMeshNodesCreated, clamped);
    }

    private void EnqueuePlacementMeshletBuild(ulong meshRid, Vector3[] localPositions, int[] indices, Transform3D xform)
    {
        if (_meshletStreamer == null || localPositions.Length < 3 || indices.Length < 3) return;
        ulong placementKey = ComputePlacementKey(meshRid, xform);
        var worldPositions = new Vector3[localPositions.Length];
        for (int i = 0; i < localPositions.Length; i++)
            worldPositions[i] = xform * localPositions[i];
        _meshletStreamer.EnqueueMeshBuild(placementKey, worldPositions, indices);
    }

    private static ulong ComputePlacementKey(ulong meshRid, Transform3D xform)
    {
        const ulong seed = 11400714819323198485UL;
        const ulong prime = 1099511628211UL;
        ulong h = meshRid ^ seed;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits((float)xform.Origin.X)) * prime;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits((float)xform.Origin.Y)) * prime;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits((float)xform.Origin.Z)) * prime;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits((float)xform.Basis.Column0.X)) * prime;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits((float)xform.Basis.Column1.Y)) * prime;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits((float)xform.Basis.Column2.Z)) * prime;
        return h == 0 ? 1UL : h;
    }

    private static bool TryExtractEligibleSurface(MeshInstance3D mi, out CachedSurface surf, out Material mat)
    {
        surf = null!;
        mat = null!;
        if (mi.Mesh is not ArrayMesh am || am.GetSurfaceCount() != 1) return false;
        if ((am.SurfaceGetFormat(0) & Mesh.ArrayFormat.FormatCustom1) != 0) return false;
        if (mi.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off) return false;
        if (mi.Transparency > 0f || mi.VisibilityRangeBegin > 0f || mi.VisibilityRangeEnd > 0f) return false;

        var resolved = mi.MaterialOverride
            ?? (mi.GetSurfaceOverrideMaterialCount() > 0 ? mi.GetSurfaceOverrideMaterial(0) : null)
            ?? am.SurfaceGetMaterial(0);
        if (resolved == null || !resolved.GetRid().IsValid) return false;

        surf = SurfaceCache.GetValue(am, ExtractSurface);
        if (!surf.Valid) return false;
        mat = resolved;
        return true;
    }

    private static CachedSurface ExtractSurface(Mesh mesh)
    {
        var result = new CachedSurface();
        if (mesh is not ArrayMesh am || am.GetSurfaceCount() != 1) return result;
        using var arrays = am.SurfaceGetArrays(0);
        if (arrays.Count < (int)Mesh.ArrayType.Max) return result;
        var pos = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var nrm = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        var idx = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        if (pos.Length < 3 || pos.Length > MaxMeshVertices || nrm.Length != pos.Length || idx.Length < 3)
            return result;

        result.Positions = pos;
        result.Normals = nrm;
        result.Tangents = arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array();
        result.Uvs = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        result.Colors = arrays[(int)Mesh.ArrayType.Color].AsColorArray();
        result.Indices = idx;
        result.Valid = true;
        return result;
    }

    private static bool PackAndUpload(
        NearFieldMdiBucket bucket,
        ulong cellId,
        List<(MeshInstance3D Mesh, CachedSurface Surf, Transform3D Xform)> items)
    {
        int totalVerts = 0;
        int totalIndices = 0;
        for (int i = 0; i < items.Count; i++)
        {
            totalVerts += items[i].Surf.Positions.Length;
            totalIndices += items[i].Surf.Indices.Length;
        }
        var pBytes = new byte[totalVerts * NearFieldMdiBucket.PositionStride];
        var nBytes = new byte[totalVerts * NearFieldMdiBucket.NormalStride];
        var aBytes = new byte[totalVerts * NearFieldMdiBucket.AttributeStride];
        var iBytes = new byte[totalIndices * 4];
        var buffers = new PackBuffers(pBytes, nBytes, aBytes, iBytes);
        var clusters = new List<NearFieldMdiCluster>(items.Count);
        var meshes = new List<MeshInstance3D>(items.Count);

        int vCursor = 0;
        int iCursor = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var (mesh, surf, xform) = items[i];
            var (min, max) = PackOneItem(surf, xform, buffers, vCursor, iCursor);
            clusters.Add(new NearFieldMdiCluster((float)min.X, (float)min.Y, (float)min.Z, (float)max.X, (float)max.Y, (float)max.Z, iCursor, surf.Indices.Length, vCursor, 0));
            meshes.Add(mesh);
            vCursor += surf.Positions.Length;
            iCursor += surf.Indices.Length;
        }
        return bucket.TryAddCell(cellId, pBytes, nBytes, aBytes, iBytes, clusters, meshes);
    }

    private readonly record struct PackBuffers(byte[] Positions, byte[] Normals, byte[] Attributes, byte[] Indices);

    private static (Vector3 Min, Vector3 Max) PackOneItem(CachedSurface surf, in Transform3D xform, in PackBuffers buffers, int vStart, int iStart)
    {
        var (pBytes, nBytes, aBytes, iBytes) = buffers;
        var normalBasis = xform.Basis.Inverse().Transposed();
        bool hasTan = surf.Tangents.Length >= surf.Positions.Length * 4;
        bool hasUv = surf.Uvs.Length == surf.Positions.Length;
        bool hasCol = surf.Colors.Length == surf.Positions.Length;

        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;

        for (int v = 0; v < surf.Positions.Length; v++)
        {
            var wp = xform * surf.Positions[v];
            float wx = (float)wp.X, wy = (float)wp.Y, wz = (float)wp.Z;
            if (wx < minX) minX = wx; if (wx > maxX) maxX = wx;
            if (wy < minY) minY = wy; if (wy > maxY) maxY = wy;
            if (wz < minZ) minZ = wz; if (wz > maxZ) maxZ = wz;

            var wn = (normalBasis * surf.Normals[v]).Normalized();
            var (nu, nv) = HlodVertexFormat.OctEncode(wn.X, wn.Y, wn.Z);
            double tx = hasTan ? surf.Tangents[v * 4] : 1.0;
            double ty = hasTan ? surf.Tangents[v * 4 + 1] : 0.0;
            double tz = hasTan ? surf.Tangents[v * 4 + 2] : 0.0;
            double ts = hasTan ? surf.Tangents[v * 4 + 3] : 1.0;
            var wt = (xform.Basis * new Vector3(tx, ty, tz)).Normalized();
            var (ox, oy, oz) = HlodVertexFormat.Orthogonal(wn.X, wn.Y, wn.Z, wt.X, wt.Y, wt.Z);
            var (tu, tv) = HlodVertexFormat.OctTangentEncode(ox, oy, oz, ts);

            int po = (vStart + v) * NearFieldMdiBucket.PositionStride;
            BinaryPrimitives.WriteSingleLittleEndian(pBytes.AsSpan(po + 0, 4), wx);
            BinaryPrimitives.WriteSingleLittleEndian(pBytes.AsSpan(po + 4, 4), wy);
            BinaryPrimitives.WriteSingleLittleEndian(pBytes.AsSpan(po + 8, 4), wz);
            int no = (vStart + v) * NearFieldMdiBucket.NormalStride;
            BinaryPrimitives.WriteUInt16LittleEndian(nBytes.AsSpan(no + 0, 2), HlodVertexFormat.Unorm16(nu));
            BinaryPrimitives.WriteUInt16LittleEndian(nBytes.AsSpan(no + 2, 2), HlodVertexFormat.Unorm16(nv));
            BinaryPrimitives.WriteUInt16LittleEndian(nBytes.AsSpan(no + 4, 2), tu);
            BinaryPrimitives.WriteUInt16LittleEndian(nBytes.AsSpan(no + 6, 2), tv);

            int ao = (vStart + v) * NearFieldMdiBucket.AttributeStride;
            Color col = hasCol ? surf.Colors[v] : Colors.White;
            aBytes[ao + 0] = (byte)Math.Clamp((int)MathF.Round(col.R * 255f), 0, 255);
            aBytes[ao + 1] = (byte)Math.Clamp((int)MathF.Round(col.G * 255f), 0, 255);
            aBytes[ao + 2] = (byte)Math.Clamp((int)MathF.Round(col.B * 255f), 0, 255);
            aBytes[ao + 3] = (byte)Math.Clamp((int)MathF.Round(col.A * 255f), 0, 255);
            float u = hasUv ? (float)surf.Uvs[v].X : 0f;
            float uvV = hasUv ? (float)surf.Uvs[v].Y : 0f;
            BinaryPrimitives.WriteSingleLittleEndian(aBytes.AsSpan(ao + 4, 4), u);
            BinaryPrimitives.WriteSingleLittleEndian(aBytes.AsSpan(ao + 8, 4), uvV);
        }

        for (int k = 0; k < surf.Indices.Length; k++)
            BinaryPrimitives.WriteUInt32LittleEndian(iBytes.AsSpan((iStart + k) * 4, 4), (uint)surf.Indices[k]);

        return (new Vector3(minX, minY, minZ), new Vector3(maxX, maxY, maxZ));
    }

    private void UnregisterCell(ulong cellId)
    {
        if (_disposed || !_cellBuckets.Remove(cellId, out var buckets)) return;
        for (int i = 0; i < buckets.Count; i++)
        {
            buckets[i].UnregisterCell(cellId);
            DisposeIfEmpty(buckets[i]);
        }
    }

    private void DisposeIfEmpty(NearFieldMdiBucket bucket)
    {
        if (bucket.LiveCells > 0 || bucket.Failed) return;
        if (_buckets.GetValueOrDefault(bucket.Key) == bucket) _buckets.Remove(bucket.Key);
        bucket.Dispose();
    }

    private void DispatchAll(Camera3D camera, HlodHiZPyramid? hiz)
    {
        if (_buckets.Count == 0) return;
        var vp = camera.GetViewport();
        float height = vp != null ? MathF.Max(1f, (float)vp.GetVisibleRect().Size.Y) : 1080f;
        float projScale = height / (2f * MathF.Tan(Mathf.DegToRad((float)camera.Fov) * 0.5f));
        var planes = Lighting.ReflectionProbeScheduler.GetFrustumCached(camera);
        if (!_dispatchPool.TryTake(out var job)) job = new NearDispatchJob();
        job.Snapshot.Clear();
        int totalClusters = 0;
        int totalMeshes = 0;
        foreach (var b in _buckets.Values)
        {
            if (b.Ready && b.LiveCells > 0)
            {
                job.Snapshot.Add((b, b.LiveClusters));
                totalClusters += b.LiveClusters;
                totalMeshes += b.BatchedMeshCount;
            }
        }
        if (job.Snapshot.Count == 0)
        {
            if (_dispatchPool.Count < 4) _dispatchPool.Add(job);
            return;
        }
        for (int i = 0; i < 6 && i < planes.Count; i++)
        {
            var pl = planes[i];
            job.Planes[i * 4 + 0] = -(float)pl.Normal.X;
            job.Planes[i * 4 + 1] = -(float)pl.Normal.Y;
            job.Planes[i * 4 + 2] = -(float)pl.Normal.Z;
            job.Planes[i * 4 + 3] = (float)pl.D;
        }
        var camPos = camera.GlobalPosition;
        bool teleported = _hasLastCamPos && (float)camPos.DistanceSquaredTo(_lastCamPos) > HiZTeleportDistSq;
        _lastCamPos = camPos;
        _hasLastCamPos = true;
        bool frustumCull = !(_host.IsInsideTree() && _host.GetTree().Paused);
        HlodHiZPyramid? effectiveHiz = frustumCull && !teleported && HiZEnabled ? hiz : null;
        if (_loggedBuckets != job.Snapshot.Count)
        {
            _loggedBuckets = job.Snapshot.Count;
            GD.Print($"NEAR_MDI active=1 buckets={job.Snapshot.Count} clusters={totalClusters} meshes_batched={totalMeshes} hiz={(effectiveHiz != null ? 1 : 0)}");
        }
        _meshletStreamer?.PollCompletedBuilds();
        job.CamPos = camPos;
        job.ProjScale = projScale;
        job.FrustumCull = frustumCull;
        job.HiZ = effectiveHiz;
        _dispatchQueue.Enqueue(job);
        if (!_hasDispatchCallable)
        {
            _dispatchCallable = Callable.From(DrainDispatchQueue);
            _hasDispatchCallable = true;
        }
        RenderingServer.CallOnRenderThread(_dispatchCallable);
    }

    private void DrainDispatchQueue()
    {
        while (_dispatchQueue.TryDequeue(out var job))
        {
            try
            {
                if (_disposed) continue;
                for (int i = 0; i < job.Snapshot.Count; i++)
                    job.Snapshot[i].Bucket.DispatchOnRenderThread(job.Snapshot[i].Clusters, job.CamPos, job.ProjScale, job.FrustumCull, job.Planes, job.HiZ);
                if (_meshletStreamer is { IsReady: true, IsEnabled: true })
                {
                    var args = new MeshletPageCullShader.MeshletCullFrameArgs
                    {
                        CamPos = job.CamPos,
                        ProjScale = job.ProjScale,
                        PixelThreshold = 2.0f,
                        FrustumCull = job.FrustumCull,
                        ConeCull = true,
                        HiZWidth = 1f,
                        HiZHeight = 1f,
                        HiZMips = 1f,
                        HiZBias = 0.0005f,
                    };
                    _meshletStreamer.StepOnRenderThread(in args, job.Planes, ReadOnlySpan<float>.Empty);
                }
            }
            finally
            {
                job.Snapshot.Clear();
                job.HiZ = null;
                if (_dispatchPool.Count < 4) _dispatchPool.Add(job);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (GodotObject.IsInstanceValid(_host))
        {
            _host.TreeExiting -= Dispose;
            _host.VisibilityChanged -= ApplyHostVisibility;
        }
        foreach (var b in _buckets.Values) b.Dispose();
        _buckets.Clear();
        _cellBuckets.Clear();
        var streamerToDispose = _meshletStreamer;
        _meshletStreamer = null;
        if (streamerToDispose != null)
            RenderingServer.CallOnRenderThread(Callable.From(streamerToDispose.Dispose));
        Pools.Remove(_host);
    }
}
