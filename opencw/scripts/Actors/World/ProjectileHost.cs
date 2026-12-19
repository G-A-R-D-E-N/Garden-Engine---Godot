using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public readonly record struct ProjectileLaunch(string? WeaponKey, string? ShooterRefKey, string? TargetRefKey, float Damage, Vector3 Origin, Vector3 Direction, IReadOnlyList<TypedDamageChannel>? Channels = null);

public sealed class ProjectileHost
{
    private const int MaxLive = 256;
    private const float MinSegmentLengthSquared = 1e-12f;
    private const float MinDamage = 0.01f;

    private readonly ProjectileField _field = new();
    private readonly HazardHost _hazards;
    private readonly List<PendingCompletion> _pending = [];
    private readonly List<ProjectileFlight> _liveFlights = [];
    private readonly Dictionary<ProjectileFlight, Godot.Collections.Array<Rid>> _exclusions = [];
    private readonly Dictionary<ProjectileFlight, LaunchContext> _contexts = [];
    private readonly Dictionary<ProjectileFlight, ProjectileCollision> _hits = [];

    public ProjectileHost(HazardHost hazards)
    {
        _hazards = hazards ?? throw new ArgumentNullException(nameof(hazards));
    }

    public int Live => _field.Count;

    public bool HasCapacity => _field.Count < MaxLive;

    public IReadOnlyList<ProjectileFlight> Flights => _liveFlights;

    private sealed class PendingCompletion
    {
        public PendingCompletion(ProjectileFlight flight, ProjectileOutcome outcome, LaunchContext context)
        {
            Flight = flight ?? throw new ArgumentNullException(nameof(flight));
            Outcome = outcome;
            Context = context ?? throw new ArgumentNullException(nameof(context));
        }

        public ProjectileFlight Flight { get; }

        public ProjectileOutcome Outcome { get; }

        public LaunchContext Context { get; }
    }

    private sealed class LaunchContext
    {
        public LaunchContext(string? shooterRefKey, string? targetRefKey, string? weaponKey, float damage, System.Numerics.Vector3 originUnits, IReadOnlyList<TypedDamageChannel>? channels = null)
        {
            Channels = channels;
            ShooterRefKey = shooterRefKey;
            TargetRefKey = targetRefKey;
            WeaponKey = weaponKey;
            Damage = damage;
            OriginUnits = originUnits;
        }

        public string? ShooterRefKey { get; }

        public string? TargetRefKey { get; }

        public string? WeaponKey { get; }

        public float Damage { get; }

        public IReadOnlyList<TypedDamageChannel>? Channels { get; }

        public System.Numerics.Vector3 OriginUnits { get; }
    }

    public static ProjectileInfo? ProjectileOf(string weaponKey) =>
        PlayRecordAccess.TryReadRecords(
            records => ProjectileRecords.ReadForWeapon(new RadicleRecordReader(records), weaponKey),
            out var info,
            ex => GD.PushWarning($"ProjectileHost.ProjectileOf record read failed: {ex.Message}"))
            ? info
            : null;

    public static bool CanLaunchFromWeapon(string? weaponKey, ProjectileHost? host) =>
        host is { HasCapacity: true } && !string.IsNullOrEmpty(weaponKey) && ProjectileOf(weaponKey) is not null;

    public static bool TryLaunchFromWeapon(in ProjectileLaunch launch, ProjectileHost? host)
    {
        if (host is null || string.IsNullOrEmpty(launch.WeaponKey)) return false;
        if (ProjectileOf(launch.WeaponKey) is not { } info) return false;
        return host.Launch(info, launch);
    }

    public bool Launch(ProjectileInfo info, in ProjectileLaunch launch)
    {
        if (info is null || !HasCapacity) return false;
        var originUnits = ToUnits(launch.Origin);
        if (!TryAim(info, launch, originUnits, out var dirUnits)) return false;
        var context = new LaunchContext(launch.ShooterRefKey, launch.TargetRefKey, launch.WeaponKey, launch.Damage, originUnits, launch.Channels);
        var exclusions = ExclusionRidsFor(launch.ShooterRefKey);
        _field.Launch(info, originUnits, dirUnits, (flight, outcome) => Complete(flight, outcome, context));
        TrackFlight(exclusions, context);
        return true;
    }

    private static bool TryAim(ProjectileInfo info, in ProjectileLaunch launch, System.Numerics.Vector3 originUnits, out System.Numerics.Vector3 dirUnits)
    {
        dirUnits = default;
        if (!TryResolveTargetPoint(launch, out var targetUnits)) return TryDirection(launch.Direction, out dirUnits);
        if (ProjectileFlight.TryAimAt(info, originUnits, targetUnits, out var aimed)) dirUnits = aimed;
        else if (!TryDirection(launch.Direction, out dirUnits)) return false;
        return dirUnits.LengthSquared() > 0 && float.IsFinite(dirUnits.X) && float.IsFinite(dirUnits.Y) && float.IsFinite(dirUnits.Z);
    }

    private static bool TryResolveTargetPoint(in ProjectileLaunch launch, out System.Numerics.Vector3 targetUnits)
    {
        targetUnits = default;
        if (string.IsNullOrEmpty(launch.TargetRefKey)) return false;
        var target = ActorRegistry.Find(launch.TargetRefKey)?.Node ?? NifAnimationClipSource.NodeOf(launch.TargetRefKey);
        if (target is null || !GodotObject.IsInstanceValid(target) || !target.IsInsideTree()) return false;
        var at = target.GlobalPosition + Vector3.Up * 1f;
        if (!float.IsFinite((float)at.X) || !float.IsFinite((float)at.Y) || !float.IsFinite((float)at.Z)) return false;
        targetUnits = ToUnits(at);
        return true;
    }

    private static bool TryDirection(Vector3 direction, out System.Numerics.Vector3 dirUnits)
    {
        dirUnits = new System.Numerics.Vector3((float)direction.X, (float)direction.Y, (float)direction.Z);
        if (dirUnits.LengthSquared() <= 0 || !float.IsFinite(dirUnits.X) || !float.IsFinite(dirUnits.Y) || !float.IsFinite(dirUnits.Z)) return false;
        dirUnits = System.Numerics.Vector3.Normalize(dirUnits);
        return true;
    }

    private void TrackFlight(Godot.Collections.Array<Rid> exclusions, LaunchContext context)
    {
        if (FlightAtFieldTail() is not { } flight) return;
        if (!_liveFlights.Contains(flight)) _liveFlights.Add(flight);
        _exclusions[flight] = exclusions;
        _contexts[flight] = context;
    }

    private ProjectileFlight? FlightAtFieldTail()
    {
        for (var i = _field.Count - 1; i >= 0; i--)
        {
            if (_field.FlightAt(i) is { } flight) return flight;
        }
        return null;
    }

    public void Advance(double delta)
    {
        if (_field.Count == 0) return;
        _field.Advance(delta, CollideStep);
        foreach (var done in _pending) Resolve(done.Flight, done.Outcome, done.Context);
        _pending.Clear();
        PruneLiveFlights();
    }

    public void Clear()
    {
        _field.Clear();
        _pending.Clear();
        _liveFlights.Clear();
        _exclusions.Clear();
        _contexts.Clear();
        _hits.Clear();
    }

    private void PruneLiveFlights()
    {
        for (var i = _liveFlights.Count - 1; i >= 0; i--)
        {
            if (!_liveFlights[i].Done) continue;
            _exclusions.Remove(_liveFlights[i]);
            _contexts.Remove(_liveFlights[i]);
            _hits.Remove(_liveFlights[i]);
            _liveFlights.RemoveAt(i);
        }
    }

    private void Complete(ProjectileFlight flight, ProjectileOutcome outcome, LaunchContext context)
    {
        _pending.Add(new PendingCompletion(flight, outcome, context));
    }

    private ProjectileCollision? CollideStep(ProjectileFlight flight, System.Numerics.Vector3 fromUnits, System.Numerics.Vector3 toUnits)
    {
        if (flight.Resting) return null;
        var from = ToGodot(fromUnits);
        var to = ToGodot(toUnits);
        if ((to - from).LengthSquared() <= MinSegmentLengthSquared) return null;
        if (SegmentHit(from, to, flight) is not { } hit) return null;
        var collision = ToCollision(hit.Collider, flight, hit.Position);
        _hits[flight] = collision;
        return collision;
    }

    private ProjectileCollision ToCollision(GodotObject? collider, ProjectileFlight flight, Vector3 hitPosition)
    {
        if (TryHitVictim(collider, flight, hitPosition, out var hit)) return hit;
        return new ProjectileCollision(true, ToUnits(hitPosition));
    }

    private bool TryHitVictim(GodotObject? collider, ProjectileFlight flight, Vector3 hitPosition, out ProjectileCollision hit)
    {
        hit = default;
        if (collider is not { } obj) return false;
        if (FindActor(obj as Node) is not { } actor) return false;
        var (receiverKey, weaponKey, kind) = IdentityOf(obj);
        hit = new ProjectileCollision(true, ToUnits(hitPosition), receiverKey, weaponKey, kind);
        return true;
    }

    private static float CollisionRadiusMeters(ProjectileInfo info)
    {
        var radiusUnits = float.IsFinite(info.CollisionRadius) && info.CollisionRadius > 0 ? info.CollisionRadius : 0f;
        var meters = radiusUnits * WorldScale.Fo4ToGodot;
        return float.IsFinite(meters) && meters > 0 ? meters : 0f;
    }

    private (string? ReceiverKey, string? WeaponKey, ActorIdentityKind Kind) IdentityOf(GodotObject? collider)
    {
        if (collider is not Node node) return (null, null, ActorIdentityKind.Other);
        var actor = FindActor(node);
        if (actor is null) return (null, null, ActorIdentityKind.Other);
        var kind = actor.Kind == ActorKind.Player ? ActorIdentityKind.Player : ActorIdentityKind.Npc;
        return (actor.RefKey, actor.NpcKey, kind);
    }

    private static ActorIdentity? FindActor(Node? node)
    {
        for (; node != null; node = node.GetParent())
        {
            if (node is Node3D n3 && ActorCombat.Of(n3) is { } combat) return combat.Identity;
            if (node is PlayerController) return ActorRegistry.Player;
        }
        return null;
    }

    private static Godot.Collections.Array<Rid> ExclusionRidsFor(string? shooterRefKey)
    {
        var excluded = new Godot.Collections.Array<Rid>();
        if (string.IsNullOrEmpty(shooterRefKey)) return excluded;
        var shooter = ActorRegistry.Find(shooterRefKey)?.Node ?? NifAnimationClipSource.NodeOf(shooterRefKey);
        if (shooter is null || !GodotObject.IsInstanceValid(shooter)) return excluded;
        CollectRids(shooter, excluded);
        return excluded;
    }

    private static void CollectRids(Node node, Godot.Collections.Array<Rid> excluded)
    {
        if (node is CollisionObject3D body && GodotObject.IsInstanceValid(body)) excluded.Add(body.GetRid());
        foreach (var child in node.GetChildren()) CollectRids(child, excluded);
    }

    private World3D? ResolveWorld()
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return null;
        if (tree.CurrentScene is Node3D scene3 && GodotObject.IsInstanceValid(scene3) && scene3.GetWorld3D() is { } sceneWorld) return sceneWorld;
        if (tree.Root is { } root && GodotObject.IsInstanceValid(root) && root.GetWorld3D() is { } rootWorld) return rootWorld;
        return null;
    }

    private (Vector3 Position, GodotObject? Collider)? SegmentHit(Vector3 from, Vector3 to, ProjectileFlight flight)
    {
        var world = ResolveWorld();
        if (world is null || world.DirectSpaceState is not { } space) return null;
        using var query = PhysicsRayQueryParameters3D.Create(from, to, PhysicsLayers.FlightMask | PhysicsLayers.Bit(PhysicsLayers.CombatActor) | PhysicsLayers.Bit(PhysicsLayers.Default));
        query.Exclude = _exclusions.GetValueOrDefault(flight) ?? new Godot.Collections.Array<Rid>();
        query.HitBackFaces = true;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return null;
        var position = hit["position"].AsVector3();
        GodotObject? collider = hit.TryGetValue("collider", out var colliderValue) ? colliderValue.AsGodotObject() : null;
        return (position, collider);
    }

    private void Resolve(ProjectileFlight flight, ProjectileOutcome outcome, LaunchContext context)
    {
        var info = flight.Info;
        var at = ToGodot(flight.Position);
        if (outcome == ProjectileOutcome.Exploded && info.ExplosionKey is { } explosionKey)
        {
            Detonate(explosionKey, context, flight.Position);
            return;
        }
        if (outcome == ProjectileOutcome.Impact)
        {
            ResolveImpact(flight, context, at);
            return;
        }
        GD.Print($"[Projectile] {info.ProjectileKey} {outcome} at {at.X:0.#},{at.Y:0.#},{at.Z:0.#} after {flight.ElapsedSeconds:0.##} s / {flight.DistanceTraveled:0.#} unit(s)");
    }

    private void ResolveImpact(ProjectileFlight flight, LaunchContext context, Vector3 at)
    {
        var info = flight.Info;
        if (info.HasTimedExplosion)
        {
            GD.Print($"[Projectile] {info.ProjectileKey} Impact resting at {at.X:0.#},{at.Y:0.#},{at.Z:0.#} awaiting fuse");
            return;
        }
        if (info.HasDetonation && info.ExplosionKey is { } boomKey)
        {
            Detonate(boomKey, context, flight.Position);
            return;
        }
        ApplyDirectHit(context, flight, at);
    }

    private void ApplyDirectHit(LaunchContext context, ProjectileFlight flight, Vector3 at)
    {
        var amount = DirectDamageOf(context, flight);
        var receiver = ReceiverOf(context, flight);
        if (!ApplyDamageToTarget(receiver, amount, context, at)) return;
        PlayImpact(at, context, receiver);
        GD.Print($"[Projectile] {flight.Info.ProjectileKey} Impact dealt {amount:0.#} at {at.X:0.#},{at.Y:0.#},{at.Z:0.#}");
    }

    private bool ApplyDamageToTarget(string? targetRefKey, float amount, LaunchContext context, Vector3 at)
    {
        if (!string.IsNullOrEmpty(targetRefKey) && ActorRegistry.Find(targetRefKey) is { } target)
        {
            if (target.Kind == ActorKind.Player) return PlayerHit.Land(target, amount, DamageSource.Ranged, context.WeaponKey, at, at, context.Channels);
            return ApplyDamageToNpc(target, amount, context);
        }
        return false;
    }

    private static bool ApplyDamageToNpc(ActorIdentity target, float amount, LaunchContext context)
    {
        if (ActorCombat.Of(target.Node) is not { } combat) return false;
        var resolvedShooter = string.IsNullOrEmpty(context.ShooterRefKey) ? null : ActorRegistry.Find(context.ShooterRefKey);
        var source = ResolveNpcDamageSource(context.ShooterRefKey, resolvedShooter, ActorRegistry.Player);
        return context.Channels is { } channels
            ? combat.Damage(amount, source, context.WeaponKey, new ActorDamageSpec { Channels = channels })
            : combat.Damage(amount, source, context.WeaponKey, 0);
    }

    public static ActorIdentity? ResolveNpcDamageSource(string? shooterRefKey, ActorIdentity? resolvedShooter, ActorIdentity? player) =>
        string.IsNullOrEmpty(shooterRefKey) ? player : resolvedShooter;

    private static float DirectDamageOf(LaunchContext context, ProjectileFlight flight)
    {
        var fromLaunch = float.IsFinite(context.Damage) && context.Damage > 0 ? context.Damage : 0f;
        var fromForce = float.IsFinite(flight.Info.Force) && flight.Info.Force > 0 ? flight.Info.Force : 0f;
        var picked = fromLaunch > 0 ? fromLaunch : fromForce;
        return picked > MinDamage ? picked : MinDamage;
    }

    private string? ReceiverOf(LaunchContext context, ProjectileFlight flight)
    {
        bool hasCollision = _hits.TryGetValue(flight, out var collision);
        return ResolveDirectHitReceiver(hasCollision, hasCollision ? collision.ReceiverKey : null, context.TargetRefKey);
    }

    public static string? ResolveDirectHitReceiver(bool hasCollision, string? collisionReceiverKey, string? targetRefKey) =>
        hasCollision
            ? (string.IsNullOrEmpty(collisionReceiverKey) ? null : collisionReceiverKey)
            : targetRefKey;

    private void PlayImpact(Vector3 at, LaunchContext context, string? receiverKey)
    {
        var target = string.IsNullOrEmpty(receiverKey) ? null : ActorRegistry.Find(receiverKey)?.Node;
        if (target is null || !GodotObject.IsInstanceValid(target)) return;
        CombatSounds.PlayImpact(target, at, context.WeaponKey, null, receiverKey is { } key ? ActorRegistry.Find(key)?.NpcKey : null);
    }

    public void Explode(string explosionKey, string receiverRefKey, Vector3 at) => _hazards.PlaceAtPosition(receiverRefKey, explosionKey, at);

    private void Detonate(string explosionKey, LaunchContext context, System.Numerics.Vector3 positionUnits)
    {
        var at = ToGodot(positionUnits);
        var receiver = ReceiverFor(context, at);
        if (!string.IsNullOrEmpty(receiver)) _hazards.PlaceAtPosition(receiver, explosionKey, at);
        GD.Print($"[Projectile] {explosionKey} detonated at {at.X:0.#},{at.Y:0.#},{at.Z:0.#}");
    }

    private static string? ReceiverFor(LaunchContext context, Vector3 at)
    {
        if (!string.IsNullOrEmpty(context.ShooterRefKey)) return context.ShooterRefKey;
        if (!string.IsNullOrEmpty(context.TargetRefKey)) return context.TargetRefKey;
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node)) return player.RefKey;
        return null;
    }

    internal static System.Numerics.Vector3 ToUnits(Vector3 godot) =>
        new((float)godot.X * WorldScale.Fo4UnitsPerMeter, (float)godot.Y * WorldScale.Fo4UnitsPerMeter, (float)godot.Z * WorldScale.Fo4UnitsPerMeter);

    internal static Vector3 ToGodot(System.Numerics.Vector3 units) =>
        new(units.X * WorldScale.Fo4ToGodot, units.Y * WorldScale.Fo4ToGodot, units.Z * WorldScale.Fo4ToGodot);
}
