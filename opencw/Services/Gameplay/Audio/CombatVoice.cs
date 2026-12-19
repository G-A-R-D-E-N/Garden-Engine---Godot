using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services.Dialogue;
using ActorBodyPart = OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart;

namespace OpenCommonwealth.Services.Audio;

internal static class CombatVoice
{
    [ModuleInitializer]
    internal static void Install()
    {
        ActorCombat.Hit += OnHit;
        ActorCombat.Dying += OnDying;
    }

    private static void OnHit(ActorCombat combat, ActorIdentity? source, string? weapon, ActorBodyPart? part, float? mitigated, bool multiplied)
    {
        if (!combat.State.IsDead && combat.GetParent() is Node3D puppet)
            NpcDialogue.TryBark(puppet, BarkKind.Pain, NpcDialogue.BarkClockSeconds);
    }

    private static void OnDying(Node puppet, ActorIdentity identity)
    {
        if (puppet is Node3D actor)
            NpcDialogue.TryBark(actor, BarkKind.Death, NpcDialogue.BarkClockSeconds);
    }

    private static bool SameDeath(Node3D reference, int? deaths) =>
        GodotObject.IsInstanceValid(reference) && (ActorCombat.Of(reference)?.State is not { } state || (state.IsDead && state.Deaths == deaths));

    public static bool Say(Node3D reference, BarkKind kind) =>
        GodotObject.IsInstanceValid(reference) && Say(reference, kind, waits: 3, ActorCombat.Of(reference)?.State.Deaths);

    // Invariant: waits bounds how many failed index builds one line outlives; deaths marks which death it was asked for.
    private static bool Say(Node3D reference, BarkKind kind, int waits, int? deaths)
    {
        if (!GodotObject.IsInstanceValid(reference) || !ActorEnableState.IsEnabled(reference)) return false;
        var (capture, npc, sources, pending) = NpcDialogue.CaptureShout(reference);
        if (pending is not null && kind is BarkKind.Death or BarkKind.Combat && waits > 0)
        {
            var session = GameLoader.SessionId;
            pending.ContinueWith(_ => Callable.From(() => { if (session == GameLoader.SessionId) Say(reference, kind, waits - 1, deaths); }).CallDeferred());
            return true;
        }
        if (capture is null) return false;
        Task.Run(() =>
        {
            try
            {
                if (NpcDialogueBuild.Finish(capture, npc, sources, NpcDialogue.VendorChests, barkOnly: true, barkKind: kind) is not { } conversation) return;
                var clip = NpcVoice.PreloadVoice(conversation.First);
                Callable.From(() =>
                {
                    if (!LoadSession.IsCurrent(sources) || !GodotObject.IsInstanceValid(reference) || !reference.IsInsideTree() || !ActorEnableState.IsEnabled(reference)
                        || (kind == BarkKind.Death
                            ? !SameDeath(reference, deaths)
                            : NpcDialogue.ActiveRefKey is not null || ActorCombat.Of(reference)?.State.IsDead == true)) return;
                    var voice = NpcVoice.For(reference);
                    if (kind != BarkKind.Death && voice.Reserved) return;
                    voice.Reset();
                    NpcDialogue.PlayBarkGreeting(npc, conversation, voice, voice.AttachPrepared(conversation.First, clip), kind == BarkKind.Death ? () => SameDeath(reference, deaths) : null);
                }).CallDeferred();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                GD.PrintErr($"[Audio] {npc}: {kind} line failed ({e.GetType().Name}: {e.Message}).");
            }
        });
        return true;
    }
}
