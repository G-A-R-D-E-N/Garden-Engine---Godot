using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal sealed class LivePlayerMovement : IActorMovementHost
{
    public bool TryGet(string actorKey, ActorMovementQuery query, out bool value)
    {
        value = false;
        if (ActorRegistry.Find(actorKey) is not { } actor || !GodotObject.IsInstanceValid(actor.Node)) return false;
        if (actor is { Kind: ActorKind.Player, Node: PlayerController player })
        {
            value = query switch
            {
                ActorMovementQuery.Sneaking => player.PlayerSneaking,
                ActorMovementQuery.Running => player.IsRunning,
                ActorMovementQuery.Sprinting => player.IsSprinting,
                ActorMovementQuery.WeaponDrawn => player.IsWeaponDrawn,
                _ => throw new ArgumentOutOfRangeException(nameof(query)),
            };
            return true;
        }
        value = query switch
        {
            ActorMovementQuery.Sneaking => IsNpcSneaking(actor.Node, actor.RefKey),
            ActorMovementQuery.Running => IsNpcGait(actor.Node, sprinting: false),
            ActorMovementQuery.Sprinting => IsNpcGait(actor.Node, sprinting: true),
            ActorMovementQuery.WeaponDrawn => actor.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName)?.Brain.Engaged == true,
            _ => throw new ArgumentOutOfRangeException(nameof(query)),
        };
        return true;
    }

    private static bool IsNpcGait(Node3D node, bool sprinting)
    {
        var walker = node.GetNodeOrNull<NavWalker>(NavService.WalkerName);
        var loco = node.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        float speed = walker is { Moving: true } ? walker.Speed : loco?.TargetSpeed ?? 0f;
        if (speed <= 0f) return false;
        var speeds = RaceMovementSpeeds.AllSpeedsOf(node);
        float walkSpeed = speeds?.Walk ?? loco?.WalkSpeed ?? NavWalker.DefaultSpeed;
        float runSpeed = speeds?.Run ?? loco?.RunSpeed ?? walkSpeed;
        float? sprintSpeed = speeds?.Sprint;
        return sprinting
            ? RaceMovementSpeedPairs.IsNpcSprinting(speed, runSpeed, sprintSpeed)
            : RaceMovementSpeedPairs.IsNpcRunning(speed, walkSpeed, runSpeed, sprintSpeed);
    }

    private static bool IsNpcSneaking(Node3D node, string refKey)
    {
        var runner = node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName);
        if (runner?.Current is { Sneak: true }) return true;
        if (ActorRegistry.Player?.Node is not PlayerController { PlayerSneaking: true }) return false;
        if (ContainerLedger.Current.Companions.IsCompanion(refKey) && !CompanionPackDriver.IsWaiting(node, refKey)) return true;
        return runner?.Current is { Kind: PackageProcedureKind.Follow or PackageProcedureKind.Escort, Led: { } led }
            && PackageAnchorResolver.AnchorRefKey(refKey, led, node) is { } ledKey
            && LiveFactionOwner.IsPlayer(RuntimeFormKey.Normalize(ledKey) ?? ledKey);
    }
}
