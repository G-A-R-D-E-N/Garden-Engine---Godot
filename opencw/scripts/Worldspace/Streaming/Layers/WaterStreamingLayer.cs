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
    private WaterEffects? _effects;
    private bool _storeChecked;

    public WaterWorldBridge Optics => _optics;
    public Node3D? OpticsWorld => _optics.World;

    public void SetOpticsQuality(string quality) => _optics.SetQuality(quality);

    public bool SetEnabledOverride(WaterRenderer? water, string formKey, bool enabled)
    {
        _enabledOverrides[formKey] = enabled;
        return water?.SetEnabled(formKey, enabled) ?? false;
    }

    public WaterRenderer? Rebuild(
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
        Func<double, double, double> surfaceHeightAt,
        out WaterEffectsData? effects)
    {
        effects = null;
        if (!waterEnabled || manifest == null || !host.IsInsideTree()) return null;
        string? store = parentWater ? manifest.WaterFrom(parentManifest) : manifest.WaterResPath;
        if (waterOptics) _optics.Load(host, manifest.WaterManifestFor(store, manifestPath), waterOpticsQuality);
        if (store == null) return null;
        if (RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility")
        {
            GD.PushWarning("WorldspaceStreamer: the water needs the Forward+ or Mobile renderer; it is off under Compatibility.");
            return null;
        }
        var water = WaterRenderer.TryCreate(store, host.GetWorld3D().Scenario, WorldScale.Fo4ToGodot, depthWrite, out var error);
        if (water == null)
        {
            GD.PrintErr($"WorldspaceStreamer: {error}");
            return null;
        }
        water.DebugView = debugView;
        water.ShoreFade = shoreFade;
        water.SetVisible(host.IsVisibleInTree());
        foreach (var (formKey, enabled) in _enabledOverrides) water.SetEnabled(formKey, enabled);
        effects = WaterEffects.Load(store);
        _effects = WaterEffects.TryCreate(effects, () => _optics.World, surfaceHeightAt);
        if (_effects != null) host.AddChild(_effects);
        CheckStore(water, algorithm: true);
        return water;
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

    public void DisposeResources()
    {
        _optics.Dispose();
        if (_effects != null && GodotObject.IsInstanceValid(_effects)) _effects.QueueFree();
        _effects = null;
        _storeChecked = false;
    }

    public void Update(WaterRenderer? water)
    {
        if (water == null)
        {
            WaterRenderer.FreeLateMeshes();
            _optics.Poll(null);
            return;
        }
        water.Poll();
        _optics.Poll(water);
        if (!_storeChecked && GameLoader.ActiveRecords != null) CheckStore(water, algorithm: false);
    }
}
