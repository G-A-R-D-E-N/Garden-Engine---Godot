using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class PapyrusDialogueHost
{
    internal static void Attach(GameSession session, PlayerTeammates teammates, Func<string, bool> isPlayerReference)
    {
        var host = new LiveDialogueHost(session, teammates, isPlayerReference);
        session.DialogueHost = host;
        EngineLiveState.Store.Dialogue = host;
    }

    internal static void Detach(GameSession? session)
    {
        if (session?.DialogueHost is { } host && ReferenceEquals(EngineLiveState.Store.Dialogue, host))
            EngineLiveState.Store.Dialogue = null;
    }

    private sealed class LiveDialogueHost(GameSession session, PlayerTeammates teammates, Func<string, bool> isPlayerReference) : IDialogueNativeHost, IDialogueConditionState
    {
        public void ShowBarter(string actor)
        {
            var node = LoadedActor(actor, "Actor.ShowBarterMenu");
            var baseKey = NpcSnapshots.BaseKeyOf(node);
            var chest = NpcDialogue.VendorChests.ChestKey(actor, baseKey)
                ?? throw new InvalidOperationException($"Actor.ShowBarterMenu: {actor} has no vendor chest the engine knows");
            if (!BarterLauncher.Open(actor, baseKey, chest, NpcDialogue.CapsItemId))
                throw new InvalidOperationException($"Actor.ShowBarterMenu: the barter menu for {actor} could not open (caps item id unset or UI unavailable)");
        }

        public void OpenInventory(string actor, bool force)
        {
            var node = LoadedActor(actor, "Actor.OpenInventory");
            if (!force && !ContainerLedger.Current.Companions.IsTeammate(actor, teammates.IsTeammate(actor)))
                throw new InvalidOperationException($"Actor.OpenInventory: {actor} is not a teammate and the call is not forced");
            if (CompanionMenuHost.Trade is not { } open || !open(node))
                throw new InvalidOperationException($"Actor.OpenInventory: the inventory menu for {actor} could not open");
        }

        public bool IsTalking(string actor)
        {
            if (session.Services?.ActorState.IsActorTalking(actor) == true) return true;
            if (NpcDialogue.Active is not { State: DialogueState.Speaking, Node: var node }) return false;
            var playerSpeaking = node.Voice?.PlayerLine == true || node.IsPlayerSpeaker;
            return playerSpeaking ? isPlayerReference(actor) : IsInDialogueWithPlayer(actor);
        }

        public bool IsInDialogueWithPlayer(string actor) =>
            NpcDialogue.ActiveRefKey is { } active && string.Equals(active, actor, StringComparison.OrdinalIgnoreCase);

        public bool IsPlayerInConversation(string actor) =>
            IsInDialogueWithPlayer(actor) || (isPlayerReference(actor) && NpcDialogue.ActiveRefKey is not null);

        public string? DialogueTargetOf(string actor)
        {
            var active = NpcDialogue.ActiveRefKey;
            if (active is null) return null;
            if (isPlayerReference(actor)) return active;
            return string.Equals(active, actor, StringComparison.OrdinalIgnoreCase) ? PlayerIdentity.PlayerRefKey : null;
        }

        public bool IsActorReference(string refKey) =>
            isPlayerReference(refKey) || (ActorRegistry.Find(refKey) is { } actor && GodotObject.IsInstanceValid(actor.Node));

        public double? Distance(string fromKey, string toKey) =>
            NodeOf(fromKey) is { } from && NodeOf(toKey) is { } to
                ? from.GlobalPosition.DistanceTo(to.GlobalPosition) * WorldScale.Fo4UnitsPerMeter
                : null;

        public bool IsPlayerListening(double radius)
        {
            if (NpcDialogue.ActiveRefKey is not { } active) return false;
            if (radius <= 0.0 || !double.IsFinite(radius)) return true;
            return Distance(PlayerIdentity.PlayerRefKey, active) is { } distance && distance <= radius;
        }

        private Node3D? NodeOf(string refKey)
        {
            if (isPlayerReference(refKey))
                return ActorRegistry.Player?.Node is { } player && GodotObject.IsInstanceValid(player) ? player : null;
            return ActorRegistry.Find(refKey) is { } actor && GodotObject.IsInstanceValid(actor.Node) ? actor.Node : null;
        }

        public void StartDialogueCamera(string? target)
        {
            var key = target ?? NpcDialogue.ActiveRefKey
                ?? throw new InvalidOperationException("Game.StartDialogueCameraOrCenterOnTarget: no target was given and nobody is in dialogue with the player");
            var node = LoadedActor(key, "Game.StartDialogueCameraOrCenterOnTarget");
            if (!Player().StartScriptDialogueCamera(node))
                throw new InvalidOperationException("Game.StartDialogueCameraOrCenterOnTarget: the camera is held by VATS, furniture, a mount, the free camera or character creation");
        }

        public void StopDialogueCamera() => Player().StopScriptDialogueCamera();

        private static Node3D LoadedActor(string refKey, string native) =>
            ActorRegistry.Find(refKey) is { } actor && GodotObject.IsInstanceValid(actor.Node)
                ? actor.Node
                : throw new InvalidOperationException($"{native}: {refKey} is not a loaded actor");

        private static PlayerController Player() =>
            ActorRegistry.Player?.Node as PlayerController ?? throw new InvalidOperationException("the player is not loaded");
    }
}
