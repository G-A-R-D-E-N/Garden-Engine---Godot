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

    private WeaponVolleys? _volleys;
    private string? _weaponKey;
    private bool _ranged;
    private UpperBodyLayerProfile _upperBodyProfile = UpperBodyLayerProfile.Unread;

    public float Step(Node3D puppet, ActorIdentity actor, PackageWeaponUse use, Vector3? aim)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return float.PositiveInfinity;
        if (aim is { } at) NpcAnimation.TurnTo(puppet, at, out _);
        if (_volleys is null)
        {
            var (tunables, kind, weaponKey, upperBodyProfile) = NpcCombatRuntimePort.Current.ReadCombatSetup(actor.RefKey, actor.NpcKey, PlayerLevelSource.Current);
            _weaponKey = weaponKey;
            _upperBodyProfile = upperBodyProfile;
            _ranged = kind == WeaponKind.Ranged;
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
        return _volleys.AfterShot() ?? float.PositiveInfinity;
    }

    public void Stop(Node3D? puppet)
    {
        if (_volleys is not null && puppet is not null && GodotObject.IsInstanceValid(puppet) && !NpcPuppetMeta.IsCombatControlling(puppet))
            NpcAnimation.StopCombatAction(puppet);
        _volleys = null;
    }
}
