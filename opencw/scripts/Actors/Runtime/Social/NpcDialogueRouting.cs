using System.Runtime.CompilerServices;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class NpcDialogueRouting
{
    internal static void RouteTrade(DialogueOutcome outcome, string refKey, string baseKey, IVendorChests vendorChests, string? capsItemId)
    {
        var decision = NpcDialoguePort.Current.DecideTrade(outcome, vendorChests, refKey, baseKey);
        if (decision.MissingVendorChest)
            GD.Print($"[Dialogue] {refKey}: trade requested but no vendor chest is known; barter not opened.");
        else if (decision.ShouldOpenBarter)
        {
            if (!NpcDialoguePort.Current.OpenBarter(refKey, baseKey, decision.ChestKey!, capsItemId))
                GD.PushWarning($"[Dialogue] {refKey}: vendor chest {decision.ChestKey} found but the barter menu could not open (caps item id unset or UI unavailable).");
        }
    }

    internal static void RouteCommand(DialogueOutcome outcome, Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference)) return;
        CompanionAffinityLive.Ensure();
        if (outcome == DialogueOutcome.Finished)
        {
            var notice = CompanionAffinityLive.ApplyEvent(reference, 1f, reference.Name.ToString()) is { } change
                ? CompanionAffinityText.Notice(change, reference.Name.ToString()) : null;
            if (notice is { } text) SettlerWorkshopPort.Current.PostInfoToast(text);
        }
        if (outcome == DialogueOutcome.Command) SettlerCommands.Start(reference);
    }

    internal static void TryAbort(DialogueSession open, string what)
    {
        try { open.Abort(); }
        catch (Exception abort) when (abort is not OutOfMemoryException)
        {
            GD.PrintErr($"[Dialogue] aborting {what} threw ({abort.GetType().Name}: {abort.Message}).");
        }
    }
}
