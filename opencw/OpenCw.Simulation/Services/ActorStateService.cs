using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public sealed class ActorStateService : IActorStateService
{
    public sealed record State
    {
        public bool IsDead { get; init; }
        public bool IsUnconscious { get; init; }
        public bool IsBleedingOut { get; init; }
        public bool IsInCombat { get; init; }
        public bool IsSneaking { get; init; }
        public bool IsTalking { get; init; }
        public string? KillerRefKey { get; init; }
    }

    private sealed class Actor(State state)
    {
        public State State { get; set; } = state;
        public bool PackageEvaluationPending { get; set; }
        public Dictionary<string, ActorValueEntry> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, Actor> _actors = new(StringComparer.OrdinalIgnoreCase);

    public bool IsPlayerAiDriven { get; private set; }
    public int Difficulty { get; set; }
    public Func<int>? DifficultySource { get; set; }

    public bool SetState(string actorRefKey, State state)
    {
        if (string.IsNullOrWhiteSpace(actorRefKey)) return false;
        if (_actors.TryGetValue(actorRefKey, out var actor))
        {
            actor.State = state;
            if (state.IsDead) actor.PackageEvaluationPending = false;
        }
        else _actors.Add(actorRefKey, new Actor(state));
        return true;
    }

    public State? GetState(string actorRefKey) => FindActor(actorRefKey)?.State;

    public bool IsActorAlive(string actorRefKey) => GetState(actorRefKey) is { IsDead: false };

    public bool IsActorDead(string actorRefKey) => GetState(actorRefKey)?.IsDead == true;

    public bool TryGetActorDead(string actorRefKey, out bool dead)
    {
        var state = GetState(actorRefKey);
        dead = state?.IsDead == true;
        return state is not null;
    }

    public bool IsActorUnconscious(string actorRefKey) => GetState(actorRefKey)?.IsUnconscious == true;

    public bool IsActorBleedingOut(string actorRefKey) => GetState(actorRefKey)?.IsBleedingOut == true;

    public bool IsActorInCombat(string actorRefKey) => GetState(actorRefKey)?.IsInCombat == true;

    public bool IsActorSneaking(string actorRefKey) => GetState(actorRefKey)?.IsSneaking == true;

    public bool IsActorTalking(string actorRefKey) => GetState(actorRefKey)?.IsTalking == true;

    public bool TryGetActorValue(string actorRefKey, string valueName, out ActorValueEntry entry)
    {
        entry = default;
        return !string.IsNullOrWhiteSpace(valueName) &&
            FindActor(actorRefKey) is { } actor && actor.Values.TryGetValue(valueName, out entry);
    }

    public bool SetActorValue(string actorRefKey, string valueName, double value)
    {
        if (string.IsNullOrWhiteSpace(valueName) || !double.IsFinite(value) ||
            FindActor(actorRefKey) is not { } actor) return false;
        actor.Values[valueName] = new ActorValueEntry(valueName, value, value, 0, 0, 0);
        return true;
    }

    public bool DamageActorValue(string actorRefKey, string valueName, double delta) =>
        double.IsFinite(delta) && delta >= 0 && ChangeDamage(actorRefKey, valueName, -delta);

    public bool RestoreActorValue(string actorRefKey, string valueName, double delta) =>
        double.IsFinite(delta) && delta >= 0 && ChangeDamage(actorRefKey, valueName, delta);

    public bool ModifyActorValue(string actorRefKey, string valueName, ActorValueModifierKind modifier, double delta)
    {
        if (!double.IsFinite(delta) || !Enum.IsDefined(modifier) ||
            !TryGetActorValue(actorRefKey, valueName, out var entry)) return false;
        var updated = modifier switch
        {
            ActorValueModifierKind.Permanent => entry with { PermDelta = entry.PermDelta + delta },
            ActorValueModifierKind.Temporary => entry with { TempDelta = entry.TempDelta + delta },
            ActorValueModifierKind.Damage => entry with { DamageDelta = Math.Min(0, entry.DamageDelta + delta) },
            _ => entry,
        };
        var current = updated.BaseValue + updated.PermDelta + updated.TempDelta + updated.DamageDelta;
        if (!double.IsFinite(updated.PermDelta) ||
            !double.IsFinite(updated.TempDelta) || !double.IsFinite(updated.DamageDelta) || !double.IsFinite(current)) return false;
        _actors[actorRefKey].Values[valueName] = updated with { CurrentValue = current };
        return true;
    }

    public bool EvaluatePackages(string actorRefKey)
    {
        if (FindActor(actorRefKey) is not { State.IsDead: false } actor) return false;
        actor.PackageEvaluationPending = true;
        return true;
    }

    public bool TakePackageEvaluationRequest(string actorRefKey)
    {
        if (FindActor(actorRefKey) is not { PackageEvaluationPending: true } actor) return false;
        actor.PackageEvaluationPending = false;
        return true;
    }

    public bool KillActor(string actorRefKey, string? killerRefKey = null)
    {
        if ((killerRefKey is not null && string.IsNullOrWhiteSpace(killerRefKey)) ||
            FindActor(actorRefKey) is not { State.IsDead: false } actor) return false;

        actor.State = new State { IsDead = true, KillerRefKey = killerRefKey };
        actor.PackageEvaluationPending = false;
        return true;
    }

    public bool ResurrectActor(string actorRefKey)
    {
        if (FindActor(actorRefKey) is not { State.IsDead: true } actor) return false;
        actor.State = new State();
        return true;
    }

    public bool SetPlayerAiDriven(bool aiDriven)
    {
        IsPlayerAiDriven = aiDriven;
        return true;
    }

    public int GetDifficulty() => DifficultySource?.Invoke() ?? Difficulty;

    public void Clear()
    {
        _actors.Clear();
        IsPlayerAiDriven = false;
        Difficulty = 0;
    }

    private Actor? FindActor(string actorRefKey) =>
        string.IsNullOrWhiteSpace(actorRefKey) ? null : _actors.GetValueOrDefault(actorRefKey);

    private bool ChangeDamage(string actorRefKey, string valueName, double delta)
    {
        if (!TryGetActorValue(actorRefKey, valueName, out var entry)) return false;
        var damage = Math.Min(0, entry.DamageDelta + delta);
        var current = entry.BaseValue + entry.PermDelta + entry.TempDelta + damage;
        if (!double.IsFinite(damage) || !double.IsFinite(current)) return false;
        _actors[actorRefKey].Values[valueName] = entry with { DamageDelta = damage, CurrentValue = current };
        return true;
    }
}
