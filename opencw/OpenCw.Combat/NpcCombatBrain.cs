using System;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth;

public enum CombatPhase
{
    Idle,
    Alert,
    Search,
    Pursue,
    Attack,
    Flee,
}

public readonly record struct CombatTunables(float AttackRange, float AttackDamage, float AttackCooldown, float AlertSeconds, float SearchSeconds, float LoseSeconds, float FleeBelowHealth, float FleeSafeDistance, float FleeMaxSeconds)
{
    public static readonly CombatTunables Default = new(2f, 5f, 1.5f, 3f, 10f, 2f, 0.15f, 20f, 20f);
}

public readonly record struct CombatSense(string? Target, bool Hostile, bool Visible, bool Aware, float Distance, float? HealthFraction, bool CanFlee = true);

public readonly record struct CombatStep(CombatPhase Phase, bool Hit);

public sealed class NpcCombatBrain(CombatTunables tunables)
{
    private float _timer;
    private float _unseen;
    private float _heldUnseen;
    private float _cooldown;
    private float _noFlee;
    private string? _heldTarget;
    private bool _combatTrack;

    public CombatTunables Tunables { get; } = tunables;
    public CombatPhase Phase { get; private set; }
    public string? Target { get; private set; }

    public event Action<CombatPhase, CombatPhase>? PhaseChanged;
    public event Action? TargetLost;

    public bool Engaged => IsEngaged(Phase);

    public static bool IsEngaged(CombatPhase phase) => phase is CombatPhase.Search or CombatPhase.Pursue or CombatPhase.Attack or CombatPhase.Flee;

    public void Reset()
    {
        _timer = _unseen = _heldUnseen = _cooldown = _noFlee = 0f;
        _heldTarget = null;
        _combatTrack = false;
        Enter(CombatPhase.Idle);
    }

    public CombatStep Step(float dt, in CombatSense sense, IEffectTarget? victim, Func<float, bool>? strike = null)
    {
        if (!float.IsFinite(dt) || dt < 0f) dt = 0f;
        _cooldown = Math.Max(0f, _cooldown - dt);
        _noFlee = Math.Max(0f, _noFlee - dt);
        TickHeldTarget(dt, sense);
        if (Phase == CombatPhase.Flee)
        {
            _timer += dt;
            if (_timer >= Tunables.FleeMaxSeconds)
            {
                _noFlee = Tunables.FleeMaxSeconds;
                return new(Enter(CombatPhase.Idle), false);
            }
        }
        bool wounded = sense.CanFlee && _noFlee <= 0f && sense.HealthFraction is { } health && health <= Tunables.FleeBelowHealth;
        bool fight = sense.Target is not null && sense.Hostile && !(wounded && sense.Distance >= Tunables.FleeSafeDistance);
        if (fight && sense.Visible)
        {
            _unseen = 0f;
            _heldUnseen = 0f;
            _heldTarget = sense.Target;
            Target = sense.Target;
            _combatTrack = true;
            if (wounded) return new(Enter(CombatPhase.Flee), false);
            if (sense.Distance > Tunables.AttackRange) return new(Enter(CombatPhase.Pursue), false);
            Enter(CombatPhase.Attack);
            return new(Phase, TryHit(victim, strike));
        }
        if (fight && Phase == CombatPhase.Flee) return new(Phase, false);
        if (fight && Phase is CombatPhase.Pursue or CombatPhase.Attack)
        {
            _unseen += dt;
            return new(_unseen >= Tunables.LoseSeconds ? Enter(CombatPhase.Search) : Enter(CombatPhase.Pursue), false);
        }
        return new(Calm(dt, sense), false);
    }

    private void TickHeldTarget(float dt, in CombatSense sense)
    {
        bool fight = sense.Target is not null && sense.Hostile;
        if (fight && sense.Visible)
        {
            _heldTarget = sense.Target;
            _heldUnseen = 0f;
            return;
        }
        if (sense.Target is null)
        {
            _heldTarget = null;
            _heldUnseen = 0f;
            return;
        }
        if (!fight || IsEngaged(Phase) || _combatTrack) return;
        _heldTarget ??= sense.Target;
        if (!string.Equals(_heldTarget, sense.Target, StringComparison.Ordinal)) return;
        _heldUnseen += dt;
        if (_heldUnseen < Tunables.LoseSeconds + Tunables.SearchSeconds) return;
        _heldTarget = null;
        _heldUnseen = 0f;
        TargetLost?.Invoke();
    }

    private CombatPhase Calm(float dt, in CombatSense sense)
    {
        switch (Phase)
        {
            case CombatPhase.Pursue or CombatPhase.Attack:
                return Enter(CombatPhase.Search);
            case CombatPhase.Flee:
                return Enter(CombatPhase.Idle);
            case CombatPhase.Search:
                _timer -= dt;
                return _timer <= 0f ? Enter(CombatPhase.Idle) : Phase;
            case CombatPhase.Alert:
                _timer = sense.Aware ? Tunables.AlertSeconds : _timer - dt;
                return _timer <= 0f ? Enter(CombatPhase.Idle) : Phase;
            default:
                return sense.Aware ? Enter(CombatPhase.Alert) : Phase;
        }
    }

    private bool TryHit(IEffectTarget? victim, Func<float, bool>? strike)
    {
        if (_cooldown > 0f || victim is null || victim.IsDead) return false;
        _cooldown = Tunables.AttackCooldown;
        if (strike is not null) return strike(Tunables.AttackDamage);
        return victim.Change(VitalsEffects.HealthValue, -Tunables.AttackDamage);
    }

    private CombatPhase Enter(CombatPhase next)
    {
        if (next == Phase) return Phase;
        var previous = Phase;
        Phase = next;
        _timer = next == CombatPhase.Search ? Tunables.SearchSeconds : next == CombatPhase.Alert ? Tunables.AlertSeconds : 0f;
        if (next == CombatPhase.Idle)
        {
            Target = null;
            if (IsEngaged(previous)) _combatTrack = false;
        }
        PhaseChanged?.Invoke(previous, next);
        return next;
    }
}

public static class NpcCombatProfile
{
    public const int Cowardly = 0;
    public const int Foolhardy = 4;
    public const float MinAttackRange = 0.5f;
    public const float CowardlyFleeFactor = 2f;

    public static CombatTunables From(CombatTunables baseline, WeaponInfo? weapon, double combatDistance, double unitsPerMeter, int? confidence)
    {
        var tunables = baseline;
        if (weapon is { Kind: WeaponKind.Melee or WeaponKind.Ranged } w)
        {
            bool ranged = w.Kind == WeaponKind.Ranged;
            double? range = ranged ? w.MaxRange / unitsPerMeter : WeaponReach.Meters(w.Reach, combatDistance, unitsPerMeter);
            double damage = (w.BaseDamage + (ranged ? w.AmmoDamage : 0)) * (ranged ? w.Pellets : 1);
            double cooldown = w.Scaled(ranged ? w.FireSeconds : w.AttackSeconds);
            tunables = tunables with
            {
                AttackRange = Math.Max(MinAttackRange, Pick(range, tunables.AttackRange)),
                AttackDamage = Pick(damage, tunables.AttackDamage),
                AttackCooldown = Pick(cooldown, tunables.AttackCooldown),
            };
        }
        if (confidence == Foolhardy) tunables = tunables with { FleeBelowHealth = 0f };
        else if (confidence == Cowardly) tunables = tunables with { FleeBelowHealth = Math.Min(1f, tunables.FleeBelowHealth * CowardlyFleeFactor) };
        return tunables;
    }

    private static float Pick(double? value, float fallback) =>
        value is { } d && double.IsFinite(d) && d > 0 && d <= float.MaxValue ? (float)d : fallback;
}
