using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.MainMenuFlow;

namespace OpenCommonwealth;

public partial class PrewarSanctuary : Node3D, IPlaySaveHost, IPlayRecordHost, IPlayTravelHost, IPlayInteriorHost, IPlayStartupHost, IPlayHostIdentity
{
    string IPlayHostIdentity.HostSceneName => nameof(PrewarSanctuary);
    void IPlayStartupHost.FinishStartup() => FinishStartup();
    void IPlayStartupHost.FailStartup(string reason) => FailStartup(reason);
    void IPlayInteriorHost.AttachInteriorCell(string scenePath, Node cell) => PlayHost.RuntimeOf(this)?.AttachCell(scenePath, cell);
    void IPlayTravelHost.EnterInterior(TravelStep step, Transform3D landing) => EnterInterior(step, landing);
    void IPlayTravelHost.ReturnToExterior(Transform3D landing) => ReturnToExterior(landing);
    bool IPlaySaveHost.Save(string slot) => SaveNow(slot);
    bool IPlaySaveHost.SaveAtBed(string slot) => SaveAtBedNow(slot);
    bool IPlaySaveHost.Load(string slot) => LoadNow(slot);
    void IPlaySaveHost.Autosave() => AutosaveNow();
    void IPlayRecordHost.FinishRecords(Exception? error) => FinishRecords(error);

    private const float FallLimit = 200f;
    private const double OpeningBakeTimeoutSeconds = 90.0;
    private const double OpeningSettleTimeoutSeconds = 5.0;

    private string ManifestPath => AssetCachePaths.Resolve($"worldspaces/{_target.WorldspaceName}/worldspace.json");
    private bool IsCompiled => IsCompiledWorld(_target.WorldspaceName);

    internal static bool IsCompiledWorld(string worldspace) =>
        WorldspacePackLayout.HasManifest(ProjectSettings.GlobalizePath(AssetCachePaths.Root), worldspace);

    public static bool IsLoadingOverlayVisible { get; private set; }
    public static event Action? LoadingOverlayHidden;

    public bool Placed { get; private set; }
    public Vector3 StartPoint { get; private set; }
    public string? PlacementFailure { get; private set; }
    public bool StartupPending => _startup != null || _papyrus?.Initialization.State == StartupState.Pending;

    private WorldspaceStreamer _streamer = null!;
    private PlayerController _player = null!;
    private CanvasLayer _loading = null!;
    private SceneTree? _tree;
    private float _yaw;
    private NewGameStartTarget _target = null!;
    private bool _savedStart;
    private bool _recordsRequested, _awaitingRecords;
    private string? _recordFailure;
    private Vector3 _heldAt;
    private bool _revealed, _revealing;
    private bool _openingSimulationActive;
    private Tween? _revealTween;
    private bool _loadingAudioMuted;
    private bool _suppressedFallback3D;
    private Window? _suppressedFallbackRoot;
    private double _revealElapsed;
    private double _openingBakeWaited;
    private double _openingSettleWaited;
    private int _streamerExpansionStage;
    private int _lastPendingBakeStatus = -1;
    private int? _hudHideToken;
    private UI.Hud.LoadingScreen? _loadingScreen;
    private readonly SanctuaryPlacement _placement = new();
    private readonly SanctuaryTitleLoad _title = new();
    private readonly UnifiedPlayRuntimeHost _play = new(PlayHostMode.Sanctuary, "[Sanctuary]");
    private PlayHost _host => _play.Host;
    private StartupEnvironment? _startup => _host.Startup;
    private PapyrusRuntime? _papyrus => _host.Papyrus;
    private LimitedModeBanner _banner = null!;
    private PlayCellTravelHelper _travel => _host.Travel;

    public override void _EnterTree()
    {
        base._EnterTree();
        SanctuaryPlacement.ConfigurePlayerOnEnterTree(this);
    }

    public override void _Notification(int what) => _host.Notified(what);

    private bool CanSave => SaveGate.SanctuaryCanSave(Placed, _startup is not null, PlacementFailure)
        && !_title.Leaving
        && !_travel.Traveling
        && !SanctuaryTitleLoad.TitleLoadArmed;

    private bool SaveNow(string slot) => SaveGate.SanctuarySave(CanSave, s => _play.SaveSlotTo(this, true, s), slot);

    private bool SaveAtBedNow(string slot) => SaveGate.SanctuarySave(CanSave, s => _play.SaveAtBedSlotTo(this, true, s), slot);

    private bool LoadNow(string slot) => SaveGate.SanctuaryLoad(CanSave, s => _play.LoadSlot(this, true, _streamer, s), slot);

    private void AutosaveNow()
    {
        if (CanSave) _play.Autosave(this, _streamer);
    }

    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Quoteleft } && _play.ToggleConsole(this))
            GetViewport().SetInputAsHandled();
    }
    public override void _UnhandledInput(InputEvent @event) => _host.QuickKeys(@event);

    public override void _Ready()
    {
        base._Ready();
        if (AwaitRecords()) return;

        var start = _recordFailure is { } failure
            ? new SceneStart(null, failure)
            : SceneStartGate.Resolve(SanctuaryTitleLoad.PendingSlot(), SanctuaryTitleLoad.SavedSceneStart, NewGameSceneStart,
                warning => GD.PushWarning($"[Sanctuary] {warning}"));
        _player = GetNode<PlayerController>("Player");
        _loading = GetNode<CanvasLayer>("Loading");
        if (start.Target is not { Spawn: not null } target)
        {
            FailUnresolvedStart(start.Refusal ?? "the start target has no position");
            return;
        }
        _target = target;
        _savedStart = start.FromSave;
        if (!IsCompiled)
        {
            SanctuaryPlacement.HandleUncompiled(this, _title, ManifestPath);
            return;
        }

        UnifiedPlayRuntimeHost.AdoptPlayer(_player);
        IsLoadingOverlayVisible = true;
        SetStart(target.Spawn);

        _tree = GetTree();
        _tree.NodeAdded += DisableCollision;

        SanctuaryPlacement.AttachDoors(this, _player);
        _host.SetUpTravel(this, _player);
        _host.RegisterExteriorRelocator(this, RelocateExterior);

        _streamer = new WorldspaceStreamer
        {
            Name = "WorldspaceStreamer",
            ManifestPath = ManifestPath,
            TargetPath = new NodePath("../Player"),
            FullRadius = 2,
            StartCellOnly = true,
            DeferExteriorLayers = true,
            MaxInflight = 2,
            LoadingMode = true,
        };
        AddChild(_streamer);
        _placement.StartClock();

        PlayTravelHost.RegisterSeamlessDoorIntercept(this, InterceptSeamlessDoor);
        PlayHost.BindWorldspace(this, _streamer.ManifestPath);
        _banner = _host.Begin(this, "Sanctuary", refuseStale: true);
        PauseLoadingSimulation();
        SyncStartupHudSuppression();
        SyncLoadingScreen();
        _host.StartRecords(_streamer, this);
    }

    private bool AwaitRecords()
    {
        if (GameLoader.ActiveRecords is not null || _recordsRequested) return false;
        _recordsRequested = _awaitingRecords = true;
        _player = GetNode<PlayerController>("Player");
        _player.ProcessMode = ProcessModeEnum.Disabled;
        _loading = GetNode<CanvasLayer>("Loading");
        IsLoadingOverlayVisible = true;
        _host.BeginRecords();
        SyncLoadingScreen();
        return true;
    }

    private void ContinueAwaitingRecords(double delta)
    {
        if (!_host.TryFinishRecords(delta, out var error)) return;
        _awaitingRecords = false;
        if (error is not null)
        {
            RecordEnvironmentStatus.Failed(error);
            _recordFailure = $"game records could not be loaded: {error.Message}";
        }
        _Ready();
    }

    private static SceneStart NewGameSceneStart()
    {
        var target = NewGameRuntimeService.ResolveStartTarget();
        return new SceneStart(target, target.Spawn is null
            ? NewGameRuntimeService.BlockedReason(NewGameRuntimeService.ResolveStart())
            : null);
    }

    private void FailUnresolvedStart(string reason)
    {
        SetProcess(false);
        SetPhysicsProcess(false);
        if (SanctuaryTitleLoad.PendingSlot() is { } slot)
        {
            GD.PrintErr($"[Sanctuary] {reason}");
            _title.ReturnToTitle(this, slot, reason);
            return;
        }
        FailStartup(reason);
        EndLoadingScreen();
        SyncFallback3DSuppression(false);
    }

    public override void _Process(double delta)
    {
        if (_awaitingRecords)
        {
            ContinueAwaitingRecords(delta);
            return;
        }

        if (!_revealing && !_revealed && PlacementFailure is null)
        {
            SyncStartupHudSuppression();
            if (!_openingSimulationActive && _papyrus is { WorldSimulationPaused: false } rt)
                rt.WorldSimulationPaused = true;
        }
        if (_revealing && !_revealed)
        {
            _revealElapsed += delta;
            if (_revealElapsed >= 1.5) CompleteReveal();
        }
        SyncLoadingScreen();
        _host.ContinueRecords(delta);
        if (_banner.Update(RecordEnvironmentStatus.Failure, _streamer.DataVerdict) is { } refusal) Refuse(refusal);
        if (SanctuaryTitleLoad.PendingSlot() is { } pending) ResumeTitleLoad(delta, pending);
    }

    private void SyncLoadingScreen()
    {
        if (_revealing || _revealed || PlacementFailure is not null)
        {
            EndLoadingScreen();
            SyncFallback3DSuppression(false);
            return;
        }
        if (GameUI.Current?.Loading is not { } screen)
        {
            SyncFallback3DSuppression(true);
            return;
        }
        if (!screen.Model.IsVisible) screen.Begin(null);
        SyncFallback3DSuppression(false);
        _loadingScreen = screen;
        _loading.Visible = !screen.HasArt;
    }

    private void SyncFallback3DSuppression(bool suppress)
    {
        if (_suppressedFallback3D == suppress) return;
        if (suppress)
        {
            if (GetTree()?.Root is not { } root || !GodotObject.IsInstanceValid(root)) return;
            _suppressedFallback3D = true;
            _suppressedFallbackRoot = root;
            UI.Hud.LoadingScreen.SetRoot3DSuppression(root, true);
            return;
        }
        var target = _suppressedFallbackRoot ?? GetTree()?.Root;
        _suppressedFallback3D = false;
        _suppressedFallbackRoot = null;
        UI.Hud.LoadingScreen.SetRoot3DSuppression(target, false);
    }

    private void EndLoadingScreen()
    {
        if (_loadingScreen is not { } screen) return;
        _loadingScreen = null;
        if (GodotObject.IsInstanceValid(screen)) screen.CancelImmediate();
        if (IsInstanceValid(_loading)) _loading.Visible = !_revealed;
    }

    private void ResumeTitleLoad(double delta, string slot) =>
        _title.ResumeTitleSlot(this, delta, slot, PlacementFailure, Placed && _startup is null, (id, directory) =>
        {
            _play.SaveDirectory = directory;
            return LoadNow(id);
        }, () =>
        {
            _host.SkipOpening();
            Reveal();
        });

    private void Refuse(string refusal)
    {
        IsLoadingOverlayVisible = false;
        UI.Bootstrap.NewGamePreloadSession.Clear();
        AbortReveal();
        ReleaseStartupHudSuppression();
        ResumeLoadingSimulation();
        PlacementFailure = SanctuaryPlacement.Refuse(refusal, _streamer, _loading, this, _player);
    }

    private void FinishRecords(System.Exception? error) =>
        _host.ResolveRecords(error, accepted: () => { MoveStartToMarker(); EnsurePrewarPlayerRig(); });

    private void MoveStartToMarker()
    {
        var key = RadicleFormLookup.QuestStartMarker(_target.OpeningQuestKey)
            ?? (_target.SpawnMarkerKey is { Length: > 0 } fallback ? fallback : null);
        if (key is null) return;
        if (RadicleFormLookup.PlacementWithCell(key) is not { IsInterior: not true } marker)
        {
            GD.PushWarning($"[Sanctuary] start marker {key} was not read or is in an interior; keeping the target's start.");
            return;
        }
        SetStart(new NewGameSpawn(marker.X, marker.Y, marker.Z, marker.Heading));
        GD.Print($"[Sanctuary] start read from marker {key}.");
    }

    private void SetStart(NewGameSpawn spawn)
    {
        StartPoint = new Vector3(spawn.X, spawn.Z, -spawn.Y) * WorldScale.Fo4ToGodot;
        _yaw = -spawn.Heading;
        _player.Rotation = new Vector3(0, _yaw, 0);
        _player.GlobalPosition = StartPoint + Vector3.Up * 3;
        _heldAt = _player.GlobalPosition;
    }

    private void AdoptScriptMove()
    {
        _yaw = (float)_player.Rotation.Y;
        if (_player.GlobalPosition.IsEqualApprox(_heldAt)) return;
        StartPoint = _heldAt = _player.GlobalPosition;
    }

    private void EnsurePrewarPlayerRig() => PlayHost.EnsurePlayerRig(_player, prewar: true);

    public override void _ExitTree()
    {
        IsLoadingOverlayVisible = false;
        AbortReveal();
        EndLoadingScreen();
        SyncFallback3DSuppression(false);
        ReleaseStartupHudSuppression();
        ResumeLoadingSimulation();
        _placement.ClearStagedPlacement();
        _host.Leave(this, abandonTitleLoad: true, forgetPapyrus: false);
        if (_tree != null && GodotObject.IsInstanceValid(_tree)) _tree.NodeAdded -= DisableCollision;
        _tree = null;
        base._ExitTree();
    }

    internal static void DisableCollision(Node node) => ReferenceEnable.DisableBodiesForDisabledNode(node);

    private void EnterInterior(TravelStep step, Transform3D landing) => _play.EnterInterior(this, _streamer, _player, step, landing);

    private void ReturnToExterior(Transform3D landing) => _play.ReturnToExterior(this, _streamer, _player, landing);

    private bool InterceptSeamlessDoor(Node3D door, string? cellKey) =>
        _streamer != null && IsInstanceValid(_streamer) && _streamer.SeamlessPrestreamer.TryInterceptDoorActivation(door, cellKey);

    internal void CancelPendingFallRecovery() =>
        _placement.CancelFallRecovery(_revealed ? _loading : null, _streamer, _revealed ? _player : null);

    private bool RelocateExterior(Transform3D landing)
    {
        if (!Placed || !IsInstanceValid(_player) || _travel.Traveling || _travel.InInterior) return false;
        _placement.CancelFallRecovery(_loading);
        _travel.CaptureAnchor(_player);
        _play.ArrivalFellBack = false;
        _travel.Traveling = true;
        _travel.BeginArrival(_player, _streamer, landing.Origin, (float)landing.Basis.GetEuler().Y, exterior: true);
        return true;
    }

    private void TickArrival()
    {
        if (!_travel.SettleDue()) return;
        var point = _travel.Arrival;
        bool grounded = false;
        if (_travel.ArrivalIsExterior)
        {
            if (_travel.ProbeArrival(this, _player, _streamer) is not { } probe) return;
            var (decision, resident, ground, cell, waited) = probe;
            bool anchorHere = Services.Worldspace.WorldGrid.ToGrid(_travel.Anchor) == cell;
            var anchorGround = ground is null && anchorHere ? PlayCellTravelHelper.GroundNear(this, _player, _travel.Anchor) : null;
            if (!ArrivalGate.ShouldReleasePlayer(decision, resident, ground is not null, anchorGround is not null))
            {
                HandleFailedExteriorArrival(waited, resident, ground is not null, anchorGround is not null);
                return;
            }
            if (decision == ArrivalDecision.GiveUp)
                GD.PushWarning(resident
                    ? $"[Sanctuary] timed out waiting for ground under the landing at {_travel.Arrival}; using the best available floor hit."
                    : $"[Sanctuary] timed out waiting for the exterior cell at {_travel.Arrival} to stream in; using the best available floor hit.");
            point = (ground ?? anchorGround)!.Value;
            grounded = true;
            if (ground is null && anchorGround is not null) _travel.ArrivalYaw = _travel.AnchorYaw;
            _streamer.FocusOverride = null;
            _placement.ClearRecoveryFocusOwnership();
        }
        _play.ReleasePlayer(this, _streamer, _player, point);
        if (_travel.ArrivalIsExterior)
        {
            if (grounded) _travel.CaptureAnchor(_player, grounded: true);
            else _travel.ClearAnchorGrounded();
        }
    }

    private void HandleFailedExteriorArrival(int waited, bool resident, bool landingGround, bool anchorGround)
    {
        if (_play.ArrivalFellBack)
        {
            GD.PrintErr("[Sanctuary] exterior return failed; keeping player disabled after home recovery failed.");
            PlayHost.Warned?.Invoke("Could not find safe ground. Please load an earlier save or restart.");
            PlayTravelHost.CompleteArrival(false);
            PapyrusRuntime.Find(_player)?.PlayerSession.ConsumeSkipPlayerTeleport();
            ReturnToHomeWorldForRecovery();
            _travel.Traveling = false;
            FailStartup("Could not find safe ground after exterior arrival failed.");
            return;
        }
        double terrainY = _streamer.TerrainCollisionHeightAt(_travel.Arrival.X, _travel.Arrival.Z);
        GD.PrintErr($"[Sanctuary] exterior arrival failed after {waited} frames (resident={resident}, landingGround={landingGround}, anchorGround={anchorGround}, landing={_travel.Arrival}, terrainY={terrainY:0.00}); falling back to a safe position.");
        PlayHost.Warned?.Invoke("Could not reach the destination. Waiting for a safe place to return.");
        _play.ArrivalFellBack = true;
        PlayTravelHost.CompleteArrival(false);
        PapyrusRuntime.Find(_player)?.PlayerSession.ConsumeSkipPlayerTeleport();
        if (PlayTravelHost.AwayFromHome)
        {
            ReturnToHomeWorldForRecovery();
            _travel.RetryArrivalAt(StartPoint, _yaw);
        }
        else
        {
            _travel.RetryArrivalAt(_travel.Anchor, _travel.AnchorYaw);
            _streamer.FocusOverride = _travel.Anchor;
            _placement.ClearRecoveryFocusOwnership();
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_awaitingRecords || _title.Leaving) return;
        var steps = _play.AdvanceTick(delta);
        if (!Placed)
        {
            WaitForCells(steps.Total);
            return;
        }
        if (_travel.Settling) { TickArrival(); return; }
        _play.TickExteriorAudio(this, _streamer, _player);
        if (!_revealed && !_revealing && !SanctuaryTitleLoad.TitleLoadArmed)
        {
            AdvanceOpeningHandoff(steps.Total);
            return;
        }
        if (NetSessionController.Active is { IsNetworked: true, IsAuthority: true } netAuth && IsInstanceValid(_streamer))
        {
            _streamer.MultiFocusPoints = netAuth.CellBroker.GetExteriorFocusPoints();
        }
        if (_revealed && !_host.OpeningSettled && !SanctuaryTitleLoad.TitleLoadArmed)
            _host.StartOpening(this, _target.OpeningQuestKey);
        if (_revealed)
            AdvanceStreamerExpansion();
        var away = PlayTravelHost.AwayFromHome;
        var recoveryTarget = Services.Worldspace.SanctuaryPlacementRules.SelectFallRecoveryTarget(away, _travel.AnchorGrounded);
        var safe = recoveryTarget == Services.Worldspace.FallRecoveryTarget.AwayAnchor ? _travel.Anchor : StartPoint;
        var safeYaw = recoveryTarget == Services.Worldspace.FallRecoveryTarget.AwayAnchor ? _travel.AnchorYaw : _yaw;
        var referenceY = Services.Worldspace.SanctuaryPlacementRules.FallReferenceY(recoveryTarget, _travel.Anchor.Y, StartPoint.Y, _travel.Arrival.Y);
        bool inInterior = _travel.InInterior || _streamer.SeamlessPrestreamer.Host.PlayerInteriorCell is { Length: > 0 };
        if (_placement.NeedsFallRecovery(inInterior, _travel.Traveling, _player.GlobalPosition.Y, referenceY, FallLimit))
        {
            if (recoveryTarget == Services.Worldspace.FallRecoveryTarget.ReturnHome)
            {
                ReturnToHomeWorldForRecovery();
                _placement.MarkRecoveryFocusOwned();
            }
            var outcome = _placement.RecoverFromFall(this, _streamer, _player, _loading, (safe, safeYaw), steps.Total, PlayTravelHost.AwayFromHome, out var surface);
            if (surface is { } found) StartPoint = found;
            if (outcome == Services.Worldspace.FallRecoveryOutcome.ReturnHome)
            {
                ReturnToHomeWorldForRecovery();
                _placement.MarkRecoveryFocusOwned();
            }
            else if (outcome == Services.Worldspace.FallRecoveryOutcome.Wait)
                CompanionCarry.KeepPending();
            else
                FinishFallRecovery();
        }
    }

    private void FinishFallRecovery()
    {
        CompanionCarry.Arrived(_player);
        _play.ResetExteriorAudio();
    }

    private void ReturnToHomeWorldForRecovery()
    {
        CompanionCarry.Rescue(this, true);
        if (PlayCellTravelHelper.NeedsManifestSwitch(_streamer.ManifestPath, ManifestPath))
            _streamer.ManifestPath = ManifestPath;
        PlayCellLifecycle.BindWorldspace(this, ManifestPath);
        _travel.ClearAnchorGrounded();
        _placement.ResetFallRecoveryWait();
        _streamer.FocusOverride = StartPoint;
        _placement.ClearRecoveryFocusOwnership();
    }

    private void AdvanceStreamerExpansion()
    {
        if (_travel.InInterior || _travel.Traveling) return;
        bool charGenActive = PlayerController.IsMirrorSequenceActive || PlayerController.IsAnyCharGenCameraActive;
        if (charGenActive) return;
        if (_streamerExpansionStage == 0)
        {
            _streamer.FullRadius = 1;
            _streamer.MaxInflight = 1;
            _streamer.StartCellOnly = false;
            _streamerExpansionStage = 1;
            return;
        }
        if (_streamerExpansionStage == 1)
        {
            if (!_streamer.IsStreamingSettled) return;
            _streamer.FullRadius = 2;
            _streamer.MaxInflight = 2;
            _streamerExpansionStage = 2;
            return;
        }
        if (_streamer.MaxInflight < 2)
            _streamer.MaxInflight = 2;
    }

    private void WaitForCells(double delta)
    {
        AdoptScriptMove();
        if (_startup != null) return;
        if (!_host.PassStartGate(delta)) return;
        if (!_placement.TryCheckPlacement(this, _streamer, StartPoint, delta, out bool startResident, out var hit, out int resident, out bool timedOut)) return;

        var outcome = PlacementGate.Decide(startResident, hit.Count > 0, timedOut, savedStart: _savedStart);
        if (outcome == Placement.Wait) { hit.Dispose(); return; }
        if (outcome != Placement.Place) { hit.Dispose(); FailPrewar(resident, PlacementGate.Reason(outcome)); return; }

        _placement.StagePlacement(hit, resident);
        _host.FinishStartup();
    }

    private void FinishStartup()
    {
        _placement.FinishStartup(this, _play, _streamer, _player, StartPoint, _yaw);
        _player.ForceFirstPerson();
        PlacementFailure = null;
        Placed = true;
        AttachCoOpNetworkIfActive();
        if (!SanctuaryTitleLoad.TitleLoadArmed)
            SetLoadingStatus("PREPARING OPENING SCENE");
    }

    private void AttachCoOpNetworkIfActive()
    {
        if (NetSessionController.Active is not { IsNetworked: true } net) return;
        _play.EnsureNetwork(this);
        net.SetActiveWorldRoot(this);
        EnsureCoOpPartyOverlaysMounted();
        net.SyncLocalPlayerCell(_target.WorldspaceName, null, _player.GlobalPosition, _player.Rotation.Y);
        if (net.IsAuthority && IsInstanceValid(_streamer))
        {
            _streamer.MultiFocusPoints = net.CellBroker.GetExteriorFocusPoints();
        }
        if (net.LobbyState.Phase == OpenCommonwealth.Net.Session.CoOpLobbyPhase.PostCryoCharGen)
        {
            net.NotifyLocalCharGenComplete();
        }
    }

    private void EnsureCoOpPartyOverlaysMounted()
    {
        if (GetNodeOrNull<CanvasLayer>("CoOpPartyOverlayLayer") is not null) return;
        var layer = new CanvasLayer { Name = "CoOpPartyOverlayLayer", Layer = 20 };
        var overlay = new UI.Multiplayer.CoOpPartyOverlays();
        layer.AddChild(overlay);
        AddChild(layer);
        overlay.RefreshFromSession();
    }

    private void AdvanceOpeningHandoff(double delta)
    {
        int pendingBakes = NpcPuppetSpawner.PendingBakeCount + PlayCellLifecycle.PendingRigBakeCount;
        if (pendingBakes > 0)
        {
            _openingBakeWaited += delta;
            if (_openingBakeWaited < OpeningBakeTimeoutSeconds)
            {
                if (pendingBakes != _lastPendingBakeStatus)
                {
                    _lastPendingBakeStatus = pendingBakes;
                    SetLoadingStatus($"LOADING CHARACTERS ({pendingBakes} REMAINING)");
                }
                return;
            }
            if (_lastPendingBakeStatus != -2)
            {
                _lastPendingBakeStatus = -2;
                GD.PushWarning($"[Sanctuary] timed out waiting for {pendingBakes} opening NPC bake(s) after {OpeningBakeTimeoutSeconds:0}s; continuing opening.");
            }
        }

        if (!_host.RecordsLoaded)
        {
            Reveal();
            return;
        }

        if (!_host.OpeningSettled)
        {
            _openingSimulationActive = true;
            if (_papyrus is not null)
                _papyrus.WorldSimulationPaused = false;
            SetLoadingStatus("STARTING OPENING SEQUENCE");
            _host.StartOpening(this, _target.OpeningQuestKey);
            _openingSettleWaited = 0;
            return;
        }

        _openingSettleWaited += delta;
        if (!IsOpeningSequenceReady() && _openingSettleWaited < OpeningSettleTimeoutSeconds)
            return;

        if (_openingSettleWaited >= OpeningSettleTimeoutSeconds && !IsOpeningSequenceReady())
            GD.PushWarning($"[Sanctuary] opening sequence did not enter chargen within {OpeningSettleTimeoutSeconds:0}s; revealing anyway.");

        Reveal();
    }

    private bool IsOpeningSequenceReady()
    {
        if (_papyrus is null || _papyrus.LoadFailure is not null)
            return true;
        if (_papyrus.Loading || _papyrus.Session is not { } session)
            return false;
        if (session.QuestStages.StateOf(_target.OpeningQuestKey) != QuestState.Running)
            return true;
        if (_papyrus.ChargenNatives?.InCharGen != true)
            return false;
        return session.QuestStages.QueuedFragments == 0 && _openingSettleWaited >= 0.2;
    }

    private void SetLoadingStatus(string text)
    {
        if (_loading.GetNodeOrNull<Label>("Text") is { } label)
        {
            label.Text = text;
            label.Visible = true;
        }
    }

    private void SyncStartupHudSuppression()
    {
        if (_revealed || _hudHideToken is not null) return;
        if (GameUI.Current?.Hud.State is { } hud)
            _hudHideToken = hud.PushHidden();
    }

    private void ReleaseStartupHudSuppression()
    {
        if (_hudHideToken is not { } token) return;
        GameUI.Current?.Hud.State.PopHidden(token);
        _hudHideToken = null;
    }

    private void Reveal()
    {
        if (_revealing || _revealed) return;
        _revealing = true;
        _revealElapsed = 0;
        IsLoadingOverlayVisible = false;
        EndLoadingScreen();
        SyncFallback3DSuppression(false);
        ResumeLoadingSimulation();
        if (_loading.GetNodeOrNull<Label>("Text") is { } label) label.Visible = false;
        if (_loading.GetNodeOrNull<ColorRect>("Shade") is { } shade)
        {
            _revealTween = CreateTween();
            _revealTween.TweenProperty(shade, "color:a", 0f, 1.2);
            _revealTween.Finished += CompleteReveal;
            return;
        }
        CompleteReveal();
    }

    private void AbortReveal()
    {
        if (_revealTween is { } tween && GodotObject.IsInstanceValid(tween)) tween.Kill();
        _revealTween = null;
        if (!_revealed) _revealing = false;
    }

    private void CompleteReveal()
    {
        if (_revealed || !_revealing || !GodotObject.IsInstanceValid(this)) return;
        _revealed = true;
        _revealing = false;
        IsLoadingOverlayVisible = false;
        _revealTween = null;
        if (IsInstanceValid(_loading)) _loading.Visible = false;
        ReleaseStartupHudSuppression();
        if (IsInstanceValid(_player)) _player.ProcessMode = ProcessModeEnum.Inherit;
        LoadingOverlayHidden?.Invoke();
    }

    private void PauseLoadingSimulation()
    {
        if (_papyrus is not null)
            _papyrus.WorldSimulationPaused = true;
        if (!AudioServer.IsBusMute(0))
        {
            AudioServer.SetBusMute(0, true);
            _loadingAudioMuted = true;
        }
    }

    private void ResumeLoadingSimulation()
    {
        if (_papyrus is not null)
            _papyrus.WorldSimulationPaused = false;
        if (_loadingAudioMuted)
        {
            AudioServer.SetBusMute(0, false);
            _loadingAudioMuted = false;
        }
    }

    private void FailStartup(string reason)
    {
        IsLoadingOverlayVisible = false;
        UI.Bootstrap.NewGamePreloadSession.Clear();
        AbortReveal();
        ReleaseStartupHudSuppression();
        ResumeLoadingSimulation();
        PlacementFailure = SanctuaryPlacement.FailStartup(reason, _host, _player, _loading, _streamer);
    }

    private void FailPrewar(int resident, string reason) =>
        PlacementFailure = _placement.FormatPlacementFailure(reason, resident, _streamer, PlacementFailure is null, _loading);
}
