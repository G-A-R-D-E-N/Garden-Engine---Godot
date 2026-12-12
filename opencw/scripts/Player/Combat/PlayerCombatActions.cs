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

internal static class PlayerCombatActions
{
    internal static Func<Vector3, Radicle.Interop.FormKey?>? ImpactSurfaceLookup { get; set; }

    internal static ProjectileHost? Projectiles { get; set; }

    public static void ResolveHit(
        CollisionObject3D owner,
        CameraRig rig,
        float eyeHeight,
        WeaponAttack attack,
        VatsCritMeter critMeter,
        Action? onHitLanded)
    {
        ResolveHit(owner, rig, eyeHeight, attack, critMeter, onHitLanded, null);
    }

    public static void ResolveHit(
        CollisionObject3D owner,
        CameraRig rig,
        float eyeHeight,
        WeaponAttack attack,
        VatsCritMeter critMeter,
        Action? onHitLanded,
        PairedKillMoveHost? killMove)
    {
        if (!GodotObject.IsInstanceValid(owner) || !GodotObject.IsInstanceValid(rig) || !GodotObject.IsInstanceValid(rig.Camera)
            || owner.GetWorld3D() is not { } world)
            return;
        var cam = rig.Camera.GlobalTransform;
        if (attack.Recoil is { } recoil)
            rig.Kick(recoil.PitchKickRadians(Random.Shared.NextDouble(), rig.IsAiming));
        var range = attack.Kind == AttackKind.Swing
            ? PlayerWeaponRecords.SwingRangeMeters(attack.Reach)
            : attack.MaxRange / WorldScale.Fo4UnitsPerMeter;
        if (attack.Kind is AttackKind.Throw or AttackKind.Mine)
        {
            TryLaunchThrown(attack, cam);
            return;
        }
        if (range <= 0f) return;
        var from = attack.Kind == AttackKind.Swing ? owner.GlobalPosition + Vector3.Up * eyeHeight : cam.Origin;
        using var query = PhysicsRayQueryParameters3D.Create(from, from - cam.Basis.Z * range);
        query.Exclude = new Godot.Collections.Array<Rid> { owner.GetRid() };
        query.CollisionMask = PhysicsLayers.FlightMask | PhysicsLayers.Bit(PhysicsLayers.CombatActor);
        using var hit = world.DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return;
        var target = FindCombat(hit["collider"].As<Node>());
        var at = hit["position"].AsVector3();
        var normal = hit.Count > 0 ? (Vector3)hit["normal"] : -cam.Basis.Z;
        var surface = target is null ? ImpactSurfaceLookup?.Invoke(at) : null;
        CombatSounds.PlayImpact(owner, at, attack.WeaponKey, null, target?.Identity.NpcKey, surface);
        DynamicDecalHost.Ensure(owner).PlaceImpact(attack.WeaponKey, null, target?.Identity.NpcKey, surface, at, normal);
        if (target is null) return;
        if (attack.Kind == AttackKind.Swing && killMove is { Active: false } && ActorRegistry.Player is { } attackerIdentity
            && killMove.TryStartForStrike(attackerIdentity, target.Identity, owner, attack.TotalDamage, attack.WeaponKey)) return;
        if (!ApplyHits(owner, target, attack, -cam.Basis.Z)) return;
        RecordCriticalCharge(critMeter, attack);
        onHitLanded?.Invoke();
    }

    private static void TryLaunchThrown(WeaponAttack attack, Transform3D cam)
    {
        var launch = new ProjectileLaunch(attack.WeaponKey, ActorRegistry.Player?.RefKey, null, (float)attack.TotalDamage, cam.Origin, -cam.Basis.Z);
        if (!ProjectileHost.TryLaunchFromWeapon(launch, Projectiles)) return;
        GD.Print($"[Projectile] player threw {attack.WeaponKey}");
    }

    private static bool ApplyHits(CollisionObject3D owner, ActorCombat target, WeaponAttack attack, Vector3 direction)
    {
        var isMeleeSwing = attack.Kind == AttackKind.Swing;
        var sneaking = owner is PlayerController { PlayerSneaking: true };
        var landed = false;
        for (var i = 0; i < attack.Pellets; i++)
        {
            if (!GodotObject.IsInstanceValid(target)) break;
            if (TryPairedHit(target, attack, isMeleeSwing, sneaking)) return true;
            landed |= target.Damage((float)attack.TotalDamage, ActorRegistry.Player, attack.WeaponKey, attack.StaggerMagnitude, hitDirection: direction);
        }
        return landed;
    }

    private static bool TryPairedHit(ActorCombat target, WeaponAttack attack, bool isMeleeSwing, bool sneaking)
    {
        if (!isMeleeSwing || ActorRegistry.Player is not { } playerIdentity) return false;
        return ActorCombat.TryBeginPairedOnDamage(target.Identity, playerIdentity, attack.WeaponKey, true, attack.TotalDamage, sneaking) is not null;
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
                var settings = CriticalHitService.Read(reader);
                if (!settings.IsValid)
                {
                    WarnChargeOnce("[Combat] critical charge not banked: critical settings invalid, keeping current crit meter");
                    return;
                }
                var weapon = CriticalHitService.WeaponOf(reader, attack.WeaponKey);
                critMeter.RecordHitCharge(CriticalHitService.ChargeForHit(settings, ActorValues.PlayerLuck(records), weapon, attack.TotalDamage));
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
