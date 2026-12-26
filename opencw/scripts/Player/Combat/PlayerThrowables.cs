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
        public RigidBody3D? Body { get; set; }
        public bool Paused { get; set; }
        public Vector3 PausedLinearVelocity { get; set; }
        public Vector3 PausedAngularVelocity { get; set; }
        public ProximityMineState? Mine { get; set; }
        public bool Placed { get; set; }
        public ulong VisualId { get; set; }
        public string? Token { get; set; }
    }

    private const float ThrowableBodyRadius = 0.06f;
    private const float ThrowableBodyMass = 0.4f;
    private const float ThrowableBodyFriction = 0.6f;
    private const float DefaultBounceRestitution = 0.45f;
    private const float DefaultGravityMps2 = 9.8f;

    private static readonly List<LiveThrowable> LiveThrowables = [];
    private static readonly List<LiveThrowable> LiveMines = [];
    private static readonly HashSet<string> UnrestorableMines = [];
    private static double _mineRestoreWait;
    private static readonly SessionValueCache<bool> ShooterTriggersMinesCache = new();
    private static int _shooterWarnedSession = -1;
    private static SceneTree? _pauseWatchTree;
    private static bool _killMovePaused;

    internal static void SetKillMovePaused(bool paused)
    {
        if (_killMovePaused == paused) return;
        _killMovePaused = paused;
        SyncPausedState();
    }

    public static int LiveThrowableCount => LiveThrowables.Count;
    public static int LiveMineCount => LiveMines.Count;

    public static List<Vector3> SampleTrajectoryArc(Vector3 origin, Vector3 velocity, float gravityMps2 = DefaultGravityMps2, int maxSteps = 24, float stepSeconds = 0.08f)
    {
        var points = new List<Vector3>(Math.Max(1, maxSteps + 1)) { origin };
        if (!origin.IsFinite() || !velocity.IsFinite() || maxSteps <= 0 || !(stepSeconds > 0f) || !float.IsFinite(gravityMps2))
            return points;
        float g = Math.Max(0f, gravityMps2);
        for (int i = 1; i <= maxSteps; i++)
        {
            float t = i * stepSeconds;
            points.Add(origin + velocity * t + Vector3.Down * (0.5f * g * t * t));
        }
        return points;
    }

    public static float CookedFuseSeconds(float baseTimerSeconds, float heldSeconds, float minRemainingSeconds = 0.1f)
    {
        if (!float.IsFinite(baseTimerSeconds) || baseTimerSeconds <= 0f) return 0f;
        float held = float.IsFinite(heldSeconds) && heldSeconds > 0f ? heldSeconds : 0f;
        float floor = float.IsFinite(minRemainingSeconds) && minRemainingSeconds > 0f ? minRemainingSeconds : 0.1f;
        return MathF.Max(floor, baseTimerSeconds - held);
    }

    public static void CollectActiveExplosives(List<(Vector3 Position, ProjectileInfo Info)> destination)
    {
        CollectFrom(LiveThrowables, destination);
        CollectFrom(LiveMines, destination);
    }

    private static void CollectFrom(List<LiveThrowable> source, List<(Vector3 Position, ProjectileInfo Info)> destination)
    {
        for (int i = 0; i < source.Count; i++)
        {
            var live = source[i];
            if (!live.Flight.Info.HasExplosion)
                continue;
            var p = live.Flight.Position;
            destination.Add((new Vector3((float)p.X, (float)p.Y, (float)p.Z), live.Flight.Info));
        }
    }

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
        if (!SpawnGate(spawn) || !SpawnAccepted(spawn)) return false;
        PlayerItems.Current.Report(spawn.WeaponKey, -1);
        return true;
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
        var isMine = spawn.IsMinePlacement || spawn.Info.IsMine;
        var live = NewLiveThrowable(start, spawn.Velocity, spawn.Info, spawn.WeaponKey, spawn.IsMinePlacement, spawn.Item);
        live.Visual = CreateVisual(spawn.Owner, live, start, spawn.Velocity, attachRigidBody: !isMine);
        ConfigureMine(live, spawn.Info, spawn.IsMinePlacement);
        TrackSpawn(live, spawn.Info, spawn.IsMinePlacement);
        if (isMine) MakeAimable(live);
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
        else
        {
            LiveThrowables.Add(live);
            EnsurePauseWatch();
        }
    }

    private static void EnsurePauseWatch()
    {
        if (_pauseWatchTree is not null || Engine.GetMainLoop() is not SceneTree tree) return;
        _pauseWatchTree = tree;
        tree.PhysicsFrame += SyncPausedState;
    }

    private static void StopPauseWatchIfIdle()
    {
        if (LiveThrowables.Count > 0 || _pauseWatchTree is not { } tree) return;
        tree.PhysicsFrame -= SyncPausedState;
        _pauseWatchTree = null;
    }

    private static void SyncPausedState()
    {
        var paused = _killMovePaused
            || GameUI.Current?.Menus.TopView is UI.Vats.VatsMenu
            || (ActorRegistry.Player?.Node is PlayerController player && player.IsThrowablesSuspended);
        for (var i = 0; i < LiveThrowables.Count; i++)
        {
            var live = LiveThrowables[i];
            if (live.Body is not { } rb || !GodotObject.IsInstanceValid(rb) || !rb.IsInsideTree()) continue;
            if (paused == live.Paused) continue;
            if (paused)
            {
                live.PausedLinearVelocity = rb.LinearVelocity;
                live.PausedAngularVelocity = rb.AngularVelocity;
                rb.Freeze = true;
                live.Paused = true;
            }
            else
            {
                rb.Freeze = false;
                rb.LinearVelocity = live.PausedLinearVelocity;
                rb.AngularVelocity = live.PausedAngularVelocity;
                live.Paused = false;
            }
        }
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
            live.Item.Mods, live.Item.Condition, live.Item.Rank, live.Item.CustomName, local.X, local.Y, local.Z,
            live.Item.StolenOwner, live.Item.Charge, live.Item.Enchantment, live.Item.IsQuestItem, live.Item.FromAlias));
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
            var live = NewLiveThrowable(at, Vector3.Zero, info, row.WeaponKey, true,
                new ItemState(row.Mods, row.Condition, row.Rank, row.CustomName, row.StolenOwner, row.Charge, row.Enchantment, row.IsQuestItem, row.FromAlias), row.Owner);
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

    private static Node3D? CreateVisual(Node3D owner, LiveThrowable live, Vector3 at, Vector3 velocity = default, bool attachRigidBody = false)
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
        if (attachRigidBody)
        {
            DisableCollisionRecursive(node);
            var body = BuildThrowableBody(info, velocity);
            body.AddChild(node);
            node.Transform = Transform3D.Identity;
            parent.AddChild(body);
            body.GlobalPosition = at;
            if (owner is PhysicsBody3D ownerBody && GodotObject.IsInstanceValid(ownerBody))
                body.AddCollisionExceptionWith(ownerBody);
            if (ActorRegistry.Player?.Node is PhysicsBody3D playerBody
                && !ReferenceEquals(playerBody, owner)
                && GodotObject.IsInstanceValid(playerBody))
                body.AddCollisionExceptionWith(playerBody);
            live.Body = body;
        }
        else
        {
            parent.AddChild(node);
            node.GlobalPosition = at;
        }
        live.NodeCreated = true;
        live.VisualId = node.GetInstanceId();
        return node;
    }

    internal static RigidBody3D BuildThrowableBody(ProjectileInfo info, Vector3 velocity)
    {
        var bounce = Mathf.Clamp(
            float.IsFinite(info.BounceRestitution) ? info.BounceRestitution : DefaultBounceRestitution,
            0f, 1f);
        var gravityScale = info.HasGravity && float.IsFinite(info.Gravity) && info.Gravity > 0f
            ? info.Gravity / DefaultGravityMps2
            : 0f;
        var isTimed = info.HasTimer && info.TimerSeconds > 0 && double.IsFinite(info.TimerSeconds);
        var body = new RigidBody3D
        {
            Name = "ThrowableBody",
            ContinuousCd = true,
            ContactMonitor = !isTimed,
            MaxContactsReported = isTimed ? 0 : 4,
            Mass = ThrowableBodyMass,
            GravityScale = gravityScale,
            CollisionLayer = PhysicsLayers.Bit(PhysicsLayers.Projectile),
            CollisionMask = PhysicsLayers.FlightMask | PhysicsLayers.Bit(PhysicsLayers.CombatActor),
            PhysicsMaterialOverride = new PhysicsMaterial
            {
                Bounce = bounce,
                Friction = ThrowableBodyFriction,
            },
            LinearVelocity = velocity.IsFinite() ? velocity : Vector3.Zero,
            AngularVelocity = new Vector3(4f, 1.5f, -3f),
        };
        body.AddChild(new CollisionShape3D
        {
            Shape = new SphereShape3D { Radius = ThrowableBodyRadius },
        });
        return body;
    }

    private static void DisableShadowsRecursive(Node node)
    {
        if (node is GeometryInstance3D mesh) mesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            DisableShadowsRecursive(node.GetChild(i));
    }

    private static void DisableCollisionRecursive(Node node)
    {
        if (node is CollisionObject3D body)
        {
            body.CollisionLayer = 0;
            body.CollisionMask = 0;
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            DisableCollisionRecursive(node.GetChild(i));
    }

    private static void MakeAimable(LiveThrowable live)
    {
        if (live.Visual is not { } visual || !GodotObject.IsInstanceValid(visual)) return;
        PlayRecordAccess.TryReadRecords(records => new RadicleRecordReader(records).Name(live.WeaponKey), out var name);
        PlayerPlacedMines.MakeAimable(visual, name);
    }

    private static void SyncVisual(LiveThrowable live)
    {
        if (live.Body is { } rb && GodotObject.IsInstanceValid(rb))
        {
            if (rb.IsInsideTree())
                SetFlightPosition(live, rb.GlobalPosition);
            return;
        }
        if (live.Visual is null || !GodotObject.IsInstanceValid(live.Visual) || !live.Visual.IsInsideTree()) return;
        var pos = live.Flight.Position;
        live.Visual.GlobalPosition = new Vector3((float)pos.X, (float)pos.Y, (float)pos.Z);
    }

    private static void RemoveVisual(LiveThrowable live)
    {
        if (live.Body is { } rb)
        {
            if (GodotObject.IsInstanceValid(rb))
            {
                rb.GetParent()?.RemoveChild(rb);
                rb.QueueFree();
            }
            live.Body = null;
            live.Visual = null;
            live.NodeCreated = false;
            return;
        }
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
        PlayerPlacedMines.Advance(deltaSeconds);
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
        PlayerItems.Current.Report(best.WeaponKey, 1);
    }

    public static void ClearThrowables()
    {
        foreach (var live in LiveThrowables) RemoveVisual(live);
        foreach (var live in LiveMines) RemoveVisual(live);
        LiveThrowables.Clear();
        LiveMines.Clear();
        UnrestorableMines.Clear();
        _mineRestoreWait = 0;
        _killMovePaused = false;
        StopPauseWatchIfIdle();
    }

    public static void RemoveLiveMinesByTokens(IEnumerable<string> tokens)
    {
        var doomed = tokens as ISet<string> ?? new HashSet<string>(tokens, StringComparer.OrdinalIgnoreCase);
        if (doomed.Count == 0) return;
        for (int i = LiveMines.Count - 1; i >= 0; i--)
        {
            var live = LiveMines[i];
            if (live.Token is not { } token || !doomed.Contains(token)) continue;
            RemoveVisual(live);
            LiveMines.RemoveAt(i);
            UnrestorableMines.Remove(token);
        }
        StopPauseWatchIfIdle();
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
            if (live.Paused) continue;
            var previous = live.Flight.Position;
            var hasActiveBody = live.Body is { } rb && GodotObject.IsInstanceValid(rb) && rb.IsInsideTree();
            var isTimedRigidBody = hasActiveBody && live.Flight.Info.HasTimer && live.Flight.Info.TimerSeconds > 0 && double.IsFinite(live.Flight.Info.TimerSeconds);
            if (isTimedRigidBody && !live.Flight.Landed && live.Flight.Impact())
            {
                Detonate(live);
                RemoveVisual(live);
                list.RemoveAt(i);
                continue;
            }
            var detonated = live.Flight.Advance(deltaSeconds);
            SyncVisual(live);
            if (detonated)
            {
                Detonate(live);
                RemoveVisual(live);
                list.RemoveAt(i);
                continue;
            }
            if (isTimedRigidBody || live.Flight.AwaitingTimer) continue;
            if (hasActiveBody && live.Body!.GetContactCount() > 0 && ResolveCollision(list, i, live, live.Body.GlobalPosition)) continue;
            if (TryCollide(live, previous, out var point) && ResolveCollision(list, i, live, point)) continue;
            if (live.Flight.Landed || live.Flight.ExpiredByRange) ResolveLanded(list, i, live);
        }
        StopPauseWatchIfIdle();
    }

    private static bool ResolveCollision(List<LiveThrowable> list, int index, LiveThrowable live, Vector3 point)
    {
        SetFlightPosition(live, point);
        if (live.Body is null) SyncVisual(live);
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
            var targets = ActorPositions(ShooterCanTriggerMines() ? null : live.OwnerKey);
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
        var exclude = new Godot.Collections.Array<Rid>();
        if (ActorRegistry.Player?.Node is CollisionObject3D playerBody)
            exclude.Add(playerBody.GetRid());
        if (live.Body is { } selfBody && GodotObject.IsInstanceValid(selfBody))
            exclude.Add(selfBody.GetRid());
        if (exclude.Count > 0)
            query.Exclude = exclude;
        using var hit = world.DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return false;
        point = hit["position"].AsVector3();
        return point.IsFinite();
    }

    private static void SetFlightPosition(LiveThrowable live, Vector3 point) =>
        live.Flight.SnapTo(new System.Numerics.Vector3((float)point.X, (float)point.Y, (float)point.Z));

    private static List<System.Numerics.Vector3> ActorPositions(string? placer)
    {
        var positions = new List<System.Numerics.Vector3>();
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node))
        {
            var playerKey = player.RefKey ?? ActorRegistry.PlayerKey;
            if (!string.Equals(playerKey, placer, StringComparison.OrdinalIgnoreCase)
                && PlayerPlacedMines.IgnoresTraps?.Invoke(playerKey) != true
                && PlayerPlacedMines.AreAllies?.Invoke(placer, playerKey) != true)
                positions.Add(new System.Numerics.Vector3((float)player.Node.GlobalPosition.X, (float)player.Node.GlobalPosition.Y, (float)player.Node.GlobalPosition.Z));
        }
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(actor.Node) || string.Equals(actor.RefKey, placer, StringComparison.OrdinalIgnoreCase)
                || ActorCombat.Of(actor.Node) is { State.IsDead: true }
                || PlayerPlacedMines.IgnoresTraps?.Invoke(actor.RefKey) == true
                || PlayerPlacedMines.AreAllies?.Invoke(placer, actor.RefKey) == true) continue;
            positions.Add(new System.Numerics.Vector3((float)actor.Node.GlobalPosition.X, (float)actor.Node.GlobalPosition.Y, (float)actor.Node.GlobalPosition.Z));
        }
        return positions;
    }

    private static bool ShooterCanTriggerMines() =>
        ShooterTriggersMinesCache.TryGetOrLoad(PlayRecordAccess.RecordSessionId, ReadShooterCanTrigger, out var value) && value;

    private static (bool Ok, bool Value) ReadShooterCanTrigger()
    {
        var can = false;
        var failures = 0L;
        var read = PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records) { OnFailure = WarnShooterTriggerUnread };
            can = GmstSettings.IntValue(reader, "iProjectileMineShooterCanTrigger") > 0;
            failures = reader.FailureCount;
        }, WarnShooterTriggerUnread);
        return (read && failures == 0, can);
    }

    private static void WarnShooterTriggerUnread(Exception ex)
    {
        if (_shooterWarnedSession == PlayRecordAccess.RecordSessionId) return;
        _shooterWarnedSession = PlayRecordAccess.RecordSessionId;
        GD.PushWarning($"[Mine] iProjectileMineShooterCanTrigger unread: {ex.Message}");
    }

    private static void Detonate(LiveThrowable live)
    {
        var pos = live.Flight.Position;
        Detonate(live.Visual, live.OwnerKey, live.Flight.Info.ExplosionKey, new Vector3((float)pos.X, (float)pos.Y, (float)pos.Z), live.WeaponKey);
    }

    internal static void Detonate(Node3D? context, string ownerKey, string? explosionKey, Vector3 at, string? weaponKey = null)
    {
        WorkshopArtilleryRuntime.TryTriggerFromSmoke(context, ownerKey, weaponKey, at);
        if (string.IsNullOrEmpty(explosionKey)) return;
        var runtime = context is not null && GodotObject.IsInstanceValid(context) ? PapyrusRuntime.Find(context) : null;
        if (runtime is not null)
            runtime.Hazards.PlaceAt(ownerKey, explosionKey, at, weaponKey);
        else if (HazardRecordAccess.TryReadExplosion(explosionKey) is { } explosion)
            ExplosionCombatBridge.Detonate(ownerKey, explosion, at, weaponKey);
    }

}
