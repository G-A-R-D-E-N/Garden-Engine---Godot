namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Interaction;
using global::OpenCommonwealth.Services.Ui.Character;
using global::OpenCommonwealth.Services.Ui.Trade;

public readonly record struct WeaponControllerSettings(PlayerItems Store, double DrawSeconds = 0, double SheatheSeconds = 0, IObjectModRecords? Mods = null);

public sealed class WeaponController
{
    private readonly PlayerItems _store;
    private readonly double _drawSeconds;
    private readonly double _sheatheSeconds;
    private readonly IObjectModRecords? _mods;
    private double _timer;
    private bool _pendingDraw;
    private WeaponInfo? _unmodded;
    private List<WeaponAnimEvent> _reloadEvents = [];
    private List<WeaponAnimEvent> _pendingReloadEvents = [];
    private double _reloadElapsed;
    private double _reloadDuration;

    public bool SetReloadEvents(IReadOnlyList<WeaponAnimEvent> events, double durationSeconds)
    {
        var filtered = FilterReloadEvents(events);
        bool changed = !SameReloadEvents(_reloadEvents, filtered) || _reloadDuration != durationSeconds;
        if (!changed) return false;
        _reloadEvents = filtered;
        _reloadDuration = durationSeconds;
        if (State != WeaponState.Reloading)
        {
            _pendingReloadEvents = _reloadEvents.Count == 0 ? [] : [.. _reloadEvents];
            return true;
        }
        _pendingReloadEvents = _reloadEvents.Where(e => e.AtSeconds > _reloadElapsed).ToList();
        if (durationSeconds > 0.0 && double.IsFinite(durationSeconds))
        {
            double remaining = durationSeconds - _reloadElapsed;
            if (remaining <= 0.0)
            {
                _timer = 0.0;
                RaiseDueReloadEvents();
                FinishReload();
            }
            else _timer = remaining;
        }
        return true;
    }

    public bool HasSyncedReloadEvents(IReadOnlyList<WeaponAnimEvent> events, double durationSeconds) =>
        _reloadDuration == durationSeconds && SameReloadEvents(_reloadEvents, FilterReloadEvents(events));

    private static List<WeaponAnimEvent> FilterReloadEvents(IReadOnlyList<WeaponAnimEvent> events) =>
        events.Where(e => e.Phase is WeaponAnimPhase.MagIn or WeaponAnimPhase.Bolt).ToList();

    private static bool SameReloadEvents(List<WeaponAnimEvent> left, List<WeaponAnimEvent> right)
    {
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
            if (left[i].Phase != right[i].Phase || left[i].AtSeconds != right[i].AtSeconds) return false;
        return true;
    }

    public WeaponController(WeaponControllerSettings settings)
    {
        _store = settings.Store ?? throw new ArgumentNullException(nameof(settings));
        _drawSeconds = settings.DrawSeconds;
        _sheatheSeconds = settings.SheatheSeconds;
        _mods = settings.Mods;
    }

    public WeaponController(PlayerItems store, double drawSeconds = 0, double sheatheSeconds = 0, IObjectModRecords? mods = null)
        : this(new WeaponControllerSettings(store, drawSeconds, sheatheSeconds, mods))
    {
    }

    public string? WeaponKey { get; private set; }
    public WeaponInfo? Weapon { get; private set; }
    public ItemState Item { get; private set; } = ItemState.Plain;
    public WeaponState State { get; private set; }
    public int Clip { get; private set; }

    public event Action<WeaponAttack>? Attacked;

    public event Action<WeaponAnimEvent>? AnimPhase;

    public Func<AttackKind, bool> Performs { get; set; } = _ => true;

    public Func<WeaponAttack, bool>? ThrowableGate { get; set; }

    public ItemState? LastConsumedThrowableItem { get; private set; }

    private string? _lastThrowableKey;

    private bool _powerSwingFired;

    private PerkEntryPointEvaluator? _perks;

    public PerkEntryPointEvaluator? Perks
    {
        get => _perks;
        set
        {
            _perks = value;
            if (value is not null) value.WeaponFacts = () => Weapon is { } held ? new WeaponConditionFacts(WeaponKey, held.Links.Keywords) : null;
        }
    }

    public bool IsSneaking { get; set; }
    public bool IsSprinting { get; set; }

    public MeleeCombatSettings? MeleeSettings { get; set; }

    internal MeleeCombatSettings EffectiveMeleeSettings => MeleeSettings ?? MeleeCombatSettings.Default;
    public Func<double>? ActionPointsProvider { get; set; }
    public Func<double?>? BashFactor { get; set; }
    public Action<double>? ActionPointsSpender { get; set; }
    public Func<bool>? AttackerUndetectedProvider { get; set; }
    public double PowerAttackHeldSeconds { get; private set; }
    public bool IsBlocking { get; private set; }

    public double PowerAttackChargeSeconds => Weapon is { } heldWeapon
        ? MeleeCombat.PowerAttackChargeSeconds(heldWeapon.Scaled(heldWeapon.AttackSeconds))
        : 0d;

    public bool TryPowerAttack() => PowerAttackChargeSeconds > 0 && PowerAttackHeldSeconds >= PowerAttackChargeSeconds;

    public bool CanAffordPowerAttack()
    {
        if (Weapon is not { } w)
        {
            return false;
        }
        var cost = PowerAttackApCost(w);
        var points = ActionPointsProvider?.Invoke() ?? double.PositiveInfinity;
        return !double.IsFinite(points) || points >= cost;
    }

    public double PowerAttackApCost(WeaponInfo w)
    {
        var settings = EffectiveMeleeSettings;
        Func<double, double>? perk = Perks is { } perks ? cost => perks.PowerAttackActionPoints("Player", cost) : null;
        if (settings.Attack.HasDrainFormula)
        {
            return MeleeCombat.CalcPowerAttackApDrain(
                w.Weight,
                settings.Attack.AttackWeaponWeightMult!.Value,
                settings.Attack.AttackWeaponWeightBase!.Value,
                settings.Attack.PowerAttackPenalty!.Value,
                perkModifier: perk);
        }
        return MeleeCombat.PowerAttackApCost(w.ActionPointCost, settings, perk);
    }

    public void ChargePowerAttack(double dt)
    {
        if (double.IsFinite(dt) && dt > 0)
        {
            PowerAttackHeldSeconds += dt;
        }
    }

    public void ReleasePowerAttackCharge() => PowerAttackHeldSeconds = 0;

    public const double EmptyReloadTimeMultiplier = 1.25;
    public const double DefaultChargeAttackSeconds = 1.0;

    public bool LastReloadWasEmpty { get; private set; }
    public int LastDischargeCharges { get; private set; } = 1;
    public bool IsChargingAttack { get; private set; }
    public double AttackChargeProgress { get; private set; }
    public double SpinUpProgress { get; private set; }
    public bool IsSpunUp => SpinUpProgress >= 1.0;
    public int BurstRemaining { get; private set; }
    public bool NeedsBoltCycle { get; private set; }
    public double BlockRaisedSeconds { get; private set; }
    public PowerAttackDirection LastPowerAttackDirection { get; private set; } = PowerAttackDirection.Standing;

    public event Action? ParryTriggered;
    public event Action? BoltCycleRequested;

    private bool _blockClockTicked;
    private double _burstCooldown;
    private double _pendingAttackDamageMultiplier = 1.0;
    private PowerAttackDirection _pendingPowerDirection = PowerAttackDirection.Standing;

    public void SetBlocking(bool blocking)
    {
        if (blocking && State == WeaponState.Attacking)
        {
            return;
        }
        if (blocking && !IsBlocking)
        {
            BlockRaisedSeconds = 0.0;
            _blockClockTicked = false;
        }
        if (!blocking)
        {
            BlockRaisedSeconds = 0.0;
            _blockClockTicked = false;
        }
        IsBlocking = blocking;
    }

    public MeleeBlockOutcome ResolveIncomingBlock(double rawDamage, DamageSource source)
    {
        double elapsed = _blockClockTicked ? BlockRaisedSeconds : double.PositiveInfinity;
        var outcome = MeleeCombat.ResolveTimedBlock(
            new MeleeBlockInput(rawDamage, IsBlocking, source, Weapon?.BaseDamage ?? 0d),
            elapsed,
            MeleeCombat.DefaultParryWindowSeconds,
            EffectiveMeleeSettings,
            Perks is { } perks ? fraction => perks.ApplyOr(PerkEntryPointEvaluator.ModPercentBlocked, "Player", fraction) : null);
        if (outcome.Parried)
            ParryTriggered?.Invoke();
        return outcome;
    }

    public void BeginAttackCharge()
    {
        if (Weapon is not { Kind: WeaponKind.Ranged } w || (!w.ChargingAttack && !w.HoldInputToPower)) return;
        IsChargingAttack = true;
    }

    public void TickAttackCharge(double dt)
    {
        if (!IsChargingAttack || !double.IsFinite(dt) || dt <= 0) return;
        if (Weapon is not { Kind: WeaponKind.Ranged } w) { ResetAttackCharge(); return; }
        double duration = w.AttackDelaySeconds > 0 && double.IsFinite(w.AttackDelaySeconds) ? w.AttackDelaySeconds : DefaultChargeAttackSeconds;
        AttackChargeProgress = Math.Clamp(AttackChargeProgress + dt / duration, 0.0, 1.0);
    }

    public FireResult ReleaseAttackCharge()
    {
        if (!IsChargingAttack) return FireResult.NotReady;
        double charge = AttackChargeProgress;
        ResetAttackCharge();
        _pendingAttackDamageMultiplier = 1.0 + charge;
        try { return Fire(); }
        finally { _pendingAttackDamageMultiplier = 1.0; }
    }

    public void ResetAttackCharge()
    {
        IsChargingAttack = false;
        AttackChargeProgress = 0.0;
    }

    public void TickSpinUp(bool holdActive, double dt)
    {
        if (!double.IsFinite(dt) || dt <= 0) return;
        if (Weapon is not { Kind: WeaponKind.Ranged, Automatic: true } w || !(w.AttackDelaySeconds > 0))
        {
            SpinUpProgress = 1.0;
            return;
        }
        double delta = dt / w.AttackDelaySeconds;
        SpinUpProgress = Math.Clamp(SpinUpProgress + (holdActive ? delta : -delta), 0.0, 1.0);
    }

    public FireResult? TickBurst(double dt)
    {
        if (BurstRemaining <= 0 || !double.IsFinite(dt) || dt <= 0) return null;
        if (Weapon is not { Kind: WeaponKind.Ranged } w) { BurstRemaining = 0; return null; }
        if (State != WeaponState.Ready) return null;
        _burstCooldown -= dt;
        if (_burstCooldown > 0) return null;
        BurstRemaining--;
        if (Clip <= 0) { BurstRemaining = 0; return FireResult.Empty; }
        SpendRound(w);
        double cooldown = w.Scaled(w.EffectiveFireSeconds);
        _burstCooldown = cooldown;
        return Attack(AttackKind.Shot, cooldown);
    }

    public void AcknowledgeBoltCycle() => NeedsBoltCycle = false;

    public void BindIncomingBlock() => PlayerHealth.IncomingBlockSource ??= ResolveIncomingBlock;

    public FireResult? TickMeleeTrigger(bool fireHeld, double dt, ref bool wasHeld) =>
        TickMeleeTrigger(fireHeld, dt, ref wasHeld, PowerAttackDirection.Standing);

    public FireResult? TickMeleeTrigger(bool fireHeld, double dt, ref bool wasHeld, PowerAttackDirection direction)
    {
        var pressed = fireHeld && !wasHeld;
        var released = !fireHeld && wasHeld;
        wasHeld = fireHeld;
        if (pressed)
        {
            _powerSwingFired = false;
            ReleasePowerAttackCharge();
            ChargePowerAttack(dt);
            return Fire(false);
        }
        if (released || !fireHeld)
        {
            _powerSwingFired = false;
            ReleasePowerAttackCharge();
            return null;
        }
        ChargePowerAttack(dt);
        if (_powerSwingFired || State != WeaponState.Ready || !TryPowerAttack() || !CanAffordPowerAttack()) return null;
        _powerSwingFired = true;
        return Fire(true, direction);
    }

    public FireResult Bash()
    {
        if (Weapon is not { } w) return FireResult.NoWeapon;
        if (State is WeaponState.Attacking or WeaponState.Reloading) return FireResult.Busy;
        if (State != WeaponState.Ready) return FireResult.NotReady;
        return w.Kind switch
        {
            WeaponKind.Melee => CanAffordPowerAttack() ? FirePower(w) : FireResult.NoActionPoints,
            WeaponKind.Ranged => FireBash(w),
            _ => FireResult.Unsupported,
        };
    }

    private FireResult FireBash(WeaponInfo w)
    {
        var cost = MeleeCombat.BashApCost(w.ActionPointCost, EffectiveMeleeSettings);
        var points = ActionPointsProvider?.Invoke() ?? double.PositiveInfinity;
        if (double.IsFinite(points) && points < cost) return FireResult.NoActionPoints;
        if (cost > 0) ActionPointsSpender?.Invoke(cost);
        var cooldown = w.Scaled(w.AttackSeconds);
        var attack = new WeaponAttack
        {
            WeaponKey = WeaponKey!,
            Kind = AttackKind.Bash,
            Damage = w.SecondaryDamage * (BashFactor?.Invoke() ?? 1),
            Pellets = 1,
            Reach = w.Reach,
            StaggerMagnitude = w.StaggerMagnitude,
        };
        return CommitAttack(AttackKind.Bash, w, cooldown, attack);
    }

    internal void SetTimer(double value) => _timer = value;
    internal double Timer => _timer;
    internal bool PendingDraw { get => _pendingDraw; set => _pendingDraw = value; }
    internal void SetState(WeaponState value) => State = value;
    internal void SetWeaponKey(string? value) => WeaponKey = value;
    internal void SetWeapon(WeaponInfo? value) => Weapon = value;
    internal void SetUnmodded(WeaponInfo? value) => _unmodded = value;
    internal WeaponInfo? Unmodded => _unmodded;
    internal void SetItem(ItemState value) => Item = value;
    internal void SetClip(int value) => Clip = value;
    internal void ClearBlocking() => IsBlocking = false;
    internal PlayerItems Store => _store;
    internal double DrawSeconds => _drawSeconds;
    internal double SheatheSeconds => _sheatheSeconds;

    public bool IsDrawn => State is WeaponState.Drawing or WeaponState.Ready or WeaponState.Attacking or WeaponState.Reloading;

    public Func<DerivedStrengthDamage>? StrengthDamageProvider { get; set; }

    private bool _falloffWarned;

    public WeaponInfo Struck(WeaponInfo weapon) =>
        StrengthDamage.Uses(weapon) ? StrengthDamage.Applied(weapon, StrengthDamageProvider?.Invoke() ?? default) : weapon;

    public WeaponInfo Struck(WeaponInfo weapon, double distance) => RangedFalloff.Applied(Struck(weapon), RangeMultiplier(weapon, distance));

    public WeaponAttack AtRange(WeaponAttack attack, double distance) =>
        Weapon is { } held ? AtRangeCore(attack, held, distance, Perks) : attack;

    public WeaponAttack AtRange(WeaponAttack attack, WeaponInfo held, double distance) =>
        AtRangeCore(attack, held, distance, PerksFor(attack.WeaponKey, held));

    private WeaponAttack AtRangeCore(WeaponAttack attack, WeaponInfo held, double distance, PerkEntryPointEvaluator? perks)
    {
        if (attack.Kind != AttackKind.Shot) return attack;
        var multiplier = RangeMultiplier(held, distance, perks);
        if (multiplier == 1) return attack;
        var struck = Struck(held);
        var (ranged, after) = Falloff(struck, multiplier, target: null, perks: perks);
        var before = PerkDamageFactor(struck, target: null, perks: perks);
        if (before > 0) return attack.Multiplied((multiplier > 0 ? multiplier : 1) * after / before);
        var share = after / Math.Max(1, attack.Pellets);
        return attack with
        {
            Damage = ranged.BaseDamage * share,
            AmmoDamage = ranged.AmmoDamage * share,
            Typed = [.. ranged.Typed.Select(entry => entry with { Amount = entry.Amount * share })],
        };
    }

    public (WeaponInfo Info, double Factor) PerkedAt(WeaponInfo weapon, double? distance, string? target = null)
    {
        var struck = Struck(weapon);
        return RawDamage(struck) <= 0 && RawDamage(weapon) > 0
            ? Perked(weapon, struck, target)
            : Falloff(struck, distance is { } away ? RangeMultiplier(weapon, away) : 1, target);
    }

    private (WeaponInfo Info, double Factor) Perked(WeaponInfo recorded, WeaponInfo struck, string? target = null)
    {
        if (RawDamage(struck) > 0 || RawDamage(recorded) <= 0) return (struck, PerkDamageFactor(struck, target));
        var added = Perks?.WeaponDamage("Player", 0, target) ?? 0;
        return double.IsFinite(added) && added > 0 ? (struck with { Core = struck.Core with { BaseDamage = added } }, 1) : (struck, 1);
    }

    private static double RawDamage(WeaponInfo weapon) => weapon.BaseDamage + weapon.AmmoDamage + weapon.TypedDamage;

    private (WeaponInfo Info, double Factor) Falloff(WeaponInfo struck, double multiplier, string? target = null) =>
        Falloff(struck, multiplier, target, Perks);

    private (WeaponInfo Info, double Factor) Falloff(WeaponInfo struck, double multiplier, string? target, PerkEntryPointEvaluator? perks)
    {
        var raw = RawDamage(struck);
        if (multiplier > 0 || raw <= 0)
        {
            var ranged = RangedFalloff.Applied(struck, multiplier);
            return (ranged, PerkDamageFactor(ranged, target, perks));
        }
        var added = perks?.WeaponDamage("Player", 0, target) ?? 0;
        return (struck, double.IsFinite(added) ? Math.Max(0, added) / raw : 0);
    }

    private double RangeMultiplier(WeaponInfo weapon, double distance) =>
        RangeMultiplier(weapon, distance, Perks);

    private double RangeMultiplier(WeaponInfo weapon, double distance, PerkEntryPointEvaluator? perks)
    {
        var rangeFactor = perks?.ApplyOr(PerkEntryPointEvaluator.ModWeaponRange, "Player", 1.0) ?? 1.0;
        if (RangedFalloff.Multiplier(weapon, distance, rangeFactor) is { } multiplier) return multiplier;
        if (!_falloffWarned)
        {
            _falloffWarned = true;
            GardenLog.Warn($"[Combat] {WeaponKey} has no minimum range or out-of-range damage multiplier; ranged falloff is not applied.");
        }
        return 1;
    }

    public double? ListedDamage
    {
        get
        {
            if (Weapon is not { } held) return null;
            var (w, factor) = Perked(held, Struck(held));
            return (w.Kind == WeaponKind.Ranged ? w.BaseDamage + w.AmmoDamage : w.BaseDamage) * factor;
        }
    }

    public int Reserve => Weapon?.CanReload == true && Weapon.AmmoKey is { } ammo ? _store.CountOf(ammo) : Weapon?.Kind switch
    {
        WeaponKind.Thrown or WeaponKind.Mine => _store.CountOf(WeaponKey!),
        _ => 0,
    };

    public FireResult Fire() => Fire(false);

    public FireResult Fire(bool powerAttack) => Fire(powerAttack, PowerAttackDirection.Standing);

    public FireResult Fire(bool powerAttack, PowerAttackDirection direction)
    {
        if (Weapon is not { } w) return FireResult.NoWeapon;
        if (State == WeaponState.Reloading && w.ReloadSingle && Clip > 0)
            CancelReload();
        if (State is WeaponState.Attacking or WeaponState.Reloading) return FireResult.Busy;
        if (State != WeaponState.Ready) return FireResult.NotReady;
        _pendingPowerDirection = direction;
        return w.Kind switch
        {
            WeaponKind.Ranged => FireRanged(w),
            WeaponKind.Melee => powerAttack ? FirePower(w) : FireSwing(w),
            _ => FireThrowable(w),
        };
    }

    private FireResult FireThrowable(WeaponInfo weapon)
    {
        var kind = ThrowableKind(weapon);
        if (!Performs(kind)) return FireResult.Unsupported;
        if (WeaponKey is not { } key || !HasThrowable(key)) return FireResult.Empty;
        var cooldown = weapon.Scaled(weapon.AttackSeconds);
        var attack = BuildAttack(weapon, kind, powerAttack: false);
        if (ThrowableGate is not null && !ThrowableGate(attack)) return FireResult.Unsupported;
        if (!TryConsumeThrowableItem(key)) return FireResult.Empty;
        _lastThrowableKey = key;
        var result = CommitAttack(kind, weapon, cooldown, attack);
        if (_store.CountOf(key) == 0 && WeaponKey == key) Unequip();
        return result;
    }

    private FireResult CommitAttack(AttackKind kind, WeaponInfo weapon, double cooldown, WeaponAttack attack)
    {
        SetTimer(cooldown);
        SetState(cooldown > 0 ? WeaponState.Attacking : WeaponState.Ready);
        if (kind == AttackKind.Swing)
        {
            ReleasePowerAttackCharge();
        }
        Attacked?.Invoke(attack);
        return FireResult.Fired;
    }

    private bool TryConsumeThrowableItem(string key)
    {
        if (_store.CountOf(key, Item) > 0)
        {
            if (!_store.Remove(key, Item, 1)) return false;
            LastConsumedThrowableItem = Item;
            RememberConsumedKey(key);
            return true;
        }
        var entry = _store.Entries.FirstOrDefault(e => string.Equals(e.Id, key, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return false;
        if (!_store.Remove(key, entry.State, 1)) return false;
        LastConsumedThrowableItem = entry.State;
        RememberConsumedKey(key);
        return true;
    }

    private void RememberConsumedKey(string key)
    {
        _lastThrowableKey = key;
    }

    public bool RefundThrowable(ItemState item)
    {
        if (_lastThrowableKey is not { } key) return false;
        _store.Add(key, item, 1);
        LastConsumedThrowableItem = item;
        RestoreConsumedWeapon(key, item);
        _lastThrowableKey = null;
        return true;
    }

    private void RestoreConsumedWeapon(string key, ItemState item)
    {
        if (!string.Equals(WeaponKey, key, StringComparison.OrdinalIgnoreCase)) return;
        Item = item;
    }

    private static AttackKind ThrowableKind(WeaponInfo weapon) =>
        weapon.Kind == WeaponKind.Mine ? AttackKind.Mine : AttackKind.Throw;

    public bool CanFireThrowable()
    {
        if (Weapon is not { Kind: WeaponKind.Thrown or WeaponKind.Mine } weapon || WeaponKey is not { } key) return false;
        if (State is WeaponState.Attacking or WeaponState.Reloading) return false;
        if (State != WeaponState.Ready) return false;
        return Performs(ThrowableKind(weapon)) && HasThrowable(key);
    }

    public void CancelFiredThrowable()
    {
        if (Weapon is null || State != WeaponState.Attacking) return;
        SetTimer(0);
        SetState(WeaponState.Ready);
    }

    public bool TryConsumeThrowable()
    {
        if (Weapon is not { Kind: WeaponKind.Thrown or WeaponKind.Mine } || WeaponKey is not { } key) return false;
        if (_store.Remove(key, Item, 1) || _store.Remove(key, 1))
        {
            _lastThrowableKey = key;
            if (_store.CountOf(key) == 0 && WeaponKey == key) Unequip();
            return true;
        }
        return false;
    }

    private bool HasThrowable(string key) => _store.CountOf(key, Item) > 0 || _store.CountOf(key) > 0;

    private FireResult FireRanged(WeaponInfo w)
    {
        if (!w.CanReload || Clip <= 0)
        {
            return FireResult.Empty;
        }
        if (w.Automatic && w.AttackDelaySeconds > 0 && SpinUpProgress < 1.0)
        {
            return FireResult.Busy;
        }
        if (w.ChargingReload)
        {
            int charges = Clip;
            LastDischargeCharges = charges;
            SetClip(0);
            if (w.AmmoKey is { } ammo) _store.Report(ammo, -charges);
            double prevMult = _pendingAttackDamageMultiplier;
            _pendingAttackDamageMultiplier = prevMult * charges;
            try
            {
                var result = Attack(AttackKind.Shot, w.Scaled(w.EffectiveFireSeconds));
                if (w.BoltAction) { NeedsBoltCycle = true; BoltCycleRequested?.Invoke(); }
                return result;
            }
            finally { _pendingAttackDamageMultiplier = prevMult; }
        }
        LastDischargeCharges = 1;
        SpendRound(w);
        double cooldown = w.Scaled(w.EffectiveFireSeconds);
        if (w.BurstCount > 1)
        {
            BurstRemaining = Math.Min(w.BurstCount - 1, Clip);
            _burstCooldown = cooldown;
        }
        var fired = Attack(AttackKind.Shot, cooldown);
        if (w.BoltAction) { NeedsBoltCycle = true; BoltCycleRequested?.Invoke(); }
        return fired;
    }

    private FireResult FireSwing(WeaponInfo w) => Attack(AttackKind.Swing, w.Scaled(w.AttackSeconds));

    private FireResult FirePower(WeaponInfo w)
    {
        var cost = PowerAttackApCost(w);
        var points = ActionPointsProvider?.Invoke() ?? double.PositiveInfinity;
        if (double.IsFinite(points) && points < cost)
        {
            return FireSwing(w);
        }
        ActionPointsSpender?.Invoke(cost);
        LastPowerAttackDirection = _pendingPowerDirection;
        return Attack(AttackKind.Swing, w.Scaled(w.AttackSeconds), powerAttack: true);
    }

    private FireResult Attack(AttackKind kind, double cooldown, bool powerAttack = false)
    {
        var w = Weapon!;
        var attack = BuildAttack(w, kind, powerAttack);
        return CommitAttack(kind, w, cooldown, attack);
    }

    private void RaiseDueReloadEvents()
    {
        int i = 0;
        while (i < _pendingReloadEvents.Count)
        {
            if (_reloadElapsed < _pendingReloadEvents[i].AtSeconds) { i++; continue; }
            var due = _pendingReloadEvents[i];
            _pendingReloadEvents.RemoveAt(i);
            RaiseAnim(due.Phase);
        }
    }

    private WeaponAttack BuildAttack(WeaponInfo weapon, AttackKind kind, bool powerAttack)
    {
        var (w, factor) = Perked(weapon, Struck(weapon));
        var sneak = kind == AttackKind.Swing
            ? (AttackerUndetectedProvider?.Invoke() ?? false)
            : (AttackerUndetectedProvider?.Invoke() ?? IsSneaking);
        var pellets = kind == AttackKind.Shot ? w.Pellets : 1;
        var perkBase = w.BaseDamage * factor / pellets;
        var perkSneak = PerkSneak();
        var melee = kind == AttackKind.Swing
            ? MeleeCombat.AttackDamage(new MeleeStrike(1, powerAttack, sneak, w.AnimationType, powerAttack ? _pendingPowerDirection : PowerAttackDirection.Standing), EffectiveMeleeSettings)
                * (powerAttack ? MeleeCombat.DirectionalPowerAttackMultiplier(_pendingPowerDirection) : 1.0)
            : _pendingAttackDamageMultiplier;
        var damage = perkBase * melee;
        var weaponSneak = kind == AttackKind.Swing ? 1.0 : EffectiveMeleeSettings.SneakMultiplier(w.AnimationType, ranged: kind == AttackKind.Shot);
        var sneakMult = sneak ? weaponSneak * perkSneak : 1.0;
        return new WeaponAttack
        {
            WeaponKey = WeaponKey!,
            Kind = kind,
            Damage = damage,
            AmmoDamage = kind == AttackKind.Shot ? w.AmmoDamage * factor / pellets : 0,
            Typed = [.. w.Typed.Select(entry => entry with { Amount = entry.Amount * factor * melee / pellets })],
            Pellets = pellets,
            AimConeMinDegrees = w.AimConeMinDegrees,
            AimConeMaxDegrees = w.AimConeMaxDegrees,
            AimConeIronSightsMultiplier = w.AimConeIronSightsMultiplier,
            Reach = w.Reach,
            MaxRange = w.MaxRange,
            Recoil = kind == AttackKind.Shot ? w.Recoil : null,
            StaggerMagnitude = w.StaggerMagnitude,
            SneakMult = sneakMult,
            PowerAttack = powerAttack,
            SneakAttack = sneak,
            AnimationType = w.AnimationType,
            SneakPerkMultiplier = perkSneak,
            PerkFactor = factor,
        };
    }

    public WeaponAttack Against(WeaponAttack attack, string targetKey) =>
        Weapon is { } w && attack.WeaponKey == WeaponKey ? AgainstCore(attack, w, targetKey, Perks) : attack;

    public WeaponAttack Against(WeaponAttack attack, WeaponInfo w, string targetKey) =>
        AgainstCore(attack, w, targetKey, PerksFor(attack.WeaponKey, w));

    private static WeaponAttack AgainstCore(WeaponAttack attack, WeaponInfo w, string targetKey, PerkEntryPointEvaluator? perks)
    {
        if (attack.Kind != AttackKind.Bash) return attack.Reperked(PerkDamageFactor(w, targetKey, perks), PerkSneak(targetKey, perks));
        return perks is not null ? attack with { Damage = perks.BashDamage("Player", attack.Damage, targetKey) } : attack;
    }

    private PerkEntryPointEvaluator? PerksFor(string? weaponKey, WeaponInfo weapon) =>
        Perks?.WithWeapon(new WeaponConditionFacts(weaponKey, weapon.Links.Keywords));

    public Func<double, double>? ArmorPerk(string? weaponKey, string targetKey) =>
        Weapon is not null && weaponKey == WeaponKey && Perks is { } perks
            ? resistance => perks.ApplyOr(PerkEntryPointEvaluator.ModTargetDamageResistance, "Player", resistance, targetKey)
            : null;

    public Func<double, double>? ReflectPerk(string? weaponKey, string targetKey) =>
        Weapon is not null && weaponKey == WeaponKey && Perks is { } perks
            ? percent => perks.ReflectDamagePercent("Player", percent, targetKey)
            : null;

    public double PerkDamageFactor(WeaponInfo w, string? target = null) =>
        PerkDamageFactor(w, target, Perks);

    private static double PerkDamageFactor(WeaponInfo w, string? target, PerkEntryPointEvaluator? perks)
    {
        var raw = RawDamage(w);
        var scaled = perks?.WeaponDamage("Player", raw, target) ?? raw;
        return raw > 0 && double.IsFinite(scaled) ? Math.Max(0, scaled) / raw : 1;
    }

    private double PerkSneak(string? target = null) =>
        PerkSneak(target, Perks);

    private static double PerkSneak(string? target, PerkEntryPointEvaluator? perks)
    {
        var mult = perks?.SneakMultiplier("Player", 1.0, target) ?? 1.0;
        return double.IsFinite(mult) && mult > 0 ? mult : 1.0;
    }

    internal WeaponInfo ModdedInfo(WeaponInfo info, ItemState item) => Modded(info, item);

    private WeaponInfo Modded(WeaponInfo info, ItemState item)
    {
        if (_mods is null || item.Mods.Count == 0)
        {
            return info;
        }
        return WeaponDamageChannels.Modded(ObjectModMath.Apply(info, item.Mods, _mods), ObjectModMath.RowsOf(item.Mods, _mods));
    }

    public bool Equip(string weaponKey, WeaponInfo info, int clip = 0, ItemState? item = null)
    {
        if (info.Kind == WeaponKind.Other || info.NotPlayable) return false;
        var wasDrawn = IsDrawn || PendingDraw;
        var same = string.Equals(WeaponKey, weaponKey, StringComparison.OrdinalIgnoreCase);
        var sameItem = same && Item.Equals(item ?? ItemState.Plain);
        if (!sameItem && State == WeaponState.Reloading) CancelReload();
        var keepState = same && State is WeaponState.Attacking or WeaponState.Drawing or WeaponState.Reloading;
        var timer = Timer;
        var state = State;
        ApplyEquip(weaponKey, info, clip, item);
        if (keepState) { SetTimer(timer); SetState(state); return true; }
        SetTimer(0);
        SetState(WeaponState.Sheathed);
        if (wasDrawn) Draw();
        return true;
    }

    private void ApplyEquip(string weaponKey, WeaponInfo info, int clip, ItemState? item)
    {
        var previous = string.Equals(WeaponKey, weaponKey, StringComparison.OrdinalIgnoreCase) ? Weapon : null;
        var takeFromReserve = previous is not null && clip != Clip;
        if (previous is null || clip != Clip) ReturnClip();
        SetWeaponKey(weaponKey);
        SetItem(item ?? ItemState.Plain);
        SetUnmodded(info);
        SetWeapon(ModdedInfo(info, Item));
        if (takeFromReserve)
        {
            var load = Weapon!.CanReload && Weapon.AmmoKey is { } ammo
                ? Math.Min(Math.Clamp(clip, 0, Weapon.Capacity), Store.CountOf(ammo))
                : 0;
            if (load > 0) Store.Remove(Weapon!.AmmoKey!, load);
            SetClip(load);
        }
        else
        {
            LoadClip(previous, clip);
        }
        PendingDraw = false;
    }

    private void LoadClip(WeaponInfo? previous, int clip)
    {
        if (previous?.AmmoKey is { } loaded && !string.Equals(loaded, Weapon!.AmmoKey, StringComparison.OrdinalIgnoreCase))
        {
            if (clip > 0) Store.Add(loaded, clip);
            clip = 0;
        }
        SetClip(Weapon!.CanReload ? Math.Clamp(clip, 0, Weapon.Capacity) : 0);
    }

    private void ReturnClip()
    {
        if (Weapon is { Kind: WeaponKind.Ranged, AmmoKey: { } ammo } && Clip > 0) Store.Add(ammo, Clip);
        SetClip(0);
    }

    public void SyncHeld()
    {
        if (WeaponKey is not { } key) return;
        if (Store.CountOf(key) == 0) { Unequip(); return; }
        if (Store.CountOf(key, Item) > 0) return;
        SetItem(Store.Entries.First(e => string.Equals(e.Id, key, StringComparison.OrdinalIgnoreCase)).State);
        if (Unmodded is null) return;
        var previous = Weapon;
        SetWeapon(ModdedInfo(Unmodded, Item));
        LoadClip(previous, Clip);
    }

    public WeaponSave? Capture() => WeaponKey is null ? null : new WeaponSave(WeaponKey, Clip, IsDrawn, Item);

    public void Restore(WeaponSave? save, Func<string, WeaponInfo?> lookup)
    {
        SetClip(0);
        Unequip();
        if (save is null || lookup(save.Key) is not { } info) return;
        if (Store.CountOf(save.Key) == 0 || !Equip(save.Key, info, save.Clip, save.Item))
        {
            var effective = ModdedInfo(info, save.Item);
            if (effective.Kind == WeaponKind.Ranged && effective.AmmoKey is { } ammo && save.Clip > 0)
                Store.Add(ammo, save.Clip);
            return;
        }
        SyncHeld();
        if (save.Drawn) Draw();
    }

    public void Unequip()
    {
        ReturnClip();
        SetWeaponKey(null);
        SetWeapon(null);
        SetUnmodded(null);
        SetItem(ItemState.Plain);
        SetClip(0);
        SetTimer(0);
        PendingDraw = false;
        SetState(WeaponState.None);
    }

    public bool TryDrawOnAction(bool wantAttack, bool wantReload)
    {
        if (Weapon is null || State != WeaponState.Sheathed || (!wantAttack && !wantReload)) return false;
        Draw();
        return true;
    }

    public void Draw()
    {
        if (Weapon is null) return;
        if (State == WeaponState.Sheathing) { PendingDraw = true; return; }
        if (State != WeaponState.Sheathed) return;
        SetTimer(DrawSeconds);
        SetState(Timer > 0 ? WeaponState.Drawing : WeaponState.Ready);
    }

    public void Sheathe()
    {
        PendingDraw = false;
        if (!IsDrawn) return;
        SetTimer(SheatheSeconds);
        SetState(Timer > 0 ? WeaponState.Sheathing : WeaponState.Sheathed);
    }

    public int VatsHits => Weapon is { Kind: WeaponKind.Ranged } ranged ? ranged.Pellets : 1;

    public bool TryConsumeVatsAttack() => Weapon is { Kind: WeaponKind.Melee } || TryConsumeRound();

    public bool TryConsumeRound()
    {
        if (Weapon is not { Kind: WeaponKind.Ranged } w || Clip <= 0) return false;
        SpendRound(w);
        return true;
    }

    private void SpendRound(WeaponInfo w)
    {
        SetClip(Clip - 1);
        if (w.AmmoKey is { } ammo) _store.Report(ammo, -1);
    }

    public bool Reload()
    {
        if (IsSprinting || Weapon is not { } w || !w.CanReload || State != WeaponState.Ready) return false;
        if (Clip >= w.Capacity || Reserve <= 0) return false;
        LastReloadWasEmpty = Clip == 0;
        bool hasEventOverride = _reloadDuration > 0.0 && double.IsFinite(_reloadDuration);
        double baseDuration = hasEventOverride ? _reloadDuration : w.ReloadDurationSeconds;
        double duration = !hasEventOverride && LastReloadWasEmpty && !w.ReloadSingle && !w.ChargingReload
            ? baseDuration * EmptyReloadTimeMultiplier
            : baseDuration;
        SetTimer(duration);
        _reloadElapsed = 0.0;
        _pendingReloadEvents = _reloadEvents.Count == 0 ? [] : [.. _reloadEvents];
        SetState(WeaponState.Reloading);
        if (Timer <= 0) FinishReload();
        return true;
    }

    public bool CancelReload()
    {
        if (State != WeaponState.Reloading) return false;
        SetTimer(0);
        _reloadElapsed = 0.0;
        _pendingReloadEvents = _reloadEvents.Count == 0 ? [] : [.. _reloadEvents];
        SetState(WeaponState.Ready);
        RaiseAnim(WeaponAnimPhase.ReloadCancel);
        return true;
    }

    private void FinishReload()
    {
        _pendingReloadEvents = _reloadEvents.Count == 0 ? [] : [.. _reloadEvents];
        _reloadElapsed = Math.Max(_reloadElapsed, _reloadDuration);
        if (Weapon is not { CanReload: true } w) { SetState(WeaponState.Ready); return; }
        if (w.ChargingReload || w.ReloadSingle)
        {
            LoadOneFromReserve(w);
            if (w.ReloadSingle && Clip < w.Capacity && Reserve > 0)
            {
                double nextDuration = _reloadDuration > 0.0 && double.IsFinite(_reloadDuration) ? _reloadDuration : w.ReloadDurationSeconds;
                SetTimer(nextDuration);
                _reloadElapsed = 0.0;
                RaiseAnim(WeaponAnimPhase.MagIn);
                if (Timer <= 0) FinishReload();
                return;
            }
            SetState(WeaponState.Ready);
            RaiseAnim(WeaponAnimPhase.ReloadComplete);
            return;
        }
        LoadFromReserve(w);
        SetState(WeaponState.Ready);
        RaiseAnim(WeaponAnimPhase.ReloadComplete);
    }

    public bool TryRefillClip()
    {
        if (Weapon is not { Kind: WeaponKind.Ranged, CanReload: true } w || Clip > 0) return false;
        LoadFromReserve(w);
        return Clip > 0;
    }

    private void LoadFromReserve(WeaponInfo w)
    {
        var take = Math.Min(w.Capacity - Clip, Reserve);
        if (take > 0 && Store.Remove(w.AmmoKey!, take)) SetClip(Clip + take);
    }

    private void LoadOneFromReserve(WeaponInfo w)
    {
        if (Clip >= w.Capacity || Reserve <= 0) return;
        if (Store.Remove(w.AmmoKey!, 1)) SetClip(Clip + 1);
    }

    private void RaiseAnim(WeaponAnimPhase phase) => AnimPhase?.Invoke(new WeaponAnimEvent(phase, 0.0));

    private void RaiseAttackAnim()
    {
        if (Weapon is { Kind: WeaponKind.Ranged }) RaiseAnim(WeaponAnimPhase.Fire);
    }

    public void Update(double dt)
    {
        if (!(dt > 0) || !double.IsFinite(dt)) return;
        if (IsBlocking)
        {
            BlockRaisedSeconds += dt;
            _blockClockTicked = true;
        }
        if (!AdvanceTimer(dt)) return;
        CompleteTimedState();
    }

    private bool AdvanceTimer(double dt)
    {
        if (Timer <= 0 || State is WeaponState.None or WeaponState.Sheathed or WeaponState.Ready) return false;
        SetTimer(Timer - dt);
        if (State == WeaponState.Reloading)
        {
            _reloadElapsed += dt;
            RaiseDueReloadEvents();
        }
        if (Timer > 0) return false;
        SetTimer(0);
        return true;
    }

    private void CompleteTimedState()
    {
        if (State == WeaponState.Drawing)
        {
            SetState(WeaponState.Ready);
            RaiseAnim(WeaponAnimPhase.Equip);
            return;
        }
        if (State == WeaponState.Attacking)
        {
            SetState(WeaponState.Ready);
            RaiseAttackAnim();
            return;
        }
        if (State == WeaponState.Reloading)
        {
            FinishReload();
            return;
        }
        if (State == WeaponState.Sheathing)
        {
            CompleteSheathe();
        }
    }

    private void CompleteSheathe()
    {
        SetState(WeaponState.Sheathed);
        ClearBlocking();
        RaiseAnim(WeaponAnimPhase.Sheathe);
        if (!PendingDraw) return;
        PendingDraw = false;
        Draw();
    }
}
}
