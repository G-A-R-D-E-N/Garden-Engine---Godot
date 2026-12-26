using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;
using ResidentGovernor = OpenCommonwealth.Services.Hlod.HlodGovernor;
using Slot = OpenCommonwealth.Services.Worldspace.CellResidency.Slot;

namespace OpenCommonwealth;

internal sealed class HlodValidationAndGovernor
{
    private static readonly StringName RenderingDeviceClass = "RenderingDevice";
    private static readonly StringName DeviceUsageName = "MEMORY_DEVICE_USAGE";
    private static readonly StringName DeviceBudgetName = "MEMORY_DEVICE_BUDGET";

    private readonly ResidentGovernor _governor = new();
    private (WorldspaceManifest? Child, WorldspaceManifest? Parent) _parentManifest;
    private (WorldspaceManifest? Manifest, int Radius) _clutterCapChecked;
    private bool _conformSent;
    private TerrainLodRenderer? _conformedTo;
    private bool _storeChecked;
    private long? _cardBytes;

    public HlodHandoverList? LoadedHandover { get; private set; }
    public string? LoadedHandoverError { get; private set; }
    public bool IsStoreChecked => _storeChecked;
    public double GovernorScale => _governor.Scale;
    public bool GovernorHolding => _governor.Holding;
    public int GovernorSteps => _governor.Steps;

    public void ResetGovernor() => _governor.Reset();

    public void ResetConform()
    {
        _conformSent = false;
        _conformedTo = null;
    }

    public void ResetOnDispose()
    {
        _conformedTo = null;
        _storeChecked = false;
        LoadedHandover = null;
        LoadedHandoverError = null;
    }

    public void Activate(HlodRenderer hlod, HlodQualityLevel quality, double pixelError, double lookAheadSeconds, int revealPairsPerFrame)
    {
        _governor.Reset();
        _governor.BaseSteps = HlodQualityPresets.BaseSteps(RenderingServer.GetCurrentRenderingMethod());
        var preset = HlodQualityPresets.Preset(quality);
        hlod.MaxInflight = preset.MaxInflight;
        hlod.ResidentBudgetBytes = HlodQualityPresets.ResolveResidentBudgetBytes(preset);
        hlod.LookAheadSeconds = lookAheadSeconds;
        hlod.RevealPairsPerFrame = revealPairsPerFrame;
        ApplyPixelError(hlod, pixelError);
    }

    public void ApplyPixelError(HlodRenderer? hlod, double pixelError)
    {
        if (hlod == null) return;
        hlod.PixelError = pixelError * _governor.Scale;
        hlod.Hold = _governor.Holding;
    }

    public bool UsesParentHlod(WorldspaceManifest? manifest) =>
        manifest is { UsesParentLod: true } && ParentManifestOf(manifest)?.HlodResPath != null;

    public ParentFrame ParentFrameOf(WorldspaceManifest? manifest) =>
        UsesParentHlod(manifest) && manifest!.DrawsParentLodOnly ? manifest.Frame : default;

    public WorldspaceManifest? ParentManifestOf(WorldspaceManifest? manifest)
    {
        if (manifest?.ParentManifestResPath is not { } path) return null;
        if (ReferenceEquals(_parentManifest.Child, manifest)) return _parentManifest.Parent;
        var parent = WorldspaceManifest.Load(path, out var error);
        if (parent == null && (manifest.UsesParentLod || manifest.UsesParentLand || manifest.UsesParentWater))
            GD.PushWarning($"WorldspaceStreamer: this worldspace draws its parent's LOD, land or water, but {error}; compile the parent worldspace.");
        _parentManifest = (manifest, parent);
        return parent;
    }

    public int CountUnknownSlots(WorldspaceManifest? manifest) =>
        LoadedHandover == null || manifest == null ? 0 : LoadedHandover.Slots.Count(slot => !InManifest(manifest, slot));

    private static bool InManifest(WorldspaceManifest manifest, HlodOwner slot) => slot.Persistent
        ? manifest.PersistentBuckets.Any(b => !string.IsNullOrEmpty(b.SceneResPath) && b.BucketCoord.X == slot.X && b.BucketCoord.Y == slot.Y)
        : manifest.Cells.Any(c => !string.IsNullOrEmpty(c.SceneResPath) && c.GridCoord.X == slot.X && c.GridCoord.Y == slot.Y);

    public string? ResolveIndexPath(WorldspaceManifest? manifest) =>
        UsesParentHlod(manifest) ? ParentManifestOf(manifest)!.HlodResPath : manifest?.HlodResPath;

    public HlodHandoverList? ReadHandover(WorldspaceManifest? manifest, string manifestPath, string? parentHandoverList, bool ignoreHandoverList)
    {
        if (!UsesParentHlod(manifest) || ignoreHandoverList) return null;
        string path = parentHandoverList ?? manifestPath.GetBaseDir().PathJoin(HlodHandoverList.FileName);
        if (parentHandoverList == null && !Godot.FileAccess.FileExists(path)) return null;
        LoadedHandover = HlodHandoverList.TryRead(path, manifest!.EditorId, out string? error, Godot.FileAccess.GetFileAsString);
        LoadedHandoverError = error;
        if (error != null) GD.PrintErr($"WorldspaceStreamer: the handover list {error}");
        return LoadedHandover;
    }

    public List<HlodOwner>? SplitOwners(WorldspaceManifest? manifest, int bucketSize)
    {
        if (manifest == null) return null;
        var owners = new HashSet<HlodOwner>();
        var frame = ParentFrameOf(manifest);
        foreach (var c in manifest.Cells)
            if (!string.IsNullOrEmpty(c.SceneResPath))
                owners.Add(HlodHandoverList.SlotOwner(LoadedHandover, frame, c.GridCoord.X, c.GridCoord.Y, false, WorldGrid.CellSizeFo4));
        foreach (var p in manifest.PersistentBuckets)
            if (!string.IsNullOrEmpty(p.SceneResPath))
                owners.Add(HlodHandoverList.SlotOwner(LoadedHandover, frame, p.BucketCoord.X, p.BucketCoord.Y, true, WorldGrid.CellSizeFo4 * bucketSize));
        return HlodOwnerSplit.Enabled(LoadedHandover != null, owners.Count) ? new List<HlodOwner>(owners) : null;
    }

    public HlodOwner HandoverOwnerOf(WorldspaceManifest? manifest, int bucketSize, Slot slot) =>
        HlodHandoverList.SlotOwner(LoadedHandover, ParentFrameOf(manifest), slot.Key.X, slot.Key.Y, slot.IsPersistent,
            WorldGrid.CellSizeFo4 * (slot.IsPersistent ? bucketSize : 1));

    public void CheckStandIns(HlodRenderer? hlod, WorldspaceManifest? manifest)
    {
        if (hlod == null || manifest == null || UsesParentHlod(manifest)) return;
        var store = hlod.Index.StandIns.Stamp;
        var cells = new Dictionary<HlodOwner, StandInStamp?>();
        foreach (var c in manifest.Cells)
            if (c.SceneResPath != null) cells[HlodOwner.Cell(c.GridCoord.X, c.GridCoord.Y)] = WorldspaceManifest.Stamp(c.StandIns);
        foreach (var p in manifest.PersistentBuckets)
            cells[HlodOwner.Bucket(p.BucketCoord.X, p.BucketCoord.Y)] = WorldspaceManifest.Stamp(p.StandIns);
        var warning = StandInRule.MismatchSummary(store, cells.Values);
        int hidden = store.Enabled && hlod.Index.StandIns.Objects > 0
            ? hlod.HideStandIns((owner, radius) => !cells.TryGetValue(owner, out var stamp) || StandInRule.HandedOver(stamp, store, radius))
            : 0;
        if (warning == null && hidden == 0) return;
        GD.PushWarning($"WorldspaceStreamer: {warning ?? "stand-in stamps differ"}." +
                       (hidden > 0 ? $" {hidden} stand-in objects stay hidden because their cells fade them; the rest hand over at the ring." : ""));
    }

    public void CheckStore(HlodRenderer? hlod, WorldspaceManifest? manifest, bool algorithm)
    {
        if (hlod == null) return;
        var env = GameLoader.ActiveRecords?.Environment;
        _storeChecked = env != null;
        var inputs = HlodSourceValidation.Inputs(ProjectSettings.GlobalizePath(ResolveIndexPath(manifest)!.GetBaseDir()),
            hlod.Index.MeshesDir, hlod.Index.SourceOptions);
        foreach (var warning in hlod.StoreWarnings(HlodSourceValidation.CurrentSourceHash(env, inputs), algorithm))
            GD.PushWarning($"WorldspaceStreamer: {warning}");
    }

    public void CheckClutterCap(WorldspaceManifest? manifest, int radius)
    {
        if (manifest == null || radius == 0 || (ReferenceEquals(_clutterCapChecked.Manifest, manifest) && _clutterCapChecked.Radius == radius)) return;
        _clutterCapChecked = (manifest, radius);
        if (manifest.ClutterCapMetres is not { } cap) return;
        double cell = WorldGrid.CellSizeGodot;
        if (ClutterFade.CapIsSafe(radius, cell, cap)) return;
        var message = $"WorldspaceStreamer: FullRadius {radius} loads cells {ClutterFade.SafeEndMetres(radius, cell):F0} m from the camera, " +
                      $"but the compiled clutter fades end at up to {cap:F0} m, so clutter pops where cells load. " +
                      $"Use FullRadius {ClutterFade.MinSafeFullRadius(cap, cell)} or more, or lower ClutterFade.MaxEndMetres and recompile the cells.";
        if (radius >= 2) GD.Print(message);
        else GD.PushWarning(message);
    }

    public void SendTerrainConform(HlodRenderer? hlod, TerrainLodRenderer? terrainLod)
    {
        if (hlod == null || (_conformSent && ReferenceEquals(_conformedTo, terrainLod))) return;
        _conformSent = true;
        _conformedTo = terrainLod;
        if (terrainLod == null)
        {
            hlod.SetTerrainConform(false, 0, 0, 0);
            return;
        }
        var terrain = terrainLod.LodSettings;
        hlod.SetTerrainConform(true, terrain.LeafRangeFo4, terrain.MorphStartRatio, terrain.MinLevel);
    }

    public void TickGovernor(HlodRenderer? hlod, bool governorEnabled, HlodQualityLevel quality, double pixelError, double delta)
    {
        if (!governorEnabled || hlod == null || !_governor.Due(delta)) return;
        var preset = HlodQualityPresets.Preset(quality);
        long vram = (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.VideoMemUsed);
        _cardBytes ??= VideoCardMemory.DedicatedBytes(RenderingServer.GetVideoAdapterName());
        var rd = RenderingServer.GetRenderingDevice();
        var memory = HlodQualityPresets.Memory(preset, _cardBytes.Value, vram,
            DeviceMemory(rd, DeviceUsageName), DeviceMemory(rd, DeviceBudgetName));
        _governor.HoldAllowed = memory.FromOs;
        bool wasHolding = _governor.Holding;
        if (!_governor.Check(memory.Used, memory.Budget, hlod.ResidentTriangles, preset.TriangleBudget)) return;
        ApplyPixelError(hlod, pixelError);
        long textures = (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TextureMemUsed);
        long buffers = (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.BufferMemUsed);
        string hold = _governor.Holding ? ", holding" : wasHolding ? ", released" : "";
        GD.Print($"HLOD: governor at {_governor.Steps} of {ResidentGovernor.MaxSteps} steps{hold}, tau {pixelError * _governor.Scale:F2} " +
                 $"({memory.Used >> 20} of {memory.Budget >> 20} MB {memory.Source}, Godot {vram >> 20} MB, " +
                 $"{hlod.ResidentTriangles / 1e6:F1} of {preset.TriangleBudget / 1e6:F0} M triangles, {hlod.HeldParts} parts held; " +
                 $"Godot textures {textures >> 20} MB, buffers {buffers >> 20} MB; HLOD textures {hlod.TextureBytes >> 20} MB, " +
                 $"node meshes {hlod.ResidentBytes >> 20} MB, models {hlod.ModelBytes >> 20} MB, cached parts {hlod.CachedBytes >> 20} MB)");
    }

    public static bool EngineDithersInstanceFades()
    {
        var method = RenderingServer.GetCurrentRenderingMethod();
        if (method != "forward_plus" && method != "mobile") return false;
        if (!ProjectSettings.GetSetting(DitheredFade.ProjectSetting, false).AsBool()) return false;
        var settings = Engine.GetSingleton("ProjectSettings");
        if (settings.PropertyGetRevert(DitheredFade.ProjectSetting).VariantType != Variant.Type.Bool) return false;
        return method == "forward_plus" || settings.PropertyGetRevert(DitheredFade.MobileMarkerSetting).VariantType == Variant.Type.Bool;
    }

    private static long DeviceMemory(RenderingDevice? rd, StringName type) =>
        rd != null && ClassDB.ClassHasIntegerConstant(RenderingDeviceClass, type)
            ? (long)rd.GetMemoryUsage((RenderingDevice.MemoryType)ClassDB.ClassGetIntegerConstant(RenderingDeviceClass, type))
            : 0;
}
