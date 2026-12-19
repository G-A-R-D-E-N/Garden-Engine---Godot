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

    public PlayerVitalsTarget(PlayerVitals vitals, Func<DamageResistanceProfile?>? resistances = null, Func<DamageMitigationSettings?>? settings = null, Func<DamageResistanceProfile?>? effectBuffs = null, PlayerLimbs? limbs = null, double resistance = 0, ArmorMitigationCurve? curve = null)
    {
        _vitals = vitals ?? throw new ArgumentNullException(nameof(vitals));
        _resistances = resistances;
        _settings = settings;
        _effectBuffs = effectBuffs;
        _limbs = limbs;
        Resistance = resistance;
        Curve = curve;
    }

    public PlayerVitalsTarget(PlayerVitals vitals, double resistance, ArmorMitigationCurve? curve = null)
        : this(vitals, null, null, null, null, resistance, curve)
    {
    }

    public double Resistance { get; }

    public ArmorMitigationCurve? Curve { get; }

    public PlayerVitalsTarget(PlayerVitals vitals, PlayerLimbs? limbs) : this(vitals, null, null, null, limbs) { }

    public bool IsDead => _vitals.Health <= 0;

    public bool Tracks(TrackedActorValue actorValue) => actorValue is TrackedActorValue.Health or TrackedActorValue.ActionPoints or TrackedActorValue.Rads or TrackedActorValue.RadResistExposure or TrackedActorValue.RadResistIngestion;

    public bool Tracks(string actorValue) => Tracks(Of(actorValue));

    public bool Change(TrackedActorValue actorValue, double amount) => Change(actorValue, amount, DamageSource.Other);

    public bool Change(TrackedActorValue actorValue, double amount, DamageType? type) => Change(actorValue, amount, DamageSource.Other, type);

    public bool Change(TrackedActorValue actorValue, double amount, DamageSource source) => Change(actorValue, amount, source, null);
    public bool Change(TrackedActorValue actorValue, double amount, DamageSource source, DamageType? type) => Change(actorValue, amount, source, type, null);

    internal bool Change(TrackedActorValue actorValue, double amount, DamageSource source, DamageType? type, LimbKind? struck)
    {
        if (IsDead || !double.IsFinite(amount) || !Tracks(actorValue)) return false;
        if (actorValue is TrackedActorValue.RadResistExposure or TrackedActorValue.RadResistIngestion)
            return _vitals.ChangeResistance(actorValue, amount);
        var delivered = amount < 0 ? MitigateHealth(actorValue, amount, type) : amount;
        if (actorValue == TrackedActorValue.Rads)
        {
            var beforeRads = _vitals.Rads;
            var beforeHealth = _vitals.Health;
            _vitals.AddRads(-delivered, exposure: true);
            return _vitals.Rads != beforeRads || _vitals.Health != beforeHealth;
        }
        var health = actorValue == TrackedActorValue.Health;
        var before = health ? _vitals.Health : _vitals.ActionPoints;
        if (health && amount < 0 && _limbs is not null && struck is { } limb) _vitals.DamageStruckLimb(delivered, _limbs, limb, source);
        else if (health) _vitals.AddHealth(delivered, source);
        else _vitals.AddActionPoints(delivered);
        return (health ? _vitals.Health : _vitals.ActionPoints) != before;
    }

    public void Irradiate(double rads, double seconds)
    {
        if (IsDead || !(rads > 0) || !(seconds > 0)) return;
        _vitals.AddRads(-MitigateHealth(TrackedActorValue.Rads, -rads / seconds) * seconds, exposure: true);
    }

    public bool Change(string actorValue, double amount) => Change(Of(actorValue), amount, DamageSource.Other);

    public bool Change(string actorValue, double amount, DamageSource source) => Change(Of(actorValue), amount, source);

    public double HealthDamage(double amount) => -MitigateHealth(TrackedActorValue.Health, -amount);

    private double MitigateHealth(TrackedActorValue actorValue, double amount, DamageType? resist = null)
    {
        if (_resistances is null) return ArmorMitigated(actorValue, amount);
        var type = resist ?? (actorValue == TrackedActorValue.Rads ? DamageType.Radiation : DamageType.Ballistic);
        var profile = (_resistances() ?? DamageResistanceProfile.Zero).ApplyDeltas(_effectBuffs?.Invoke());
        var mitigated = DamageResistanceCurve.Mitigate(-amount, type, profile, _settings?.Invoke());
        return double.IsFinite(mitigated) && mitigated > 0 ? -mitigated : 0;
    }

    private double ArmorMitigated(TrackedActorValue actorValue, double amount)
    {
        if (actorValue != TrackedActorValue.Health || (Resistance <= 0 && Curve is null)) return amount;
        var mitigated = ArmorMitigation.Mitigate(-amount, Resistance, Curve);
        return double.IsFinite(mitigated) && mitigated > 0 ? -mitigated : 0;
    }

    private static TrackedActorValue Of(string? actorValue) =>
        Enum.TryParse<TrackedActorValue>(actorValue, true, out var value) && Enum.IsDefined(value) ? value : TrackedActorValue.None;
}

public sealed record PlayerVitalsCurve(double HealthBase = 80, double HealthPerEndurance = 5, double HealthPerLevelBase = 2.5, double HealthPerLevelPerEndurance = 0.5, double ActionPointsBase = 60, double ActionPointsPerAgility = 10)
{
    public static PlayerVitalsCurve Default { get; } = new();

    public bool IsDefault => this == Default;

    public double MaxHealthFor(double endurance, int level) =>
        Math.Floor(HealthBase + HealthPerEndurance * endurance + (HealthPerLevelBase + HealthPerLevelPerEndurance * endurance) * (Math.Max(1, level) - 1));

    public double MaxActionPointsFor(double agility) => ActionPointsBase + ActionPointsPerAgility * agility;
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.PipBoy;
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
    private List<ActiveBuff> _abilityBuffs = [];
    private (double Health, double ActionPoints) _clipped;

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

    public int DispelEffect(string effect) => DispelEffects([effect]);

    public int DispelEffects(IEnumerable<string> effects)
    {
        var names = effects.Where(effect => !string.IsNullOrWhiteSpace(effect)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return 0;
        bool Named(string? effect) => effect is not null && names.Contains(effect);
        var removed = _buffs.RemoveAll(buff => Named(buff.Effect))
            + _heals.RemoveAll(heal => Named(heal.Effect))
            + _damages.RemoveAll(damage => Named(damage.Effect));
        return FinishDispel(removed);
    }

    public int DispelFrom(string source, string effect, Func<double, bool>? left = null)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(effect)) return 0;
        var removed = _buffs.RemoveAll(buff => string.Equals(buff.Source, source, StringComparison.OrdinalIgnoreCase) && string.Equals(buff.Effect, effect, StringComparison.OrdinalIgnoreCase) && left?.Invoke(buff.Left) != false)
            + _heals.RemoveAll(heal => string.Equals(heal.Source, source, StringComparison.OrdinalIgnoreCase) && string.Equals(heal.Effect, effect, StringComparison.OrdinalIgnoreCase) && left?.Invoke(heal.Left) != false)
            + _damages.RemoveAll(damage => string.Equals(damage.Source, source, StringComparison.OrdinalIgnoreCase) && string.Equals(damage.Effect, effect, StringComparison.OrdinalIgnoreCase) && left?.Invoke(damage.Left) != false);
        return FinishDispel(removed);
    }

    private int FinishDispel(int removed)
    {
        if (removed <= 0) return 0;
        Health = Math.Min(Health, EffectiveMaxHealth);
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

    public IReadOnlyList<ActiveBuff> Buffs { get { var all = new List<ActiveBuff>(_buffs.Count + _withdrawalBuffs.Count); all.AddRange(_buffs); all.AddRange(_withdrawalBuffs); all.AddRange(_abilityBuffs); return all; } }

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
        _clipped = (Clean(snapshot.Health) - Health, Clean(snapshot.ActionPoints) - ActionPoints);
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
        _clipped = default;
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

    internal void DamageStruckLimb(double signedAmount, PlayerLimbs limbs, LimbKind limb, DamageSource source)
    {
        var before = Health;
        AddHealth(signedAmount, source);
        if (Health < before) limbs.ApplyDamage(limb, (before - Health) / MaxHealth);
    }

    public double Buff(TrackedActorValue actorValue) => Buff(actorValue.ToString());

    public double Buff(string actorValue) => _buffs.Concat(_withdrawalBuffs).Concat(_abilityBuffs)
        .Where(buff => string.Equals(buff.ActorValue, actorValue, StringComparison.OrdinalIgnoreCase)).Sum(buff => buff.Amount);

    public void SetAbilities(IReadOnlyList<ActiveBuff> abilities)
    {
        var clipped = _clipped;
        _clipped = default;
        if (_abilityBuffs.SequenceEqual(abilities)) return;
        _abilityBuffs = [.. abilities];
        Health = Math.Min(Health > 0 ? Health + clipped.Health : 0, EffectiveMaxHealth);
        ActionPoints = Math.Min(ActionPoints + clipped.ActionPoints, MaxActionPoints);
        Changed?.Invoke();
    }

    public bool HasActiveBuffFrom(string groupKey) => _buffs.Exists(buff => ChemAddictionTracker.Same(buff.SourceGroupKey ?? buff.SourceChemId, groupKey) || ChemAddictionTracker.Same(buff.SourceGroupKey ?? buff.SourceChemId ?? buff.Source, groupKey));

    public void AddHealth(double amount) => AddHealth(amount, DamageSource.Other);

    public void AddHealth(double amount, DamageSource source)
    {
        if (amount < 0 && PlayerHealth.GodMode) return;
        if (amount < 0) amount = -PlayerHealth.IncomingDamage(-amount, source).Damage;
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
            Health = Math.Min(Health, EffectiveMaxHealth);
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
