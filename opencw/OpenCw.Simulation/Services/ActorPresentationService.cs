using System.Text.Json;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public sealed class ActorPresentationService(IActorPresentationService? sink = null) : IActorPresentationService
{
    public sealed record State
    {
        public string? IdleKey { get; init; }
        public (string Name, bool Backwards)? GamebryoAnimation { get; init; }
        public string? LastAnimationEvent { get; init; }
        public (string Target, bool Pathing)? LookAt { get; init; }
        public bool HeadTrackingEnabled { get; init; } = true;
        public (int Mood, double Strength)? Expression { get; init; }
        public IReadOnlyList<string> HeadParts { get; init; } = Array.Empty<string>();
        public string? BodyPresetJson { get; init; }
    }

    private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);
    private static readonly State DefaultState = new();

    public State GetState(string refKey) => _states.GetValueOrDefault(refKey, DefaultState);

    public bool PlayIdleAnimation(string actorRefKey, string idleKey) =>
        Valid(actorRefKey) && Valid(idleKey) && (sink?.PlayIdleAnimation(actorRefKey, idleKey) ?? true) &&
        Store(actorRefKey, GetState(actorRefKey) with { IdleKey = idleKey });

    public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false) =>
        Valid(refKey) && Valid(animName) && (sink?.PlayGamebryoAnimation(refKey, animName, backwards) ?? true) &&
        Store(refKey, GetState(refKey) with { GamebryoAnimation = (animName, backwards) });

    public bool SendAnimationEvent(string refKey, string eventName) =>
        Valid(refKey) && Valid(eventName) && (sink?.SendAnimationEvent(refKey, eventName) ?? true) &&
        Store(refKey, GetState(refKey) with { LastAnimationEvent = eventName });

    public bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt) =>
        Valid(actorRefKey) && (targetRefKey is null || Valid(targetRefKey)) &&
        (sink?.SetLookAtTarget(actorRefKey, targetRefKey, pathingLookAt) ?? true) &&
        Store(actorRefKey, GetState(actorRefKey) with { LookAt = targetRefKey is null ? null : (targetRefKey, pathingLookAt) });

    public bool ClearLookAtTarget(string actorRefKey) =>
        Valid(actorRefKey) && (sink?.ClearLookAtTarget(actorRefKey) ?? true) &&
        Store(actorRefKey, GetState(actorRefKey) with { LookAt = null });

    public bool SetHeadTrackingEnabled(string actorRefKey, bool enabled) =>
        Valid(actorRefKey) && (sink?.SetHeadTrackingEnabled(actorRefKey, enabled) ?? true) &&
        Store(actorRefKey, GetState(actorRefKey) with { HeadTrackingEnabled = enabled });

    public bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength) =>
        Valid(actorRefKey) && moodIndex >= 0 && double.IsFinite(strength) && strength >= 0 &&
        (sink?.SetExpressionOverride(actorRefKey, moodIndex, strength) ?? true) &&
        Store(actorRefKey, GetState(actorRefKey) with { Expression = (moodIndex, strength) });

    public bool ClearExpressionOverride(string actorRefKey) =>
        Valid(actorRefKey) && (sink?.ClearExpressionOverride(actorRefKey) ?? true) &&
        Store(actorRefKey, GetState(actorRefKey) with { Expression = null });

    public bool AttachHeadPart(string actorRefKey, string headPartKey)
    {
        if (!Valid(actorRefKey) || !Valid(headPartKey)) return false;
        var state = GetState(actorRefKey);
        if (state.HeadParts.Contains(headPartKey, StringComparer.OrdinalIgnoreCase)) return true;
        return (sink?.AttachHeadPart(actorRefKey, headPartKey) ?? true) &&
            Store(actorRefKey, state with { HeadParts = Array.AsReadOnly(state.HeadParts.Append(headPartKey).ToArray()) });
    }

    public bool UpdateBodyPreset(string actorRefKey, string presetJson)
    {
        if (!Valid(actorRefKey) || !Valid(presetJson)) return false;
        try
        {
            using var preset = JsonDocument.Parse(presetJson);
            if (preset.RootElement.ValueKind != JsonValueKind.Object) return false;
        }
        catch (JsonException)
        {
            return false;
        }
        return (sink?.UpdateBodyPreset(actorRefKey, presetJson) ?? true) &&
            Store(actorRefKey, GetState(actorRefKey) with { BodyPresetJson = presetJson });
    }

    private static bool Valid(string? key) => !string.IsNullOrWhiteSpace(key);

    private bool Store(string key, State state)
    {
        _states[key] = state;
        return true;
    }
}
