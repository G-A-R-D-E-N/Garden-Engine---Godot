using System;
using System.Collections.Generic;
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

public readonly record struct CombatAttackTunables(float Range, float Damage, float Cooldown, IReadOnlyList<RaceAttack>? Swings = null)
{
    public RangedFalloffProfile? Falloff { get; init; }
    public WeaponInfo? DamageWeapon { get; init; }
}

public readonly record struct CombatTimingTunables(float AlertSeconds, float SearchSeconds, float LoseSeconds);

public readonly record struct CombatFleeTunables(float BelowHealth, float SafeDistance, float MaxSeconds);

public readonly record struct CombatCoverTunables(float SeekSeconds)
{
    public const float DefaultSeekSeconds = 4f;
}

public readonly record struct CombatTunables(CombatAttackTunables Attack, CombatTimingTunables Timing, CombatFleeTunables Flee, CombatCoverTunables Cover)
{
    public float AttackRange => Attack.Range;
    public float AttackDamage => Attack.Damage;
    public float AttackCooldown => Attack.Cooldown;
    public float AlertSeconds => Timing.AlertSeconds;
    public float SearchSeconds => Timing.SearchSeconds;
    public float LoseSeconds => Timing.LoseSeconds;
    public float FleeBelowHealth => Flee.BelowHealth;
    public float FleeSafeDistance => Flee.SafeDistance;
    public float FleeMaxSeconds => Flee.MaxSeconds;
    public float CoverSeekSeconds => Cover.SeekSeconds;

    public static readonly CombatTunables Default = new(
        new CombatAttackTunables(2f, 5f, 1.5f),
        new CombatTimingTunables(3f, 10f, 2f),
        new CombatFleeTunables(0.15f, 20f, 20f),
        new CombatCoverTunables(CombatCoverTunables.DefaultSeekSeconds));
}

public readonly record struct CombatSense(string? Target, bool Hostile, bool Visible, bool Aware, float Distance, float? HealthFraction, bool CanFlee = true, bool CoverAvailable = false, bool Incapacitated = false, CombatMemoryState Memory = CombatMemoryState.Untracked, bool? Flee = null);

public readonly record struct CombatStep(CombatPhase Phase, bool Hit, bool SeekCover = false);

public sealed class NpcCombatBrain
{
    private float _timer;
    private float _unseen;
    private float _heldUnseen;
    private float _cooldown;
    private float _noFlee;
    private float _launchCooldown;
    private float _coverSeekLeft;
    private string? _heldTarget;
    private bool _combatTrack;
    private int _announced;
    private string? _announcedTarget;

    public NpcCombatBrain(CombatTunables tunables)
    {
        Tunables = tunables;
    }

    public CombatTunables Tunables { get; }
    public CombatPhase Phase { get; private set; }
    public string? Target { get; private set; }

    public event Action<CombatPhase, CombatPhase>? PhaseChanged;
    public event Action<string?, int>? CombatStateChanged;
    public event Action<string?, int>? TargetChanged;
    public event Action? TargetLost;

    public bool Engaged => IsEngaged(Phase);

    public static bool IsEngaged(CombatPhase phase) => phase is CombatPhase.Search or CombatPhase.Pursue or CombatPhase.Attack or CombatPhase.Flee;

    public static int ConditionState(CombatPhase phase) => phase == CombatPhase.Search ? 2 : IsEngaged(phase) ? 1 : 0;

    public void Reset(bool announce = true)
    {
        _timer = _unseen = _heldUnseen = _cooldown = _noFlee = _launchCooldown = _coverSeekLeft = 0f;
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

    public Func<double> SwingRoll { get; set; } = Random.Shared.NextDouble;

    public void Announce()
    {
        var state = ConditionState(Phase);
        var sameState = state == _announced;
        if (sameState && (state == 0 || string.Equals(Target, _announcedTarget, StringComparison.Ordinal))) return;
        _announced = state;
        _announcedTarget = Target;
        (sameState ? TargetChanged : CombatStateChanged)?.Invoke(Target, state);
    }

    public void SeekCover(float seconds = -1f)
    {
        float want = seconds >= 0f && float.IsFinite(seconds) ? seconds : Tunables.CoverSeekSeconds;
        if (want > 0f && float.IsFinite(want)) _coverSeekLeft = Math.Max(_coverSeekLeft, want);
    }

    private CombatStep Decide(float dt, in CombatSense sense, IEffectTarget? victim, Func<float, bool>? strike, Func<float, bool>? launch)
    {
        if (!float.IsFinite(dt) || dt < 0f) dt = 0f;
        TickClocks(dt);
        if (sense.Incapacitated) return new(Phase, false);
        TickHeldTarget(dt, sense);
        if (FleeExpired(dt)) return new(Enter(CombatPhase.Idle), false);
        return DecideFight(dt, sense, victim, strike, launch);
    }

    private void TickClocks(float dt)
    {
        _cooldown = Math.Max(0f, _cooldown - dt);
        _noFlee = Math.Max(0f, _noFlee - dt);
        _launchCooldown = Math.Max(0f, _launchCooldown - dt);
        _coverSeekLeft = Math.Max(0f, _coverSeekLeft - dt);
    }

    private bool FleeExpired(float dt)
    {
        if (Phase != CombatPhase.Flee) return false;
        _timer += dt;
        if (_timer < Tunables.FleeMaxSeconds) return false;
        _noFlee = Tunables.FleeMaxSeconds;
        return true;
    }

    private CombatStep DecideFight(float dt, in CombatSense sense, IEffectTarget? victim, Func<float, bool>? strike, Func<float, bool>? launch)
    {
        var wounded = Wounded(sense);
        var fight = sense.Target is not null && sense.Hostile && !(wounded && sense.Distance >= Tunables.FleeSafeDistance);
        if (!fight) return new(Calm(dt, sense), false);
        if (sense.Memory == CombatMemoryState.Dropped) return new(Drop(), false);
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
        var cover = WantCover(sense);
        if (sense.Distance > Tunables.AttackRange) return new(Enter(CombatPhase.Pursue), false, SeekCover: cover);
        Enter(CombatPhase.Attack);
        return new(Phase, TryHitOrLaunch(victim, strike, launch), SeekCover: cover);
    }

    private CombatStep DecideUnseen(float dt, in CombatSense sense)
    {
        bool remembered = sense.Memory != CombatMemoryState.Untracked;
        if (remembered && Phase == CombatPhase.Search) return new(Phase, false);
        if (Phase is not (CombatPhase.Pursue or CombatPhase.Attack)) return new(Calm(dt, sense), false);
        _unseen += dt;
        bool lost = remembered ? sense.Memory == CombatMemoryState.Lost : _unseen >= Tunables.LoseSeconds;
        return new(Enter(lost ? CombatPhase.Search : CombatPhase.Pursue), false);
    }

    private CombatPhase Drop()
    {
        Enter(CombatPhase.Idle);
        _heldTarget = null;
        _heldUnseen = 0f;
        TargetLost?.Invoke();
        return Phase;
    }

    private bool Wounded(in CombatSense sense) =>
        sense.CanFlee && _noFlee <= 0f && (sense.Flee ?? (sense.HealthFraction is { } health && health <= Tunables.FleeBelowHealth));

    public bool WantsCover => _coverSeekLeft > 0f;

    public bool NeedsCoverSense(bool hostile, bool visible) => hostile && visible && _coverSeekLeft > 0f;

    private bool WantCover(in CombatSense sense) => sense.CoverAvailable && _coverSeekLeft > 0f;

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
        if (!fight || IsEngaged(Phase) || _combatTrack || sense.Memory != CombatMemoryState.Untracked) return;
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
        if (Phase is CombatPhase.Pursue or CombatPhase.Attack) return Enter(CombatPhase.Search);
        if (Phase == CombatPhase.Flee) return Enter(CombatPhase.Idle);
        if (Phase == CombatPhase.Search)
        {
            _timer -= dt;
            return _timer <= 0f ? Enter(CombatPhase.Idle) : Phase;
        }
        if (Phase == CombatPhase.Alert)
        {
            _timer = sense.Aware ? Tunables.AlertSeconds : _timer - dt;
            return _timer <= 0f ? Enter(CombatPhase.Idle) : Phase;
        }
        return sense.Aware ? Enter(CombatPhase.Alert) : Phase;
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
        var damage = Tunables.Attack.Swings is { } swings ? Tunables.AttackDamage * RaceAttacks.DamageMult(swings, SwingRoll()) : Tunables.AttackDamage;
        if (strike is not null) return strike(damage);
        return victim.Change(TrackedActorValue.Health, -damage);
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

    // General (CSGD, 12 floats)
    public float GroupOffensiveMult { get; init; } = 1f;
    public float MagicScoreMult { get; init; } = 1f;
    public float ShoutScoreMult { get; init; } = 1f;
    public float UnarmedScoreMult { get; init; } = 1f;
    public float StaffScoreMult { get; init; } = 1f;
    public float AvoidThreatChance { get; init; }
    public float DodgeThreatChance { get; init; }
    public float EvadeThreatChance { get; init; }

    // Melee (CSME, up to 10 floats)
    public float AttackIncapacitatedMult { get; init; } = 1f;
    public float PowerAttackIncapacitatedMult { get; init; } = 1f;
    public float PowerAttackBlockingMult { get; init; } = 1f;
    public float BashMult { get; init; } = 1f;
    public float BashRecoilMult { get; init; } = 1f;
    public float BashAttackMult { get; init; } = 1f;
    public float BashPowerAttackMult { get; init; } = 1f;
    public float SpecialAttackMult { get; init; } = 1f;
    public float BlockWhenStaggeredMult { get; init; } = 1f;
    public float AttackStaggeredMult { get; init; } = 1f;

    // LongRange (CSLR, up to 5 floats; RangeMult is index 4)
    public float StrafeMult { get; init; } = 1f;
    public float AdjustRangeMult { get; init; } = 1f;
    public float CrouchMult { get; init; } = 1f;
    public float WaitMult { get; init; } = 1f;

    // CloseRange (CSCR, 9 floats + ThrowMaxTargets + FlankVariance)
    public float CircleMult { get; init; } = 1f;
    public float FallbackMult { get; init; } = 1f;
    public float FlankDistanceMult { get; init; } = 1f;
    public float StalkTime { get; init; }
    public float ChargeDistance { get; init; }
    public float ThrowProbability { get; init; }
    public float SprintFastProbability { get; init; }
    public float SidestepProbability { get; init; }
    public float DisengageProbability { get; init; }
    public uint ThrowMaxTargets { get; init; }
    public float FlankVariance { get; init; }

    // Flight (CSFL, 8 floats)
    public float HoverChance { get; init; }
    public float DiveBombChance { get; init; }
    public float GroundAttackChance { get; init; }
    public float HoverTime { get; init; }
    public float GroundAttackTime { get; init; }
    public float PerchAttackChance { get; init; }
    public float PerchAttackTime { get; init; }
    public float FlyingAttackChance { get; init; }

    // Scalar subrecords and flags
    public float RangedAccuracyMult { get; init; } = 1f;
    public float CoverSearchDistanceMult { get; init; } = 1f;
    public uint Flags { get; init; }

    public const uint FlagDueling = 0x1u;
    public const uint FlagFlanking = 0x2u;
    public const uint FlagAllowDualWielding = 0x4u;
    public const uint FlagCharge = 0x8u;
    public const uint FlagRetargetAnyTime = 0x10u;

    public bool IsDueling => (Flags & FlagDueling) != 0;
    public bool IsFlanking => (Flags & FlagFlanking) != 0;
    public bool AllowDualWielding => (Flags & FlagAllowDualWielding) != 0;
    public bool AllowsCharging => (Flags & FlagCharge) != 0;
    public bool RetargetAnyTime => (Flags & FlagRetargetAnyTime) != 0;

    // Tactical weights derived from OffensiveMult / DefensiveMult / GroupOffensiveMult (not flee health).
    public float CoverPreference
    {
        get
        {
            float off = Scale(OffensiveMult);
            float def = Scale(DefensiveMult);
            return def / (off + def);
        }
    }

    public float PeekFrequency => Math.Clamp(Scale(OffensiveMult) / Math.Max(0.25f, Scale(WaitMult)), 0.25f, 4f);
    public float ChargeAggression => AllowsCharging ? Scale(OffensiveMult) * 1.25f : Scale(OffensiveMult);
    public float GroupAttackConcurrency => Scale(GroupOffensiveMult);

    public static NpcCombatStyle FromFull(
        IReadOnlyList<float>? general,
        IReadOnlyList<float>? melee,
        IReadOnlyList<float>? longRange,
        IReadOnlyList<float>? closeRange,
        uint throwMaxTargets,
        float flankVariance,
        IReadOnlyList<float>? flight,
        float? rangedAccuracy,
        float? coverSearch,
        uint? flags)
    {
        return new(At(general, 0), At(general, 1), At(general, 3), At(general, 5), At(longRange, 4))
        {
            GroupOffensiveMult = At(general, 2),
            MagicScoreMult = At(general, 4),
            ShoutScoreMult = At(general, 6),
            UnarmedScoreMult = At(general, 7),
            StaffScoreMult = At(general, 8),
            AvoidThreatChance = ChanceAt(general, 9),
            DodgeThreatChance = ChanceAt(general, 10),
            EvadeThreatChance = ChanceAt(general, 11),
            AttackIncapacitatedMult = At(melee, 0),
            PowerAttackIncapacitatedMult = At(melee, 1),
            PowerAttackBlockingMult = At(melee, 2),
            BashMult = At(melee, 3),
            BashRecoilMult = At(melee, 4),
            BashAttackMult = At(melee, 5),
            BashPowerAttackMult = At(melee, 6),
            SpecialAttackMult = At(melee, 7),
            BlockWhenStaggeredMult = At(melee, 8),
            AttackStaggeredMult = At(melee, 9),
            StrafeMult = At(longRange, 0),
            AdjustRangeMult = At(longRange, 1),
            CrouchMult = At(longRange, 2),
            WaitMult = At(longRange, 3),
            CircleMult = At(closeRange, 0),
            FallbackMult = At(closeRange, 1),
            FlankDistanceMult = At(closeRange, 2),
            StalkTime = NonNegAt(closeRange, 3),
            ChargeDistance = NonNegAt(closeRange, 4),
            ThrowProbability = ChanceAt(closeRange, 5),
            SprintFastProbability = ChanceAt(closeRange, 6),
            SidestepProbability = ChanceAt(closeRange, 7),
            DisengageProbability = ChanceAt(closeRange, 8),
            ThrowMaxTargets = throwMaxTargets,
            FlankVariance = float.IsFinite(flankVariance) && flankVariance >= 0f ? flankVariance : 0f,
            HoverChance = ChanceAt(flight, 0),
            DiveBombChance = ChanceAt(flight, 1),
            GroundAttackChance = ChanceAt(flight, 2),
            HoverTime = NonNegAt(flight, 3),
            GroundAttackTime = NonNegAt(flight, 4),
            PerchAttackChance = ChanceAt(flight, 5),
            PerchAttackTime = NonNegAt(flight, 6),
            FlyingAttackChance = ChanceAt(flight, 7),
            RangedAccuracyMult = rangedAccuracy is { } ra && float.IsFinite(ra) && ra >= 0f ? ra : 1f,
            CoverSearchDistanceMult = coverSearch is { } cs && float.IsFinite(cs) && cs >= 0f ? cs : 1f,
            Flags = flags ?? 0u,
        };
    }

    public static NpcCombatStyle From(IReadOnlyList<float>? general, IReadOnlyList<float>? longRange) => new(
        At(general, 0), At(general, 1), At(general, 3), At(general, 5), At(longRange, 4));

    public float ScoreMultiplierFor(WeaponKind kind)
    {
        if (kind == WeaponKind.Ranged) return RangedScoreMult;
        if (kind == WeaponKind.Melee) return MeleeScoreMult;
        return 1f;
    }

    internal static float Scale(float value) => Math.Clamp(value, MinScale, MaxScale);

    private static float At(IReadOnlyList<float>? values, int index) =>
        values is not null && index < values.Count && float.IsFinite(values[index]) && values[index] >= 0f ? values[index] : 1f;

    private static float NonNegAt(IReadOnlyList<float>? values, int index) =>
        values is not null && index < values.Count && float.IsFinite(values[index]) && values[index] >= 0f ? values[index] : 0f;

    private static float ChanceAt(IReadOnlyList<float>? values, int index) =>
        values is not null && index < values.Count && float.IsFinite(values[index]) ? Math.Clamp(values[index], 0f, 1f) : 0f;
}

public static class NpcCombatProfile
{
    public const int Unaggressive = 0;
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

    public static WeaponInfo? PreferredWeapon(
        IEnumerable<WeaponInfo> candidates,
        NpcCombatStyle? style,
        double distanceMeters,
        Func<WeaponInfo, bool>? hasAmmo = null,
        double unitsPerMeter = 100.0)
    {
        WeaponInfo? bestPrimary = null;
        double bestPrimaryScore = double.NegativeInfinity;
        WeaponInfo? bestThrown = null;
        double bestThrownScore = double.NegativeInfinity;
        foreach (var candidate in candidates)
        {
            if (!IsEquippable(candidate.Kind)) continue;
            bool ammoOk = hasAmmo is null || hasAmmo(candidate);
            double score = ScoreWeapon(candidate, style, distanceMeters, ammoOk, unitsPerMeter);
            if (candidate.Kind is WeaponKind.Thrown or WeaponKind.Mine)
            {
                if (score > bestThrownScore)
                {
                    bestThrownScore = score;
                    bestThrown = candidate;
                }
                continue;
            }
            if (score > bestPrimaryScore)
            {
                bestPrimaryScore = score;
                bestPrimary = candidate;
            }
        }
        return bestPrimary ?? bestThrown;
    }

    public static double ScoreWeapon(
        WeaponInfo weapon,
        NpcCombatStyle? style,
        double distanceMeters = -1.0,
        bool hasAmmo = true,
        double unitsPerMeter = 100.0)
    {
        if (!IsEquippable(weapon.Kind)) return double.NegativeInfinity;
        bool ranged = weapon.Kind == WeaponKind.Ranged;
        bool thrown = weapon.Kind is WeaponKind.Thrown or WeaponKind.Mine;
        if (ranged && !hasAmmo) return 0.0;

        double totalDamage = weapon.BaseDamage + weapon.TypedDamage + (ranged ? weapon.AmmoDamage : 0.0);
        double interval = weapon.Scaled(ranged ? weapon.FireSeconds : weapon.AttackSeconds);
        double dps = interval > 0.0 && double.IsFinite(interval) ? Math.Max(0.1, totalDamage) / Math.Max(0.01, interval) : Math.Max(0.1, totalDamage);
        double mult = style is null ? 1.0 : thrown ? Math.Max(0.1, style.ThrowProbability > 0f ? style.ThrowProbability : 0.5f) : style.ScoreMultiplierFor(weapon.Kind);
        double rangeFit = 1.0;
        if (distanceMeters >= 0.0 && double.IsFinite(distanceMeters) && unitsPerMeter > 0.0)
        {
            double effectiveRange = ranged
                ? (weapon.MaxRange > 0 ? weapon.MaxRange / unitsPerMeter : 40.0) * (style is null ? 1.0 : NpcCombatStyle.Scale(style.RangeMult))
                : thrown ? 25.0 : Math.Max(MinAttackRange, weapon.Reach > 0 ? weapon.Reach * 1.5 : 2.0);
            if (distanceMeters > effectiveRange)
                rangeFit = Math.Max(0.15, effectiveRange / Math.Max(0.5, distanceMeters));
            else if (ranged && distanceMeters < 2.0)
                rangeFit = 0.7;
        }
        return dps * mult * rangeFit;
    }

    /* RACE UNWP stands in when no gun or blade is carried. */
    public static WeaponInfo? OrUnarmed(WeaponInfo? carried, WeaponInfo? unarmed) =>
        carried is { Kind: WeaponKind.Melee or WeaponKind.Ranged } || unarmed is null ? carried : unarmed;

    private static bool IsEquippable(WeaponKind kind) =>
        kind is WeaponKind.Melee or WeaponKind.Ranged or WeaponKind.Thrown or WeaponKind.Mine;

    private static WeaponInfo Prefer(WeaponInfo first, WeaponInfo candidate, NpcCombatStyle style)
    {
        var ranged = first.Kind == WeaponKind.Ranged ? first : candidate;
        var melee = first.Kind == WeaponKind.Ranged ? candidate : first;
        if (ranged.Kind != WeaponKind.Ranged || melee.Kind == WeaponKind.Ranged) return first;
        return style.RangedScoreMult > style.MeleeScoreMult ? ranged : style.MeleeScoreMult > style.RangedScoreMult ? melee : first;
    }

    public static CombatTunables From(CombatTunables baseline, WeaponInfo? weapon, double combatDistance, double unitsPerMeter, int? confidence, NpcCombatStyle? style = null, WeaponInfo? recorded = null)
    {
        var tunables = baseline;
        if (weapon is { } w && IsEquippable(w.Kind))
            tunables = ApplyWeapon(tunables, w, combatDistance, unitsPerMeter, recorded ?? w);
        tunables = ApplyConfidence(tunables, confidence);
        if (style is not null) tunables = ApplyStyle(tunables, style, weapon);
        return tunables;
    }

    private static CombatTunables ApplyWeapon(CombatTunables tunables, WeaponInfo w, double combatDistance, double unitsPerMeter, WeaponInfo recorded)
    {
        bool ranged = w.Kind == WeaponKind.Ranged;
        bool thrown = w.Kind is WeaponKind.Thrown or WeaponKind.Mine;
        double? range = thrown ? null : ranged ? w.MaxRange / unitsPerMeter : WeaponReach.Meters(w.Reach, combatDistance, unitsPerMeter);
        double Total(WeaponInfo info) => info.BaseDamage + info.TypedDamage + (ranged ? info.AmmoDamage : 0);
        var damage = Total(w);
        double cooldown = w.Scaled(ranged ? w.FireSeconds : w.AttackSeconds);
        return tunables with
        {
            Attack = new CombatAttackTunables(
                thrown ? tunables.AttackRange : Math.Max(MinAttackRange, Pick(range, tunables.AttackRange)),
                damage <= 0 && Total(recorded) > 0 ? 0 : Pick(damage, tunables.AttackDamage),
                Pick(cooldown, tunables.AttackCooldown)) { DamageWeapon = damage > 0 ? w : null },
        };
    }

    private static CombatTunables ApplyConfidence(CombatTunables tunables, int? confidence)
    {
        if (confidence == Foolhardy) return tunables with { Flee = tunables.Flee with { BelowHealth = 0f } };
        if (confidence == Cowardly)
            return tunables with { Flee = tunables.Flee with { BelowHealth = Math.Min(1f, tunables.FleeBelowHealth * CowardlyFleeFactor) } };
        return tunables;
    }

    private static CombatTunables ApplyStyle(CombatTunables tunables, NpcCombatStyle style, WeaponInfo? weapon)
    {
        // DefensiveMult drives tactical posture (cover preference / peek frequency), NOT flee health threshold (which belongs to Confidence).
        var result = tunables with
        {
            Attack = tunables.Attack with { Cooldown = tunables.AttackCooldown / NpcCombatStyle.Scale(style.OffensiveMult) },
        };
        if (weapon is { Kind: WeaponKind.Ranged })
        {
            float range = Math.Max(MinAttackRange, result.AttackRange * NpcCombatStyle.Scale(style.RangeMult));
            result = result with { Attack = result.Attack with { Range = range } };
        }
        return result;
    }

    private static float Pick(double? value, float fallback) =>
        value is { } d && double.IsFinite(d) && d > 0 && d <= float.MaxValue ? (float)d : fallback;
}
