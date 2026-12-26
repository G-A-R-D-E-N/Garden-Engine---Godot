using System.Text.Json;
using OpenCommonwealth.Core;
using OpenCommonwealth.Core.Cloth;
using Radicle.Interop;

namespace OpenCommonwealth.Simulation.Services;

public sealed class ActorPresentationService : IActorPresentationService
{
    private readonly IActorPresentationService? _sink;
    private readonly OpenCommonwealth.Services.Cloth.RadicleClothHairReader? _clothReader;
    private readonly Func<string, string, (Record? Npc, ushort Level, ulong Seed)>? _resolveActor;

    public ActorPresentationService(IActorPresentationService? sink = null,
        OpenCommonwealth.Services.Cloth.RadicleClothHairReader? clothReader = null,
        Func<string, string, (Record? Npc, ushort Level, ulong Seed)>? resolveActor = null)
    {
        _sink = sink;
        _clothReader = clothReader;
        _resolveActor = resolveActor;
    }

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
    private readonly Dictionary<string, ClothHairCalibration> _calibrations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ClothChain[]> _chains = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _revisions = new(StringComparer.OrdinalIgnoreCase);

    public State GetState(string refKey) => _states.GetValueOrDefault(refKey, DefaultState);

    public ClothHairCalibration? ClothHairFor(string actorRefKey, string npcKey, string refKey)
    {
        if (_clothReader is null || _resolveActor is null) return _sink?.ClothHairFor(actorRefKey, npcKey, refKey);
        string cacheKey = CacheKey(actorRefKey, npcKey, refKey);
        if (_calibrations.TryGetValue(cacheKey, out var cached)) return cached;
        var result = ResolveRecord(npcKey, refKey) is { } resolved
            ? _clothReader.CalibrationFor(resolved.Npc, resolved.Level, resolved.Seed)
            : null;
        if (result is not null) _calibrations[cacheKey] = result;
        return result;
    }

    public ClothChain[] ChainsFor(string actorRefKey, string npcKey, string refKey)
    {
        if (_clothReader is null || _resolveActor is null) return _sink?.ChainsFor(actorRefKey, npcKey, refKey) ?? [];
        string cacheKey = CacheKey(actorRefKey, npcKey, refKey);
        if (_chains.TryGetValue(cacheKey, out var cached)) return cached;
        var result = ResolveRecord(npcKey, refKey) is { } resolved
            ? _clothReader.ChainsFor(resolved.Npc, resolved.Level, resolved.Seed)
            : [];
        if (result.Length > 0) _chains[cacheKey] = result;
        return result;
    }

    private (Record Npc, ushort Level, ulong Seed)? ResolveRecord(string npcKey, string refKey) =>
        _resolveActor is { } resolve ? resolve(npcKey, refKey) is { Npc: { } npc, Level: var level, Seed: var seed }
            ? (npc, level, seed) : null : null;

    private string CacheKey(string actorRefKey, string npcKey, string refKey) =>
        string.Join("|", actorRefKey ?? string.Empty, npcKey ?? string.Empty, refKey ?? string.Empty,
            Valid(actorRefKey) ? GetState(actorRefKey).BodyPresetJson ?? string.Empty : string.Empty,
            RevisionFor(actorRefKey).ToString(System.Globalization.CultureInfo.InvariantCulture));

    public bool PlayIdleAnimation(string actorRefKey, string idleKey) =>
        Valid(actorRefKey) && Valid(idleKey) && (_sink?.PlayIdleAnimation(actorRefKey, idleKey) ?? true) &&
        Store(actorRefKey, GetState(actorRefKey) with { IdleKey = idleKey });

    public bool PlayIdleAction(string actorRefKey, string actionKey, string? targetKey) =>
        Valid(actorRefKey) && Valid(actionKey) && (_sink?.PlayIdleAction(actorRefKey, actionKey, targetKey) ?? false);

    public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false) =>
        Valid(refKey) && Valid(animName) && (_sink?.PlayGamebryoAnimation(refKey, animName, backwards) ?? true) &&
        Store(refKey, GetState(refKey) with { GamebryoAnimation = (animName, backwards) });

    public bool IsPlayingGamebryoAnimation(string refKey, string animName) =>
        _sink?.IsPlayingGamebryoAnimation(refKey, animName) ?? false;

    public bool SendAnimationEvent(string refKey, string eventName) =>
        Valid(refKey) && Valid(eventName) && (_sink?.SendAnimationEvent(refKey, eventName) ?? true) &&
        Store(refKey, GetState(refKey) with { LastAnimationEvent = eventName });

    public bool SetAnimationVariableFloat(string refKey, string name, double value) =>
        Valid(refKey) && Valid(name) && double.IsFinite(value) && (_sink?.SetAnimationVariableFloat(refKey, name, value) ?? true);

    public bool SetAnimationVariableInt(string refKey, string name, int value) =>
        Valid(refKey) && Valid(name) && (_sink?.SetAnimationVariableInt(refKey, name, value) ?? true);

    public bool SetAnimationVariableBool(string refKey, string name, bool value) =>
        Valid(refKey) && Valid(name) && (_sink?.SetAnimationVariableBool(refKey, name, value) ?? true);

    public bool TryGetAnimationVariable(string refKey, string name, out double value)
    {
        value = 0;
        return Valid(refKey) && Valid(name) && (_sink?.TryGetAnimationVariable(refKey, name, out value) == true);
    }

    public string? ActiveBehaviourClip(string refKey) => Valid(refKey) ? _sink?.ActiveBehaviourClip(refKey) : null;

    public bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt) =>
        Valid(actorRefKey) && (targetRefKey is null || Valid(targetRefKey)) &&
        (_sink?.SetLookAtTarget(actorRefKey, targetRefKey, pathingLookAt) ?? true) &&
        Store(actorRefKey, GetState(actorRefKey) with { LookAt = targetRefKey is null ? null : (targetRefKey, pathingLookAt) });

    public bool ClearLookAtTarget(string actorRefKey) =>
        Valid(actorRefKey) && (_sink?.ClearLookAtTarget(actorRefKey) ?? true) &&
        Store(actorRefKey, GetState(actorRefKey) with { LookAt = null });

    public bool SetHeadTrackingEnabled(string actorRefKey, bool enabled) =>
        Valid(actorRefKey) && (_sink?.SetHeadTrackingEnabled(actorRefKey, enabled) ?? true) &&
        Store(actorRefKey, GetState(actorRefKey) with { HeadTrackingEnabled = enabled });

    public bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength) =>
        Valid(actorRefKey) && moodIndex >= 0 && double.IsFinite(strength) && strength >= 0 &&
        (_sink?.SetExpressionOverride(actorRefKey, moodIndex, strength) ?? true) &&
        Store(actorRefKey, GetState(actorRefKey) with { Expression = (moodIndex, strength) });

    public bool ClearExpressionOverride(string actorRefKey) =>
        Valid(actorRefKey) && (_sink?.ClearExpressionOverride(actorRefKey) ?? true) &&
        Store(actorRefKey, GetState(actorRefKey) with { Expression = null });

    public bool AttachHeadPart(string actorRefKey, string headPartKey)
    {
        if (!Valid(actorRefKey) || !Valid(headPartKey)) return false;
        var state = GetState(actorRefKey);
        if (_sink is not null && _sink.HandlesHeadPartReplacement(actorRefKey, headPartKey, out var attached, out var replacedKey))
        {
            if (!attached) return false;
            var next = state.HeadParts
                .Where(part => !string.Equals(part, replacedKey, StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(part, headPartKey, StringComparison.OrdinalIgnoreCase))
                .Append(headPartKey)
                .ToArray();
            if (state.HeadParts.Count == next.Length && state.HeadParts.SequenceEqual(next, StringComparer.OrdinalIgnoreCase))
                return true;
            if (!Store(actorRefKey, state with { HeadParts = Array.AsReadOnly(next) })) return false;
            BumpRevision(actorRefKey);
            return true;
        }
        if (state.HeadParts.Contains(headPartKey, StringComparer.OrdinalIgnoreCase)) return true;
        if (!((_sink?.AttachHeadPart(actorRefKey, headPartKey) ?? true) &&
            Store(actorRefKey, state with { HeadParts = Array.AsReadOnly(state.HeadParts.Append(headPartKey).ToArray()) }))) return false;
        BumpRevision(actorRefKey);
        return true;
    }

    public bool RemoveHeadPart(string actorRefKey, string headPartKey, bool removeExtraParts = false)
    {
        if (!Valid(actorRefKey) || !Valid(headPartKey)) return false;
        var state = GetState(actorRefKey);
        var remaining = removeExtraParts
            ? Array.Empty<string>()
            : state.HeadParts.Where(part => !string.Equals(part, headPartKey, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (_sink is not null && !_sink.RemoveHeadPart(actorRefKey, headPartKey, removeExtraParts)) return false;
        if (!removeExtraParts && remaining.Length == state.HeadParts.Count) return true;
        if (!Store(actorRefKey, state with { HeadParts = Array.AsReadOnly(remaining) })) return false;
        BumpRevision(actorRefKey);
        return true;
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
        if (!((_sink?.UpdateBodyPreset(actorRefKey, presetJson) ?? true) &&
            Store(actorRefKey, GetState(actorRefKey) with { BodyPresetJson = presetJson }))) return false;
        BumpRevision(actorRefKey);
        return true;
    }

    internal int RevisionFor(string? actorRefKey) =>
        !string.IsNullOrWhiteSpace(actorRefKey) && _revisions.TryGetValue(actorRefKey, out int revision) ? revision : 0;

    private void BumpRevision(string actorRefKey) => _revisions[actorRefKey] = RevisionFor(actorRefKey) + 1;

    private static bool Valid(string? key) => !string.IsNullOrWhiteSpace(key);

    private bool Store(string key, State state)
    {
        _states[key] = state;
        return true;
    }
}
