using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class HlodHiZController
{
    private HlodHiZPyramid? _hiz;
    private HlodHiZPreOpaqueEffect? _preOpaque;
    private Compositor? _compositor;

    public HlodHiZPyramid? Pyramid => _hiz;

    public void Disable()
    {
        if (_hiz != null) _hiz.Enabled = false;
        if (_preOpaque != null) _preOpaque.Enabled = false;
    }

    public void EnsurePyramid(Camera3D camera, HlodRenderer hlod)
    {
        var comp = camera.Compositor;
        if (comp == null)
        {
            comp = new Compositor();
            camera.Compositor = comp;
        }
        _hiz ??= new HlodHiZPyramid();
        _preOpaque ??= new HlodHiZPreOpaqueEffect();
        _preOpaque.Bind(_hiz);
        if (!ReferenceEquals(_compositor, comp))
        {
            if (_compositor != null && GodotObject.IsInstanceValid(_compositor))
            {
                var prev = _compositor.CompositorEffects;
                bool changed = prev.Remove(_hiz) | prev.Remove(_preOpaque);
                if (changed) _compositor.CompositorEffects = prev;
            }
            var effects = comp.CompositorEffects;
            bool added = false;
            if (!effects.Contains(_preOpaque)) { effects.Add(_preOpaque); added = true; }
            if (!effects.Contains(_hiz)) { effects.Add(_hiz); added = true; }
            if (added) comp.CompositorEffects = effects;
            _compositor = comp;
        }
        _hiz.Enabled = hlod.GpuCullEnabled;
        _preOpaque.Enabled = hlod.GpuCullEnabled && HlodMegabuffer.IsTwoPassHiZEnabled;
        hlod.SetHiZPyramid(_hiz);
    }

    public HlodHiZPyramid? DetachPyramid(HlodRenderer? hlod)
    {
        hlod?.SetHiZPyramid(null);
        var hiz = _hiz;
        var preOpaque = _preOpaque;
        var comp = _compositor;
        _hiz = null;
        _preOpaque = null;
        _compositor = null;
        if (preOpaque != null)
        {
            preOpaque.Enabled = false;
            preOpaque.Bind(null);
        }
        if (hiz == null) return null;
        hiz.Enabled = false;
        if (comp != null && GodotObject.IsInstanceValid(comp))
        {
            var effects = comp.CompositorEffects;
            bool removed = effects.Remove(hiz);
            if (preOpaque != null) removed |= effects.Remove(preOpaque);
            if (removed) comp.CompositorEffects = effects;
        }
        return hiz;
    }
}

internal sealed class HlodMonitorSet
{
    private const string Prefix = "OpenCW/HLOD ";
    private readonly List<StringName> _monitors = new();

    public void RegisterMonitors(Func<HlodRenderer?> getHlod)
    {
        if (!HlodMonitorRegistration.ShouldRegister(Engine.IsEditorHint(), _monitors.Count)) return;
        AddOne("nodes resident", () => getHlod()?.ResidentNodes ?? 0, Performance.MonitorType.Quantity);
        AddOne("nodes loading", () => getHlod()?.LoadingNodes ?? 0, Performance.MonitorType.Quantity);
        AddOne("nodes missing", () => getHlod()?.MissingNodes ?? 0, Performance.MonitorType.Quantity);
        AddOne("triangles", () => getHlod()?.ResidentTriangles ?? 0, Performance.MonitorType.Quantity);
        AddOne("update", () => (getHlod()?.LastUpdateMs ?? 0) / 1000, Performance.MonitorType.Time);
        AddOne("cache", () => getHlod()?.CachedBytes ?? 0, Performance.MonitorType.Memory);
        AddOne("models", () => getHlod()?.ModelBytes ?? 0, Performance.MonitorType.Memory);
        AddOne("fades running", () => getHlod()?.RunningFades ?? 0, Performance.MonitorType.Quantity);
        AddOne("pairs revealed", () => getHlod()?.RevealedLastFrame ?? 0, Performance.MonitorType.Quantity);
        AddOne("parts needed", () => getHlod()?.NeededParts ?? 0, Performance.MonitorType.Quantity);
        AddOne("retires held", () => getHlod()?.HeldRetires ?? 0, Performance.MonitorType.Quantity);
    }

    private void AddOne(string name, Func<double> value, Performance.MonitorType type)
    {
        StringName id = Prefix + name;
        if (!HlodMonitorRegistration.ShouldAdd(Performance.HasCustomMonitor(id))) return;
        Performance.AddCustomMonitor(id, Callable.From(value), null, type);
        _monitors.Add(id);
    }

    public void UnregisterMonitors()
    {
        foreach (var id in _monitors)
            if (Performance.HasCustomMonitor(id)) Performance.RemoveCustomMonitor(id);
        _monitors.Clear();
    }
}

internal sealed class HlodShadowFloorTracker
{
    private const double SunSearchSeconds = 2;
    private const double FloorRefreshMetres = 8;

    private DirectionalLight3D? _shadowSun;
    private double _sunSearchAt;

    public Func<(bool Present, DirectionalLight3D? Light)>? EnvironmentShadowCaster { get; set; }
    private TerrainLodRenderer? _floorTerrain;
    private Vector3 _floorAt;
    private double _floorReach = -1;
    private double _terrainMin = double.NaN;
    private Func<Services.Terrain.TerrainNodeId, Services.Terrain.Aabb?>? _floorBounds;
    private readonly Stack<(Services.Terrain.TerrainNodeId Id, Services.Terrain.Aabb Box)> _floorStack = new();

    public void ClearTracking()
    {
        _floorTerrain = null;
        _floorReach = -1;
        _shadowSun = null;
    }

    public DirectionalLight3D? FindSun(Node3D host, double clock)
    {
        if (EnvironmentShadowCaster?.Invoke() is { } environment && environment.Present) return environment.Light;
        if (_shadowSun != null && GodotObject.IsInstanceValid(_shadowSun) && _shadowSun.IsInsideTree() && _shadowSun.ShadowEnabled) return _shadowSun;
        _shadowSun = null;
        if (clock < _sunSearchAt) return null;
        _sunSearchAt = clock + SunSearchSeconds;
        Node? root = Engine.IsEditorHint() ? host.GetTree()?.EditedSceneRoot : host.GetTree()?.CurrentScene;
        root ??= host.Owner ?? host.GetParent();
        _shadowSun = root == null ? null : FindShadowedSun(host, root);
        return _shadowSun;
    }

    private static DirectionalLight3D? FindShadowedSun(Node3D skip, Node node)
    {
        if (ReferenceEquals(node, skip)) return null;
        if (node is DirectionalLight3D { ShadowEnabled: true } light && light.IsVisibleInTree()) return light;
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
            if (FindShadowedSun(skip, node.GetChild(i)) is { } found) return found;
        return null;
    }

    public void UpdateShadowRange(
        Node3D host,
        HlodRenderer hlod,
        bool castShadows,
        double shadowDistance,
        double clock,
        TerrainLodRenderer? terrainLod,
        ParentFrame terrainFrame,
        Vector3 position,
        double tanX,
        double tanY)
    {
        if (!castShadows) return;
        var sun = FindSun(host, clock);
        double distance = shadowDistance > 0 ? shadowDistance : sun?.DirectionalShadowMaxDistance ?? 0;
        if (distance <= 0 || tanX <= 0)
        {
            hlod.SetShadowRange(-1, 0, 0);
            return;
        }
        double elevation = Math.PI / 2;
        if (sun != null)
        {
            var travel = -sun.GlobalTransform.Basis.Z.Normalized();
            elevation = Math.Asin(Math.Clamp(-travel.Y, -1f, 1f));
        }
        double reach = HlodTiles.ShadowReach(distance, tanX, tanY);
        hlod.SetShadowRange(reach, HlodTiles.ShadowSlope(elevation), ShadowFloorFor(hlod, terrainLod, terrainFrame, position, reach));
    }

    private double ShadowFloorFor(HlodRenderer hlod, TerrainLodRenderer? terrainLod, ParentFrame terrainFrame, Vector3 position, double reach)
    {
        double moved = new Vector2(position.X - _floorAt.X, position.Z - _floorAt.Z).Length();
        if (!ReferenceEquals(_floorTerrain, terrainLod) || _floorReach < 0 || reach > _floorReach
            || reach < 0.8 * _floorReach || moved > FloorRefreshMetres)
        {
            _floorTerrain = terrainLod;
            _floorAt = position;
            _floorReach = reach * 1.1;
            _terrainMin = double.NaN;
            if (terrainLod?.Tree is { } tree)
            {
                double s = Services.WorldScale.Fo4ToGodot;
                double radius = (_floorReach + FloorRefreshMetres) / s;
                double min = HlodTiles.TerrainFloor(tree.Roots, _floorBounds ??= id =>
                    _floorTerrain?.Tree is { } t && t.Records.ContainsKey(id) ? t.NodeBounds(id) : null,
                    position.X / s + terrainFrame.East, -position.Z / s + terrainFrame.North, radius,
                    Math.Max(HlodConstants.CellSizeFo4, radius / 2), _floorStack);
                _terrainMin = double.IsFinite(min) ? (min - terrainFrame.Up) * s : double.NaN;
            }
        }
        return HlodTiles.ShadowFloor(position.Y, reach, _terrainMin, hlod.LowestTileBottom(position, reach));
    }
}

internal sealed class HlodStaleCellChecker
{
    private WorldspaceManifest? _manifest;
    private readonly HashSet<string> _stores = new();
    private string? _verdictPlugins;

    public Services.RuntimeDataVerdict? StaleVerdict { get; private set; }

    public void CheckStale(WorldspaceManifest? manifest, HlodRenderer? hlod, bool fromParent)
    {
        if (manifest == null) { StaleVerdict = null; return; }
        if (!ReferenceEquals(_manifest, manifest))
        {
            _manifest = manifest;
            _stores.Clear();
            StaleVerdict = null;
        }
        string? store = hlod == null || fromParent ? null : hlod.Index.SourceHash;
        var plugins = Services.GameLoader.ActivePluginsHash();
        var checkStore = _stores.Add(store ?? "");
        if (StaleVerdict is null || _verdictPlugins != plugins) DecideData(manifest, plugins, warn: _stores.Add("plugins|" + plugins));
        if (!checkStore) return;
        var scenes = new List<CellStamp>();
        foreach (var c in manifest.Cells)
            if (c.Scene != null) scenes.Add(new CellStamp(c.Scene, c.CompilerVersion, c.HlodSourceHash));
        foreach (var p in manifest.PersistentBuckets) scenes.Add(new CellStamp(p.Scene!, p.CompilerVersion, p.HlodSourceHash));
        if (!string.IsNullOrEmpty(manifest.FullLod)) scenes.Add(HlodStaleness.FullLodStamp(manifest.FullLod, manifest.FullLodCompilerVersion));
        int version = Services.CellTscnWriter.CompilerVersion;
        if (HlodStaleness.Warning(HlodStaleness.StaleCells(scenes, version, store), scenes.Count, version, store) is { } warning)
            GD.PushWarning($"WorldspaceStreamer: {warning}");
    }

    private void DecideData(WorldspaceManifest manifest, string? plugins, bool warn)
    {
        var recorded = manifest.Cells.Where(c => c.Scene != null).Select(c => c.PluginsFingerprint)
            .Concat(manifest.PersistentBuckets.Select(p => p.PluginsFingerprint));
        var verdict = Services.RuntimeDataPolicy.Decide(recorded, plugins, allowLimited: false);
        StaleVerdict = verdict;
        _verdictPlugins = plugins;
        if (warn && verdict.Kind is Services.RuntimeDataKind.Limited or Services.RuntimeDataKind.Refuse)
            GD.PushWarning($"WorldspaceStreamer: {verdict.Message}");
    }
}
