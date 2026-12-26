using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class NpcAnimation
{
    public const string IdleRole = "idle", TurnLeftRole = "turn_left", TurnRightRole = "turn_right";

    private const float QuarterTurn = 1.5707964f;

    // Constraint: PlayRole turns play the clip only; NavWalker or the caller rotates the body.
    public static bool PlayRole(Node3D puppet, string role, out string refusal)
    {
        refusal = "";
        if (!GodotObject.IsInstanceValid(puppet))
        {
            refusal = "invalid puppet";
            return false;
        }
        if (puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is not { } locomotion)
        {
            refusal = $"{puppet.Name} has no locomotion tree";
            return false;
        }
        bool played = role switch
        {
            IdleRole => locomotion.Release(),
            TurnLeftRole => locomotion.CanTurn(QuarterTurn) && locomotion.Turn(QuarterTurn),
            TurnRightRole => locomotion.CanTurn(-QuarterTurn) && locomotion.Turn(-QuarterTurn),
            _ => false,
        };
        if (!played) refusal = $"{puppet.Name} cannot play '{role}': {Why(role)}";
        return played;
    }

    public static bool PlayRole(Node3D puppet, string role) => PlayRole(puppet, role, out _);

    public static bool ReleaseRole(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet) || puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is not { } locomotion) return false;
        return locomotion.Release();
    }

    private static string Why(string role) => role switch
    {
        IdleRole => "no pose held",
        TurnLeftRole or TurnRightRole => "no clip for the role, or the actor is moving, posed or already turning",
        _ => "not a role",
    };

    // Requires: the puppet is in the tree, not walking, not posed and not turning; a clip plays only when the turn is wide enough and the rig has one, otherwise the body still rotates.
    public static bool TurnTo(Node3D puppet, Vector3 target, out bool withClip)
    {
        withClip = false;
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return false;
        var posing = puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        if (posing != null && !NpcLocomotionStates.MayFace(posing.State, posing.TurnClipActive)) return false;
        if (puppet.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName) is { State: not FurnitureState.None }) return false;
        if (puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { Moving: true }) return false;
        var heading = -puppet.GlobalBasis.Z with { Y = 0f };
        var toward = target - puppet.GlobalPosition;
        toward.Y = 0f;
        if (heading.LengthSquared() < 1e-6f || toward.LengthSquared() < 1e-4f) return false;
        float yaw = (float)heading.SignedAngleTo(toward, Vector3.Up);
        var facing = NpcFacing.Ensure(puppet);
        if (facing.Turning) return false;
        float seconds = 0f;
        if (posing is not null && NpcLocomotionStates.TurnNeeded(yaw) && posing.CanTurn(yaw))
            seconds = posing.BeginTurn(yaw);
        withClip = seconds > 0f;
        return facing.Begin(yaw, withClip ? seconds : NpcLocomotionStates.FallbackTurnSeconds(yaw));
    }

    public static bool PlayFurniture(Node3D puppet, Node3D furniture) =>
        GodotObject.IsInstanceValid(puppet) && GodotObject.IsInstanceValid(furniture)
        && FurnitureClipSource.Prepare(puppet, furniture) is { } clips && FurniturePlayback.Ensure(puppet).Begin(clips);

    public static void ExitFurniture(Node3D puppet, bool quick = false)
    {
        if (GodotObject.IsInstanceValid(puppet))
            puppet.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName)?.RequestExit(quick);
    }

    public static bool PlayCombatAction(Node3D puppet, NpcCombatAction action) => PlayCombatAction(puppet, action, out _);

    public static bool PlayCombatAction(Node3D puppet, NpcCombatAction action, out string? resolvedClip) =>
        PlayCombatAction(puppet, action, UpperBodyLayerProfile.Unread, out resolvedClip);

    public static bool PlayCombatAction(Node3D puppet, NpcCombatAction action, UpperBodyLayerProfile profile, out string? resolvedClip)
    {
        resolvedClip = null;
        if (puppet == null || !GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return false;
        if (puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is not { } locomotion) return false;
        string? durationAction = action switch
        {
            NpcCombatAction.Fire => "fire",
            NpcCombatAction.Reload => "reload",
            NpcCombatAction.Attack or NpcCombatAction.Melee => "attack",
            _ => null,
        };

        string? clip = NpcCombatAnimationMap.ResolveClip(action, locomotion.ClipNames());
        if (clip != null && locomotion.PlayUpperBodyAction(clip, profile, durationAction))
        {
            resolvedClip = clip;
            return true;
        }

        return TryPlayFromAnimationPlayers(puppet, locomotion, action, profile, durationAction, out resolvedClip);
    }

    private static bool TryPlayFromAnimationPlayers(
        Node root,
        NpcLocomotion locomotion,
        NpcCombatAction action,
        UpperBodyLayerProfile profile,
        string? durationAction,
        out string? resolvedClip)
    {
        for (int i = 0, count = root.GetChildCount(); i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is AnimationPlayer player)
            {
                string? candidate = NpcCombatAnimationMap.ResolveClip(action, player.GetAnimationList());
                if (candidate != null && player.GetAnimation(candidate) is { } anim
                    && locomotion.RegisterClip(candidate, anim, loop: false)
                    && locomotion.PlayUpperBodyAction(candidate, profile, durationAction))
                {
                    resolvedClip = candidate;
                    return true;
                }
            }
            if (child.GetChildCount() > 0 && TryPlayFromAnimationPlayers(child, locomotion, action, profile, durationAction, out resolvedClip))
                return true;
        }
        resolvedClip = null;
        return false;
    }

    public static bool PlayCombatAction(Node3D puppet, NpcCombatAction action, UpperBodyLayerProfile profile) =>
        PlayCombatAction(puppet, action, profile, out _);

    public static void StopCombatAction(Node3D puppet)
    {
        if (puppet != null && GodotObject.IsInstanceValid(puppet))
            puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.StopUpperBodyAction();
    }

    public static string Describe(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return "puppet=invalid";
        var locomotion = puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        string loco;
        if (locomotion == null || !GodotObject.IsInstanceValid(locomotion.Tree))
            loco = locomotion == null ? "locomotion=none" : $"state={locomotion.State} speed={locomotion.Speed:0.00} tree=invalid";
        else
        {
            using var turnActive = locomotion.Tree.Get(NpcLocomotion.TurnActiveParameter);
            using var poseCurrent = locomotion.Tree.Get(NpcLocomotion.PoseCurrentParameter);
            loco = $"state={locomotion.State} speed={locomotion.Speed:0.00} turning={turnActive.AsBool()} turns={locomotion.TurnsStarted} pose={poseCurrent} upper={(locomotion.UpperBodyActive ? locomotion.UpperBodyClip : "none")}";
        }
        string idle = puppet.GetNodeOrNull<AnimationPlayer>("IdlePlayer") is { } p ? $"idlePlayer={p.CurrentAnimation}/{(p.IsPlaying() ? "playing" : "stopped")}" : "idlePlayer=none";
        string furniture = puppet.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName) is { } f
            ? $"furniture={f.State}/{puppet.GetNodeOrNull<AnimationPlayer>(FurniturePlayback.PlayerName)?.CurrentAnimation}" : "furniture=none";
        return $"{loco} {idle} {furniture}";
    }
}
