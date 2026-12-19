using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class PlayerThrowables
{
    private sealed class LiveThrowable
    {
        public required BallisticProjectile Flight { get; init; }
        public required string WeaponKey { get; init; }
        public ItemState Item { get; init; } = ItemState.Plain;
        public required string OwnerKey { get; init; }
        public bool NodeCreated { get; set; }
        public Node3D? Visual { get; set; }
        public ProximityMineState? Mine { get; set; }
        public bool Placed { get; set; }
        public ulong VisualId { get; set; }
        public string? Token { get; set; }
    }

    private static readonly List<LiveThrowable> LiveThrowables = [];
    private static readonly List<LiveThrowable> LiveMines = [];
    private static readonly HashSet<string> UnrestorableMines = [];
    private static double _mineRestoreWait;

    public static int LiveThrowableCount => LiveThrowables.Count;
    public static int LiveMineCount => LiveMines.Count;

    public static Vector3 CrosshairPoint(Node3D owner, Vector3 origin, Vector3 aim, ProjectileInfo info, float maxDistance = 0f, bool requireHit = false) =>
        AimPoint(owner, origin, AimDirection(aim), info, maxDistance, requireHit);

    private static Vector3 AimPoint(Node3D owner, Vector3 origin, Vector3 direction, ProjectileInfo info, float maxDistance, bool requireHit)
    {
        var capped = CapDistance(info, maxDistance);
        if (!CanCast(owner, out var world))
            return origin + direction * (float)capped;
        return RaycastAim(owner, world, origin, direction, capped, requireHit);
    }

    private static Vector3 RaycastAim(Node3D owner, PhysicsDirectSpaceState3D world, Vector3 origin, Vector3 direction, double capped, bool requireHit)
    {
        var far = origin + direction * (float)capped;
        using var query = PhysicsRayQueryParameters3D.Create(origin, far);
        query.CollideWithAreas = false;
        query.CollideWithBodies = true;
        query.CollisionMask = PhysicsLayers.FlightMask | PhysicsLayers.Bit(PhysicsLayers.CombatActor);
        if (owner is CollisionObject3D body) query.Exclude = new Godot.Collections.Array<Rid> { body.GetRid() };
        using var hit = world.IntersectRay(query);
        if (hit.Count == 0) return requireHit ? origin : far;
        var point = hit["position"].AsVector3();
        return requireHit ? point : SnapToGround(owner, point);
    }

    private static Vector3 SnapToGround(Node3D owner, Vector3 point)
    {
        if (point.IsFinite() == false) return point;
        if (!CanCast(owner, out var world)) return point;
        return ProbeGroundBelow(world, point) ?? point;
    }

    private static Vector3? ProbeGroundBelow(PhysicsDirectSpaceState3D world, Vector3 at)
    {
        using var query = PhysicsRayQueryParameters3D.Create(at + Vector3.Up * 0.5f, at + Vector3.Down * 0.5f);
        query.CollideWithAreas = false;
        query.CollideWithBodies = true;
        query.CollisionMask = PhysicsLayers.FlightMask;
        using var hit = world.IntersectRay(query);
        return hit.Count == 0 ? null : hit["position"].AsVector3() + Vector3.Up * 0.02f;
    }

    private static double CapDistance(ProjectileInfo info, float maxDistance)
    {
        double limit = maxDistance > 0 && float.IsFinite(maxDistance) ? maxDistance : 0;
        var range = FallbackRange(info);
        double wanted = range > 0 ? range : 0;
        if (info.HasGravity && double.IsFinite(info.Speed) && info.Speed > 0 && double.IsFinite(info.Gravity) && info.Gravity > 0)
        {
            var flat = info.Speed * info.Speed / info.Gravity;
            if (double.IsFinite(flat) && flat > 0) wanted = Math.Max(wanted, flat);
        }
        if (limit > 0) wanted = Math.Min(wanted, limit);
        else if (wanted <= 0) wanted = 1;
        return double.IsFinite(wanted) && wanted > 0 ? wanted : 1;
    }

    private static Vector3 AimDirection(Vector3 aim) =>
        aim.LengthSquared() > 0 && aim.IsFinite() ? aim.Normalized() : Vector3.Forward;

    private static float FallbackRange(ProjectileInfo info) =>
        info.Range > 0 && double.IsFinite(info.Range) ? (float)info.Range : 0f;

    private static bool CanCast(Node3D owner, out PhysicsDirectSpaceState3D world)
    {
        world = null!;
        if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() || owner.GetWorld3D() is not { } world3d) return false;
        world = world3d.DirectSpaceState;
        return true;
    }

    public static Vector3? MinePlacementPoint(Node3D owner, Vector3 origin, Vector3 aim, ProjectileInfo info, float reachMeters)
    {
        if (!CanCast(owner, out var world)) return null;
        var direction = AimDirection(aim);
        var capped = CapDistance(info, reachMeters);
        return GroundHitAt(owner, world, origin, direction, capped);
    }

    private static Vector3? GroundHitAt(Node3D owner, PhysicsDirectSpaceState3D world, Vector3 origin, Vector3 direction, double capped)
    {
        var far = origin + direction * (float)capped;
        using var query = PhysicsRayQueryParameters3D.Create(origin, far);
        query.CollideWithAreas = false;
        query.CollideWithBodies = true;
        query.CollisionMask = PhysicsLayers.FlightMask;
        if (owner is CollisionObject3D body) query.Exclude = new Godot.Collections.Array<Rid> { body.GetRid() };
        using var hit = world.IntersectRay(query);
        return ValidGround(hit, origin) is { } point ? SnapToGround(owner, point) : null;
    }

    private static Vector3? ValidGround(Godot.Collections.Dictionary hit, Vector3 origin)
    {
        if (hit.Count == 0) return null;
        var point = hit["position"].AsVector3();
        if (!point.IsFinite() || point.DistanceTo(origin) <= 0f) return null;
        var normal = hit["normal"].AsVector3();
        return normal.IsFinite() && normal.Y >= 0.6f ? point : null;
    }

    internal static float MineReachMeters(Node3D owner, ProjectileInfo info) =>
        (float)CapDistance(info, MineReachLimit(owner));

    private static float MineReachLimit(Node3D owner)
    {
        var parent = owner?.GetParent();
        if (parent is PlayerInteraction interaction && interaction.ActivateRange > 0) return interaction.ActivateRange;
        return 2.5f;
    }

    public static bool CanSpawn(Node3D owner, ProjectileInfo info, Vector3 origin, Vector3 aim, bool isMinePlacement)
    {
        if (info is null || !GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree()) return false;
        if (info.Speed <= 0 && !isMinePlacement) return false;
        return !isMinePlacement
            || MinePlacementPoint(owner, origin, aim, info, MineReachLimit(owner)) is { } point && point.DistanceTo(origin) <= MineReachMeters(owner, info);
    }

    public static bool SpawnThrowable(ThrowableSpawn spawn)
    {
        if (!SpawnGate(spawn)) return false;
        return SpawnAccepted(spawn);
    }

    private static bool SpawnGate(ThrowableSpawn spawn)
    {
        if (!SpawnReady(spawn.Owner, spawn.Origin, spawn.Info, spawn.IsMinePlacement, spawn.Target)) return false;
        if (spawn.IsMinePlacement) return ValidMineTarget(spawn.Owner, spawn.Origin, spawn.Info, spawn.Target);
        return true;
    }

    private static bool SpawnAccepted(ThrowableSpawn spawn)
    {
        var start = SpawnStart(spawn.Origin, spawn.IsMinePlacement, spawn.Target);
        var live = NewLiveThrowable(start, spawn.Velocity, spawn.Info, spawn.WeaponKey, spawn.IsMinePlacement, spawn.Item);
        live.Visual = CreateVisual(spawn.Owner, live, start);
        ConfigureMine(live, spawn.Info, spawn.IsMinePlacement);
        TrackSpawn(live, spawn.Info, spawn.IsMinePlacement);
        if (spawn.IsMinePlacement || spawn.Info.IsMine) MakeAimable(live);
        return true;
    }

    public sealed record ThrowableSpawn(Node3D Owner, Vector3 Origin, Vector3 Velocity, ProjectileInfo Info, string WeaponKey, bool IsMinePlacement, Vector3? Target = null)
    {
        public ItemState? Item { get; init; }
    }

    public static bool CanSpawnAt(Node3D owner, ProjectileInfo info, Vector3 origin, Vector3 velocity, bool isMinePlacement, Vector3? target) =>
        SpawnReady(owner, origin, info, isMinePlacement, target) && OriginFinite(origin) && VelocityFinite(velocity);

    private static bool OriginFinite(Vector3 origin) => origin.IsFinite();

    private static bool VelocityFinite(Vector3 velocity) => velocity.IsFinite();

    private static bool SpawnReady(Node3D owner, Vector3 origin, ProjectileInfo? info, bool isMinePlacement, Vector3? target) =>
        info is not null && GodotObject.IsInstanceValid(owner) && owner.IsInsideTree()
        && (isMinePlacement || info.Speed > 0)
        && (!isMinePlacement || ValidMineTarget(owner, origin, info, target));

    private static bool ValidMineTarget(Node3D owner, Vector3 origin, ProjectileInfo info, Vector3? target) =>
        target is { } aimPoint && aimPoint.IsFinite() && aimPoint.DistanceTo(origin) <= MineReachMeters(owner, info);

    private static Vector3 SpawnStart(Vector3 origin, bool isMinePlacement, Vector3? target) =>
        isMinePlacement && target is { } aimPoint && aimPoint.IsFinite() ? aimPoint : origin;

    private static LiveThrowable NewLiveThrowable(Vector3 start, Vector3 velocity, ProjectileInfo info, string? weaponKey, bool isMinePlacement, ItemState? item = null, string? ownerKey = null) => new()
    {
        Flight = new BallisticProjectile(ToNumerics(start), ToNumerics(velocity), info),
        WeaponKey = weaponKey ?? "",
        Item = item ?? ItemState.Plain,
        OwnerKey = ownerKey ?? ActorRegistry.Player?.RefKey ?? ActorRegistry.PlayerKey,
        Placed = isMinePlacement,
    };

    private static System.Numerics.Vector3 ToNumerics(Vector3 value) =>
        new((float)value.X, (float)value.Y, (float)value.Z);

    private static void ConfigureMine(LiveThrowable live, ProjectileInfo info, bool isMinePlacement)
    {
        if (isMinePlacement && info.IsMine) live.Mine = new ProximityMineState(info.MineConfig);
    }

    private static void TrackSpawn(LiveThrowable live, ProjectileInfo info, bool isMinePlacement)
    {
        if (isMinePlacement || info.IsMine) TrackMine(live);
        else LiveThrowables.Add(live);
    }

    private static void TrackMine(LiveThrowable live)
    {
        LiveMines.Add(live);
        var info = live.Flight.Info;
        var pos = live.Flight.Position;
        var at = new Vector3((float)pos.X, (float)pos.Y, (float)pos.Z);
        if (string.IsNullOrEmpty(info.ProjectileKey) || SavedSpawns.CellRootAt(ActorRegistry.Player?.Node, at) is not { } cell
            || AutosaveCellResetHost.CellKeyOf(cell) is not { } cellKey)
        {
            GD.PushWarning($"[Mine] {live.WeaponKey}: no projectile record or loaded cell; this mine will not survive a save.");
            return;
        }
        var local = cell.ToLocal(at);
        live.Token = Guid.NewGuid().ToString("N");
        PlacedRows.Mines.Add(new PlacedMineRow(live.Token, cellKey, live.OwnerKey, live.WeaponKey, info.ProjectileKey,
            live.Item.Mods, live.Item.Condition, live.Item.Rank, live.Item.CustomName, local.X, local.Y, local.Z));
    }

    private static void ForgetMine(LiveThrowable live)
    {
        if (live.Token is { } token) PlacedRows.Mines.Remove(token);
    }

    private static void RestoreSavedMines()
    {
        if (PlacedRows.Mines.IsEmpty || ActorRegistry.Player?.Node is not { } owner || !GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree()) return;
        var missing = PlacedRows.Mines.All.Where(row => !UnrestorableMines.Contains(row.Token) && !LiveMines.Exists(live => live.Token == row.Token)).ToArray();
        if (missing.Length == 0) return;
        var cells = SavedSpawns.LoadedCells().ToArray();
        foreach (var row in missing)
            if (Array.Find(cells, root => PlayTravelRouter.KeysEqual(AutosaveCellResetHost.CellKeyOf(root), row.Cell)) is { } cell)
                RestoreMine(owner, cell, row);
    }

    private static void RestoreMine(Node3D owner, Node3D cell, PlacedMineRow row)
    {
        try
        {
            if (PlayerWeaponRecords.ProjectileInfoOf(row.ProjectileKey) is not { } info)
            {
                UnrestorableMines.Add(row.Token);
                GD.PushWarning($"[Save] mine {row.WeaponKey}: projectile {row.ProjectileKey} is unreadable; its saved row is kept.");
                return;
            }
            var at = cell.ToGlobal(new Vector3(row.X, row.Y, row.Z));
            var live = NewLiveThrowable(at, Vector3.Zero, info, row.WeaponKey, true, new ItemState(row.Mods, row.Condition, row.Rank, row.CustomName), row.Owner);
            live.Visual = CreateVisual(owner, live, at);
            live.Mine = new ProximityMineState(info.MineConfig);
            live.Token = row.Token;
            LiveMines.Add(live);
        }
        catch (Exception ex)
        {
            UnrestorableMines.Add(row.Token);
            GD.PushWarning($"[Save] mine {row.WeaponKey} could not be re-created; its saved row is kept. {ex.Message}");
        }
    }

    private static Node3D? CreateVisual(Node3D owner, LiveThrowable live, Vector3 at)
    {
        Node3D? node = null;
        var info = live.Flight.Info;
        if (!string.IsNullOrEmpty(info.ModelKey))
        {
            var path = PlacedModels.BakedTscnPath(info.ModelKey, AssetCachePaths.Root);
            if (ResourceLoader.Exists(path) && GD.Load<PackedScene>(path)?.Instantiate() is Node3D model)
                node = model;
        }
        if (node is null && !string.IsNullOrEmpty(live.WeaponKey))
        {
            using var scene = BuiltObjectSpawner.SceneOf(live.WeaponKey);
            if (scene is not null && BuiltObjectSpawner.InstantiateBuilt(scene) is { } built)
                node = built;
        }
        node ??= new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.08f, Height = 0.16f, RadialSegments = 12, Rings = 8 },
        };
        DisableShadowsRecursive(node);
        node.Name = "ThrowableVisual";
        var parent = owner.GetTree()?.CurrentScene ?? owner.GetParent() ?? owner;
        parent.AddChild(node);
        node.GlobalPosition = at;
        live.NodeCreated = true;
        live.VisualId = node.GetInstanceId();
        return node;
    }

    private static void DisableShadowsRecursive(Node node)
    {
        if (node is GeometryInstance3D mesh) mesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            DisableShadowsRecursive(node.GetChild(i));
    }

    private static void MakeAimable(LiveThrowable live)
    {
        if (live.Visual is not { } visual || !GodotObject.IsInstanceValid(visual)) return;
        PlayRecordAccess.TryReadRecords(records => new RadicleRecordReader(records).Name(live.WeaponKey), out var name);
        PlayerPlacedMines.MakeAimable(visual, name);
    }

    private static void SyncVisual(LiveThrowable live)
    {
        if (live.Visual is null || !GodotObject.IsInstanceValid(live.Visual)) return;
        var pos = live.Flight.Position;
        live.Visual.GlobalPosition = new Vector3((float)pos.X, (float)pos.Y, (float)pos.Z);
    }

    private static void RemoveVisual(LiveThrowable live)
    {
        if (!live.NodeCreated || live.Visual is null) return;
        if (GodotObject.IsInstanceValid(live.Visual))
        {
            live.Visual.GetParent()?.RemoveChild(live.Visual);
            live.Visual.QueueFree();
        }
        live.Visual = null;
        live.NodeCreated = false;
    }

    public static void AdvanceThrowables(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0) return;
        // ponytail: rescans once a second; hook cell loading if a profile shows it.
        if ((_mineRestoreWait -= deltaSeconds) <= 0)
        {
            _mineRestoreWait = 1;
            RestoreSavedMines();
        }
        AdvanceThrowablesList(LiveThrowables, deltaSeconds);
        AdvanceMinesList(LiveMines, deltaSeconds);
        PlayerPlacedMines.Advance();
    }

    public static bool TryDisarmMineAt(Node3D node, double maxDistanceMeters)
    {
        if (node is null || !GodotObject.IsInstanceValid(node)) return false;
        if (PlayerPlacedMines.TryDisarm(node)) return true;
        var best = MineAtNode(node, maxDistanceMeters);
        return best is not null && DisarmMine(best);
    }

    private static LiveThrowable? MineAtNode(Node3D node, double maxDistanceMeters)
    {
        LiveThrowable? best = null;
        var bestDistance = double.MaxValue;
        foreach (var mine in LiveMines)
        {
            var distance = DistanceIfIdentity(mine, node, maxDistanceMeters);
            if (distance is { } d && d < bestDistance)
            {
                best = mine;
                bestDistance = d;
            }
        }
        return best;
    }

    private static double? DistanceIfIdentity(LiveThrowable mine, Node3D node, double maxDistanceMeters)
    {
        if (mine.Mine is null || mine.Visual is null || !GodotObject.IsInstanceValid(mine.Visual)) return null;
        if (mine.VisualId != 0 && mine.VisualId != node.GetInstanceId() && !ReferenceEquals(mine.Visual, node)) return null;
        var distance = mine.Visual.GlobalPosition.DistanceTo(node.GlobalPosition);
        return distance <= maxDistanceMeters ? distance : null;
    }

    private static bool DisarmMine(LiveThrowable best)
    {
        if (best.Mine is not { } mine || !mine.Disarm()) return false;
        RemoveVisual(best);
        LiveMines.Remove(best);
        ForgetMine(best);
        RefundDisarmedMine(best);
        return true;
    }

    private static void RefundDisarmedMine(LiveThrowable best)
    {
        if (string.IsNullOrEmpty(best.WeaponKey)) return;
        PlayerItems.Current.Add(best.WeaponKey, best.Item, 1);
    }

    public static void ClearThrowables()
    {
        foreach (var live in LiveThrowables) RemoveVisual(live);
        foreach (var live in LiveMines) RemoveVisual(live);
        LiveThrowables.Clear();
        LiveMines.Clear();
        UnrestorableMines.Clear();
        _mineRestoreWait = 0;
    }

    public static bool HasMineNear(Vector3 at, double maxDistanceMeters) =>
        NearestMine(at, maxDistanceMeters) is not null;

    private static LiveThrowable? NearestMine(Vector3 at, double maxDistanceMeters)
    {
        if (!double.IsFinite(maxDistanceMeters) || maxDistanceMeters < 0) return null;
        LiveThrowable? best = null;
        var bestDistance = double.MaxValue;
        foreach (var mine in LiveMines)
        {
            if (mine.Mine is null) continue;
            var pos = mine.Flight.Position;
            var distance = Math.Sqrt(
                (pos.X - at.X) * (pos.X - at.X) +
                (pos.Y - at.Y) * (pos.Y - at.Y) +
                (pos.Z - at.Z) * (pos.Z - at.Z));
            if (distance <= maxDistanceMeters && distance < bestDistance)
            {
                best = mine;
                bestDistance = distance;
            }
        }
        return best;
    }

    private static void AdvanceThrowablesList(List<LiveThrowable> list, double deltaSeconds)
    {
        for (var i = list.Count - 1; i >= 0; i--)
        {
            var live = list[i];
            var previous = live.Flight.Position;
            var detonated = live.Flight.Advance(deltaSeconds);
            SyncVisual(live);
            if (detonated)
            {
                Detonate(live);
                RemoveVisual(live);
                list.RemoveAt(i);
                continue;
            }
            if (live.Flight.AwaitingTimer) continue;
            if (TryCollide(live, previous, out var point) && ResolveCollision(list, i, live, point)) continue;
            if (live.Flight.Landed || live.Flight.ExpiredByRange) ResolveLanded(list, i, live);
        }
    }

    private static bool ResolveCollision(List<LiveThrowable> list, int index, LiveThrowable live, Vector3 point)
    {
        SetFlightPosition(live, point);
        SyncVisual(live);
        if (live.Flight.Impact())
        {
            Detonate(live);
            RemoveVisual(live);
            list.RemoveAt(index);
            return true;
        }
        if (live.Flight.AwaitingTimer) return true;
        if (live.Flight.Info.IsMine)
        {
            PlaceMine(list, index, live);
            return true;
        }
        RemoveVisual(live);
        list.RemoveAt(index);
        return true;
    }

    private static void ResolveLanded(List<LiveThrowable> list, int index, LiveThrowable live)
    {
        if (DetonateIfExpired(list, index, live)) return;
        if (live.Flight.AwaitingTimer) return;
        if (live.Flight.Info.IsMine)
        {
            PlaceMine(list, index, live);
            return;
        }
        RemoveVisual(live);
        list.RemoveAt(index);
    }

    private static bool DetonateIfExpired(List<LiveThrowable> list, int index, LiveThrowable live)
    {
        if (live.Flight.Landed || !live.Flight.ExpiredByRange || !live.Flight.Impact()) return false;
        Detonate(live);
        RemoveVisual(live);
        list.RemoveAt(index);
        return true;
    }

    private static void PlaceMine(List<LiveThrowable> list, int index, LiveThrowable live)
    {
        live.Mine ??= new ProximityMineState(live.Flight.Info.MineConfig);
        live.Placed = true;
        list.RemoveAt(index);
        TrackMine(live);
        MakeAimable(live);
    }

    private static void AdvanceMinesList(List<LiveThrowable> list, double deltaSeconds)
    {
        for (var i = list.Count - 1; i >= 0; i--)
        {
            var live = list[i];
            var targets = ActorPositions();
            var nearest = double.MaxValue;
            var pos = live.Flight.Position;
            foreach (var target in targets)
            {
                var distance = Math.Sqrt(
                    (target.X - pos.X) * (target.X - pos.X) +
                    (target.Y - pos.Y) * (target.Y - pos.Y) +
                    (target.Z - pos.Z) * (target.Z - pos.Z));
                if (distance < nearest) nearest = distance;
            }
            var mine = live.Mine ??= new ProximityMineState(live.Flight.Info.MineConfig);
            if (mine.Advance(deltaSeconds, nearest == double.MaxValue ? double.PositiveInfinity : nearest))
            {
                Detonate(live);
                RemoveVisual(live);
                list.RemoveAt(i);
                ForgetMine(live);
            }
        }
    }

    private static bool TryCollide(LiveThrowable live, System.Numerics.Vector3 previous, out Vector3 point)
    {
        point = default;
        if (live.Visual is null) return false;
        if (live.Flight.ExpiredByRange || live.Flight.Landed) return false;
        var from = new Vector3((float)previous.X, (float)previous.Y, (float)previous.Z);
        var current = live.Flight.Position;
        var to = new Vector3((float)current.X, (float)current.Y, (float)current.Z);
        if (from.DistanceSquaredTo(to) <= 0f) return false;
        var ownerNode = live.Visual;
        if (!GodotObject.IsInstanceValid(ownerNode) || !ownerNode.IsInsideTree() || ownerNode.GetWorld3D() is not { } world) return false;
        using var query = PhysicsRayQueryParameters3D.Create(from, to);
        query.CollideWithAreas = false;
        query.CollideWithBodies = true;
        query.CollisionMask = PhysicsLayers.FlightMask | PhysicsLayers.Bit(PhysicsLayers.CombatActor);
        if (ActorRegistry.Player?.Node is CollisionObject3D playerBody)
            query.Exclude = new Godot.Collections.Array<Rid> { playerBody.GetRid() };
        using var hit = world.DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return false;
        point = hit["position"].AsVector3();
        return point.IsFinite();
    }

    private static void SetFlightPosition(LiveThrowable live, Vector3 point) =>
        live.Flight.SnapTo(new System.Numerics.Vector3((float)point.X, (float)point.Y, (float)point.Z));

    private static List<System.Numerics.Vector3> ActorPositions()
    {
        var positions = new List<System.Numerics.Vector3>();
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node))
            positions.Add(new System.Numerics.Vector3((float)player.Node.GlobalPosition.X, (float)player.Node.GlobalPosition.Y, (float)player.Node.GlobalPosition.Z));
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(actor.Node)) continue;
            positions.Add(new System.Numerics.Vector3((float)actor.Node.GlobalPosition.X, (float)actor.Node.GlobalPosition.Y, (float)actor.Node.GlobalPosition.Z));
        }
        return positions;
    }

    private static void Detonate(LiveThrowable live)
    {
        var pos = live.Flight.Position;
        Detonate(live.Visual, live.OwnerKey, live.Flight.Info.ExplosionKey, new Vector3((float)pos.X, (float)pos.Y, (float)pos.Z));
    }

    internal static void Detonate(Node3D? context, string ownerKey, string? explosionKey, Vector3 at)
    {
        if (string.IsNullOrEmpty(explosionKey)) return;
        var runtime = context is not null && GodotObject.IsInstanceValid(context) ? PapyrusRuntime.Find(context) : null;
        if (runtime is not null)
            runtime.Hazards.PlaceAt(ownerKey, explosionKey, at);
        else if (HazardRecordAccess.TryReadExplosion(explosionKey) is { } explosion)
            HazardCombatBridge.Detonate(ownerKey, explosion, at);
    }

}
