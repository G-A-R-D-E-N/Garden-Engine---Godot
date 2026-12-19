using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Navigation;

namespace OpenCommonwealth;

internal static class NavCrowdHooks
{
    [ModuleInitializer]
    internal static void Install()
    {
        NavWalkerMotion.TickDivisor = static puppet => NpcCrowdBudget.DivisorOf(puppet);
        NavWalkerMotion.Hidden = static puppet => NpcCrowdBudget.TierOf(puppet) == CrowdTier.Hidden;
        NavWalkerMotion.RootMotionStep = static puppet =>
        {
            if (puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is not { } locomotion) return 0f;
            if (NpcLocomotionStates.IsPose(locomotion.State)) return 0f;
            var motion = locomotion.ConsumeRootMotion();
            return double.IsFinite(motion.X) && double.IsFinite(motion.Z) ? (float)new Vector2(motion.X, motion.Z).Length() : 0f;
        };
        NavWalkerMotion.BeginTurn = static (puppet, yaw) =>
            puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is { } locomotion
            && NpcCrowdBudget.ShouldBeginTurn(NpcCrowdBudget.TierOf(puppet))
            && NpcLocomotionStates.TurnNeeded(yaw) && locomotion.CanTurn(yaw)
                ? locomotion.BeginTurn(yaw)
                : 0f;
        ActorCombatPuppet.RestoreAliveAnimations = static puppet =>
        {
            puppet.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName)?.Reset();
            if (puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is { } locomotion) locomotion.Tree.Active = true;
            if (puppet.GetNodeOrNull<AnimationPlayer>("IdlePlayer") is { } idle) idle.Play(NpcIdle.ClipName);
            NpcPuppetSpawner.AttachSkippedAnimation(puppet);
        };
    }
}
