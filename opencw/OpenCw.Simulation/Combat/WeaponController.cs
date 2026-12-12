namespace OpenCommonwealth.Services.Combat
{
using global::System.Linq;
using global::OpenCommonwealth.Services.Interaction;
using global::OpenCommonwealth.Services.Ui.Character;
using global::OpenCommonwealth.Services.Ui.Trade;
public enum WeaponState { None, Sheathed, Drawing, Ready, Attacking, Reloading, Sheathing }

public enum FireResult { Fired, NotReady, NoWeapon, Empty, Busy, Unsupported }

public enum AttackKind { Shot, Swing, Throw, Mine }

public sealed record WeaponAttack(string WeaponKey, AttackKind Kind, double Damage, double AmmoDamage, int Pellets, double Reach, double MaxRange, WeaponRecoil? Recoil = null, int StaggerMagnitude = 0, double SneakMult = 1.0)
{
    public double TotalDamage => (Damage + AmmoDamage) * SneakMult;
}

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

    public WeaponController(PlayerItems store, double drawSeconds = 0, double sheatheSeconds = 0, IObjectModRecords? mods = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _drawSeconds = drawSeconds;
        _sheatheSeconds = sheatheSeconds;
        _mods = mods;
    }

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

    public string? WeaponKey { get; private set; }
    public WeaponInfo? Weapon { get; private set; }
    public ItemState Item { get; private set; } = ItemState.Plain;
    public WeaponState State { get; private set; }
    public int Clip { get; private set; }

    public event Action<WeaponAttack>? Attacked;

    public event Action<WeaponAnimEvent>? AnimPhase;

    public Func<AttackKind, bool> Performs { get; set; } = _ => true;

    public PerkEntryPointEvaluator? Perks { get; set; }

    public bool IsSneaking { get; set; }

    public bool IsDrawn => State is WeaponState.Drawing or WeaponState.Ready or WeaponState.Attacking or WeaponState.Reloading;

    public int Reserve => Weapon?.Kind switch
    {
        WeaponKind.Ranged when Weapon.AmmoKey is { } ammo => _store.CountOf(ammo),
        WeaponKind.Thrown or WeaponKind.Mine => _store.CountOf(WeaponKey!),
        _ => 0,
    };

    public bool Equip(string weaponKey, WeaponInfo info, int clip = 0, ItemState? item = null)
    {
        if (info.Kind == WeaponKind.Other || info.NotPlayable) return false;
        var wasDrawn = IsDrawn || _pendingDraw;
        var same = string.Equals(WeaponKey, weaponKey, StringComparison.OrdinalIgnoreCase);
        var keepState = same && State is WeaponState.Attacking or WeaponState.Drawing;
        var timer = _timer;
        var state = State;
        WeaponKey = weaponKey;
        Item = item ?? ItemState.Plain;
        _unmodded = info;
        Weapon = Modded(info, Item);
        Clip = Weapon.Kind == WeaponKind.Ranged ? Math.Clamp(clip, 0, Weapon.Capacity) : 0;
        _pendingDraw = false;
        if (keepState) { _timer = timer; State = state; return true; }
        _timer = 0;
        State = WeaponState.Sheathed;
        if (wasDrawn) Draw();
        return true;
    }

    public void SyncHeld()
    {
        if (WeaponKey is not { } key) return;
        if (_store.CountOf(key) == 0) { Unequip(); return; }
        if (_store.CountOf(key, Item) > 0) return;
        Item = _store.Entries.First(e => string.Equals(e.Id, key, StringComparison.OrdinalIgnoreCase)).State;
        if (_unmodded is null) return;
        Weapon = Modded(_unmodded, Item);
        Clip = Weapon.Kind == WeaponKind.Ranged ? Math.Min(Clip, Weapon.Capacity) : 0;
    }

    public WeaponSave? Capture() => WeaponKey is null ? null : new WeaponSave(WeaponKey, Clip, IsDrawn, Item);

    public void Restore(WeaponSave? save, Func<string, WeaponInfo?> lookup)
    {
        Unequip();
        if (save is null || _store.CountOf(save.Key) == 0 || lookup(save.Key) is not { } info || !Equip(save.Key, info, save.Clip, save.Item)) return;
        SyncHeld();
        if (save.Drawn) Draw();
    }

    public void Unequip()
    {
        WeaponKey = null;
        Weapon = null;
        _unmodded = null;
        Item = ItemState.Plain;
        Clip = 0;
        _timer = 0;
        _pendingDraw = false;
        State = WeaponState.None;
    }

    public void Draw()
    {
        if (Weapon is null) return;
        if (State == WeaponState.Sheathing) { _pendingDraw = true; return; }
        if (State != WeaponState.Sheathed) return;
        _timer = _drawSeconds;
        State = _timer > 0 ? WeaponState.Drawing : WeaponState.Ready;
    }

    public void Sheathe()
    {
        _pendingDraw = false;
        if (!IsDrawn) return;
        _timer = _sheatheSeconds;
        State = _timer > 0 ? WeaponState.Sheathing : WeaponState.Sheathed;
    }

    public FireResult Fire()
    {
        if (Weapon is not { } w) return FireResult.NoWeapon;
        if (State is WeaponState.Attacking or WeaponState.Reloading) return FireResult.Busy;
        if (State != WeaponState.Ready) return FireResult.NotReady;
        switch (w.Kind)
        {
            case WeaponKind.Ranged:
                if (Clip <= 0) return FireResult.Empty;
                Clip--;
                return Attack(AttackKind.Shot, w.Scaled(w.FireSeconds));
            case WeaponKind.Melee:
                return Attack(AttackKind.Swing, w.Scaled(w.AttackSeconds));
            default:
                var key = WeaponKey!;
                var kind = w.Kind == WeaponKind.Mine ? AttackKind.Mine : AttackKind.Throw;
                if (!Performs(kind)) return FireResult.Unsupported;
                if (!_store.Remove(key, Item, 1) && !_store.Remove(key, 1)) return FireResult.Empty;
                var result = Attack(kind, w.Scaled(w.AttackSeconds));
                if (_store.CountOf(key) == 0 && WeaponKey == key) Unequip();
                return result;
        }
    }

    public bool TryConsumeRound()
    {
        if (Weapon is not { Kind: WeaponKind.Ranged } || Clip <= 0) return false;
        Clip--;
        return true;
    }

    public bool Reload()
    {
        if (Weapon is not { Kind: WeaponKind.Ranged } w || State != WeaponState.Ready) return false;
        if (Clip >= w.Capacity || Reserve <= 0) return false;
        _timer = _reloadDuration > 0.0 && double.IsFinite(_reloadDuration) ? _reloadDuration : w.Scaled(w.ReloadSeconds);
        _reloadElapsed = 0.0;
        _pendingReloadEvents = _reloadEvents.Count == 0 ? [] : [.. _reloadEvents];
        State = WeaponState.Reloading;
        if (_timer <= 0) FinishReload();
        return true;
    }

    public void Update(double dt)
    {
        if (!(dt > 0) || _timer <= 0 || State is WeaponState.None or WeaponState.Sheathed or WeaponState.Ready) return;
        _timer -= dt;
        if (State == WeaponState.Reloading && _timer > 0)
        {
            _reloadElapsed += dt;
            RaiseDueReloadEvents();
            return;
        }
        if (_timer <= 0 && State == WeaponState.Reloading)
        {
            _reloadElapsed += dt;
            RaiseDueReloadEvents();
        }
        if (_timer > 0) return;
        _timer = 0;
        switch (State)
        {
            case WeaponState.Drawing: State = WeaponState.Ready; RaiseAnim(WeaponAnimPhase.Equip); break;
            case WeaponState.Attacking: State = WeaponState.Ready; RaiseAttackAnim(); break;
            case WeaponState.Reloading: FinishReload(); break;
            case WeaponState.Sheathing:
                State = WeaponState.Sheathed;
                RaiseAnim(WeaponAnimPhase.Sheathe);
                if (_pendingDraw) { _pendingDraw = false; Draw(); }
                break;
        }
    }

    private WeaponInfo Modded(WeaponInfo info, ItemState item)
    {
        if (_mods is null || item.Mods.Count == 0) return info;
        return ObjectModMath.Apply(info, item.Mods.SelectMany(key => _mods.Properties(key) ?? []));
    }

    private FireResult Attack(AttackKind kind, double cooldown)
    {
        var w = Weapon!;
        _timer = cooldown;
        State = cooldown > 0 ? WeaponState.Attacking : WeaponState.Ready;
        var damage = PerkDamage(w.BaseDamage);
        Attacked?.Invoke(new WeaponAttack(WeaponKey!, kind, damage, kind == AttackKind.Shot ? w.AmmoDamage : 0,
            kind == AttackKind.Shot ? w.Pellets : 1, w.Reach, w.MaxRange, kind == AttackKind.Shot ? w.Recoil : null, w.StaggerMagnitude, SneakMult: IsSneaking ? PerkSneak() : 1.0));
        return FireResult.Fired;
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

    private double PerkDamage(double baseDamage) => Perks?.WeaponDamage("Player", baseDamage) ?? baseDamage;

    private double PerkSneak()
    {
        var mult = Perks?.SneakMultiplier("Player", 1.0) ?? 1.0;
        return double.IsFinite(mult) && mult > 0 ? mult : 1.0;
    }

    private void FinishReload()
    {
        _pendingReloadEvents = _reloadEvents.Count == 0 ? [] : [.. _reloadEvents];
        _reloadElapsed = Math.Max(_reloadElapsed, _reloadDuration);
        var take = Math.Min(Weapon!.Capacity - Clip, Reserve);
        if (take > 0 && _store.Remove(Weapon.AmmoKey!, take)) Clip += take;
        State = WeaponState.Ready;
        RaiseAnim(WeaponAnimPhase.ReloadComplete);
    }

    private void RaiseAnim(WeaponAnimPhase phase) => AnimPhase?.Invoke(new WeaponAnimEvent(phase, 0.0));

    private void RaiseAttackAnim()
    {
        if (Weapon is { Kind: WeaponKind.Ranged }) RaiseAnim(WeaponAnimPhase.Fire);
    }
}
}
