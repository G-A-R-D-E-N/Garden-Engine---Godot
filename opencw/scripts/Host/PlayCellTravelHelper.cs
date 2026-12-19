using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Effects;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal readonly record struct ArrivalProbe(ArrivalDecision Decision, bool Resident, Vector3? Ground, Vector2I Cell, int Waited);

internal sealed class PlayCellTravelHelper
{
    private readonly string _tag;
    private readonly Action<Node, Node> _detachCell;
    private readonly Action<Node, Node> _cellLoaded;
    private WorldTravel _world = new(new InteriorSceneMap());
    private readonly ArrivalSettleTracker _arrival = new();
    private static bool _warnedUnexcludedPlayer;

    internal PlayCellTravelHelper(string tag, Action<Node, Node> detachCell, Action<Node, Node> cellLoaded)
    {
        _tag = tag;
        _detachCell = detachCell;
        _cellLoaded = cellLoaded;
    }

    private WorldspaceStreamer? _parked;

    private bool _traveling;
    private UI.Hud.LoadingScreen? _screen;

    public bool Traveling
    {
        get => _traveling;
        set
        {
            _traveling = value;
            if (value && GameUI.Current?.Loading is { } screen && GodotObject.IsInstanceValid(screen))
            {
                _screen = screen;
                if (!screen.Model.IsVisible) screen.Begin(null);
            }
            else if (!value && _screen is { } shown)
            {
                _screen = null;
                if (GodotObject.IsInstanceValid(shown)) shown.Model.Cancel();
            }
        }
    }

    public Node3D? Interior { get; private set; }
    public string? InteriorScenePath { get; private set; }
    public Vector3 Anchor { get; private set; }
    public float AnchorYaw { get; private set; }
    public bool AnchorGrounded { get; private set; }
    public bool StreamerParked => _parked is not null;
    public bool InInterior => _world.InInterior;
    public string? InteriorKey => _world.InteriorKey;
    public bool Settling => _arrival.Settling;
    public Vector3 Arrival { get; private set; }
    public float ArrivalYaw { get; set; }
    public bool ArrivalIsExterior { get; private set; }

    public bool CanTravel(string? cellKey) => _world.Plan(cellKey).Kind != TravelKind.Refuse;

    public bool SetUp<T>(T host, PlayerController? player) where T : Node, IPlayTravelHost
    {
        var interiors = CompiledInteriors.Current();
        var dir = interiors.Packed ? interiors.PackAbs : interiors.FolderAbs;
        var map = UI.Bootstrap.SanctuaryStartupPreload.TakeInteriorMap(dir)
            ?? CompiledInteriors.Map(interiors);
        _world = new WorldTravel(map);
        GD.Print($"{_tag} {_world.Map.Count} compiled interior(s) under {dir}");
        if (player is null) return false;
        player.AddToGroup("cloth_colliders");
        player.DoorTravelAccepted = key => CanTravel(key);
        player.DoorTravelRequested += (door, cellKey, landing) => DoorTravel(host, door, cellKey, landing);
        return true;
    }

    public void DoorTravel<T>(T host, Node3D door, string? cellKey, Transform3D landing) where T : Node, IPlayTravelHost
    {
        if (!Traveling && !ToCell(host, cellKey, landing))
            GD.Print($"{_tag} {(GodotObject.IsInstanceValid(door) ? door.Name.ToString() : "<freed>")}: no compiled interior for {cellKey ?? "(none)"}; staying put.");
    }

    internal static bool TryPlanTravel(
        WorldTravel world,
        bool traveling,
        string? cellKey,
        Func<string, bool> canLoadManifest,
        out TravelStep step)
    {
        step = default;
        if (traveling) return false;
        step = world.Plan(cellKey);
        if (step.Kind == TravelKind.Refuse) return false;
        if (step.ManifestPath is { } destination && !canLoadManifest(destination))
            return false;
        return true;
    }

    public bool ToCell<T>(T host, string? cellKey, Transform3D landing) where T : Node, IPlayTravelHost
    {
        string? manifestError = null;
        if (!TryPlanTravel(_world, Traveling, cellKey, destination =>
            UI.Bootstrap.SanctuaryStartupPreload.GetManifest(destination) is not null
            || WorldspaceManifest.Load(destination, out manifestError) is not null, out var step))
        {
            if (manifestError is not null)
                GD.PushWarning($"{_tag} {manifestError}; staying in the current worldspace.");
            return false;
        }
        Traveling = true;
        Callable.From(() =>
        {
            try
            {
                if (!GodotObject.IsInstanceValid(host) || !host.IsInsideTree()) return;
                DrawLoadingScreen();
                CompanionCarry.Rescue(host, true);
                using (AutosaveCellResetHost.BeginCellTransition())
                {
                    if (step.Kind == TravelKind.EnterInterior) host.EnterInterior(step, landing);
                    else
                    {
                        host.ReturnToExterior(landing);
                        if (step.ManifestPath is { } manifest) SwitchWorld(host, manifest, landing);
                    }
                }
            }
            finally { if (!Settling) Traveling = false; }
        }).CallDeferred();
        return true;
    }

    private void SwitchWorld(Node host, string manifestPath, Transform3D landing)
    {
        if (host.GetNodeOrNull<WorldspaceStreamer>("WorldspaceStreamer") is not { } streamer)
        {
            GD.PushWarning($"{_tag} no WorldspaceStreamer under {host.Name}; the streamed worldspace stays unchanged.");
            return;
        }
        streamer.ManifestPath = manifestPath;
        PlayCellLifecycle.BindWorldspace(host, manifestPath);
        (Anchor, AnchorYaw, AnchorGrounded) = (landing.Origin, (float)landing.Basis.GetEuler().Y, false);
    }

    public void EnterInterior<T>(T host, WorldspaceStreamer streamer, Node3D player, TravelStep step, Node3D cell, string directory) where T : Node, IPlayInteriorHost
    {
        Services.Materials.OpenPbr.SpecularHazeRetroBinder.Bind(cell);
        OpenCommonwealth.Services.Cloth.WorldClothHost.Attach(cell);
        if (!InInterior) (Anchor, AnchorYaw) = (player.GlobalPosition, (float)player.GlobalRotation.Y);
        if (!InInterior) PlayTravelHost.ExteriorDeparture = Anchor;
        LeaveInterior(host, directory);
        if (_parked is null)
        {
            foreach (var root in streamer.ResidentRoots()) GameSaveService.Remember(root);
            host.RemoveChild(streamer);
            _parked = streamer;
        }
        host.GetNodeOrNull<Lighting.EnvironmentController>(PlayCellLifecycle.EnvironmentNodeName)?.AdoptCell(cell);
        Interior = cell;
        InteriorScenePath = string.IsNullOrEmpty(cell.SceneFilePath) ? step.ScenePath! : cell.SceneFilePath;
        NavTileBaker.EnsureFor(host)?.ResetForTransition(step.CellKey);
        PlayCellLifecycle.PrepareInterior(host, cell, InteriorScenePath, player as PlayerController, host, _cellLoaded);
        _world.Apply(step);
    }

    public void ReturnToExterior(Node host, string directory)
    {
        LeaveInterior(host, directory);
        NavTileBaker.EnsureFor(host)?.ResetForTransition(null);
        if (_parked is { } streamer && GodotObject.IsInstanceValid(streamer))
        {
            host.AddChild(streamer);
            foreach (var root in streamer.ResidentRoots()) GameSaveService.ReenterCell(root);
            NavService.ResumeCells(streamer.ResidentRoots());
        }
        _parked = null;
        host.GetNodeOrNull<Lighting.EnvironmentController>(PlayCellLifecycle.EnvironmentNodeName)?.EnterExterior();
        _world.Apply(new TravelStep(TravelKind.ReturnToExterior));
    }

    private void LeaveInterior(Node host, string directory)
    {
        if (Interior is { } cell && GodotObject.IsInstanceValid(cell))
        {
            GameSaveService.Remember(cell);
            GameSaveService.OnCellExit(cell, directory);
            _detachCell(host, cell);
            NpcPuppetSpawner.DespawnAll(cell);
            ReferenceEnable.Forget(cell);
            PackageRefIndex.Forget(cell);
            if (cell.GetParent() == host) host.RemoveChild(cell);
            cell.QueueFree();
        }
        (Interior, InteriorScenePath) = (null, null);
        SmokeStack.Instance?.ResetForTransition();
    }

    public void CaptureAnchor(Node3D player, bool grounded = true) =>
        (Anchor, AnchorYaw, AnchorGrounded) = (player.GlobalPosition, (float)player.GlobalRotation.Y, grounded);

    public void ClearAnchorGrounded() => AnchorGrounded = false;

    public void BeginArrival(Node3D player, WorldspaceStreamer streamer, Vector3 point, float yaw, bool exterior)
    {
        player.ProcessMode = Node.ProcessModeEnum.Disabled;
        Arrival = point;
        ArrivalYaw = yaw;
        ArrivalIsExterior = exterior;
        if (_parked is null) streamer.FocusOverride = exterior ? point : null;
        _arrival.Begin();
    }

    public void RetryArrivalAt(Vector3 point, float yaw)
    {
        Arrival = point;
        ArrivalYaw = yaw;
        _arrival.Retry();
    }

    public bool SettleDue() => _arrival.StepSettleDue();

    public ArrivalProbe? ProbeArrival(Node3D host, Node3D player, WorldspaceStreamer streamer)
    {
        var ground = GroundNear(host, player, Arrival);
        var cell = WorldGrid.ToGrid(Arrival);
        var resident = streamer.IsCellResident(cell.X, cell.Y);
        if (!_arrival.TryResolve(resident, ground is not null, out var decision, out int waited))
            return null;
        return new ArrivalProbe(decision, resident, ground, cell, waited);
    }

    public static Vector3? GroundNear(Node3D host, Node3D player, Vector3 point)
    {
        if (!GodotObject.IsInstanceValid(host) || host.GetWorld3D() is not { } world || world.DirectSpaceState is not { } space) return null;
        using var query = PhysicsRayQueryParameters3D.Create(
            point + Vector3.Up * ArrivalSettleTracker.GroundProbeUpMeters,
            point + Vector3.Down * ArrivalSettleTracker.GroundProbeDownMeters,
            PhysicsLayers.PlayerMask);
        if (player is CollisionObject3D body && GodotObject.IsInstanceValid(body))
            query.Exclude = [body.GetRid()];
        else if (!_warnedUnexcludedPlayer)
        {
            _warnedUnexcludedPlayer = true;
            GD.PushWarning("[Travel] ground probe cannot exclude the player: the player is not a valid CollisionObject3D, so the ray may hit the player.");
        }
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return null;
        using var posVar = hit["position"];
        return posVar.AsVector3() + Vector3.Up * ArrivalSettleTracker.GroundClearanceMeters;
    }

    public Node SaveRoot(Node host) => Interior is { } cell && GodotObject.IsInstanceValid(cell) ? cell : host;

    public void Autosave(Node host, WorldspaceStreamer streamer, string directory)
    {
        if (_parked is null) foreach (var resident in streamer.ResidentSaveCells()) GameSaveService.Capture(resident);
        GameSaveService.OnCellExit(SaveRoot(host), directory);
    }

    public void FreeParkedStreamer()
    {
        if (_parked is { } streamer && GodotObject.IsInstanceValid(streamer)) streamer.Free();
        _parked = null;
        Traveling = false;
    }

    private void DrawLoadingScreen()
    {
        if (_screen is not null) RenderingServer.ForceDraw();
    }

    public bool SwapCell(string? path, string doorKey, Transform3D landing, IPlayCellSwapHost host)
    {
        if (Traveling || path is null) return false;
        Traveling = true;
        Callable.From(() =>
        {
            try
            {
                if (host is Node hostNode && (!GodotObject.IsInstanceValid(hostNode) || !hostNode.IsInsideTree())) return;
                DrawLoadingScreen();
                using (AutosaveCellResetHost.BeginCellTransition())
                    host.SwapCell(path, doorKey, landing);
            }
            finally { Traveling = false; }
        }).CallDeferred();
        return true;
    }
}
