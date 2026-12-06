using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Effects;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal readonly record struct ArrivalProbe(ArrivalDecision Decision, bool Resident, Vector3? Ground, Vector2I Cell, int Waited);

internal sealed class PlayCellTravelHelper(string tag, Action<Node, Node> detachCell, Action<Node, Node> cellLoaded)
{
    private WorldTravel _world = new(new InteriorSceneMap());
    private const int SettleFrames = 3;
    private const int ArrivalMaxFrames = 60 * 20;

    private WorldspaceStreamer? _parked;
    private int _settle, _arrivalWait, _arrivalResident;

    public bool Traveling { get; set; }
    public Node3D? Interior { get; private set; }
    public string? InteriorScenePath { get; private set; }
    public Vector3 Anchor { get; private set; }
    public float AnchorYaw { get; private set; }
    public bool StreamerParked => _parked is not null;
    public bool InInterior => _world.InInterior;
    public string? InteriorKey => _world.InteriorKey;
    public bool Settling => _settle != 0;
    public Vector3 Arrival { get; private set; }
    public float ArrivalYaw { get; set; }
    public bool ArrivalIsExterior { get; private set; }

    public bool CanTravel(string? cellKey) => _world.Plan(cellKey).Kind != TravelKind.Refuse;

    public bool SetUp<T>(T host, PlayerController? player) where T : Node, IPlayTravelHost
    {
        var dir = ProjectSettings.GlobalizePath(AssetCachePaths.Resolve("cells"));
        _world = new WorldTravel(InteriorSceneMap.Scan(dir, AssetCachePaths.Localize));
        GD.Print($"{tag} {_world.Map.Count} compiled interior(s) under {dir}");
        if (player is null) return false;
        player.DoorTravelAccepted = key => CanTravel(key);
        player.DoorTravelRequested += (door, cellKey, landing) => DoorTravel(host, door, cellKey, landing);
        return true;
    }

    public void DoorTravel<T>(T host, Node3D door, string? cellKey, Transform3D landing) where T : Node, IPlayTravelHost
    {
        if (!Traveling && !ToCell(host, cellKey, landing))
            GD.Print($"{tag} {door.Name}: no compiled interior for {cellKey ?? "(none)"}; staying put.");
    }

    public bool ToCell<T>(T host, string? cellKey, Transform3D landing) where T : Node, IPlayTravelHost
    {
        if (Traveling) return false;
        var step = _world.Plan(cellKey);
        if (step.Kind == TravelKind.Refuse) return false;
        Traveling = true;
        Callable.From(() =>
        {
            try
            {
                CompanionCarry.Rescue(host, true);
                if (step.Kind == TravelKind.EnterInterior) host.EnterInterior(step, landing);
                else host.ReturnToExterior(landing);
            }
            finally { if (!Settling) Traveling = false; }
        }).CallDeferred();
        return true;
    }

    public void EnterInterior<T>(T host, WorldspaceStreamer streamer, Node3D player, TravelStep step, Node3D cell, string directory) where T : Node, IPlayInteriorHost
    {
        Services.Materials.OpenPbr.SpecularHazeRetroBinder.Bind(cell);
        if (!InInterior) (Anchor, AnchorYaw) = (player.GlobalPosition, (float)player.GlobalRotation.Y);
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
        PlayCellLifecycle.PrepareInterior(host, cell, InteriorScenePath, player as PlayerController, host, cellLoaded);
        _world.Apply(step);
    }

    public void ReturnToExterior(Node host, string directory)
    {
        LeaveInterior(host, directory);
        if (_parked is { } streamer) host.AddChild(streamer);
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
            detachCell(host, cell);
            host.RemoveChild(cell);
            cell.QueueFree();
        }
        (Interior, InteriorScenePath) = (null, null);
    }

    public void BeginArrival(Node3D player, WorldspaceStreamer streamer, Vector3 point, float yaw, bool exterior)
    {
        player.ProcessMode = Node.ProcessModeEnum.Disabled;
        Arrival = point;
        ArrivalYaw = yaw;
        ArrivalIsExterior = exterior;
        _arrivalWait = _arrivalResident = 0;
        if (_parked is null) streamer.FocusOverride = exterior ? point : null;
        _settle = SettleFrames;
    }

    public void RetryArrivalAt(Vector3 point, float yaw)
    {
        Arrival = point;
        ArrivalYaw = yaw;
        _settle = 1;
    }

    public bool SettleDue()
    {
        if (--_settle > 0) return false;
        _settle = 0;
        return true;
    }

    public ArrivalProbe? ProbeArrival(Node3D host, Node3D player, WorldspaceStreamer streamer)
    {
        var ground = GroundNear(host, player, Arrival);
        var cell = WorldGrid.ToGrid(Arrival);
        var resident = streamer.IsCellResident(cell.X, cell.Y);
        var decision = ArrivalGate.Decide(resident, ground is not null, _arrivalWait, ArrivalMaxFrames, _arrivalResident, ArrivalMaxFrames);
        if (decision == ArrivalDecision.Wait)
        {
            _arrivalWait++;
            if (resident) _arrivalResident++;
            _settle = 1;
            return null;
        }
        var probe = new ArrivalProbe(decision, resident, ground, cell, _arrivalWait);
        _arrivalWait = _arrivalResident = 0;
        return probe;
    }

    public static Vector3? GroundNear(Node3D host, Node3D player, Vector3 point)
    {
        var query = PhysicsRayQueryParameters3D.Create(point + Vector3.Up * 3f, point + Vector3.Down * 10f, PhysicsLayers.PlayerMask);
        query.Exclude = [((CollisionObject3D)player).GetRid()];
        var hit = host.GetWorld3D().DirectSpaceState.IntersectRay(query);
        return hit.Count == 0 ? null : hit["position"].AsVector3() + Vector3.Up * 0.1f;
    }

    public Node SaveRoot(Node host) => Interior is { } cell && GodotObject.IsInstanceValid(cell) ? cell : host;

    public void Autosave(Node host, WorldspaceStreamer streamer, string directory)
    {
        if (_parked is null) foreach (var resident in streamer.ResidentSaveCells()) GameSaveService.Remember(resident);
        GameSaveService.OnCellExit(SaveRoot(host), directory);
    }

    public void FreeParkedStreamer()
    {
        if (_parked is { } streamer && GodotObject.IsInstanceValid(streamer)) streamer.Free();
        _parked = null;
    }

    public bool SwapCell(string? path, string doorKey, Transform3D landing, IPlayCellSwapHost host)
    {
        if (Traveling || path is null) return false;
        Traveling = true;
        Callable.From(() =>
        {
            try { host.SwapCell(path, doorKey, landing); }
            finally { Traveling = false; }
        }).CallDeferred();
        return true;
    }
}

internal static class PlayCellLifecycle
{
    public const string EnvironmentNodeName = "Environment";

    public static void DepartCell(Node host, Node3D cell, Node3D player, Node? audio, IPlaySaveHost saveHost, Action<Node, Node> detachCell)
    {
        GameSaveService.Remember(cell);
        saveHost.Autosave();
        CompanionCarry.Rescue(cell, true);
        detachCell(host, cell);
        audio?.QueueFree();
        player.Reparent(host, true);
        host.RemoveChild(cell);
        cell.QueueFree();
    }

    public static void BindWorldspace(Node host, string manifestPath)
    {
        host.GetNodeOrNull<Lighting.EnvironmentController>(EnvironmentNodeName)?.BindWorldspaceClimate(manifestPath);
        if (host.GetViewport() is { } viewport) Lighting.LightingQuality.ApplyViewport(viewport);
    }

    public static bool SaveSlot(bool allowed, bool writing, string slot, Node root, string directory) =>
        allowed && (writing ? GameSaveService.Save(slot, root, directory) : GameSaveService.Load(slot, root, directory));

    public static void SpawnCellActors(Node3D cell, bool restore)
    {
        NpcPuppetSpawner.SpawnAll(cell);
        if (restore) GameSaveService.RestoreCell(cell);
    }

    public static void PrepareInterior(Node host, Node3D cell, string scenePath, PlayerController? player, IPlayInteriorHost adapter, Action<Node, Node> cellLoaded)
    {
        host.AddChild(cell);
        PlayerSolids.Apply(cell);
        ReferenceEnable.Register(cell);
        ShadowSides.WithGlassTwins(cell);
        FxBinder.BindCell(cell);
        Visibility.RoomPortalCuller.Attach(cell);
        NonskinSubsurfaceBinder.Bind(cell);
        Lighting.RayEmissionAtlas.PublishCell(cell);
        NavService.AttachCell(cell, scenePath);
        SpawnCellActors(cell, true);
        adapter.AttachInteriorCell(scenePath, cell);
        cellLoaded(host, cell);
        CellAudio.Attach(cell, cell, player);
    }

    public static void EnsurePlayerRig(PlayerController? player, bool prewar)
    {
        if (player == null) return;
        var sex = player.BodySex;
        if (!PlayerRigBakerMain.EnsureRig(sex, prewar, out var baked)) return;
        var path = PlayerController.RigFor(sex, prewar);
        if (baked || player.CharacterModelPath != path) player.SetCharacterModel(path, baked);
    }

    public static void ApplyCharacterAppearance(PlayerController? player, CharGenAppearanceState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (player is not null && GodotObject.IsInstanceValid(player))
            player.ApplyAppearanceState(state);
    }
}
