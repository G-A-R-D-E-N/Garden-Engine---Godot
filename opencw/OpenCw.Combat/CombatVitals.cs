namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::OpenCommonwealth.Services.Ui.PipBoy;

public sealed class PlayerVitalsTarget : IEffectTarget
{
    private readonly PlayerVitals _vitals;
    private readonly Func<DamageResistanceProfile?>? _resistances;
    private readonly Func<DamageMitigationSettings?>? _settings;
    private readonly Func<DamageResistanceProfile?>? _effectBuffs;
    private readonly PlayerLimbs? _limbs;

    public PlayerVitalsTarget(PlayerVitals vitals, Func<DamageResistanceProfile?>? resistances = null, Func<DamageMitigationSettings?>? settings = null, Func<DamageResistanceProfile?>? effectBuffs = null, PlayerLimbs? limbs = null)
    {
        _vitals = vitals;
        _resistances = resistances;
        _settings = settings;
        _effectBuffs = effectBuffs;
        _limbs = limbs;
    }

    public PlayerVitalsTarget(PlayerVitals vitals, PlayerLimbs? limbs) : this(vitals, null, null, null, limbs) { }

    public bool IsDead => _vitals.Health <= 0;

    public bool Tracks(TrackedActorValue actorValue) => actorValue is TrackedActorValue.Health or TrackedActorValue.ActionPoints or TrackedActorValue.Rads or TrackedActorValue.RadResistExposure or TrackedActorValue.RadResistIngestion;

    public bool Tracks(string actorValue) => Tracks(Of(actorValue));

    public bool Change(TrackedActorValue actorValue, double amount)
    {
        if (IsDead || !double.IsFinite(amount) || !Tracks(actorValue)) return false;
        if (actorValue is TrackedActorValue.RadResistExposure or TrackedActorValue.RadResistIngestion)
            return _vitals.ChangeResistance(actorValue, amount);
        var delivered = amount < 0 ? MitigateHealth(actorValue, amount) : amount;
        if (actorValue == TrackedActorValue.Rads)
        {
            var beforeRads = _vitals.Rads;
            var beforeHealth = _vitals.Health;
            _vitals.AddRads(-delivered, exposure: true);
            return _vitals.Rads != beforeRads || _vitals.Health != beforeHealth;
        }
        var health = actorValue == TrackedActorValue.Health;
        var before = health ? _vitals.Health : _vitals.ActionPoints;
        if (health && amount < 0 && _limbs is not null) _vitals.DamageLimbSpread(delivered, _limbs);
        else if (health) _vitals.AddHealth(delivered);
        else _vitals.AddActionPoints(delivered);
        return (health ? _vitals.Health : _vitals.ActionPoints) != before;
    }

    public bool Change(string actorValue, double amount) => Change(Of(actorValue), amount);

    private double MitigateHealth(TrackedActorValue actorValue, double amount)
    {
        if (_resistances is null) return amount;
        var type = actorValue == TrackedActorValue.Rads ? DamageType.Radiation : DamageType.Ballistic;
        var profile = (_resistances() ?? DamageResistanceProfile.Zero).Plus(_effectBuffs?.Invoke());
        var mitigated = DamageResistanceCurve.Mitigate(-amount, type, profile, _settings?.Invoke());
        return double.IsFinite(mitigated) && mitigated > 0 ? -mitigated : 0;
    }

    private static TrackedActorValue Of(string? actorValue) =>
        Enum.TryParse<TrackedActorValue>(actorValue, true, out var value) && Enum.IsDefined(value) ? value : TrackedActorValue.None;
}

public static class PlayerHealth
{
    public static PlayerVitals? Current { get; private set; }

    public static bool GodMode { get; set; }

    private static VitalsSnapshot? _pending;
    private static double _defaultMaxHealth;
    private static double _defaultMaxActionPoints;
    private static double? _defaultEndurance;
    private static (double? Endurance, double? Agility, int Level)? _derivedFrom;

    public static VitalsSnapshot? Snapshot => Current?.Capture() ?? _pending;

    public static void ApplySnapshot(VitalsSnapshot? snapshot, int level = 1)
    {
        GodMode = false;
        _derivedFrom = null;
        _pending = Current is null ? snapshot : null;
        if (Current is { } current)
        {
            if (snapshot is null) current.ResetToFull(_defaultEndurance is { } endurance ? MaxHealthFor(endurance, level) : _defaultMaxHealth, _defaultMaxActionPoints);
            else current.Restore(snapshot);
        }
    }

    public static Func<DamageResistanceProfile?>? ResistanceProfileSource { get; set; }

    public static Func<DamageMitigationSettings?>? MitigationSettingsSource { get; set; }

    public static IEffectTarget? Target => Current is { } vitals
        ? new PlayerVitalsTarget(vitals, ResistanceProfileSource, MitigationSettingsSource, () => BuffResistances(vitals), PlayerLimbs.Current)
        : null;

    public static DamageResistanceProfile? BuffResistances(PlayerVitals vitals)
    {
        var profile = DamageResistanceProfile.Zero;
        foreach (var buff in vitals.Buffs) profile = profile.AddBuffs(new Dictionary<string, double> { [buff.ActorValue] = buff.Amount });
        return profile;
    }

    public static PlayerVitals? Attach(double maxHealth, double health, double maxActionPoints, double actionPoints)
    {
        if (!double.IsFinite(maxHealth) || maxHealth <= 0 || !double.IsFinite(health) || health <= 0)
        {
            Current = null;
            return null;
        }
        _defaultMaxHealth = maxHealth;
        _defaultMaxActionPoints = maxActionPoints;
        _defaultEndurance = null;
        _derivedFrom = null;
        Current = new PlayerVitals(maxHealth, health, maxActionPoints, actionPoints);
        if (_pending is { } saved)
        {
            Current.Restore(saved);
            _pending = null;
        }
        return Current;
    }

    public static double MaxHealthFor(double endurance, int level) =>
        Math.Floor(80 + 5 * endurance + (2.5 + endurance / 2) * (Math.Max(1, level) - 1));

    public static double MaxActionPointsFor(double agility) => 60 + 10 * agility;

    public static PlayerVitals? EnsureFrom(Func<string, double?> stored, int level = 1)
    {
        if (Current is { } held) return held;
        if (stored(VitalsActorValues.Name(TrackedActorValue.Health)) is not { } health || !double.IsFinite(health) || health <= 0)
        {
            if (_pending is { BaseMaxHealth: > 0 } saved)
                return Attach(saved.BaseMaxHealth, saved.BaseMaxHealth, saved.BaseMaxActionPoints, saved.BaseMaxActionPoints);
            return null;
        }
        var actionPoints = stored(VitalsActorValues.Name(TrackedActorValue.ActionPoints)) ?? 0;
        var endurance = Positive(stored("Endurance"));
        var maxHealth = endurance is { } baseEndurance ? MaxHealthFor(baseEndurance, level) : health;
        var maxActionPoints = Positive(stored("Agility")) is { } agility ? MaxActionPointsFor(agility) : actionPoints;
        var attached = Attach(maxHealth, maxHealth, maxActionPoints, maxActionPoints);
        if (attached is not null)
        {
            _defaultEndurance = endurance;
            if (Positive(stored(VitalsActorValues.Name(TrackedActorValue.RadResistExposure))) is { } exposure) attached.SetResistanceBase(TrackedActorValue.RadResistExposure, exposure);
            if (Positive(stored(VitalsActorValues.Name(TrackedActorValue.RadResistIngestion))) is { } ingestion) attached.SetResistanceBase(TrackedActorValue.RadResistIngestion, ingestion);
            if (stored(VitalsActorValues.Name(TrackedActorValue.Rads)) is { } rads && double.IsFinite(rads) && rads > 0) attached.AddRads(rads);
        }
        return attached;
    }

    public static void Rederive(Func<string, double?> stored, int level = 1)
    {
        if (Current is not { } vitals) return;
        var inputs = (Endurance: Positive(stored("Endurance")), Agility: Positive(stored("Agility")), Level: level);
        if (inputs == _derivedFrom) return;
        _derivedFrom = inputs;
        double? maxHealth = inputs.Endurance is { } endurance ? MaxHealthFor(endurance, level) : null;
        double? maxActionPoints = inputs.Agility is { } agility ? MaxActionPointsFor(agility) : null;
        _defaultEndurance = inputs.Endurance ?? _defaultEndurance;
        _defaultMaxActionPoints = maxActionPoints ?? _defaultMaxActionPoints;
        if (Positive(stored(VitalsActorValues.Name(TrackedActorValue.RadResistExposure))) is { } exposure) vitals.SetResistanceBase(TrackedActorValue.RadResistExposure, exposure);
        if (Positive(stored(VitalsActorValues.Name(TrackedActorValue.RadResistIngestion))) is { } ingestion) vitals.SetResistanceBase(TrackedActorValue.RadResistIngestion, ingestion);
        vitals.Rebase(maxHealth, maxActionPoints);
    }

    private static double? Positive(double? value) => value is { } number && double.IsFinite(number) && number > 0 ? number : null;

    public static void Detach()
    {
        Current = null;
        _pending = null;
        GodMode = false;
    }
}

public sealed class PlayerDeathWatch
{
    private bool _shown;

    public bool Step(PlayerVitals? vitals, Func<bool> show)
    {
        if (vitals is null || vitals.Health > 0)
        {
            _shown = false;
            return false;
        }
        if (_shown) return false;
        return _shown = show();
    }

    public void Rearm() => _shown = false;
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.PipBoy;
public enum Vital
{
    Health,
    ActionPoints,
    Rads,
}

public readonly record struct ActiveBuff(string ActorValue, double Amount, double Left, string Source = "", string Effect = "", string? SourceChemId = null, string? SourceGroupKey = null)
{
    public ActiveBuff(TrackedActorValue actorValue, double amount, double left)
        : this(ActiveBuffName(actorValue), amount, left)
    {
    }

    public TrackedActorValue Tracked =>
        Enum.TryParse<TrackedActorValue>(ActorValue, true, out var value) && Enum.IsDefined(value) ? value : TrackedActorValue.None;

    private static string ActiveBuffName(TrackedActorValue value) => value.ToString();
}

public readonly record struct PendingHeal(double Rate, double Left, Vital Target, string Source = "", string Effect = "");

public readonly record struct PendingDamage(double Rate, double Left, string Source = "", string Effect = "");

public sealed record VitalsSnapshot(double BaseMaxHealth, double BaseMaxActionPoints, double Health, double ActionPoints, double Rads, IReadOnlyList<PendingHeal> Heals, IReadOnlyList<ActiveBuff> Buffs, IReadOnlyList<AddictionState>? Addictions = null, IReadOnlyList<ChemWithdrawal>? WithdrawalDebuffs = null, double ResistExposure = 0, double ResistIngestion = 0, IReadOnlyList<PendingDamage>? Damages = null);

public sealed class PlayerVitals
{
    public PlayerVitals(double maxHealth, double health, double maxActionPoints, double actionPoints)
    {
        _maxHealth = Clean(maxHealth);
        _maxActionPoints = Clean(maxActionPoints);
        Health = Math.Min(Clean(health), MaxHealth);
        ActionPoints = Math.Min(Clean(actionPoints), MaxActionPoints);
    }

    private double _maxHealth;
    private double _maxActionPoints;
    private double _resistExposure;
    private double _resistIngestion;
    private readonly List<Heal> _heals = [];
    private readonly List<Damage> _damages = [];
    private readonly List<ActiveBuff> _buffs = [];
    private readonly ChemAddictionTracker _addiction = new();
    private IReadOnlyList<ChemWithdrawal> _withdrawalDebuffs = [];
    private readonly List<ActiveBuff> _withdrawalBuffs = [];

    private readonly record struct Heal(double Rate, double Left, Vital Target, string Source = "", string Effect = "");

    private readonly record struct Damage(double Rate, double Left, string Source = "", string Effect = "");

    public event Action? Changed;

    public IReadOnlyList<StatusEffectRow> ActiveEffects =>
        _buffs.Where(buff => buff.Source.Length > 0).Select(buff => new StatusEffectRow(buff.Source, buff.Effect, buff.ActorValue, buff.Amount, buff.Left, buff.Amount < 0))
            .Concat(_heals.Where(heal => heal.Source.Length > 0)
                .Select(heal => new StatusEffectRow(heal.Source, heal.Effect, heal.Target.ToString(), heal.Rate * heal.Left, heal.Left,
                    heal.Target == Vital.Rads ? heal.Rate > 0 : heal.Rate < 0)))
            .Concat(_damages.Where(damage => damage.Source.Length > 0)
                .Select(damage => new StatusEffectRow(damage.Source, damage.Effect, Vital.Health.ToString(), Math.Abs(damage.Rate) * damage.Left, damage.Left, true)))
            .ToArray();

    public int DispelEffect(string effect)
    {
        if (string.IsNullOrWhiteSpace(effect)) return 0;
        var removed = _buffs.RemoveAll(buff => string.Equals(buff.Effect, effect, StringComparison.OrdinalIgnoreCase))
            + _heals.RemoveAll(heal => string.Equals(heal.Effect, effect, StringComparison.OrdinalIgnoreCase))
            + _damages.RemoveAll(damage => string.Equals(damage.Effect, effect, StringComparison.OrdinalIgnoreCase));
        return FinishDispel(removed);
    }

    public int DispelFrom(string source, string effect)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(effect)) return 0;
        var removed = _buffs.RemoveAll(buff => string.Equals(buff.Source, source, StringComparison.OrdinalIgnoreCase) && string.Equals(buff.Effect, effect, StringComparison.OrdinalIgnoreCase))
            + _heals.RemoveAll(heal => string.Equals(heal.Source, source, StringComparison.OrdinalIgnoreCase) && string.Equals(heal.Effect, effect, StringComparison.OrdinalIgnoreCase))
            + _damages.RemoveAll(damage => string.Equals(damage.Source, source, StringComparison.OrdinalIgnoreCase) && string.Equals(damage.Effect, effect, StringComparison.OrdinalIgnoreCase));
        return FinishDispel(removed);
    }

    private int FinishDispel(int removed)
    {
        if (removed <= 0) return 0;
        Health = Math.Min(Health, MaxHealth);
        ActionPoints = Math.Min(ActionPoints, MaxActionPoints);
        Changed?.Invoke();
        return removed;
    }

    public double Health { get; private set; }

    public double MaxHealth => Math.Max(0, _maxHealth + Buff(TrackedActorValue.Health));

    public double RadiationFactor => Math.Clamp(RadiationSettings.RadiationCeiling(Rads), 0, 1);

    public double EffectiveMaxHealth => MaxHealth * RadiationCurve(RadiationFactor);

    public double RadiatedFraction => Math.Clamp(1 - RadiationCurve(RadiationFactor), 0, 1);

    private double RadiationCurve(double factor) => Math.Pow(Math.Clamp(factor, 0, 1), RadiationSettings.RadiationHealthCurve);

    public double ActionPoints { get; private set; }

    public double MaxActionPoints => Math.Max(0, _maxActionPoints + Buff(TrackedActorValue.ActionPoints));

    public double Rads { get; private set; }

    public IReadOnlyList<ActiveBuff> Buffs { get { var all = new List<ActiveBuff>(_buffs.Count + _withdrawalBuffs.Count); all.AddRange(_buffs); all.AddRange(_withdrawalBuffs); return all; } }

    public ChemAddictionTracker Addiction => _addiction;

    public IReadOnlyList<AddictionState> Addictions => _addiction.States;

    public bool IsWithdrawing(string groupKey) =>
        _addiction.TryGet(groupKey, out var state) && state.Phase == AddictionPhase.Withdrawing;

    public VitalsSnapshot Capture() =>
        new(_maxHealth, _maxActionPoints, Health, ActionPoints, Rads, _heals.Select(heal => new PendingHeal(heal.Rate, heal.Left, heal.Target, heal.Source, heal.Effect)).ToList(), [.. _buffs], [.. _addiction.States], _withdrawalDebuffs, _resistExposure, _resistIngestion, _damages.Select(damage => new PendingDamage(damage.Rate, damage.Left, damage.Source, damage.Effect)).ToList());

    public void Restore(VitalsSnapshot snapshot)
    {
        _maxHealth = Clean(snapshot.BaseMaxHealth);
        _maxActionPoints = Clean(snapshot.BaseMaxActionPoints);
        _buffs.Clear();
        _heals.Clear();
        _damages.Clear();
        _withdrawalBuffs.Clear();
        RestoreBuffs(snapshot);
        RestoreHeals(snapshot);
        RestoreDamages(snapshot);
        RestoreAddictions(snapshot);
        Rads = Clean(snapshot.Rads);
        _resistExposure = double.IsFinite(snapshot.ResistExposure) ? Math.Clamp(snapshot.ResistExposure, 0, 100) : 0;
        _resistIngestion = double.IsFinite(snapshot.ResistIngestion) ? Math.Clamp(snapshot.ResistIngestion, 0, 100) : 0;
        Health = Math.Min(Clean(snapshot.Health), EffectiveMaxHealth);
        ActionPoints = Math.Min(Clean(snapshot.ActionPoints), MaxActionPoints);
        Changed?.Invoke();
    }

    private void RestoreBuffs(VitalsSnapshot snapshot)
    {
        foreach (var buff in snapshot.Buffs)
            if (CleanBuff(buff) is { } clean) _buffs.Add(clean);
    }

    private static ActiveBuff? CleanBuff(ActiveBuff buff)
    {
        if (string.IsNullOrWhiteSpace(buff.ActorValue)) return null;
        if (!double.IsFinite(buff.Amount) || buff.Amount == 0) return null;
        if (!double.IsFinite(buff.Left) || buff.Left <= 0) return null;
        return buff;
    }

    private void RestoreHeals(VitalsSnapshot snapshot)
    {
        foreach (var heal in snapshot.Heals)
            if (CleanHeal(heal) is { } clean) _heals.Add(clean);
    }

    private static Heal? CleanHeal(PendingHeal heal)
    {
        if (!double.IsFinite(heal.Rate) || heal.Rate == 0) return null;
        if (heal.Rate <= 0 && heal.Target != Vital.Rads && string.IsNullOrEmpty(heal.Source)) return null;
        if (!double.IsFinite(heal.Left) || heal.Left <= 0) return null;
        if (!Enum.IsDefined(heal.Target)) return null;
        return new Heal(heal.Rate, heal.Left, heal.Target, heal.Source ?? "", heal.Effect ?? "");
    }

    private void RestoreDamages(VitalsSnapshot snapshot)
    {
        foreach (var damage in snapshot.Damages ?? [])
            if (CleanDamage(damage) is { } clean) _damages.Add(clean);
    }

    private static Damage? CleanDamage(PendingDamage damage)
    {
        if (!double.IsFinite(damage.Rate) || damage.Rate == 0) return null;
        if (!double.IsFinite(damage.Left) || damage.Left <= 0) return null;
        return new Damage(-Math.Abs(damage.Rate), damage.Left, damage.Source ?? "", damage.Effect ?? "");
    }

    private void RestoreAddictions(VitalsSnapshot snapshot)
    {
        _addiction.Restore(snapshot.Addictions ?? []);
        for (var i = 0; i < _addiction.States.Count; i++)
        {
            var state = _addiction.States[i];
            var group = state.GroupKey ?? state.ChemId;
            if (state.Phase == AddictionPhase.Buffed && !HasActiveBuffFrom(group))
                _addiction.BeginWithdrawal(group);
        }
        _withdrawalDebuffs = CleanWithdrawal(snapshot.WithdrawalDebuffs);
        _ = RebuildWithdrawal();
    }

    private static IReadOnlyList<ChemWithdrawal> CleanWithdrawal(IReadOnlyList<ChemWithdrawal>? rows)
    {
        var clean = new List<ChemWithdrawal>();
        if (rows is null) return clean;
        foreach (var row in rows)
            if (!string.IsNullOrWhiteSpace(row.GroupKey) && !string.IsNullOrWhiteSpace(row.ActorValue) && double.IsFinite(row.Amount) && row.Amount != 0) clean.Add(row);
        return clean;
    }

    public void Rebase(double? maxHealth, double? maxActionPoints)
    {
        var lost = Math.Max(0, EffectiveMaxHealth - Health);
        var spent = MaxActionPoints - ActionPoints;
        _maxHealth = Clean(maxHealth ?? _maxHealth);
        _maxActionPoints = Clean(maxActionPoints ?? _maxActionPoints);
        var ceiling = EffectiveMaxHealth;
        Health = Health > 0 ? Math.Clamp(ceiling - lost, Math.Min(1, ceiling), ceiling) : 0;
        ActionPoints = Math.Clamp(MaxActionPoints - spent, 0, MaxActionPoints);
        Changed?.Invoke();
    }

    public void ResetToFull(double maxHealth, double maxActionPoints)
    {
        _maxHealth = Clean(maxHealth);
        _maxActionPoints = Clean(maxActionPoints);
        ResetToFull();
    }

    public void ResetToFull()
    {
        _buffs.Clear();
        _heals.Clear();
        _damages.Clear();
        _withdrawalBuffs.Clear();
        _addiction.Cure();
        _withdrawalDebuffs = [];
        Rads = 0;
        Health = EffectiveMaxHealth;
        ActionPoints = MaxActionPoints;
        Changed?.Invoke();
    }

    public bool DamageLimb(LimbKind limb, double damage, PlayerLimbs limbs) =>
        DamageLimb(limb, damage, limbs, partDamageAlreadyMultiplied: false);

    public bool DamageLimb(LimbKind limb, double damage, PlayerLimbs limbs, bool partDamageAlreadyMultiplied)
    {
        ArgumentNullException.ThrowIfNull(limbs);
        if (!double.IsFinite(damage) || damage <= 0 || Health <= 0 || MaxHealth <= 0 || PlayerHealth.GodMode) return false;
        var crippled = limbs.ApplyDamage(limb, damage / MaxHealth, partDamageAlreadyMultiplied);
        AddHealth(-damage);
        return crippled;
    }

    internal void DamageLimbSpread(double signedAmount, PlayerLimbs limbs)
    {
        if (signedAmount >= 0 || !double.IsFinite(signedAmount) || MaxHealth <= 0 || Health <= 0 || PlayerHealth.GodMode) { AddHealth(signedAmount); return; }
        var tracked = limbs.All.Keys.ToArray();
        if (tracked.Length == 0) { DamageLimb(LimbKind.Head, -signedAmount, limbs); return; }
        foreach (var entry in tracked) limbs.ApplyDamage(entry, -signedAmount / MaxHealth, false);
        AddHealth(signedAmount);
    }

    public double Buff(TrackedActorValue actorValue) => Buff(actorValue.ToString());

    public double Buff(string actorValue)
    {
        var total = 0d;
        foreach (var buff in _buffs)
            if (string.Equals(buff.ActorValue, actorValue, StringComparison.OrdinalIgnoreCase)) total += buff.Amount;
        foreach (var buff in _withdrawalBuffs)
            if (string.Equals(buff.ActorValue, actorValue, StringComparison.OrdinalIgnoreCase)) total += buff.Amount;
        return total;
    }

    public bool HasActiveBuffFrom(string groupKey) => _buffs.Exists(buff => ChemAddictionTracker.Same(buff.SourceGroupKey ?? buff.SourceChemId, groupKey) || ChemAddictionTracker.Same(buff.SourceGroupKey ?? buff.SourceChemId ?? buff.Source, groupKey));

    public void AddHealth(double amount)
    {
        if (amount < 0 && PlayerHealth.GodMode) return;
        Move(Health, amount, EffectiveMaxHealth, v => Health = v);
    }

    public double ResistancePercent(TrackedActorValue actorValue) => Math.Clamp(BaseResistance(actorValue) + Buff(actorValue), 0, 100);

    public double ResistanceFactor(TrackedActorValue actorValue) => 1 - ResistancePercent(actorValue) / 100;

    private double BaseResistance(TrackedActorValue actorValue) =>
        actorValue == TrackedActorValue.RadResistExposure ? _resistExposure :
        actorValue == TrackedActorValue.RadResistIngestion ? _resistIngestion : 0;

    public void SetResistanceBase(TrackedActorValue actorValue, double percent)
    {
        if (!double.IsFinite(percent)) return;
        var clamped = Math.Clamp(percent, 0, 100);
        if (actorValue == TrackedActorValue.RadResistExposure) _resistExposure = clamped;
        else if (actorValue == TrackedActorValue.RadResistIngestion) _resistIngestion = clamped;
        else return;
        Changed?.Invoke();
    }

    public bool ChangeResistance(TrackedActorValue actorValue, double amount)
    {
        if (amount == 0 || !double.IsFinite(amount)) return false;
        if (actorValue == TrackedActorValue.RadResistExposure)
        {
            var next = Math.Clamp(_resistExposure + amount, 0, 100);
            if (next == _resistExposure) return false;
            _resistExposure = next;
        }
        else if (actorValue == TrackedActorValue.RadResistIngestion)
        {
            var next = Math.Clamp(_resistIngestion + amount, 0, 100);
            if (next == _resistIngestion) return false;
            _resistIngestion = next;
        }
        else return false;
        Changed?.Invoke();
        return true;
    }

    public void AddActionPoints(double amount) => Move(ActionPoints, amount, MaxActionPoints, v => ActionPoints = v);

    public void AddRads(double amount) => AddRads(amount, exposure: false);

    public void AddRads(double amount, bool exposure)
    {
        if (!double.IsFinite(amount)) return;
        var delta = amount > 0 && exposure ? amount * ResistanceFactor(TrackedActorValue.RadResistExposure) : amount;
        var next = Math.Max(0, Rads + delta);
        if (!double.IsFinite(next) || next == Rads) return;
        Rads = next;
        if (Health > EffectiveMaxHealth) Health = EffectiveMaxHealth;
        Changed?.Invoke();
    }

    public double IngestionFactor => ResistanceFactor(TrackedActorValue.RadResistIngestion);

    public double PendingHealth => _heals.Where(heal => heal.Target == Vital.Health && heal.Rate > 0).Sum(heal => heal.Rate * heal.Left);

    public double PendingDamage => _damages.Sum(damage => Math.Abs(damage.Rate) * damage.Left) + _heals.Where(heal => heal.Target == Vital.Health && heal.Rate < 0).Sum(heal => Math.Abs(heal.Rate) * heal.Left);

    public double PendingRads => Pending(Vital.Rads);

    public double RadsRate => _heals.Where(heal => heal.Target == Vital.Rads && heal.Rate > 0).Sum(heal => heal.Rate);

    private double Pending(Vital target) => _heals.Where(heal => heal.Target == target).Sum(heal => heal.Rate * heal.Left);

    public void QueueHeal(double total, double seconds) => Queue(total, seconds, Vital.Health);
    public void QueueHeal(double total, double seconds, string source) => Queue(total, seconds, Vital.Health, source);
    public void QueueHeal(double total, double seconds, string source, string effect) => Queue(total, seconds, Vital.Health, source, effect);

    public void QueueActionPoints(double total, double seconds) => Queue(total, seconds, Vital.ActionPoints);
    public void QueueActionPoints(double total, double seconds, string source) => Queue(total, seconds, Vital.ActionPoints, source);
    public void QueueActionPoints(double total, double seconds, string source, string effect) => Queue(total, seconds, Vital.ActionPoints, source, effect);

    public void QueueRads(double total, double seconds) => Queue(total, seconds, Vital.Rads);
    public void QueueRads(double total, double seconds, string source) => Queue(total, seconds, Vital.Rads, source);
    public void QueueRads(double total, double seconds, string source, string effect) => Queue(total, seconds, Vital.Rads, source, effect);

    public void QueueDamage(double total, double seconds)
    {
        if (!double.IsFinite(total) || total == 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        _damages.Add(new Damage(-Math.Abs(total) / seconds, seconds, "", ""));
        Changed?.Invoke();
    }
    public void QueueDamage(double total, double seconds, string source) => QueueDamage(total, seconds, source, "");
    public void QueueDamage(double total, double seconds, string source, string effect)
    {
        if (!double.IsFinite(total) || total == 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        _damages.Add(new Damage(-Math.Abs(total) / seconds, seconds, source ?? "", effect ?? ""));
        Changed?.Invoke();
    }

    private void Queue(double total, double seconds, Vital target) => Queue(total, seconds, target, "", "");
    private void Queue(double total, double seconds, Vital target, string source) => Queue(total, seconds, target, source, "");
    private void Queue(double total, double seconds, Vital target, string source, string effect)
    {
        if (!double.IsFinite(total) || total == 0 || (total < 0 && target != Vital.Rads) || !double.IsFinite(seconds) || seconds <= 0) return;
        _heals.Add(new Heal(total / seconds, seconds, target, source ?? "", effect ?? ""));
        Changed?.Invoke();
    }

    public void AddBuff(TrackedActorValue actorValue, double amount, double seconds)
    {
        if (actorValue == TrackedActorValue.None) return;
        AddBuff(actorValue.ToString(), amount, seconds);
    }

    public void AddBuff(string actorValue, double amount, double seconds) => AddBuff(actorValue, amount, seconds, "");
    public void AddBuff(string actorValue, double amount, double seconds, string source) => AddBuffFromEffect(actorValue, amount, seconds, source, "");
    public void AddBuffFromEffect(string actorValue, double amount, double seconds, string? source, string? effect)
    {
        if (!double.IsFinite(amount) || amount == 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        _buffs.Add(new ActiveBuff(actorValue, amount, seconds, source ?? "", effect ?? ""));
        Changed?.Invoke();
    }
    public void AddBuffTagged(string actorValue, double amount, double seconds, string source, string effect, string? sourceChemId, string? sourceGroupKey)
    {
        if (!double.IsFinite(amount) || amount == 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        _buffs.Add(new ActiveBuff(actorValue, amount, seconds, source ?? "", effect ?? "", sourceChemId, sourceGroupKey));
        Changed?.Invoke();
    }
    public void AddBuffAsChem(string actorValue, double amount, double seconds, string source, string effect, string sourceChemId, string sourceGroupKey)
    {
        if (!double.IsFinite(amount) || amount == 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        _buffs.Add(new ActiveBuff(actorValue, amount, seconds, source ?? "", effect ?? "", sourceChemId, sourceGroupKey));
        Changed?.Invoke();
    }

    public void AddBuff(TrackedActorValue actorValue, double amount, double seconds, string? sourceChemId, string? sourceGroupKey)
    {
        if (actorValue == TrackedActorValue.None) return;
        AddBuffTagged(actorValue.ToString(), amount, seconds, "", "", sourceChemId, sourceGroupKey);
    }

    public void SetWithdrawalDebuffs(string groupKey, IReadOnlyList<ChemWithdrawal> debuffs)
    {
        var clean = CleanWithdrawal(debuffs);
        var merged = new List<ChemWithdrawal>(_withdrawalDebuffs);
        merged.RemoveAll(row => ChemAddictionTracker.Same(row.GroupKey, groupKey));
        foreach (var row in clean) merged.Add(row.GroupKey == groupKey ? row : row with { GroupKey = groupKey });
        _withdrawalDebuffs = merged;
        if (RebuildWithdrawal()) Changed?.Invoke();
    }

    public int CureAddiction(string? groupKey = null)
    {
        var cured = _addiction.Cure(groupKey);
        if (cured == 0) return 0;
        if (!string.IsNullOrWhiteSpace(groupKey))
            _withdrawalDebuffs = _withdrawalDebuffs.Where(row => !ChemAddictionTracker.Same(row.GroupKey, groupKey)).ToList();
        else
            _withdrawalDebuffs = [];
        RebuildWithdrawal();
        Changed?.Invoke();
        return cured;
    }

    private bool RebuildWithdrawal()
    {
        var before = _withdrawalBuffs.Count;
        _withdrawalBuffs.Clear();
        foreach (var state in _addiction.States)
        {
            if (state.Phase != AddictionPhase.Withdrawing) continue;
            if (HasActiveBuffFrom(state.GroupKey ?? state.ChemId)) continue;
            foreach (var debuff in _withdrawalDebuffs)
                if (ChemAddictionTracker.Same(debuff.GroupKey, state.GroupKey ?? state.ChemId)
                    && double.IsFinite(debuff.Amount) && debuff.Amount != 0)
                    _withdrawalBuffs.Add(new ActiveBuff(debuff.ActorValue, debuff.Amount, double.PositiveInfinity, SourceChemId: state.ChemId, SourceGroupKey: state.GroupKey));
        }
        return _withdrawalBuffs.Count != before;
    }

    public void Tick(double dt)
    {
        if (!double.IsFinite(dt) || dt <= 0 || (_heals.Count == 0 && _damages.Count == 0 && _buffs.Count == 0)) return;
        var expiredGroups = ExpireBuffs(dt);
        if (Health <= 0) { _heals.Clear(); _damages.Clear(); return; }
        var gain = 0d;
        var points = 0d;
        var rads = 0d;
        var damage = 0d;
        for (var i = _heals.Count - 1; i >= 0; i--)
        {
            var step = Math.Min(dt, _heals[i].Left);
            var amount = _heals[i].Rate * step;
            if (_heals[i].Target == Vital.ActionPoints) points += amount;
            else if (_heals[i].Target == Vital.Rads) rads += amount;
            else if (amount > 0) gain += amount;
            else damage += amount;
            if (_heals[i].Left - step <= 0) _heals.RemoveAt(i);
            else _heals[i] = _heals[i] with { Left = _heals[i].Left - step };
        }
        for (var i = _damages.Count - 1; i >= 0; i--)
        {
            var step = Math.Min(dt, _damages[i].Left);
            damage += _damages[i].Rate * step;
            if (_damages[i].Left - step <= 0) _damages.RemoveAt(i);
            else _damages[i] = _damages[i] with { Left = _damages[i].Left - step };
        }
        AddHealth(damage);
        AddHealth(gain);
        AddActionPoints(points);
        AddRads(rads);
        if (Health <= 0) { _heals.Clear(); _damages.Clear(); }
        if (expiredGroups.Count > 0)
        {
            foreach (var group in expiredGroups) _addiction.BeginWithdrawal(group);
            RebuildWithdrawal();
            Health = Math.Min(Health, MaxHealth);
            ActionPoints = Math.Min(ActionPoints, MaxActionPoints);
            Changed?.Invoke();
        }
    }

    private List<string> ExpireBuffs(double dt)
    {
        var expired = new List<string>();
        if (_buffs.Count == 0) return expired;
        for (var i = _buffs.Count - 1; i >= 0; i--)
        {
            if (_buffs[i].Left - dt <= 0)
            {
                var group = _buffs[i].SourceGroupKey ?? _buffs[i].SourceChemId;
                if (group is not null) expired.Add(group);
                _buffs.RemoveAt(i);
            }
            else _buffs[i] = _buffs[i] with { Left = _buffs[i].Left - dt };
        }
        Health = Math.Min(Health, EffectiveMaxHealth);
        ActionPoints = Math.Min(ActionPoints, MaxActionPoints);
        Changed?.Invoke();
        return expired.Where(group => !HasActiveBuffFrom(group)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void SpendActionPoints(double cost)
    {
        if (double.IsFinite(cost) && cost > 0) Move(ActionPoints, -cost, MaxActionPoints, v => ActionPoints = v);
    }

    private void Move(double current, double amount, double max, Action<double> set)
    {
        if (!double.IsFinite(amount)) return;
        var next = Math.Clamp(current + amount, 0, max);
        if (next == current) return;
        set(next);
        Changed?.Invoke();
    }

    private static double Clean(double value) => double.IsFinite(value) ? Math.Max(0, value) : 0;
}
}
