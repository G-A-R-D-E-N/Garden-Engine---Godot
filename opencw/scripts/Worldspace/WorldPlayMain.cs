using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

public partial class WorldPlayMain : Node3D, IPlayStartupHost, IPlaySaveHost, IPlayRecordHost, IPlayTravelHost, IPlayInteriorHost
{
    void IPlayInteriorHost.AttachInteriorCell(string scenePath, Node cell) => ResolvePapyrus(GameLoader.ActiveRecords is not null)?.AttachCell(scenePath, cell);
    void IPlayTravelHost.EnterInterior(TravelStep step, Transform3D landing) => EnterInterior(step, landing);
    void IPlayTravelHost.ReturnToExterior(Transform3D landing) => ReturnToExterior(landing);
    void IPlayStartupHost.FinishStartup() => FinishStartup();
    void IPlayStartupHost.FailStartup(string reason) => FailStartup(reason);
    bool IPlaySaveHost.Save(string slot) => SaveNow(slot);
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
    private PlayHost _host => _play.Host;
    private StartupEnvironment? _startup => _host.Startup;
    private LimitedModeBanner _banner = null!;
    private Node3D? _player;
    private bool _placed;
    private int _waited, _afterPlace;
    private bool _everResident;
    private Vector3 _spawn;

    public override void _EnterTree()
    {
        ParseArgs();
        ConfigureStreamer();
        if (_travel.Interior is { } cell && IsInstanceValid(cell))
            ResolvePapyrus(GameLoader.ActiveRecords is not null)?.AttachCell(_travel.InteriorScenePath ?? cell.SceneFilePath, cell);
    }

    private void ConfigureStreamer()
    {
        if (!_travel.StreamerParked)
        {
            _streamer = GetNode<WorldspaceStreamer>("WorldspaceStreamer");
            if (ManifestPath != "") _streamer.ManifestPath = ManifestPath;
        }
        if (IsInstanceValid(_streamer)) _streamer.TargetPath = new NodePath("../Player");
    }

    public override void _ExitTree()
    {
        _host.Leave(this, abandonTitleLoad: false, forgetPapyrus: true);
    }

    public override void _Notification(int what) => _host.Notified(what);

    public override void _UnhandledInput(InputEvent @event) => _host.QuickKeys(@event);

    public override void _Ready()
    {
        _banner = _host.Begin(this, "World");
        _host.StartRecords(_streamer, this);
    }

    public override void _Process(double delta)
    {
        _host.Advance(delta, ResolvePapyrus, followNeedsLoadedRecords: true);
        _host.UpdateBanner(_streamer.DataVerdict);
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
        _host.FailStartup(_player, $"{reason}; player remains disabled.");
        _banner.SetText($"STARTUP FAILED: {reason}. Quit and restart the game to try again.");
        _streamer.SetProcess(false);
        if (SmokeFrames > 0 || !string.IsNullOrEmpty(TravelSmoke)) GetTree().Quit(1);
    }

    private void FinishStartup()
    {
        _player = PlayerScene?.Instantiate<Node3D>();
        if (_player == null) { FailStartup("PlayerScene not set"); return; }
        _player.Name = "Player";
        var o = WorldGrid.CellOrigin(StartCell);
        _spawn = new Vector3((float)(o.X + WorldGrid.CellSizeGodot / 2), 300f, (float)(o.Z - WorldGrid.CellSizeGodot / 2));
        _player.Position = _spawn;
        _player.ProcessMode = ProcessModeEnum.Disabled;
        AddChild(_player);
        UnifiedPlayRuntimeHost.AdoptPlayer(_player);
        PlayHost.EnsurePlayerRig(_player as PlayerController, prewar: false);
        ExteriorAudioLifecycle<Node>.Start(_host.RecordsLoaded && GameLoader.ActiveRecords is not null, () => { if (_host.Papyrus is null) _host.EnsurePapyrus(this); }, () => _streamer.SetProcess(true));
        _host.SetUpTravel(this, _player as PlayerController);
        PlayHost.BindWorldspace(this, _streamer.ManifestPath);
        GD.Print($"[WorldPlay] start cell {StartCell} manifest {_streamer.ManifestPath}");
    }

    private void ParseArgs()
    {
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i + 1 < args.Length; i++)
            switch (args[i])
            {
                case "--start":
                    var p = args[i + 1].Split(',');
                    if (p.Length == 2 && int.TryParse(p[0], out int x) && int.TryParse(p[1], out int y)) StartCell = new(x, y);
                    break;
                case "--manifest": ManifestPath = args[i + 1]; break;
                case "--shot": ShotPath = args[i + 1]; break;
                case "--smoke": int.TryParse(args[i + 1], out SmokeFrames); break;
                case "--travel-smoke": TravelSmoke = args[i + 1]; break;
            }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_player == null) return;
        if (!_placed) { TryPlace(); return; }
        if (_travel.Settling) { TickArrival(); return; }
        _play.TickExteriorAudio(this, _streamer, _player);
        if (TravelSmoke != "") { TravelSmokeStep(); return; }
        if (SmokeFrames > 0 && ++_afterPlace >= SmokeFrames) Finish();
        else if (!_travel.InInterior && _player.GlobalPosition.Y < _spawn.Y - 2000f) { GD.PrintErr("[WorldPlay] player fell through; respawning."); _placed = false; _waited = 0; _player.ProcessMode = ProcessModeEnum.Disabled; }
    }

    private void TryPlace()
    {
        bool timedOut = ++_waited > 60 * 120;
        bool resident = _streamer.IsCellResident(StartCell.X, StartCell.Y);
        _everResident |= resident;
        var hit = new Godot.Collections.Dictionary();
        if (resident)
        {
            var query = PhysicsRayQueryParameters3D.Create(_spawn, _spawn + Vector3.Down * 1000f, PhysicsLayers.PlayerMask);
            query.Exclude = [((CollisionObject3D)_player!).GetRid()];
            hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        }
        var outcome = PlacementGate.Decide(_everResident, hit.Count > 0, timedOut);
        if (outcome == Placement.Wait) return;
        if (outcome != Placement.Place)
        {
            if (_travel.Traveling)
            {
                GD.PushWarning($"[WorldPlay] starting-cell travel recovery timed out ({PlacementGate.Reason(outcome)}); releasing player at spawn {_spawn}.");
                _placed = true;
                _streamer.FocusOverride = null;
                _travel.ArrivalYaw = 0f;
                ReleasePlayer(_spawn);
                return;
            }
            Fail($"{PlacementGate.Reason(outcome)} (cell {StartCell}, spawn {_spawn}, ray 1000 m down on the player mask, queued={_streamer.QueuedCount} inflight={_streamer.InflightCount})");
            return;
        }
        var point = hit["position"].AsVector3() + Vector3.Up * 0.1f;
        _placed = true;
        if (_travel.Traveling)
        {
            _streamer.FocusOverride = null;
            _travel.ArrivalYaw = 0f;
            ReleasePlayer(point);
        }
        else
        {
            PlayHost.Teleport(_player!, point, 0f);
            _player!.ProcessMode = ProcessModeEnum.Inherit;
        }
        _play.AttachExteriorAudio(this, _streamer, StartCell, _player!);
        GD.Print($"[WorldPlay] placed player at {point}; resident={_streamer.ResidentCount} failed={_streamer.FailedCellLoads.Count}");
    }

    private void Finish()
    {
        bool ok = _player!.GlobalPosition.Y > _spawn.Y - 2000f && _streamer.FailedCellLoads.Count == 0;
        GD.Print($"[WorldPlay] SMOKE {(!ok ? "FAIL" : RecordEnvironmentStatus.Limited ? "PASS-LIMITED" : "PASS")} frames={SmokeFrames} player={_player.GlobalPosition} resident={_streamer.ResidentCount} failed={_streamer.FailedCellLoads.Count} records={RecordEnvironmentStatus.Label}");
        if (ShotPath != "") GD.Print($"[WorldPlay] shot {ShotPath}: {GetViewport().GetTexture()?.GetImage()?.SavePng(ShotPath)}");
        GetTree().Quit(ok ? 0 : 1);
    }

    private void Fail(string why)
    {
        GD.PrintErr($"[WorldPlay] SMOKE FAIL: {why}; resident={_streamer.ResidentCount} failed={_streamer.FailedCellLoads.Count}");
        GetTree().Quit(1);
    }

    public string TravelSmoke = "";
    private int _smokeStage, _smokeWait;

    private PlayCellTravelHelper _travel => _host.Travel;

    private bool CanSave => _placed && _startup is null && !_travel.Traveling;

    private bool SaveNow(string slot) => _play.Save(this, CanSave, slot);

    private bool LoadNow(string slot) => _play.Load(this, CanSave, _streamer, slot);

    private void AutosaveNow()
    {
        if (CanSave) _play.Autosave(this, _streamer);
    }

    private void OnDoorTravel(Node3D door, string? cellKey, Transform3D landing) => _travel.DoorTravel(this, door, cellKey, landing);

    private void EnterInterior(TravelStep step, Transform3D landing) => _play.EnterInterior(this, _streamer, _player!, step, landing);

    private void ReturnToExterior(Transform3D landing) => _play.ReturnToExterior(this, _streamer, _player!, landing);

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

    // Constraint: --travel-smoke "<cellKey>|<x,y,z interior landing>|<x,y,z exterior landing>" drives one enter and one return through OnDoorTravel without a door node from the scene.
    private void TravelSmokeStep()
    {
        if (_travel.Traveling || ++_smokeWait < 10) return;
        _smokeWait = 0;
        var parts = TravelSmoke.Split('|');
        static Vector3 V(string s) { var c = s.Split(','); return new Vector3(float.Parse(c[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(c[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(c[2], System.Globalization.CultureInfo.InvariantCulture)); }
        var door = new Node3D { Name = "SmokeDoor" };
        switch (_smokeStage++)
        {
            case 0: OnDoorTravel(door, parts[0], new Transform3D(Basis.Identity, V(parts[1]))); break;
            case 1:
                bool inside = _travel.InInterior && _travel.Interior != null && _player!.GlobalPosition.DistanceTo(V(parts[1])) < 1.5f;
                GD.Print($"[WorldPlay] TRAVEL-SMOKE enter {(inside ? "PASS" : "FAIL")} interior={_travel.InteriorKey} player={_player!.GlobalPosition}");
                if (!inside) { GetTree().Quit(1); return; }
                OnDoorTravel(door, null, new Transform3D(Basis.Identity, V(parts[2])));
                break;
            default:
                bool outside = !_travel.InInterior && _travel.Interior == null && _streamer.IsInsideTree() && _player!.GlobalPosition.DistanceTo(V(parts[2])) < 15f;
                GD.Print($"[WorldPlay] TRAVEL-SMOKE return {(outside ? "PASS" : "FAIL")} player={_player!.GlobalPosition} resident={_streamer.ResidentCount}");
                GetTree().Quit(outside ? 0 : 1);
                break;
        }
    }
}
