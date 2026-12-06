using Godot;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.MainMenu;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public partial class PlayCellMain : Node3D, IPlayStartupHost, IPlaySaveHost, IPlayCellSwapHost, IPlayRecordHost, IPlaySpawnHost
{
    Vector3 IPlaySpawnHost.SpawnPoint { get => SpawnPoint; set => SpawnPoint = value; }

    void IPlayCellSwapHost.SwapCell(string path, string doorKey, Transform3D landing) => SwapCell(path, doorKey, landing);
    void IPlayStartupHost.FinishStartup() => FinishStartup();
    void IPlayStartupHost.FailStartup(string reason) => FailStartup(reason);
    void IPlayRecordHost.FinishRecords(Exception? error) => ResolveRecords(error);
    bool IPlaySaveHost.Save(string slot) => SaveNow(slot);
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
    private int _frame;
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
    private Dictionary<string, string>? _compiled;
    private ulong _scannedAt;
    private static PlayCellMain? _active;

    public string SaveDirectory { get => _play.SaveDirectory; set => _play.SaveDirectory = value; }

    public static bool ArmTitleLoad(string slot, string directory = GameSaveService.DefaultDirectory) =>
        TitleLoadHandoff.TryArm(slot, directory);

    public static void ClearTitleLoad() => TitleLoadHandoff.Clear();

    public bool StartupPending => !_startupFinished && !_host.StartupFailed;

    public bool StartupFailed => _host.StartupFailed;

    public string? PlacementFailure { get; private set; }

    internal static string PauseSaveDirectory(Node3D? player) =>
        _active is { } host && IsInstanceValid(host) && player is not null && host._player == player
            ? host.SaveDirectory : GameSaveService.DefaultDirectory;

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
        && player is not null && IsInstanceValid(player) && player == _player && player.IsInsideTree() && !player.IsQueuedForDeletion()
        && _cellRoot is { } root && root != this && IsInstanceValid(root) && root.IsInsideTree() && !root.IsQueuedForDeletion()
        && GameSaveService.LoadBlockReason(root) is null
        && (!writing || (PlayHost.RuntimeOf(root) is { Session: not null } runtime
            && runtime == _papyrus && runtime.IsInsideTree() && !runtime.IsQueuedForDeletion()));

    private bool SaveNow(string slot) => _cellRoot is { } root && PlayHost.SaveSlot(_startup is null, true, slot, root, SaveDirectory);

    private bool LoadNow(string slot) => _cellRoot is { } root && PlayHost.SaveSlot(_startup is null, false, slot, root, SaveDirectory);

    internal static bool HasActive => _active is { } host && IsInstanceValid(host);

    public void Autosave()
    {
        if (_cellRoot is not null && _startupFinished && !_titleLoadWaiting) GameSaveService.OnCellExit(_cellRoot, SaveDirectory);
    }

    public override void _Notification(int what) => _host.Notified(what);

    public override void _Ready()
    {
        _banner = _host.Begin(this, "Cell");
        _host.RegisterTravel(this, CurrentCellKey, key => key is not null && FindCompiledCell(key) is not null, (key, landing) => Travel(key, "", landing));
        var cellRoot = LoadCell();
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
        if (_player != null) OpenCommonwealth.Services.Materials.SkinScatterBake.ApplyToRig(_player);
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

    private TitleLoadPoll PollTitleLoad(out string? slot)
    {
        var cellRoot = _cellRoot!;
        var papyrus = PlayHost.RuntimeOf(cellRoot);
        var readiness = papyrus is null || papyrus.Session is not null ? TitleLoadReadiness.Ready
            : papyrus.LoadFailure is not null ? TitleLoadReadiness.Failed : TitleLoadReadiness.Loading;
        return TitleLoadHandoff.Poll(readiness, (id, directory) =>
        {
            SaveDirectory = directory;
            return GameSaveService.Load(id, cellRoot, directory);
        }, out slot);
    }

    private void ResolveTitleLoad()
    {
        var poll = PollTitleLoad(out var slot);
        if (poll == TitleLoadPoll.Waiting) { _titleLoadWaiting = true; return; }
        _titleLoadWaiting = false;
        if (poll == TitleLoadPoll.Applied) return;
        if (poll == TitleLoadPoll.Failed)
        {
            GD.PushWarning($"[PlayCell] Could not load save {slot}; restoring the cell instead.");
            Warned?.Invoke($"Could not load save {slot}.");
        }
        GameSaveService.RestoreCell(_cellRoot!);
    }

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
        ReferenceEnable.Register(cellRoot);
        Services.Effects.FxBinder.BindCell(cellRoot);
        PlayHost.SpawnCellActors(cellRoot, restore: false);
        PlayHost.EnsurePlayerRig(_player as PlayerController, prewar: false);
        ResolveTitleLoad();
        _papyrus?.AttachCell(ScenePathOf(cellRoot), cellRoot);
        EngineLiveState.Readiness.Pending(Subsystem.Audio);
        try { _audio = Services.Audio.CellAudio.Attach(this, cellRoot, _player as PlayerController); }
        catch (System.Exception ex)
        {
            EngineLiveState.Readiness.Fail(Subsystem.Audio, ex);
            throw;
        }
        if (EngineLiveState.Readiness.StatusOf(Subsystem.Audio).State == ReadyState.Pending) EngineLiveState.Readiness.Ready(Subsystem.Audio);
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

    private string ScenePathOf(Node root) => string.IsNullOrEmpty(root.SceneFilePath) ? CellScenePath : root.SceneFilePath;

    private PapyrusRuntime? ResolvePapyrus(bool create)
    {
        if (_host.FollowPapyrus(this, create) is { } current && _cellRoot is { } root)
            current.AttachCell(ScenePathOf(root), root);
        return _host.Papyrus;
    }

    public override void _EnterTree()
    {
        _active = this;
        if (_cellRoot is not null)
            ResolvePapyrus(GameLoader.ActiveRecords is not null)?.AttachCell(ScenePathOf(_cellRoot), _cellRoot);
    }

    public override void _ExitTree()
    {
        if (_cellRoot is not null) PlayHost.RuntimeOf(this)?.DetachCell(_cellRoot);
        if (_active == this) _active = null;
        _host.Leave(this, abandonTitleLoad: true, forgetPapyrus: true);
    }

    private string? CurrentCellKey() =>
        _cellRoot is { } root && IsInstanceValid(root) && root.HasMeta(CellCompiler.CellFormKeyMetadata)
            ? root.GetMeta(CellCompiler.CellFormKeyMetadata).AsString()
            : null;

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_cellRoot is null || !_startupFinished || _host.StartupFailed) return;
        _host.QuickKeys(@event);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_player == null || !_startupFinished) return;
        if (!_placed)
        {
            if (++_frame < 3) return;
            Place();
            return;
        }
        if (_startup is null) GuardAgainstFalling();
    }

    private void Place()
    {
        _placed = true;
        PlacementFailure = null;

        Aabb? gathered = null;
        GatherBounds(this, ref gathered);
        _bounds = gathered ?? new Aabb(Vector3.Zero, Vector3.One);

        var spawn = FromSpawnPoint() ?? FromCocMarker() ?? FromTeleportDoors() ?? FromMarkers() ?? FromGrid();
        if (spawn is not (Vector3 point, float yaw))
        {
            FailStartup("No standable floor was found in this cell.");
            return;
        }

        Teleport(point, yaw);
        GD.Print($"[PlayCell] spawn={point} facing={Mathf.RadToDeg(yaw):0}deg cellCenter={_bounds.GetCenter()} size={_bounds.Size}");
    }

    private void Teleport(Vector3 point, float yaw)
    {
        _lastGoodSpawn = point;
        _lastGoodYaw = yaw;
        _hasSpawn = true;

        PlayHost.Teleport(_player!, point, yaw);
        _player!.ProcessMode = PlayerLive;
        CompanionCarry.Arrived(_player!);
    }

    private void GuardAgainstFalling()
    {
        if (!_hasSpawn) return;
        if (_player!.GlobalPosition.Y > _bounds.Position.Y - 10.0) return;

        GD.Print("[PlayCell] player fell out of the cell, returning to the spawn.");
        Teleport(_lastGoodSpawn, _lastGoodYaw);
    }

    private (Vector3, float)? FromSpawnPoint()
    {
        if (SpawnPoint == Vector3.Zero) return null;
        float spawnX = (float)SpawnPoint.X;
        float spawnY = (float)SpawnPoint.Y;
        float spawnZ = (float)SpawnPoint.Z;
        var origin = SpawnPoint;
        float? settled = SpawnSettle.ResolveSpawn(
            spawnY,
            (above, below) => Settle(origin, above, below, out var body) is Vector3 feet ? new SettleFloor((float)feet.Y, (long)body.Id) : null,
            (fromY, feetY) => RayUp(origin, fromY, feetY),
            (above, depth) => HasCollisionNear(origin, above, depth));
        if (settled is float y)
        {
            var point = new Vector3(spawnX, y, spawnZ);
            GD.Print($"[PlayCell] using the manual SpawnPoint {SpawnPoint}, settled to {point}.");
            return (point, 0f);
        }
        GD.PushWarning($"[PlayCell] the manual SpawnPoint {SpawnPoint} has no standable floor under it; ignoring it.");
        return null;
    }

    private bool HasCollisionNear(Vector3 point, float above, float depth) =>
        GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(
            point + Vector3.Up * above, point + Vector3.Down * depth, PhysicsLayers.PlayerMask)).Count > 0;

    private SettleRayHit? RayUp(Vector3 point, float fromY, float feetY)
    {
        var from = new Vector3(point.X, fromY, point.Z);
        var feet = new Vector3(point.X, feetY, point.Z);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(from, feet, PhysicsLayers.PlayerMask));
        return hit.Count == 0 ? null : new SettleRayHit((long)hit["rid"].AsRid().Id, (float)hit["position"].AsVector3().Y);
    }

    private (Vector3, float)? FromCocMarker()
    {
        foreach (var marker in CocMarkers())
        {
            float yaw = (float)marker.GlobalRotation.Y;
            foreach (var startAbove in new[] { 1.5f, 6f })
                if (Settle(marker.GlobalPosition, startAbove) is Vector3 point)
                {
                    GD.Print($"[PlayCell] spawning on the cell's marker heading {marker.Name}.");
                    return (point, yaw);
                }
            GD.Print($"[PlayCell] marker heading {marker.Name} has no floor under it, trying something else.");
        }
        return null;
    }

    private IEnumerable<Node3D> CocMarkers()
    {
        foreach (var node in Nodes("coc_markers")) yield return node;
        foreach (var node in Descendants(this))
            if (!node.IsInGroup("coc_markers") &&
                node.Name.ToString().StartsWith(Services.CellCompiler.CocMarkerEditorId, System.StringComparison.Ordinal))
                yield return node;
    }

    private static IEnumerable<Node3D> Descendants(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is Node3D node3d) yield return node3d;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private (Vector3, float)? FromTeleportDoors()
    {
        foreach (var door in Nodes("teleport_doors"))
        {
            var forward = door.GlobalTransform.Basis.Z.Normalized();
            float yaw = (float)door.GlobalRotation.Y;
            foreach (var offset in new[] { forward * 1.5f, -forward * 1.5f, Vector3.Zero })
                if (Settle(door.GlobalPosition + offset, 2.5f) is Vector3 point)
                {
                    GD.Print($"[PlayCell] spawning at teleport door {door.Name}.");
                    return (point, yaw);
                }
        }
        return null;
    }

    private (Vector3, float)? FromMarkers()
    {
        foreach (var group in new[] { "room_markers", "npc_spawns", "idle_markers", "furniture" })
            foreach (var marker in Nodes(group))
                if (Settle(marker.GlobalPosition, 3f) is Vector3 point)
                {
                    GD.Print($"[PlayCell] spawning at {group} marker {marker.Name}.");
                    return (point, (float)marker.GlobalRotation.Y);
                }
        return null;
    }

    private (Vector3, float)? FromGrid()
    {
        Vector3 centre = _bounds.GetCenter();
        Vector3? best = null;
        double bestScore = double.MaxValue;
        const int n = 14;

        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double x = Mathf.Lerp(_bounds.Position.X, _bounds.End.X, (i + 0.5) / n);
                double z = Mathf.Lerp(_bounds.Position.Z, _bounds.End.Z, (j + 0.5) / n);
                var start = new Vector3((float)x, (float)_bounds.End.Y, (float)z);

                if (Settle(start, 5f) is not Vector3 floor) continue;
                double dx = floor.X - centre.X, dz = floor.Z - centre.Z;
                double score = dx * dx + dz * dz;
                if (score < bestScore) { bestScore = score; best = floor; }
            }

        if (best is not Vector3 point) return null;
        GD.Print("[PlayCell] no usable marker, fell back to a floor scan.");
        return (point, 0f);
    }

    private Vector3? Settle(Vector3 candidate, float startAbove, float maxBelow = 80f) => Settle(candidate, startAbove, maxBelow, out _);

    private Vector3? Settle(Vector3 candidate, float startAbove, float maxBelow, out Rid floorBody)
    {
        floorBody = default;
        var space = GetWorld3D().DirectSpaceState;
        var from = candidate + Vector3.Up * startAbove;
        var to = candidate + Vector3.Down * maxBelow;

        var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(from, to, PhysicsLayers.PlayerMask));
        if (hit.Count == 0) return null;
        if (hit["normal"].AsVector3().Y < 0.5f) return null;

        Vector3 floor = hit["position"].AsVector3();
        floorBody = hit["rid"].AsRid();
        Vector3 feet = floor + Vector3.Up * 0.05f;

        var head = space.IntersectRay(PhysicsRayQueryParameters3D.Create(
            feet + Vector3.Up * 0.15f, feet + Vector3.Up * StandingHeight, PhysicsLayers.PlayerMask));
        if (head.Count > 0) return null;

        Vector3 chest = feet + Vector3.Up * 1.0f;
        int blocked = 0;
        foreach (var dir in new[] { Vector3.Right, Vector3.Left, Vector3.Forward, Vector3.Back })
            if (space.IntersectRay(PhysicsRayQueryParameters3D.Create(chest, chest + dir * ShoulderWidth, PhysicsLayers.PlayerMask)).Count > 0)
                blocked++;
        return blocked >= 3 ? null : feet;
    }

    private IEnumerable<Node3D> Nodes(string group)
    {
        foreach (var node in GetTree().GetNodesInGroup(group))
            if (node is Node3D node3d) yield return node3d;
    }

    private Node3D LoadCell(string? travelPath = null)
    {
        string path = travelPath ?? CellScenePath;
        if (!string.IsNullOrWhiteSpace(path) && !ResourceLoader.Exists(path))
        {
            GD.PushWarning($"[PlayCell] {path} not found; falling back to the latest compiled cell.");
            path = "";
        }
        if (string.IsNullOrWhiteSpace(path)) path = FindLatestCell();
        if (string.IsNullOrWhiteSpace(path))
        {
            GD.PrintErr($"[PlayCell] No compiled cell found under {AssetCachePaths.Resolve("cells")}.");
            return this;
        }
        var packed = GD.Load<PackedScene>(path);
        if (packed == null) { GD.PrintErr($"[PlayCell] Could not load {path}."); return this; }
        var instance = packed.Instantiate<Node3D>();
        Services.Materials.OpenPbr.SpecularHazeRetroBinder.Bind(instance);
        Services.Materials.ShadowSides.WithGlassTwins(instance);
        if (instance.GetNodeOrNull<Node3D>("Player") is { } player) player.ProcessMode = ProcessModeEnum.Disabled;
        GetNodeOrNull<Lighting.EnvironmentController>(EnvironmentNodeName)?.AdoptCell(instance);
        AddChild(instance);
        PlayerSolids.Apply(instance);
        Visibility.RoomPortalCuller.Attach(instance);
        Services.Materials.NonskinSubsurfaceBinder.Bind(instance);
        Lighting.RayEmissionAtlas.PublishCell(instance);
        GD.Print($"[PlayCell] Loaded {path}.");
        return instance;
    }

    private static void GatherBounds(Node node, ref Aabb? bounds)
    {
        if (node is VisualInstance3D vis and not Light3D)
        {
            Aabb world = vis.GlobalTransform * vis.GetAabb();
            bounds = bounds is Aabb b ? b.Merge(world) : world;
        }
        foreach (var child in node.GetChildren())
            GatherBounds(child, ref bounds);
    }

    public static bool TravelActive(string? cellKey, string doorKey, Transform3D landing) =>
        _active is { } play && IsInstanceValid(play) && play.Travel(cellKey, doorKey, landing);

    private bool Travel(string? cellKey, string doorKey, Transform3D landing)
    {
        if (cellKey is null || _cellRoot is null || _cellRoot == this || _player is null) return false;
        return _host.Travel.SwapCell(FindCompiledCell(cellKey), doorKey, landing, this);
    }

    private void SwapCell(string path, string doorKey, Transform3D landing)
    {
        var old = _cellRoot!;
        var player = _player!;
        if (GD.Load<PackedScene>(path) is null)
        {
            GD.PrintErr($"[PlayCell] Could not load {path}; staying in the current cell.");
            return;
        }
        var inCell = player.GetParent() == old;
        PlayHost.DepartCell(this, old, player, _audio, this);
        var root = LoadCell(path);
        _cellRoot = root;
        if (inCell) player.Reparent(root, true);
        EngineLiveState.Readiness.Pending(Subsystem.Nav);
        ReportNav(NavService.AttachCell(root, ScenePathOf(root)), ScenePathOf(root));
        ReferenceEnable.Register(root);
        Services.Effects.FxBinder.BindCell(root);
        PlayHost.SpawnCellActors(root, restore: true);
        ResolvePapyrus(GameLoader.ActiveRecords is not null)?.AttachCell(ScenePathOf(root), root);
        PlayHost.NotifyCell3DLoaded(this, root);
        _audio = Services.Audio.CellAudio.Attach(this, root, player as PlayerController);
        Aabb? gathered = null;
        GatherBounds(root, ref gathered);
        _bounds = gathered ?? new Aabb(Vector3.Zero, Vector3.One);
        if (string.IsNullOrEmpty(doorKey))
        {
            Teleport(landing.Origin + Vector3.Up * 0.05f, (float)landing.Basis.GetEuler().Y);
            GD.Print($"[PlayCell] travelled to {path} at {landing.Origin}.");
            return;
        }
        foreach (var door in Nodes("teleport_doors").Concat(Nodes("doors")))
        {
            if (!door.HasMeta(CellTscnWriter.FormKeyMeta) || !string.Equals(door.GetMeta(CellTscnWriter.FormKeyMeta).AsString(), doorKey, System.StringComparison.OrdinalIgnoreCase)) continue;
            var world = (door.GetParent() as Node3D)?.GlobalTransform ?? Transform3D.Identity;
            var target = world * landing;
            Teleport(target.Origin, (float)target.Basis.GetEuler().Y);
            GD.Print($"[PlayCell] travelled to {path} through door {door.Name}.");
            return;
        }
        GD.Print($"[PlayCell] travelled to {path}; destination door {doorKey} not found, using the spawn search.");
        player.ProcessMode = ProcessModeEnum.Disabled;
        SpawnPoint = Vector3.Zero;
        _hasSpawn = false;
        _placed = false;
        _frame = 0;
    }

    private string? FindCompiledCell(string cellKey)
    {
        if (_compiled is null || Time.GetTicksMsec() - _scannedAt > 30000) { _compiled = ScanCompiledCells(); _scannedAt = Time.GetTicksMsec(); }
        var wanted = GameLoader.TryParseKey(cellKey, out var key) ? (RadicleKey?)key : null;
        foreach (var (text, path) in _compiled)
        {
            var same = wanted is { } w && GameLoader.TryParseKey(text, out var found) ? found.Equals(w) : string.Equals(text, cellKey, System.StringComparison.OrdinalIgnoreCase);
            if (same) return path;
        }
        return null;
    }

    private static Dictionary<string, string> ScanCompiledCells()
    {
        var cells = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);
        var dirAbs = ProjectSettings.GlobalizePath(AssetCachePaths.Resolve("cells"));
        if (!Directory.Exists(dirAbs)) return cells;
        foreach (var file in Directory.GetFiles(dirAbs, "*.tscn"))
        {
            if (CompiledCellFormat.IsWorkFile(file)) continue;
            var cell = CompiledCellFormat.ReadCompiledCell(file);
            if (cell.CellFormKey is { } text && !CompiledCellFormat.IsStale(cell)) cells.TryAdd(text, AssetCachePaths.Localize(file));
        }
        return cells;
    }

    private static string FindLatestCell()
    {
        var dirAbs = ProjectSettings.GlobalizePath(AssetCachePaths.Resolve("cells"));
        if (!Directory.Exists(dirAbs)) return "";

        string latest = "";
        System.DateTime best = System.DateTime.MinValue;
        foreach (var file in Directory.GetFiles(dirAbs, "*.tscn"))
        {
            if (CompiledCellFormat.IsWorkFile(file)) continue;
            var time = File.GetLastWriteTime(file);
            if (time > best) { best = time; latest = file; }
        }
        if (latest == "") return "";

        return AssetCachePaths.Localize(latest);
    }
}
