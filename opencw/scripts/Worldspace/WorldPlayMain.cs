using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

public partial class WorldPlayMain : Node3D, IPlayStartupHost, IPlaySaveHost, IPlayRecordHost, IPlayTravelHost, IPlayInteriorHost, IPlayHostIdentity
{
    string IPlayHostIdentity.HostSceneName => nameof(WorldPlayMain);
    void IPlayInteriorHost.AttachInteriorCell(string scenePath, Node cell) => ResolvePapyrus(GameLoader.ActiveRecords is not null)?.AttachCell(scenePath, cell);
    void IPlayTravelHost.EnterInterior(TravelStep step, Transform3D landing) => EnterInterior(step, landing);
    void IPlayTravelHost.ReturnToExterior(Transform3D landing) => ReturnToExterior(landing);
    void IPlayStartupHost.FinishStartup() => FinishStartup();
    void IPlayStartupHost.FailStartup(string reason) => FailStartup(reason);
    bool IPlaySaveHost.Save(string slot) => SaveNow(slot);
    bool IPlaySaveHost.SaveAtBed(string slot) => _play.SaveAtBedSlotTo(this, CanSave, slot);
    bool IPlaySaveHost.Load(string slot) => LoadNow(slot);
    void IPlaySaveHost.Autosave() => AutosaveNow();
    void IPlayRecordHost.FinishRecords(Exception? error) => ResolveRecords(error);

    [Export] public PackedScene? PlayerScene;
    [Export] public Vector2I StartCell = new(4, -3);
    [Export] public string ManifestPath = "";
    [Export] public int SmokeFrames;
    public string ShotPath = "";

    private WorldspaceStreamer _streamer = null!;
    private readonly UnifiedPlayRuntimeHost _play = new(PlayHostMode.World, "[WorldPlay]");
    private readonly SanctuaryTitleLoad _title = new();
    private UI.Hud.LoadingScreen? _titleLoadingScreen;
    private string? _startupFailure;
    private PlayHost _host => _play.Host;
    private StartupEnvironment? _startup => _host.Startup;
    private LimitedModeBanner _banner = null!;
    private Node3D? _player;
    private bool _placed;
    private int _waited, _afterPlace;
    private ulong _nextPlaceHeartbeatMs;
    private bool _everResident;
    private Vector3 _spawn;
    private SoakConfig _soak = SoakConfig.Disabled;

    public override void _EnterTree()
    {
        ParseArgs();
        ConfigureStreamer();
        if (_travel.Interior is { } cell && IsInstanceValid(cell))
            ResolvePapyrus(GameLoader.ActiveRecords is not null)?.AttachCell(_travel.InteriorScenePath ?? cell.SceneFilePath, cell);
    }

    private static Vector3 StartSpawnFor(Vector2I cell)
    {
        var o = WorldGrid.CellOrigin(cell);
        return new Vector3((float)(o.X + WorldGrid.CellSizeGodot / 2), 300f, (float)(o.Z - WorldGrid.CellSizeGodot / 2));
    }

    private void ConfigureStreamer()
    {
        if (!_travel.StreamerParked)
        {
            _streamer = GetNode<WorldspaceStreamer>("WorldspaceStreamer");
            if (ManifestPath != "") _streamer.ManifestPath = ManifestPath;
            _streamer.StartCellOnly = true;
            _streamer.DeferExteriorLayers = true;
            _streamer.FocusOverride = StartSpawnFor(StartCell);
        }
        if (IsInstanceValid(_streamer)) _streamer.TargetPath = new NodePath("../Player");
    }

    private System.Runtime.GCLatencyMode? _savedGcLatencyMode;

    public override void _ExitTree()
    {
        if (_savedGcLatencyMode is { } prevGcMode)
        {
            try { System.Runtime.GCSettings.LatencyMode = prevGcMode; }
            catch (InvalidOperationException ex) { GD.PushWarning($"[WorldPlay] Failed to restore GC latency mode: {ex.Message}"); }
            _savedGcLatencyMode = null;
        }
        EndTitleLoadingScreen();
        _host.Leave(this, abandonTitleLoad: true, forgetPapyrus: true);
    }

    public override void _Notification(int what) => _host.Notified(what);

    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Quoteleft } && _play.ToggleConsole(this))
            GetViewport().SetInputAsHandled();
    }
    public override void _UnhandledInput(InputEvent @event) => _host.QuickKeys(@event);

    public override void _Ready()
    {
        try
        {
            var prevMode = System.Runtime.GCSettings.LatencyMode;
            if (prevMode != System.Runtime.GCLatencyMode.SustainedLowLatency)
            {
                System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
                _savedGcLatencyMode = prevMode;
            }
        }
        catch (InvalidOperationException ex)
        {
            GD.PushWarning($"[WorldPlay] Failed to enable SustainedLowLatency GC mode: {ex.Message}");
        }
        _banner = _host.Begin(this, "World");
        SharedEnvBakes.Install();
        _host.StartRecords(_streamer, this);
    }

    public override void _Process(double delta)
    {
        _host.Advance(delta, ResolvePapyrus, followNeedsLoadedRecords: true);
        _host.UpdateBanner(_streamer.DataVerdict);
        if (SanctuaryTitleLoad.PendingSlot() is { } pending)
        {
            SyncTitleLoadingScreen();
            ResumeTitleLoad(delta, pending);
        }
        else if (_titleLoadingScreen is not null)
        {
            EndTitleLoadingScreen();
        }
        if (_placed && _streamer.LoadingMode && _streamer.IsStreamingSettled)
            _streamer.LoadingMode = false;
    }

    private void SyncTitleLoadingScreen()
    {
        if (_title.Leaving || _startupFailure is not null || GameUI.Current?.Loading is not { } screen || !GodotObject.IsInstanceValid(screen))
            return;
        if (!screen.Model.IsVisible) screen.Begin(null);
        _titleLoadingScreen = screen;
    }

    private void EndTitleLoadingScreen()
    {
        if (_titleLoadingScreen is not { } screen) return;
        _titleLoadingScreen = null;
        if (GodotObject.IsInstanceValid(screen) && !_travel.Traveling) screen.CancelImmediate();
    }

    private void ResumeTitleLoad(double delta, string slot)
    {
        if (_startupFailure is not null) EndTitleLoadingScreen();
        _title.ResumeTitleSlot(this, delta, slot, _startupFailure, _placed && _startup is null, (id, directory) =>
        {
            _play.SaveDirectory = directory;
            return LoadNow(id);
        }, EndTitleLoadingScreen);
    }

    private void ResolveRecords(Exception? error) => _host.ResolveRecords(error);

    private PapyrusRuntime? ResolvePapyrus(bool create)
    {
        if (_host.FollowPapyrus(this, create) is { } current && _travel.Interior is { } cell && IsInstanceValid(cell))
        {
            var scenePath = _travel.InteriorScenePath ?? cell.SceneFilePath;
            if (!string.IsNullOrEmpty(scenePath)) current.AttachCell(scenePath, cell);
        }
        return _host.Papyrus;
    }

    private void FailStartup(string reason)
    {
        _startupFailure = reason;
        EndTitleLoadingScreen();
        _host.FailStartup(_player, $"{reason}; player remains disabled.");
        _banner.SetText($"STARTUP FAILED: {reason}. Quit and restart the game to try again.");
        _streamer.SetProcess(false);
        if (Smoking) GetTree().Quit(1);
    }

    private void FinishStartup()
    {
        _player = PlayerScene?.Instantiate<Node3D>();
        if (_player == null) { FailStartup("PlayerScene not set"); return; }
        _player.Name = "Player";
        _spawn = StartSpawnFor(StartCell);
        _player.Position = _spawn;
        _player.ProcessMode = ProcessModeEnum.Disabled;
        AddChild(_player);
        UnifiedPlayRuntimeHost.AdoptPlayer(_player);
        PlayHost.EnsurePlayerRig(_player as PlayerController, prewar: false);
        ExteriorAudioLifecycle<Node>.Start(_host.RecordsLoaded && GameLoader.ActiveRecords is not null, () => { if (_host.Papyrus is null) _host.EnsurePapyrus(this); }, () =>
        {
            _streamer.FocusOverride = null;
            _streamer.LoadingMode = true;
            _streamer.SetProcess(true);
        });
        PlayTravelHost.RegisterSeamlessDoorIntercept(this, InterceptSeamlessDoor);
        _host.SetUpTravel(this, _player as PlayerController);
        PlayHost.BindWorldspace(this, _streamer.ManifestPath);
        _host.RegisterExteriorRelocator(this, RelocateExterior);
        GD.Print($"[WorldPlay] start cell {StartCell} manifest {_streamer.ManifestPath}");
    }

    private void ParseArgs()
    {
        _soak = SoakConfig.ParseArgs(OS.GetCmdlineUserArgs());
        WorldPlaySmokeHarness.ParseArgs(ref StartCell, ref ManifestPath, ref ShotPath, ref SmokeFrames, ref TravelSmoke);
        WorkshopPowerSmoke = WorldPlaySmokeHarness.WorkshopPowerSmokeArg();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_player == null || _play.AdvanceTick(delta).Count <= 0) return;
        if (!_placed) { TryPlace(); return; }
        if (_travel.Settling) { TickArrival(); return; }
        _play.TickExteriorAudio(this, _streamer, _player);
        if (NetSessionController.Active is { IsNetworked: true, IsAuthority: true } netAuth && IsInstanceValid(_streamer))
        {
            _streamer.MultiFocusPoints = netAuth.CellBroker.GetExteriorFocusPoints();
        }
        if (TravelSmoke != "") { TravelSmokeStep(); return; }
        if (WorkshopPowerSmoke != "") { _smokeHarness.StepWorkshopPowerSmoke(ShotPath, _player, GetTree(), () => GetViewport()?.GetTexture()?.GetImage()); return; }
        if (SmokeFrames > 0 && ++_afterPlace >= SmokeFrames) FinishSmoke();
        else if (!_travel.InInterior && _player.GlobalPosition.Y < _spawn.Y - 2000f) { GD.PrintErr("[WorldPlay] player fell through; respawning."); _placed = false; _waited = 0; _player.ProcessMode = ProcessModeEnum.Disabled; }
    }

    private void TryPlace()
    {
        if (!_streamer.IsCellStillLoading(StartCell.X, StartCell.Y)) _waited++;
        bool timedOut = _waited > 60 * 120;
        bool resident = _streamer.IsCellResident(StartCell.X, StartCell.Y);
        _everResident |= resident;
        bool hasFloor = false;
        Vector3 point = _spawn;
        if (resident && GetWorld3D() is { } world)
        {
            using var query = PhysicsRayQueryParameters3D.Create(_spawn, _spawn + Vector3.Down * 1000f, PhysicsLayers.PlayerMask);
            if (_player is CollisionObject3D body && IsInstanceValid(body))
                query.Exclude = [body.GetRid()];
            using var hit = world.DirectSpaceState.IntersectRay(query);
            if (hit.Count > 0)
            {
                hasFloor = true;
                point = hit["position"].AsVector3() + Vector3.Up * 0.1f;
            }
        }
        var outcome = PlacementGate.Decide(_everResident, hasFloor, timedOut);
        if (outcome == Placement.Wait)
        {
            ulong nowMs = Time.GetTicksMsec();
            if (_nextPlaceHeartbeatMs == 0) _nextPlaceHeartbeatMs = nowMs + 15000;
            else if (nowMs >= _nextPlaceHeartbeatMs)
            {
                _nextPlaceHeartbeatMs = nowMs + 15000;
                GD.Print($"[WorldPlay] waiting for start cell {StartCell} (resident={_streamer.ResidentCount}, queued={_streamer.QueuedCount}, inflight={_streamer.InflightCount}, {_streamer.DescribeOldestLoad()})");
            }
            return;
        }
        if (outcome != Placement.Place)
        {
            if (_travel.Traveling)
            {
                PapyrusRuntime.Find(_player)?.PlayerSession.ConsumeSkipPlayerTeleport();
                GD.PushWarning($"[WorldPlay] starting-cell travel recovery timed out ({PlacementGate.Reason(outcome)}); releasing player at spawn {_spawn}.");
                _placed = true;
                _streamer.FocusOverride = null;
                _travel.ArrivalYaw = 0f;
                ReleasePlayer(_spawn);
                return;
            }
            if (TryReturnTitleOnPlacementFailure(outcome)) return;
            FailPlayStart($"{PlacementGate.Reason(outcome)} (cell {StartCell}, spawn {_spawn}, ray 1000 m down on the player mask, queued={_streamer.QueuedCount} inflight={_streamer.InflightCount}, {_streamer.DescribeOldestLoad()})");
            return;
        }
        _placed = true;
        if (_travel.Traveling)
        {
            _streamer.FocusOverride = null;
            _travel.ArrivalYaw = 0f;
            if (IsInstanceValid(_player!)) PapyrusRuntime.Find(_player!)?.PlayerSession.ConsumeSkipPlayerTeleport();
            ReleasePlayer(point);
        }
        else
        {
            _streamer.StartCellOnly = false;
            _streamer.LoadingMode = false;
            PlayHost.TeleportPlayer(_player!, point, 0f);
            _player!.ProcessMode = ProcessModeEnum.Inherit;
            if (_soak.Enabled && GetNodeOrNull<WorldPlaySoakDriver>(WorldPlaySoakDriver.DriverNodeName) is null)
                AddChild(new WorldPlaySoakDriver(_soak, _player, _streamer, point));
        }
        _play.AttachExteriorAudio(this, _streamer, StartCell, _player!);
        AttachCoOpNetworkIfActive(point);
        GD.Print($"[WorldPlay] placed player at {point}; resident={_streamer.ResidentCount} failed={_streamer.FailedCellLoads.Count}");
    }

    private void AttachCoOpNetworkIfActive(Vector3 spawnPoint)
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
        net.SyncLocalPlayerCell("Commonwealth", null, spawnPoint, _player?.Rotation.Y ?? 0.0);
        if (net.IsAuthority && IsInstanceValid(_streamer))
        {
            _streamer.MultiFocusPoints = net.CellBroker.GetExteriorFocusPoints();
        }
        if (net.LobbyState.Phase == OpenCommonwealth.Net.Session.CoOpLobbyPhase.PostCryoCharGen)
        {
            net.NotifyLocalCharGenComplete();
        }
    }

    private void FinishSmoke()
    {
        bool ok = _player!.GlobalPosition.Y > _spawn.Y - 2000f && _streamer.FailedCellLoads.Count == 0;
        GD.Print($"[WorldPlay] SMOKE {(!ok ? "FAIL" : RecordEnvironmentStatus.Limited ? "PASS-LIMITED" : "PASS")} frames={SmokeFrames} player={_player.GlobalPosition} resident={_streamer.ResidentCount} failed={_streamer.FailedCellLoads.Count} records={RecordEnvironmentStatus.Label}");
        if (ShotPath != "")
        {
            using var shotImage = GetViewport()?.GetTexture()?.GetImage();
            GD.Print($"[WorldPlay] shot {ShotPath}: {shotImage?.SavePng(ShotPath)}");
        }
        QuitProcess(ok ? 0 : 1);
    }

    private void FailPlayStart(string why)
    {
        PapyrusRuntime.Find(_player)?.PlayerSession.ConsumeSkipPlayerTeleport();
        GD.PrintErr($"[WorldPlay] SMOKE FAIL: {why}; resident={_streamer.ResidentCount} failed={_streamer.FailedCellLoads.Count}");
        QuitProcess(1);
    }

    private void QuitProcess(int exitCode)
    {
        if (GetTree() is { } tree)
        {
            tree.Quit(exitCode);
            return;
        }
        GD.PrintErr($"[WorldPlay] scene tree unavailable; exiting the process with code {exitCode}.");
        System.Environment.Exit(exitCode);
    }

    public string TravelSmoke = "";
    public string WorkshopPowerSmoke = "";

    private bool Smoking => SmokeFrames > 0 || !string.IsNullOrEmpty(TravelSmoke) || WorkshopPowerSmoke != "" || _soak.Enabled;
    private readonly WorldPlaySmokeHarness _smokeHarness = new();

    private PlayCellTravelHelper _travel => _host.Travel;

    private bool CanSave => _placed && _startup is null && !_travel.Traveling && !_title.Leaving && !SanctuaryTitleLoad.TitleLoadArmed;

    private bool TryReturnTitleOnPlacementFailure(Placement outcome)
    {
        if (_title.Leaving) return true;
        if (Smoking) return false;
        if (SanctuaryTitleLoad.PendingSlot() is not { } pendingSlot) return false;
        SetPhysicsProcess(false);
        EndTitleLoadingScreen();
        _title.ReturnToTitle(this, pendingSlot, PlacementGate.Reason(outcome));
        return true;
    }

    private bool RelocateExterior(Transform3D landing)
    {
        if (_player is null || !IsInstanceValid(_player) || _travel.Traveling || _travel.InInterior) return false;
        _travel.CaptureAnchor(_player);
        _play.ArrivalFellBack = false;
        _travel.Traveling = true;
        _travel.BeginArrival(_player, _streamer, landing.Origin, (float)landing.Basis.GetEuler().Y, exterior: true);
        return true;
    }

    private bool SaveNow(string slot) => _play.SaveSlotTo(this, CanSave, slot);

    private bool LoadNow(string slot) => _play.LoadSlot(this, CanSave, _streamer, slot);

    private void AutosaveNow()
    {
        if (CanSave) _play.Autosave(this, _streamer);
    }

    private void OnDoorTravel(Node3D door, string? cellKey, Transform3D landing) => _travel.DoorTravel(this, door, cellKey, landing);

    private bool InterceptSeamlessDoor(Node3D door, string? cellKey) =>
        _streamer != null && IsInstanceValid(_streamer) && _streamer.SeamlessPrestreamer.TryInterceptDoorActivation(door, cellKey);

    private void EnterInterior(TravelStep step, Transform3D landing) => _play.EnterInterior(this, _streamer, _player!, step, landing);

    private void ReturnToExterior(Transform3D landing)
    {
        if (!_travel.InInterior) _travel.CaptureAnchor(_player!);
        _play.ReturnToExterior(this, _streamer, _player!, landing);
    }

    private void TickArrival()
    {
        if (!_travel.SettleDue()) return;
        var point = _travel.Arrival;
        if (_travel.ArrivalIsExterior)
        {
            if (_travel.ProbeArrival(this, _player!, _streamer) is not { } probe) return;
            var (decision, resident, ground, cell, waited) = probe;
            bool anchorHere = Services.Worldspace.WorldGrid.ToGrid(_travel.Anchor) == cell;
            var anchorGround = ground is null && anchorHere ? PlayCellTravelHelper.GroundNear(this, _player!, _travel.Anchor) : null;
            if (!ArrivalGate.ShouldReleasePlayer(decision, resident, ground is not null, anchorGround is not null))
            {
                if (_play.ArrivalFellBack)
                {
                    GD.PrintErr("[WorldPlay] exterior return failed; recovering at the starting cell.");
                    PlayHost.Warned?.Invoke("Could not find safe ground. Returning to the starting area.");
                    _streamer.FocusOverride = _spawn;
                    _placed = false;
                    _waited = 0;
                    _everResident = false;
                    return;
                }
                GD.PrintErr($"[WorldPlay] exterior arrival failed after {waited} frames (resident={resident}, landingGround={ground is not null}, anchorGround={anchorGround is not null}); falling back to the pre-travel position.");
                PlayHost.Warned?.Invoke("Could not reach the destination. Waiting for a safe place to return.");
                _play.ArrivalFellBack = true;
                PlayTravelHost.CompleteArrival(false);
                PapyrusRuntime.Find(_player)?.PlayerSession.ConsumeSkipPlayerTeleport();
                _travel.RetryArrivalAt(_travel.Anchor, _travel.AnchorYaw);
                _streamer.FocusOverride = _travel.Anchor;
                return;
            }
            if (decision == ArrivalDecision.GiveUp)
                GD.PushWarning(resident
                    ? $"[WorldPlay] timed out waiting for ground under the landing at {_travel.Arrival}; using the best available floor hit."
                    : $"[WorldPlay] timed out waiting for the exterior cell at {_travel.Arrival} to stream in; using the best available floor hit.");
            point = (ground ?? anchorGround)!.Value;
            if (ground is null && anchorGround is not null) _travel.ArrivalYaw = _travel.AnchorYaw;
            _streamer.FocusOverride = null;
        }
        ReleasePlayer(point);
    }

    private void ReleasePlayer(Vector3 point) => _play.ReleasePlayer(this, _streamer, _player!, point);

    private void TravelSmokeStep() =>
        _smokeHarness.StepTravelSmoke(TravelSmoke, _travel, _player!, _streamer, GetTree(), OnDoorTravel);
}
