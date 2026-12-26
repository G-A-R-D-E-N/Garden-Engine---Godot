using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;

namespace OpenCommonwealth;

internal sealed class PowerArmorPieceHit(PlayerController wearer, PowerArmorSession session, PowerArmorPartId part, PowerArmorPieceFacts facts, DamageResistanceProfile resistances)
{
    // Our stagger scale knocks down from 3 up; this is the strongest reaction that stays on its feet.
    private const int ExtraLargeStagger = 2;

    public void Strike(double damage, IReadOnlyList<TypedDamageChannel>? channels)
    {
        if (PlayerHealth.GodMode || PlayerHealth.Current is not { } vitals) return;
        var worn = (PlayerDamageResistanceService.PlayerProfile() ?? DamageResistanceProfile.Zero).ApplyDeltas(PlayerHealth.BuffResistances(vitals));
        var typed = channels?.Select(channel => channel.Type).Distinct().Where(type => type != DamageType.Ballistic).Sum(type => resistances.ResistanceOf(type)) ?? 0;
        var others = Math.Max(0, worn.Ballistic - resistances.Ballistic);
        if (session.Strike(part, damage, typed + others, facts) is not { } struck) return;
        if (struck.Destroyed)
        {
            MenuSounds.PlayEditorId(wearer, "UIPowerArmorPartStatusDestroyed");
            wearer.ApplyExplosionKnockdown(ExtraLargeStagger, ActorCombatPuppet.Knockback());
            if (Limb(part) is { } limb) PlayerLimbs.Current.Set(limb, 0, true);
        }
        else if (struck.TurnedCritical) MenuSounds.PlayEditorId(wearer, "UIPowerArmorPartStatusRed");
    }

    private static LimbKind? Limb(PowerArmorPartId part) => part switch
    {
        PowerArmorPartId.Head => LimbKind.Head,
        PowerArmorPartId.LeftArm => LimbKind.LeftArm,
        PowerArmorPartId.RightArm => LimbKind.RightArm,
        PowerArmorPartId.LeftLeg => LimbKind.LeftLeg,
        PowerArmorPartId.RightLeg => LimbKind.RightLeg,
        _ => null,
    };
}

internal static class PowerArmorPieceHits
{
    public static PowerArmorPieceHit? Covering(ActorIdentity player, ActorBodyPart? struck)
    {
        if (player.Node is not PlayerController { ArmorSession: { InArmor: true } session } wearer || Part(struck) is not { } part
            || PlayerDamageResistanceService.PieceAt(session, part) is not { } piece) return null;
        return new(wearer, session, part, piece.Facts, piece.Resistances);
    }

    public static bool Locates(ActorBodyPart? struck) => Part(struck) is not null;

    private static PowerArmorPartId? Part(ActorBodyPart? struck) => struck switch
    {
        ActorBodyPart.Head => PowerArmorPartId.Head,
        ActorBodyPart.Torso => PowerArmorPartId.Torso,
        ActorBodyPart.LeftArm => PowerArmorPartId.LeftArm,
        ActorBodyPart.RightArm => PowerArmorPartId.RightArm,
        ActorBodyPart.LeftLeg => PowerArmorPartId.LeftLeg,
        ActorBodyPart.RightLeg => PowerArmorPartId.RightLeg,
        _ => null,
    };
}
