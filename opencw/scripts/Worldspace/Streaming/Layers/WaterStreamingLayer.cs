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

    public WaterWorldBridge Optics => _optics;
    public Node3D? OpticsWorld => _optics.World;
    public bool HasWaterNode => _water != null;
    public bool Loading => _water?.Loading ?? false;
    public int Chunks => _water?.Chunks ?? 0;
    public long WaterLayerTriangles => _water?.Triangles ?? 0;
    public int Placed => _water?.PlacedCount ?? 0;

    public void SetOpticsQuality(string quality) => _optics.SetQuality(quality);
    public void SetWaterVisible(bool visible) => _water?.SetVisible(visible);
    public void SetDebugView(int value) { if (_water != null) _water.DebugView = value; }
    public void SetShoreFade(double value) { if (_water != null) _water.ShoreFade = value; }
    public void SetDepthWrite(bool value) { if (_water != null) _water.DepthWrite = value; }

    public bool SetEnabledOverride(string formKey, bool enabled)
    {
        _enabledOverrides[formKey] = enabled;
        return _water?.SetEnabled(formKey, enabled) ?? false;
    }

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
        foreach (var child in host.GetChildren()) HideBaseGameWater(child, formKeyMeta);
    }

    private void HideBaseGameWater(Node node, StringName formKeyMeta)
    {
        if (_water == null) return;
        PruneHiddenBaseWater();
        HideBaseWaterUnder(node, _hiddenRefs, formKeyMeta, HideBaseWater);
    }

    public static void HideBaseWaterUnder(Node node, HashSet<string> hiddenRefs, StringName formKeyMeta, Action<Node3D> hideItem)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is not Node3D item) continue;
            var scene = item.SceneFilePath;
            if (hiddenRefs.Count > 0 && item.HasMeta(formKeyMeta) && hiddenRefs.Contains(item.GetMeta(formKeyMeta).AsString()))
                hideItem(item);
            else if (scene.Length == 0)
                HideBaseWaterUnder(item, hiddenRefs, formKeyMeta, hideItem);
            else if (BaseGameWater.IsModel(scene.Replace("res://Converted/meshes/", "")))
                hideItem(item);
        }
    }

    public void CheckStore(WaterRenderer? water, bool algorithm)
    {
        if (water == null) return;
        var env = GameLoader.ActiveRecords?.Environment;
        _storeChecked = env != null;
        foreach (var warning in water.StoreWarnings(WaterStoreStamp.SourceHash(env), algorithm, algorithm ? WaterStoreStamp.MeshHash : null))
            GD.PushWarning($"WorldspaceStreamer: {warning}");
    }

    public void Dispose()
    {
        _optics.Dispose();
        if (_effects != null && GodotObject.IsInstanceValid(_effects)) _effects.QueueFree();
        _effects = null;
        _storeChecked = false;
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
    }
}
