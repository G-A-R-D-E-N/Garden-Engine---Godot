using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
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
    public required VatsCritMeter CritMeter { get; init; }
    public Action? OnHitLanded { get; init; }
    public MeleeCombatSettings? MeleeSettings { get; init; }
    public bool PlayerSneaking { get; init; }
    public PairedKillMoveHost? KillMove { get; init; }
}

internal static class PlayerCombatActions
{
    internal static Func<Vector3, string?>? ImpactSurfaceLookup { get; set; }

    internal static ProjectileHost? Projectiles { get; set; }

    public static void ResolveHit(PlayerHitContext context)
    {
        if (!IsValid(context)) return;
        ApplyRecoil(context);
        if (context.Attack.Kind is AttackKind.Throw or AttackKind.Mine)
        {
            TryLaunchThrown(context.Attack, context.Rig.Camera.GlobalTransform);
            return;
        }
        if (!TryCast(context, out var target, out var at, out var normal)) return;
        PlayImpact(context, target, at, normal);
        if (target is not null) LandHits(context, target);
        if (context.Attack.Kind == AttackKind.Shot) WeaponHitEffectsHost.Explode(at);
    }

    private static void TryLaunchThrown(WeaponAttack attack, Transform3D cam)
    {
        var launch = new ProjectileLaunch(attack.WeaponKey, ActorRegistry.Player?.RefKey, null, (float)attack.TotalDamage, cam.Origin, -cam.Basis.Z, WeaponRecords.ChannelsOf(attack.Damage + attack.AmmoDamage, attack.Typed));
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
            context.Rig.Kick(recoil.PitchKickRadians(Random.Shared.NextDouble(), context.Rig.IsAiming));
    }

    private static bool TryCast(PlayerHitContext context, out ActorCombat? target, out Vector3 at, out Vector3 normal)
    {
        target = null;
        at = default;
        normal = -context.Rig.Camera.GlobalTransform.Basis.Z;
        var attack = context.Attack;
        var range = CastRange(context);
        if (attack.Kind is AttackKind.Throw or AttackKind.Mine || range <= 0f) return false;
        var from = attack.Kind == AttackKind.Swing ? context.Owner.GlobalPosition + Vector3.Up * context.EyeHeight : context.Rig.Camera.GlobalTransform.Origin;
        using var query = PhysicsRayQueryParameters3D.Create(from, from - context.Rig.Camera.GlobalTransform.Basis.Z * range);
        query.Exclude = new Godot.Collections.Array<Rid> { context.Owner.GetRid() };
        query.CollisionMask = PhysicsLayers.FlightMask | PhysicsLayers.Bit(PhysicsLayers.CombatActor);
        using var hit = context.Owner.GetWorld3D()!.DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return false;
        target = FindCombat(hit["collider"].As<Node>());
        at = hit["position"].AsVector3();
        normal = (Vector3)hit["normal"];
        return true;
    }

    private static float CastRange(PlayerHitContext context)
    {
        var attack = context.Attack;
        return attack.Kind == AttackKind.Swing
            ? PlayerWeaponRecords.SwingRangeMeters(attack.Reach)
            : (float)(attack.MaxRange / WorldScale.Fo4UnitsPerMeter);
    }

    private static void PlayImpact(PlayerHitContext context, ActorCombat? target, Vector3 at, Vector3 normal)
    {
        var surface = target is null ? ImpactSurfaceLookup?.Invoke(at) : null;
        CombatSounds.PlayImpact(context.Owner, at, context.Attack.WeaponKey, null, target?.Identity.NpcKey, surface);
        DynamicDecalHost.Ensure(context.Owner).PlaceImpact(context.Attack.WeaponKey, null, target?.Identity.NpcKey, surface, at, normal);
    }

    private static void LandHits(PlayerHitContext context, ActorCombat target)
    {
        if (!GodotObject.IsInstanceValid(target)) return;
        var classified = Classify(context, target);
        var direction = -context.Rig.Camera.GlobalTransform.Basis.Z;
        var from = context.Rig.Camera.GlobalTransform.Origin;
        var part = classified.Kind == AttackKind.Shot
            ? ActorHitPart.Of(target.Identity, from, from + direction * CastRange(context))
            : null;
        var channels = WeaponRecords.ChannelsOf(classified.Damage + classified.AmmoDamage, classified.Typed);
        var spec = new ActorDamageSpec { StaggerMagnitude = classified.StaggerMagnitude, HitDirection = direction, HitPartType = part, Channels = channels };
        var killMove = classified.Kind == AttackKind.Swing && context.KillMove is { Active: false } && ActorRegistry.Player is { } attackerIdentity
            && context.KillMove.TryStartForStrike(attackerIdentity, target.Identity, context.Owner, classified.TotalDamage, classified.WeaponKey, spec);
        if (!killMove && !ApplyPellets(classified, target, spec)) return;
        RecordCriticalCharge(context.CritMeter, classified);
        context.OnHitLanded?.Invoke();
    }

    private static WeaponAttack Classify(PlayerHitContext context, ActorCombat target) =>
        WeaponHitEffectsHost.Scaled(context.Attack.ForTarget(target.Identity.RefKey, context.PlayerSneaking && TargetUndetected(target), context.MeleeSettings), target);

    private static bool ApplyPellets(WeaponAttack classified, ActorCombat target, ActorDamageSpec spec)
    {
        var landed = false;
        for (var i = 0; i < classified.Pellets; i++)
        {
            if (!GodotObject.IsInstanceValid(target)) break;
            if (!landed && TryPairedHit(classified, target)) return true;
            landed |= target.Damage((float)classified.TotalDamage, ActorRegistry.Player, classified.WeaponKey, spec);
        }
        return landed;
    }

    private static bool TryPairedHit(WeaponAttack attack, ActorCombat target)
    {
        if (attack.Kind != AttackKind.Swing || ActorRegistry.Player is not { } playerIdentity) return false;
        return ActorCombat.TryBeginPairedOnDamage(target.Identity, playerIdentity, attack.WeaponKey, true, attack.TotalDamage, attack.SneakAttack, 1) is not null;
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


    private static int _chargeWarningSession = -1;

    private static void WarnChargeOnce(string message)
    {
        var session = PlayRecordAccess.RecordSessionId;
        if (_chargeWarningSession == session) return;
        _chargeWarningSession = session;
        GD.PushWarning(message);
    }

    private static void RecordCriticalCharge(VatsCritMeter critMeter, WeaponAttack attack)
    {
        PlayRecordAccess.TryReadRecords(
            records =>
            {
                var reader = new RadicleRecordReader(records);
                var settings = CriticalHitService.Read(reader, EngineDefaultSettings.Number);
                if (!settings.IsValid)
                {
                    WarnChargeOnce("[Combat] critical charge not banked: critical settings invalid, keeping current crit meter");
                    return;
                }
                var weapon = CriticalHitService.WeaponOf(reader, attack.WeaponKey);
                var luck = ActorValues.PlayerLuck(records) + (PlayerHealth.Current?.Buff(TrackedActorValue.Luck) ?? 0.0);
                critMeter.RecordHitCharge(CriticalHitService.ChargeForHit(settings, Math.Max(0.0, double.IsFinite(luck) ? luck : 0.0), weapon, attack.TotalDamage));
            },
            ex => WarnChargeOnce($"[Combat] critical charge unread, keeping current crit meter: {ex.Message}"));
    }

    private static ActorCombat? FindCombat(Node? node)
    {
        for (; node != null; node = node.GetParent())
            if (node is Node3D n3 && ActorCombat.Of(n3) is { } combat) return combat;
        return null;
    }
}
