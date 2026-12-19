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
}

public partial class WorkshopScene : Node3D
{
    private const float Reach = 8f;
    private const float MinUpright = 0.6f;
    private const float ClearRadius = 0.25f;
    private const float SnapDistance = 0.5f;

    private readonly IRecordReader _reader;
    private readonly WorkshopScrapRules _rules;
    private readonly CharacterBody3D _player;
    private readonly Action<Vector2>? _lookRelative;
    private readonly Func<bool> _isTop;
    private readonly HashSet<string> _unsupported = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _bases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double?> _triangleCounts = new(StringComparer.OrdinalIgnoreCase);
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
    private Vector3 _point;
    private Node3D? _cell;
    private bool _looking;
    private bool _shiftReleased;
    private ulong _aimedFrame = ulong.MaxValue;
    private Node3D? _aimedNode;
    private WorkshopTarget? _aimedTarget;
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

    public WorkshopScene(IRecordReader reader, IReadOnlyCollection<string> workbenchKeywords, CharacterBody3D player, Node3D bench, WorkshopSceneOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _places = (baseKey, built) => options.Places(baseKey, built) && TriangleCountOfBase(baseKey) is not null;
        _reader = reader;
        _rules = new WorkshopScrapRules(reader, workbenchKeywords, _places);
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
        ProcessMode = ProcessModeEnum.Always;
    }

    public WorkshopSettlement? DefenseStrip() => _defense?.Strip(_bench, _area);

    public bool IsOutsideArea() => !GodotObject.IsInstanceValid(_player) || !_player.IsInsideTree() || !_area(_player.GlobalPosition);

    public WorkshopSettlement? LiveSettlement(IWorkshopCatalog catalog)
    {
        var strip = DefenseStrip();
        var limit = catalog.AmountLimit;
        if (limit <= 0) return strip;
        var size = catalog.UsedAmount / limit;
        if (!double.IsFinite(size)) return strip;
        var clamped = Math.Clamp(size, 0.0, 1.0);
        return strip is null
            ? new WorkshopSettlement { BuildSize = clamped, ReadoutVisible = true }
            : strip with { BuildSize = clamped, ReadoutVisible = true };
    }

    public override void _ExitTree()
    {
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
        var want = _isTop() && shift && _shiftReleased;
        if (want && !_looking) BeginLook();
        else if (!want) EndLook();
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
        if (_looking && @event is InputEventMouseMotion motion) _lookRelative?.Invoke(motion.Relative);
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
        return QueryPlacementSpot();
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

    private Vector3 SnapOffset(Vector3 candidate)
    {
        if (_ghost is null || _footprint is null || GetTree() is null) return Vector3.Zero;
        var best = Vector3.Zero;
        foreach (var child in GetTree().GetNodesInGroup(BuiltObjectGroups.BuiltGroup))
        {
            if (child is not Node3D node || node == _ghost || node == _held || !GodotObject.IsInstanceValid(node)) continue;
            var delta = WorkshopFootprint.SnapDelta(candidate, _footprint, FootprintOf(node), node.GlobalTransform, SnapDistance);
            if (delta.LengthSquared() > 0f && (best == Vector3.Zero || delta.Length() < best.Length())) best = delta;
        }
        return best;
    }

    public bool TryStore(string targetId)
    {
        if (Aimed() is not { Storable: true } target || target.Id != targetId || _aimedNode is not { } node) return false;
        if (!Scrappable(node) || node.GetMeta("fo4_form_key").AsString() != targetId || HoldsItems(node, targetId)) return false;
        var baseKey = node.GetMeta("fo4_base_form_key").AsString();
        var built = node.HasMeta(BuiltObjectSpawner.BuiltMeta);
        if (!_places(baseKey, built)) return false;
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
            WorkshopPowerGrid.Current.Register(power with { X = local.X, Y = local.Y, Z = local.Z });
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
        _footprint = WorkshopFootprint.Union(FootprintOf(held), ObndFootprint(baseKey));
        PlacementStatus status = PlacementStatus.Unsupported;
        Node3D? resolvedCell = null;
        try
        {
            status = QueryPlacementSpot();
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

    private PlacementStatus QueryPlacementSpot()
    {
        var camera = _cameraRig.Camera.GlobalTransform;
        var from = _cameraRig.GlobalPosition;
        var query = PhysicsRayQueryParameters3D.Create(from, from - camera.Basis.Z * Reach);
        query.Exclude = HeldExclude();
        query.CollisionMask = PhysicsLayers.FlightMask;
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0 || ((Vector3)hit["normal"]).Y < MinUpright)
        {
            _ghost!.Visible = false;
            return PlacementStatus.NeedsTerrain;
        }
        var groundPoint = (Vector3)hit["position"];
        _cell = CellOf(hit["collider"].As<Node>()) ?? CellOf(_bench);
        _ghost!.Visible = true;
        _ghost.GlobalRotation = new Vector3(0f, CameraYaw() + _yaw, 0f);
        var footprint = _footprint;
        if (WorkshopFootprint.PlacementOrigin(groundPoint, _ghost.GlobalBasis, footprint, _area) is not { } origin)
        {
            _ghost.Visible = false;
            return PlacementStatus.OutsideArea;
        }
        var snapped = origin + SnapOffset(origin);
        _point = _area(snapped) ? snapped : origin;
        _ghost.GlobalPosition = _point;
        if (_cell is null) return PlacementStatus.Unsupported;
        if (footprint is { } sized && !FootprintSupported(_ghost.GlobalTransform, sized)) return PlacementStatus.NeedsTerrain;
        Shape3D shape = footprint is { } probe ? new BoxShape3D { Size = probe.Size } : new SphereShape3D { Radius = ClearRadius };
        var overlap = new PhysicsShapeQueryParameters3D
        {
            Shape = shape,
            Transform = footprint is { } at ? _ghost.GlobalTransform * new Transform3D(Basis.Identity, at.Center) : new Transform3D(Basis.Identity, _point + Vector3.Up * (ClearRadius + 0.2f)),
            CollisionMask = PhysicsLayers.FlightMask,
            Exclude = HeldExclude(),
        };
        try
        {
            return GetWorld3D().DirectSpaceState.IntersectShape(overlap, 1).Count > 0 ? PlacementStatus.Blocked : PlacementStatus.Valid;
        }
        finally
        {
            overlap.Dispose();
            shape.Dispose();
        }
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
        var local = _cell.ToLocal(_point);
        var cellKey = _cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
        var built = BuiltObjectLedger.Current.Add(cellKey, recipeId, baseKey,
            local.X, local.Y, local.Z, _ghost.GlobalRotation.Y - _cell.GlobalRotation.Y);
        BuiltObjectLedger.Current.Claim(built.Token, WorkshopBenches.WorkshopId(_bench.GetTree(), _bench));
        _lastToken = built.Token;
        try
        {
            if (BuiltObjectSpawner.SpawnBuiltObject(_cell, built) is { } node)
            {
                _lastToken = built.Token;
                _aimedNode = node;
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
        BuiltObjectLedger.Current.Remove(token);
        WorkshopPowerGrid.Current.ObjectGone(token);
        SettlerAssignments.Current.ObjectGone(token);
        spawned?.QueueFree();
        _lastToken = null;
    }

    internal double? TriangleCountOf(string recipeId) =>
        RecipeBaseKey(recipeId) is { } baseKey ? TriangleCountOfBase(baseKey) : null;

    private double? TriangleCountOfBase(string baseKey)
    {
        if (_triangleCounts.TryGetValue(baseKey, out var cached)) return cached;
        var scene = BuiltObjectSpawner.SceneOf(baseKey);
        if (scene is null || BuiltObjectSpawner.InstantiateBuilt(scene) is not { } node)
            return _triangleCounts[baseKey] = null;
        try
        {
            var count = MeshTriangleCount(node);
            return _triangleCounts[baseKey] = count;
        }
        finally
        {
            node.Free();
        }
    }

    private static double MeshTriangleCount(Node3D root)
    {
        var total = 0.0;
        AccumulateTriangles(root, ref total);
        return total;
    }

    private static void AccumulateTriangles(Node node, ref double total)
    {
        if (node is MeshInstance3D mesh && mesh.Mesh is { } rendered) total += SurfaceTriangles(rendered);
        foreach (var child in node.GetChildren()) AccumulateTriangles(child, ref total);
    }

    private static double SurfaceTriangles(Mesh mesh)
    {
        var triangles = 0.0;
        for (var surface = 0; surface < mesh.GetSurfaceCount(); surface++)
        {
            if (mesh is ArrayMesh array && array.SurfaceGetPrimitiveType(surface) != Mesh.PrimitiveType.Triangles) continue;
            triangles += SurfaceTriangleCount(mesh, surface);
        }
        return triangles;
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

    public WorkshopTarget? Aimed()
    {
        var frame = Engine.GetProcessFrames();
        if (frame == _aimedFrame) return _aimedTarget;
        _aimedFrame = frame;
        if ((_held ?? _aim?.Invoke()) is not { } node || !Scrappable(node))
        {
            _aimedNode = null;
            return _aimedTarget = null;
        }
        var now = Time.GetTicksMsec();
        if (node != _aimedNode || (now >= _nextAimReadMs && (_retryAim || node.IsInGroup("containers"))))
        {
            _aimedNode = node;
            _nextAimReadMs = now + 1000;
            var key = node.GetMeta("fo4_form_key").AsString();
            var beforeRead = _reader.FailureCount;
            _aimedTarget = _rules.TargetFor(key, node.GetMeta("fo4_base_form_key").AsString(), HoldsItems(node, key), node.HasMeta(BuiltObjectSpawner.BuiltMeta));
            _retryAim = beforeRead != _reader.FailureCount;
        }
        return _aimedTarget;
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

    public bool Scrap(string targetId)
    {
        if (Aimed() is not { } target || target.Id != targetId || _aimedNode is not { } node) return false;
        if (!Scrappable(node) || node.GetMeta("fo4_form_key").AsString() != targetId || HoldsItems(node, targetId)) return false;
        if (node == _held) RestoreHeld();
        var scrapCellKey = OwningCellKey(node) ?? CellOf(node)?.GetMeta(CellCompiler.CellFormKeyMetadata).AsString() ?? string.Empty;
        var scrapBounds = NavObstacleBinder.MeasureWorldBounds(node) ?? new NavAabb((float)node.GlobalPosition.X, (float)node.GlobalPosition.Y, (float)node.GlobalPosition.Z, (float)node.GlobalPosition.X, (float)node.GlobalPosition.Y, (float)node.GlobalPosition.Z);
        var isBuilt = node.HasMeta(BuiltObjectSpawner.BuiltMeta);
        bool structural = NavGeometryHarvest.IsStructuralBuild(scrapBounds);
        if (!WorkshopScrapRelease.TryRelease(targetId, isBuilt, node.QueueFree, BuiltObjectLedger.Current, ContainerLedger.Current, SettlerAssignments.Current, WorkshopPowerGrid.Current))
        {
            GD.PushWarning($"[Workshop] {targetId}: scrap release failed; navcut left in place.");
            return false;
        }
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
            AddChild(_ghost);
            _footprint = WorkshopFootprint.Union(FootprintOf(_ghost), ObndFootprint(baseKey));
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
