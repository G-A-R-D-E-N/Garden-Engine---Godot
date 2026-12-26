using System;

namespace OpenCommonwealth.Services.Combat;

public static class PlayerActionStateRules
{
    public static float ClampNonNegative(float value) =>
        float.IsFinite(value) && value > 0f ? value : 0f;

    public static bool IsDirty(float actionPoints, float maxActionPoints, float recoveryDelay, bool sprintExhausted) =>
        actionPoints < ClampNonNegative(maxActionPoints) || recoveryDelay > 0f || sprintExhausted;

    public static ControllerActionSnapshot ResolveRestored(
        ControllerActionSnapshot? snapshot,
        float maxActionPoints,
        float maxRecoveryDelay)
    {
        float capAp = ClampNonNegative(maxActionPoints);
        float capDelay = ClampNonNegative(maxRecoveryDelay);
        if (snapshot is not { } saved)
            return new ControllerActionSnapshot(capAp, 0f, false);
        float ap = float.IsFinite(saved.ActionPoints) ? Math.Clamp(saved.ActionPoints, 0f, capAp) : capAp;
        float delay = float.IsFinite(saved.RecoveryDelay) ? Math.Clamp(saved.RecoveryDelay, 0f, capDelay) : capDelay;
        return new ControllerActionSnapshot(ap, delay, saved.Exhausted);
    }
}

public sealed class PlayerActionPendingState
{
    private ControllerActionSnapshot? _pendingSnapshot;
    private bool _hasPending;
    private bool _pendingDirty;

    public ControllerActionSnapshot? PendingSnapshot => _pendingSnapshot;

    public bool PendingDirty => _pendingDirty;

    public bool TryConsumePending(out ControllerActionSnapshot? snapshot)
    {
        if (!_hasPending)
        {
            snapshot = null;
            return false;
        }
        snapshot = _pendingSnapshot;
        ClearPending();
        return true;
    }

    public void ClearPending()
    {
        _pendingSnapshot = null;
        _hasPending = false;
        _pendingDirty = false;
    }

    public void StageFromRemovedOwner(ControllerActionSnapshot snapshot, bool dirty)
    {
        _pendingDirty = dirty;
        _pendingSnapshot = dirty ? snapshot : null;
        _hasPending = true;
    }

    public void StagePending(ControllerActionSnapshot? snapshot)
    {
        _pendingSnapshot = snapshot;
        _hasPending = true;
        _pendingDirty = snapshot is not null;
    }
}
