using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Ui.Vats;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public readonly record struct ActorDamageSpec(
    int StaggerMagnitude = 0,
    Vector3? HitDirection = null,
    bool Exploded = false,
    float ExplosionForce = 0f,
    VatsBodyPart? StruckPart = null,
    byte? HitPartType = null,
    LimbHit? Limb = null)
{
    public Vector3? BlastOrigin { get; init; }
    public IReadOnlyList<TypedDamageChannel>? Channels { get; init; }

    public bool Proxy { get; init; }
}

public static class ActorCombatDismemberment
{
    public static bool Damage(ActorCombat combat, float amount, ActorIdentity? source, string? weapon, ActorDamageSpec spec)
    {
        var service = ActorCombatPuppet.RagdollService();
        var partType = spec.HitPartType ?? spec.StruckPart?.PartType;
        if (source?.Kind == ActorKind.Player && !spec.Proxy) amount = (float)SurvivalDamage.Dealt(amount);
        float scaled = partType is { } scaledPart && spec.Limb?.AlreadyMultiplied != true
            ? service.EffectiveDamage(combat.Identity.NpcKey, scaledPart, amount)
            : amount;
        var readResistance = ActorCombat.ResistanceReader ?? (_ => null);
        if (spec.Channels is null) spec = spec with { Channels = WeaponRecords.ChannelsOf(weapon) };
        var wasAlive = !combat.State.IsDead;
        if (wasAlive) combat.SetPendingImpulse(DeathImpulse(combat, scaled, source, spec.HitDirection, spec.Exploded, spec.ExplosionForce));
        if (!ActorCombat.ApplyMitigatedDamage(
                combat.State, combat.Identity.NpcKey, readResistance, scaled, source, spec,
                (mitigated, part, alreadyMultiplied) => combat.NotifyHit(source, weapon, part, mitigated, alreadyMultiplied)))
        {
            combat.ClearPendingImpulse();
            return false;
        }
        var lethal = wasAlive && combat.State.IsDead;
        if (lethal && partType is null) ApplyDeathGore(combat, scaled, source, spec.Exploded, spec.ExplosionForce, spec.StruckPart);
        else if (!lethal) combat.ClearPendingImpulse();
        ApplyStagger(combat, spec.StaggerMagnitude);
        var blastOrigin = EmitCombatNoise(combat, source);
        EvaluateDismemberment(combat, service, amount, spec, blastOrigin);
        return true;
    }

    public static bool Kill(ActorCombat combat, ActorIdentity? source, float lethalAmount, ActorDamageSpec spec)
    {
        if (combat.State.IsDead) return false;
        combat.SetPendingImpulse(DeathImpulse(combat, lethalAmount, source, spec.HitDirection, spec.Exploded, spec.ExplosionForce));
        if (combat.State.Kill(source?.RefKey))
        {
            var partType = spec.HitPartType ?? spec.StruckPart?.PartType;
            if (partType is null) ApplyDeathGore(combat, lethalAmount, source, spec.Exploded, spec.ExplosionForce, null);
            var blastOrigin = combat.GetParent() is Node3D killPuppet && GodotObject.IsInstanceValid(killPuppet) ? killPuppet.GlobalPosition : Vector3.Zero;
            EvaluateDismemberment(combat, ActorCombatPuppet.RagdollService(), lethalAmount, spec, blastOrigin);
            return true;
        }
        combat.ClearPendingImpulse();
        return false;
    }

    public static void SyncDeath(ActorCombat combat, ActorIdentity? source, float lethalAmount)
    {
        if (!combat.State.IsDead) return;
        if (combat.PendingImpulse.Strength <= 0f) combat.SetPendingImpulse(DeathImpulse(combat, lethalAmount, source, null, false, 0f));
        ApplyDeathGore(combat, lethalAmount, source, false, 0f, null);
    }

    public static (Vector3, float) DeathImpulse(ActorCombat combat, float amount, ActorIdentity? source, Vector3? direction, bool exploded, float explosionForce)
    {
        var settings = ActorCombat.DeathForceOverride ?? ActorCombatPuppet.DeathForce().Settings;
        var force = exploded && explosionForce > 0f ? Math.Max(settings.ForceFor(amount), explosionForce) : settings.ForceFor(amount);
        var dir = direction is { } d && d != Vector3.Zero ? d.Normalized() : AwayFrom(combat, source);
        return (dir, (float)(force * WorldScale.Fo4ToGodot));
    }

    public static void ApplyDeathGore(ActorCombat combat, float amount, ActorIdentity? source, bool exploded, float explosionForce, VatsBodyPart? struckPart)
    {
        if (combat.GetParent() is not Node3D puppet || !GodotObject.IsInstanceValid(puppet)) return;
        var chance = ActorCombat.DismemberChanceOverride ?? ActorCombatPuppet.DeathForce().DismemberChance;
        var roll = ActorCombat.DeathRollOverride?.Invoke() ?? Random.Shared.NextDouble();
        foreach (var part in DeathParts(combat, struckPart))
        {
            if (!DeathDismemberment.Severs(true, part.Severable, part.Explodable, exploded, chance, roll, part.ExplodableAbsoluteChance)) continue;
            if (part.GeometrySegmentIndex is { } segment)
            {
                if (ActorCombat.GoreSink is { } sink) sink(puppet, segment);
                else NifSkinSegments.Sever(puppet, segment);
            }
        }
    }

    private static void ApplyStagger(ActorCombat combat, int staggerMagnitude)
    {
        if (combat.State.IsDead || staggerMagnitude == 0) return;
        combat.State.UseKnockbackSettings(ActorCombatPuppet.Knockback());
        combat.State.ApplyMagnitude(staggerMagnitude);
    }

    private static Vector3 EmitCombatNoise(ActorCombat combat, ActorIdentity? source)
    {
        Node3D? origin = source is { } attacker && GodotObject.IsInstanceValid(attacker.Node) && attacker.Node.IsInsideTree()
            ? attacker.Node
            : combat.GetParent() as Node3D;
        if (origin is { } at && GodotObject.IsInstanceValid(at) && at.IsInsideTree())
        {
            PerceptionBus.EmitNoise(new NoiseEvent(at.GlobalPosition, PerceptionBus.CombatLoudness, NoiseKind.Combat, source?.RefKey ?? combat.Identity.RefKey));
            return at.GlobalPosition;
        }
        return combat.GetParent() is Node3D fallback && GodotObject.IsInstanceValid(fallback) ? fallback.GlobalPosition : Vector3.Zero;
    }

    private static void EvaluateDismemberment(ActorCombat combat, IRagdollDismemberService service, float amount, ActorDamageSpec spec, Vector3 blastOrigin)
    {
        if (combat.GetParent() is not Node3D puppet || !GodotObject.IsInstanceValid(puppet)) return;
        var lethal = combat.State.IsDead || (combat.State.Health is { } health && health <= 0f);
        var partType = spec.HitPartType ?? spec.StruckPart?.PartType;
        var roll = ActorCombat.DeathRollOverride?.Invoke() ?? Random.Shared.NextDouble();
        var hit = partType is { } resolvedPart
            ? service.EvaluateHit(combat.Identity.NpcKey, resolvedPart, amount, lethal, spec.Exploded, roll)
            : DismemberHit.None;
        if (hit.IsDismember) ActorRagdoll.Sever(puppet, hit);
        if (!spec.Exploded) return;
        var impulse = service.Impulse(lethal, spec.Exploded, spec.ExplosionForce);
        var scaledMagnitude = ScaleExplosionImpulse(impulse.Magnitude);
        var resolvedOrigin = ResolveBlastOrigin(spec.BlastOrigin, puppet.GlobalPosition, spec.HitDirection, blastOrigin);
        if (scaledMagnitude > 0f) ActorRagdoll.ApplyImpulse(puppet, scaledMagnitude, resolvedOrigin, lethal);
    }

    public static Vector3 ResolveBlastOrigin(Vector3? explicitBlastOrigin, Vector3 puppetPosition, Vector3? hitDirection, Vector3 fallbackOrigin)
    {
        if (explicitBlastOrigin is { } explicitOrigin) return explicitOrigin;
        if (hitDirection is { } dir && dir.LengthSquared() > 1e-6f) return puppetPosition - dir.Normalized();
        return fallbackOrigin;
    }

    public static float ScaleExplosionImpulse(double rawFo4Force) =>
        double.IsFinite(rawFo4Force) && rawFo4Force > 0.0 ? (float)(rawFo4Force * WorldScale.Fo4ToGodot) : 0f;

    private static Vector3 AwayFrom(ActorCombat combat, ActorIdentity? source)
    {
        if (source is null || !GodotObject.IsInstanceValid(source.Node) || combat.GetParent() is not Node3D victim) return Vector3.Zero;
        var away = victim.GlobalPosition - source.Node.GlobalPosition;
        away.Y = 0;
        return away.LengthSquared() > 0f ? away.Normalized() : Vector3.Zero;
    }

    private static IReadOnlyList<VatsBodyPart> DeathParts(ActorCombat combat, VatsBodyPart? struckPart)
    {
        if (struckPart is not null) return [struckPart];
        var source = ActorCombat.BodyPartOverride ?? PlayRecordAccess.CreateBodyPartSource();
        try { return VatsBodyParts.AllParts(source, combat.Identity.NpcKey); }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or InvalidOperationException) { return []; }
    }
}

internal static class PlayerHit
{
    public static bool Land(ActorIdentity player, double amount, DamageSource source, string? weapon, Vector3 from, Vector3 to, IReadOnlyList<TypedDamageChannel>? channels = null)
    {
        if (PlayerHealth.Target is not PlayerVitalsTarget vitals) return false;
        var blocked = PlayerHealth.IncomingDamage(amount, source).Blocked;
        if (!vitals.Hit(amount, source, channels ?? WeaponRecords.ChannelsOf(weapon), ActorHitPart.Limb(player, from, to))) return false;
        if (!blocked && weapon is not null && player.Node is PlayerController controller && WeaponRecords.Of(weapon)?.StaggerMagnitude is { } magnitude and > 0)
            controller.ApplyExplosionKnockdown(magnitude, ActorCombatPuppet.Knockback());
        return true;
    }
}

internal static class ActorHitPart
{
    public static OpenCommonwealth.Services.Ui.PipBoy.LimbKind? Limb(ActorIdentity target, Vector3 from, Vector3 to) =>
        Of(target, from, to) is { } type && OpenCommonwealth.Services.Papyrus.Actors.RadicleActorBodyPartSource.MapPart((Radicle.Interop.Native.BodyPartType)type) is { } part
            ? PlayerWeaponRecords.MapLimb(part) : null;

    public static byte? Of(ActorIdentity target, Vector3 from, Vector3 to)
    {
        var player = target.Kind == ActorKind.Player;
        var npcKey = ActorCombat.Of(target.Node)?.Identity.NpcKey ?? (player ? target.NpcKey : null);
        if (string.IsNullOrEmpty(npcKey)) return null;
        var parts = ActorCombatPuppet.RagdollService().PartsFor(npcKey);
        if (parts is null || parts.Count == 0) return null;
        var model = player ? target.Node.GetNodeOrNull<Node3D>("Body") ?? target.Node : target.Node;
        var hitPartType = ClosestPartType(model, parts, from, to);
        return hitPartType is { } type ? RagdollRules.HitPart(parts, type)?.PartType : null;
    }

    private static readonly ConditionalWeakTable<Node3D, WeakReference<Skeleton3D>> SkeletonCache = new();

    public static Vector3? BonePosition(Node3D actor, string bone)
    {
        if (!actor.IsInsideTree() || FindSkeletonCached(actor) is not { } skeleton || !skeleton.IsInsideTree()) return null;
        var index = skeleton.FindBone(bone);
        return index < 0 ? null : skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(index).Origin;
    }

    private static Skeleton3D? FindSkeletonCached(Node3D root)
    {
        if (SkeletonCache.TryGetValue(root, out var weak) && weak.TryGetTarget(out var cached) && GodotObject.IsInstanceValid(cached))
            return cached;
        var found = FindFirstSkeleton(root);
        if (found is not null) SkeletonCache.AddOrUpdate(root, new WeakReference<Skeleton3D>(found));
        return found;
    }

    private static Skeleton3D? FindFirstSkeleton(Node node)
    {
        if (node is Skeleton3D skel && GodotObject.IsInstanceValid(skel)) return skel;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var found = FindFirstSkeleton(node.GetChild(i));
            if (found is not null) return found;
        }
        return null;
    }

    private static byte? ClosestPartType(Node3D targetNode, IReadOnlyList<BodyPartData> parts, Vector3 from, Vector3 to)
    {
        if (!GodotObject.IsInstanceValid(targetNode) || !targetNode.IsInsideTree()) return null;
        var skeleton = FindSkeletonCached(targetNode);
        if (skeleton is null) return null;
        byte? bestType = null;
        double best = double.MaxValue;
        int boneCount = skeleton.GetBoneCount();
        for (int b = 0; b < boneCount; b++)
        {
            var part = RagdollRules.PartForNode(parts, skeleton.GetBoneName(b));
            if (part is null) continue;
            var world = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(b).Origin;
            double t = SegmentParameter(from, to, world);
            double d = world.DistanceSquaredTo(from + (to - from) * (float)t);
            if (d < best) { best = d; bestType = part.PartType; }
        }
        return bestType;
    }

    private static double SegmentParameter(Vector3 from, Vector3 to, Vector3 point)
    {
        var segment = to - from;
        double lengthSquared = segment.LengthSquared();
        if (lengthSquared < 1e-8) return 0;
        double t = (point - from).Dot(segment) / lengthSquared;
        return Math.Clamp(t, 0, 1);
    }
}
