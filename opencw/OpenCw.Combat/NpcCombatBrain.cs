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

public readonly record struct CombatSense(string? Target, bool Hostile, bool Visible, bool Aware, float Distance, float? HealthFraction, bool CanFlee = true, bool Incapacitated = false);

public readonly record struct CombatStep(CombatPhase Phase, bool Hit);

public sealed class NpcCombatBrain
{
    public NpcCombatBrain(CombatTunables tunables)
    {
        Tunables = tunables;
    }
    private float _timer;
    private float _unseen;
    private float _heldUnseen;
    private float _cooldown;
    private float _noFlee;
    private float _launchCooldown;
    private string? _heldTarget;
    private bool _combatTrack;
    private int _announced;

    public CombatTunables Tunables { get; }
    public CombatPhase Phase { get; private set; }
    public string? Target { get; private set; }

    public event Action<CombatPhase, CombatPhase>? PhaseChanged;
    public event Action<string?, int>? CombatStateChanged;
    public event Action? TargetLost;

    public bool Engaged => IsEngaged(Phase);

    public static bool IsEngaged(CombatPhase phase) => phase is CombatPhase.Search or CombatPhase.Pursue or CombatPhase.Attack or CombatPhase.Flee;

    public static int ConditionState(CombatPhase phase) => phase == CombatPhase.Search ? 2 : IsEngaged(phase) ? 1 : 0;

    public void Reset(bool announce = true)
    {
        _timer = _unseen = _heldUnseen = _cooldown = _noFlee = _launchCooldown = 0f;
        _heldTarget = null;
        _combatTrack = false;
        Enter(CombatPhase.Idle);
        if (announce) Announce();
    }

    public void Engage(string target)
    {
        _unseen = _heldUnseen = 0f;
        _heldTarget = Target = target;
        _combatTrack = true;
        Enter(CombatPhase.Pursue);
        Announce();
    }

    public void Resume(string target)
    {
        if (_announced == 0) return;
        _heldTarget = Target = target;
        _combatTrack = true;
        Enter(_announced == 2 ? CombatPhase.Search : CombatPhase.Pursue);
    }

    public CombatStep Step(float dt, in CombatSense sense, IEffectTarget? victim, Func<float, bool>? strike = null) =>
        Step(dt, sense, victim, strike, null);

    public CombatStep Step(float dt, in CombatSense sense, IEffectTarget? victim, Func<float, bool>? strike, Func<float, bool>? launch)
    {
        var step = Decide(dt, sense, victim, strike, launch);
        Announce();
        return step;
    }

    public void Announce()
    {
        var state = ConditionState(Phase);
        if (state == _announced) return;
        _announced = state;
        CombatStateChanged?.Invoke(Target, state);
    }

    private CombatStep Decide(float dt, in CombatSense sense, IEffectTarget? victim, Func<float, bool>? strike, Func<float, bool>? launch)
    {
        if (!float.IsFinite(dt) || dt < 0f) dt = 0f;
        _cooldown = Math.Max(0f, _cooldown - dt);
        _noFlee = Math.Max(0f, _noFlee - dt);
        _launchCooldown = Math.Max(0f, _launchCooldown - dt);
        if (sense.Incapacitated) return new(Phase, false);
        TickHeldTarget(dt, sense);
        if (FleeExpired(dt)) return new(Enter(CombatPhase.Idle), false);
        return DecideFight(dt, sense, victim, strike, launch);
    }

    private bool FleeExpired(float dt)
    {
        if (Phase != CombatPhase.Flee) return false;
        _timer += dt;
        if (_timer < Tunables.FleeMaxSeconds) return false;
        _noFlee = Tunables.FleeMaxSeconds;
        return true;
    }

    private bool Wounded(in CombatSense sense) =>
        sense.CanFlee && _noFlee <= 0f && sense.HealthFraction is { } health && health <= Tunables.FleeBelowHealth;

    private CombatStep DecideFight(float dt, in CombatSense sense, IEffectTarget? victim, Func<float, bool>? strike, Func<float, bool>? launch)
    {
        var wounded = Wounded(sense);
        var fight = sense.Target is not null && sense.Hostile && !(wounded && sense.Distance >= Tunables.FleeSafeDistance);
        if (!fight) return new(Calm(dt, sense), false);
        if (sense.Visible) return DecideVisible(sense, wounded, victim, strike, launch);
        if (Phase == CombatPhase.Flee) return new(Phase, false);
        return DecideUnseen(dt, sense);
    }

    private CombatStep DecideVisible(in CombatSense sense, bool wounded, IEffectTarget? victim, Func<float, bool>? strike, Func<float, bool>? launch)
    {
        _unseen = 0f;
        _heldUnseen = 0f;
        _heldTarget = sense.Target;
        Target = sense.Target;
        _combatTrack = true;
        if (wounded) return new(Enter(CombatPhase.Flee), false);
        if (sense.Distance > Tunables.AttackRange) return new(Enter(CombatPhase.Pursue), false);
        Enter(CombatPhase.Attack);
        return new(Phase, TryHitOrLaunch(victim, strike, launch));
    }

    private CombatStep DecideUnseen(float dt, in CombatSense sense)
    {
        if (Phase is not (CombatPhase.Pursue or CombatPhase.Attack)) return new(Calm(dt, sense), false);
        _unseen += dt;
        return new(_unseen >= Tunables.LoseSeconds ? Enter(CombatPhase.Search) : Enter(CombatPhase.Pursue), false);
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

    private bool TryHitOrLaunch(IEffectTarget? victim, Func<float, bool>? strike, Func<float, bool>? launch)
    {
        if (launch is not null)
        {
            if (_launchCooldown > 0f) return false;
            _launchCooldown = Tunables.AttackCooldown;
            return launch(Tunables.AttackDamage);
        }
        return TryHit(victim, strike);
    }

    private bool TryHit(IEffectTarget? victim, Func<float, bool>? strike)
    {
        if (_cooldown > 0f || victim is null || victim.IsDead) return false;
        _cooldown = Tunables.AttackCooldown;
        if (strike is not null) return strike(Tunables.AttackDamage);
        return victim.Change(TrackedActorValue.Health, -Tunables.AttackDamage);
    }

    public bool TryLaunchNow(float dt, Func<float, bool>? launch)
    {
        if (launch is null) return false;
        AdvanceLaunchCooldown(dt);
        if (_launchCooldown > 0f) return false;
        _launchCooldown = Tunables.AttackCooldown;
        return launch(Tunables.AttackDamage);
    }

    private void AdvanceLaunchCooldown(float dt)
    {
        if (!float.IsFinite(dt) || dt < 0f) dt = 0f;
        _launchCooldown = Math.Max(0f, _launchCooldown - dt);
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

public sealed record NpcCombatStyle(float OffensiveMult, float DefensiveMult, float MeleeScoreMult, float RangedScoreMult, float RangeMult)
{
    private const float MinScale = 0.25f;
    private const float MaxScale = 4f;

    public static NpcCombatStyle From(IReadOnlyList<float>? general, IReadOnlyList<float>? longRange) => new(
        At(general, 0), At(general, 1), At(general, 3), At(general, 5), At(longRange, 4));

    internal static float Scale(float value) => Math.Clamp(value, MinScale, MaxScale);

    private static float At(IReadOnlyList<float>? values, int index) =>
        values is not null && index < values.Count && float.IsFinite(values[index]) && values[index] >= 0f ? values[index] : 1f;
}

public static class NpcCombatProfile
{
    public const int Cowardly = 0;
    public const int Foolhardy = 4;
    public const float MinAttackRange = 0.5f;
    public const float CowardlyFleeFactor = 2f;

    public static WeaponInfo? PreferredWeapon(IEnumerable<WeaponInfo> candidates, NpcCombatStyle? style)
    {
        WeaponInfo? primary = null;
        WeaponInfo? thrown = null;
        foreach (var candidate in candidates)
        {
            if (!IsEquippable(candidate.Kind)) continue;
            if (candidate.Kind is WeaponKind.Thrown or WeaponKind.Mine)
            {
                thrown ??= candidate;
                continue;
            }
            if (primary is null)
            {
                primary = candidate;
                if (style is null) return primary;
                continue;
            }
            if (primary.Kind == candidate.Kind) continue;
            primary = Prefer(primary, candidate, style);
        }
        return primary ?? thrown;
    }

    private static bool IsEquippable(WeaponKind kind) =>
        kind is WeaponKind.Melee or WeaponKind.Ranged or WeaponKind.Thrown or WeaponKind.Mine;

    private static WeaponInfo Prefer(WeaponInfo first, WeaponInfo candidate, NpcCombatStyle style)
    {
        var ranged = first.Kind == WeaponKind.Ranged ? first : candidate;
        var melee = first.Kind == WeaponKind.Ranged ? candidate : first;
        if (ranged.Kind != WeaponKind.Ranged || melee.Kind == WeaponKind.Ranged) return first;
        return style.RangedScoreMult > style.MeleeScoreMult ? ranged : style.MeleeScoreMult > style.RangedScoreMult ? melee : first;
    }

    public static CombatTunables From(CombatTunables baseline, WeaponInfo? weapon, double combatDistance, double unitsPerMeter, int? confidence, NpcCombatStyle? style = null)
    {
        var tunables = baseline;
        if (weapon is { } w && IsEquippable(w.Kind))
        {
            bool ranged = w.Kind == WeaponKind.Ranged;
            bool thrown = w.Kind is WeaponKind.Thrown or WeaponKind.Mine;
            double? range = thrown ? null : ranged ? w.MaxRange / unitsPerMeter : WeaponReach.Meters(w.Reach, combatDistance, unitsPerMeter);
            double damage = (w.BaseDamage + (ranged ? w.AmmoDamage : 0)) * (ranged ? w.Pellets : 1);
            double cooldown = w.Scaled(ranged ? w.FireSeconds : w.AttackSeconds);
            tunables = tunables with
            {
                AttackRange = thrown ? tunables.AttackRange : Math.Max(MinAttackRange, Pick(range, tunables.AttackRange)),
                AttackDamage = Pick(damage, tunables.AttackDamage),
                AttackCooldown = Pick(cooldown, tunables.AttackCooldown),
            };
        }
        if (confidence == Foolhardy) tunables = tunables with { FleeBelowHealth = 0f };
        else if (confidence == Cowardly) tunables = tunables with { FleeBelowHealth = Math.Min(1f, tunables.FleeBelowHealth * CowardlyFleeFactor) };
        if (style is not null)
        {
            tunables = tunables with
            {
                AttackCooldown = tunables.AttackCooldown / NpcCombatStyle.Scale(style.OffensiveMult),
                FleeBelowHealth = Math.Min(1f, tunables.FleeBelowHealth * NpcCombatStyle.Scale(style.DefensiveMult)),
            };
            if (weapon is { Kind: WeaponKind.Ranged })
                tunables = tunables with { AttackRange = Math.Max(MinAttackRange, tunables.AttackRange * NpcCombatStyle.Scale(style.RangeMult)) };
        }
        return tunables;
    }

    private static float Pick(double? value, float fallback) =>
        value is { } d && double.IsFinite(d) && d > 0 && d <= float.MaxValue ? (float)d : fallback;
}
