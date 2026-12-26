using System;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Dialogs;

namespace OpenCommonwealth;

internal static class PlayerDialogueCoordinator
{
    public static bool CameraEnabled { get; set; } = true;

    public static void TalkTo(Node3D node, NpcRoute route, Func<bool> canStart, Action<Node3D> enterCamera, Action leaveCamera)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (!node.IsInGroup("actors") && !node.IsInGroup("activators")) return;
        if (node.IsInGroup("actors") && route != NpcRoute.Talk)
        {
            GD.Print($"[Dialogue] {node.Name}: activation route is {route}, not Talk; no dialogue.");
            return;
        }
        if (NetSessionController.Active is { IsClient: true, Client.State: OpenCommonwealth.Net.Session.NetClientState.Connected } net)
        {
            using var refMeta = node.GetMeta(NpcPuppetMeta.RefKeyMeta, "");
            var targetRefKey = refMeta.AsString();
            if (!string.IsNullOrWhiteSpace(targetRefKey) && net.SendDialogueStart(targetRefKey))
            {
                return;
            }
        }
        bool queued = DialogueStartGate.OpenCamera(
            (onStarted, onEnded) => NpcDialogue.TryStart(node, onEnded, canStart, onStarted),
            () => enterCamera(node),
            leaveCamera);
        GD.Print($"[Dialogue] {node.Name}: dialogue start queued={queued}.");
        if (!queued && node.IsInGroup("actors") && NpcDialogue.CanEngage(node))
            PlayerUi.Port?.PostDialogueWarning("Unable to start dialogue right now.");
    }

    public static bool SelectChoice(string targetActorRefKey, int choiceIndex)
    {
        if (NetSessionController.Active is not { IsClient: true } net) return false;
        return net.SendDialogueChoice(targetActorRefKey, choiceIndex);
    }

    public static bool ForceGreet(Node3D npc, Radicle.Interop.PackageTopic topic, Func<bool> packageCurrent, Action opened)
    {
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player)
            || player.GetNodeOrNull<CameraRig>("CameraRig") is not { } rig) return false;
        bool Locked() => rig.Mode is CameraMode.Dialogue or CameraMode.Vats;
        bool CanStart() => packageCurrent() && CanStartDialogue(player, rig, Locked()) && NpcDialogue.CanEngage(npc) && SettlerCommands.Session.Active is null;
        if (!CanStart()) return false;
        return DialogueStartGate.OpenCamera(
            (onStarted, onEnded) => NpcDialogue.TryStart(npc, onEnded, CanStart, onStarted, forced: topic),
            () =>
            {
                opened();
                EnterDialogueCamera(player, rig, npc, Locked());
            },
            () => LeaveDialogueCamera(player, rig));
    }

    public static bool CanStartDialogue(Node3D player, CameraRig rig, bool inLockedMode) =>
        GodotObject.IsInstanceValid(player) && player.IsInsideTree() && GodotObject.IsInstanceValid(rig) && !inLockedMode
        && rig.Mode is not (CameraMode.Free or CameraMode.Furniture or CameraMode.Mount or CameraMode.CharGen)
        && PlayerUi.Port?.MenuBlocksDialogue != true;

    public static void EnterDialogueCamera(Node3D player, CameraRig rig, Node3D node, bool inLockedMode)
    {
        if (CameraEnabled && GodotObject.IsInstanceValid(player) && player.IsInsideTree() && GodotObject.IsInstanceValid(rig) && GodotObject.IsInstanceValid(node) && !inLockedMode && NpcDialogue.CameraSettings.Enabled)
            rig.EnterDialogue(node);
    }

    public static void LeaveDialogueCamera(Node3D player, CameraRig rig)
    {
        if (GodotObject.IsInstanceValid(player) && GodotObject.IsInstanceValid(rig) && rig.Mode == CameraMode.Dialogue)
            rig.ExitTransient();
    }
}
