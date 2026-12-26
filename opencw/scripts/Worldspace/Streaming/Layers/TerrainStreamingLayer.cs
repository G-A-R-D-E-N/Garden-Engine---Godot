using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;
using OpenCommonwealth.Visibility;
using Slot = OpenCommonwealth.Services.Worldspace.CellResidency.Slot;
using SlotState = OpenCommonwealth.Services.Worldspace.CellResidency.SlotState;

namespace OpenCommonwealth;

internal sealed class TerrainStreamingLayer
{
    private readonly HashSet<TerrainNodeId> _external = new();
    private readonly HashSet<TerrainNodeId> _pinnedExternal = new();
    private TerrainLodRenderer? _terrainLod;
    private ParentFrame _terrainFrame;
    private bool _terrainLodOnly;
    private bool _usesParentLand;
    private int _builtRange = -1;
    private TerrainDetailCollision? _detailCollision;
    private NodePath? _detailCollisionTargetPath;
    private FarShadowRenderer? _farShadows;

    public TerrainLodRenderer? Renderer => _terrainLod;
    public ParentFrame TerrainParentFrame => _terrainFrame;
    public FarShadowRenderer? TerrainFarShadows => _farShadows;
    public TerrainDetailCollision? DetailCollision => _detailCollision;

    public void SetTerrainVisible(bool visible) => _terrainLod?.SetVisible(visible);

    public void CutFarShadows() => _farShadows?.Cut();

    public void SetFarShadowPresent(Vector2I key, bool persistent, bool present) =>
        _farShadows?.SetPresent(key, persistent, present);

    public void ClearFarShadowPresence() => _farShadows?.ClearPresence();

    private static int EffectiveTerrainLodRangeCells()
    {
        var s = LightingQuality.Settings;
        return s.Tier == LightingTier.Baseline ? Math.Min(s.TerrainLodRangeCells, 2) : s.TerrainLodRangeCells;
    }

    public bool ShouldRebuildOnSettingChange(bool serializing, bool enabled) =>
        !serializing && enabled && _builtRange != EffectiveTerrainLodRangeCells();

    public void RebuildTerrain(
        Node3D host,
        bool enabled,
        bool parentTerrain,
        bool parentGroundAoInOwnCells,
        bool childGroundAo,
        int detailRadius,
        int debugView,
        bool castShadows,
        bool rayGround,
        WorldspaceManifest? manifest,
        WorldspaceManifest? parentManifest,
        string manifestPath,
        int bucketSize,
        IEnumerable<(Vector2I Key, bool Persistent)> fullPresence,
        Dictionary<Vector2I, Slot> cellSlots,
        FloraStreamingLayer flora)
    {
        Dispose(cellSlots, flora);
        _builtRange = EffectiveTerrainLodRangeCells();
        if (!enabled || !host.IsInsideTree()) return;
        var path = parentTerrain ? manifest?.TerrainLodFrom(parentManifest) : manifest?.TerrainLodResPath;
        if (path == null) return;
        if (RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility")
        {
            GD.PushWarning("WorldspaceStreamer: the terrain LOD needs the Forward+ or Mobile renderer; it is off under Compatibility.");
            return;
        }
        _terrainLodOnly = parentTerrain && manifest!.DrawsParentLodOnly && path != manifest.TerrainLodResPath;
        _usesParentLand = parentTerrain && !_terrainLodOnly && path != manifest!.TerrainLodResPath;
        _terrainFrame = _terrainLodOnly ? manifest!.Frame : default;
        var openCells = !_terrainLodOnly && path != manifest!.TerrainLodResPath && !parentGroundAoInOwnCells
            ? manifest.CellsWithScenes()
            : null;
        var ownGroundAo = openCells != null && childGroundAo ? manifestPath.GetBaseDir().PathJoin("terrain") : null;
        _terrainLod = TerrainLodRenderer.TryCreate(path, host.GetWorld3D().Scenario, _terrainLodOnly ? 0 : detailRadius, out var error, openCells, ownGroundAo, _builtRange);
        if (_terrainLod == null)
        {
            GD.PrintErr($"WorldspaceStreamer: {error}");
            return;
        }
        _terrainLod.Frame = _terrainFrame;
        _terrainLod.DebugView = debugView;
        _terrainLod.CastShadows = castShadows && LightingQuality.Settings.Tier != LightingTier.Baseline;
        _terrainLod.RayGroundEnabled = rayGround;
        _terrainLod.SetVisible(host.IsVisibleInTree());
        RebuildFarShadows(host, path, bucketSize, fullPresence);
    }

    public void Dispose(Dictionary<Vector2I, Slot> cellSlots, FloraStreamingLayer flora)
    {
        DisposeFarShadows();
        flora.DisposeGrass();
        flora.DisposePlantWind();
        if (_detailCollision != null && GodotObject.IsInstanceValid(_detailCollision)) _detailCollision.Lod = null;
        _terrainLod?.Dispose();
        _terrainLod = null;
        _terrainFrame = default;
        _terrainLodOnly = false;
        _usesParentLand = false;
        _pinnedExternal.Clear();
        foreach (var slot in cellSlots.Values)
            if (slot.TerrainMesh != null && GodotObject.IsInstanceValid(slot.TerrainMesh))
            {
                SetTerrainRayOnly(slot, false);
                slot.TerrainMesh.Visible = true;
            }
    }

    public void DisposeOnDestroy()
    {
        DisposeFarShadows();
        _terrainLod?.Dispose();
        _terrainLod = null;
    }

    public void UpdateTerrain(
        Camera3D? camera,
        Vector3 focus,
        bool haveFocus,
        bool governorClear,
        Dictionary<Vector2I, Slot> cellSlots,
        WorldspaceManifest? manifest)
    {
        if (_terrainLod == null || manifest == null) return;
        if (camera == null && !haveFocus) return;

        CollectExternalCells(cellSlots);

        var frustum = Engine.IsEditorHint() || camera == null ? null : ReflectionProbeScheduler.GetFrustumCached(camera);
        var settings = LightingQuality.Settings;
        _terrainLod.LargeMapsAllowed = governorClear && settings.TerrainLargeMaps;
        _terrainLod.Update(camera?.GlobalPosition ?? focus, frustum, _external, _pinnedExternal);

        SyncResidentTerrainMeshes(cellSlots);
    }

    private void CollectExternalCells(Dictionary<Vector2I, Slot> cellSlots)
    {
        _external.Clear();
        _pinnedExternal.Clear();
        foreach (var (grid, slot) in cellSlots)
        {
            if (slot.State != SlotState.Resident || (!slot.HasTerrain && (!_terrainLodOnly || slot.Root == null)))
                continue;
            var (x, y) = _terrainFrame.ParentCell(grid.X, grid.Y, WorldGrid.CellSizeFo4);
            var node = _terrainLod!.CellNode(x, y);
            _external.Add(node);
            if (ParentTerrainPolicy.ShouldPinOwnTerrainCell(_usesParentLand, slot.HasTerrain))
                _pinnedExternal.Add(node);
        }
    }

    private void SyncResidentTerrainMeshes(Dictionary<Vector2I, Slot> cellSlots)
    {
        foreach (var (grid, slot) in cellSlots)
        {
            if (slot.State != SlotState.Resident || slot.TerrainMesh == null)
                continue;
            bool pinned = ParentTerrainPolicy.ShouldPinOwnTerrainCell(_usesParentLand, slot.HasTerrain);
            bool detail = !pinned && _terrainLod!.IsDetailCell(grid.X, grid.Y);
            bool rayOnly = detail && !_terrainLod!.RayGroundReady(grid.X, grid.Y);
            SetTerrainRayOnly(slot, rayOnly);
            slot.TerrainMesh.Visible = !detail || rayOnly;
            if (slot.TerrainGiAlbedo || !LightingQuality.DdgiActive) continue;
            slot.TerrainGiAlbedo = SetTerrainGiAlbedo(slot.TerrainMesh, grid);
        }
    }

    public void UpdateDetailCollision(
        Node host,
        bool enabled,
        NodePath? targetPath,
        Vector3? focusOverride,
        Func<Vector2I, StaticBody3D?> cellTerrainBody)
    {
        if (Engine.IsEditorHint()) return;
        PhysicsBody3D? body;
        if (!enabled || _terrainLod is not { DetailRadius: > 0 } || targetPath == null || targetPath.IsEmpty)
        {
            body = null;
        }
        else if (_detailCollision != null
                 && GodotObject.IsInstanceValid(_detailCollision)
                 && targetPath.Equals(_detailCollisionTargetPath)
                 && _detailCollision.Body is { } cachedBody
                 && GodotObject.IsInstanceValid(cachedBody)
                 && cachedBody.IsInsideTree())
        {
            body = cachedBody;
        }
        else
        {
            body = host.GetNodeOrNull<PhysicsBody3D>(targetPath);
        }
        if (body == null)
        {
            _detailCollisionTargetPath = null;
            if (_detailCollision != null && GodotObject.IsInstanceValid(_detailCollision)) _detailCollision.Lod = null;
            return;
        }
        if (_detailCollision != null && GodotObject.IsInstanceValid(_detailCollision) && !ReferenceEquals(_detailCollision.Body, body))
        {
            host.RemoveChild(_detailCollision);
            _detailCollision.QueueFree();
            _detailCollision = null;
        }
        if (_detailCollision == null || !GodotObject.IsInstanceValid(_detailCollision))
        {
            _detailCollision = new TerrainDetailCollision(body, cellTerrainBody);
            host.AddChild(_detailCollision);
        }
        _detailCollisionTargetPath = targetPath;
        _detailCollision.Focus = focusOverride;
        _detailCollision.Lod = _terrainLod;
    }

    public void SetDetailCollisionFocus(Vector3? focus)
    {
        if (_detailCollision != null && GodotObject.IsInstanceValid(_detailCollision))
            _detailCollision.Focus = focus;
    }

    private static void SetTerrainRayOnly(Slot slot, bool rayOnly)
    {
        if (slot.TerrainRayOnly == rayOnly || slot.TerrainMesh == null || CullWhitelist.RaySceneOnlyFlag() is not { } flag) return;
        RenderingServer.InstanceGeometrySetFlag(slot.TerrainMesh.GetInstance(), flag, rayOnly);
        if (CullWhitelist.RaySceneOccluderFlag() is { } occluder)
            RenderingServer.InstanceGeometrySetFlag(slot.TerrainMesh.GetInstance(), occluder, rayOnly);
        if (rayOnly) slot.TerrainCast = slot.TerrainMesh.CastShadow;
        slot.TerrainMesh.CastShadow = rayOnly ? GeometryInstance3D.ShadowCastingSetting.Off : slot.TerrainCast;
        slot.TerrainRayOnly = rayOnly;
    }

    private bool SetTerrainGiAlbedo(MeshInstance3D mesh, Vector2I grid)
    {
        if (_terrainLod!.CellAlbedo(grid.X, grid.Y) is not { } albedo) return false;
        for (int k = 0; k < mesh.GetSurfaceOverrideMaterialCount(); k++)
            if (mesh.GetSurfaceOverrideMaterial(k) is ShaderMaterial m)
                m.SetShaderParameter(TerrainLodRenderer.GiAlbedoParam, albedo);
        return true;
    }

    private void RebuildFarShadows(
        Node host,
        string terrainLodResPath,
        int bucketSize,
        IEnumerable<(Vector2I Key, bool Persistent)> fullPresence)
    {
        DisposeFarShadows();
        if (Engine.IsEditorHint()) return;
        var renderer = FarShadowRenderer.TryCreate(terrainLodResPath, bucketSize, _terrainFrame, out var note);
        if (renderer == null)
        {
            GD.Print($"WorldspaceStreamer: far shadows inactive: {note}");
            return;
        }
        _farShadows = renderer;
        foreach (var (key, persistent) in fullPresence) renderer.SetPresent(key, persistent, true);
        Callable.From(() =>
        {
            if (ReferenceEquals(renderer, _farShadows) && GodotObject.IsInstanceValid(renderer) && renderer.GetParent() == null)
                host.AddChild(renderer);
        }).CallDeferred();
    }

    private void DisposeFarShadows()
    {
        if (_farShadows is not { } renderer) return;
        _farShadows = null;
        if (!GodotObject.IsInstanceValid(renderer)) return;
        renderer.Retire();
        renderer.QueueFree();
    }
}
