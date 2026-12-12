using System;
using System.Collections.Generic;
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
    LimbHit? Limb = null);

internal static class ActorCombatDismemberment
{
    public static bool Damage(ActorCombat combat, float amount, ActorIdentity? source, string? weapon, ActorDamageSpec spec)
    {
        var service = ActorCombatPuppet.RagdollService();
        var partType = spec.HitPartType ?? spec.StruckPart?.PartType;
        float scaled = partType is { } scaledPart && spec.Limb?.AlreadyMultiplied != true
            ? service.EffectiveDamage(combat.Identity.NpcKey, scaledPart, amount)
            : amount;
        var readResistance = ActorCombat.ResistanceReader ?? (_ => null);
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
        if (impulse.Magnitude > 0) ActorRagdoll.ApplyImpulse(puppet, (float)impulse.Magnitude, blastOrigin, lethal);
    }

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
