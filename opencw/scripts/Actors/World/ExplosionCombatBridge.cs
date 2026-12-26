using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class ExplosionCombatBridge
{
    private const string PlayerPerkOwner = "Player";
    private const int MaxBlastBodies = 512;

    private static readonly NodePath PlayerShapePath = new("Collision");
    private static readonly StringName MovableGroupSn = new("movable");
    private static readonly StringName ClutterSpecMetaSn = new(ClutterBodies.SpecMeta);
    private static readonly StringName ClutterMassMetaSn = new(ClutterBodies.MassMeta);

    private sealed record BlastContext(ExplosionInfo Explosion, Vector3 At, ActorIdentity? Owner, IReadOnlyList<WeaponTypedDamage>? Typed, bool WeaponUnread, KnockbackSettings Knockback, ExplosionPhysicsSettings PhysicsSettings, WeaponConditionFacts? Weapon, string? WeaponKey);

    public static (int InRadius, int Damaged, System.Numerics.Vector3 Origin) Detonate(string? ownerRefKey, ExplosionInfo explosion, Vector3 at, string? weaponKey = null)
    {
        var owner = ActorRegistry.Find(ownerRefKey ?? "") ?? ActorRegistry.Find(DestructibleHost.CauseOf(ownerRefKey ?? "") ?? "");
        if (owner?.Kind == ActorKind.Player) explosion = PerkedRadius(explosion);
        var here = ToNumerics(at);
        var knockback = ActorCombatPuppet.Knockback();
        var physicsSettings = ReadPhysicsSettings();
        var weaponRead = WeaponRecords.TryTypedDamage(weaponKey, out var typed);
        var blast = new BlastContext(explosion, at, owner, typed, !weaponRead, knockback, physicsSettings, BlastWeapon(weaponKey), weaponKey);
        var exclude = SightExclusions(owner);
        var rows = new List<ExplosionTarget>();
        var deliver = new Dictionary<string, Func<ExplosionHit, bool>>(StringComparer.OrdinalIgnoreCase);
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node) && PlayerHealth.Target is { } vitals)
        {
            var distance = UnitsFrom(here, player.Node);
            var visible = explosion.IgnoresLineOfSight
                || ExplosionDelivery.FalloffAt(explosion, distance) > 0 && Sees(player.Node, player.Node.GetNodeOrNull<CollisionShape3D>(PlayerShapePath), at, exclude, physicsSettings);
            rows.Add(new ExplosionTarget(player.RefKey, distance, Resistance: PlayerBallisticResistance(), IsPlayer: true, Visible: visible, DamageScale: PlayerHealth.VatsDamageTaken));
            deliver[player.RefKey] = hit => StrikePlayer(blast, hit, player, vitals, distance);
        }
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(actor.Node) || ActorCombat.Of(actor.Node) is not { } combat) continue;
            var shape = actor.Node.GetNodeOrNull<StaticBody3D>(NpcPickBody.BodyName)?.GetNodeOrNull<CollisionShape3D>(NpcPickBody.ShapeName);
            var distance = BodyDistance(shape, at) ?? UnitsFrom(here, actor.Node);
            if (ExplosionDelivery.FalloffAt(explosion, distance) <= 0 || NpcSnapshots.Ghost(actor.Node)) continue;
            var visible = explosion.IgnoresLineOfSight || Sees(actor.Node, shape, at, exclude, physicsSettings);
            var npcResist = ActorResistance.ProfileFor(combat.State, combat.Identity.NpcKey, ActorCombat.ResistanceReader ?? (_ => null)).Ballistic;
            rows.Add(new ExplosionTarget(actor.RefKey, distance, Resistance: npcResist, Visible: visible));
            deliver[actor.RefKey] = hit => StrikeNpc(blast, hit, actor, combat, distance);
        }
        WakeClutter(explosion, at, physicsSettings);
        var mitigation = ActorResistance.MitigationSettings ?? PlayerHealth.MitigationSettingsSource?.Invoke();
        var hits = ExplosionDelivery.ResolveHits(explosion, rows, mitigation);
        var hurt = 0;
        foreach (var hit in hits)
            if (deliver.TryGetValue(hit.TargetId, out var apply) && apply(hit))
                hurt++;
        StrikeObjects(blast, ownerRefKey);
        CameraEffects(explosion, here, knockback);
        return (hits.Count, hurt, here);
    }

    // sourceRefKey is the object that exploded, which its own blast neither damages nor is blocked by.
    private static void StrikeObjects(BlastContext blast, string? sourceRefKey)
    {
        var reach = ExplosionDelivery.ReachOf(blast.Explosion) * WorldScale.Fo4ToGodot;
        if (!(reach > 0) || ActorRegistry.Player?.Node is not { } viewer || !GodotObject.IsInstanceValid(viewer) || viewer.GetWorld3D()?.DirectSpaceState is not { } space) return;
        using var sphere = new SphereShape3D { Radius = reach };
        using var query = new PhysicsShapeQueryParameters3D { Shape = sphere, Transform = new Transform3D(Basis.Identity, blast.At), CollisionMask = PhysicsLayers.FlightMask };
        var exclude = SightExclusions(blast.Owner);
        var found = new Dictionary<string, Destructible>(StringComparer.OrdinalIgnoreCase);
        foreach (var body in space.IntersectShape(query, MaxBlastBodies))
        {
            if (!DestructibleHost.TryGet(body["collider"].AsGodotObject(), out var thing)) continue;
            if (string.Equals(thing.RefKey, sourceRefKey, StringComparison.OrdinalIgnoreCase)) exclude.Add(body["rid"].AsRid());
            else found[thing.RefKey] = thing;
        }
        foreach (var thing in found.Values)
        {
            var bounds = DestructibleHost.BoundsOf(thing.Node);
            var distance = blast.At.DistanceTo(blast.At.Clamp(bounds.Position, bounds.End)) * WorldScale.Fo4UnitsPerMeter;
            var falloff = ExplosionDelivery.FalloffAt(blast.Explosion, distance);
            if (falloff <= 0) continue;
            if (!blast.Explosion.IgnoresLineOfSight)
            {
                using var ray = PhysicsRayQueryParameters3D.Create(blast.At, bounds.GetCenter(), PhysicsLayers.FlightMask, exclude);
                ray.HitBackFaces = false;
                using var seen = space.IntersectRay(ray);
                if (seen.Count > 0 && !(seen["collider"].AsGodotObject() is Node first && (first == thing.Node || thing.Node.IsAncestorOf(first)))) continue;
            }
            var damage = ExplosionDelivery.DamageFor(blast.Explosion, falloff, blast.Typed, OwnerPerk(blast, thing.RefKey), weaponUnread: blast.WeaponUnread);
            DestructibleHost.Strike(thing, WeaponRecords.ChannelsOf(damage.Health, damage.Typed), damage.Health, blast.Owner?.RefKey);
        }
    }

    private static double PlayerBallisticResistance()
    {
        if (PlayerHealth.ResistanceProfileSource?.Invoke() is { } profile)
        {
            var buffs = PlayerHealth.Current is { } current ? PlayerHealth.BuffResistances(current) : null;
            return profile.ApplyDeltas(buffs).Ballistic;
        }
        return PlayerHealth.DamageResistance;
    }

    private static bool StrikePlayer(BlastContext blast, ExplosionHit hit, ActorIdentity player, IEffectTarget vitals, double distance)
    {
        if (!GodotObject.IsInstanceValid(player.Node)) return false;
        var (amount, channels) = Mix(ExplosionDelivery.DamageFor(blast.Explosion, hit.Falloff, blast.Typed, OwnerPerk(blast, player.RefKey), PlayerTargetPerk(blast.Owner), blast.WeaponUnread));
        amount = WeaponHitEffectsHost.AgainstPlayer(amount, blast.Owner?.RefKey, blast.WeaponKey);
        var landed = amount > 0 && (vitals is PlayerVitalsTarget playerVitals
            ? playerVitals.Hit(amount, DamageSource.Explosion, channels)
            : vitals.Change(TrackedActorValue.Health, -amount));
        var affected = blast.Explosion.ObjectEffect is { } effect && Cast(effect, vitals, null, ev => WeaponHitEffectsHost.ApplyPlayerSpecialEffect(ev, player.Node as PlayerController));
        if (landed || affected) PlayerHit.NotifyOrigin(blast.At);
        if (!vitals.IsDead) PushPlayer(blast, hit, player.Node, distance);
        return landed || affected;
    }

    private static bool StrikeNpc(BlastContext blast, ExplosionHit hit, ActorIdentity actor, ActorCombat combat, double distance)
    {
        if (!GodotObject.IsInstanceValid(combat) || !GodotObject.IsInstanceValid(actor.Node)) return false;
        var npcKey = combat.Identity.NpcKey;
        var wasAlive = !combat.State.IsDead;
        var (amount, channels) = Mix(ExplosionDelivery.DamageFor(blast.Explosion, hit.Falloff, blast.Typed, OwnerPerk(blast, actor.RefKey), NpcTargetPerk(npcKey, blast.Owner), blast.WeaponUnread));
        var hitRaised = amount > 0 && combat.Damage((float)amount, blast.Owner, blast.WeaponKey, new ActorDamageSpec
        {
            StaggerMagnitude = blast.Explosion.HitStaggerFor(false),
            HitDirection = (actor.Node.GlobalPosition - blast.At).Normalized(),
            Exploded = true,
            ExplosionForce = (float)hit.Force,
            BlastOrigin = blast.At,
            Channels = channels,
        });
        if (wasAlive && combat.State.IsDead && blast.Owner?.Kind == ActorKind.Player && WeaponHitEffectsHost.Perks is { } deathPerks)
            foreach (var spellForm in deathPerks.ExplosionDeathSpells(PlayerPerkOwner, actor.RefKey))
                WeaponHitEffectsHost.ApplySpell(blast.Owner.RefKey, RecordKey.Format(spellForm), combat, allowDeadTarget: true);
        var affected = blast.Explosion.ObjectEffect is { } effect && CastOnNpc(effect, blast.Owner, actor, combat, hitRaised);
        if (!combat.State.IsDead) PushNpc(blast, hit, actor.Node, combat, distance);
        return hitRaised || (affected && combat.State.TakesDamage);
    }

    private static (double Amount, IReadOnlyList<TypedDamageChannel>? Channels) Mix(ExplosionDamage damage)
    {
        if (damage.Typed.Count == 0) return (damage.Health, null);
        var channels = WeaponRecords.ChannelsOf(damage.Health, damage.Typed);
        return channels is null ? (damage.Health, null) : (channels.Sum(channel => channel.Amount), channels);
    }

    private static Func<double, double>? OwnerPerk(BlastContext blast, string targetKey) =>
        blast.Owner?.Kind == ActorKind.Player && WeaponHitEffectsHost.Perks?.WithWeapon(blast.Weapon) is { } perks
            ? value => perks.ApplyOr(PerkEntryPointEvaluator.ModExplosionDamage, PlayerPerkOwner, value, targetKey)
            : null;

    private static ExplosionInfo PerkedRadius(ExplosionInfo explosion)
    {
        if (WeaponHitEffectsHost.Perks is not { } perks) return explosion;
        float Perked(float radius) => (float)perks.ApplyOr(PerkEntryPointEvaluator.ModExplosionRadius, PlayerPerkOwner, radius);
        return explosion with { Radii = new ExplosionRadii(Perked(explosion.InnerRadius), Perked(explosion.OuterRadius)) };
    }

    private static WeaponConditionFacts? BlastWeapon(string? weaponKey)
    {
        if (string.IsNullOrEmpty(weaponKey)) return null;
        if (WeaponHitEffectsHost.Weapons is { Weapon: { } held } weapons && string.Equals(weapons.WeaponKey, weaponKey, StringComparison.OrdinalIgnoreCase))
            return new WeaponConditionFacts(weaponKey, held.Links.Keywords);
        return PlayRecordAccess.TryReadRecords(
            records => new RadicleRecordReader(records).KeywordsOf(weaponKey),
            out var keywords,
            ex => GD.PushWarning($"ExplosionCombatBridge.BlastWeapon record read failed: {ex.Message}"))
            ? new WeaponConditionFacts(weaponKey, keywords)
            : null;
    }

    private static Func<double, double>? PlayerTargetPerk(ActorIdentity? owner) =>
        WeaponHitEffectsHost.Perks is { } perks
            ? value => perks.ApplyOr(PerkEntryPointEvaluator.ModIncomingExplosionDamage, PlayerPerkOwner, value, owner?.RefKey)
            : null;

    private static Func<double, double> NpcTargetPerk(string npcKey, ActorIdentity? owner) => value =>
    {
        var result = value;
        PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            if (reader.NpcPerks(npcKey) is { Count: > 0 } held)
                result = new PerkEntryPointEvaluator(_ => held, reader.PerkEntryPoints, (_, _) => null).ApplyOr(PerkEntryPointEvaluator.ModIncomingExplosionDamage, npcKey, value, owner?.RefKey);
        }, ex => GD.PushWarning($"ExplosionCombatBridge.NpcTargetPerk record read failed: {ex.Message}"));
        return result;
    };

    private static bool CastOnNpc(string effectKey, ActorIdentity? caster, ActorIdentity actor, ActorCombat combat, bool hitRaised)
    {
        var target = ActorStateTarget.CastBy(combat.State, caster?.RefKey, caster?.Kind == ActorKind.Player,
            ActorStateTarget.WhileRegistered(actor.Node, () => GodotObject.IsInstanceValid(combat) && !ActorRegistry.HiddenByDisable(actor.Node), () => ActorRegistry.Find(actor.RefKey)?.Node),
            hitRaised ? null : () => combat.NotifyHit(caster, null));
        var profile = ActorResistance.ProfileFor(combat.State, combat.Identity.NpcKey, ActorCombat.ResistanceReader ?? (_ => null));
        return Cast(effectKey, target, (type, amount) => DamageResistanceCurve.Mitigate(amount, type, profile, ActorResistance.MitigationSettings), ev => WeaponHitEffectsHost.ApplyNpcSpecialEffect(ev, combat));
    }

    private static bool Cast(string effectKey, IEffectTarget target, Func<DamageType, double, double>? mitigate, Action<MagicEffectActionEvent>? onSpecialEffect = null) =>
        PlayRecordAccess.TryReadRecords(
            records => WeaponHitEffects.ApplyOnHit(WeaponHitEffectsHost.Effects, target, new RadicleRecordReader(records), [effectKey], mitigate, onSpecialEffect),
            out var affected,
            ex => GD.PushWarning($"ExplosionCombatBridge.Cast record read failed: {ex.Message}")) && affected;

    private static Godot.Collections.Array<Rid> SightExclusions(ActorIdentity? owner)
    {
        var exclude = new Godot.Collections.Array<Rid>();
        if (ActorRegistry.Player?.Node is CollisionObject3D player && GodotObject.IsInstanceValid(player)) exclude.Add(player.GetRid());
        if (owner?.Node is CollisionObject3D body && GodotObject.IsInstanceValid(body)) exclude.Add(body.GetRid());
        return exclude;
    }

    private static ExplosionPhysicsSettings ReadPhysicsSettings() =>
        PlayRecordAccess.TryReadRecords(
            records => ExplosionPhysicsSettings.Read(new RadicleRecordReader(records)),
            out var settings,
            ex => GD.PushWarning($"ExplosionCombatBridge.ReadPhysicsSettings record read failed: {ex.Message}"))
            ? settings
            : ExplosionPhysicsSettings.Default;

    private static bool Sees(Node3D target, CollisionShape3D? shape, Vector3 from, Godot.Collections.Array<Rid> exclude, ExplosionPhysicsSettings physicsSettings)
    {
        if (shape is null || !HasBounds(shape) || !target.IsInsideTree() || target.GetWorld3D()?.DirectSpaceState is not { } space) return false;
        var to = shape.GlobalPosition;
        var distanceGodot = from.DistanceTo(to);
        if (ExplosionPhysics.WithinLosMargin(distanceGodot, physicsSettings.LosDistanceMarginGodot)) return true;
        var probeStart = ExplosionPhysics.LosProbeStart(ToNumerics(from), ToNumerics(to - from), physicsSettings.LosBufferGodot);
        var start = new Vector3(probeStart.X, probeStart.Y, probeStart.Z);
        using var query = PhysicsRayQueryParameters3D.Create(start, to, PhysicsLayers.FlightMask, exclude);
        query.HitBackFaces = false;
        using var hit = space.IntersectRay(query);
        return hit.Count == 0 || hit["collider"].AsGodotObject() is Node collider && (collider == target || target.IsAncestorOf(collider));
    }

    private static bool HasBounds(CollisionShape3D shape) => shape.Shape switch
    {
        null => false,
        CapsuleShape3D capsule => capsule.Radius > 0 && capsule.Height > 0,
        BoxShape3D box => box.Size.LengthSquared() > 0,
        _ => true,
    };

    private static double? BodyDistance(CollisionShape3D? shape, Vector3 from)
    {
        if (shape is null || !HasBounds(shape) || !shape.IsInsideTree()) return null;
        var transform = shape.GlobalTransform;
        var local = ToNumerics(transform.AffineInverse() * from);
        System.Numerics.Vector3? closest = shape.Shape switch
        {
            CapsuleShape3D capsule => ExplosionGeometry.ClosestOnCapsule(local, (float)capsule.Height, (float)capsule.Radius),
            BoxShape3D box => ExplosionGeometry.ClosestOnBox(local, ToNumerics(box.Size)),
            _ => null,
        };
        return closest is { } point ? from.DistanceTo(transform * new Vector3(point.X, point.Y, point.Z)) * WorldScale.Fo4UnitsPerMeter : null;
    }

    private static BlastImpulse? Impulse(BlastContext blast, Node3D body, double distance)
    {
        var offset = ToNumerics(body.GlobalPosition) - ToNumerics(blast.At);
        return ExplosionDelivery.ImpulseAt(blast.Explosion, offset.X, offset.Y, offset.Z, distance, blast.Knockback);
    }

    private static void PushNpc(BlastContext blast, ExplosionHit hit, Node3D body, ActorCombat combat, double distance)
    {
        var impulse = hit.Force > 0 ? Impulse(blast, body, distance) : null;
        if (impulse is null && !hit.Knockdown) return;
        var direction = impulse is null ? Vector3.Zero : new Vector3((float)impulse.DirectionX, (float)impulse.DirectionY, (float)impulse.DirectionZ);
        combat.Blast((float)(impulse?.Force ?? 0), direction, hit.Knockdown);
    }

    private static void PushPlayer(BlastContext blast, ExplosionHit hit, Node3D node, double distance)
    {
        if (hit.Force > 0 && node is CharacterBody3D body && Impulse(blast, node, distance) is { } impulse)
            body.Velocity += new Vector3((float)impulse.DirectionX, (float)impulse.DirectionY, (float)impulse.DirectionZ) * (float)impulse.Force * WorldScale.Fo4ToGodot;
        if (hit.Knockdown && node is PlayerController player)
            player.ApplyExplosionKnockdown(Math.Max(blast.Explosion.Blast.StaggerMagnitude, 3), blast.Knockback);
    }

    private static void CameraEffects(ExplosionInfo explosion, System.Numerics.Vector3 at, KnockbackSettings knockback)
    {
        if (ActorRegistry.Player?.Node is not Node3D body || !GodotObject.IsInstanceValid(body)) return;
        var effects = ExplosionDelivery.CameraEffectsAt(explosion, UnitsFrom(at, body), knockback);
        if (effects.ShakeStrength > 0) body.GetNodeOrNull<CameraRig>("CameraRig")?.Shake(effects.ShakeStrength, effects.ShakeSeconds);
        if (effects.ImageSpaceModifier is { } modifier && effects.ImageSpaceWeight > 0) PlayImageSpaceHost.Modifiers.Apply(modifier, effects.ImageSpaceWeight);
    }

    private static double UnitsFrom(System.Numerics.Vector3 origin, Node3D at) =>
        System.Numerics.Vector3.Distance(origin, ToNumerics(at.GlobalPosition)) * WorldScale.Fo4UnitsPerMeter;

    private static System.Numerics.Vector3 ToNumerics(Vector3 point) => new((float)point.X, (float)point.Y, (float)point.Z);

    private static void WakeClutter(ExplosionInfo explosion, Vector3 at, ExplosionPhysicsSettings physicsSettings)
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        if (tree.GetNodeCountInGroup(MovableGroupSn) == 0) return;
        var baseForceGodot = ExplosionPhysics.ToGodotImpulse(explosion.Blast.Force);
        foreach (var node in tree.GetNodesInGroup(MovableGroupSn))
        {
            if (node is not Node3D holder || !GodotObject.IsInstanceValid(holder)) continue;
            double dist = Math.Sqrt(holder.GlobalPosition.DistanceSquaredTo(at)) / (double)WorldScale.Fo4ToGodot;
            if (!ExplosionDelivery.InReach(explosion, dist) || !holder.HasMeta(ClutterSpecMetaSn)) continue;
            double falloff = ExplosionDelivery.FalloffAt(explosion, dist);
            if (!(falloff > 0)) continue;
            double mass = ExplosionPhysics.DefaultMinMassThreshold;
            if (holder.HasMeta(ClutterMassMetaSn))
            {
                using var massMeta = holder.GetMeta(ClutterMassMetaSn);
                mass = massMeta.AsDouble();
            }
            var clampedForceGodot = ExplosionPhysics.ClampImpulseGodot(baseForceGodot * falloff, maxImpulseGodot: physicsSettings.MaxImpulseGodot);
            var scaledForceGodot = ExplosionPhysics.ScaleImpulseForMass(clampedForceGodot, mass);
            if (!(scaledForceGodot > 0)) continue;
            var biased = ExplosionPhysics.BiasDirection(ToNumerics(holder.GlobalPosition - at), physicsSettings.ClutterUpBias);
            if (biased.LengthSquared() <= 0f) continue;
            var dir = new Vector3(biased.X, biased.Y, biased.Z);
            // ClutterBodies.WakeForExplosion assigns LinearVelocity directly (force * falloff / mass),
            // so pass falloff = 1.0 for the already-scaled/clamped force and clamp the resulting velocity.
            if (ClutterBodies.WakeForExplosion(holder, 1.0, scaledForceGodot, dir) && ClutterBodies.FindRigid(holder) is { } rigid)
            {
                var clamped = ExplosionPhysics.ClampLinearVelocity(ToNumerics(rigid.LinearVelocity));
                if (clamped.WasClamped)
                    rigid.LinearVelocity = new Vector3(clamped.Velocity.X, clamped.Velocity.Y, clamped.Velocity.Z);
                var maxTumble = ExplosionPhysics.ScaleImpulseForMass(ExplosionPhysics.DefaultMaxAngularImpulse * falloff, mass);
                var tumble = ExplosionPhysics.ComputeAngularTumble(maxTumble);
                rigid.ApplyTorqueImpulse(new Vector3(tumble.X, tumble.Y, tumble.Z));
            }
        }
    }
}
