using System;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Dialogs;

namespace OpenCommonwealth;

internal static class PlayerDialogueCoordinator
{
    public static void TalkTo(Node3D node, NpcRoute route, Func<bool> canStart, Action<Node3D> enterCamera, Action leaveCamera)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (!node.IsInGroup("actors") && !node.IsInGroup("activators")) return;
        if (node.IsInGroup("actors") && route != NpcRoute.Talk)
        {
            GD.Print($"[Dialogue] {node.Name}: activation route is {route}, not Talk; no dialogue.");
            return;
        }
        bool queued = DialogueStartGate.OpenCamera(
            (onStarted, onEnded) => NpcDialogue.TryStart(node, onEnded, canStart, onStarted),
            () => enterCamera(node),
            leaveCamera);
        GD.Print($"[Dialogue] {node.Name}: dialogue start queued={queued}.");
        if (!queued && node.IsInGroup("actors") && NpcDialogue.CanEngage(node))
            PlayerUi.Port?.PostDialogueWarning("Unable to start dialogue right now.");
    }

    public static bool CanStartDialogue(Node3D player, CameraRig rig, bool inLockedMode) =>
        GodotObject.IsInstanceValid(player) && player.IsInsideTree() && GodotObject.IsInstanceValid(rig) && !inLockedMode
        && rig.Mode is not (CameraMode.Free or CameraMode.Furniture or CameraMode.Mount or CameraMode.CharGen)
        && PlayerUi.Port?.MenuBlocksDialogue != true;

    public static void EnterDialogueCamera(Node3D player, CameraRig rig, Node3D node, bool inLockedMode)
    {
        if (GodotObject.IsInstanceValid(player) && player.IsInsideTree() && GodotObject.IsInstanceValid(rig) && GodotObject.IsInstanceValid(node) && !inLockedMode)
            rig.EnterDialogue(node);
    }

    public static void LeaveDialogueCamera(Node3D player, CameraRig rig)
    {
        if (GodotObject.IsInstanceValid(player) && GodotObject.IsInstanceValid(rig) && rig.Mode == CameraMode.Dialogue)
            rig.ExitTransient();
    }
}
