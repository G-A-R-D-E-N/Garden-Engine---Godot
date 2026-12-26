using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class LiveCrimeReactions
{
    [ModuleInitializer]
    internal static void Install()
    {
        CrimeReactions.Witnessed = React;
        CrimeReactions.Overlooked = Overlook;
    }

    private static void Overlook(CrimeEvent crime)
    {
        if (crime.Kind == CrimeKind.Theft) CrimeLines.Comment(crime, CrimeLedger.Current.Forgivers(crime).FirstOrDefault());
    }

    private static void React(CrimeEvent crime)
    {
        var victim = crime.Kind == CrimeKind.Pickpocket && ActorRegistry.Find(crime.Ref)?.Node is { } found && GodotObject.IsInstanceValid(found) ? found : null;
        // Ordering: the victim speaks before the alarm, so no combat line gets in first.
        if (victim is not null) CombatVoice.Say(victim, SpeechSubtypes.Pickpocket, PlayerIdentity.PlayerRefKey);
        LiveCrimeAlarms.Raise(crime, speak: crime.Kind is not (CrimeKind.Theft or CrimeKind.Pickpocket));
        victim?.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.Engage(PlayerIdentity.PlayerRefKey);
        var affinityEvent = crime.Kind switch
        {
            CrimeKind.Theft => CompanionAffinityStore.EventTheft,
            CrimeKind.Attack => CompanionAffinityStore.EventAttack,
            CrimeKind.Murder => CompanionAffinityStore.EventMurder,
            _ => null,
        };
        if (affinityEvent is not null)
            CompanionPackDriver.SendAffinityEvent(GameUI.Current, affinityEvent);
        if (crime.Kind != CrimeKind.Theft) return;
        if (GameText.Of("sStealAttack", "") is { Length: > 0 } alarm)
            GameUI.Current?.Hud?.Toasts.Post(alarm, ToastKind.Info);
        if (CrimeLedger.Current.TakeComment(crime)) WitnessSays(crime, SpeechSubtypes.Theft);
    }

    /* The nearest witness of the crime speaks, one of the wronged faction first. */
    public static void WitnessSays(CrimeEvent crime, string code)
    {
        var witness = CrimeLedger.Current.Seers(crime.Kind, crime.Owner)
            .OrderByDescending(w => string.Equals(w.CrimeFaction, crime.Faction, StringComparison.OrdinalIgnoreCase))
            .ThenBy(w => w.Distance)
            .FirstOrDefault();
        if (witness is not null && ActorRegistry.Find(witness.Ref)?.Node is { } node && GodotObject.IsInstanceValid(node))
            CombatVoice.Say(node, code, PlayerIdentity.PlayerRefKey);
    }
}
