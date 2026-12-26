namespace OpenCommonwealth
{
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Papyrus.LiveState;

public sealed record WorkshopSceneOptions
{
    public required Func<bool> IsTop { get; init; }

    public required Func<Vector3, bool> Area { get; init; }

    public required Func<Vector3, bool> RemovalArea { get; init; }

    public Func<Node3D?>? Aim { get; init; }

    public required Func<Node3D, WorkshopSettlerCard?> SettlerCard { get; init; }

    public Action<Vector2>? LookRelative { get; init; }

    public WorkshopDefenseRuntime? Defense { get; init; }

    public required PlayerItems Stored { get; init; }

    public required Func<string, bool, bool> Places { get; init; }

    public Func<string, IReadOnlyList<WorkshopMaterial>?>? RepairCost { get; init; }

    public WorkshopBuildOptions? QolOptions { get; init; }

    public WorkshopGhostTransform? QolTransform { get; init; }

    public Action<string>? QolNotify { get; init; }

    public Func<bool>? QolOnUndo { get; init; }

    public Func<bool>? QolOnRedo { get; init; }

    public Func<string, bool>? QolOnClone { get; init; }
}

public partial class WorkshopScene : Node3D
{
    private const float Reach = 8f;
    private const float MinUpright = 0.6f;
    private const float ClearRadius = 0.25f;
    private const float WireAimRadius = 0.1f;

    private readonly IRecordReader _reader;
    private readonly Func<string, IReadOnlyList<WorkshopMaterial>?>? _repairCost;
    private readonly WorkshopScrapRules _rules;
    private readonly CharacterBody3D _player;
    private readonly Action<Vector2>? _lookRelative;
    private readonly Func<bool> _isTop;
    private readonly HashSet<string> _unsupported = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _bases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (double Triangles, double Draws)?> _costs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SnapPointSet> _snaps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Node3D _bench;
    private readonly Func<Vector3, bool> _area;
    private readonly Func<Vector3, bool> _removalArea;
    private readonly Func<Node3D?>? _aim;
    private readonly Func<Node3D, WorkshopSettlerCard?> _settlerCard;
    private readonly CameraRig _cameraRig;
    private PackedScene? _scene;
    private string? _sceneFor;
    private Node3D? _ghost;
    private (Vector3 Size, Vector3 Center)? _footprint;
    private string? _lastToken;
    private (string Token, string WorkshopId, string BaseKey)? _lastConsumedDeleted;
    private Vector3 _point;
    private Node3D? _cell;
    private bool _looking;
    private bool _shiftReleased;
    private ulong _aimedFrame = ulong.MaxValue;
    private Node3D? _aimedNode;
    private WorkshopTarget? _aimedTarget;
    private string _aimedKey = "";
    private bool _aimedDamaged;
    private (string A, string B)? _aimedWire;
    private WorkshopTarget? _shownTarget;
    private bool _retryAim;
    private ulong _nextAimReadMs;
    private Node3D? _cardNode;
    private WorkshopSettlerCard? _card;
    private readonly WorkshopDefenseRuntime? _defense;
    private Node3D? _held;
    private (Vector3 Position, Vector3 Rotation, NavAabb? Bounds)? _heldHome;
    private double _yaw;
    private readonly List<(CollisionObject3D Body, uint Layer)> _heldLayers = new();
    private readonly PlayerItems _stored;
    private readonly Func<string, bool, bool> _places;
    private readonly WorkshopSceneQolController _qol;

    internal WorkshopSceneQolController Qol => _qol;

    public WorkshopScene(IRecordReader reader, IReadOnlyCollection<string> workbenchKeywords, CharacterBody3D player, Node3D bench, WorkshopSceneOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _places = (baseKey, built) => options.Places(baseKey, built) && CostOfBase(baseKey) is not null;
        _repairCost = options.RepairCost;
        _reader = reader;
        _rules = new WorkshopScrapRules(
            reader,
            workbenchKeywords,
            _places,
            countMultiplier: () => PlayerPerkEntry.Apply(OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ScrapCount, 1.0),
            scrapScalar: (_, baseScalar) => PlayerPerkEntry.Apply(OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ScrapCount, baseScalar));
        _player = player;
        _lookRelative = options.LookRelative;
        _isTop = options.IsTop;
        _bench = bench;
        _area = options.Area;
        _removalArea = options.RemovalArea;
        _aim = options.Aim;
        _settlerCard = options.SettlerCard;
        _defense = options.Defense;
        _stored = options.Stored;
        _cameraRig = player.GetNode<CameraRig>("CameraRig");
        _qol = new WorkshopSceneQolController(
            new WorkshopQolHost(
                this,
                _player,
                _bench,
                _cameraRig,
                _isTop,
                _area,
                Aimed,
                () => _aimedNode,
                () => _cell,
                () => _ghost,
                () => _held,
                HeldExclude,
                () => { _aimedFrame = ulong.MaxValue; _aimedNode = null; }),
            options);
        ProcessMode = ProcessModeEnum.Always;
    }

    public WorkshopSettlement? DefenseStrip() => _defense?.Strip(_bench, _area);

    public bool IsOutsideArea() => !GodotObject.IsInstanceValid(_player) || !_player.IsInsideTree() || !_area(_player.GlobalPosition);

    public WorkshopSettlement? LiveSettlement(IWorkshopCatalog catalog)
    {
        var strip = DefenseStrip();
        var limit = catalog.AmountLimit;
        var size = Math.Max(limit > 0 ? catalog.UsedAmount / limit : 0.0, catalog.DrawFill(null));
        if (!double.IsFinite(size) || (limit <= 0 && size <= 0)) return strip;
        var clamped = Math.Clamp(size, 0.0, 1.0);
        return strip is null
            ? new WorkshopSettlement { BuildSize = clamped, ReadoutVisible = true }
            : strip with { BuildSize = clamped, ReadoutVisible = true };
    }

    public override void _Ready()
    {
        BuiltObjectSpawner.JoinPlacedPower(_bench);
        _qol.OnReady();
    }

    public override void _ExitTree()
    {
        _qol.OnExitTree();
        if (_looking) Callable.From(() => { if (GameUI.Current is { IsAnyMenuOpen: true }) Input.MouseMode = Input.MouseModeEnum.Visible; }).CallDeferred();
        _looking = false;
        CancelHeld();
        ClearGhost();
    }

    public override void _Process(double delta)
    {
        _defense?.Tick(_bench, _area);
        var shift = Input.IsKeyPressed(Key.Shift);
        if (!shift) _shiftReleased = true;
        var rightMouse = _qol.FlycamActive && Input.IsMouseButtonPressed(MouseButton.Right);
        var want = _isTop() && ((shift && _shiftReleased) || rightMouse);
        if (want && !_looking) BeginLook();
        else if (!want) EndLook();
        _qol.TickFlycam(delta, shift);
        if (_isTop() && (_ghost is not null || _held is not null) && EngineDefaultSettings.Number(WorkshopRotation.SpeedSetting) is { } speed)
            _yaw = WorkshopRotation.Turn(_yaw, TurnInput(), speed, delta);
    }

    // Triggers also page the build list, so a gamepad only turns a picked-up object.
    private int TurnInput()
    {
        var left = Input.IsKeyPressed(Key.Z) || (_held is not null && TriggerDown(JoyAxis.TriggerLeft));
        var right = Input.IsKeyPressed(Key.X) || (_held is not null && TriggerDown(JoyAxis.TriggerRight));
        return (right ? 1 : 0) - (left ? 1 : 0);
    }

    // The menu router takes any pad, so turning does too.
    private static bool TriggerDown(JoyAxis trigger)
    {
        return Input.GetConnectedJoypads().Any(pad => Input.GetJoyAxis(pad, trigger) > 0.5f);
    }

    private double CameraYaw() => _cameraRig.Camera.GlobalTransform.Basis.GetEuler().Y;

    public override void _Input(InputEvent @event)
    {
        if (_looking && @event is InputEventMouseMotion motion)
        {
            if (_qol.FlycamActive) _qol.AccumulateFlycamLook(motion.Relative);
            else _lookRelative?.Invoke(motion.Relative);
        }
        if (!_isTop() || @event is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (_qol.HandleHotkey(key)) GetViewport().SetInputAsHandled();
    }

    private void BeginLook()
    {
        _looking = true;
        Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    private void EndLook()
    {
        if (!_looking) return;
        _looking = false;
        Input.MouseMode = Input.MouseModeEnum.Visible;
    }

    public PlacementStatus CheckGhostSpot(string recipeId)
    {
        var baseKey = RecipeBaseKey(recipeId);
        if (baseKey is null || !EnsureGhost(recipeId, baseKey)) { FreeGhost(); return PlacementStatus.Unsupported; }
        return QueryPlacementSpot(baseKey);
    }

    public PlacementStatus CheckHeldSpot(string targetId)
    {
        if (_held is not { } held || !GodotObject.IsInstanceValid(held) || targetId != held.GetMeta("fo4_form_key").AsString())
            return PlacementStatus.Unsupported;
        return HeldPlacementStatus(held, out _);
    }

    private (Vector3 Size, Vector3 Center)? ObndFootprint(string baseKey)
    {
        var bounds = _reader.BoundsOf(baseKey);
        return WorkshopFootprint.Probe(bounds, WorldScale.Fo4ToGodot);
    }

    private SnapPointSet SnapsOf(string baseKey) =>
        _snaps.TryGetValue(baseKey, out var cached) ? cached : _snaps[baseKey] = WorkshopSnap.Read(baseKey);

    private (SnapMatch Match, Node3D Neighbor)? Snap(string baseKey, Vector3 candidate, double yaw)
    {
        var held = SnapsOf(baseKey).Points;
        if (held.Count == 0 || GetTree() is null || EngineDefaultSettings.Number(WorkshopSnap.RadiusSetting) is not { } radius) return null;
        var world = new List<SnapPoint>();
        var owners = new List<Node3D>();
        foreach (var child in GetTree().GetNodesInGroup(BuiltObjectGroups.BuiltGroup))
        {
            if (child is not Node3D node || node == _ghost || node == _held || !GodotObject.IsInstanceValid(node) || !node.HasMeta("fo4_base_form_key")) continue;
            foreach (var point in SnapsOf(node.GetMeta("fo4_base_form_key").AsString()).Points)
            {
                world.Add(point with { Position = node.GlobalTransform * point.Position, Yaw = (float)(point.Yaw + node.GlobalRotation.Y) });
                owners.Add(node);
            }
        }
        return WorkshopSnap.Best(held, candidate, yaw, world, radius * WorldScale.Fo4ToGodot, _area) is { } match ? (match, owners[match.World]) : null;
    }

    public bool TryStore(string targetId)
    {
        if (Aimed() is not { Storable: true } target || target.Id != targetId || _aimedNode is not { } node) return false;
        if (!Scrappable(node) || node.GetMeta("fo4_form_key").AsString() != targetId || HoldsItems(node, targetId)) return false;
        var baseKey = node.HasMeta("fo4_base_form_key") ? node.GetMeta("fo4_base_form_key").AsString() : string.Empty;
        var built = node.HasMeta(BuiltObjectSpawner.BuiltMeta);
        if (!_places(baseKey, built)) return false;
        if (NetContainerWorkshopBridge.IsRemoteClient)
        {
            var workshopId = WorkshopBenches.WorkshopId(_bench.GetTree(), _bench);
            return NetContainerWorkshopBridge.TryRequestWorkshopStore(workshopId, targetId, baseKey);
        }
        var storeCellKey = OwningCellKey(node) ?? CellOf(node)?.GetMeta(CellCompiler.CellFormKeyMetadata).AsString() ?? string.Empty;
        var storeBounds = NavObstacleBinder.MeasureWorldBounds(node);
        if (!WorkshopScrapRelease.TryRelease(targetId, built, node.QueueFree, BuiltObjectLedger.Current, ContainerLedger.Current, SettlerAssignments.Current, WorkshopPowerGrid.Current))
            return false;
        if (!string.IsNullOrWhiteSpace(storeCellKey) && storeBounds is { } bounds)
        {
            if (built) NavService.NotifyObjectRemoved(node, targetId, storeCellKey, bounds, NavGeometryHarvest.IsStructuralBuild(bounds));
            else NavService.NotifyStaticScrapped(node, targetId, storeCellKey, bounds);
        }
        if (!string.IsNullOrEmpty(baseKey)) _stored.Add(baseKey, 1);
        _aimedFrame = ulong.MaxValue;
        _aimedNode = null;
        return true;
    }

    public bool TryMove(string targetId)
    {
        if (Aimed() is not { Selectable: true } target || target.Id != targetId || _aimedNode is not { } node) return false;
        if (!Scrappable(node) || node.GetMeta("fo4_form_key").AsString() != targetId) return false;
        if (!node.HasMeta(BuiltObjectSpawner.BuiltMeta)) return false;
        _held = node;
        _heldHome = (node.GlobalPosition, node.GlobalRotation, NavObstacleBinder.MeasureWorldBounds(node));
        _yaw = node.GlobalRotation.Y - CameraYaw();
        HideFromPhysics(node);
        NavAuthoredRuntime.SetEmbeddedActive(node, false);
        _aimedFrame = ulong.MaxValue;
        _aimedNode = null;
        BuiltObjectLedger.Current.Grab(targetId);
        return true;
    }

    public bool RepositionHeld(string targetId)
    {
        if (_held is not { } held || !GodotObject.IsInstanceValid(held) || targetId != held.GetMeta("fo4_form_key").AsString()) return false;
        if (HeldPlacementStatus(held, out var validatedRotation) != PlacementStatus.Valid) return false;
        if (CellOf(held) is not { } targetCell || targetCell != _cell) return false;
        var cellKey = targetCell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
        var oldBounds = _heldHome?.Bounds;
        var local = targetCell.ToLocal(_point);
        var yaw = validatedRotation.Y - targetCell.GlobalRotation.Y;
        if (!BuiltObjectLedger.Current.TryMove(targetId, local.X, local.Y, local.Z, yaw)) return false;
        if (!string.IsNullOrWhiteSpace(cellKey) && oldBounds is { } bounds)
            NavService.NotifyObjectRemoved(held, targetId, cellKey, bounds, NavGeometryHarvest.IsStructuralBuild(bounds));
        held.GlobalPosition = _point;
        held.GlobalRotation = validatedRotation;
        RestoreLayers();
        BuiltObjectSpawner.NotifyNavPlaced(held, targetId, cellKey);
        var power = WorkshopPowerGrid.Current.NodeOf(targetId);
        if (power is not null)
            WorkshopPowerGrid.Current.Register(power with { X = _point.X, Y = _point.Y, Z = _point.Z });
        ForgetHeld();
        _aimedFrame = ulong.MaxValue;
        return true;
    }

    public bool ReleaseHeldMove(string targetId)
    {
        if (_held is not { } held || !GodotObject.IsInstanceValid(held) || targetId != held.GetMeta("fo4_form_key").AsString()) return false;
        CancelHeld();
        _aimedFrame = ulong.MaxValue;
        return true;
    }

    private void RestoreHeld()
    {
        if (_held is not { } held || !GodotObject.IsInstanceValid(held) || _heldHome is not { } home) return;
        held.GlobalPosition = home.Position;
        held.GlobalRotation = home.Rotation;
    }

    private void CancelHeld()
    {
        if (_held is not { } held || !GodotObject.IsInstanceValid(held) || _heldHome is not { } home)
        {
            ForgetHeld();
            return;
        }
        var token = held.GetMeta("fo4_form_key").AsString();
        var cellKey = OwningCellKey(held) ?? string.Empty;
        RestoreHeld();
        ForgetHeld();
        if (string.IsNullOrWhiteSpace(cellKey)) return;
        NavTileBaker.NotifyCellGeometryChanged(cellKey);
        if (home.Bounds is not { } bounds) return;
        NavService.NotifyObjectRemoved(held, token, cellKey, bounds, NavGeometryHarvest.IsStructuralBuild(bounds));
        BuiltObjectSpawner.NotifyNavPlaced(held, token, cellKey);
    }

    // A carried piece must not push the player, so it is off every collision layer until put down.
    private void HideFromPhysics(Node node)
    {
        if (node is CollisionObject3D body) { _heldLayers.Add((body, body.CollisionLayer)); body.CollisionLayer = 0; }
        foreach (var child in node.GetChildren()) HideFromPhysics(child);
    }

    private void RestoreLayers()
    {
        foreach (var (body, layer) in _heldLayers)
            if (GodotObject.IsInstanceValid(body)) body.CollisionLayer = layer;
        _heldLayers.Clear();
    }

    private void ForgetHeld()
    {
        RestoreLayers();
        if (_held is { } held && GodotObject.IsInstanceValid(held)) NavAuthoredRuntime.SetEmbeddedActive(held, true);
        _held = null;
        _heldHome = null;
        _yaw = 0;
    }

    private PlacementStatus HeldPlacementStatus(Node3D held, out Vector3 validatedRotation)
    {
        var previousGhost = _ghost;
        var previousSceneFor = _sceneFor;
        var previousFootprint = _footprint;
        var previousPoint = _point;
        var previousCell = _cell;
        var previousVisible = held.Visible;
        validatedRotation = held.GlobalRotation;
        var token = held.GetMeta("fo4_form_key").AsString();
        var baseKey = held.GetMeta("fo4_base_form_key").AsString();
        _ghost = held;
        _sceneFor = token;
        _footprint = WorkshopSnap.Grounded(WorkshopFootprint.Union(FootprintOf(held), ObndFootprint(baseKey)), SnapsOf(baseKey).GroundHeight);
        PlacementStatus status = PlacementStatus.Unsupported;
        Node3D? resolvedCell = null;
        try
        {
            status = QueryPlacementSpot(baseKey);
            resolvedCell = _cell;
            if (status == PlacementStatus.Valid) validatedRotation = held.GlobalRotation;
            return status;
        }
        finally
        {
            held.Visible = previousVisible;
            _ghost = previousGhost;
            _sceneFor = previousSceneFor;
            _footprint = previousFootprint;
            if (status != PlacementStatus.Valid) _point = previousPoint;
            _cell = status == PlacementStatus.Valid ? resolvedCell : previousCell;
        }
    }

    private Godot.Collections.Array<Rid> HeldExclude()
    {
        var exclude = new Godot.Collections.Array<Rid> { _player.GetRid() };
        if (_held is { } held && GodotObject.IsInstanceValid(held)) CollectRids(held, exclude);
        return exclude;
    }

    private static void CollectRids(Node node, Godot.Collections.Array<Rid> exclude)
    {
        if (node is CollisionObject3D body) exclude.Add(body.GetRid());
        foreach (var child in node.GetChildren()) CollectRids(child, exclude);
    }

    private PlacementStatus QueryPlacementSpot(string baseKey)
    {
        var camera = _cameraRig.Camera.GlobalTransform;
        var from = camera.Origin;
        var reach = (float)_qol.Transform.EffectiveReach(_qol.Options);
        var query = PhysicsRayQueryParameters3D.Create(from, from - camera.Basis.Z * reach);
        query.Exclude = HeldExclude();
        query.CollisionMask = PhysicsLayers.FlightMask;
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        var hasHit = hit.Count > 0;
        var hitNormal = hasHit ? (Vector3)hit["normal"] : Vector3.Up;
        if (!hasHit && !_qol.Options.PlaceInRed)
        {
            _ghost!.Visible = false;
            return PlacementStatus.NeedsTerrain;
        }
        var groundPoint = hasHit ? (Vector3)hit["position"] : from - camera.Basis.Z * reach;
        _cell = (hasHit ? CellOf(hit["collider"].As<Node>()) : null) ?? CellOf(_bench);
        _ghost!.Visible = true;
        var yaw = (float)(CameraYaw() + _yaw + _qol.Transform.YawOffset);
        var userRotation = Basis.FromEuler(new Vector3((float)_qol.Transform.Pitch, yaw, (float)_qol.Transform.Roll));
        if (_qol.Options.AlignToSurface && hasHit && hitNormal.LengthSquared() > 0.001f)
            _ghost.GlobalBasis = new Basis(new Quaternion(Vector3.Up, hitNormal.Normalized())) * userRotation;
        else
            _ghost.GlobalBasis = userRotation;
        var scale = (float)_qol.Transform.Scale;
        _ghost.Scale = new Vector3(scale, scale, scale);
        var footprint = _footprint;
        var origin = _qol.Options.AllowOutsideArea
            ? (footprint is { } sizedArea ? WorkshopFootprint.GroundedOrigin(groundPoint, _ghost.GlobalBasis, sizedArea) : groundPoint)
            : WorkshopFootprint.PlacementOrigin(groundPoint, _ghost.GlobalBasis, footprint, _area);
        Node3D? snappedTo = null;
        var rawStatus = hasHit && hitNormal.Y >= MinUpright ? PlacementStatus.Valid : PlacementStatus.NeedsTerrain;
        if (!_qol.Options.SnapToGrid && (_qol.Options.AllowOutsideArea || _area(groundPoint)) && Snap(baseKey, origin ?? groundPoint, yaw) is var (match, neighbor))
        {
            snappedTo = neighbor;
            _point = match.Origin;
            _ghost.GlobalRotation = new Vector3((float)_qol.Transform.Pitch, match.Yaw, (float)_qol.Transform.Roll);
            rawStatus = PlacementStatus.Valid;
        }
        else if (origin is not { } free)
        {
            _ghost.Visible = false;
            return PlacementStatus.OutsideArea;
        }
        else if (rawStatus != PlacementStatus.Valid && !_qol.Options.PlaceInRed)
        {
            _ghost.Visible = false;
            return PlacementStatus.NeedsTerrain;
        }
        else
        {
            _point = free;
        }
        _point += Vector3.Up * (float)_qol.Transform.HeightOffset;
        if (_qol.Options.SnapToGrid)
        {
            var snapped = WorkshopGhostTransform.SnapPosition(_point.X, _point.Y, _point.Z, _qol.Options.GridSize);
            _point = new Vector3((float)snapped.X, (float)snapped.Y, (float)snapped.Z);
        }
        _ghost.GlobalPosition = _point;
        if (_cell is null)
        {
            _qol.ApplyGhostTint(PlacementStatus.Unsupported);
            return PlacementStatus.Unsupported;
        }
        if (rawStatus == PlacementStatus.Valid && snappedTo is null && footprint is { } sized && !FootprintSupported(_ghost.GlobalTransform, sized))
            rawStatus = PlacementStatus.NeedsTerrain;
        if (rawStatus == PlacementStatus.Valid)
        {
            Shape3D shape = footprint is { } probe ? new BoxShape3D { Size = probe.Size * scale } : new SphereShape3D { Radius = ClearRadius * scale };
            var exclude = HeldExclude();
            if (snappedTo is not null) CollectRids(snappedTo, exclude);
            var overlap = new PhysicsShapeQueryParameters3D
            {
                Shape = shape,
                Transform = footprint is { } at ? _ghost.GlobalTransform * new Transform3D(Basis.Identity, at.Center) : new Transform3D(Basis.Identity, _point + Vector3.Up * (ClearRadius + 0.2f)),
                CollisionMask = PhysicsLayers.FlightMask,
                Exclude = exclude,
            };
            try
            {
                if (GetWorld3D().DirectSpaceState.IntersectShape(overlap, 1).Count > 0)
                    rawStatus = PlacementStatus.Blocked;
            }
            finally
            {
                overlap.Dispose();
                shape.Dispose();
            }
        }
        _qol.ApplyGhostTint(rawStatus);
        return rawStatus;
    }

    private bool FootprintSupported(Transform3D ghost, (Vector3 Size, Vector3 Center) probe)
    {
        var space = GetWorld3D().DirectSpaceState;
        foreach (var point in WorkshopFootprint.SupportPoints(probe))
        {
            var world = ghost * point;
            var ray = PhysicsRayQueryParameters3D.Create(world + Vector3.Up * WorkshopFootprint.SupportRise, world - Vector3.Up * WorkshopFootprint.SupportDrop);
            ray.Exclude = HeldExclude();
            ray.CollisionMask = PhysicsLayers.FlightMask;
            var hit = space.IntersectRay(ray);
            if (hit.Count == 0 || ((Vector3)hit["normal"]).Y < MinUpright) return false;
        }
        return true;
    }

    private static (Vector3 Size, Vector3 Center)? FootprintOf(Node3D ghost)
    {
        var inverse = ghost.GlobalTransform.AffineInverse();
        Aabb? merged = null;
        AccumulateFootprint(ghost, inverse, ref merged);
        return merged is { } measured ? WorkshopFootprint.Probe(measured) : null;
    }

    private static void AccumulateFootprint(Node node, Transform3D inverse, ref Aabb? merged)
    {
        if (node is GeometryInstance3D geometry)
            merged = WorkshopFootprint.Include(merged, inverse * geometry.GlobalTransform, geometry.GetAabb());
        if (node is CollisionShape3D { Disabled: false, Shape: { } shape } collider && NavObstacleBinder.TryShapeLocalAabb(shape, out var localBox))
            merged = WorkshopFootprint.Include(merged, inverse * collider.GlobalTransform, localBox);
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
            AccumulateFootprint(node.GetChild(i), inverse, ref merged);
    }

    public bool PlaceGhostPiece(string recipeId)
    {
        if (_ghost is not { Visible: true } || _cell is null || RecipeBaseKey(recipeId) is not { } baseKey) return false;
        if (NetContainerWorkshopBridge.IsRemoteClient)
        {
            var remoteWorkshopId = WorkshopBenches.WorkshopId(_bench.GetTree(), _bench);
            return NetContainerWorkshopBridge.TryRequestWorkshopPlace(remoteWorkshopId, recipeId, _ghost.GlobalTransform);
        }
        var local = _cell.ToLocal(_point);
        var cellKey = _cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
        var euler = _ghost.GlobalBasis.GetEuler();
        var built = BuiltObjectLedger.Current.Add(cellKey, recipeId, baseKey,
            local.X, local.Y, local.Z, euler.Y - _cell.GlobalRotation.Y,
            euler.X, euler.Z, _qol.Transform.Scale, _qol.Options.ActiveLayer);
        var workshopId = WorkshopBenches.WorkshopId(_bench.GetTree(), _bench);
        BuiltObjectLedger.Current.Claim(built.Token, workshopId);
        var usedDeleted = WorkshopDeletedItems.Current.UseDeletedItem(workshopId, baseKey);
        _lastToken = built.Token;
        _lastConsumedDeleted = usedDeleted ? (built.Token, workshopId, baseKey) : null;
        try
        {
            if (BuiltObjectSpawner.SpawnBuiltObject(_cell, built) is { } node)
            {
                _lastToken = built.Token;
                _aimedNode = node;
                _qol.RecordPlaced(built, _cell);
                return true;
            }
        }
        catch
        {
            Undo(recipeId);
            throw;
        }
        Undo(recipeId);
        return false;
    }

    public void Undo(string recipeId)
    {
        if (_lastToken is not { } token) return;
        Node3D? spawned = null;
        string cellKey = string.Empty;
        if (_cell is { } host)
        {
            cellKey = host.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
            spawned = host.GetNodeOrNull<Node3D>(new NodePath("Built_" + token[BuiltObjectLedger.TokenPrefix.Length..]));
        }
        if (spawned is not null)
        {
            var bounds = NavObstacleBinder.MeasureWorldBounds(spawned);
            bool structural = bounds is { } measured && NavGeometryHarvest.IsStructuralBuild(measured);
            if (bounds is { } worldBounds) NavService.NotifyObjectRemoved(spawned, token, cellKey, worldBounds, structural);
            else NavService.NotifyObjectRemoved(spawned, token, cellKey, default);
        }
        else
        {
            NavService.NotifyObjectRemoved(null, token, cellKey, default);
        }
        if (_lastConsumedDeleted is { } consumed && string.Equals(consumed.Token, token, StringComparison.Ordinal))
        {
            WorkshopDeletedItems.Current.AddDeletedItem(consumed.WorkshopId, consumed.BaseKey, 1u);
            _lastConsumedDeleted = null;
        }
        BuiltObjectLedger.Current.Remove(token);
        WorkshopPowerGrid.Current.ObjectGone(token);
        SettlerAssignments.Current.ObjectGone(token);
        spawned?.QueueFree();
        _lastToken = null;
        _lastConsumedDeleted = null;
    }

    internal double? TriangleCountOf(string recipeId) =>
        RecipeBaseKey(recipeId) is { } baseKey ? CostOfBase(baseKey)?.Triangles : null;

    internal double? DrawCountOf(string recipeId) =>
        RecipeBaseKey(recipeId) is { } baseKey ? CostOfBase(baseKey)?.Draws : null;

    private (double Triangles, double Draws)? CostOfBase(string baseKey)
    {
        if (_costs.TryGetValue(baseKey, out var cached)) return cached;
        var scene = BuiltObjectSpawner.SceneOf(baseKey);
        if (scene is null || BuiltObjectSpawner.InstantiateBuilt(scene) is not { } node)
            return _costs[baseKey] = null;
        try
        {
            return _costs[baseKey] = MeshCost(node);
        }
        finally
        {
            node.Free();
        }
    }

    private static (double Triangles, double Draws) MeshCost(Node3D root)
    {
        var total = (Triangles: 0.0, Draws: 0.0);
        AccumulateCost(root, ref total);
        return total;
    }

    private static void AccumulateCost(Node node, ref (double Triangles, double Draws) total)
    {
        if (node is MeshInstance3D mesh && mesh.Mesh is { } rendered) AddSurfaces(rendered, ref total);
        foreach (var child in node.GetChildren()) AccumulateCost(child, ref total);
    }

    private static void AddSurfaces(Mesh mesh, ref (double Triangles, double Draws) total)
    {
        for (var surface = 0; surface < mesh.GetSurfaceCount(); surface++)
        {
            if (mesh is ArrayMesh array && array.SurfaceGetPrimitiveType(surface) != Mesh.PrimitiveType.Triangles) continue;
            total.Triangles += SurfaceTriangleCount(mesh, surface);
            total.Draws++;
        }
    }

    private static double SurfaceTriangleCount(Mesh mesh, int surface)
    {
        var arrays = mesh.SurfaceGetArrays(surface);
        try
        {
            if ((int)Mesh.ArrayType.Index < arrays.Count && arrays[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.Nil)
                return arrays[(int)Mesh.ArrayType.Index].AsInt32Array().Length / 3.0;
            return arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length / 3.0;
        }
        finally
        {
            arrays.Dispose();
        }
    }

    private static string WireId((string A, string B) wire) => $"Wire:{wire.A}|{wire.B}";

    public WorkshopTarget? Aimed()
    {
        var frame = Engine.GetProcessFrames();
        if (frame == _aimedFrame) return _shownTarget;
        _aimedFrame = frame;
        var found = AimedObject();
        _aimedWire = _held is null && found is not { PowerConnectable: true } ? AimedWire() : null;
        return _shownTarget = _aimedWire is { } wire ? new WorkshopTarget(WireId(wire), "Wire") { Scrappable = true } : found;
    }

    private (string A, string B)? AimedWire()
    {
        if (WorkshopPowerGrid.Current.Wires.Count == 0) return null;
        var from = _cameraRig.GlobalPosition;
        var to = from - _cameraRig.Camera.GlobalTransform.Basis.Z * Reach;
        var query = PhysicsRayQueryParameters3D.Create(from, to);
        query.Exclude = HeldExclude();
        query.CollisionMask = PhysicsLayers.FlightMask;
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        return WorkshopPowerWireRenderer.WireAlong(from, hit.Count == 0 ? to : (Vector3)hit["position"], WireAimRadius, _removalArea);
    }

    private WorkshopTarget? AimedObject()
    {
        if ((_held ?? _aim?.Invoke()) is not { } node || !Scrappable(node))
        {
            _aimedNode = null;
            return _aimedTarget = null;
        }
        var now = Time.GetTicksMsec();
        if (node != _aimedNode || Damaged(_aimedKey) != _aimedDamaged || (now >= _nextAimReadMs && (_retryAim || node.IsInGroup("containers"))))
        {
            _aimedNode = node;
            _nextAimReadMs = now + 1000;
            var key = _aimedKey = node.GetMeta("fo4_form_key").AsString();
            _aimedDamaged = Damaged(key);
            var beforeRead = _reader.FailureCount;
            var holds = HoldsItems(node, key);
            var stuck = holds && !CanEmpty(node, key);
            var isBuilt = node.HasMeta(BuiltObjectSpawner.BuiltMeta);
            var isLocked = isBuilt && BuiltObjectLedger.Current.Find(key)?.Locked == true;
            var baseKey = node.GetMeta("fo4_base_form_key").AsString();
            _aimedTarget = _rules.TargetFor(key, baseKey, stuck || isLocked, isBuilt) is { } aimed
                ? aimed with { Selectable = aimed.Selectable && !isLocked, Storable = aimed.Storable && !holds && !isLocked }
                : (!isLocked && _qol.Options.ScrapAnything && !node.IsInGroup("actors")
                    ? new WorkshopTarget(key, _reader.Name(baseKey) ?? _reader.EditorId(baseKey) ?? baseKey) { Scrappable = true, ScrapBlocked = stuck }
                    : null);
            if (_aimedTarget is { } found) _aimedTarget = WithDamage(found, node.GetMeta("fo4_base_form_key").AsString());
            _retryAim = beforeRead != _reader.FailureCount;
        }
        return _aimedTarget;
    }

    private WorkshopTarget WithDamage(WorkshopTarget target, string baseKey)
    {
        if (!_aimedDamaged) return target;
        if (BenchRules.HasKeyword(_reader, _reader.KeywordsOf(baseKey).ToArray(), "WorkshopNoRepairKeyword_DO")) return target;
        var cost = _repairCost?.Invoke(baseKey);
        return target with { Repairable = true, RepairBlocked = cost is null, RepairCost = cost ?? [] };
    }

    private static bool Damaged(string key) =>
        NativeWorldState.Current.DamageOf(key) > 0 || NativeWorldState.Current.Destruction.Of(key) is not null || DestroyedReferences.Current.Contains(key);

    public bool Repair(string targetId)
    {
        if (Aimed() is not { Repairable: true } target || target.Id != targetId) return false;
        DestructibleHost.Repair(targetId);
        NativeWorldState.Current.ClearDamage(targetId);
        DestroyedReferences.Current.Set(targetId, false);
        BuiltObjectLedger.Current.Repair(targetId);
        _aimedFrame = ulong.MaxValue;
        _aimedNode = null;
        return true;
    }

    public WorkshopSettlerCard? AimedSettler()
    {
        Aimed();
        if (_aimedNode is not { } node || !node.IsInGroup("actors"))
        {
            _cardNode = null;
            return _card = null;
        }
        if (node != _cardNode)
        {
            _cardNode = node;
            _card = _settlerCard(node);
        }
        return _card;
    }

    private bool Scrappable(Node3D node) =>
        GodotObject.IsInstanceValid(node) && node != _bench && !node.IsQueuedForDeletion()
        && node.HasMeta("fo4_form_key") && node.HasMeta("fo4_base_form_key") && _removalArea(node.GlobalPosition);

    private static bool HoldsItems(Node node, string key) => node.IsInGroup("containers") &&
        WorkshopScrapRules.HoldsItems(ContainerLedger.Current.Find(key), node.HasMeta(BuiltObjectSpawner.BuiltMeta), () => RadicleContainerSeed.Stacks(key));

    private static bool CanEmpty(Node node, string key) => !ContainerLedger.Current.HoldsTrackedReference(key)
        && (ContainerLedger.Current.Find(key) is not null || (!node.HasMeta(BuiltObjectSpawner.BuiltMeta) && RadicleContainerSeed.Stacks(key) is not null));

    private bool EmptyIntoWorkbench(string key) =>
        !ContainerLedger.Current.HoldsTrackedReference(key) && _bench.HasMeta("fo4_form_key")
        && ContentsOf(key) is { } source && ContentsOf(_bench.GetMeta("fo4_form_key").AsString()) is { } workbench
        && WorkshopScrapRules.MoveContents(source, workbench);

    private static PlayerItems? ContentsOf(string key) =>
        ContainerLedger.Current.Find(key) ?? (RadicleContainerSeed.Stacks(key) is { } seed ? ContainerLedger.Current.Freeze(key, seed) : null);

    public bool Scrap(string targetId)
    {
        if (Aimed() is not { } target || target.Id != targetId) return false;
        if (_aimedWire is { } wire)
        {
            _aimedFrame = ulong.MaxValue;
            return WorkshopPowerGrid.Current.Disconnect(wire.A, wire.B);
        }
        if (_aimedNode is not { } node) return false;
        if (!Scrappable(node) || node.GetMeta("fo4_form_key").AsString() != targetId) return false;
        if (HoldsItems(node, targetId) && !EmptyIntoWorkbench(targetId)) return false;
        if (node == _held) RestoreHeld();
        var scrapCellKey = OwningCellKey(node) ?? CellOf(node)?.GetMeta(CellCompiler.CellFormKeyMetadata).AsString() ?? string.Empty;
        var scrapBounds = NavObstacleBinder.MeasureWorldBounds(node) ?? new NavAabb((float)node.GlobalPosition.X, (float)node.GlobalPosition.Y, (float)node.GlobalPosition.Z, (float)node.GlobalPosition.X, (float)node.GlobalPosition.Y, (float)node.GlobalPosition.Z);
        var isBuilt = node.HasMeta(BuiltObjectSpawner.BuiltMeta);
        var baseKey = node.HasMeta("fo4_base_form_key") ? node.GetMeta("fo4_base_form_key").AsString() : string.Empty;
        bool structural = NavGeometryHarvest.IsStructuralBuild(scrapBounds);
        if (!WorkshopScrapRelease.TryRelease(targetId, isBuilt, node.QueueFree, BuiltObjectLedger.Current, ContainerLedger.Current, SettlerAssignments.Current, WorkshopPowerGrid.Current))
        {
            GD.PushWarning($"[Workshop] {targetId}: scrap release failed; navcut left in place.");
            return false;
        }
        if (!string.IsNullOrWhiteSpace(baseKey))
            WorkshopDeletedItems.Current.AddDeletedItem(WorkshopBenches.WorkshopId(_bench.GetTree(), _bench), baseKey, 1u);
        if (node == _held) ForgetHeld();
        if (!string.IsNullOrWhiteSpace(scrapCellKey))
        {
            if (isBuilt) NavService.NotifyObjectRemoved(node, targetId, scrapCellKey, scrapBounds, structural);
            else NavService.NotifyStaticScrapped(node, targetId, scrapCellKey, scrapBounds);
        }
        _aimedFrame = ulong.MaxValue;
        _aimedNode = null;
        return true;
    }

    private string? OwningCellKey(Node? node)
    {
        for (var cur = node; cur is not null; cur = cur.GetParent())
            if (cur.HasMeta(CellCompiler.CellFormKeyMetadata))
                return cur.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
        return _cell is not null && _cell.HasMeta(CellCompiler.CellFormKeyMetadata)
            ? _cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString()
            : null;
    }

    private string? RecipeBaseKey(string recipeId)
    {
        if (_bases.TryGetValue(recipeId, out var cached)) return cached;
        var beforeRead = _reader.FailureCount;
        var created = RecordRows.RecipeHeader(_reader, recipeId)?.Created;
        if (beforeRead != _reader.FailureCount) return null;
        return _bases[recipeId] = created;
    }

    private bool EnsureGhost(string recipeId, string baseKey)
    {
        if (_unsupported.Contains(recipeId)) return false;
        if (_sceneFor != recipeId)
        {
            FreeGhost();
            DisposeScene();
            _scene = BuiltObjectSpawner.SceneOf(baseKey);
            _sceneFor = recipeId;
        }
        if (_scene is null) return UnsupportedStatus(recipeId);
        if (_ghost is null || !IsInstanceValid(_ghost))
        {
            _ghost = BuiltObjectSpawner.InstantiateBuilt(_scene);
            if (_ghost is null)
            {
                DisposeScene();
                return UnsupportedStatus(recipeId);
            }
            Fade(_ghost);
            _qol.ApplyGhostOverlay(_ghost);
            AddChild(_ghost);
            _footprint = WorkshopSnap.Grounded(WorkshopFootprint.Union(FootprintOf(_ghost), ObndFootprint(baseKey)), SnapsOf(baseKey).GroundHeight);
        }
        return true;
    }

    private bool UnsupportedStatus(string recipeId)
    {
        _unsupported.Add(recipeId);
        return false;
    }

    private void DisposeScene()
    {
        _scene?.Dispose();
        _scene = null;
    }

    private void FreeGhost()
    {
        if (_ghost is { } ghost && IsInstanceValid(ghost)) ghost.QueueFree();
        _ghost = null;
    }

    public void ClearGhost()
    {
        FreeGhost();
        DisposeScene();
        _sceneFor = null;
    }

    private static void Fade(Node node)
    {
        if (node is GeometryInstance3D mesh) mesh.Transparency = 0.5f;
        if (node is CollisionObject3D body) body.CollisionLayer = 0;
        foreach (var child in node.GetChildren()) Fade(child);
    }

    public static Node3D? CellOf(Node? node)
    {
        for (; node is not null; node = node.GetParent())
            if (node is Node3D spatial && spatial.HasMeta(CellCompiler.CellFormKeyMetadata)) return spatial;
        return null;
    }
}
}
