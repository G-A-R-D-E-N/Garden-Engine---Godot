using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class PapyrusDialogueNativeBinder
{
    internal static AdapterReport Bind(GameSession session, SceneRuntime? scenes, PlayerTeammates teammates, Func<string, bool> isPlayerReference)
    {
        session.DialogueHost = new LiveDialogueHost(teammates, isPlayerReference);
        var report = new DialogueNativeAdapters(session.Host, session.Gate, session, session.DialogueHost, scenes ?? throw new InvalidOperationException("the scene runtime is not created")).Bind();
        PapyrusBinderLog.PrintUnbound(report);
        return report;
    }

    private sealed class LiveDialogueHost(PlayerTeammates teammates, Func<string, bool> isPlayerReference) : IDialogueNativeHost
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

        public bool IsInDialogueWithPlayer(string actor) =>
            NpcDialogue.ActiveRefKey is { } active && string.Equals(active, actor, StringComparison.OrdinalIgnoreCase);

        public string? DialogueTargetOf(string actor)
        {
            var active = NpcDialogue.ActiveRefKey;
            if (active is null) return null;
            if (isPlayerReference(actor)) return active;
            return string.Equals(active, actor, StringComparison.OrdinalIgnoreCase) ? PlayerIdentity.PlayerRefKey : null;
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
