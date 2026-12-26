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
    Func<string, string, bool>? IsPlaying = null,
    Func<string, string, string?, bool>? PlayIdleAction = null,
    Func<string, string, bool, bool>? PlayAnimationDirected = null,
    Func<string, string, bool>? AttachHeadPart = null,
    Func<string, string, bool, bool>? RemoveHeadPart = null,
    Func<string, string, bool>? UpdateBodyPreset = null,
    Func<string, string, (bool Attached, string? ReplacedKey)>? AttachHeadPartReplacing = null);

public sealed class LiveActorPresentation(
    Func<string, string, bool> playIdle,
    Func<string, string, bool> playAnimation,
    LiveActorPresentationHooks? presentation = null,
    LiveActorBehaviourHooks? behaviour = null) : IActorPresentationService
{
    public bool PlayIdleAnimation(string actorRefKey, string idleKey) => playIdle(actorRefKey, idleKey);

    public bool PlayIdleAction(string actorRefKey, string actionKey, string? targetKey) =>
        presentation?.PlayIdleAction?.Invoke(actorRefKey, actionKey, targetKey) == true;

    public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false) =>
        presentation?.PlayAnimationDirected is { } directed
            ? directed(refKey, animName, backwards)
            : !backwards && playAnimation(refKey, animName);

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
    public bool AttachHeadPart(string actorRefKey, string headPartKey) =>
        presentation?.AttachHeadPartReplacing is { } replacing
            ? replacing(actorRefKey, headPartKey).Attached
            : presentation?.AttachHeadPart?.Invoke(actorRefKey, headPartKey) == true;
    public bool HandlesHeadPartReplacement(string actorRefKey, string headPartKey, out bool attached, out string? replacedKey)
    {
        if (presentation?.AttachHeadPartReplacing is { } replacing)
        {
            (attached, replacedKey) = replacing(actorRefKey, headPartKey);
            return true;
        }
        if (presentation?.AttachHeadPart is { } attach)
        {
            attached = attach(actorRefKey, headPartKey);
            replacedKey = null;
            return true;
        }
        attached = false;
        replacedKey = null;
        return false;
    }
    public bool RemoveHeadPart(string actorRefKey, string headPartKey, bool removeExtraParts = false) =>
        presentation?.RemoveHeadPart?.Invoke(actorRefKey, headPartKey, removeExtraParts) == true;
    public bool UpdateBodyPreset(string actorRefKey, string presetJson) =>
        presentation?.UpdateBodyPreset?.Invoke(actorRefKey, presetJson) == true;
}
