using System;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services.Interaction;

public delegate bool TryGetVariableDelegate(string refKey, string name, out double value);

public sealed record LiveActorBehaviourHooks(
    Func<string, string, bool>? SendEvent = null,
    Func<string, string, double, bool>? SetVariable = null,
    TryGetVariableDelegate? TryGetVariable = null,
    Func<string, string?>? ActiveClip = null);

public sealed record LiveActorPresentationHooks(
    Func<string, string?, bool>? LookAt = null,
    Func<string, bool, bool>? HeadTracking = null,
    Func<string, int, double, bool>? SetExpression = null,
    Func<string, bool>? ClearExpression = null,
    Func<string, string, bool>? IsPlaying = null);

public sealed class LiveActorPresentation(
    Func<string, string, bool> playIdle,
    Func<string, string, bool> playAnimation,
    LiveActorPresentationHooks? presentation = null,
    LiveActorBehaviourHooks? behaviour = null) : IActorPresentationService
{
    public bool PlayIdleAnimation(string actorRefKey, string idleKey) => playIdle(actorRefKey, idleKey);

    public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false) =>
        !backwards && playAnimation(refKey, animName);

    public bool IsPlayingGamebryoAnimation(string refKey, string animName) => presentation?.IsPlaying?.Invoke(refKey, animName) == true;

    public bool SendAnimationEvent(string refKey, string eventName) =>
        behaviour?.SendEvent?.Invoke(refKey, eventName) == true;

    public bool SetAnimationVariableFloat(string refKey, string name, double value) =>
        behaviour?.SetVariable?.Invoke(refKey, name, value) == true;

    public bool SetAnimationVariableInt(string refKey, string name, int value) =>
        SetAnimationVariableFloat(refKey, name, value);

    public bool SetAnimationVariableBool(string refKey, string name, bool value) =>
        SetAnimationVariableFloat(refKey, name, value ? 1 : 0);

    public bool TryGetAnimationVariable(string refKey, string name, out double value)
    {
        value = 0;
        return behaviour?.TryGetVariable?.Invoke(refKey, name, out value) == true;
    }

    public string? ActiveBehaviourClip(string refKey) => behaviour?.ActiveClip?.Invoke(refKey);

    public bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt) => presentation?.LookAt?.Invoke(actorRefKey, targetRefKey) ?? false;
    public bool ClearLookAtTarget(string actorRefKey) => presentation?.LookAt?.Invoke(actorRefKey, null) ?? false;
    public bool SetHeadTrackingEnabled(string actorRefKey, bool enabled) => presentation?.HeadTracking?.Invoke(actorRefKey, enabled) ?? false;
    public bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength) =>
        presentation?.SetExpression?.Invoke(actorRefKey, moodIndex, strength) ?? false;
    public bool ClearExpressionOverride(string actorRefKey) => presentation?.ClearExpression?.Invoke(actorRefKey) ?? false;
    public bool AttachHeadPart(string actorRefKey, string headPartKey) => false;
    public bool UpdateBodyPreset(string actorRefKey, string presetJson) => false;
}
