using System;
using Godot;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth;

internal static class PlayerActionStateService
{
    private sealed record Owner(Node Node, PlayerLocomotionState State, Func<float> MaxActionPoints, Func<float> ActionPointRecoveryDelay);

    private static readonly System.Collections.Generic.List<Owner> ActionOwners = new();
    private static ControllerActionSnapshot? _pendingActionState;
    private static bool _hasPendingActionState;
    private static bool _pendingActionDirty;

    public static Node? ActionOwner() => Active()?.Node;

    private static Owner? Active()
    {
        ActionOwners.RemoveAll(owner => !GodotObject.IsInstanceValid(owner.Node) || !owner.Node.IsInsideTree());
        return ActionOwners.Count == 0 ? null : ActionOwners[^1];
    }

    private static ControllerActionSnapshot ActionSnapshot(Owner owner) => new(owner.State.ActionPoints, owner.State.RecoveryDelay, owner.State.SprintExhausted);

    private static bool IsDirty(Owner owner) =>
        owner.State.ActionPoints < Mathf.Max(0, owner.MaxActionPoints()) || owner.State.RecoveryDelay > 0 || owner.State.SprintExhausted;

    private static void RestoreActionSnapshot(Owner owner, ControllerActionSnapshot? snapshot)
    {
        owner.State.ActionPoints = snapshot is { } state ? Mathf.Clamp(state.ActionPoints, 0, Mathf.Max(0, owner.MaxActionPoints())) : Mathf.Max(0, owner.MaxActionPoints());
        owner.State.RecoveryDelay = snapshot is { } saved ? Mathf.Min(saved.RecoveryDelay, Mathf.Max(0, owner.ActionPointRecoveryDelay())) : 0;
        owner.State.SprintExhausted = snapshot?.Exhausted ?? false;
    }

    public static void RegisterActionOwner(Node player, PlayerLocomotionState state, Func<float> maxActionPoints, Func<float> actionPointRecoveryDelay)
    {
        var owner = new Owner(player, state, maxActionPoints, actionPointRecoveryDelay);
        ActionOwners.RemoveAll(existing => ReferenceEquals(existing.Node, player));
        ActionOwners.Add(owner);
        if (_hasPendingActionState)
        {
            RestoreActionSnapshot(owner, _pendingActionState);
            _pendingActionState = null;
            _hasPendingActionState = false;
            _pendingActionDirty = false;
        }
    }

    public static void UnregisterActionOwner(Node player)
    {
        var owner = Active();
        bool wasActive = owner is not null && ReferenceEquals(owner.Node, player);
        ActionOwners.RemoveAll(existing => ReferenceEquals(existing.Node, player));
        if (wasActive && Active() is null)
        {
            _pendingActionDirty = IsDirty(owner!);
            _pendingActionState = _pendingActionDirty ? ActionSnapshot(owner!) : null;
            _hasPendingActionState = true;
        }
    }

    public static ControllerActionSnapshot? CaptureActionState() => Active() is { } owner ? ActionSnapshot(owner) : _pendingActionState;

    public static bool HasActionStateForAutosave() => Active() is { } owner ? IsDirty(owner) : _pendingActionDirty;

    public static void ApplyActionState(ControllerActionSnapshot? snapshot)
    {
        if (Active() is { } owner)
        {
            RestoreActionSnapshot(owner, snapshot);
            _pendingActionState = null;
            _hasPendingActionState = false;
            _pendingActionDirty = false;
        }
        else
        {
            _pendingActionState = snapshot;
            _hasPendingActionState = true;
            _pendingActionDirty = snapshot is not null;
        }
    }

}
