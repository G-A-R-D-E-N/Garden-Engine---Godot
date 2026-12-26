using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal sealed class PackageWeaponAct
{
    private const float AimSeconds = 1f;
    private const float MuzzleHeight = 1.35f;
    private const float TargetHeight = 1.0f;

    private WeaponVolleys? _volleys;
    private string? _weaponKey;
    private bool _ranged;
    private float _attackDamage;
    private float _attackRange;
    private UpperBodyLayerProfile _upperBodyProfile = UpperBodyLayerProfile.Unread;

    public bool Completed { get; private set; }

    public float Step(Node3D puppet, ActorIdentity actor, PackageWeaponUse use, Vector3? aim, ActorIdentity? targetActor = null)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return float.PositiveInfinity;
        if (aim is { } at) NpcAnimation.TurnTo(puppet, at, out _);
        if (_volleys is null)
        {
            Completed = false;
            var (tunables, kind, weaponKey, upperBodyProfile) = NpcCombatRuntimePort.Current.ReadCombatSetup(actor.RefKey, actor.NpcKey, PlayerLevelSource.Current);
            _weaponKey = weaponKey;
            _upperBodyProfile = upperBodyProfile;
            _ranged = kind == WeaponKind.Ranged;
            _attackDamage = tunables.AttackDamage;
            _attackRange = tunables.AttackRange;
            var timings = NpcCombatRuntimePort.Current.ReadWeaponTimings(_weaponKey);
            float shotSeconds = timings is { IsRanged: true, FireSeconds: > 0 } t ? (float)t.FireSeconds : tunables.AttackCooldown;
            _volleys = new WeaponVolleys(use, shotSeconds, Random.Shared);
            NpcAnimation.PlayCombatAction(puppet, NpcCombatAction.Draw, _upperBodyProfile);
            CombatSounds.PlayWeapon(puppet, _weaponKey, CombatSoundRules.EquipCues(swapped: false));
            return AimSeconds;
        }
        if (use.AimOnly || aim is null) return AimSeconds;
        if (!NpcAnimation.PlayCombatAction(puppet, NpcCombatAnimationMap.ActionForAttack(_ranged), _upperBodyProfile))
            NpcAnimation.PlayCombatAction(puppet, NpcCombatAction.Attack, _upperBodyProfile);
        CombatSounds.PlayWeapon(puppet, _weaponKey, CombatSoundRules.FireCues(player: false));
        FireOrStrike(puppet, actor, aim.Value, targetActor);
        if (_volleys.AfterShot() is { } delay)
            return delay;
        Completed = true;
        return float.PositiveInfinity;
    }

    private void FireOrStrike(Node3D puppet, ActorIdentity actor, Vector3 aimAt, ActorIdentity? targetActor)
    {
        if (_weaponKey is not { } wkey) return;
        var from = puppet.GlobalPosition + Vector3.Up * MuzzleHeight;
        var to = aimAt + Vector3.Up * TargetHeight;
        var delta = to - from;
        float dist = (float)delta.Length();
        if (dist <= 0.01f) return;

        if (_ranged)
        {
            var dir = delta / dist;
            if (PlayerCombatActions.Projectiles is { } host)
            {
                var launch = new ProjectileLaunch(wkey, actor.RefKey, targetActor?.RefKey ?? string.Empty, _attackDamage, from, dir, WeaponRecords.ChannelsOf(wkey));
                if (ProjectileHost.TryLaunchFromWeapon(launch, host)) return;
            }
            // Fallback hitscan when no projectile host is active: check LOS via physics ray and apply damage.
            var world = puppet.GetWorld3D();
            if (world is not null && world.DirectSpaceState is { } space)
            {
                using var query = PhysicsRayQueryParameters3D.Create(from, to);
                query.CollideWithAreas = false;
                if (puppet is CollisionObject3D selfCol)
                    query.Exclude = new Godot.Collections.Array<Rid> { selfCol.GetRid() };
                var hit = space.IntersectRay(query);
                if (hit.Count > 0 && hit.TryGetValue("collider", out var colVar) && colVar.AsGodotObject() is Node colNode)
                {
                    if (targetActor is not null && GodotObject.IsInstanceValid(targetActor.Node) && !ReferenceEquals(colNode, targetActor.Node) && !targetActor.Node.IsAncestorOf(colNode))
                        return;
                }
            }
            ApplyDamage(actor, targetActor, _attackDamage, wkey);
            return;
        }

        if (dist <= Math.Max(2.0f, _attackRange))
            ApplyDamage(actor, targetActor, _attackDamage, wkey);
    }

    private static void ApplyDamage(ActorIdentity actor, ActorIdentity? target, float damage, string weaponKey)
    {
        if (damage <= 0f || target is null || !GodotObject.IsInstanceValid(target.Node)) return;
        if (target.Kind == ActorKind.Player)
        {
            if (PlayerHealth.Target is PlayerVitalsTarget vt)
                vt.Change(TrackedActorValue.Health, -damage, DamageSource.Ranged);
            return;
        }
        ActorCombat.Of(target.Node)?.Damage(damage, actor, weaponKey, default);
    }

    public void Stop(Node3D? puppet)
    {
        if (_volleys is not null && puppet is not null && GodotObject.IsInstanceValid(puppet) && !NpcPuppetMeta.IsCombatControlling(puppet))
            NpcAnimation.StopCombatAction(puppet);
        _volleys = null;
        Completed = false;
    }
}
