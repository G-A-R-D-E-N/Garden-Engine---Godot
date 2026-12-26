namespace OpenCommonwealth.Services.Interaction;

public enum CompanionProcessAction
{
    Skip,
    ReleaseInactive,
    YieldSceneBound,
    StepFollow,
}

public sealed class CompanionFollowerLifecycle
{
    private FollowMemory _memory = FollowMemory.None;
    private FollowGait _gait;
    private float _clock;
    private float _gaitAt;
    private float _retryAt;
    private bool _wasActive;

    public FollowMemory Memory => _memory;

    public float Clock => _clock;

    public bool CanRetry => _clock >= _retryAt;

    public bool EnterTree(bool hasPuppet)
    {
        _memory = FollowMemory.None;
        _wasActive = false;
        _retryAt = 0f;
        return hasPuppet;
    }

    public void ExitTree()
    {
        _wasActive = false;
    }

    public void Predelete()
    {
        _wasActive = false;
    }

    public CompanionProcessAction BeginProcess(
        bool hasValidPuppet,
        bool hasActor,
        string? activeCompanionRefKey,
        string? actorRefKey,
        bool sceneBound,
        float delta)
    {
        if (!hasValidPuppet || !hasActor)
        {
            return CompanionProcessAction.Skip;
        }
        if (activeCompanionRefKey is null || !string.Equals(activeCompanionRefKey, actorRefKey, StringComparison.OrdinalIgnoreCase))
        {
            bool shouldRelease = _wasActive;
            _wasActive = false;
            return shouldRelease ? CompanionProcessAction.ReleaseInactive : CompanionProcessAction.Skip;
        }
        _wasActive = true;
        if (CompanionFollowProcess.Phase(true, false, false, true, sceneBound) == CompanionFollowTick.YieldCombat)
        {
            return CompanionProcessAction.YieldSceneBound;
        }
        _clock += delta;
        return CompanionProcessAction.StepFollow;
    }

    public bool ShouldDispatchGo(FollowStep step, float gaitHoldSeconds)
    {
        bool fresh = !step.Memory.Equals(_memory);
        bool regait = !fresh && step.Gait != _gait && _clock - _gaitAt >= gaitHoldSeconds;
        return fresh || regait;
    }

    public void RecordGoDispatched(FollowStep step)
    {
        _memory = step.Memory;
        _gait = step.Gait;
        _gaitAt = _clock;
    }

    public void SetMemory(FollowMemory memory)
    {
        _memory = memory;
    }

    public void RecordBackoff(float retrySeconds)
    {
        _memory = FollowMemory.None;
        _retryAt = _clock + retrySeconds;
    }

    public void ClearMemory()
    {
        _memory = FollowMemory.None;
    }
}
