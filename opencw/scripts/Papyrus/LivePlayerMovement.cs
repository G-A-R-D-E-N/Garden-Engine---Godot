using System;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth;

internal sealed class LivePlayerMovement : IActorMovementHost
{
    public bool TryGet(string actorKey, ActorMovementQuery query, out bool value)
    {
        value = false;
        if (ActorRegistry.Find(actorKey) is not { Kind: ActorKind.Player, Node: PlayerController player }) return false;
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
}
