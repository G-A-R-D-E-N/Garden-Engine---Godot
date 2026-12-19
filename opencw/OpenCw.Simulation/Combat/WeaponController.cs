namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Interaction;
using global::OpenCommonwealth.Services.Ui.Character;
using global::OpenCommonwealth.Services.Ui.Trade;
public enum WeaponState { None, Sheathed, Drawing, Ready, Attacking, Reloading, Sheathing }

public enum FireResult { Fired, NotReady, NoWeapon, Empty, Busy, Unsupported }

public enum AttackKind { Shot, Swing, Throw, Mine }

public sealed record WeaponAttack
{
    public required string WeaponKey { get; init; }
    public AttackKind Kind { get; init; }
    public double Damage { get; init; }
    public double AmmoDamage { get; init; }
    public int Pellets { get; init; }
    public double Reach { get; init; }
    public double MaxRange { get; init; }
    public WeaponRecoil? Recoil { get; init; }
    public int StaggerMagnitude { get; init; }
    public double SneakMult { get; init; } = 1.0;

    public IReadOnlyList<WeaponTypedDamage> Typed { get; init; } = [];

    public double TotalDamage => (Damage + AmmoDamage + Typed.Sum(entry => entry.Amount)) * SneakMult;

    public WeaponAttack Multiplied(double factor) =>
        this with { Damage = Damage * factor, AmmoDamage = AmmoDamage * factor, Typed = [.. Typed.Select(entry => entry with { Amount = entry.Amount * factor })] };

    public string? TargetKey { get; init; }
    public bool PowerAttack { get; init; }
    public bool SneakAttack { get; init; }
    internal double SneakPerkMultiplier { get; init; } = 1.0;

    public WeaponAttack ForTarget(string? targetKey, bool attackerUndetected, MeleeCombatSettings? settings = null)
    {
        var perkSneak = attackerUndetected && double.IsFinite(SneakPerkMultiplier) && SneakPerkMultiplier > 0 ? SneakPerkMultiplier : 1.0;
        if (Kind == AttackKind.Shot)
        {
            var baseSneak = attackerUndetected ? (settings ?? MeleeCombatSettings.Default).EffectiveRangedSneakAttackMultiplier : 1.0;
            return this with
            {
                SneakMult = baseSneak * perkSneak,
                SneakAttack = attackerUndetected,
                TargetKey = targetKey,
            };
        }
        if (Kind != AttackKind.Swing)
        {
            return this with { TargetKey = targetKey };
        }
        var shape = settings ?? MeleeCombatSettings.Default;
        var baseDamage = UnclassifiedBaseDamage(shape);
        var damage = MeleeCombat.AttackDamage(new MeleeStrike(baseDamage, PowerAttack, attackerUndetected), shape);
        var typed = MeleeCombat.AttackDamage(new MeleeStrike(1, PowerAttack, attackerUndetected), shape)
            / MeleeCombat.AttackDamage(new MeleeStrike(1, PowerAttack, SneakAttack), shape);
        return this with
        {
            Damage = damage,
            Typed = [.. Typed.Select(entry => entry with { Amount = entry.Amount * typed })],
            SneakMult = perkSneak,
            SneakAttack = attackerUndetected,
            TargetKey = targetKey,
        };
    }

    private double UnclassifiedBaseDamage(MeleeCombatSettings shape)
    {
        var damage = Damage;
        if (PowerAttack && shape.EffectivePowerAttackDamageMultiplier > 0)
        {
            damage /= shape.EffectivePowerAttackDamageMultiplier;
        }
        if (SneakAttack && shape.EffectiveSneakAttackMultiplier > 0)
        {
            damage /= shape.EffectiveSneakAttackMultiplier;
        }
        return damage;
    }
}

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

    public PerkEntryPointEvaluator? Perks { get; set; }

    public bool IsSneaking { get; set; }

    public MeleeCombatSettings? MeleeSettings { get; set; }

    internal MeleeCombatSettings EffectiveMeleeSettings => MeleeSettings ?? MeleeCombatSettings.Default;
    public Func<double>? ActionPointsProvider { get; set; }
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
        var cost = MeleeCombat.PowerAttackApCost(w.ActionPointCost, EffectiveMeleeSettings);
        var points = ActionPointsProvider?.Invoke() ?? double.PositiveInfinity;
        return !double.IsFinite(points) || points >= cost;
    }

    public void ChargePowerAttack(double dt)
    {
        if (double.IsFinite(dt) && dt > 0)
        {
            PowerAttackHeldSeconds += dt;
        }
    }

    public void ReleasePowerAttackCharge() => PowerAttackHeldSeconds = 0;

    public void SetBlocking(bool blocking)
    {
        if (blocking && State == WeaponState.Attacking)
        {
            return;
        }
        IsBlocking = blocking;
    }

    public MeleeBlockOutcome ResolveIncomingBlock(double rawDamage, DamageSource source) =>
        MeleeCombat.ResolveBlock(new MeleeBlockInput(rawDamage, IsBlocking, source), EffectiveMeleeSettings);

    public void BindIncomingBlock() => PlayerHealth.IncomingBlockSource ??= ResolveIncomingBlock;

    public FireResult? TickMeleeTrigger(bool fireHeld, double dt, ref bool wasHeld)
    {
        var pressed = fireHeld && !wasHeld;
        var released = !fireHeld && wasHeld;
        wasHeld = fireHeld;
        if (pressed)
        {
            ReleasePowerAttackCharge();
            ChargePowerAttack(dt);
            return null;
        }
        if (released)
        {
            var powerAttack = TryPowerAttack() && CanAffordPowerAttack();
            ReleasePowerAttackCharge();
            return Fire(powerAttack);
        }
        if (fireHeld)
        {
            ChargePowerAttack(dt);
            return null;
        }
        ReleasePowerAttackCharge();
        return null;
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

    public double? ListedDamage => Weapon is not { } w ? null
        : w.Kind == WeaponKind.Ranged ? (w.BaseDamage + w.AmmoDamage) * PerkDamageFactor(w) * w.Pellets
        : w.BaseDamage * PerkDamageFactor(w);

    public int Reserve => Weapon?.CanReload == true && Weapon.AmmoKey is { } ammo ? _store.CountOf(ammo) : Weapon?.Kind switch
    {
        WeaponKind.Thrown or WeaponKind.Mine => _store.CountOf(WeaponKey!),
        _ => 0,
    };

    public FireResult Fire() => Fire(false);

    public FireResult Fire(bool powerAttack)
    {
        if (Weapon is not { } w) return FireResult.NoWeapon;
        if (State is WeaponState.Attacking or WeaponState.Reloading) return FireResult.Busy;
        if (State != WeaponState.Ready) return FireResult.NotReady;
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
        SetClip(Clip - 1);
        return Attack(AttackKind.Shot, w.Scaled(w.FireSeconds));
    }

    private FireResult FireSwing(WeaponInfo w) => Attack(AttackKind.Swing, w.Scaled(w.AttackSeconds));

    private FireResult FirePower(WeaponInfo w)
    {
        var cost = MeleeCombat.PowerAttackApCost(w.ActionPointCost, EffectiveMeleeSettings);
        var points = ActionPointsProvider?.Invoke() ?? double.PositiveInfinity;
        if (double.IsFinite(points) && points < cost)
        {
            return FireSwing(w);
        }
        ActionPointsSpender?.Invoke(cost);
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

    private WeaponAttack BuildAttack(WeaponInfo w, AttackKind kind, bool powerAttack)
    {
        var sneak = kind == AttackKind.Swing
            ? (AttackerUndetectedProvider?.Invoke() ?? false)
            : (AttackerUndetectedProvider?.Invoke() ?? IsSneaking);
        var factor = PerkDamageFactor(w);
        var perkBase = w.BaseDamage * factor;
        var perkSneak = PerkSneak();
        var melee = kind == AttackKind.Swing
            ? MeleeCombat.AttackDamage(new MeleeStrike(1, powerAttack, sneak), EffectiveMeleeSettings)
            : 1.0;
        var damage = perkBase * melee;
        var sneakMult = sneak
            ? (kind == AttackKind.Shot ? EffectiveMeleeSettings.EffectiveRangedSneakAttackMultiplier * perkSneak : perkSneak)
            : 1.0;
        return new WeaponAttack
        {
            WeaponKey = WeaponKey!,
            Kind = kind,
            Damage = damage,
            AmmoDamage = kind == AttackKind.Shot ? w.AmmoDamage * factor : 0,
            Typed = [.. w.Typed.Select(entry => entry with { Amount = entry.Amount * factor * melee })],
            Pellets = kind == AttackKind.Shot ? w.Pellets : 1,
            Reach = w.Reach,
            MaxRange = w.MaxRange,
            Recoil = kind == AttackKind.Shot ? w.Recoil : null,
            StaggerMagnitude = w.StaggerMagnitude,
            SneakMult = sneakMult,
            PowerAttack = powerAttack,
            SneakAttack = sneak,
            SneakPerkMultiplier = perkSneak,
        };
    }

    public double PerkDamageFactor(WeaponInfo w, string? target = null)
    {
        var raw = w.BaseDamage + w.AmmoDamage + w.TypedDamage;
        var scaled = Perks?.WeaponDamage("Player", raw, target) ?? raw;
        return raw > 0 && double.IsFinite(scaled) && scaled >= 0 ? scaled / raw : 1;
    }

    private double PerkSneak()
    {
        var mult = Perks?.SneakMultiplier("Player", 1.0) ?? 1.0;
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
        var keepState = same && State is WeaponState.Attacking or WeaponState.Drawing;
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
        SetWeaponKey(weaponKey);
        SetItem(item ?? ItemState.Plain);
        SetUnmodded(info);
        SetWeapon(ModdedInfo(info, Item));
        LoadClip(previous, clip);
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
        Unequip();
        if (save is null || Store.CountOf(save.Key) == 0 || lookup(save.Key) is not { } info || !Equip(save.Key, info, save.Clip, save.Item)) return;
        SyncHeld();
        if (save.Drawn) Draw();
    }

    public void Unequip()
    {
        SetWeaponKey(null);
        SetWeapon(null);
        SetUnmodded(null);
        SetItem(ItemState.Plain);
        SetClip(0);
        SetTimer(0);
        PendingDraw = false;
        SetState(WeaponState.None);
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
        if (Weapon is not { Kind: WeaponKind.Ranged } || Clip <= 0) return false;
        SetClip(Clip - 1);
        return true;
    }

    public bool Reload()
    {
        if (Weapon is not { } w || !w.CanReload || State != WeaponState.Ready) return false;
        if (Clip >= w.Capacity || Reserve <= 0) return false;
        SetTimer(_reloadDuration > 0.0 && double.IsFinite(_reloadDuration) ? _reloadDuration : w.ReloadDurationSeconds);
        _reloadElapsed = 0.0;
        _pendingReloadEvents = _reloadEvents.Count == 0 ? [] : [.. _reloadEvents];
        SetState(WeaponState.Reloading);
        if (Timer <= 0) FinishReload();
        return true;
    }

    private void FinishReload()
    {
        _pendingReloadEvents = _reloadEvents.Count == 0 ? [] : [.. _reloadEvents];
        _reloadElapsed = Math.Max(_reloadElapsed, _reloadDuration);
        if (Weapon is not { CanReload: true } w) { SetState(WeaponState.Ready); return; }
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

    private void RaiseAnim(WeaponAnimPhase phase) => AnimPhase?.Invoke(new WeaponAnimEvent(phase, 0.0));

    private void RaiseAttackAnim()
    {
        if (Weapon is { Kind: WeaponKind.Ranged }) RaiseAnim(WeaponAnimPhase.Fire);
    }

    public void Update(double dt)
    {
        if (!(dt > 0) || !double.IsFinite(dt)) return;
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

public sealed class TapOrHold
{
    private readonly double? _delaySeconds;
    private double? _since;
    private bool _held;

    public TapOrHold(double? delaySeconds) => _delaySeconds = delaySeconds;

    private static double? _sessionReloadDelay;

    public static TapOrHold Reload() => new(_sessionReloadDelay ??= ThrowHold.SessionDelay("fReloadReadyDelay"));

    public (bool Tap, bool Hold) Poll(bool down, double nowSeconds)
    {
        if (_delaySeconds is not { } delay)
        {
            var pressed = down && _since is null;
            _since = down ? nowSeconds : null;
            return (pressed, false);
        }
        if (down)
        {
            _since ??= nowSeconds;
            if (_held || nowSeconds - _since < delay) return default;
            _held = true;
            return (false, true);
        }
        var tap = _since is not null && !_held;
        Reset();
        return (tap, false);
    }

    public void Reset()
    {
        _since = null;
        _held = false;
    }
}

public sealed class ThrowHold
{
    private double _held;
    private double _cooldown;
    private object? _item;

    public ThrowHold(double? delaySeconds) => DelaySeconds = delaySeconds;

    public double? DelaySeconds { get; }

    public bool Armed => DelaySeconds is { } delay && _held > 0 && _held >= delay;

    private static readonly Lazy<Fo4IniDocument> SessionIni = new(() => Fo4IniService.Instance.LoadLayered(Fo4IniPaths.DefaultDirectory()));
    private static double? _sessionDelay;

    public static double? UserDelay() => _sessionDelay ??= SessionDelay("fThrowDelay");

    internal static double? SessionDelay(string setting) =>
        DelayFrom(SessionIni.Value, global::OpenCommonwealth.Services.EngineDefaultSettings.Number, setting);

    public static double? DelayFrom(Fo4IniDocument ini, Func<string, double?>? engineDefault = null, string setting = "fThrowDelay") =>
        Valid(ini.TryGetDouble("Controls", setting, out var seconds) ? seconds : null) ?? Valid(engineDefault?.Invoke(setting + ":Controls"));

    private static double? Valid(double? seconds) => seconds is { } value && double.IsFinite(value) && value >= 0 ? value : null;

    public bool Tick(bool held, bool released, double dt, object? item = null)
    {
        if (!Equals(item, _item)) _held = 0;
        _item = item;
        _cooldown = Math.Max(0, _cooldown - dt);
        if (released)
        {
            var thrown = Armed;
            _held = 0;
            return thrown;
        }
        _held = held && _cooldown <= 0 ? _held + dt : 0;
        return false;
    }

    public void Cool(double seconds) => _cooldown = seconds;

    public void Reset() => _held = 0;
}
}
