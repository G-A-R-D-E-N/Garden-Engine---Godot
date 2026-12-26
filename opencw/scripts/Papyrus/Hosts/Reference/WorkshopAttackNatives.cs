using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Character;
using static OpenCommonwealth.WorkshopNativeArgs;

namespace OpenCommonwealth;

internal sealed class WorkshopAttackNatives(WorkshopNativeContext ctx)
{
    public void Bind()
    {
        ctx.Reg("Actor", "RemoveFromAllFactions", (r, _) => Done(() => LeaveAllFactions(ctx.Self(r))));
        ctx.Reg("Game", "GetAggressionAV", (_, _) => ActorValue("Aggression"), NativeTargetKind.Static);
    }

    private static void LeaveAllFactions(string actor)
    {
        const string Key = "Actor.RemoveFromAllFactions";
        if (string.Equals(actor, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase))
            throw Refused(Key, "the player cannot leave every faction", RefusalReason.InvalidArgument);
        if (RadicleActorFactions.BaseOf(actor) is not { } memberships)
            throw Refused(Key, $"the base factions of {actor} are unreadable");
        ActorFactions.Current.LeaveAll(actor, memberships);
    }

    private PapyrusValue ActorValue(string editorId) =>
        ctx.Services.ActorState.ActorValueFormKey(editorId) is { } key
            ? Form(key, "ActorValue")
            : throw Refused("Game.GetAggressionAV", $"no AVIF record named {editorId} is loaded");
}
