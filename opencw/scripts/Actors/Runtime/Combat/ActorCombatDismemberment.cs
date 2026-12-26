using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Ui.Vats;
using BodyPartType = Radicle.Interop.Native.BodyPartType;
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
    public ActorDamageSpec()
        : this(0, null, false, 0f, null, null, null)
    {
    }

    public Vector3? BlastOrigin { get; init; }
    public Vector3? HitPosition { get; init; }
    public float ForceMultiplier { get; init; } = 1f;
    public IReadOnlyList<TypedDamageChannel>? Channels { get; init; }

    public bool Proxy { get; init; }

    public bool Bash { get; init; }

    public int ProjectileCount { get; init; } = 1;
}

public static class ActorCombatDismemberment
{
    public static bool Damage(ActorCombat combat, float amount, ActorIdentity? source, string? weapon, ActorDamageSpec spec)
    {
        var service = ActorCombatPuppet.RagdollService();
        var partType = spec.HitPartType ?? spec.StruckPart?.PartType;
        if (source?.Kind == ActorKind.Player && !spec.Proxy) amount = (float)SurvivalDamage.Dealt(amount);
        if (!spec.Proxy) amount = (float)WeaponHitEffectsHost.AgainstNpc(amount, combat, source, weapon);
        float scaled = partType is { } scaledPart && spec.Limb?.AlreadyMultiplied != true
            ? service.EffectiveDamage(combat.Identity.NpcKey, scaledPart, amount)
            : amount;
        var boundPerks = source?.Kind == ActorKind.Player && !spec.Proxy
            && WeaponHitEffectsHost.Perks is { } sharedPerks && !OpenCommonwealth.Services.Ui.Character.PlayerPerks.Current.HoldsNone
            ? (weapon is not null ? sharedPerks.WithWeapon(WeaponHitEffectsHost.WeaponFactsFor(weapon)) : sharedPerks)
            : null;
        if (boundPerks is { } limbPerks && partType is not null)
        {
            var ep = spec.Exploded
                ? OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModExplosionLimbDamage
                : OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModifyOutgoingLimbDamage;
            var perkScaled = limbPerks.ApplyOr(ep, "Player", scaled, combat.Identity.RefKey);
            if (double.IsFinite(perkScaled) && perkScaled >= 0) scaled = (float)perkScaled;
        }
        if (spec.Limb is null && partType is { } limbType && RadicleActorBodyPartSource.MapPart((BodyPartType)limbType) is { } limb)
            spec = spec with { Limb = new LimbHit(limb, AlreadyMultiplied: true) };
        var readResistance = ActorCombat.ResistanceReader ?? (_ => null);
        if (spec.Channels is null) spec = spec with { Channels = WeaponRecords.ChannelsOf(weapon) };
        if (!spec.Exploded && !spec.Bash && IsMeleeHit(weapon, spec)
            && combat.GetParent() is Node3D defenderPuppet
            && NpcCombatDriver.TryResolveNpcMeleeBlock(defenderPuppet, scaled, out float blockedDamage))
        {
            scaled = blockedDamage;
        }
        var wasAlive = !combat.State.IsDead;
        var healthBefore = combat.State.Health;
        if (wasAlive) combat.SetPendingImpulse(DeathImpulse(combat, scaled, source, spec.HitDirection, spec.Exploded, spec.ExplosionForce, Ranged(weapon), spec.ForceMultiplier), spec.HitPosition);
        var healthLost = 0f;
        if (!ActorCombat.ApplyMitigatedDamage(
                combat.State, combat.Identity.NpcKey, readResistance, scaled, source, spec,
                (mitigated, part, alreadyMultiplied) =>
                {
                    healthLost = healthBefore is { } before && combat.State.Health is { } after ? Math.Max(0f, before - after) : 0f;
                    combat.NotifyHit(source, weapon, part, mitigated, alreadyMultiplied);
                },
                spec.Bash || source?.Kind != ActorKind.Player ? null : WeaponHitEffectsHost.Weapons?.ArmorPerk(weapon, combat.Identity.RefKey)))
        {
            combat.ClearPendingImpulse();
            return false;
        }
        ApplyMeleeReflectDamage(combat, source, weapon, spec, healthLost);
        var lethal = wasAlive && combat.State.IsDead;
        if (!lethal) combat.ClearPendingImpulse();
        var staggerMagnitude = spec.StaggerMagnitude;
        if (boundPerks is { } staggerPerks)
        {
            var perkStagger = staggerPerks.OutgoingStagger("Player", staggerMagnitude, combat.Identity.RefKey);
            if (double.IsFinite(perkStagger) && perkStagger >= 0) staggerMagnitude = (int)Math.Round(perkStagger);
        }
        ApplyStagger(combat, staggerMagnitude);
        var blastOrigin = EmitCombatNoise(combat, source);
        EvaluateDismemberment(combat, service, amount, spec, weapon, source, lethal, blastOrigin);
        if (boundPerks is { } hitPerks)
        {
            foreach (var hitSpell in hitPerks.CombatHitSpells("Player", combat.Identity.RefKey))
                WeaponHitEffectsHost.ApplySpell(source!.RefKey, OpenCommonwealth.Services.Ui.Records.RecordKey.Format(hitSpell), combat);
        }
        return true;
    }

    // Ordering: call after the part multiplier is applied, so the limb does not apply it again.
    internal static ActorDamageSpec WithStruckLimb(ActorDamageSpec spec) =>
        spec.Limb is null && spec.HitPartType is { } struck
        && OpenCommonwealth.Services.Papyrus.Actors.RadicleActorBodyPartSource.MapPart((Radicle.Interop.Native.BodyPartType)struck) is { } limb
            ? spec with { Limb = new LimbHit(limb, AlreadyMultiplied: true) }
            : spec;

    public static bool Kill(ActorCombat combat, ActorIdentity? source, float lethalAmount, ActorDamageSpec spec)
    {
        if (combat.State.IsDead) return false;
        combat.SetPendingImpulse(DeathImpulse(combat, lethalAmount, source, spec.HitDirection, spec.Exploded, spec.ExplosionForce, forceMultiplier: spec.ForceMultiplier), spec.HitPosition);
        if (combat.State.TryKillRespectingProtection(source?.RefKey, source?.Kind == ActorKind.Player))
        {
            var blastOrigin = combat.GetParent() is Node3D killPuppet && GodotObject.IsInstanceValid(killPuppet) ? killPuppet.GlobalPosition : Vector3.Zero;
            EvaluateDismemberment(combat, ActorCombatPuppet.RagdollService(), lethalAmount, spec, null, source, true, blastOrigin);
            return true;
        }
        combat.ClearPendingImpulse();
        return false;
    }

    public static void SyncDeath(ActorCombat combat, ActorIdentity? source, float lethalAmount)
    {
        if (!combat.State.IsDead) return;
        if (combat.PendingImpulse.Strength <= 0f) combat.SetPendingImpulse(DeathImpulse(combat, lethalAmount, source, null, false, 0f));
    }

    private static bool Ranged(string? weapon) => weapon is not null && WeaponRecords.Of(weapon)?.Kind == WeaponKind.Ranged;

    private static bool IsMeleeHit(string? weapon, ActorDamageSpec spec) =>
        !spec.Exploded && (weapon is null || WeaponRecords.Of(weapon)?.Kind == WeaponKind.Melee);

    private static void ApplyMeleeReflectDamage(ActorCombat combat, ActorIdentity? source, string? weapon, ActorDamageSpec spec, float healthDamage)
    {
        if (spec.Proxy || healthDamage <= 0f || !IsMeleeHit(weapon, spec) || source?.Kind != ActorKind.Player) return;
        var reflectAv = ReadActorReflectDamage(combat);
        var perk = spec.Bash ? null : WeaponHitEffectsHost.Weapons?.ReflectPerk(weapon, combat.Identity.RefKey);
        var reflected = DamageResistanceCurve.ReflectedDamage(healthDamage, isMelee: true, reflectAv, perk);
        if (reflected > 0 && !PlayerHealth.GodMode)
            PlayerHealth.Current?.AddHealth(-reflected);
    }

    private static double ReadActorReflectDamage(ActorCombat combat)
    {
        if (combat.GetParent() is Node3D puppet && GodotObject.IsInstanceValid(puppet)
            && ScriptRuntimeAccess.Of(puppet)?.Session?.Services?.ActorState is { } actors
            && PlayRecordAccess.TryReadRecords(records => ActorValues.KeyFor(records, "ReflectDamage"), out var avif)
            && avif is not null
            && actors.TryGetActorValue(combat.Identity.RefKey, avif, out var entry)
            && double.IsFinite(entry.CurrentValue))
            return entry.CurrentValue;
        return 0.0;
    }

    public static (Vector3, float) DeathImpulse(ActorCombat combat, float amount, ActorIdentity? source, Vector3? direction, bool exploded, float explosionForce, bool ranged = false, float forceMultiplier = 1f)
    {
        var settings = ActorCombat.DeathForceOverride ?? ActorCombatPuppet.DeathForce();
        var force = settings.ForceFor(amount, ranged, ActorRagdoll.MassOf(combat.GetParent()), forceMultiplier);
        if (exploded && explosionForce > 0f) force = Math.Max(force, explosionForce);
        var dir = direction is { } d && d != Vector3.Zero ? d.Normalized() : AwayFrom(combat, source);
        return (dir, (float)(force * WorldScale.Fo4ToGodot));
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

    private static void EvaluateDismemberment(ActorCombat combat, IRagdollDismemberService service, float amount, ActorDamageSpec spec,
        string? weapon, ActorIdentity? source, bool killedByThisHit, Vector3 blastOrigin)
    {
        if (combat.GetParent() is not Node3D puppet || !GodotObject.IsInstanceValid(puppet)) return;
        var lethal = combat.State.IsDead || (combat.State.Health is { } health && health <= 0f);
        SeverParts(combat, puppet, service, amount, spec, weapon, source, killedByThisHit);
        if (!spec.Exploded) return;
        var scaledMagnitude = ScaleExplosionImpulse(spec.ExplosionForce);
        var resolvedOrigin = ResolveBlastOrigin(spec.BlastOrigin, puppet.GlobalPosition, spec.HitDirection, blastOrigin);
        if (scaledMagnitude > 0f) ActorRagdoll.ApplyImpulse(puppet, scaledMagnitude, resolvedOrigin, lethal);
    }

    private static void SeverParts(ActorCombat combat, Node3D puppet, IRagdollDismemberService service, float amount, ActorDamageSpec spec,
        string? weapon, ActorIdentity? source, bool killedByThisHit)
    {
        if (weapon is null && !spec.Exploded) return;
        if (combat.State.EffectiveProtection != ActorProtection.None) return;
        var key = combat.Identity.NpcKey;
        var parts = ActorCombat.BodyPartOverride is { } overridden ? RagdollRecordSettings.Parts(overridden, key) : service.PartsFor(key);
        if (parts is null || parts.Count == 0) return;
        bool hasNonLethal = false;
        if (!killedByThisHit)
        {
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i].NonLethalDismembermentChance > 0 && parts[i].Severable)
                {
                    hasNonLethal = true;
                    break;
                }
            }
            if (!hasNonLethal) return;
        }
        var hit = new DismemberEvent(
            spec.HitPartType ?? spec.StruckPart?.PartType,
            amount,
            spec.Exploded,
            killedByThisHit && BloodyMess(source),
            killedByThisHit,
            weapon is not null,
            ActorCombatPuppet.WeaponOnHit(weapon),
            ActorCombatPuppet.SubsegmentedDamage(key));
        var severed = combat.SeveredPartTypes;
        var results = DismemberRules.Evaluate(
            parts,
            hit,
            ActorCombat.DismemberSettingsOverride ?? ActorCombatPuppet.Dismember(),
            Crippled(combat),
            severed.Contains,
            ActorCombat.DeathRollOverride ?? Random.Shared.NextDouble);
        if (results.Count == 0) return;
        var hitVelocity = spec.HitDirection is { } dir && dir.LengthSquared() > 1e-6f
            ? dir.Normalized() * (spec.Exploded && spec.ExplosionForce > 0f ? Math.Clamp(ScaleExplosionImpulse(spec.ExplosionForce) * 0.25f, 1f, 12f) : 3.0f)
            : Vector3.Zero;
        var options = new SeverOptions(HitVelocity: hitVelocity, Silent: false, RaceGore: ActorCombatPuppet.RaceGore(key));
        foreach (var result in results)
        {
            if (ActorCombat.GoreSink is not { } sink)
            {
                if (ActorRagdoll.Sever(puppet, result, options)) severed.Add(result.PartType);
                continue;
            }
            severed.Add(result.PartType);
            if (result.GeometrySegmentIndex is { } segment) sink(puppet, segment);
        }
    }

    private static Func<BodyPartData, bool> Crippled(ActorCombat combat)
    {
        var owner = combat.Identity.Owner;
        var limbs = ScriptRuntimeAccess.CurrentActorLimbs?.Invoke();
        return part => part.ActorValue is not null && owner is { } actor && limbs is not null
            && RadicleActorBodyPartSource.MapPart((BodyPartType)part.PartType) is { } mapped
            && limbs.Condition(actor, mapped).Crippled;
    }

    private const string BloodyMessValue = "BloodyMess";

    private static bool BloodyMess(ActorIdentity? source)
    {
        if (source is null || !GodotObject.IsInstanceValid(source.Node)) return false;
        if (ScriptRuntimeAccess.Of(source.Node)?.Session?.Services?.ActorState is not { } actors) return false;
        if (!PlayRecordAccess.TryReadRecords(records => ActorValues.KeyFor(records, BloodyMessValue), out var avif,
                ex => GD.PushWarning($"[Dismember] the Bloody Mess actor value did not read: {ex.Message}"))) return false;
        var refKey = source.Kind == ActorKind.Player ? PlayerIdentity.PlayerRefKey : source.RefKey;
        return actors.TryGetActorValue(refKey, avif, out var entry) && entry.CurrentValue > 0;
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
}

internal readonly record struct PlayerStrike(double Amount, DamageSource Source, string? Weapon, Vector3 From, Vector3 To);

internal static class PlayerHit
{
    public static event Action<Vector3>? HitLanded;

    public static void NotifyOrigin(Vector3 origin) => HitLanded?.Invoke(origin);

    public static bool Land(ActorIdentity player, PlayerStrike strike, IReadOnlyList<TypedDamageChannel>? channels = null, string? attacker = null)
    {
        if (PlayerHealth.Target is not PlayerVitalsTarget vitals) return false;
        var (amount, source, weapon, from, to) = strike;
        amount = WeaponHitEffectsHost.AgainstPlayer(amount, attacker, weapon);
        var incoming = PlayerHealth.IncomingDamage(amount, source);
        var blocked = incoming.Blocked;
        var typed = channels ?? WeaponRecords.ChannelsOf(weapon);
        var part = ActorHitPart.Body(player, from, to);
        var piece = PowerArmorPieceHits.Covering(player, part);
        var health = PlayerHealth.Current?.Health ?? 0;
        if (!vitals.Hit(amount, source, typed, piece is null && part is { } open ? PlayerWeaponRecords.MapLimb(open) : null)) return false;
        var healthLost = Math.Max(0, health - (PlayerHealth.Current?.Health ?? health));
        if (PowerArmorPieceHits.Locates(part) && player.Node is PlayerController wearer)
            wearer._powerArmorService?.ExcludeLocatedHit(healthLost);
        piece?.Strike(incoming.Damage, typed);
        HitLanded?.Invoke(from);
        if (source == DamageSource.Melee && healthLost > 0 && attacker is not null)
        {
            var reflectAv = PlayerWeaponRecords.PlayerStatValue("ReflectDamage") ?? PlayerHealth.Current?.Buff("ReflectDamage") ?? 0.0;
            var reflected = DamageResistanceCurve.ReflectedDamage(healthLost, isMelee: true, reflectAv);
            if (reflected > 0 && ActorRegistry.Find(attacker)?.Node is { } attackerNode && ActorCombat.Of(attackerNode) is { } attackerCombat && !attackerCombat.State.IsDead)
                attackerCombat.State.Damage((float)reflected, player.RefKey, null, true);
        }
        if (!blocked && weapon is not null && attacker is not null) WeaponHitEffectsHost.PlayerStruck(attacker, weapon);
        if (!blocked && weapon is not null && player.Node is PlayerController controller && WeaponRecords.Of(weapon)?.StaggerMagnitude is { } magnitude and > 0)
        {
            var scaledStagger = OpenCommonwealth.Services.Ui.Character.PlayerPerks.Current.HoldsNone
                ? magnitude
                : (int)Math.Max(0, Math.Round(PlayerPerkEntry.ApplyForItem(OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModIncomingStagger, magnitude, weapon, attacker)));
            if (scaledStagger > 0)
                controller.ApplyExplosionKnockdown(scaledStagger, ActorCombatPuppet.Knockback());
        }
        return true;
    }
}

internal static class ActorHitPart
{
    public static OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart? Body(ActorIdentity target, Vector3 from, Vector3 to) =>
        Of(target, from, to) is { } type
            ? OpenCommonwealth.Services.Papyrus.Actors.RadicleActorBodyPartSource.MapPart((Radicle.Interop.Native.BodyPartType)type) : null;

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
