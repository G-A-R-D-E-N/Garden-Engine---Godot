using Godot;
using Slot = OpenCommonwealth.Services.Worldspace.CellResidency.Slot;
using SlotState = OpenCommonwealth.Services.Worldspace.CellResidency.SlotState;
using Aabb = Godot.Aabb;
using System;
using System.Collections.Generic;
using OpenCommonwealth.Flora;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Water;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

[Tool]
public partial class WorldspaceStreamer : Node3D, ISerializationListener, IStreamedWorldspace
{
    private string _manifestPath = AssetCachePaths.Resolve("worldspaces/Commonwealth/worldspace.json");
    [Export(PropertyHint.File, "*.json")]
    public string ManifestPath
    {
        get => _manifestPath;
        set { _manifestPath = value; if (_ready) ReloadManifest(); }
    }

    [Export] public NodePath TargetPath { get; set; } = new NodePath();

    [Export] public bool StreamInEditor { get; set; } = true;

    private int _fullRadius = 2;
    [Export]
    public int FullRadius
    {
        get => _fullRadius;
        set { _fullRadius = Mathf.Max(0, value); _needsRecompute = true; }
    }

    [Export] public bool GridsFromSettings { get; set; }
    private bool _gridsRead;

    private int _evictHysteresis = 1;
    [Export(PropertyHint.Range, "0,4,1,or_greater")]
    public int EvictHysteresis
    {
        get => _evictHysteresis;
        set => _evictHysteresis = Mathf.Max(0, value);
    }

    private bool _startCellOnly;
    public bool StartCellOnly
    {
        get => _startCellOnly;
        set { if (_startCellOnly == value) return; _startCellOnly = value; _needsRecompute = true; _exteriorInit.UnlockIfReady(!value && !_loadingMode, _manifest != null); }
    }
    public bool DeferExteriorLayers { get; set; }

    public bool IgnoreClutterFade { get; set; }

    private int _cellsPerFrame = 1;
    [Export(PropertyHint.Range, "1,32,1,or_greater")]
    public int CellsPerFrame
    {
        get => _cellsPerFrame;
        set => _cellsPerFrame = Mathf.Max(1, value);
    }

    private double _integrateBudgetMs = 6;
    [Export(PropertyHint.Range, "1,100,0.5,or_greater")]
    public double IntegrateBudgetMs
    {
        get => _integrateBudgetMs;
        set => _integrateBudgetMs = Mathf.Max(1.0, value);
    }

    private int _maxInflight = 4;
    [Export(PropertyHint.Range, "1,16,1,or_greater")]
    public int MaxInflight
    {
        get => _maxInflight;
        set => _maxInflight = Mathf.Max(1, value);
    }

    private int _evictionsPerFrame = 2;
    [Export(PropertyHint.Range, "1,32,1,or_greater")]
    public int EvictionsPerFrame
    {
        get => _evictionsPerFrame;
        set => _evictionsPerFrame = Mathf.Max(1, value);
    }

    private bool _loadingMode;
    [Export]
    public bool LoadingMode
    {
        get => _loadingMode;
        set
        {
            if (_loadingMode == value) return;
            _loadingMode = value;
            var any = AnyLoading;
            EngineLiveState.SetWorldStreaming(any);
            _exteriorInit.UnlockIfReady(!value && !_startCellOnly, _manifest != null);
        }
    }

    public bool HoldIntegration { get; set; }

    public static bool AnyLoading
    {
        get
        {
            foreach (var streamer in _inTree)
                if (IsInstanceValid(streamer) && streamer._loadingMode)
                    return true;
            return false;
        }
    }

    public static Vector3? VehicleLookaheadAnchor { get; set; }
    public static bool HighSpeedVehicleActive { get; set; }

    public static bool IsWorldPointResident(Vector3 worldPos)
    {
        if (_inTree.Count == 0) return true;
        var grid = WorldGrid.ToGrid(worldPos);
        bool anyChecked = false;
        foreach (var streamer in _inTree)
        {
            if (!IsInstanceValid(streamer) || streamer._manifest == null) continue;
            if (!streamer._manifest.CellsByGrid.ContainsKey(grid)) continue;
            anyChecked = true;
            if (streamer._cellSlots.TryGetValue(grid, out var slot) && slot.State == SlotState.Resident)
                return true;
        }
        return !anyChecked;
    }

    [Export] public bool SynchronousFallback { get; set; } = false;

    [Export] public int EditorViewportIndex { get; set; } = 0;

    private bool _terrainLodEnabled = true;
    [Export]
    public bool TerrainLod
    {
        get => _terrainLodEnabled;
        set { _terrainLodEnabled = value; if (_ready) RebuildTerrainLod(); }
    }

    private bool _parentTerrain = true;
    [Export]
    public bool ParentTerrain
    {
        get => _parentTerrain;
        set { _parentTerrain = value; if (_ready) RebuildTerrainLod(); }
    }

    private bool _parentGroundAoInOwnCells;
    [Export]
    public bool ParentGroundAoInOwnCells
    {
        get => _parentGroundAoInOwnCells;
        set { _parentGroundAoInOwnCells = value; if (_ready) RebuildTerrainLod(); }
    }

    private bool _childGroundAo = true;
    [Export]
    public bool ChildGroundAo
    {
        get => _childGroundAo;
        set { _childGroundAo = value; if (_ready) RebuildTerrainLod(); }
    }

    public int OwnGroundAoPageCount => _terrainLod?.OwnGroundAoPageCount ?? 0;

    public int OwnGroundAoPagesDrawn => _terrainLod?.OwnGroundAoPagesDrawn ?? 0;

    public double OwnGroundAoLoadMs => _terrainLod?.OwnGroundAoLoadMs ?? 0;

    public int GroundAoOpenCellCount => _terrainLod?.GroundAoOpenCellCount ?? 0;

    public long GroundAoOpenedSamples => _terrainLod?.GroundAoOpenedSamples ?? 0;

    private int _terrainLodDebugView;
    [Export(PropertyHint.Enum, "Off,Levels,Morph,LOD textures")]
    public int TerrainLodDebugView
    {
        get => _terrainLodDebugView;
        set { _terrainLodDebugView = value; if (_terrainLod != null) _terrainLod.DebugView = value; }
    }

    private bool _terrainLodCastShadows;
    [Export]
    public bool TerrainLodCastShadows
    {
        get => _terrainLodCastShadows;
        set { _terrainLodCastShadows = value; if (_terrainLod != null) _terrainLod.CastShadows = value; }
    }

    private bool _terrainRayGround = true;
    [Export]
    public bool TerrainRayGround
    {
        get => _terrainRayGround;
        set { _terrainRayGround = value; if (_terrainLod != null) _terrainLod.RayGroundEnabled = value; }
    }

    private int _terrainDetailRadius = 2;
    [Export(PropertyHint.Range, "0,4")]
    public int TerrainDetailRadius
    {
        get => _terrainDetailRadius;
        set { _terrainDetailRadius = value; if (_ready) RebuildTerrainLod(); }
    }

    [Export] public bool TerrainDetailCollision { get; set; } = true;

    [Export]
    public bool ClearStreamedCells
    {
        get => false;
        set { if (value && _ready) Callable.From(() => { if (!_serializing) ClearAll(); }).CallDeferred(); }
    }

    [Export]
    public bool FlushAndReload
    {
        get => false;
        set { if (value && _ready) Callable.From(() => { if (!_serializing) DoFlushReload(); }).CallDeferred(); }
    }

    private WorldspaceManifest? _manifest;
    private readonly TerrainStreamingLayer _terrain = new();
    private TerrainLodRenderer? _terrainLod => _terrain.Renderer;
    private ParentFrame _terrainFrame => _terrain.TerrainParentFrame;
    private Lighting.FarShadowRenderer? _farShadows => _terrain.TerrainFarShadows;
    private bool _ready;
    private int _epoch;
    private readonly ExteriorLayerInitScheduler _exteriorInit = new();

    private bool _hasLastCell;
    private Vector2I _lastCell;
    private readonly StreamerView _view = new();
    private CellResidency.MapLead<GeometryInstance3D> _map => _view.ResidencyLead;
    private bool _needsRecompute;
    private bool _serializing;
    private const ulong PumpStallFrames = 4;
    private ulong _pumpFrame;
    private bool _flushReplaceOnce;
    private readonly List<string> _abandoned = new();
    private static readonly List<string> _orphanLoads = OrphanCellLoads.PendingPaths;
    private static readonly List<WorldspaceStreamer> _inTree = new();
    private static readonly Dictionary<Resource, int> SceneHolders = OrphanCellLoads.SceneHolders;

    private readonly CellResidency _cells = new();
    private readonly ResidentCells _residents;
    private Dictionary<Vector2I, Slot> _cellSlots => _cells.Cells;
    private Dictionary<Vector2I, Slot> _persSlots => _cells.Persistent;
    private PriorityQueue<Slot, int> _loadQueue => _cells.LoadQueue;
    private Queue<Slot> _readyQueue => _cells.ReadyQueue;
    private List<Slot> _inflight => _cells.Inflight;
    private Queue<Slot> _evictQueue => _cells.EvictQueue;

    private double _lastIntegrateMs;
    private readonly StreamingBudgetCoordinator _budget = new();

    private int StreamRadius => StartCellOnly ? 0 : Lighting.LightingQuality.Settings.Tier == Services.Lighting.LightingTier.Baseline ? 1 : Mathf.Max(1, FullRadius);

    public WorldspaceStreamer() => _residents = new ResidentCells(_cells);

    public int ResidentCount => _residents.ResidentTotal;

    private readonly HashSet<string> _failedCellLoads = new(StringComparer.Ordinal);
    private const ulong CellRetryDelayMs = 2000;
    private readonly Dictionary<(bool Persistent, Vector2I Key), (string Path, ulong Due, bool Retried)> _failedRetries = new();
    public IReadOnlyCollection<string> FailedCellLoads => _failedCellLoads;
    public int InflightCount => _inflight.Count;
    public int QueuedCount => _loadQueue.Count;
    public int ReadyCount => _readyQueue.Count;
    public double LastIntegrateMs => _lastIntegrateMs;
    public int TerrainLodVisibleTiles => _terrainLod?.VisibleTiles ?? 0;
    public int TerrainLodResidentPages => _terrainLod?.ResidentPages ?? 0;
    public int TerrainLodMissingPages => _terrainLod?.MissingPages ?? 0;
    public double TerrainLodUpdateMs => _terrainLod?.LastUpdateMs ?? 0;
    public int TerrainLodUploadsLastFrame => _terrainLod?.UploadsLastFrame ?? 0;
    public int TerrainLodDetailCells => _terrainLod?.DetailCellCount ?? 0;
    public int TerrainLodDetailJobs => _terrainLod?.DetailJobs ?? 0;
    public bool TerrainLodTexturesBusy => _terrainLod?.LodTexturesBusy ?? false;
    public double TerrainLodDetailPageMs => _terrainLod?.DetailPageMs ?? 0;
    public bool DetailCollisionActive => _terrain.DetailCollision?.DetailPatchActive ?? false;
    public int DetailCollisionRebuilds => _terrain.DetailCollision?.Rebuilds ?? 0;
    public double DetailCollisionBuildMs => _terrain.DetailCollision?.LastBuildMs ?? 0;

    public double TerrainSurfaceHeightAt(double x, double z)
    {
        double s = Services.WorldScale.Fo4ToGodot;
        return _terrainLod != null ? _terrainLod.SurfaceHeightFo4(x / s, -z / s) * s : double.NaN;
    }

    public double TerrainCollisionHeightAt(double x, double z)
    {
        double s = Services.WorldScale.Fo4ToGodot;
        return _terrainLod != null ? _terrainLod.CollisionHeightFo4(x / s, -z / s) * s : double.NaN;
    }

    public double TerrainLodHeightAt(double x, double z) => _terrainLod?.HeightAt(x, z) ?? double.NaN;

    public CdlodSettings? TerrainLodSettings => _terrainLod?.LodSettings;

    public bool TryGetTerrainDrawnLevel(Vec3d pointFo4, out int level, out double morph)
    {
        (level, morph) = (0, 0);
        return _terrainLod?.TryGetDrawnLevel(pointFo4, out level, out morph) ?? false;
    }

    public bool TerrainLodCoversCell(int gridX, int gridY)
    {
        var (x, y) = _terrainFrame.ParentCell(gridX, gridY, WorldGrid.CellSizeFo4);
        return _terrainLod?.SelectionCovers(x, y) ?? false;
    }

    public long TerrainLodFixedVramBytes => _terrainLod?.FixedVramBytes ?? 0;

    internal (int Held, bool Consistent) TerrainLodDetailTextures => _terrainLod?.DetailTextures() ?? (0, true);

    internal TerrainLodRenderer? TerrainLodForProbes => _terrainLod;

    public bool IsCellResident(int gridX, int gridY) => _residents.IsResident(new Vector2I(gridX, gridY));

    public Node3D? ResidentCellRoot(Vector2I grid) => _residents.RootAt(grid);

    public Node3D? ResidentCellRoot(int gridX, int gridY) => _residents.RootAt(new Vector2I(gridX, gridY));

    public Node? AttachCellAudio(
        Node host,
        Vector2I grid,
        Node3D? player,
        Func<Node, Node3D, Node3D?, string?, Node?> attachAudio) =>
        _residents.AttachAudio(host, grid, player, _manifest?.FormKey, IsStreamingSettled, attachAudio);

    public bool CellDrawsOwnTerrain(int gridX, int gridY) => _residents.DrawsOwnTerrain(new Vector2I(gridX, gridY));

    private readonly VramResidencyBridge _vram = new();

    public Services.Compression.VramResidencyDecision LastVramDecision => _vram.LastDecision;

    private static readonly StringName StreamerFormKeyMeta = Services.CellTscnWriter.FormKeyMeta;
    private readonly HlodStreamingLayer _hlodLayer = new() { EnvironmentShadowCaster = ActiveEnvironmentShadowCaster };
    private static (bool Present, DirectionalLight3D? Light) ActiveEnvironmentShadowCaster() =>
        Lighting.EnvironmentController.Active is { } environment
            ? (true, environment.Sun is { ShadowEnabled: true } sun ? sun : environment.Moon is { ShadowEnabled: true } moon ? moon : null)
            : (false, null);
    private readonly HlodFullLodLoader _fullLod = new() { HideEditorMarkers = Lighting.EnvironmentController.HideEditorMarkers };
    private bool _hlodEnabled = true;
    private int _hlodDebugView;
    private double _hlodPixelError = HlodStreamingLayer.DefaultPreset.PixelError;
    private bool _hlodCastShadows = HlodStreamingLayer.DefaultPreset.CastShadows;
    private double _hlodShadowDistance;
    private double _hlodAoDirect;
    private double _hlodAoBounce;
    private bool _hlodHideEndedTiles = true;
    private bool _hlodHideSlotEndedTiles = true;
    private bool _hlodRayExcludeTiles = true;
    private bool _hlodShadowSwitchDither;
    private double _hlodCoplanarTiebreak = 1.0;
    private int _hlodCacheMegabytes = HlodStreamingLayer.DefaultPreset.CacheMegabytes;
    private int _hlodModelMegabytes = HlodStreamingLayer.DefaultPreset.ModelMegabytes;
    private float _hlodFadeSeconds = (float)HlodConstants.DefaultFadeSeconds;
    private HlodFullFadeOption _hlodFullFade = HlodFullFadeOption.Auto;
    private bool _hlodTimeFades = true;
    private bool _hlodBlueNoise;
    private int _hlodTileCells = HlodTiles.ChunkCells;
    private double _hlodStandInMinMetres = HlodStreamingLayer.DefaultPreset.StandInMinMetres;
    private int _hlodTileMinLevel = new HlodTileSettings().MinLevel;
    private HlodQualityLevel _hlodQuality = HlodStreamingLayer.DefaultQuality;
    private bool _hlodGovernorEnabled = true;
    private double _hlodLookAheadSeconds = HlodCameraMotion.DefaultLeadSeconds;
    private bool _parentFullLod = true;
    private bool _parentFullLodKeepsHidden;

    private void CaptureHlodLayerSettings()
    {
        _hlodEnabled = _hlodLayer.HlodEnabled;
        _hlodDebugView = _hlodLayer.DebugView;
        _hlodPixelError = _hlodLayer.TargetPixelError;
        _hlodCastShadows = _hlodLayer.CastShadows;
        _hlodShadowDistance = _hlodLayer.ShadowDistance;
        _hlodAoDirect = _hlodLayer.AoDirect;
        _hlodAoBounce = _hlodLayer.AoBounce;
        _hlodHideEndedTiles = _hlodLayer.HideEndedTiles;
        _hlodHideSlotEndedTiles = _hlodLayer.HideSlotEndedTiles;
        _hlodRayExcludeTiles = _hlodLayer.RayExcludeTiles;
        _hlodShadowSwitchDither = _hlodLayer.ShadowSwitchDither;
        _hlodCoplanarTiebreak = _hlodLayer.CoplanarTiebreak;
        _hlodCacheMegabytes = _hlodLayer.CacheMegabytes;
        _hlodModelMegabytes = _hlodLayer.ModelMegabytes;
        _hlodFadeSeconds = _hlodLayer.FadeSeconds;
        _hlodFullFade = _hlodLayer.FadeMode;
        _hlodTimeFades = _hlodLayer.TimeFades;
        _hlodBlueNoise = _hlodLayer.BlueNoise;
        _hlodTileCells = _hlodLayer.TileCells;
        _hlodStandInMinMetres = _hlodLayer.StandInMinMetres;
        _hlodTileMinLevel = _hlodLayer.TileMinLevel;
        _hlodQuality = _hlodLayer.QualityLevel;
        _hlodGovernorEnabled = _hlodLayer.GovernorEnabled;
        _hlodLookAheadSeconds = _hlodLayer.LeadSeconds;
        _parentFullLod = _fullLod.ParentFullLod;
        _parentFullLodKeepsHidden = _fullLod.ParentFullLodKeepsHidden;
    }

    private void RestoreHlodLayerSettings()
    {
        _hlodLayer.HlodEnabled = _hlodEnabled;
        _hlodLayer.DebugView = _hlodDebugView;
        _hlodLayer.TargetPixelError = _hlodPixelError;
        _hlodLayer.CastShadows = _hlodCastShadows;
        _hlodLayer.ShadowDistance = _hlodShadowDistance;
        _hlodLayer.AoDirect = _hlodAoDirect;
        _hlodLayer.AoBounce = _hlodAoBounce;
        _hlodLayer.HideEndedTiles = _hlodHideEndedTiles;
        _hlodLayer.HideSlotEndedTiles = _hlodHideSlotEndedTiles;
        _hlodLayer.RayExcludeTiles = _hlodRayExcludeTiles;
        _hlodLayer.ShadowSwitchDither = _hlodShadowSwitchDither;
        _hlodLayer.CoplanarTiebreak = _hlodCoplanarTiebreak;
        _hlodLayer.CacheMegabytes = _hlodCacheMegabytes;
        _hlodLayer.ModelMegabytes = _hlodModelMegabytes;
        _hlodLayer.FadeSeconds = _hlodFadeSeconds;
        _hlodLayer.FadeMode = _hlodFullFade;
        _hlodLayer.TimeFades = _hlodTimeFades;
        _hlodLayer.BlueNoise = _hlodBlueNoise;
        _hlodLayer.TileCells = _hlodTileCells;
        _hlodLayer.StandInMinMetres = _hlodStandInMinMetres;
        _hlodLayer.TileMinLevel = _hlodTileMinLevel;
        _hlodLayer.QualityLevel = _hlodQuality;
        _hlodLayer.GovernorEnabled = _hlodGovernorEnabled;
        _hlodLayer.LeadSeconds = _hlodLookAheadSeconds;
        _fullLod.ParentFullLod = _parentFullLod;
        _fullLod.ParentFullLodKeepsHidden = _parentFullLodKeepsHidden;
    }

    private void RebuildHlodLayer() => _hlodLayer.RebuildHlod(this, _manifest, _manifestPath, ReleaseScene);
    private void LoadFullLodLayer() => _fullLod.BeginFullLod(this, _manifest, _hlodLayer.ParentManifest(_manifest), _orphanLoads, _abandoned, ProcessCellTree, HandOffAbandoned);
    private void OnHlodSlotIntegrated(Slot slot, bool immediate = false) =>
        _hlodLayer.OnSlotIntegrated(_manifest, BucketSize(), LoadingMode, slot, immediate, root => _plantWindMaterials?.EnqueueRoot(root), CheckFoliageHandover);
    private void OnHlodSlotDiscarded(Slot slot) => _hlodLayer.OnSlotDiscarded(_manifest, BucketSize(), slot);
    private void RetireHlodSlot(Slot slot) => _hlodLayer.RetireSlot(root => ScriptRuntimeAccess.Of(this)?.DetachCell(root), _manifest, BucketSize(), slot, _cellSlots, _persSlots, DiscardSlot, ReleaseActors);
    private int _hlodLightingSyncs;

    private void UpdateHlodLayer(Vector3 focus, bool haveFocus, double delta)
    {
        _hlodLayer.UpdateHlod(this, _manifest, StreamRadius, EvictHysteresis, LoadingMode, IntegrateBudgetMs, BucketSize(),
            GetViewCamera(), _terrainLod, _terrainFrame, focus, haveFocus, delta, _cellSlots.Values, _persSlots.Values,
            ApplyHlodTransitionPolicy, OnHlodSlotIntegrated, ReleaseScene, NotifyPropertyListChanged, RebuildHlodLayer);
        if (_hlodLightingSyncs == _hlodLayer.LightingSyncs) return;
        _hlodLightingSyncs = _hlodLayer.LightingSyncs;
        CaptureHlodLayerSettings();
    }

    public override void _Ready()
    {
        _ready = true;
        _hlodLayer.CellPresenceChanged += _terrain.SetFarShadowPresent;
        _hlodLayer.PresenceCleared += _terrain.ClearFarShadowPresence;
        _hlodLayer.ApplyMeshLodThreshold(this);
        ApplyHlodTemporal();
        StreamingSettled += _vram.FlushAfterLoad;
        ReloadManifest();
    }

    public override void _EnterTree()
    {
        Services.Materials.OpenPbr.StreamedTextureLoader.EnsureLoaderRegistered();
        if (!_inTree.Contains(this)) _inTree.Add(this);
        EngineLiveState.SetWorldStreaming(AnyLoading);
        EnteringTree?.Invoke(this);
        if (_ready && _manifest == null && !string.IsNullOrWhiteSpace(_manifestPath)) ReloadManifest();
        else if (_ready)
        {
            RebuildTerrainLod(); _hlodLayer.ResumeHlod(this, _manifest, _manifestPath, ReleaseScene); RebuildWater(); ReattachPapyrusCells(); if (_fullLod.NeedsReload) LoadFullLodLayer();
            if (_manifest != null) _seamlessPrestreamer.ConfigureForWorldspace(this, _manifestPath, _manifest.FormKey ?? "");
        }
    }

    public override void _ExitTree()
    {
        LeaveMap();
        ParkPapyrusCells();
        DisposeTerrainLod();
        _vram.Release();
        _hlodLayer.UnregisterHlodMonitors();
        Lighting.LocalLightLayers.Release(this);
        _hlodLayer.SetHlodVisible(false);
        DisposeWater();
        _seamlessPrestreamer.Clear();
        HandOffInflight();
        NativeCellParityCheck.DrainOnTeardown();
        NativeStaticBuildCheck.DrainOnTeardown(_parityOwner);
        LiveCellBuildPool.DrainOwner(_parityOwner);
        if (IsQueuedForDeletion()) DeferredCellActivationQueue.ClearForHost(this);
        CellSlotLifecycle.DiscardMountedLoadingSlots(_cells, _discardSlotDelegate ??= DiscardSlot);
        _failedRetries.Clear();
        _needsRecompute = true;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            HandOffInflight();
            DeferredCellActivationQueue.ClearForHost(this);
            return;
        }
        if (what == NotificationPaused) NearFieldMdiPool.DispatchForHost(this, GetViewCamera());
        if (what != NotificationVisibilityChanged) return;
        _terrainLod?.SetVisible(IsVisibleInTree());
        _hlodLayer.SetHlodVisible(IsVisibleInTree());
        _waterLayer.SetWaterVisible(IsVisibleInTree());
        _flora.SetFloraVisible(IsVisibleInTree());
    }

    public void OnBeforeSerialize()
    {
        _serializing = true;
        CaptureHlodLayerSettings();
        DisposeTerrainLod();
        _hlodLayer.Dispose(this, ReleaseScene, HlodStreamingLayer.ReloadWaitMs);
        DisposeWater();
        _seamlessPrestreamer.Clear();
        ClearAll();
        _fullLod.AbandonFullLods(_abandoned);
        HandOffAbandoned();
        OrphanCellLoads.DrainForSerialize();
    }

    public void OnAfterDeserialize()
    {
        _serializing = false;
        RestoreHlodLayerSettings();
        if (IsInsideTree() && !_inTree.Contains(this)) _inTree.Add(this);
        EngineLiveState.SetWorldStreaming(AnyLoading);
        if (_ready && IsInsideTree()) Callable.From(() => { if (!_serializing) ReloadManifest(); }).CallDeferred();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inTree.Remove(this);
            EngineLiveState.SetWorldStreaming(AnyLoading);
            _flora.DisposeGrass();
            _terrain.DisposeOnDestroy();
            _hlodLayer.ReleaseHlod(this, 0);
            DisposeWater();
            _seamlessPrestreamer.Clear();
        }
        base.Dispose(disposing);
    }

    private void ReloadManifest()
    {
        ClearManifestState();

        if (string.IsNullOrWhiteSpace(_manifestPath))
        {
            SetProcess(false);
            return;
        }

        string? err = null;
        var m = UI.Bootstrap.SanctuaryStartupPreload.GetManifest(_manifestPath)
            ?? WorldspaceManifest.Load(_manifestPath, out err);
        if (m == null)
        {
            GD.PrintErr($"WorldspaceStreamer: {err}");
            SetProcess(false);
            return;
        }

        _manifest = m; BumpEpoch(); _events.BeginLoad();
        _seamlessPrestreamer.ConfigureForWorldspace(this, _manifestPath, m.FormKey ?? "");
        _exteriorInit.Begin(DeferExteriorLayers && (_startCellOnly || _loadingMode));
        SetProcess(true);
    }

    private bool PumpPendingInitStage() => _exteriorInit.Step(RebuildTerrainLod, RebuildHlodLayer, RebuildWater, LoadFullLodLayer);

    private void RebuildTerrainLodOnSettingChange()
    {
        if (_terrain.ShouldRebuildOnSettingChange(_serializing, _terrainLodEnabled)) RebuildTerrainLod();
    }

    private void RebuildTerrainLod() =>
        _terrain.RebuildTerrain(
            this,
            _terrainLodEnabled,
            _parentTerrain,
            _parentGroundAoInOwnCells,
            _childGroundAo,
            Lighting.LightingQuality.Settings.Tier == Services.Lighting.LightingTier.Baseline ? Math.Min(_terrainDetailRadius, 1) : _terrainDetailRadius,
            _terrainLodDebugView,
            _terrainLodCastShadows,
            _terrainRayGround,
            _manifest,
            _hlodLayer.ParentManifest(_manifest),
            ManifestPath,
            BucketSize(),
            _hlodLayer.PresentSlots(),
            _cellSlots,
            _flora);

    private void DisposeTerrainLod() => _terrain.Dispose(_cellSlots, _flora);

    public override void _Process(double delta)
    {
        if (_manifest == null || PumpPendingInitStage()) return;

        var focus = _seamlessPrestreamer.Host.ExteriorFocus(GetFocusPosition(out bool haveFocus), _view.FocusOverride.HasValue);
        if (!haveFocus && _multiFocusPoints is { Count: > 0 } multiFocus)
        {
            focus = multiFocus[0];
            haveFocus = true;
        }
        _seamlessPrestreamer.Host.Tick(delta, StreamerView.ViewCamera(this, EditorViewportIndex));
        if (_exteriorInit.IsDeferred) { if (haveFocus) StreamCells(focus); NearFieldMdiPool.DispatchForHost(this, GetViewCamera()); UpdateStreamingEvents(); return; }
        RebuildTerrainLodOnSettingChange();
        bool idleSameCell = IsIdleSameCell(focus, haveFocus);
        if (_view.TryDeferBaselineSteadyTick(idleSameCell, delta, out double stepDelta))
        {
            if (Lighting.LightingQuality.Settings.HlodGpuCull) UpdateHlodLayer(focus, haveFocus, delta);
            return;
        }
        if (haveFocus) StreamCells(focus);
        UpdateTerrainLod(focus, haveFocus);
        UpdateGrass(focus, haveFocus);
        UpdatePlantWind(stepDelta, focus);
        UpdateHlodLayer(focus, haveFocus, stepDelta);
        if (_hlodLayer.TakeCameraCut(LoadingMode))
        {
            ResetTemporalHistory();
            _events.BeginLoad();
        }
        UpdateWater();
        _seamlessPrestreamer.Tick(focus, haveFocus);
        _fullLod.PumpFullLods(this, _processCellTreeDelegate ??= ProcessCellTree);
        UpdateDetailCollision();
        UpdateStreamingEvents();
        _vram.Update(stepDelta, TerrainLodVram.ReservedBytes, _hlodLayer.ResidentBytes, _hlodLayer.ModelBytes);
    }

    private bool IsIdleSameCell(Vector3 focus, bool haveFocus) =>
        !LoadingMode && _inflight.Count == 0 && _loadQueue.Count == 0 && _readyQueue.Count == 0
        && DeferredCellActivationQueue.PendingCount == 0
        && !WorldStaticMultiMeshPool.HasDirtyForHost(this)
        && _failedRetries.Count == 0 && HlodLoadingNodes == 0 && !HlodOpening && !_needsRecompute
        && _hasLastCell && haveFocus && CentreFor(focus) == _lastCell
        && (_multiFocusPoints is not { Count: > 0 } || MultiFocusUnchanged(_multiFocusPoints));

    public void StreamForMap(Vector3 focus)
    {
        if (_manifest == null || !_hasLastCell || !GetTree().Paused) return;
        if (!_map.Active)
        {
            _map.Enter(_lastCell);
            _view.ShowAllForMap(this, _cellSlots.Values, _persSlots.Values);
        }
        var cell = WorldGrid.ToGrid(focus);
        if (cell != _lastCell)
        {
            _lastCell = cell;
            RecomputeDesired(cell);
        }
        RetryFailedCells();
        PumpLoads();
        IntegrateAndEvict();
        UpdateTerrainLod(focus, true);
        UpdateHlodLayer(focus, true, GetProcessDeltaTime());
    }

    private void ShowWholeForMap(Node root) => _view.ShowWholeForMap(root);

    private void LeaveMap()
    {
        if (!_map.Active || _map.Leave(_cells, StreamerView.RestoreRange, RetireHlodSlot) is not { } home) return;
        _lastCell = home;
        _needsRecompute = true;
    }

    private void StreamCells(Vector3 focus)
    {
        LeaveMap();
        ApplyGridSetting();

        if (_multiFocusPoints is { Count: > 0 } multiPoints)
        {
            StreamCellsMultiFocus(multiPoints);
            return;
        }

        if (_lastMultiFocusCells.Count > 0)
        {
            _lastMultiFocusCells.Clear();
            _needsRecompute = true;
        }

        var cell = CentreFor(focus);

        if (_hasLastCell && StreamRing.Teleports(_lastCell, cell, StreamRadius))
        {
            BumpEpoch();
            ResetTemporalHistory();
            _events.BeginLoad();
        }

        if (!_hasLastCell || cell != _lastCell || _needsRecompute)
        {
            _lastCell = cell;
            _hasLastCell = true;
            _needsRecompute = false;
            RecomputeDesired(cell);
        }

        PreloadNeighbours(focus);
        RetryFailedCells();
        PumpLoads();
        if (!HoldIntegration)
            IntegrateAndEvict();
    }

    private void StreamCellsMultiFocus(IReadOnlyList<Vector3> multiPoints)
    {
        if (_manifest == null) return;

        var focusCells = CollectMultiFocusCells(multiPoints);
        if (focusCells.Count == 0) return;

        var primaryCell = focusCells[0];
        if (!_hasLastCell || primaryCell != _lastCell || _needsRecompute || !MultiFocusCellsMatch(focusCells))
        {
            _lastCell = primaryCell;
            _hasLastCell = true;
            _needsRecompute = false;
            _lastMultiFocusCells.Clear();
            for (int i = 0; i < focusCells.Count; i++)
                _lastMultiFocusCells.Add(focusCells[i]);
            RecomputeDesiredMultiFocus(focusCells);
        }

        RetryFailedCellsMultiFocus(focusCells);
        if (focusCells.Count == 1)
        {
            PumpLoads();
            if (!HoldIntegration)
                IntegrateAndEvict();
            return;
        }

        PruneStaleReadyQueueForMultiFocus(focusCells);
        var savedHasLastCell = _hasLastCell;
        _hasLastCell = false;
        try
        {
            PumpLoads();
            if (!HoldIntegration)
                IntegrateAndEvict();
        }
        finally
        {
            _hasLastCell = savedHasLastCell;
        }
    }

    private static List<Vector2I> CollectMultiFocusCells(IReadOnlyList<Vector3> points)
    {
        var cells = new List<Vector2I>(points.Count);
        for (int i = 0; i < points.Count; i++)
        {
            var grid = WorldGrid.ToGrid(points[i]);
            if (!cells.Contains(grid))
                cells.Add(grid);
        }
        return cells;
    }

    private bool MultiFocusUnchanged(IReadOnlyList<Vector3> points)
    {
        if (_lastMultiFocusCells.Count == 0) return false;
        var current = CollectMultiFocusCells(points);
        return MultiFocusCellsMatch(current);
    }

    private bool MultiFocusCellsMatch(List<Vector2I> current)
    {
        if (current.Count != _lastMultiFocusCells.Count) return false;
        for (int i = 0; i < current.Count; i++)
        {
            if (current[i] != _lastMultiFocusCells[i]) return false;
        }
        return true;
    }

    private void RecomputeDesiredMultiFocus(List<Vector2I> focusCells)
    {
        if (_manifest == null) return;
        var radius = StreamRadius;
        var bucketSize = BucketSize();
        var hysteresis = EvictHysteresis;

        PruneFailedRetriesMultiFocus(focusCells, radius, bucketSize);

        var cellLoads = new Dictionary<Vector2I, (string ResPath, int Dist)>();
        var bucketLoads = new Dictionary<Vector2I, (string ResPath, int Dist)>();

        for (int i = 0; i < focusCells.Count; i++)
        {
            var focusCell = focusCells[i];
            var cellPlan = StreamRing.CellPlan(_manifest, focusCell, radius, _cells.Cells.Keys);
            var bucketPlan = StreamRing.BucketPlan(_manifest, focusCell, radius, bucketSize, _cells.Persistent.Keys);

            foreach (var key in cellPlan.Keep)
                _cells.Refresh(_cells.Cells, key, _epoch);
            foreach (var key in bucketPlan.Keep)
                _cells.Refresh(_cells.Persistent, key, _epoch);

            foreach (var load in cellPlan.Queue)
            {
                if (!cellLoads.TryGetValue(load.Key, out var existing) || load.Dist < existing.Dist)
                    cellLoads[load.Key] = (load.ResPath, load.Dist);
            }

            foreach (var load in bucketPlan.Queue)
            {
                if (!bucketLoads.TryGetValue(load.Key, out var existing) || load.Dist < existing.Dist)
                    bucketLoads[load.Key] = (load.ResPath, load.Dist);
            }
        }

        foreach (var (key, load) in cellLoads)
        {
            if (!_failedRetries.ContainsKey((false, key)))
                _cells.EnsureQueued(_cells.Cells, key, load.ResPath, false, load.Dist, _epoch);
        }

        foreach (var (key, load) in bucketLoads)
        {
            if (!_failedRetries.ContainsKey((true, key)))
                _cells.EnsureQueued(_cells.Persistent, key, load.ResPath, true, load.Dist, _epoch);
        }

        MarkEvictionsMultiFocus(_cells.Cells, focusCells, false, bucketSize, radius, hysteresis, _map.Home);
        MarkEvictionsMultiFocus(_cells.Persistent, focusCells, true, bucketSize, radius, hysteresis, _map.Home);
    }

    private void MarkEvictionsMultiFocus(
        Dictionary<Vector2I, Slot> slots,
        List<Vector2I> focusCells,
        bool persistent,
        int bucketSize,
        int radius,
        int hysteresis,
        Vector2I? keep)
    {
        foreach (var slot in slots.Values)
        {
            if (slot.State != SlotState.Resident) continue;
            bool evictAll = keep is not { } home || StreamRing.Evicts(slot.Key, home, persistent, bucketSize, radius, hysteresis);
            if (evictAll)
            {
                for (int i = 0; i < focusCells.Count; i++)
                {
                    if (!StreamRing.Evicts(slot.Key, focusCells[i], persistent, bucketSize, radius, hysteresis))
                    {
                        evictAll = false;
                        break;
                    }
                }
            }

            if (evictAll)
            {
                if (!slot.EvictMarked)
                {
                    slot.EvictMarked = true;
                    _cells.EvictQueue.Enqueue(slot);
                }
            }
            else
            {
                slot.EvictMarked = false;
            }
        }
    }

    private void PruneFailedRetriesMultiFocus(List<Vector2I> focusCells, int radius, int bucketSize)
    {
        if (_failedRetries.Count == 0) return;
        List<(bool Persistent, Vector2I Key)>? stale = null;
        foreach (var key in _failedRetries.Keys)
        {
            if (MinMultiFocusDistance(key.Key, key.Persistent, focusCells, bucketSize) > radius)
                (stale ??= new List<(bool, Vector2I)>()).Add(key);
        }
        if (stale != null)
        {
            for (int i = 0; i < stale.Count; i++)
                _failedRetries.Remove(stale[i]);
        }
    }

    private void RetryFailedCellsMultiFocus(List<Vector2I> focusCells)
    {
        if (_failedRetries.Count == 0) return;
        var now = Time.GetTicksMsec();
        var radius = StreamRadius;
        var bucketSize = BucketSize();
        var due = false;
        foreach (var retry in _failedRetries.Values)
        {
            if (!retry.Retried && now >= retry.Due)
            {
                due = true;
                break;
            }
        }
        if (!due) return;

        List<(bool Persistent, Vector2I Key)>? expired = null;
        List<((bool Persistent, Vector2I Key) Key, string Path, ulong Due, int Dist)>? ready = null;
        foreach (var (key, retry) in _failedRetries)
        {
            if (retry.Retried || now < retry.Due) continue;
            var dist = MinMultiFocusDistance(key.Key, key.Persistent, focusCells, bucketSize);
            if (dist > radius)
            {
                (expired ??= new List<(bool, Vector2I)>()).Add(key);
                continue;
            }
            var slots = key.Persistent ? _cells.Persistent : _cells.Cells;
            if (slots.ContainsKey(key.Key)) continue;
            (ready ??= new List<((bool, Vector2I), string, ulong, int)>()).Add((key, retry.Path, retry.Due, dist));
        }

        if (expired != null)
        {
            for (int i = 0; i < expired.Count; i++)
                _failedRetries.Remove(expired[i]);
        }

        if (ready != null)
        {
            for (int i = 0; i < ready.Count; i++)
            {
                var item = ready[i];
                _failedRetries[item.Key] = (item.Path, item.Due, true);
                var slots = item.Key.Persistent ? _cells.Persistent : _cells.Cells;
                _cells.EnsureQueued(slots, item.Key.Key, item.Path, item.Key.Persistent, item.Dist, _epoch);
            }
        }
    }

    private void PruneStaleReadyQueueForMultiFocus(List<Vector2I> focusCells)
    {
        int count = _readyQueue.Count;
        if (count == 0) return;
        var radius = StreamRadius;
        var bucketSize = BucketSize();
        for (int i = 0; i < count; i++)
        {
            var slot = _readyQueue.Dequeue();
            if (slot.Epoch == _epoch && StreamRing.Wanted(MinMultiFocusDistance(slot.Key, slot.IsPersistent, focusCells, bucketSize), radius))
                _readyQueue.Enqueue(slot);
            else
                DiscardSlot(slot);
        }
    }

    private static int MinMultiFocusDistance(Vector2I key, bool persistent, List<Vector2I> focusCells, int bucketSize)
    {
        int minDist = int.MaxValue;
        for (int i = 0; i < focusCells.Count; i++)
        {
            int dist = persistent
                ? StreamRing.BucketDistance(key, focusCells[i], bucketSize)
                : WorldGrid.Chebyshev(key, focusCells[i]);
            if (dist < minDist)
                minDist = dist;
        }
        return minDist;
    }

    private void ApplyGridSetting()
    {
        if (!GridsFromSettings || _gridsRead || Services.Ui.Records.EngineSettingDefaults.Source is null) return;
        _gridsRead = true;
        if (Services.Ui.Records.EngineSettingDefaults.Whole("uGridsToLoad:General") is { } grids && grids > 0)
            FullRadius = StreamRing.GridRadius(grids);
    }

    private Vector2I CentreFor(Vector3 focus) =>
        GridsFromSettings && _hasLastCell && StreamRadius > 0 ? StreamRing.Centre(_lastCell, focus) : WorldGrid.ToGrid(focus);

    private void UpdateTerrainLod(Vector3 focus, bool haveFocus)
    {
        var settings = Lighting.LightingQuality.Settings;
        bool governorClear = _hlodLayer.UpdateLargeMapGate(GetProcessDeltaTime(),
            settings.TerrainLargeMapQuietS, settings.TerrainLargeMapLongestResolvedS);
        _terrain.UpdateTerrain(GetViewCamera(), focus, haveFocus, governorClear, _cellSlots, _manifest);
    }

    private Func<Vector2I, StaticBody3D?>? _terrainBodyDelegate;

    private void UpdateDetailCollision() =>
        _terrain.UpdateDetailCollision(this, TerrainDetailCollision, TargetPath, _view.FocusOverride, _terrainBodyDelegate ??= _residents.TerrainBody);

    private Camera3D? GetViewCamera() => _seamlessPrestreamer.Host.ExteriorViewCamera(StreamerView.ViewCamera(this, EditorViewportIndex));

    private IReadOnlyList<Vector3>? _multiFocusPoints;
    private readonly List<Vector2I> _lastMultiFocusCells = new();

    public IReadOnlyList<Vector3>? MultiFocusPoints
    {
        get => _multiFocusPoints;
        set
        {
            _multiFocusPoints = value;
            _needsRecompute = true;
        }
    }

    public Vector3? FocusOverride
    {
        get => _view.FocusOverride;
        set
        {
            _view.FocusOverride = value;
            _terrain.SetDetailCollisionFocus(value);
        }
    }

    private Vector3 GetFocusPosition(out bool ok) =>
        _view.FocusPosition(this, StreamInEditor, EditorViewportIndex, TargetPath, out ok);

    [Export] public bool SpawnActors { get; set; } = true;

    public Node[] ResidentSaveCells() => _residents.SaveCells();

    private void ProcessCellTree(Node root) =>
        StreamerCellIntegration.ProcessCellTree(root, _waterLayer);

    public IEnumerable<Node3D> ResidentRoots() =>
        StreamerCellIntegration.ResidentRoots(_cellSlots, _persSlots);

    public Node3D? ResidentRootAt(Vector2I grid) =>
        StreamerCellIntegration.ResidentRootAt(_cellSlots, grid);

    private void RememberResidentActors() =>
        StreamerCellIntegration.RememberResidentActors(ResidentSaveCells(), IsInsideTree(), _serializing);

    private void SpawnActorsIn(Node3D root) =>
        StreamerCellIntegration.SpawnActorsIn(root, SpawnActors, _map.Active);

    private static void ReleaseActors(Node? root) =>
        StreamerCellIntegration.ReleaseActors(root);

    private void CheckFoliageHandover(Slot slot)
    {
        if (_hlodLayer.Renderer is not { } hlod || slot.Root == null || _hlodLayer.FromParent(_manifest)) return;
        _residents.WarnOnFoliageMismatch(slot.Root, slot.ResPath, hlod.Index.Foliage);
    }

    private readonly FloraStreamingLayer _flora = new();
    private Flora.PlantWindMaterials? _plantWindMaterials => _flora.WindMaterials;

    public GrassRing? Grass => _flora.Grass;
    public int GrassPending => _flora.GrassQueued;
    public int GrassInstances => _flora.Instances;
    public int GrassDraws => _flora.GrassDrawn;
    public int GrassCellsPlaced => _flora.CellsPlaced;
    public double GrassMaxPlaceMs => _flora.MaxPlaceMs;
    public double GrassMaxWalkMs => _flora.MaxWalkMs;
    public double GrassMaxLoadingWalkMs => _flora.MaxLoadingWalkMs;

    private void UpdatePlantWind(double delta, Vector3 focus) =>
        _flora.UpdatePlantWind(delta, GetViewCamera()?.GlobalPosition ?? focus, GetTree().Paused, _cellSlots.Values, _persSlots.Values, LoadingMode, Lighting.EnvironmentController.Active?.SurfaceWindMean);

    private void UpdateGrass(Vector3 focus, bool haveFocus)
    {
        var camera = GetViewCamera();
        _flora.UpdateGrass(GetWorld3D().Scenario, IsVisibleInTree(), camera?.GlobalPosition ?? focus, camera != null || haveFocus,
            _manifest, _terrainLod, LoadingMode, IntegrateBudgetMs, _lastIntegrateMs, _hasLastCell, _lastCell, StreamRadius, _cellSlots);
    }

    internal Func<string, ResourceLoader.ThreadLoadStatus>? LoadStatusOverride;
    internal Action<string>? DisposeFetchedOverride;
    internal Func<string, ResourceLoader.CacheMode, PackedScene?>? SyncLoadOverride;

}
