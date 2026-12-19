using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Visibility;

namespace OpenCommonwealth;

internal sealed class NearFieldMdiBucket : IDisposable
{
    public const int PositionStride = 12;
    public const int NormalStride = 8;
    public const int VertexStride = PositionStride + NormalStride;
    public const int AttributeStride = 12;

    private static readonly StringName MeshSurfaceSetIndirectDrawName = "mesh_surface_set_indirect_draw";
    private static readonly StringName MeshSurfaceSetIndirectDrawPass2Name = "mesh_surface_set_indirect_draw_pass2";
    private static readonly Godot.Aabb WorldAabb = new(new Vector3(-65536, -65536, -65536), new Vector3(131072, 131072, 131072));
    private static readonly byte[] ActiveFlagBytes = { 1, 0, 0, 0 };
    private static readonly long SurfaceFormat =
        (long)(RenderingServer.ArrayFormat.FormatVertex
               | RenderingServer.ArrayFormat.FormatNormal
               | RenderingServer.ArrayFormat.FormatTangent
               | RenderingServer.ArrayFormat.FormatColor
               | RenderingServer.ArrayFormat.FormatTexUV
               | RenderingServer.ArrayFormat.FormatIndex
               | RenderingServer.ArrayFormat.FlagFormatCurrentVersion);

    private readonly NearFieldMdiBucketPlan _plan;
    private readonly HlodMegaCullPass _cull;
    private readonly Rid _mesh;
    private readonly Rid _instance;
    private readonly bool _twoPassEnabled;
    private Material? _material;
    private readonly List<MeshInstance3D> _hiddenMeshes = new();
    private readonly Dictionary<ulong, List<MeshInstance3D>> _cellHidden = new();
    private volatile bool _ready;
    private volatile bool _disposed;
    private volatile bool _visible = true;
    private volatile string? _error;

    public bool Ready => _ready;
    public bool Failed => _error != null;
    public int LiveCells => _plan.LiveCells;
    public int LiveClusters => _plan.ClusterHighWater;
    public int BatchedMeshCount => _hiddenMeshes.Count;
    public NearFieldMdiBucketKey Key { get; }

    public NearFieldMdiBucket(Rid scenario, Material material, in NearFieldMdiBucketKey key)
    {
        Key = key;
        _twoPassEnabled = HlodMegabuffer.IsTwoPassHiZEnabled;
        _material = material;
        _plan = new NearFieldMdiBucketPlan();
        _cull = new HlodMegaCullPass(NearFieldMdiBucketPlan.DefaultMaxClusters, NearFieldMdiBucketPlan.DefaultMaxCells);
        _mesh = CreateEmptyMesh(material.GetRid());
        _instance = RenderingServer.InstanceCreate2(_mesh, scenario);
        RenderingServer.InstanceSetTransform(_instance, Transform3D.Identity);
        RenderingServer.InstanceSetLayerMask(_instance, key.LayerMask);
        RenderingServer.InstanceGeometrySetCastShadowsSetting(_instance, RenderingServer.ShadowCastingSetting.Off);
        RenderingServer.InstanceSetCustomAabb(_instance, WorldAabb);
        if (CullWhitelist.RaySceneExcludeFlag() is { } rayFlag)
            RenderingServer.InstanceGeometrySetFlag(_instance, rayFlag, true);
        RenderingServer.InstanceSetVisible(_instance, false);
        RenderingServer.CallOnRenderThread(Callable.From(InitOnRenderThread));
    }

    private static readonly byte[] ZeroVertices = new byte[NearFieldMdiBucketPlan.DefaultMaxVertices * VertexStride];
    private static readonly byte[] ZeroAttributes = new byte[NearFieldMdiBucketPlan.DefaultMaxVertices * AttributeStride];
    private static readonly byte[] ZeroIndices = new byte[NearFieldMdiBucketPlan.DefaultMaxIndices * 4];

    private static Rid CreateEmptyMesh(Rid materialRid)
    {
        using var d = new Godot.Collections.Dictionary();
        var surfaces = new Godot.Collections.Array<Godot.Collections.Dictionary>();
        using Variant aabb = WorldAabb;
        d["primitive"] = (int)RenderingServer.PrimitiveType.Triangles;
        d["format"] = SurfaceFormat;
        d["vertex_data"] = ZeroVertices;
        d["attribute_data"] = ZeroAttributes;
        d["index_data"] = ZeroIndices;
        d["vertex_count"] = NearFieldMdiBucketPlan.DefaultMaxVertices;
        d["index_count"] = NearFieldMdiBucketPlan.DefaultMaxIndices;
        d["aabb"] = aabb;
        surfaces.Add(d);
        var mesh = RenderingServer.MeshCreateFromSurfaces(surfaces);
        RenderingServer.MeshSurfaceSetMaterial(mesh, 0, materialRid);
        RenderingServer.MeshSetCustomAabb(mesh, WorldAabb);
        return mesh;
    }

    private void InitOnRenderThread()
    {
        if (_disposed) return;
        var rd = RenderingServer.GetRenderingDevice();
        if (rd == null)
        {
            _error = "RenderingDevice unavailable";
            RestoreAllMeshesOnMainThread();
            return;
        }
        string? err;
        try { err = _cull.Init(rd); }
        catch (Exception ex) { err = ex.Message; }
        if (err is not null)
        {
            _error = err;
            GD.PrintErr($"NEAR_MDI init failed: {err}");
            RestoreAllMeshesOnMainThread();
            return;
        }
        RenderingServer.Singleton.Call(
            MeshSurfaceSetIndirectDrawName,
            _mesh, 0, _cull.IndirectBuffer, 0u, _cull.CountBuffer, 0u,
            (uint)NearFieldMdiBucketPlan.DefaultMaxClusters, (uint)HlodMegabufferShader.IndirectCommandBytes);
        if (HlodMegabuffer.IsTwoPassEngineSupported)
        {
            using var pass2 = new Godot.Collections.Dictionary
            {
                ["indirect_buffer"] = _cull.IndirectBufferPass2,
                ["offset"] = 0u,
                ["count_buffer"] = _cull.CountBufferPass2,
                ["count_offset"] = 0u,
                ["max_draw_count"] = (uint)NearFieldMdiBucketPlan.DefaultMaxClusters,
                ["stride"] = (uint)HlodMegabufferShader.IndirectCommandBytes,
            };
            RenderingServer.Singleton.Call(MeshSurfaceSetIndirectDrawPass2Name, _mesh, 0, pass2);
        }
        RenderingServer.InstanceSetVisible(_instance, _visible);
        _ready = true;
    }

    public void SetVisible(bool visible)
    {
        _visible = visible;
        if (!_disposed && _ready) RenderingServer.InstanceSetVisible(_instance, visible);
    }

    public bool TryAddCell(
        ulong cellId,
        byte[] posData,
        byte[] normData,
        byte[] attrData,
        byte[] indexData,
        List<NearFieldMdiCluster> clusters,
        List<MeshInstance3D> sourceMeshes)
    {
        if (_disposed || Failed) return false;
        int vc = posData.Length / PositionStride;
        int ic = indexData.Length / 4;
        var alloc = _plan.TryAllocate(cellId, vc, ic, clusters.Count);
        if (alloc == null) return false;

        var shifted = new List<NearFieldMdiCluster>(clusters.Count);
        for (int i = 0; i < clusters.Count; i++)
        {
            var c = clusters[i];
            shifted.Add(c with
            {
                CellSlot = alloc.TileSlot,
                FirstIndex = alloc.IndexStart + c.FirstIndex,
                VertexOffset = alloc.VertexStart + c.VertexOffset,
            });
        }
        byte[] nodeBytes = NearFieldMdiBucketPlan.PackMegaNodes(shifted);
        int nodeOffsetBytes = alloc.ClusterStart * HlodMegabufferShader.MegaNodeBytes;
        int pOffBytes = alloc.VertexStart * PositionStride;
        int nOffBytes = NearFieldMdiBucketPlan.DefaultMaxVertices * PositionStride + alloc.VertexStart * NormalStride;
        int aOffBytes = alloc.VertexStart * AttributeStride;
        int iOffBytes = alloc.IndexStart * 4;
        int tileSlot = alloc.TileSlot;

        RenderingServer.MeshSurfaceUpdateVertexRegion(_mesh, 0, pOffBytes, posData);
        RenderingServer.MeshSurfaceUpdateVertexRegion(_mesh, 0, nOffBytes, normData);
        RenderingServer.MeshSurfaceUpdateAttributeRegion(_mesh, 0, aOffBytes, attrData);
        RenderingServer.MeshSurfaceUpdateIndexRegion(_mesh, 0, iOffBytes, indexData);
        RenderingServer.CallOnRenderThread(Callable.From(() =>
        {
            if (_disposed || !_ready) return;
            var chunks = new List<(int, byte[])>(1) { (nodeOffsetBytes, nodeBytes) };
            var err = _cull.WriteTile(chunks, tileSlot, ActiveFlagBytes);
            if (err == Error.Ok) return;
            GD.PrintErr($"NEAR_MDI cluster upload failed: {err}");
            Callable.From(() => RestoreAndDropCell(cellId)).CallDeferred();
        }));

        _cellHidden[cellId] = sourceMeshes;
        for (int i = 0; i < sourceMeshes.Count; i++)
        {
            sourceMeshes[i].Visible = false;
            _hiddenMeshes.Add(sourceMeshes[i]);
        }
        return true;
    }

    private void RestoreAndDropCell(ulong cellId) => UnregisterCell(cellId);

    public void UnregisterCell(ulong cellId)
    {
        if (_disposed) return;
        if (_cellHidden.Remove(cellId, out var meshes))
        {
            for (int i = 0; i < meshes.Count; i++)
            {
                if (GodotObject.IsInstanceValid(meshes[i]))
                    meshes[i].Visible = true;
                _hiddenMeshes.Remove(meshes[i]);
            }
        }
        var released = _plan.ReleaseCell(cellId);
        if (released == null) return;
        int slot = released.TileSlot;
        int cStart = released.ClusterStart;
        int cCount = released.ClusterCount;
        RenderingServer.CallOnRenderThread(Callable.From(() =>
        {
            if (_disposed || !_ready) return;
            _cull.ClearSlot(slot, cStart, cCount);
        }));
    }

    public void DispatchOnRenderThread(int clusters, Vector3 camPos, float projScale, bool frustumCull, ReadOnlySpan<float> sixPlanesRgba, HlodHiZPyramid? hiz = null)
    {
        if (_disposed || !_ready) return;
        var dispatch = new HlodMegaDispatchParams
        {
            ClusterCount = clusters,
            CamPos = camPos,
            ProjectionScale = projScale,
            ThresholdPx = 0.5f,
            BackfaceCull = false,
            FrustumCull = frustumCull,
            HiZ = hiz,
            TwoPass = hiz != null && _twoPassEnabled,
        };
        _cull.Dispatch(dispatch, sixPlanesRgba);
    }

    private void RestoreAllMeshes()
    {
        for (int i = 0; i < _hiddenMeshes.Count; i++)
            if (GodotObject.IsInstanceValid(_hiddenMeshes[i]))
                _hiddenMeshes[i].Visible = true;
        _hiddenMeshes.Clear();
        _cellHidden.Clear();
    }

    private void RestoreAllMeshesOnMainThread()
    {
        Callable.From(RestoreAllMeshes).CallDeferred();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ready = false;
        RestoreAllMeshes();
        if (_instance.IsValid) RenderingServer.FreeRid(_instance);
        if (_mesh.IsValid) RenderingServer.FreeRid(_mesh);
        _material = null;
        RenderingServer.CallOnRenderThread(Callable.From(_cull.Free));
    }
}
