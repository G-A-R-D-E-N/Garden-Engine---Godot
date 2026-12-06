using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.MainMenu;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Worldspace;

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
    bool IPlaySaveHost.Load(string slot) => LoadNow(slot);
    void IPlaySaveHost.Autosave() => AutosaveNow();
    void IPlayRecordHost.FinishRecords(Exception? error) => FinishRecords(error);

    private const string FallbackScene = "res://scenes/dev/playercontrollertest.tscn";
    private const int MinResidentCells = 9;
    private const double SettleSeconds = 1.0;
    private const double GiveUpSeconds = 90.0;
    private const float FallLimit = 200f;
    private const double TitleLoadGiveUpSeconds = 120.0;

    public static string ManifestPath => AssetCachePaths.Resolve($"worldspaces/{NewGameRuntimeService.ResolveStartTarget().WorldspaceName}/worldspace.json");
    public static bool IsCompiled => System.IO.File.Exists(ProjectSettings.GlobalizePath(ManifestPath));

    public bool Placed { get; private set; }
    public Vector3 Start { get; private set; }
    public string? PlacementFailure { get; private set; }
    public bool StartupPending => _startup != null || _papyrus?.Initialization.State == StartupState.Pending;

    private WorldspaceStreamer _streamer = null!;
    private PlayerController _player = null!;
    private CanvasLayer _loading = null!;
    private SceneTree? _tree;
    private float _yaw;
    private double _waited;
    private readonly System.Diagnostics.Stopwatch _loadWallClock = new();
    private double _stable;
    private int _lastResident = -1;
    private bool _fallRecoveryRefused;
    private NewGameStartTarget _target = null!;
    private bool _leaving;
    private Godot.Collections.Dictionary _placeHit = [];
    private int _placeResident;
    private double _titleLoadWait;
    private readonly UnifiedPlayRuntimeHost _play = new(PlayHostMode.Sanctuary, "[Sanctuary]");
    private PlayHost _host => _play.Host;
    private StartupEnvironment? _startup => _host.Startup;
    private PapyrusRuntime? _papyrus => _host.Papyrus;
    private LimitedModeBanner _banner = null!;
    private PlayCellTravelHelper _travel => _host.Travel;

    public override void _EnterTree()
    {
        var prewar = PlayerRigBakerMain.PrewarOutput("male");
        if (GetNodeOrNull<PlayerController>("Player") is { } player)
        {
            player.ProcessMode = ProcessModeEnum.Disabled;
            if (ResourceLoader.Exists(prewar)) player.CharacterModelPath = prewar;
        }
    }

    public override void _Notification(int what) => _host.Notified(what);

    private bool CanSave => SaveGate.SanctuaryCanSave(Placed, _startup is not null, PlacementFailure)
        && !_leaving
        && !_travel.Traveling
        && !TitleLoadHandoff.IsArmed;

    private bool SaveNow(string slot) => SaveGate.SanctuarySave(CanSave, s => _play.Save(this, true, s), slot);

    private bool LoadNow(string slot) => SaveGate.SanctuaryLoad(CanSave, s => _play.Load(this, true, _streamer, s), slot);

    private void AutosaveNow()
    {
        if (CanSave) _play.Autosave(this, _streamer);
    }

    public override void _UnhandledInput(InputEvent @event) => _host.QuickKeys(@event);

    public override void _Ready()
    {
        if (!IsCompiled)
        {
            if (TitleLoadHandoff.Poll(TitleLoadReadiness.Loading, (_, _) => false, out var slot) == TitleLoadPoll.Waiting)
            {
                SetProcess(false);
                SetPhysicsProcess(false);
                ReturnToTitle(slot!, "the pre-war Sanctuary is not compiled");
                return;
            }
            GD.PushWarning($"Pre-war Sanctuary is not compiled ({ManifestPath}); loading the test level instead.");
            LimitedModeBanner.ShowOnRoot(GetTree(), "TEST LEVEL: the pre-war Sanctuary is not compiled, so this is not the game.", this);
            SetProcess(false);
            GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, FallbackScene);
            SetPhysicsProcess(false);
            return;
        }

        _target = NewGameRuntimeService.ResolveStartTarget();
        _player = GetNode<PlayerController>("Player");
        UnifiedPlayRuntimeHost.AdoptPlayer(_player);
        _loading = GetNode<CanvasLayer>("Loading");
        SetStart(_target.Spawn);

        _tree = GetTree();
        _tree.NodeAdded += DisableCollision;

        var doors = new DoorToggle { Name = "DoorToggle" };
        AddChild(doors);
        doors.Bind(_player.GetNode<PlayerInteraction>("Interaction"));
        _host.SetUpTravel(this, _player);

        _streamer = new WorldspaceStreamer
        {
            Name = "WorldspaceStreamer",
            ManifestPath = ManifestPath,
            TargetPath = new NodePath("../Player"),
            FullRadius = 2,
            LoadingMode = true,
        };
        AddChild(_streamer);
        _loadWallClock.Restart();

        PlayHost.BindWorldspace(this, _streamer.ManifestPath);
        _banner = _host.Begin(this, "Sanctuary", refuseStale: true);
        _host.StartRecords(_streamer, this);
    }

    public override void _Process(double delta)
    {
        _host.ContinueRecords(delta);
        if (_banner.Update(RecordEnvironmentStatus.Failure, _streamer.DataVerdict) is { } refusal) Refuse(refusal);
        ResumeTitleLoad(delta);
    }

    private void ResumeTitleLoad(double delta)
    {
        if (TitleLoadHandoff.Poll(TitleLoadReadiness.Loading, (_, _) => false, out var pending) != TitleLoadPoll.Waiting) return;
        var slot = pending!;
        if (PlacementFailure is { } failure)
        {
            ReturnToTitle(slot, failure);
            return;
        }
        if (!Placed || _startup is not null) return;
        bool scriptsLoading = PlayHost.RuntimeOf(this) is { Loading: true };
        if (scriptsLoading) _titleLoadWait += delta;
        var wait = TitleLoad.WaitForScripts(scriptsLoading, _titleLoadWait, TitleLoadGiveUpSeconds);
        if (wait == ScriptWait.Waiting) return;
        if (wait == ScriptWait.TimedOut)
        {
            ReturnToTitle(slot, "scripts did not finish loading");
            return;
        }
        var result = TitleLoadHandoff.Poll(TitleLoadReadiness.Ready, (id, directory) =>
        {
            _play.SaveDirectory = directory;
            return LoadNow(id);
        }, out _);
        if (result != TitleLoadPoll.Applied)
        {
            ReturnToTitle(slot, "the save was refused (the log has the reason)");
            return;
        }
        _host.SkipOpening();
        GD.Print($"[Sanctuary] loaded {slot} from the title menu.");
        Reveal();
    }

    private void ReturnToTitle(string slot, string reason)
    {
        _leaving = true;
        TitleLoadHandoff.Clear();
        GD.PrintErr($"[Sanctuary] could not load {slot} from the title menu: {reason}");
        TitleLoad.Current.Refuse(slot, reason);
        GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, ProjectSettings.GetSetting("application/run/main_scene").AsString());
    }

    private void Refuse(string refusal)
    {
        PlacementFailure = refusal;
        GD.PrintErr($"[Sanctuary] {refusal}");
        _streamer.SetProcess(false);
        _loading.Visible = true;
        _loading.GetNode<Label>("Text").Text = refusal;
        SetPhysicsProcess(false);
        if (_player is not null) _player.ProcessMode = ProcessModeEnum.Disabled;
    }

    private void FinishRecords(System.Exception? error) =>
        _host.ResolveRecords(error, accepted: () => { MoveStartToMarker(); EnsurePrewarPlayerRig(); });

    private void MoveStartToMarker()
    {
        if (_target.SpawnMarkerKey is not { } key) return;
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
        Start = new Vector3(spawn.X, spawn.Z, -spawn.Y) * WorldScale.Fo4ToGodot;
        _yaw = -spawn.Heading;
        _player.GlobalPosition = Start + Vector3.Up * 3;
    }

    private void EnsurePrewarPlayerRig() => PlayHost.EnsurePlayerRig(_player, prewar: true);

    public override void _ExitTree()
    {
        _host.Leave(this, abandonTitleLoad: true, forgetPapyrus: false);
        if (_tree != null) _tree.NodeAdded -= DisableCollision;
    }

    internal static void DisableCollision(Node node) => ReferenceEnable.DisableBodiesForDisabledNode(node);

    private void EnterInterior(TravelStep step, Transform3D landing) => _play.EnterInterior(this, _streamer, _player, step, landing);

    private void ReturnToExterior(Transform3D landing) => _play.ReturnToExterior(this, _streamer, _player, landing);

    private void TickArrival()
    {
        if (!_travel.SettleDue()) return;
        var point = _travel.Arrival;
        if (_travel.ArrivalIsExterior)
        {
            if (_travel.ProbeArrival(this, _player, _streamer) is not { } probe) return;
            if (probe.Ground is { } ground) point = ground;
            _streamer.FocusOverride = null;
        }
        _play.ReleasePlayer(this, _streamer, _player, point);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!Placed)
        {
            WaitForCells(delta);
            return;
        }
        if (_travel.Settling) { TickArrival(); return; }
        _play.TickExteriorAudio(this, _streamer, _player);
        if (!_host.OpeningSettled && !TitleLoadHandoff.IsArmed)
            _host.StartOpening(this, _target.OpeningQuestKey);
        if (!_travel.InInterior && !_travel.Traveling && (_fallRecoveryRefused || _player.GlobalPosition.Y < Start.Y - FallLimit))
            RecoverFromFall();
    }

    private void RecoverFromFall()
    {
        var startCell = WorldGrid.ToGrid(Start);
        bool resident = _streamer.IsCellResident(startCell.X, startCell.Y);
        var query = PhysicsRayQueryParameters3D.Create(Start + Vector3.Up * 1.2f, Start + Vector3.Down * 3);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (!PlacementGate.CanRecoverFall(resident, hit.Count > 0))
        {
            if (!_fallRecoveryRefused)
            {
                GD.PrintErr("[Sanctuary] fall recovery refused: the start cell or floor is not ready; the player stays disabled.");
                _loading.GetNode<Label>("Text").Text = "RETURNING TO SAFETY\nWaiting for the start area to load.";
                _loading.Visible = true;
            }
            _fallRecoveryRefused = true;
            _player.ProcessMode = ProcessModeEnum.Disabled;
            _streamer.FocusOverride = Start;
            return;
        }
        var point = (Vector3)hit["position"];
        GD.Print("[Sanctuary] player fell out of the world, returning to the start floor.");
        _player.TeleportTo(point + Vector3.Up * 0.05f, _yaw);
        _player.ProcessMode = ProcessModeEnum.Inherit;
        _streamer.FocusOverride = null;
        _loading.Visible = false;
        _fallRecoveryRefused = false;
    }

    private void WaitForCells(double delta)
    {
        if (_startup != null) return;
        if (!_host.PassStartGate(delta)) return;
        _waited += delta;
        int resident = _streamer.ResidentCount;
        var startCell = WorldGrid.ToGrid(Start);
        bool startResident = _streamer.IsCellResident(startCell.X, startCell.Y);
        _stable = resident == _lastResident ? _stable + delta : 0;
        _lastResident = resident;

        bool settled = resident >= MinResidentCells && _stable >= SettleSeconds
            && _streamer.QueuedCount == 0 && _streamer.InflightCount == 0;
        if (!settled && _waited < GiveUpSeconds) return;

        var query = PhysicsRayQueryParameters3D.Create(Start + Vector3.Up * 1.2f, Start + Vector3.Down * 3);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        var outcome = PlacementGate.Decide(startResident, hit.Count > 0, _waited >= GiveUpSeconds);
        if (outcome == Placement.Wait) return;
        if (outcome != Placement.Place) { Fail(resident, PlacementGate.Reason(outcome)); return; }

        _placeHit = hit;
        _placeResident = resident;
        _host.FinishStartup();
    }

    private void FinishStartup()
    {
        var (hit, resident) = (_placeHit, _placeResident);
        _placeHit = [];
        var point = (Vector3)hit["position"];
        var wallSeconds = _loadWallClock.Elapsed.TotalSeconds;
        GD.Print($"[Sanctuary] {resident} cells resident after {wallSeconds:0.0}s wall ({_waited:0.0}s sim); floor found at y={point.Y:0.00} (start y={Start.Y:0.00}) on {hit["collider"].As<Node>()?.GetParent()?.Name}.");
        _player.TeleportTo(point + Vector3.Up * 0.05f, _yaw);
        _play.AttachExteriorAudio(this, _streamer, WorldGrid.ToGrid(point), _player);
        _streamer.LoadingMode = false;
        PlacementFailure = null;
        Placed = true;
        if (!TitleLoadHandoff.IsArmed) Reveal();
    }

    private void Reveal()
    {
        _player.ProcessMode = ProcessModeEnum.Inherit;
        _loading.Visible = false;
    }

    private void FailStartup(string reason)
    {
        PlacementFailure = $"{reason} Quit and restart the game to try again.";
        _host.FailStartup(_player, PlacementFailure);
        _loading.GetNode<Label>("Text").Text = $"STARTUP FAILED\n{PlacementFailure}";
        _loading.Visible = true;
    }

    private void Fail(int resident, string reason)
    {
        var first = PlacementFailure is null;
        PlacementFailure = $"{reason} ({resident} cells resident, {_streamer.QueuedCount} queued, {_streamer.InflightCount} in flight, {_loadWallClock.Elapsed.TotalSeconds:0}s wall)";
        if (first) GD.PrintErr($"[Sanctuary] PLACEMENT FAILED: {PlacementFailure}; the player stays disabled and placement keeps retrying.");
        _loading.GetNode<Label>("Text").Text = $"COULD NOT PLACE THE PLAYER\n{PlacementFailure}";
    }
}
