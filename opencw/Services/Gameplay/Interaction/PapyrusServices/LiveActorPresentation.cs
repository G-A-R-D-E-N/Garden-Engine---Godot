using System;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services.Interaction;

public sealed class LiveActorPresentation(Func<string, string, bool> playIdle, Func<string, string, bool> playAnimation,
    Func<string, string?, bool>? lookAt = null, Func<string, bool, bool>? headTracking = null) : IActorPresentationService
{
    public bool PlayIdleAnimation(string actorRefKey, string idleKey) => playIdle(actorRefKey, idleKey);

    public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false) =>
        !backwards && playAnimation(refKey, animName);

    public bool SendAnimationEvent(string refKey, string eventName) => false;

    public bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt) => lookAt?.Invoke(actorRefKey, targetRefKey) ?? false;
    public bool ClearLookAtTarget(string actorRefKey) => lookAt?.Invoke(actorRefKey, null) ?? false;
    public bool SetHeadTrackingEnabled(string actorRefKey, bool enabled) => headTracking?.Invoke(actorRefKey, enabled) ?? false;
    public bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength) => false;
    public bool ClearExpressionOverride(string actorRefKey) => false;
    public bool AttachHeadPart(string actorRefKey, string headPartKey) => false;
    public bool UpdateBodyPreset(string actorRefKey, string presetJson) => false;
}
