using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Water;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class WaterStreamingLayer
{
    private readonly WaterWorldBridge _optics = new();
    private readonly Dictionary<string, bool> _enabledOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Node3D> _hiddenBaseWater = new();
    private HashSet<string> _hiddenRefs = new(StringComparer.Ordinal);
    private WaterRenderer? _water;
    private WaterEffects? _effects;
    private bool _storeChecked;
    private ulong _opticsManifestReadyId;
    private IReadOnlyList<string>? _pendingMeshCheckPaths;
    private string? _pendingMeshCheckExpected;
    private int _pendingMeshCheckIndex;
    private List<(string Path, string FileHash)>? _pendingMeshCheckResults;
    private static readonly Dictionary<string, string> MeshContentHashCache = new(StringComparer.Ordinal);

    private static readonly StringName IsManifestLoadingName = "is_manifest_loading";
    public WaterWorldBridge Optics => _optics;
    public Node3D? OpticsWorld => _optics.World;
    public bool HasWaterNode => _water != null;
    public bool Loading => (_water?.Loading ?? false) || IsOpticsManifestLoading();

    private bool IsOpticsManifestLoading()
    {
        if (_optics.World is not { } w || w.GetInstanceId() == _opticsManifestReadyId || !w.HasMethod(IsManifestLoadingName)) return false;
        using var result = w.Call(IsManifestLoadingName);
        if (result.AsBool()) return true;
        _opticsManifestReadyId = w.GetInstanceId();
        return false;
    }
    public int Chunks => _water?.Chunks ?? 0;
    public long WaterLayerTriangles => _water?.Triangles ?? 0;
    public int Placed => _water?.PlacedCount ?? 0;

    public void SetOpticsQuality(string quality) => _optics.SetQuality(quality);
    public void SetWaterVisible(bool visible) => _water?.SetVisible(visible);
    public void SetDebugView(int value) { if (_water != null) _water.DebugView = value; }
    public void SetShoreFade(double value) { if (_water != null) _water.ShoreFade = value; }
    public void SetDepthWrite(bool value) { if (_water != null) _water.DepthWrite = value; }

    public bool SetEnabledOverride(string formKey, bool? enabled)
    {
        if (enabled is { } on) _enabledOverrides[formKey] = on;
        else _enabledOverrides.Remove(formKey);
        return _water?.SetEnabled(formKey, enabled) ?? false;
    }

    public IEnumerable<string> ChangeableRefs => _water?.ChangeableRefs ?? Array.Empty<string>();

    public void BindHidden() =>
        _optics.World?.Set("placed_hidden", _water is { AnySwitchedOff: true } water
            ? Callable.From<Vector2, GodotObject, bool>(water.IsHidden) : new Callable());

    public double SurfaceHeightFo4(double x, double y) => _water?.SurfaceHeightFo4(x, y) ?? double.NaN;

    public double SurfaceHeightAt(double x, double z)
    {
        double s = WorldScale.Fo4ToGodot;
        return _water != null ? _water.SurfaceHeightFo4(x / s, -z / s) * s : double.NaN;
    }

    public bool HasHiddenRef(string formKey) => _hiddenRefs.Contains(formKey);

    public void PruneHiddenBaseWater()
    {
        if (_water != null) _hiddenBaseWater.RemoveAll(n => !GodotObject.IsInstanceValid(n));
    }

    public void HideBaseWater(Node3D item)
    {
        if (!item.Visible) return;
        item.Visible = false;
        _hiddenBaseWater.Add(item);
    }

    public void RebuildWaterLayer(
        Node3D host,
        bool waterEnabled,
        bool parentWater,
        bool waterOptics,
        string waterOpticsQuality,
        int debugView,
        double shoreFade,
        bool depthWrite,
        WorldspaceManifest? manifest,
        WorldspaceManifest? parentManifest,
        string manifestPath,
        StringName formKeyMeta)
    {
        Dispose();
        _hiddenRefs = new HashSet<string>(StringComparer.Ordinal);
        if (!waterEnabled || manifest == null || !host.IsInsideTree()) return;
        string? store = parentWater ? manifest.WaterFrom(parentManifest) : manifest.WaterResPath;
        if (waterOptics) _optics.Load(host, manifest.WaterManifestFor(store, manifestPath), waterOpticsQuality);
        if (store == null) return;
        if (RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility")
        {
            GD.PushWarning("WorldspaceStreamer: the water needs the Forward+ or Mobile renderer; it is off under Compatibility.");
            return;
        }
        var water = WaterRenderer.TryCreate(store, host.GetWorld3D().Scenario, WorldScale.Fo4ToGodot, depthWrite, out var error);
        if (water == null)
        {
            GD.PrintErr($"WorldspaceStreamer: {error}");
            return;
        }
        water.DebugView = debugView;
        water.ShoreFade = shoreFade;
        water.SetVisible(host.IsVisibleInTree());
        foreach (var (formKey, enabled) in _enabledOverrides) water.SetEnabled(formKey, enabled);
        var effects = WaterEffects.Load(store);
        _effects = WaterEffects.TryCreate(effects, () => _optics.World, SurfaceHeightAt);
        if (_effects != null) host.AddChild(_effects);
        _water = water;
        CheckStore(water, algorithm: true);
        if (effects != null) _hiddenRefs = effects.Hidden;
        for (int i = 0, count = host.GetChildCount(); i < count; i++) HideBaseGameWater(host.GetChild(i), formKeyMeta);
    }

    private void HideBaseGameWater(Node node, StringName formKeyMeta)
    {
        if (_water == null) return;
        PruneHiddenBaseWater();
        HideBaseWaterUnder(node, _hiddenRefs, formKeyMeta, HideBaseWater);
    }

    private static readonly Dictionary<string, bool> BaseWaterModelCache = new(StringComparer.Ordinal);

    private static bool IsBaseWaterScene(string scene)
    {
        if (BaseWaterModelCache.TryGetValue(scene, out bool cached)) return cached;
        const string prefix = "res://Converted/meshes/";
        string rel = scene.StartsWith(prefix, StringComparison.Ordinal) ? scene[prefix.Length..] : scene.Replace(prefix, "");
        bool result = BaseGameWater.IsModel(rel);
        BaseWaterModelCache[scene] = result;
        return result;
    }

    public static void HideBaseWaterUnder(Node node, HashSet<string> hiddenRefs, StringName formKeyMeta, Action<Node3D> hideItem)
    {
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            if (node.GetChild(i) is not Node3D item) continue;
            var scene = item.SceneFilePath;
            if (hiddenRefs.Count > 0 && item.HasMeta(formKeyMeta))
            {
                using var meta = item.GetMeta(formKeyMeta);
                if (hiddenRefs.Contains(meta.AsString())) { hideItem(item); continue; }
            }
            if (scene.Length == 0) HideBaseWaterUnder(item, hiddenRefs, formKeyMeta, hideItem);
            else if (IsBaseWaterScene(scene)) hideItem(item);
        }
    }

    public void CheckStore(WaterRenderer? water, bool algorithm)
    {
        if (water == null) return;
        var env = GameLoader.ActiveRecords?.Environment;
        _storeChecked = env != null;
        foreach (var warning in water.StoreWarnings(WaterStoreStamp.SourceHash(env), algorithm, currentMeshHash: null))
            GD.PushWarning($"WorldspaceStreamer: {warning}");
        if (!algorithm) return;
        var index = water.Index;
        if (index.MeshPaths == null || string.IsNullOrEmpty(index.MeshHash))
        {
            GD.PushWarning("WorldspaceStreamer: the water store was built before mesh checks; rebuild it with --water to check its converted water meshes");
            return;
        }
        _pendingMeshCheckPaths = index.MeshPaths;
        _pendingMeshCheckExpected = index.MeshHash;
        _pendingMeshCheckIndex = 0;
        _pendingMeshCheckResults = new List<(string Path, string FileHash)>(index.MeshPaths.Count);
    }

    private void StepMeshCheck()
    {
        if (_pendingMeshCheckPaths == null || _pendingMeshCheckResults == null) return;
        if (_pendingMeshCheckIndex < _pendingMeshCheckPaths.Count)
        {
            string path = _pendingMeshCheckPaths[_pendingMeshCheckIndex++];
            if (!MeshContentHashCache.TryGetValue(path, out var fileHash))
            {
                fileHash = WaterStoreStamp.MeshContentHash(path);
                MeshContentHashCache[path] = fileHash;
            }
            _pendingMeshCheckResults.Add((path, fileHash));
            return;
        }
        string actual = WaterStore.MeshHash(_pendingMeshCheckResults);
        string? expected = _pendingMeshCheckExpected;
        _pendingMeshCheckPaths = null;
        _pendingMeshCheckExpected = null;
        _pendingMeshCheckResults = null;
        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            GD.PushWarning($"WorldspaceStreamer: the water store was built from other converted water meshes (meshes {expected}, now {actual}); rebuild it with --water");
    }

    public void Dispose()
    {
        _optics.Dispose();
        if (_effects != null && GodotObject.IsInstanceValid(_effects)) _effects.QueueFree();
        _effects = null;
        _storeChecked = false;
        _pendingMeshCheckPaths = null;
        _pendingMeshCheckExpected = null;
        _pendingMeshCheckResults = null;
        _pendingMeshCheckIndex = 0;
        _water?.Dispose();
        _water = null;
        foreach (var item in _hiddenBaseWater) if (GodotObject.IsInstanceValid(item)) item.Visible = true;
        _hiddenBaseWater.Clear();
        _hiddenRefs.Clear();
        WaterRenderer.FreeLateMeshes();
    }

    public void TickWater()
    {
        if (_water == null)
        {
            WaterRenderer.FreeLateMeshes();
            _optics.Poll(null);
            return;
        }
        _water.Poll();
        _optics.Poll(_water);
        if (!_storeChecked && GameLoader.ActiveRecords != null) CheckStore(_water, algorithm: false);
        StepMeshCheck();
    }
}
