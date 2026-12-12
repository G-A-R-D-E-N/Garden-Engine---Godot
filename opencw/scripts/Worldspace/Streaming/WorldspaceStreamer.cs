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

    private int _fullRadius = 3;
    [Export]
    public int FullRadius
    {
        get => _fullRadius;
        set { _fullRadius = Mathf.Max(0, value); _needsRecompute = true; }
    }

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
        set { if (_startCellOnly == value) return; _startCellOnly = value; _needsRecompute = true; }
    }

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
            if (!value && !any) LoadingModeEnded?.Invoke();
        }
    }

    public static event Action? LoadingModeEnded;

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
    private int _epoch, _pendingInitStage;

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

    private int StreamRadius => StartCellOnly ? 0 : Mathf.Max(1, FullRadius);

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
        if (!_inTree.Contains(this)) _inTree.Add(this);
        EngineLiveState.SetWorldStreaming(AnyLoading);
        EnteringTree?.Invoke(this);
        if (_ready) { RebuildTerrainLod(); _hlodLayer.ResumeHlod(this, _manifest, _manifestPath, ReleaseScene); RebuildWater(); ReattachPapyrusCells(); if (_fullLod.NeedsReload) LoadFullLodLayer(); }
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
        HandOffInflight();
        _failedRetries.Clear();
        _needsRecompute = true;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            HandOffInflight();
            return;
        }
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
        }
        base.Dispose(disposing);
    }

    private void ReloadManifest()
    {
        RememberResidentActors(); ClearAll(); DisposeTerrainLod();
        _hlodLayer.Dispose(this, ReleaseScene); DisposeWater();
        _fullLod.Dispose(this, _abandoned); _manifest = null; _pendingInitStage = 0;

        if (string.IsNullOrWhiteSpace(_manifestPath))
        {
            SetProcess(false);
            return;
        }

        var m = WorldspaceManifest.Load(_manifestPath, out var err);
        if (m == null)
        {
            GD.PrintErr($"WorldspaceStreamer: {err}");
            SetProcess(false);
            return;
        }

        _manifest = m; BumpEpoch(); _events.BeginLoad();
        _pendingInitStage = 1; SetProcess(true);
    }

    private bool PumpPendingInitStage()
    {
        if (_pendingInitStage == 0) return false;
        int s = _pendingInitStage; _pendingInitStage = s < 4 ? s + 1 : 0;
        if (s == 1) RebuildTerrainLod(); else if (s == 2) RebuildHlodLayer(); else if (s == 3) RebuildWater(); else LoadFullLodLayer();
        return true;
    }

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
            _terrainDetailRadius,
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

        RebuildTerrainLodOnSettingChange();
        var focus = GetFocusPosition(out bool haveFocus);
        if (haveFocus) StreamCells(focus);
        UpdateTerrainLod(focus, haveFocus);
        UpdateGrass(focus, haveFocus);
        UpdatePlantWind(delta, focus);
        UpdateHlodLayer(focus, haveFocus, delta);
        if (_hlodLayer.TakeCameraCut(LoadingMode))
        {
            ResetTemporalHistory();
            _events.BeginLoad();
        }
        UpdateWater();
        _fullLod.PumpFullLods(this, ProcessCellTree);
        UpdateDetailCollision();
        UpdateStreamingEvents();
        _vram.Update(delta, TerrainLodVram.ReservedBytes, _hlodLayer.ResidentBytes, _hlodLayer.ModelBytes);
    }

    public void StreamForMap(Vector3 focus)
    {
        if (_manifest == null || !_hasLastCell || !GetTree().Paused) return;
        if (!_map.Active)
        {
            _map.Enter(_lastCell);
            foreach (var slot in _cellSlots.Values.Concat(_persSlots.Values))
                if (slot.Root != null && IsInstanceValid(slot.Root)) ShowWholeForMap(slot.Root);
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
        var cell = WorldGrid.ToGrid(focus);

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

        RetryFailedCells();
        PumpLoads();
        IntegrateAndEvict();
    }

    private void UpdateTerrainLod(Vector3 focus, bool haveFocus)
    {
        var settings = Lighting.LightingQuality.Settings;
        bool governorClear = _hlodLayer.UpdateLargeMapGate(GetProcessDeltaTime(),
            settings.TerrainLargeMapQuietS, settings.TerrainLargeMapLongestResolvedS);
        _terrain.UpdateTerrain(GetViewCamera(), focus, haveFocus, governorClear, _cellSlots, _manifest);
    }

    private void UpdateDetailCollision() =>
        _terrain.UpdateDetailCollision(this, TerrainDetailCollision, TargetPath, _view.FocusOverride, _residents.TerrainBody);

    private Camera3D? GetViewCamera() => StreamerView.ViewCamera(this, EditorViewportIndex);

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

    private void RecomputeDesired(Vector2I cell)
    {
        if (_manifest == null) return;
        CellSlotLifecycle.RecomputeDesired(_cells, _manifest, cell, StreamRadius, BucketSize(), _epoch, EvictHysteresis, _failedRetries, _map.Home);
    }

    private void RetryFailedCells() =>
        CellSlotLifecycle.RetryFailedCells(_cells, _hasLastCell, _lastCell, StreamRadius, BucketSize(), _epoch, _failedRetries);

    private void HandOffInflight()
    {
        _fullLod.AbandonFullLods(_abandoned);
        _inTree.Remove(this);
        StreamerCellIntegration.HandOffInflight(_abandoned, _inflight, _readyQueue, AnyLoading, DiscardSlot);
    }

    private void HandOffAbandoned() => OrphanCellLoads.Adopt(_abandoned);

    private static bool HeldByStalledStreamer(string path)
    {
        ulong frame = Engine.GetProcessFrames();
        foreach (var owner in _inTree)
            if (frame - owner._pumpFrame > PumpStallFrames && owner._inflight.Exists(s => s.ResPath == path)) return true;
        return false;
    }

    private void PumpLoads()
    {
        _pumpFrame = Engine.GetProcessFrames();
        var ctx = new CellLoadContext
        {
            LoadCells = _cells, LoadEpoch = _epoch, LoadRadius = StreamRadius, MaxInflight = MaxInflight,
            SynchronousFallback = SynchronousFallback, OrphanLoads = _orphanLoads,
            RetrievedFrame = OrphanCellLoads.RetrievedFrame, SceneHolders = SceneHolders,
            DistanceOf = SlotDistance, HeldByStalled = HeldByStalledStreamer, DiscardSlot = DiscardSlot,
            NoteFailure = NoteCellLoadFailure, SubscribeOrphanPump = OrphanCellLoads.SubscribePump,
            LoadStatusOverride = LoadStatusOverride, DisposeFetchedOverride = DisposeFetchedOverride,
            SyncLoadOverride = SyncLoadOverride, Dispatched = NoteCellDispatched
        };
        CellLoadPump.PumpCellLoads(in ctx, ref _flushReplaceOnce);
        ReportSlowLoad();
    }

    private void IntegrateAndEvict() =>
        StreamerCellIntegration.IntegrateAndEvict(
            this, _budget, LoadingMode, CellsPerFrame, IntegrateBudgetMs, EvictionsPerFrame,
            _readyQueue, _evictQueue, _epoch, StreamRadius, _hasLastCell, _lastCell, BucketSize(),
            IgnoreClutterFade, _flushReplaceOnce, _manifest, _hlodLayer.ParentManifest(_manifest), _parentTerrain, SceneHolders, SpawnActors, _map,
            _failedCellLoads, _failedRetries, _waterLayer,
            ShowWholeForMap, s => OnHlodSlotIntegrated(s), RetireHlodSlot, DiscardSlot, NoteCellLoadFailure,
            NoteCellIntegrated, out _lastIntegrateMs);

    private readonly Dictionary<Slot, ulong> _loadStartMs = new(ReferenceEqualityComparer.Instance);

    private void NoteCellDispatched(Slot slot) => _loadStartMs[slot] = Time.GetTicksMsec();

    private const ulong SlowLoadReportMs = 30_000;
    private ulong _nextSlowReportMs;

    private (Slot? Slot, ulong SinceMs) _awaited;

    public bool IsCellStillLoading(int gridX, int gridY)
    {
        if (!_cellSlots.TryGetValue(new Vector2I(gridX, gridY), out var slot) || slot.State == SlotState.Resident) return false;
        ulong now = Time.GetTicksMsec();
        if (!ReferenceEquals(_awaited.Slot, slot)) _awaited = (slot, now);
        double? own = _loadStartMs.TryGetValue(slot, out var start) ? (now - start) / 1000.0 : null;
        return Services.Physics.PlacementGate.StillLoading(
            Services.Physics.PlacementGate.StartCellWaitSeconds(own, _inflight.Count > 0, (now - _awaited.SinceMs) / 1000.0));
    }

    public string DescribeOldestLoad() => OldestLoad() is { } load ? $"{load.Path} loading for {load.Seconds:0}s" : "no load in flight";

    private (string Path, double Seconds)? OldestLoad()
    {
        (string Path, double Seconds)? oldest = null;
        ulong now = Time.GetTicksMsec();
        foreach (var slot in _inflight)
            if (_loadStartMs.TryGetValue(slot, out var start) && !(oldest?.Seconds >= (now - start) / 1000.0))
                oldest = (slot.ResPath, (now - start) / 1000.0);
        return oldest;
    }

    private void ReportSlowLoad()
    {
        ulong now = Time.GetTicksMsec();
        if (now < _nextSlowReportMs || !(OldestLoad()?.Seconds * 1000 >= SlowLoadReportMs)) return;
        _nextSlowReportMs = now + SlowLoadReportMs;
        GD.PushWarning($"[Streamer] slow cell load: {DescribeOldestLoad()} ({InflightCount} in flight, {QueuedCount} queued)");
    }

    private void NoteCellIntegrated(Slot slot, double integrateMs)
    {
        bool timed = _loadStartMs.Remove(slot, out var start);
        if (!_loadingMode) return;
        var load = timed ? $"{Math.Max(0, Time.GetTicksMsec() - start - integrateMs):0} ms" : "sync";
        StartupTimeline.Mark($"cell {slot.Key} resident (load {load}, integrate {integrateMs:0} ms)");
    }

    private int BucketSize() => StreamRing.BucketSize(_manifest?.PersistentBucketSize ?? 0);

    private int SlotDistance(Slot slot) => CellSlotLifecycle.LifecycleDistance(slot, _hasLastCell, _lastCell, BucketSize());

    private void DiscardSlot(Slot slot)
    {
        _loadStartMs.Remove(slot);
        CellSlotLifecycle.DiscardSlot(this, _cells, slot, SceneHolders, ReleaseActors, OnHlodSlotDiscarded);
    }

    private void NoteCellLoadFailure(Slot slot) =>
        StreamerCellIntegration.NoteCellLoadFailure(
            slot, _failedCellLoads, _failedRetries, _hasLastCell, _epoch, SlotDistance(slot), StreamRadius, CellRetryDelayMs);

    private static void ReleaseScene(Slot slot) => CellLoadPump.ReleaseScene(slot, SceneHolders);

    private void BumpEpoch() =>
        CellSlotLifecycle.BumpEpoch(_cells, ref _epoch, ref _hasLastCell, ref _needsRecompute, DiscardSlot);

    public void ClearAll()
    {
        _map.Leave(_cells, StreamerView.RestoreRange, _ => { });
        _loadStartMs.Clear();
        CellSlotLifecycle.ClearAll(
            this, _cells, _abandoned, _failedCellLoads, _failedRetries, SceneHolders,
            ReleaseActors, () => _hlodLayer.ClearPresence(ReleaseScene), HandOffAbandoned,
            ref _hasLastCell, ref _needsRecompute, ref _lastIntegrateMs);
    }

    private void ParkPapyrusCells() => CellSlotLifecycle.ParkPapyrusCells(this, _cells);

    void IStreamedWorldspace.ReattachPapyrusCells() => ReattachPapyrusCells();

    internal void ReattachPapyrusCells()
    {
        LeaveMap();
        CellSlotLifecycle.ReattachPapyrusCells(this, _cells);
    }

    private void DoFlushReload()
    {
        RememberResidentActors();
        ClearAll();
        _flushReplaceOnce = true;
        _needsRecompute = true;
        SetProcess(_manifest != null);
    }

    private readonly WorldspaceStreamingEvents _events = new();

    public event Action<bool>? StreamingSettled;

    public event Action<IReadOnlyList<Aabb>>? HlodPartsArrived;

    public bool IsStreamingSettled => _events.SettledNow;

    private void UpdateStreamingEvents() =>
        _events.TickEvents(
            _hlodLayer,
            QueuedCount + InflightCount + ReadyCount + (_pendingInitStage > 0 ? 1 : 0),
            TerrainLodMissingPages + TerrainLodDetailJobs + (TerrainLodTexturesBusy ? 1 : 0),
            WaterLoading,
            HlodPartsArrived,
            StreamingSettled);

    public static event Action<WorldspaceStreamer>? EnteringTree;

    public static IReadOnlyList<WorldspaceStreamer> InTree => _inTree;

    [Export]
    public HlodTemporalMode HlodTemporalMode
    {
        get => _view.TemporalMode;
        set { _view.TemporalMode = value; if (_ready) ApplyHlodTemporal(); }
    }

    [Export(PropertyHint.Range, "0.5,1,0.01")]
    public float HlodFsr2Scale
    {
        get => _view.Fsr2Scale;
        set { _view.Fsr2Scale = value; if (_ready) ApplyHlodTemporal(); }
    }

    public TemporalEngineSupport HlodTemporalSupport => _view.TemporalSupport;

    public TransitionPolicy HlodTransitionPolicy =>
        HlodTemporal.Policy(_view.TemporalMode, HlodTemporalSupport, _hlodLayer.BlueNoise, _hlodLayer.TimeFadesSet ? _hlodLayer.TimeFades : null);

    public void ResetTemporalHistory() => _view.ResetTemporalHistory();

    private void ApplyHlodTemporal()
    {
        if (Engine.IsEditorHint()) return;
        _view.AdoptDefaultTemporal(this);
        ApplyHlodTransitionPolicy();
        _view.ApplyTemporalViewport(this);
    }

    private void ApplyHlodTransitionPolicy()
    {
        if (Engine.IsEditorHint()) return;
        _hlodLayer.ApplyTransitionPolicy(HlodTransitionPolicy);
    }

    private readonly WaterStreamingLayer _waterLayer = new();

    private bool _waterEnabled = true;
    [Export]
    public bool Water
    {
        get => _waterEnabled;
        set { if (_waterEnabled == value) return; _waterEnabled = value; if (_ready) RebuildWater(); }
    }

    private int _waterDebugView;
    [Export(PropertyHint.Enum, "Off,Types,Thickness,Chunks,ThicknessLinear")]
    public int WaterDebugView
    {
        get => _waterDebugView;
        set { _waterDebugView = value; _waterLayer.SetDebugView(value); }
    }

    private double _waterShoreFade = WaterConstants.DefaultShoreFadeMetres;
    [Export(PropertyHint.Range, "0,4,0.05,or_greater")]
    public double WaterShoreFade
    {
        get => _waterShoreFade;
        set { _waterShoreFade = Math.Max(0, value); _waterLayer.SetShoreFade(_waterShoreFade); }
    }

    private bool _waterDepthWrite = true;
    [Export]
    public bool WaterDepthWrite
    {
        get => _waterDepthWrite;
        set { _waterDepthWrite = value; _waterLayer.SetDepthWrite(value); }
    }

    private bool _waterOptics = true;
    [Export]
    public bool WaterOptics
    {
        get => _waterOptics;
        set { if (_waterOptics == value) return; _waterOptics = value; if (_ready) RebuildWater(); }
    }

    private bool _parentWater = true;
    [Export]
    public bool ParentWater
    {
        get => _parentWater;
        set { if (_parentWater == value) return; _parentWater = value; if (_ready) RebuildWater(); }
    }

    private string _waterOpticsQuality = "Medium";
    [Export(PropertyHint.Enum, "Low,Medium,High")]
    public string WaterOpticsQuality
    {
        get => _waterOpticsQuality;
        set { _waterOpticsQuality = value; _waterLayer.SetOpticsQuality(value); }
    }

    public Node3D? WaterOpticsWorld => _waterLayer.OpticsWorld;
    internal WaterWorldBridge WaterBridge => _waterLayer.Optics;
    public bool WaterActive => _waterLayer.HasWaterNode;
    public bool WaterLoading => _waterLayer.Loading;
    public int WaterChunks => _waterLayer.Chunks;
    public long WaterTriangles => _waterLayer.WaterLayerTriangles;
    public int WaterPlaced => _waterLayer.Placed;

    public bool SetWaterEnabled(string formKey, bool enabled) => _waterLayer.SetEnabledOverride(formKey, enabled);
    public double WaterSurfaceHeightFo4(double x, double y) => _waterLayer.SurfaceHeightFo4(x, y);
    public double WaterSurfaceHeightAt(double x, double z) => _waterLayer.SurfaceHeightAt(x, z);

    private void RebuildWater() =>
        _waterLayer.RebuildWaterLayer(this, _waterEnabled, _parentWater, _waterOptics, _waterOpticsQuality, _waterDebugView,
            _waterShoreFade, _waterDepthWrite, _manifest, _hlodLayer.ParentManifest(_manifest), _manifestPath, StreamerFormKeyMeta);

    private void DisposeWater() => _waterLayer.Dispose();
    private void UpdateWater() => _waterLayer.TickWater();
}
