using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth;

internal sealed class PlayerHitContext
{
    public required CollisionObject3D Owner { get; init; }
    public required CameraRig Rig { get; init; }
    public required float EyeHeight { get; init; }
    public required WeaponAttack Attack { get; init; }
    public string? ProjectileKey { get; init; }
    public Action? OnHitLanded { get; init; }
    public MeleeCombatSettings? MeleeSettings { get; init; }
    public WeaponController? Weapons { get; init; }
    public bool PlayerSneaking { get; init; }
    public PairedKillMoveHost? KillMove { get; init; }
}

internal static class PlayerCombatActions
{
    internal static ProjectileHost? Projectiles { get; set; }

    internal static event Action<double>? RecoilKicked;

    public static void ResolveHit(PlayerHitContext context)
    {
        if (!IsValid(context)) return;
        ApplyRecoil(context);
        if (context.Attack.Kind is AttackKind.Throw or AttackKind.Mine)
        {
            TryLaunchThrown(context.Attack, context.Rig.Camera.GlobalTransform);
            return;
        }
        var shot = context.Attack.Kind == AttackKind.Shot;
        var projInfo = shot && Projectiles is not null ? ResolveProjectile(context) : null;
        if (shot && projInfo is { UsesBallisticFlight: true, Speed: > 0f } && TryLaunchBallistic(context, projInfo))
        {
            ShotEffects.Play(context, false, default, CastRange(context));
            return;
        }
        var hits = CollectHits(context, shot);
        if (shot) ShotEffects.Play(context, hits.Count > 0, hits.Count > 0 ? hits[0].At : default, CastRange(context));
        var classified = ClassifyTargets(context, hits);
        var landed = false;
        foreach (var (target, at, normal, direction) in hits)
        {
            PlayImpact(context, target, at, normal);
            if (target is not null && classified.TryGetValue(target, out var attack) && LandHits(context, target, attack, direction, at))
                landed = true;
            if (shot)
            {
                var detonated = WeaponHitEffectsHost.Explode(at);
                // Projectile detonation can differ from the weapon's impact explosion; only skip when they match.
                if (projInfo is { HasExplosion: true, ExplosionKey: { } explosionKey }
                    && !string.Equals(detonated, explosionKey, StringComparison.OrdinalIgnoreCase))
                    Projectiles?.Explode(explosionKey, ActorRegistry.Player?.RefKey ?? context.Attack.WeaponKey, at, context.Attack.WeaponKey);
            }
        }
        if (landed) context.OnHitLanded?.Invoke();
    }

    private static List<(ActorCombat? Target, Vector3 At, Vector3 Normal, Vector3 Direction)> CollectHits(PlayerHitContext context, bool shot)
    {
        var rays = shot ? context.Attack.Pellets : 1;
        var offsets = PelletSpread.Offsets(rays, shot ? ShotCone(context) : 0, Random.Shared.NextDouble);
        var hits = new List<(ActorCombat? Target, Vector3 At, Vector3 Normal, Vector3 Direction)>(Math.Max(1, rays));
        foreach (var (yaw, pitch) in offsets)
        {
            var direction = SpreadDirection(context.Rig.Camera.GlobalTransform.Basis, yaw, pitch);
            if (!TryCast(context, direction, out var target, out var at, out var normal, out var collider)) continue;
            hits.Add((target, at, normal, direction));
            if (target is null) StrikeObject(context, collider, at);
        }
        if (!shot && context.Attack.Kind == AttackKind.Swing && WeaponHitEffectsHost.Perks?.CanSweepAttack("Player") == true)
            CollectSweepTargets(context, hits);
        return hits;
    }

    private static void CollectSweepTargets(PlayerHitContext context, List<(ActorCombat? Target, Vector3 At, Vector3 Normal, Vector3 Direction)> hits)
    {
        var origin = CastOrigin(context);
        var forward = -context.Rig.Camera.GlobalTransform.Basis.Z;
        var range = CastRange(context);
        var rangeSq = range * range;
        var seen = new HashSet<ActorCombat>();
        foreach (var hit in hits)
            if (hit.Target is { } existing) seen.Add(existing);
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(actor.Node) || ActorCombat.Of(actor.Node) is not { State.IsDead: false } combat || seen.Contains(combat))
                continue;
            var targetPos = actor.Node.GlobalPosition + Vector3.Up * (context.EyeHeight * 0.7f);
            var delta = targetPos - origin;
            var distSq = delta.LengthSquared();
            if (distSq <= 1e-6f || distSq > rangeSq) continue;
            var dir = delta / Mathf.Sqrt(distSq);
            if (dir.Dot(forward) < 0.45f) continue;
            hits.Add((combat, targetPos, -dir, dir));
            seen.Add(combat);
        }
    }

    private static void StrikeObject(PlayerHitContext context, GodotObject? collider, Vector3 at)
    {
        if (!DestructibleHost.TryGet(collider, out var thing)) return;
        var attack = context.Weapons is { } weapons
            ? weapons.AtRange(context.Attack, context.Owner.GlobalPosition.DistanceTo(at) * WorldScale.Fo4UnitsPerMeter)
            : context.Attack;
        var physical = attack.Damage + attack.AmmoDamage;
        DestructibleHost.Strike(thing, WeaponRecords.ChannelsOf(physical, attack.Typed), physical, ActorRegistry.Player?.RefKey);
    }

    private static Dictionary<ActorCombat, WeaponAttack> ClassifyTargets(PlayerHitContext context, List<(ActorCombat? Target, Vector3 At, Vector3 Normal, Vector3 Direction)> hits)
    {
        var classified = new Dictionary<ActorCombat, WeaponAttack>();
        foreach (var hit in hits)
            if (hit.Target is { } target && GodotObject.IsInstanceValid(target) && !classified.ContainsKey(target))
                classified[target] = Classify(context, target);
        return classified;
    }

    private static double ShotCone(PlayerHitContext context)
    {
        var cone = context.Attack.ConeDegrees(context.Rig.IsAiming);
        return WeaponHitEffectsHost.Perks?.ApplyOr(PerkEntryPointEvaluator.ModWeaponAttackCone, "Player", cone) ?? cone;
    }

    internal static Vector3 SpreadDirection(Basis basis, double yawDegrees, double pitchDegrees)
    {
        var spread = basis * new Basis(Vector3.Up, Mathf.DegToRad((float)yawDegrees)) * new Basis(Vector3.Right, Mathf.DegToRad((float)pitchDegrees));
        return -spread.Z;
    }

    private static ProjectileInfo? ResolveProjectile(PlayerHitContext context)
    {
        if (context.Weapons is { Weapon: { } held } weapons
            && string.Equals(weapons.WeaponKey, context.Attack.WeaponKey, StringComparison.OrdinalIgnoreCase))
            return ProjectileHost.ProjectileOfLinks(held.Links.ProjectileKey, held.Core.AmmoKey);
        return !string.IsNullOrEmpty(context.Attack.WeaponKey) ? ProjectileHost.ProjectileOf(context.Attack.WeaponKey) : null;
    }

    private sealed record BallisticLaunchSnapshot(
        WeaponController? Weapons,
        WeaponInfo? Weapon,
        WeaponAttack Attack,
        Vector3 Origin,
        Vector3 Forward,
        bool PlayerSneaking,
        MeleeCombatSettings? MeleeSettings);

    private static bool TryLaunchBallistic(PlayerHitContext context, ProjectileInfo info)
    {
        var pellets = Math.Max(1, context.Attack.Pellets);
        if (Projectiles is not { } host || !host.HasCapacityFor(pellets)) return false;
        var offsets = PelletSpread.Offsets(pellets, ShotCone(context), Random.Shared.NextDouble);
        var origin = CastOrigin(context);
        var snapshot = new BallisticLaunchSnapshot(
            context.Weapons,
            context.Weapons?.Weapon,
            context.Attack,
            origin,
            -context.Rig.Camera.GlobalTransform.Basis.Z,
            context.PlayerSneaking,
            context.MeleeSettings);
        // WeaponController.BuildAttack already scales Damage, AmmoDamage, and Typed per pellet.
        var perPelletDamage = (float)context.Attack.TotalDamage;
        var channels = WeaponRecords.ChannelsOf(context.Attack.Damage + context.Attack.AmmoDamage, context.Attack.Typed);
        var impactExplosion = WeaponHitEffectsHost.ImpactExplosionKey(context.Weapons?.Weapon);
        var launchWeaponKey = context.Attack.WeaponKey;
        Func<Vector3, string?>? onImpactExplosion = impactExplosion is null
            ? null
            : impactAt => WeaponHitEffectsHost.DetonateExplosion(impactExplosion, launchWeaponKey, impactAt);
        var launched = false;
        foreach (var (yaw, pitch) in offsets)
        {
            var direction = SpreadDirection(context.Rig.Camera.GlobalTransform.Basis, yaw, pitch);
            var launch = new ProjectileLaunch(
                context.Attack.WeaponKey,
                ActorRegistry.Player?.RefKey,
                null,
                perPelletDamage,
                origin,
                direction,
                channels,
                context.Attack.StaggerMagnitude,
                (target, from, at) => ResolveBallisticImpact(snapshot, target, from, at),
                context.OnHitLanded,
                onImpactExplosion);
            if (host.Launch(info, launch)) launched = true;
        }
        return launched;
    }

    private static (float Damage, ActorDamageSpec Spec)? ResolveBallisticImpact(BallisticLaunchSnapshot snapshot, ActorCombat target, Vector3 from, Vector3 at)
    {
        if (!GodotObject.IsInstanceValid(target)) return null;
        var classified = ClassifySnapshot(snapshot, target);
        var delta = at - from;
        var direction = delta.LengthSquared() > 1e-12f ? delta.Normalized() : snapshot.Forward;
        var part = ActorHitPart.Of(target.Identity, from, at);
        var channels = WeaponRecords.ChannelsOf(classified.Damage + classified.AmmoDamage, classified.Typed);
        var spec = new ActorDamageSpec
        {
            StaggerMagnitude = classified.StaggerMagnitude,
            HitDirection = direction,
            HitPartType = part,
            Channels = channels,
            ProjectileCount = classified.Pellets,
        };
        return ((float)classified.TotalDamage, spec);
    }

    private static WeaponAttack ClassifySnapshot(BallisticLaunchSnapshot snapshot, ActorCombat target)
    {
        var ranged = snapshot.Weapons is { } weapons && snapshot.Weapon is { } held && GodotObject.IsInstanceValid(target.Identity.Node)
            ? weapons.AtRange(snapshot.Attack, held, snapshot.Origin.DistanceTo(target.Identity.Node.GlobalPosition) * WorldScale.Fo4UnitsPerMeter)
            : snapshot.Attack;
        var attack = ranged.ForTarget(target.Identity.RefKey, snapshot.PlayerSneaking && TargetUndetected(target), snapshot.MeleeSettings);
        var perked = snapshot.Weapons is { } controller && snapshot.Weapon is { } w
            ? controller.Against(attack, w, target.Identity.RefKey)
            : attack;
        return perked.Kind == AttackKind.Bash ? perked : WeaponHitEffectsHost.Scaled(perked, target, snapshot.Weapon, snapshot.Attack.WeaponKey);
    }

    private static void TryLaunchThrown(WeaponAttack attack, Transform3D cam)
    {
        var launch = new ProjectileLaunch(
            attack.WeaponKey,
            ActorRegistry.Player?.RefKey,
            null,
            (float)attack.TotalDamage,
            cam.Origin,
            -cam.Basis.Z,
            WeaponRecords.ChannelsOf(attack.Damage + attack.AmmoDamage, attack.Typed),
            attack.StaggerMagnitude);
        if (!ProjectileHost.TryLaunchFromWeapon(launch, Projectiles)) return;
        GD.Print($"[Projectile] player threw {attack.WeaponKey}");
    }

    private static bool IsValid(PlayerHitContext context) =>
        GodotObject.IsInstanceValid(context.Owner)
        && GodotObject.IsInstanceValid(context.Rig)
        && GodotObject.IsInstanceValid(context.Rig.Camera)
        && context.Owner.GetWorld3D() is { };

    private static void ApplyRecoil(PlayerHitContext context)
    {
        if (context.Attack.Recoil is { } recoil)
        {
            var roll = Random.Shared.NextDouble();
            var (pitch, yaw) = recoil.KickRadians(roll, Random.Shared.NextDouble(), context.Rig.IsAiming);
            context.Rig.Kick(pitch, yaw);
            RecoilKicked?.Invoke(recoil.PitchKickRadians(roll, context.Rig.IsAiming));
        }
    }

    private static bool TryCast(PlayerHitContext context, Vector3 direction, out ActorCombat? target, out Vector3 at, out Vector3 normal, out GodotObject? collider)
    {
        target = null;
        collider = null;
        at = default;
        normal = -direction;
        var attack = context.Attack;
        var range = CastRange(context);
        if (attack.Kind is AttackKind.Throw or AttackKind.Mine || range <= 0f) return false;
        var from = CastOrigin(context);
        using var query = PhysicsRayQueryParameters3D.Create(from, from + direction * range);
        query.Exclude = new Godot.Collections.Array<Rid> { context.Owner.GetRid() };
        query.CollisionMask = PhysicsLayers.FlightMask | PhysicsLayers.Bit(PhysicsLayers.CombatActor);
        using var hit = context.Owner.GetWorld3D()!.DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return false;
        collider = hit["collider"].AsGodotObject();
        target = FindCombat(collider as Node);
        at = hit["position"].AsVector3();
        normal = (Vector3)hit["normal"];
        return true;
    }

    private static Vector3 CastOrigin(PlayerHitContext context) =>
        context.Attack.Kind is AttackKind.Swing or AttackKind.Bash
            ? context.Owner.GlobalPosition + Vector3.Up * context.EyeHeight
            : context.Rig.Camera.GlobalTransform.Origin;

    private static float CastRange(PlayerHitContext context)
    {
        var attack = context.Attack;
        if (attack.Kind is AttackKind.Swing or AttackKind.Bash)
            return PlayerWeaponRecords.SwingRangeMeters(attack.Reach);
        var projectile = string.IsNullOrEmpty(context.ProjectileKey) ? null : PlayerWeaponRecords.ProjectileInfoOf(context.ProjectileKey);
        var rangeFactor = WeaponHitEffectsHost.Perks?.ApplyOr(PerkEntryPointEvaluator.ModWeaponRange, "Player", 1.0) ?? 1.0;
        return ShotCastRangeMeters(attack, projectile, rangeFactor);
    }

    internal static float ShotCastRangeMeters(WeaponAttack attack, ProjectileInfo? projectile, double rangeFactor = 1.0)
    {
        double? projectileRangeUnits = projectile is { } info ? info.Range * (double)WorldScale.Fo4UnitsPerMeter : null;
        var reachUnits = RangedFalloff.ShotCastRangeUnits(attack.MaxRange, projectileRangeUnits, rangeFactor);
        return (float)(reachUnits / WorldScale.Fo4UnitsPerMeter);
    }

    private static void PlayImpact(PlayerHitContext context, ActorCombat? target, Vector3 at, Vector3 normal)
    {
        var surface = target is null ? CombatSounds.SurfaceAlong?.Invoke(context.Rig.Camera.GlobalTransform.Origin, at) : null;
        CombatSounds.PlayImpact(context.Owner, at, context.Attack.WeaponKey, null, target?.Identity.NpcKey, surface, context.Weapons?.Weapon?.Links.ImpactDataSet);
        DynamicDecalHost.Ensure(context.Owner).PlaceImpact(context.Attack.WeaponKey, null, target?.Identity.NpcKey, surface, at, normal);
    }

    private static bool LandHits(PlayerHitContext context, ActorCombat target, WeaponAttack classified, Vector3 direction, Vector3 at)
    {
        if (!GodotObject.IsInstanceValid(target)) return false;
        var from = CastOrigin(context);
        var reach = CastRange(context) + (classified.Kind is AttackKind.Swing or AttackKind.Bash ? from.DistanceTo(target.Identity.Node.GlobalPosition) : 0f);
        var part = ActorHitPart.Of(target.Identity, from, from + direction * reach);
        var channels = WeaponRecords.ChannelsOf(classified.Damage + classified.AmmoDamage, classified.Typed);
        var spec = new ActorDamageSpec { StaggerMagnitude = classified.StaggerMagnitude, HitDirection = direction, HitPosition = at, HitPartType = part, Channels = channels, Bash = classified.Kind == AttackKind.Bash, ProjectileCount = classified.Pellets };
        var killMove = classified.Kind == AttackKind.Swing && context.KillMove is { Active: false } && ActorRegistry.Player is { } attackerIdentity
            && context.KillMove.TryStartForStrike(attackerIdentity, target.Identity, context.Owner, classified.TotalDamage, classified.WeaponKey, spec with { HitPosition = null });
        return killMove || ApplyHit(classified, target, spec);
    }

    private static WeaponAttack Classify(PlayerHitContext context, ActorCombat target)
    {
        var attack = AtRange(context, target).ForTarget(target.Identity.RefKey, context.PlayerSneaking && TargetUndetected(target), context.MeleeSettings);
        var perked = WeaponHitEffectsHost.Weapons?.Against(attack, target.Identity.RefKey) ?? attack;
        if (perked.Kind == AttackKind.Bash)
        {
            var critChance = WeaponHitEffectsHost.Perks?.ApplyOr(PerkEntryPointEvaluator.ModBashCriticalChance, "Player", 0.0, target.Identity.RefKey) ?? 0.0;
            if (double.IsFinite(critChance) && critChance > 0.0 && Random.Shared.NextDouble() < critChance * 0.01)
                return perked.Multiplied(1.5);
            return perked;
        }
        return WeaponHitEffectsHost.Scaled(perked, target);
    }

    private static WeaponAttack AtRange(PlayerHitContext context, ActorCombat target) =>
        context.Weapons is { } weapons && GodotObject.IsInstanceValid(target.Identity.Node)
            ? weapons.AtRange(context.Attack, context.Owner.GlobalPosition.DistanceTo(target.Identity.Node.GlobalPosition) * WorldScale.Fo4UnitsPerMeter)
            : context.Attack;

    private static bool ApplyHit(WeaponAttack classified, ActorCombat target, ActorDamageSpec spec)
    {
        if (!GodotObject.IsInstanceValid(target)) return false;
        if (TryPairedHit(classified, target, spec.Channels)) return true;
        return target.Damage((float)classified.TotalDamage, ActorRegistry.Player, classified.WeaponKey, spec);
    }

    private static bool TryPairedHit(WeaponAttack attack, ActorCombat target, IReadOnlyList<TypedDamageChannel>? channels)
    {
        if (attack.Kind != AttackKind.Swing || ActorRegistry.Player is not { } playerIdentity) return false;
        return ActorCombat.TryBeginPairedOnDamage(target.Identity, playerIdentity, attack.WeaponKey, true, attack.TotalDamage, attack.SneakAttack, 1, channels) is not null;
    }

    private static bool TargetUndetected(ActorCombat target)
    {
        var node = target.GetParent() as Node3D;
        if (node is null || !GodotObject.IsInstanceValid(node)) return false;
        var perception = node.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName);
        if (perception is null)
        {
            GD.PushWarning($"[Combat] sneak check denied: ActorPerception missing on {node.Name}");
            return false;
        }
        if (perception.Seeing || perception.IsAlert) return false;
        var player = ActorRegistry.Player;
        if (player is null) return false;
        return perception.LastKnownSubject is null || !string.Equals(perception.LastKnownSubject, player.RefKey, StringComparison.OrdinalIgnoreCase);
    }

    private static ActorCombat? FindCombat(Node? node)
    {
        for (; node != null; node = node.GetParent())
            if (node is Node3D n3 && ActorCombat.Of(n3) is { } combat) return combat;
        return null;
    }
}
