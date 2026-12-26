using Godot;
using System.IO;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;

namespace OpenCommonwealth;

public partial class PlayCellMain : Node3D, IPlayStartupHost, IPlaySaveHost, IPlayCellSwapHost, IPlayRecordHost, IPlaySpawnHost, IActivePlayCell, IPlayHostIdentity
{
    string IPlayHostIdentity.HostSceneName => nameof(PlayCellMain);
    Vector3 IPlaySpawnHost.SpawnPoint { get => SpawnPoint; set => SpawnPoint = value; }

    void IPlayCellSwapHost.SwapCell(string path, string doorKey, Transform3D landing) => SwapCell(path, doorKey, landing);
    void IPlayStartupHost.FinishStartup() => FinishStartup();
    void IPlayStartupHost.FailStartup(string reason) => FailStartup(reason);
    void IPlayRecordHost.FinishRecords(Exception? error) => ResolveRecords(error);
    bool IPlaySaveHost.Save(string slot) => SaveNow(slot);
    bool IPlaySaveHost.SaveAtBed(string slot) => SaveAtBedNow(slot);
    bool IPlaySaveHost.Load(string slot) => LoadNow(slot);
    void IPlaySaveHost.Autosave() => Autosave();

    internal const string ModuleOriginId = "ge:opencw:playcell:9c3e1b7a";
    public const string EnvironmentNodeName = PlayCellLifecycle.EnvironmentNodeName;
    public static System.Action<string>? Warned { get => PlayHost.Warned; set => PlayHost.Warned = value; }

    [Export(PropertyHint.File, "*.tscn")] public string CellScenePath = "";
    [Export] public PackedScene? PlayerScene;
    [Export] public Vector3 SpawnPoint = Vector3.Zero;
    [Export] public float StandingHeight = 1.9f;
    [Export] public float ShoulderWidth = 0.45f;

    private Node3D? _player;
    private bool _placed;
    private int _settleFrame;
    private Aabb _bounds;
    private Vector3 _lastGoodSpawn;
    private float _lastGoodYaw;
    private bool _hasSpawn;
    private Node3D? _cellRoot;
    private readonly UnifiedPlayRuntimeHost _play = new(PlayHostMode.Cell, "[PlayCell]");
    private PlayHost _host => _play.Host;
    private StartupEnvironment? _startup => _host.Startup;
    private PapyrusRuntime? _papyrus => _host.Papyrus;
    private LimitedModeBanner _banner = null!;
    private bool _startupFinished;
    private Node? _audio;
    private bool _titleLoadWaiting;
    private bool _pendingTeleportEvent;
    private PlayCellLoader? _cellLoader;
    private static PlayCellMain? _active;
    private PlayCellLoader _loader => _cellLoader ??= new(this);

    public string SaveDirectory { get => _play.SaveDirectory; set => _play.SaveDirectory = value; }

    public static bool ArmTitleLoad(string slot, string directory = PlayCellSceneSession.DefaultSaveDirectory) =>
        PlayCellSceneSession.ArmTitleLoad(slot, directory);

    public static void ClearTitleLoad() => PlayCellSceneSession.ClearTitleLoad();

    public bool StartupPending => !_startupFinished && !_host.StartupFailed;

    public bool StartupFailed => _host.StartupFailed;

    public string? PlacementFailure { get; private set; }

    internal static string PauseSaveDirectory(Node3D? player) =>
        _active is { } host && IsInstanceValid(host) && player is not null && host._player == player
            ? host.SaveDirectory : PlayCellSceneSession.DefaultSaveDirectory;

    string? IActivePlayCell.PauseSaveDirectory(Node3D? player) => player is not null && _player == player ? SaveDirectory : null;

    System.Func<string, bool>? IActivePlayCell.PauseLoadReader(Node3D? player, string directory) => PauseLoadReader(player, directory);

    bool IActivePlayCell.CanTravel(string? cellKey) =>
        cellKey is not null && _cellRoot is not null && _cellRoot != this && _player is not null && _loader.FindTravelCell(cellKey) is not null;

    bool IActivePlayCell.Travel(string? cellKey, string doorKey, Transform3D landing) => TravelTo(cellKey, doorKey, landing);

    internal static System.Func<string, bool>? PauseSaveWriter(Node3D? player, string directory) =>
        BindPauseSlot(player, directory, true);

    internal static System.Func<string, bool>? PauseLoadReader(Node3D? player, string directory) =>
        BindPauseSlot(player, directory, false);

    private static System.Func<string, bool>? BindPauseSlot(Node3D? player, string directory, bool writing)
    {
        var host = _active;
        if (host is null || !IsInstanceValid(host) || host.SaveDirectory != directory || !host.CanUsePauseSlot(player, writing)) return null;
        var root = host._cellRoot!;
        return slot => IsInstanceValid(host) && host == _active && host.CanUsePauseSlot(player, writing) && host._cellRoot == root
            && host.SaveDirectory == directory && PlayHost.SaveSlot(true, writing, slot, root, directory);
    }

    private bool CanUsePauseSlot(Node3D? player, bool writing) =>
        IsInsideTree() && !IsQueuedForDeletion() && !_host.Travel.Traveling && _startupFinished && !_host.StartupFailed && (!writing || _hasSpawn)
        && (!writing || OpenCommonwealth.Core.SurvivalGate.SaveRefusal(bedSave: false) is null)
        && player is not null && IsInstanceValid(player) && player == _player && player.IsInsideTree() && !player.IsQueuedForDeletion()
        && _cellRoot is { } root && root != this && IsInstanceValid(root) && root.IsInsideTree() && !root.IsQueuedForDeletion()
        && PlayCellSceneSession.CanUsePauseSlot(root, writing, _papyrus);

    private bool SaveNow(string slot) => _cellRoot is { } root && PlayHost.SaveSlot(_startup is null, true, slot, root, SaveDirectory);

    private bool SaveAtBedNow(string slot) => _cellRoot is { } root && PlayHost.SaveBedSlot(_startup is null, slot, root, SaveDirectory);

    private bool LoadNow(string slot) => _cellRoot is { } root && PlayHost.SaveSlot(_startup is null, false, slot, root, SaveDirectory);

    internal static bool HasActive => _active is { } host && IsInstanceValid(host);

    public void Autosave()
    {
        if (_cellRoot is not null && _startupFinished && !_titleLoadWaiting) PlayCellSceneSession.OnCellExit(_cellRoot, SaveDirectory);
    }

    public override void _Notification(int what) => _host.Notified(what);

    public override void _Ready()
    {
        _banner = _host.Begin(this, "Cell");
        _host.RegisterTravel(this, CurrentCellKey, key => key is not null && _loader.FindTravelCell(key) is not null, (key, landing) => TravelTo(key, "", landing));
        var cellRoot = _loader.LoadPlayCell(null, CellScenePath);
        _cellRoot = cellRoot;
        _host.StartRecords(null, this);
        _player = cellRoot.GetNodeOrNull<Node3D>("Player");
        if (_player == null && PlayerScene != null)
        {
            _player = PlayerScene.Instantiate<Node3D>();
            _player.ProcessMode = ProcessModeEnum.Disabled;
            cellRoot.AddChild(_player);
        }
        if (_player != null) UnifiedPlayRuntimeHost.AdoptPlayer(_player);
        if (_player != null) PlayCellSceneSession.ApplyPlayerRigMaterials(_player);
    }

    public override void _Process(double delta)
    {
        _host.Advance(delta, ResolvePapyrus, followNeedsLoadedRecords: false);
        if (_startupFinished && _titleLoadWaiting) ResolveTitleLoad();
        _host.UpdateBanner(null);
    }

    private void ResolveRecords(Exception? error) => _host.ResolveRecords(error, "could not activate a load order");

    private void FailStartup(string reason)
    {
        PlacementFailure = $"{reason} Quit and restart the game to try again.";
        _host.FailStartup(_player, PlacementFailure);
        _banner.SetText($"STARTUP FAILED: {PlacementFailure}");
    }

    private void ResolveTitleLoad() =>
        PlayCellSceneSession.ResolveTitleLoad(_cellRoot!, dir => SaveDirectory = dir, out _titleLoadWaiting, Warned);

    private void FinishStartup()
    {
        var cellRoot = _cellRoot!;
        EngineLiveState.Readiness.Pending(Subsystem.Nav);
        Node3D? nav;
        try { nav = NavService.AttachCell(cellRoot, ScenePathOf(cellRoot)); }
        catch (System.Exception ex)
        {
            EngineLiveState.Readiness.Fail(Subsystem.Nav, ex);
            throw;
        }
        ReportNav(nav, ScenePathOf(cellRoot));
        GD.Print($"[PlayCell] baseline cell={ScenePathOf(cellRoot)} plugins={Services.GameLoader.ActivePluginsHash() ?? "(none)"} records={RecordEnvironmentStatus.Label} papyrus={(_papyrus is null ? "absent" : _papyrus.Session is not null ? "ready" : _papyrus.LoadFailure ?? "loading")}");
        GD.Print($"[Nav] sidecar {(nav is null ? "NOT attached (missing, stale version or unreadable)" : $"attached regions={nav.FindChildren("*", "NavigationRegion3D", true, false).Count}")} for {ScenePathOf(cellRoot)}");
        PlayCellSceneSession.BindCellEffects(cellRoot);
        LeveledSpawnHost.PlayerInCell(this, cellRoot);
        PlayHost.SpawnCellActors(cellRoot, restore: false);
        PlayCellSceneSession.EnsurePlayerRig(_player);
        ResolveTitleLoad();
        _papyrus?.AttachCell(ScenePathOf(cellRoot), cellRoot);
        _audio = PlayCellSceneSession.AttachStartupAudio(this, cellRoot, _player);
        GD.Print($"[PlayCell] readiness: {EngineLiveState.Readiness.Describe()}");
        if (_player == null) GD.PrintErr("[PlayCell] No Player in cell and PlayerScene not set.");
        _startupFinished = true;
        if (_player != null) _player.ProcessMode = PlayerLive;
    }

    private static void ReportNav(Node3D? nav, string scenePath)
    {
        switch (NavReadiness.Decide(nav is not null, EngineLiveState.Readiness.StatusOf(Subsystem.Nav).State == ReadyState.Failed))
        {
            case NavOutcome.Ready: EngineLiveState.Readiness.Ready(Subsystem.Nav); break;
            case NavOutcome.Missing: EngineLiveState.Readiness.Fail(Subsystem.Nav, new FileNotFoundException($"no navigation sidecar for {scenePath} ({NavmeshCache.SidecarPath(scenePath)}); NPC routes in this cell will not work")); break;
        }
    }

    private ProcessModeEnum PlayerLive => StartupSequence.PlayerRuns(_startupFinished, _hasSpawn) ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;

    private string ScenePathOf(Node root) =>
        !IsInstanceValid(root) || string.IsNullOrEmpty(root.SceneFilePath) ? CellScenePath : root.SceneFilePath;

    private PapyrusRuntime? ResolvePapyrus(bool create)
    {
        if (_host.FollowPapyrus(this, create) is { } current && _cellRoot is { } root)
            current.AttachCell(ScenePathOf(root), root);
        return _host.Papyrus;
    }

    public override void _EnterTree()
    {
        _active = this;
        ActivePlayCell.Current = this;
        if (_cellRoot is not null)
            ResolvePapyrus(PlayCellSceneSession.HasActiveRecords)?.AttachCell(ScenePathOf(_cellRoot), _cellRoot);
    }

    public override void _ExitTree()
    {
        bool deleting = IsQueuedForDeletion() || (GetParent()?.IsQueuedForDeletion() ?? false);
        if (_cellRoot is not null)
        {
            PapyrusRuntime.Of(this)?.DetachCell(_cellRoot);
            if (deleting)
            {
                if (GodotObject.IsInstanceValid(_cellRoot))
                {
                    NpcPuppetSpawner.DespawnAll(_cellRoot);
                    ReferenceEnable.Forget(_cellRoot);
                    PackageRefIndex.Forget(_cellRoot);
                }
                _cellRoot = null;
            }
        }
        if (deleting)
        {
            _player = null;
            _audio = null;
        }
        if (_active == this) { _active = null; ActivePlayCell.Current = null; }
        _host.Leave(this, abandonTitleLoad: true, forgetPapyrus: true);
    }

    private string? CurrentCellKey() => PlayCellSceneSession.CellFormKeyOf(_cellRoot);

    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Quoteleft } && _play.ToggleConsole(this))
            GetViewport().SetInputAsHandled();
    }
    public override void _UnhandledInput(InputEvent @event)
    {
        if (_cellRoot is null || !_startupFinished || _host.StartupFailed) return;
        _host.QuickKeys(@event);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_play.AdvanceTick(delta).Count <= 0) return;
        if (_player == null || !IsInstanceValid(_player) || !_player.IsInsideTree() || !_startupFinished) return;
        if (!_placed)
        {
            if (++_settleFrame < 3) return;
            PlaceAtSpawn();
            return;
        }
        if (_startup is null) GuardAgainstFalling();
    }

    private void PlaceAtSpawn()
    {
        _placed = true;
        PlacementFailure = null;

        _bounds = PlayCellSpawnSearch.BoundsOf(this);

        var spawn = new PlayCellSpawnSearch(this, StandingHeight, ShoulderWidth, _bounds).FindSpawn(SpawnPoint);
        if (spawn is not (Vector3 point, float yaw))
        {
            FlushPendingTeleportEvent();
            FailStartup("No standable floor was found in this cell.");
            return;
        }

        TeleportPlayerToPoint(point, yaw);
        FlushPendingTeleportEvent();
        AttachCoOpNetworkIfActive(point, yaw);
        GD.Print($"[PlayCell] spawn={point} facing={Mathf.RadToDeg(yaw):0}deg cellCenter={_bounds.GetCenter()} size={_bounds.Size}");
    }

    private void AttachCoOpNetworkIfActive(Vector3 point, float yaw)
    {
        if (NetSessionController.Active is not { IsNetworked: true } net) return;
        _play.EnsureNetwork(this);
        net.SetActiveWorldRoot(this);
        if (GetNodeOrNull<CanvasLayer>("CoOpPartyOverlayLayer") is null)
        {
            var layer = new CanvasLayer { Name = "CoOpPartyOverlayLayer", Layer = 20 };
            var overlay = new UI.Multiplayer.CoOpPartyOverlays();
            layer.AddChild(overlay);
            AddChild(layer);
            overlay.RefreshFromSession();
        }
        net.SyncLocalPlayerCell("Commonwealth", CurrentCellKey(), point, yaw);
        if (net.LobbyState.Phase == OpenCommonwealth.Net.Session.CoOpLobbyPhase.PostCryoCharGen)
        {
            net.NotifyLocalCharGenComplete();
        }
    }

    private void FlushPendingTeleportEvent()
    {
        if (!_pendingTeleportEvent) return;
        _pendingTeleportEvent = false;
        RaiseTeleportFor(_player);
    }

    private static void RaiseTeleportFor(Node3D? player)
    {
        if (PlayerController.IsAnyCharGenCameraActive)
            PlayerController.ClearAnyCharGenCameraImmediate();
        if (player is not null && GodotObject.IsInstanceValid(player))
            PapyrusRuntime.Find(player)?.PlayerSession.RaisePlayerTeleport((long)Engine.GetProcessFrames());
        if (PlayTravelHost.IsTraveling)
            PlayTravelHost.CompleteArrival(true);
    }

    private void TeleportPlayerToPoint(Vector3 point, float yaw)
    {
        _lastGoodSpawn = point;
        _lastGoodYaw = yaw;
        _hasSpawn = true;

        PlayHost.TeleportPlayer(_player!, point, yaw);
        _player!.ProcessMode = PlayerLive;
        PlayCellSceneSession.NotifyCompanionArrived(_player!);
    }

    private void GuardAgainstFalling()
    {
        if (!_hasSpawn || _player == null || !IsInstanceValid(_player) || !_player.IsInsideTree()) return;
        if (_player.GlobalPosition.Y > _bounds.Position.Y - 10.0) return;

        GD.Print("[PlayCell] player fell out of the cell, returning to the spawn.");
        TeleportPlayerToPoint(_lastGoodSpawn, _lastGoodYaw);
    }

    private bool TravelTo(string? cellKey, string doorKey, Transform3D landing)
    {
        if (cellKey is null || _cellRoot is null || _cellRoot == this || _player is null) return false;
        return _host.Travel.SwapCell(_loader.FindTravelCell(cellKey), doorKey, landing, this);
    }

    private void SwapCell(string path, string doorKey, Transform3D landing)
    {
        var old = _cellRoot!;
        var player = _player!;
        using (var probe = GD.Load<PackedScene>(path))
        {
            if (probe is null)
            {
                GD.PrintErr($"[PlayCell] Could not load {path}; staying in the current cell.");
                PlayTravelHost.CompleteArrival(false);
                return;
            }
        }
        var inCell = player.GetParent() == old;
        _pendingTeleportEvent = false;
        PlayHost.DepartCell(this, old, player, _audio, this);
        var root = _loader.LoadPlayCell(path, CellScenePath);
        _cellRoot = root;
        NavTileBaker.EnsureFor(this)?.ResetForTransition(CurrentCellKey());
        if (inCell) player.Reparent(root, true);
        EngineLiveState.Readiness.Pending(Subsystem.Nav);
        ReportNav(NavService.AttachCell(root, ScenePathOf(root)), ScenePathOf(root));
        PlayCellSceneSession.BindCellEffects(root);
        LeveledSpawnHost.PlayerInCell(this, root);
        PlayHost.SpawnCellActors(root, restore: true);
        ResolvePapyrus(PlayCellSceneSession.HasActiveRecords)?.AttachCell(ScenePathOf(root), root);
        PlayHost.NotifyCell3DLoaded(this, root);
        _audio = PlayCellSceneSession.AttachAudio(this, root, player);
        _bounds = PlayCellSpawnSearch.BoundsOf(root);
        if (string.IsNullOrEmpty(doorKey))
        {
            TeleportPlayerToPoint(landing.Origin + Vector3.Up * 0.05f, (float)landing.Basis.GetEuler().Y);
            RaiseTeleportFor(player);
            GD.Print($"[PlayCell] travelled to {path} at {landing.Origin}.");
            return;
        }
        if (GetTree() is { } tree && PlayCellSceneSession.TryDoorLanding(tree, doorKey, landing, out var doorOrigin, out var doorYaw, out var doorName))
        {
            TeleportPlayerToPoint(doorOrigin, doorYaw);
            RaiseTeleportFor(player);
            GD.Print($"[PlayCell] travelled to {path} through door {doorName}.");
            return;
        }
        GD.Print($"[PlayCell] travelled to {path}; destination door {doorKey} not found, using the spawn search.");
        player.ProcessMode = ProcessModeEnum.Disabled;
        SpawnPoint = Vector3.Zero;
        _hasSpawn = false;
        _placed = false;
        _pendingTeleportEvent = true;
        _settleFrame = 0;
    }
}
