using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public readonly record struct DerivedActorValueConfig(
    double HealthBase = 80,
    double HealthPerEndurance = 5,
    double HealthPerLevelBase = 2.5,
    double HealthPerLevelPerEndurance = 0.5,
    double ActionPointsBase = 60,
    double ActionPointsPerAgility = 10,
    double CarryWeightBase = 200,
    double CarryWeightPerStrength = 10)
{
    public static DerivedActorValueConfig Default { get; } = new(80, 5, 2.5, 0.5, 60, 10, 200, 10);

    public double MaxHealthFor(double endurance, int level) =>
        HealthBase + HealthPerEndurance * endurance + (HealthPerLevelBase + HealthPerLevelPerEndurance * endurance) * (Math.Max(1, level) - 1);

    public double MaxActionPointsFor(double agility) =>
        ActionPointsBase + ActionPointsPerAgility * agility;

    public double CarryWeightFor(double strength) =>
        CarryWeightBase + CarryWeightPerStrength * strength;
}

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
        public int? Level { get; set; }
        public bool PackageEvaluationPending { get; set; }
        public Dictionary<string, ActorValueEntry> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, Actor> _actors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _valueAliases = new(StringComparer.OrdinalIgnoreCase);

    public DerivedActorValueConfig DerivedConfig { get; set; } = DerivedActorValueConfig.Default;
    public event Action<string, string>? ActorValueChanged;

    public void RegisterActorValueAlias(string aliasKey, string canonicalName)
    {
        if (!string.IsNullOrWhiteSpace(aliasKey) && !string.IsNullOrWhiteSpace(canonicalName))
            _valueAliases[aliasKey] = canonicalName;
    }

    public bool SetActorLevel(string actorRefKey, int level)
    {
        if (level < 1 || FindActor(actorRefKey) is not { } actor) return false;
        if (actor.Level == level) return true;
        actor.Level = level;
        RecomputeDerivedFrom(actorRefKey, actor, "Level");
        return true;
    }

    public bool TryGetDerivedLevel(string actorRefKey, out int level)
    {
        if (FindActor(actorRefKey) is { Level: { } known })
        {
            level = known;
            return true;
        }
        level = 0;
        return false;
    }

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
        if (string.IsNullOrWhiteSpace(valueName) || FindActor(actorRefKey) is not { } actor) return false;
        return actor.Values.TryGetValue(ResolveEntryKey(actor, valueName), out entry);
    }

    public bool SetActorValue(string actorRefKey, string valueName, double value)
    {
        if (string.IsNullOrWhiteSpace(valueName) || !double.IsFinite(value) ||
            FindActor(actorRefKey) is not { } actor) return false;
        var key = ResolveEntryKey(actor, valueName);
        if (actor.Values.TryGetValue(key, out var existing))
        {
            var current = value + existing.PermDelta + existing.TempDelta + existing.DamageDelta;
            if (!double.IsFinite(current)) return false;
            actor.Values[key] = existing with { BaseValue = value, CurrentValue = current };
        }
        else
        {
            actor.Values[key] = new ActorValueEntry(key, value, value, 0, 0, 0);
        }
        ActorValueChanged?.Invoke(actorRefKey, key);
        RecomputeDerivedFrom(actorRefKey, actor, key);
        return true;
    }

    public bool DamageActorValue(string actorRefKey, string valueName, double delta) =>
        double.IsFinite(delta) && delta >= 0 && ChangeDamage(actorRefKey, valueName, -delta);

    public bool RestoreActorValue(string actorRefKey, string valueName, double delta) =>
        double.IsFinite(delta) && delta >= 0 && ChangeDamage(actorRefKey, valueName, delta);

    public bool ModifyActorValue(string actorRefKey, string valueName, ActorValueModifierKind modifier, double delta)
    {
        if (!double.IsFinite(delta) || !Enum.IsDefined(modifier) || string.IsNullOrWhiteSpace(valueName) ||
            FindActor(actorRefKey) is not { } actor) return false;
        var key = ResolveEntryKey(actor, valueName);
        if (!actor.Values.TryGetValue(key, out var entry)) return false;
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
        actor.Values[key] = updated with { CurrentValue = current };
        ActorValueChanged?.Invoke(actorRefKey, key);
        RecomputeDerivedFrom(actorRefKey, actor, key);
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
        _valueAliases.Clear();
        IsPlayerAiDriven = false;
        Difficulty = 0;
    }

    private Actor? FindActor(string actorRefKey) =>
        string.IsNullOrWhiteSpace(actorRefKey) ? null : _actors.GetValueOrDefault(actorRefKey);

    private bool ChangeDamage(string actorRefKey, string valueName, double delta)
    {
        if (string.IsNullOrWhiteSpace(valueName) || FindActor(actorRefKey) is not { } actor) return false;
        var key = ResolveEntryKey(actor, valueName);
        if (!actor.Values.TryGetValue(key, out var entry)) return false;
        var damage = Math.Min(0, entry.DamageDelta + delta);
        var current = entry.BaseValue + entry.PermDelta + entry.TempDelta + damage;
        if (!double.IsFinite(damage) || !double.IsFinite(current)) return false;
        actor.Values[key] = entry with { DamageDelta = damage, CurrentValue = current };
        ActorValueChanged?.Invoke(actorRefKey, key);
        RecomputeDerivedFrom(actorRefKey, actor, key);
        return true;
    }

    private string CanonicalValueName(string valueName) =>
        _valueAliases.TryGetValue(valueName, out var mapped) ? mapped : valueName;

    private string ResolveEntryKey(Actor actor, string valueName)
    {
        if (actor.Values.ContainsKey(valueName)) return valueName;
        var canonical = CanonicalValueName(valueName);
        var stored = ResolveStoredKey(actor, canonical);
        return actor.Values.ContainsKey(stored) ? stored : valueName;
    }

    private string ResolveStoredKey(Actor actor, string canonicalName)
    {
        if (actor.Values.ContainsKey(canonicalName)) return canonicalName;
        foreach (var pair in _valueAliases)
            if (string.Equals(pair.Value, canonicalName, StringComparison.OrdinalIgnoreCase) && actor.Values.ContainsKey(pair.Key))
                return pair.Key;
        return canonicalName;
    }

    private bool TryReadCanonical(Actor actor, string canonicalName, out double current)
    {
        var key = ResolveStoredKey(actor, canonicalName);
        if (actor.Values.TryGetValue(key, out var entry) && double.IsFinite(entry.CurrentValue))
        {
            current = entry.CurrentValue;
            return true;
        }
        current = 0;
        return false;
    }

    private void RecomputeDerivedFrom(string actorRefKey, Actor actor, string changedValueName)
    {
        var canonical = CanonicalValueName(changedValueName);
        if (string.Equals(canonical, "Endurance", StringComparison.OrdinalIgnoreCase)
            || string.Equals(canonical, "Level", StringComparison.OrdinalIgnoreCase))
        {
            if (TryReadCanonical(actor, "Endurance", out var endurance))
                UpdateDerivedBase(actorRefKey, actor, "Health", DerivedConfig.MaxHealthFor(Math.Max(0, endurance), actor.Level ?? 1));
        }
        else if (string.Equals(canonical, "Agility", StringComparison.OrdinalIgnoreCase))
        {
            if (TryReadCanonical(actor, "Agility", out var agility))
                UpdateDerivedBase(actorRefKey, actor, "ActionPoints", DerivedConfig.MaxActionPointsFor(Math.Max(0, agility)));
        }
        else if (string.Equals(canonical, "Strength", StringComparison.OrdinalIgnoreCase))
        {
            if (TryReadCanonical(actor, "Strength", out var strength))
                UpdateDerivedBase(actorRefKey, actor, "CarryWeight", DerivedConfig.CarryWeightFor(Math.Max(0, strength)));
        }
    }

    private void UpdateDerivedBase(string actorRefKey, Actor actor, string derivedCanonical, double newBase)
    {
        if (!double.IsFinite(newBase) || newBase < 0) return;
        var key = ResolveStoredKey(actor, derivedCanonical);
        if (actor.Values.TryGetValue(key, out var existing))
        {
            var current = newBase + existing.PermDelta + existing.TempDelta + existing.DamageDelta;
            if (!double.IsFinite(current)) return;
            actor.Values[key] = existing with { BaseValue = newBase, CurrentValue = current };
        }
        else
        {
            actor.Values[key] = new ActorValueEntry(key, newBase, newBase, 0, 0, 0);
        }
        ActorValueChanged?.Invoke(actorRefKey, key);
    }
}
