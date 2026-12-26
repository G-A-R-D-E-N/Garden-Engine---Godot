using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public readonly record struct ProjectileLaunch(
    string? WeaponKey,
    string? ShooterRefKey,
    string? TargetRefKey,
    float Damage,
    Vector3 Origin,
    Vector3 Direction,
    IReadOnlyList<TypedDamageChannel>? Channels = null,
    int StaggerMagnitude = 0,
    Func<ActorCombat, Vector3, Vector3, (float Damage, ActorDamageSpec Spec)?>? ResolveImpact = null,
    Action? OnImpactLanded = null,
    Func<Vector3, string?>? ImpactExplosion = null);

public sealed class ProjectileHost
{
    private const int MaxLive = 256;
    private const float MinSegmentLengthSquared = 1e-12f;
    private const float MinDamage = 0.01f;
    private const float MinSweptRadiusMeters = 0.01f;

    internal static readonly Func<Vector3, float?> DefaultWaterHeightAt = pos =>
        GameWater.HeightAt((float)pos.X, (float)pos.Z) is var h && float.IsFinite(h) ? h : null;

    internal static Func<Vector3, float?>? WaterHeightAt { get; set; }

    private readonly ProjectileField _field = new();
    private readonly HazardHost _hazards;
    private readonly List<PendingCompletion> _pending = [];
    private readonly List<ProjectileFlight> _liveFlights = [];
    private readonly Dictionary<ProjectileFlight, Godot.Collections.Array<Rid>> _exclusions = [];
    private readonly Dictionary<ProjectileFlight, LaunchContext> _contexts = [];
    private readonly Dictionary<ProjectileFlight, (ProjectileCollision Collision, Vector3 From, GodotObject? Collider)> _hits = [];

    public ProjectileHost(HazardHost hazards)
    {
        _hazards = hazards ?? throw new ArgumentNullException(nameof(hazards));
    }

    public int Live => _field.Count;

    public int RemainingCapacity => Math.Max(0, MaxLive - _field.Count);

    public bool HasCapacity => _field.Count < MaxLive;

    public bool HasCapacityFor(int count) => count >= 0 && _field.Count <= MaxLive - count;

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
        public LaunchContext(
            string? shooterRefKey,
            string? targetRefKey,
            string? weaponKey,
            float damage,
            System.Numerics.Vector3 originUnits,
            IReadOnlyList<TypedDamageChannel>? channels = null,
            int staggerMagnitude = 0,
            Func<ActorCombat, Vector3, Vector3, (float Damage, ActorDamageSpec Spec)?>? resolveImpact = null,
            Action? onImpactLanded = null,
            Func<Vector3, string?>? impactExplosion = null)
        {
            Channels = channels;
            ShooterRefKey = shooterRefKey;
            TargetRefKey = targetRefKey;
            WeaponKey = weaponKey;
            Damage = damage;
            OriginUnits = originUnits;
            StaggerMagnitude = staggerMagnitude;
            ResolveImpact = resolveImpact;
            OnImpactLanded = onImpactLanded;
            ImpactExplosion = impactExplosion;
        }

        public string? ShooterRefKey { get; }

        public string? TargetRefKey { get; }

        public string? WeaponKey { get; }

        public float Damage { get; }

        public IReadOnlyList<TypedDamageChannel>? Channels { get; }

        public System.Numerics.Vector3 OriginUnits { get; }

        public int StaggerMagnitude { get; }

        public Func<ActorCombat, Vector3, Vector3, (float Damage, ActorDamageSpec Spec)?>? ResolveImpact { get; }

        public Action? OnImpactLanded { get; }

        public Func<Vector3, string?>? ImpactExplosion { get; }

        public IReadOnlyList<string>? Mods { get; init; }
    }

    public static ProjectileInfo? ProjectileOf(string weaponKey) =>
        PlayRecordAccess.TryReadRecords(
            records => ProjectileRecords.ReadForWeapon(new RadicleRecordReader(records), weaponKey),
            out var info,
            ex => GD.PushWarning($"ProjectileHost.ProjectileOf record read failed: {ex.Message}"))
            ? info
            : null;

    public static ProjectileInfo? ProjectileOfLinks(string? overrideProjectileKey, string? ammoKey) =>
        PlayRecordAccess.TryReadRecords(
            records => ProjectileRecords.ReadForLinks(new RadicleRecordReader(records), overrideProjectileKey, ammoKey),
            out var info,
            ex => GD.PushWarning($"ProjectileHost.ProjectileOfLinks record read failed: {ex.Message}"))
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
        var context = new LaunchContext(
            launch.ShooterRefKey,
            launch.TargetRefKey,
            launch.WeaponKey,
            launch.Damage,
            originUnits,
            launch.Channels,
            launch.StaggerMagnitude,
            launch.ResolveImpact,
            launch.OnImpactLanded,
            launch.ImpactExplosion)
        {
            Mods = WeaponHitEffectsHost.ModsAtLaunch(launch.ShooterRefKey, launch.WeaponKey),
        };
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

    internal static bool StartsUnderwater(float fromY, float? fromWaterY) =>
        fromWaterY is { } y && float.IsFinite(y) && fromY <= y;

    internal static float? WaterEntryFraction(float fromY, float toY, float? toWaterY)
    {
        if (toWaterY is not { } y || !float.IsFinite(y) || toY > y) return null;
        if (fromY <= y) return 0f;
        var span = fromY - toY;
        return span > 0f ? Math.Clamp((fromY - y) / span, 0f, 1f) : 0f;
    }

    internal static float SegmentFraction(Vector3 from, Vector3 seg, Vector3 hitPosition)
    {
        var lenSq = seg.LengthSquared();
        if (lenSq <= MinSegmentLengthSquared) return 0f;
        return Math.Clamp((float)((hitPosition - from).Dot(seg) / lenSq), 0f, 1f);
    }

    internal static bool WaterComesFirst(float? waterFraction, float solidFraction) =>
        waterFraction is { } w && w < solidFraction;

    private ProjectileCollision? CollideStep(ProjectileFlight flight, System.Numerics.Vector3 fromUnits, System.Numerics.Vector3 toUnits)
    {
        if (flight.Resting) return null;
        var from = ToGodot(fromUnits);
        var to = ToGodot(toUnits);
        var seg = to - from;
        if (seg.LengthSquared() <= MinSegmentLengthSquared) return null;
        float? waterFraction = null;
        if (flight.Info.ExtinguishInWater && WaterHeightAt is { } waterAt)
        {
            if (StartsUnderwater((float)from.Y, waterAt(from)))
                return new ProjectileCollision(true, ToUnits(from), HitWater: true);
            waterFraction = WaterEntryFraction((float)from.Y, (float)to.Y, waterAt(to));
        }
        var solidHit = SegmentHit(from, to, flight);
        if (solidHit is { } hit)
        {
            var solidFraction = SegmentFraction(from, seg, hit.Position);
            if (!WaterComesFirst(waterFraction, solidFraction))
            {
                var collision = ToCollision(hit.Collider, flight, hit.Position, hit.Normal);
                _hits[flight] = (collision, from, hit.Collider);
                return collision;
            }
        }
        if (waterFraction is { } entry)
        {
            var waterPoint = from + seg * entry;
            return new ProjectileCollision(true, ToUnits(waterPoint), HitWater: true);
        }
        return null;
    }

    private ProjectileCollision ToCollision(GodotObject? collider, ProjectileFlight flight, Vector3 hitPosition, Vector3 hitNormal)
    {
        var normal = new System.Numerics.Vector3((float)hitNormal.X, (float)hitNormal.Y, (float)hitNormal.Z);
        if (TryHitVictim(collider, flight, hitPosition, normal, out var hit)) return hit;
        if (DestructibleHost.TryGet(collider, out var thing)) return new ProjectileCollision(true, ToUnits(hitPosition), thing.RefKey, Normal: normal);
        return new ProjectileCollision(true, ToUnits(hitPosition), Normal: normal);
    }

    private bool TryHitVictim(GodotObject? collider, ProjectileFlight flight, Vector3 hitPosition, System.Numerics.Vector3 normal, out ProjectileCollision hit)
    {
        hit = default;
        if (collider is not { } obj) return false;
        if (FindActor(obj as Node) is not { } actor) return false;
        var (receiverKey, weaponKey, kind) = IdentityOf(obj);
        hit = new ProjectileCollision(true, ToUnits(hitPosition), receiverKey, weaponKey, kind, normal);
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

    private static float EffectiveRadiusMeters(ProjectileFlight flight)
    {
        var radiusUnits = flight.EffectiveCollisionRadius;
        if (!float.IsFinite(radiusUnits) || radiusUnits <= 0f) return 0f;
        var meters = radiusUnits * WorldScale.Fo4ToGodot;
        return float.IsFinite(meters) && meters > 0f ? meters : 0f;
    }

    private (Vector3 Position, Vector3 Normal, GodotObject? Collider)? SegmentHit(Vector3 from, Vector3 to, ProjectileFlight flight)
    {
        var world = ResolveWorld();
        if (world is null || world.DirectSpaceState is not { } space) return null;
        var mask = PhysicsLayers.FlightMask | PhysicsLayers.Bit(PhysicsLayers.CombatActor) | PhysicsLayers.Bit(PhysicsLayers.Default);
        var exclude = _exclusions.GetValueOrDefault(flight) ?? new Godot.Collections.Array<Rid>();
        var radius = EffectiveRadiusMeters(flight);
        if (radius > MinSweptRadiusMeters && SweptSphereHit(space, from, to, radius, mask, exclude) is { } swept)
            return swept;
        using var query = PhysicsRayQueryParameters3D.Create(from, to, mask);
        query.Exclude = exclude;
        query.HitBackFaces = true;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return null;
        var position = hit["position"].AsVector3();
        var normal = hit.TryGetValue("normal", out var normalValue) ? normalValue.AsVector3() : Vector3.Up;
        GodotObject? collider = hit.TryGetValue("collider", out var colliderValue) ? colliderValue.AsGodotObject() : null;
        return (position, normal, collider);
    }

    private static (Vector3 Position, Vector3 Normal, GodotObject? Collider)? SweptSphereHit(
        PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to, float radius, uint mask, Godot.Collections.Array<Rid> exclude)
    {
        using var shape = new SphereShape3D { Radius = radius };
        using var query = new PhysicsShapeQueryParameters3D
        {
            Shape = shape,
            Transform = new Transform3D(Basis.Identity, from),
            Motion = to - from,
            CollisionMask = mask,
            Exclude = exclude,
        };
        var cast = space.CastMotion(query);
        if (cast.Length < 2) return null;
        var fraction = cast[0];
        if (fraction >= 1f) return null;
        var hitOrigin = from + (to - from) * fraction;
        query.Transform = new Transform3D(Basis.Identity, hitOrigin);
        query.Motion = Vector3.Zero;
        using var rest = space.GetRestInfo(query);
        if (rest.Count == 0) return null;
        var position = rest.TryGetValue("point", out var pointValue) ? pointValue.AsVector3() : hitOrigin;
        var normal = rest.TryGetValue("normal", out var normalValue) ? normalValue.AsVector3() : Vector3.Up;
        GodotObject? collider = rest.TryGetValue("collider_id", out var idValue) ? GodotObject.InstanceFromId(idValue.AsUInt64()) : null;
        return (position, normal, collider);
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
        if (info.HasExplosion && info.ExplosionKey is { } boomKey)
        {
            if (ReceiverOf(context, flight) is not null) ApplyDirectHit(context, flight, at);
            var detonated = context.ImpactExplosion?.Invoke(at);
            if (ShouldDetonateProjectileExplosion(detonated, boomKey))
                Detonate(boomKey, context, flight.Position);
            return;
        }
        ApplyDirectHit(context, flight, at);
        context.ImpactExplosion?.Invoke(at);
    }

    internal static bool ShouldDetonateProjectileExplosion(string? weaponDetonatedExplosionKey, string? projectileExplosionKey) =>
        !string.IsNullOrWhiteSpace(projectileExplosionKey)
        && !string.Equals(weaponDetonatedExplosionKey, projectileExplosionKey, StringComparison.OrdinalIgnoreCase);

    private void ApplyDirectHit(LaunchContext context, ProjectileFlight flight, Vector3 at)
    {
        var amount = DirectDamageOf(context, flight);
        var receiver = ReceiverOf(context, flight);
        var hit = _hits.TryGetValue(flight, out var worldHit);
        var from = hit ? worldHit.From : ToGodot(context.OriginUnits);
        var hitNormal = hit
            ? new Vector3(worldHit.Collision.Normal.X, worldHit.Collision.Normal.Y, worldHit.Collision.Normal.Z)
            : (from - at);
        if (hitNormal.LengthSquared() < MinSegmentLengthSquared) hitNormal = Vector3.Up;
        else hitNormal = hitNormal.Normalized();
        if (receiver is null && hit)
        {
            PlayWorldImpact(from, at, hitNormal, worldHit.Collider as Node3D, context);
            ApplyClutterImpact(worldHit.Collider, from, at, amount, flight.Info.Force);
        }
        if (!WeaponHitEffectsHost.LandAsLaunched(context.ShooterRefKey, context.WeaponKey, context.Mods, () => ApplyDamageToTarget(receiver, amount, context, from, at))) return;
        context.OnImpactLanded?.Invoke();
        PlayImpact(at, hitNormal, context, receiver);
        GD.Print($"[Projectile] {flight.Info.ProjectileKey} Impact dealt {amount:0.#} at {at.X:0.#},{at.Y:0.#},{at.Z:0.#}");
    }

    private bool ApplyDamageToTarget(string? targetRefKey, float amount, LaunchContext context, Vector3 from, Vector3 at)
    {
        if (!string.IsNullOrEmpty(targetRefKey) && ActorRegistry.Find(targetRefKey) is { } target)
        {
            if (target.Kind == ActorKind.Player)
            {
                var scaled = context.ResolveImpact is null ? amount * LegendaryMultiplierFor(context.ShooterRefKey) : amount;
                return PlayerHit.Land(target, new PlayerStrike(scaled, DamageSource.Ranged, context.WeaponKey, ToGodot(context.OriginUnits), at), context.Channels, context.ShooterRefKey);
            }
            return ApplyDamageToNpc(target, amount, context, from, at);
        }
        if (string.IsNullOrEmpty(targetRefKey) || !DestructibleHost.TryFind(targetRefKey, out var thing)) return false;
        DestructibleHost.Strike(thing, context.Channels, amount, string.IsNullOrEmpty(context.ShooterRefKey) ? ActorRegistry.Player?.RefKey : context.ShooterRefKey);
        return true;
    }

    private static bool ApplyDamageToNpc(ActorIdentity target, float amount, LaunchContext context, Vector3 from, Vector3 at)
    {
        if (ActorCombat.Of(target.Node) is not { } combat) return false;
        var resolvedShooter = string.IsNullOrEmpty(context.ShooterRefKey) ? null : ActorRegistry.Find(context.ShooterRefKey);
        var source = ResolveNpcDamageSource(context.ShooterRefKey, resolvedShooter, ActorRegistry.Player);
        if (context.ResolveImpact?.Invoke(combat, from, at) is { } resolved)
            return combat.Damage(resolved.Damage, source, context.WeaponKey, resolved.Spec.HitPosition is null ? resolved.Spec with { HitPosition = at } : resolved.Spec);
        var delta = at - from;
        Vector3? direction = delta.LengthSquared() > MinSegmentLengthSquared ? delta.Normalized() : null;
        var part = ActorHitPart.Of(target, from, at);
        var spec = new ActorDamageSpec
        {
            StaggerMagnitude = context.StaggerMagnitude,
            HitDirection = direction,
            HitPosition = at,
            HitPartType = part,
            Channels = context.Channels,
        };
        var scaled = amount * LegendaryMultiplierFor(context.ShooterRefKey);
        return combat.Damage(scaled, source, context.WeaponKey, spec);
    }

    private static float LegendaryMultiplierFor(string? shooterRefKey)
    {
        if (string.IsNullOrEmpty(shooterRefKey)) return 1f;
        if (ActorRegistry.Find(shooterRefKey) is { Kind: not ActorKind.Player, Node: { } node }
            && ActorCombat.Of(node) is { } combat)
            return (float)combat.State.LegendaryDamageMultiplier;
        return 1f;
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
        bool hasCollision = _hits.TryGetValue(flight, out var hit);
        return ResolveDirectHitReceiver(hasCollision, hasCollision ? hit.Collision.ReceiverKey : null, context.TargetRefKey);
    }

    public static string? ResolveDirectHitReceiver(bool hasCollision, string? collisionReceiverKey, string? targetRefKey) =>
        hasCollision
            ? (string.IsNullOrEmpty(collisionReceiverKey) ? null : collisionReceiverKey)
            : targetRefKey;

    private void PlayImpact(Vector3 at, Vector3 normal, LaunchContext context, string? receiverKey)
    {
        var identity = string.IsNullOrEmpty(receiverKey) ? null : ActorRegistry.Find(receiverKey);
        var target = identity?.Node;
        if (target is null || !GodotObject.IsInstanceValid(target)) return;
        var attackerNpcKey = string.IsNullOrEmpty(context.ShooterRefKey) ? null : ActorRegistry.Find(context.ShooterRefKey)?.NpcKey;
        CombatSounds.PlayImpact(target, at, context.WeaponKey, attackerNpcKey, identity?.NpcKey);
        DynamicDecalHost.Ensure(target).PlaceImpact(context.WeaponKey, attackerNpcKey, identity?.NpcKey, null, at, normal, attachTo: target);
    }

    private static void PlayWorldImpact(Vector3 from, Vector3 at, Vector3 normal, Node3D? collider, LaunchContext context)
    {
        var anchor = (string.IsNullOrEmpty(context.ShooterRefKey) ? null : ActorRegistry.Find(context.ShooterRefKey)?.Node) ?? ActorRegistry.Player?.Node;
        if (anchor is null || !GodotObject.IsInstanceValid(anchor)) return;
        var surface = CombatSounds.SurfaceAlong?.Invoke(from, at);
        var attackerNpcKey = string.IsNullOrEmpty(context.ShooterRefKey) ? null : ActorRegistry.Find(context.ShooterRefKey)?.NpcKey;
        CombatSounds.PlayImpact(anchor, at, context.WeaponKey, attackerNpcKey, null, surface);
        DynamicDecalHost.Ensure(anchor).PlaceImpact(context.WeaponKey, attackerNpcKey, null, surface, at, normal, attachTo: collider);
    }

    private static void ApplyClutterImpact(GodotObject? collider, Vector3 from, Vector3 at, float damage, float force)
    {
        var delta = at - from;
        if (delta.LengthSquared() <= MinSegmentLengthSquared) return;
        float magnitude = ClutterBodies.ImpactImpulseMagnitude(force, damage);
        if (magnitude <= 0f) return;
        Node? current = collider as Node;
        for (int depth = 0; depth < 4 && GodotObject.IsInstanceValid(current); depth++)
        {
            if (current is Node3D candidate && candidate.HasMeta(ClutterBodies.SpecMeta))
            {
                ClutterBodies.ApplyImpactImpulse(candidate, delta.Normalized() * magnitude, at);
                return;
            }
            current = current.GetParent();
        }
    }

    public void Explode(string explosionKey, string receiverRefKey, Vector3 at, string? weaponKey = null) => _hazards.PlaceAtPosition(receiverRefKey, receiverRefKey, explosionKey, at, weaponKey);

    private void Detonate(string explosionKey, LaunchContext context, System.Numerics.Vector3 positionUnits)
    {
        var at = ToGodot(positionUnits);
        var playerKey = ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node) ? player.RefKey : null;
        var (anchor, owner) = BlastKeys(context.ShooterRefKey, context.TargetRefKey, playerKey);
        if (!string.IsNullOrEmpty(anchor)) _hazards.PlaceAtPosition(anchor, owner, explosionKey, at, context.WeaponKey);
        GD.Print($"[Projectile] {explosionKey} detonated at {at.X:0.#},{at.Y:0.#},{at.Z:0.#}");
    }

    public static (string? Anchor, string? Owner) BlastKeys(string? shooterRefKey, string? targetRefKey, string? playerRefKey) =>
        string.IsNullOrEmpty(shooterRefKey)
            ? (string.IsNullOrEmpty(targetRefKey) ? playerRefKey : targetRefKey, null)
            : (shooterRefKey, shooterRefKey);

    internal static System.Numerics.Vector3 ToUnits(Vector3 godot) =>
        new((float)godot.X * WorldScale.Fo4UnitsPerMeter, (float)godot.Y * WorldScale.Fo4UnitsPerMeter, (float)godot.Z * WorldScale.Fo4UnitsPerMeter);

    internal static Vector3 ToGodot(System.Numerics.Vector3 units) =>
        new(units.X * WorldScale.Fo4ToGodot, units.Y * WorldScale.Fo4ToGodot, units.Z * WorldScale.Fo4ToGodot);
}
