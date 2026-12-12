using System;
using Godot;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth;

internal static class PlayerActionStateService
{
    private sealed record ActionOwnerEntry(Node Node, PlayerLocomotionState State, Func<float> MaxActionPoints, Func<float> ActionPointRecoveryDelay);

    private static readonly System.Collections.Generic.List<ActionOwnerEntry> ActionOwners = new();
    private static readonly PlayerActionPendingState Pending = new();

    public static Node? ActionOwner() => ActiveEntry()?.Node;

    private static ActionOwnerEntry? ActiveEntry()
    {
        ActionOwners.RemoveAll(owner => !GodotObject.IsInstanceValid(owner.Node) || !owner.Node.IsInsideTree());
        return ActionOwners.Count == 0 ? null : ActionOwners[^1];
    }

    private static ControllerActionSnapshot ActionSnapshot(ActionOwnerEntry owner) => new(owner.State.ActionPoints, owner.State.RecoveryDelay, owner.State.SprintExhausted);

    private static bool IsDirty(ActionOwnerEntry owner) =>
        PlayerActionStateRules.IsDirty(owner.State.ActionPoints, owner.MaxActionPoints(), owner.State.RecoveryDelay, owner.State.SprintExhausted);

    private static void RestoreActionSnapshot(ActionOwnerEntry owner, ControllerActionSnapshot? snapshot)
    {
        var restored = PlayerActionStateRules.ResolveRestored(snapshot, owner.MaxActionPoints(), owner.ActionPointRecoveryDelay());
        owner.State.ActionPoints = restored.ActionPoints;
        owner.State.RecoveryDelay = restored.RecoveryDelay;
        owner.State.SprintExhausted = restored.Exhausted;
    }

    public static void RegisterActionOwner(Node player, PlayerLocomotionState state, Func<float> maxActionPoints, Func<float> actionPointRecoveryDelay)
    {
        if (!GodotObject.IsInstanceValid(player)) return;
        var owner = new ActionOwnerEntry(player, state, maxActionPoints, actionPointRecoveryDelay);
        ActionOwners.RemoveAll(existing => ReferenceEquals(existing.Node, player));
        ActionOwners.Add(owner);
        if (Pending.TryConsumePending(out var pendingSnapshot))
            RestoreActionSnapshot(owner, pendingSnapshot);
    }

    public static void UnregisterActionOwner(Node player)
    {
        var owner = ActiveEntry();
        bool wasActive = owner is not null && ReferenceEquals(owner.Node, player);
        ActionOwners.RemoveAll(existing => ReferenceEquals(existing.Node, player));
        if (wasActive && ActiveEntry() is null)
            Pending.StageFromRemovedOwner(ActionSnapshot(owner!), IsDirty(owner!));
    }

    public static ControllerActionSnapshot? CaptureActionState() => ActiveEntry() is { } owner ? ActionSnapshot(owner) : Pending.PendingSnapshot;

    public static bool HasActionStateForAutosave() => ActiveEntry() is { } owner ? IsDirty(owner) : Pending.PendingDirty;

    public static void ApplyActionState(ControllerActionSnapshot? snapshot)
    {
        if (ActiveEntry() is { } owner)
        {
            RestoreActionSnapshot(owner, snapshot);
            Pending.ClearPending();
        }
        else
        {
            Pending.StagePending(snapshot);
        }
    }

}
