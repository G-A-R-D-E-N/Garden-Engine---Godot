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

    public PlayerVitalsTarget(PlayerVitals vitals, Func<DamageResistanceProfile?>? resistances = null, Func<DamageMitigationSettings?>? settings = null, Func<DamageResistanceProfile?>? effectBuffs = null, PlayerLimbs? limbs = null, double resistance = 0)
    {
        _vitals = vitals ?? throw new ArgumentNullException(nameof(vitals));
        _resistances = resistances;
        _settings = settings;
        _effectBuffs = effectBuffs;
        _limbs = limbs;
        Resistance = resistance;
    }

    public PlayerVitalsTarget(PlayerVitals vitals, double resistance, Func<DamageMitigationSettings?>? settings = null)
        : this(vitals, null, settings, null, null, resistance)
    {
    }

    public double Resistance { get; }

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
        var delivered = amount < 0 && (actorValue != TrackedActorValue.ActionPoints || type is not null)
            ? MitigateHealth(actorValue, amount, type)
            : amount;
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
        var mitigated = -MitigateHealth(TrackedActorValue.Rads, -rads / seconds) * seconds;
        if (PlayerHealth.IncomingRadiationPerk is { } perk) mitigated = perk(mitigated);
        if (double.IsFinite(mitigated) && mitigated > 0) _vitals.AddRads(mitigated, exposure: true);
    }

    public bool Change(string actorValue, double amount) => Change(Of(actorValue), amount, DamageSource.Other);

    public bool Change(string actorValue, double amount, DamageSource source) => Change(Of(actorValue), amount, source);

    public double HealthDamage(double amount, IReadOnlyList<TypedDamageChannel>? weights = null) =>
        DamageResistanceCurve.Split(amount, weights).Sum(channel => -MitigateHealth(TrackedActorValue.Health, -channel.Amount, channel.Type));

    public double Resisted(DamageType type, double amount) => -MitigateHealth(TrackedActorValue.Health, -amount, type);

    public PlayerVitalsTarget Unresisted() => new(_vitals, null, null, null, _limbs);

    public double Health => _vitals.Health;

    public bool QueueDose(TrackedActorValue actorValue, double total, double seconds, string source, string effect)
    {
        var rads = actorValue == TrackedActorValue.Rads;
        if (IsDead || (!rads && (actorValue != TrackedActorValue.Health || PlayerHealth.GodMode))) return false;
        if (rads) total *= _vitals.ResistanceFactor(TrackedActorValue.RadResistExposure);
        if (!double.IsFinite(total) || total <= 0 || !double.IsFinite(seconds) || seconds <= 0) return false;
        if (rads) _vitals.QueueRads(total, seconds, source, effect);
        else _vitals.QueueDamage(total, seconds, source, effect);
        return true;
    }

    private double MitigateHealth(TrackedActorValue actorValue, double amount, DamageType? resist = null)
    {
        if (_resistances is null) return ArmorMitigated(actorValue, amount, resist);
        var type = resist ?? (actorValue == TrackedActorValue.Rads ? DamageType.Radiation : DamageType.Ballistic);
        var profile = (_resistances() ?? DamageResistanceProfile.Zero).ApplyDeltas(_effectBuffs?.Invoke());
        var mitigated = DamageResistanceCurve.Mitigate(-amount, type, profile, _settings?.Invoke());
        return double.IsFinite(mitigated) && mitigated > 0 ? -mitigated : 0;
    }

    private double ArmorMitigated(TrackedActorValue actorValue, double amount, DamageType? resist)
    {
        if (actorValue != TrackedActorValue.Health || Resistance <= 0 || resist is not (null or DamageType.Ballistic)) return amount;
        var mitigated = DamageResistanceCurve.Mitigate(-amount, DamageType.Ballistic, new DamageResistanceProfile(Resistance), _settings?.Invoke());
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
        HealthBase + HealthPerEndurance * endurance + (HealthPerLevelBase + HealthPerLevelPerEndurance * endurance) * (Math.Max(1, level) - 1);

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
    private readonly List<BuffEntry> _buffs = [];
    private readonly List<TrackedEffect> _trackedEffects = [];
    private long _nextEntryId;
    private readonly ChemAddictionTracker _addiction = new();
    private IReadOnlyList<ChemWithdrawal> _withdrawalDebuffs = [];
    private readonly List<ActiveBuff> _withdrawalBuffs = [];
    private List<ActiveBuff> _abilityBuffs = [];
    private (double Health, double ActionPoints) _clipped, _spent;
    private bool _irradiated, _ingested;

    public void NoteRadiation(bool ingested)
    {
        if (ingested) _ingested = true;
        else _irradiated = true;
    }

    public (bool External, bool Ingested) TakeRadiation()
    {
        var taken = (_irradiated, _ingested);
        _irradiated = _ingested = false;
        return taken;
    }

    public bool AwaitsAbilities { get; private set; }

    private bool _limitDeferred;
    private double _unhealedRads;
    private int _changeDepth;
    private readonly List<string> _pendingDerived = [];

    private readonly record struct Heal(double Rate, double Left, Vital Target, string Source = "", string Effect = "", long EntryId = 0);

    private readonly record struct Damage(double Rate, double Left, string Source = "", string Effect = "", long EntryId = 0);

    private readonly record struct BuffEntry(ActiveBuff Buff, long EntryId);

    private readonly record struct TrackedEffect(string Source, string Effect, double Magnitude, double Left, bool Hostile, bool IsDisease, long EntryId = 0);

    public event Action? Changed;

    public bool HasDisease => _trackedEffects.Any(e => e.IsDisease);

    public IReadOnlyList<StatusEffectRow> ActiveDiseases =>
        _trackedEffects.Where(e => e.IsDisease)
            .Select(e => new StatusEffectRow(e.Source, e.Effect, "Disease", e.Magnitude, e.Left, e.Hostile))
            .ToArray();

    public void AddScriptEffect(string source, string effect, double magnitude, double seconds, bool hostile, bool isDisease = false)
    {
        if (string.IsNullOrWhiteSpace(effect) || !double.IsFinite(magnitude) || double.IsNaN(seconds) || seconds <= 0) return;
        _trackedEffects.Add(new TrackedEffect(source ?? "", effect, magnitude, seconds, hostile, isDisease, ++_nextEntryId));
        Changed?.Invoke();
    }

    public void AddDisease(string source, string effect, double seconds = double.PositiveInfinity) =>
        AddScriptEffect(source, effect, 1, seconds, hostile: true, isDisease: true);

    public int CureDisease(string? source = null)
    {
        var removed = string.IsNullOrWhiteSpace(source)
            ? _trackedEffects.RemoveAll(e => e.IsDisease)
            : _trackedEffects.RemoveAll(e => e.IsDisease && string.Equals(e.Source, source, StringComparison.OrdinalIgnoreCase));
        if (removed > 0) Changed?.Invoke();
        return removed;
    }

    public event Action<string>? DerivedStatBuffChanged;

    private static bool IsDerivedStatSource(string? actorValue) =>
        string.Equals(actorValue, "Endurance", StringComparison.OrdinalIgnoreCase)
        || string.Equals(actorValue, "Strength", StringComparison.OrdinalIgnoreCase)
        || string.Equals(actorValue, "Agility", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<StatusEffectRow> ActiveEffects =>
        _buffs.Select(entry => entry.Buff).Where(buff => buff.Source.Length > 0).Select(buff => new StatusEffectRow(buff.Source, buff.Effect, buff.ActorValue, buff.Amount, buff.Left, buff.Amount < 0))
            .Concat(_heals.Where(heal => heal.Source.Length > 0)
                .Select(heal => new StatusEffectRow(heal.Source, heal.Effect, heal.Target.ToString(), heal.Target is Vital.Rads or Vital.Fatigue ? heal.Rate * heal.Left : Math.Abs(heal.Rate) * heal.Left, heal.Left,
                    heal.Target is Vital.Rads or Vital.Fatigue ? heal.Rate > 0 : heal.Rate < 0)))
            .Concat(_damages.Where(damage => damage.Source.Length > 0)
                .Select(damage => new StatusEffectRow(damage.Source, damage.Effect, Vital.Health.ToString(), Math.Abs(damage.Rate) * damage.Left, damage.Left, true)))
            .Concat(_trackedEffects.Where(effect => effect.Source.Length > 0)
                .Select(effect => new StatusEffectRow(effect.Source, effect.Effect, effect.IsDisease ? "Disease" : "Script", effect.Magnitude, effect.Left, effect.Hostile)))
            .ToArray();

    public int DispelEffect(string effect) => DispelEffects([effect]);

    public int DispelEffects(IEnumerable<string> effects)
    {
        var names = effects.Where(effect => !string.IsNullOrWhiteSpace(effect)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return 0;
        bool Named(string? effect) => effect is not null && names.Contains(effect);
        var removed = 0;
        ChangeBuffs(() => removed = _buffs.RemoveAll(entry => Named(entry.Buff.Effect)));
        removed += _heals.RemoveAll(heal => Named(heal.Effect))
            + _damages.RemoveAll(damage => Named(damage.Effect))
            + _trackedEffects.RemoveAll(tracked => Named(tracked.Effect));
        return FinishDispel(removed);
    }

    public int DispelFrom(string source, string effect, Func<double, bool>? left = null)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(effect)) return 0;
        var removed = 0;
        ChangeBuffs(() => removed = _buffs.RemoveAll(entry => string.Equals(entry.Buff.Source, source, StringComparison.OrdinalIgnoreCase) && string.Equals(entry.Buff.Effect, effect, StringComparison.OrdinalIgnoreCase) && left?.Invoke(entry.Buff.Left) != false));
        removed += _heals.RemoveAll(heal => string.Equals(heal.Source, source, StringComparison.OrdinalIgnoreCase) && string.Equals(heal.Effect, effect, StringComparison.OrdinalIgnoreCase) && left?.Invoke(heal.Left) != false)
            + _damages.RemoveAll(damage => string.Equals(damage.Source, source, StringComparison.OrdinalIgnoreCase) && string.Equals(damage.Effect, effect, StringComparison.OrdinalIgnoreCase) && left?.Invoke(damage.Left) != false)
            + _trackedEffects.RemoveAll(tracked => string.Equals(tracked.Source, source, StringComparison.OrdinalIgnoreCase) && string.Equals(tracked.Effect, effect, StringComparison.OrdinalIgnoreCase) && left?.Invoke(tracked.Left) != false);
        return FinishDispel(removed);
    }

    // Only raising buffs with a source or chem move the current value; others move the maximum alone, so no removal can grant health.
    public void ChangeBuffs(Action change)
    {
        _changeDepth++;
        var mark = Mark();
        var settled = false;
        try
        {
            change();
            Settle(mark);
            settled = true;
        }
        finally
        {
            _changeDepth--;
            if (_changeDepth == 0 && !settled) _pendingDerived.Clear();
        }
        if (_changeDepth == 0) FlushDerived();
    }

    private void NotifyDerived(string actorValue)
    {
        if (_changeDepth > 0) _pendingDerived.Add(actorValue);
        else DerivedStatBuffChanged?.Invoke(actorValue);
    }

    private void FlushDerived()
    {
        if (_pendingDerived.Count == 0) return;
        var pending = _pendingDerived.ToArray();
        _pendingDerived.Clear();
        for (var i = 0; i < pending.Length; i++) DerivedStatBuffChanged?.Invoke(pending[i]);
    }

    private (double Health, double ActionPoints, double HeldHealth, double HeldPoints, double MaxHealth, double MaxPoints) Mark() =>
        (Health, ActionPoints, Held(nameof(TrackedActorValue.Health)), Held(nameof(TrackedActorValue.ActionPoints)), EffectiveMaxHealth, EffectiveMaxActionPoints);

    private void Settle((double Health, double ActionPoints, double HeldHealth, double HeldPoints, double MaxHealth, double MaxPoints) mark)
    {
        var gained = Held(nameof(TrackedActorValue.Health)) - mark.HeldHealth;
        var points = Held(nameof(TrackedActorValue.ActionPoints)) - mark.HeldPoints;
        var (health, actionPoints) = (Health, ActionPoints);
        if (mark.Health > 0 && (gained != 0 || Health != mark.Health || EffectiveMaxHealth < mark.MaxHealth))
            Health = Math.Max(Math.Min(1, mark.Health), Math.Min(mark.Health + gained, EffectiveMaxHealth));
        if (points != 0 || ActionPoints != mark.ActionPoints || EffectiveMaxActionPoints < mark.MaxPoints)
            ActionPoints = Math.Clamp(mark.ActionPoints + points, 0, EffectiveMaxActionPoints);
        if (Health != health || ActionPoints != actionPoints) Changed?.Invoke();
    }

    private double Held(string actorValue)
    {
        var sum = 0.0;
        for (var i = 0; i < _buffs.Count; i++)
            if (_buffs[i].Buff.Amount > 0 && (_buffs[i].Buff.Source is { Length: > 0 } || _buffs[i].Buff.SourceChemId is { Length: > 0 }) && string.Equals(_buffs[i].Buff.ActorValue, actorValue, StringComparison.OrdinalIgnoreCase) && !Outranked(i))
                sum += _buffs[i].Buff.Amount;
        return sum;
    }

    private bool Outranked(int index)
    {
        var mine = _buffs[index].Buff;
        if (mine.Peak is null) return false;
        for (var i = 0; i < _buffs.Count; i++)
        {
            var other = _buffs[i].Buff;
            if (i == index || other.Peak is null || !string.Equals(other.ActorValue, mine.ActorValue, StringComparison.OrdinalIgnoreCase)) continue;
            var (theirs, own) = (Math.Abs(other.Amount), Math.Abs(mine.Amount));
            if ((theirs > own || (theirs == own && i < index))
                && mine.Peak.Split('|', StringSplitOptions.RemoveEmptyEntries).Any(keyword => other.Peak.Contains("|" + keyword + "|", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    public bool Refresh(string source, Func<string, bool> refreshable, Func<bool> apply)
    {
        var mark = _nextEntryId;
        if (!apply()) return false;
        bool Mine(string? from) => string.Equals(from, source, StringComparison.OrdinalIgnoreCase);
        var fresh = _buffs.Where(entry => entry.EntryId > mark && Mine(entry.Buff.Source)).Select(entry => entry.Buff.Effect)
            .Concat(_heals.Where(heal => heal.EntryId > mark && Mine(heal.Source)).Select(heal => heal.Effect))
            .Concat(_damages.Where(damage => damage.EntryId > mark && Mine(damage.Source)).Select(damage => damage.Effect))
            .Concat(_trackedEffects.Where(effect => effect.EntryId > mark && Mine(effect.Source)).Select(effect => effect.Effect))
            .Where(effect => !string.IsNullOrEmpty(effect) && refreshable(effect))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (fresh.Count == 0) return true;
        ChangeBuffs(() => _buffs.RemoveAll(entry => entry.EntryId <= mark && Mine(entry.Buff.Source) && fresh.Contains(entry.Buff.Effect)));
        _heals.RemoveAll(heal => heal.EntryId <= mark && Mine(heal.Source) && fresh.Contains(heal.Effect));
        _damages.RemoveAll(damage => damage.EntryId <= mark && Mine(damage.Source) && fresh.Contains(damage.Effect));
        _trackedEffects.RemoveAll(effect => effect.EntryId <= mark && Mine(effect.Source) && fresh.Contains(effect.Effect));
        Changed?.Invoke();
        return true;
    }

    private void Hold(ActiveBuff buff)
    {
        ChangeBuffs(() => _buffs.Add(new BuffEntry(buff, ++_nextEntryId)));
        if (IsDerivedStatSource(buff.ActorValue)) NotifyDerived(buff.ActorValue);
        Changed?.Invoke();
    }

    private int FinishDispel(int removed)
    {
        if (removed <= 0) return 0;
        Health = Math.Min(Health, HealthCeiling);
        ActionPoints = Math.Min(ActionPoints, EffectiveMaxActionPoints);
        NotifyDerived("Endurance");
        NotifyDerived("Agility");
        NotifyDerived("Strength");
        Changed?.Invoke();
        return removed;
    }

    private double _health;

    public double Health
    {
        get => _health;
        private set => _health = PlayerHealth.Immortal && value < 1 && value < _health && _health > 0 ? Math.Min(1, _health) : value;
    }

    public double MaxHealth => Math.Max(0, _maxHealth + Buff(TrackedActorValue.Health));

    public double PermanentMaxHealth => Math.Max(0, _maxHealth
        + Sum(_withdrawalBuffs, TrackedActorValue.Health.ToString())
        + Sum(_abilityBuffs, TrackedActorValue.Health.ToString()));

    public double EffectiveMaxHealth
    {
        get
        {
            var max = MaxHealth;
            var permanent = PermanentMaxHealth;
            if (RadiationLimit(permanent) is not { } limit)
            {
                if (Rads > 0 && RadiationSettings.PerkRadsUnread?.Invoke() == true) _limitDeferred = true;
                return max;
            }
            var capped = limit <= 0 ? 0 : Math.Max(0, max - (permanent - limit));
            if (RadiationSettings.PerkRadsUnread?.Invoke() == true)
            {
                _limitDeferred = true;
                return Math.Max(capped, Math.Min(Health, max));
            }
            return capped > 0 || !LethalCapWaits ? capped : max;
        }
    }

    private bool LethalCapWaits => PlayerHealth.GodMode || AwaitsAbilities;

    // Modifiers alone never take a living player below one health; only lethal radiation may.
    private double HealthCeiling
    {
        get
        {
            var max = EffectiveMaxHealth;
            return max > 0 || Health <= 0 || RadiationKills ? max : Math.Min(1, Health);
        }
    }

    private bool RadiationKills =>
        !LethalCapWaits && RadiationSettings.PerkRadsUnread?.Invoke() != true
        && PermanentMaxHealth > 0 && RadiationLimit(PermanentMaxHealth) is <= 0;

    public double RadiatedFraction
    {
        get
        {
            var permanent = PermanentMaxHealth;
            if (permanent <= 0 || RadiationLimit(permanent) is not { } limit) return 0;
            return Math.Clamp(1 - limit / permanent, 0, 1);
        }
    }

    private double? RadiationLimit(double permanent)
    {
        if (RadiationSettings.Rule is not { } rule) return null;
        var rads = RadiationSettings.PerkRads?.Invoke(Rads) ?? Rads;
        if (rads == 0) return null;
        return rule.HealthLimit((float)permanent, (float)rads);
    }

    public void ApplyRadiationLimit()
    {
        var limit = HealthCeiling;
        if (Health <= limit) return;
        Health = limit;
        Changed?.Invoke();
    }

    public double ActionPoints { get; private set; }

    public double MaxActionPoints => Math.Max(0, _maxActionPoints + Buff(TrackedActorValue.ActionPoints));

    public double PermanentMaxActionPoints => Math.Max(0, _maxActionPoints
        + Sum(_withdrawalBuffs, TrackedActorValue.ActionPoints.ToString())
        + Sum(_abilityBuffs, TrackedActorValue.ActionPoints.ToString()));

    public double EffectiveMaxActionPoints
    {
        get
        {
            var max = MaxActionPoints;
            var permanent = PermanentMaxActionPoints;
            if (FatigueLimit(permanent) is not { } limit) return max;
            return limit <= 0 ? 0 : Math.Max(0, max - (permanent - limit));
        }
    }

    public double Fatigue { get; private set; }

    public double FatiguedFraction
    {
        get
        {
            var permanent = PermanentMaxActionPoints;
            if (permanent <= 0 || FatigueLimit(permanent) is not { } limit) return 0;
            return Math.Clamp(1 - limit / permanent, 0, 1);
        }
    }

    private double? FatigueLimit(double permanent)
    {
        if (FatigueSettings.Rule is not { } rule) return null;
        var fatigue = FatigueSettings.PerkFatigue?.Invoke(Fatigue) ?? Fatigue;
        if (fatigue == 0) return null;
        return rule.ActionPointsLimit((float)permanent, (float)fatigue);
    }

    public void ApplyFatigueLimit()
    {
        var limit = EffectiveMaxActionPoints;
        if (ActionPoints <= limit) return;
        ActionPoints = limit;
        Changed?.Invoke();
    }

    public void AddFatigue(double amount)
    {
        if (!double.IsFinite(amount)) return;
        var next = Math.Max(0, Fatigue + amount);
        if (!double.IsFinite(next) || next == Fatigue) return;
        Fatigue = next;
        if (ActionPoints > EffectiveMaxActionPoints) ActionPoints = EffectiveMaxActionPoints;
        Changed?.Invoke();
    }

    public double Rads { get; private set; }

    public IReadOnlyList<ActiveBuff> Buffs { get { var all = new List<ActiveBuff>(_buffs.Count + _withdrawalBuffs.Count); all.AddRange(_buffs.Where((_, i) => !Outranked(i)).Select(entry => entry.Buff)); all.AddRange(_withdrawalBuffs); all.AddRange(_abilityBuffs); return all; } }

    public ChemAddictionTracker Addiction => _addiction;

    public IReadOnlyList<AddictionState> Addictions => _addiction.States;

    public bool IsWithdrawing(string groupKey) =>
        _addiction.TryGet(groupKey, out var state) && state.Phase == AddictionPhase.Withdrawing;

    public VitalsSnapshot Capture() =>
        new(_maxHealth, _maxActionPoints, Health > 0 ? Health + _clipped.Health : 0, ActionPoints + _clipped.ActionPoints, Rads, _heals.Select(heal => new PendingHeal(heal.Rate, heal.Left, heal.Target, heal.Source, heal.Effect)).ToList(), _buffs.Select(entry => entry.Buff).ToList(), [.. _addiction.States], _withdrawalDebuffs, _resistExposure, _resistIngestion, _damages.Select(damage => new PendingDamage(damage.Rate, damage.Left, damage.Source, damage.Effect)).ToList(), _spent.Health, _spent.ActionPoints, [.. _addiction.Monitors], _trackedEffects.Select(effect => new PendingTrackedEffect(effect.Source, effect.Effect, effect.Magnitude, effect.Left, effect.Hostile, effect.IsDisease)).ToList(), Fatigue);

    public void Restore(VitalsSnapshot snapshot)
    {
        _maxHealth = Clean(snapshot.BaseMaxHealth);
        _maxActionPoints = Clean(snapshot.BaseMaxActionPoints);
        _buffs.Clear();
        _heals.Clear();
        _damages.Clear();
        _withdrawalBuffs.Clear();
        _trackedEffects.Clear();
        _unhealedRads = 0;
        RestoreBuffs(snapshot);
        RestoreHeals(snapshot);
        RestoreDamages(snapshot);
        RestoreTrackedEffects(snapshot);
        RestoreAddictions(snapshot);
        Rads = Clean(snapshot.Rads);
        Fatigue = Clean(snapshot.Fatigue);
        AwaitsAbilities = Clean(snapshot.Health) > 0;
        _resistExposure = double.IsFinite(snapshot.ResistExposure) ? Math.Clamp(snapshot.ResistExposure, 0, 100) : 0;
        _resistIngestion = double.IsFinite(snapshot.ResistIngestion) ? Math.Clamp(snapshot.ResistIngestion, 0, 100) : 0;
        _spent = (Clean(snapshot.HealthSpent), Clean(snapshot.ActionPointsSpent));
        var (health, actionPoints) = (Clean(snapshot.Health), Clean(snapshot.ActionPoints));
        Fit(health, actionPoints, _spent);
        _clipped = (health - Health, actionPoints - ActionPoints);
        _ = TakeRadiation();
        Changed?.Invoke();
    }

    private void RestoreBuffs(VitalsSnapshot snapshot)
    {
        foreach (var buff in snapshot.Buffs)
            if (CleanBuff(buff) is { } clean) _buffs.Add(new BuffEntry(clean, ++_nextEntryId));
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
            if (CleanHeal(heal) is { } clean) _heals.Add(clean with { EntryId = ++_nextEntryId });
    }

    private static Heal? CleanHeal(PendingHeal heal)
    {
        if (!double.IsFinite(heal.Rate) || heal.Rate == 0) return null;
        if (heal.Rate <= 0 && heal.Target == Vital.Health && string.IsNullOrEmpty(heal.Source)) return null;
        if (!double.IsFinite(heal.Left) || heal.Left <= 0) return null;
        if (!Enum.IsDefined(heal.Target)) return null;
        return new Heal(heal.Rate, heal.Left, heal.Target, heal.Source ?? "", heal.Effect ?? "");
    }

    private void RestoreDamages(VitalsSnapshot snapshot)
    {
        foreach (var damage in snapshot.Damages ?? [])
            if (CleanDamage(damage) is { } clean) _damages.Add(clean with { EntryId = ++_nextEntryId });
    }

    private static Damage? CleanDamage(PendingDamage damage)
    {
        if (!double.IsFinite(damage.Rate) || damage.Rate == 0) return null;
        if (!double.IsFinite(damage.Left) || damage.Left <= 0) return null;
        return new Damage(-Math.Abs(damage.Rate), damage.Left, damage.Source ?? "", damage.Effect ?? "");
    }

    private void RestoreTrackedEffects(VitalsSnapshot snapshot)
    {
        foreach (var effect in snapshot.TrackedEffects ?? [])
            if (CleanTrackedEffect(effect) is { } clean) _trackedEffects.Add(clean with { EntryId = ++_nextEntryId });
    }

    private static TrackedEffect? CleanTrackedEffect(PendingTrackedEffect effect)
    {
        if (string.IsNullOrWhiteSpace(effect.Effect)) return null;
        if (!double.IsFinite(effect.Magnitude)) return null;
        if (double.IsNaN(effect.Left) || effect.Left <= 0) return null;
        if (double.IsPositiveInfinity(effect.Left) && !effect.IsDisease) return null;
        return new TrackedEffect(effect.Source ?? "", effect.Effect, effect.Magnitude, effect.Left, effect.Hostile, effect.IsDisease);
    }

    private void RestoreAddictions(VitalsSnapshot snapshot)
    {
        _addiction.Restore(snapshot.Addictions ?? []);
        _addiction.RestoreMonitors(snapshot.Monitors ?? []);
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
        var spent = Math.Max(0, EffectiveMaxActionPoints - ActionPoints);
        _maxHealth = Clean(maxHealth ?? _maxHealth);
        _maxActionPoints = Clean(maxActionPoints ?? _maxActionPoints);
        var ceiling = HealthCeiling;
        Health = Health > 0 ? Math.Clamp(ceiling - lost, Math.Min(1, ceiling), ceiling) : 0;
        var apCeiling = EffectiveMaxActionPoints;
        ActionPoints = Math.Clamp(apCeiling - spent, 0, apCeiling);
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
        _trackedEffects.Clear();
        _addiction.Cure();
        _addiction.ClearMonitors();
        _withdrawalDebuffs = [];
        _clipped = _spent = default;
        AwaitsAbilities = false;
        _unhealedRads = 0;
        _ = TakeRadiation();
        Rads = 0;
        Fatigue = 0;
        Health = EffectiveMaxHealth;
        ActionPoints = EffectiveMaxActionPoints;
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
        if (Health < before)
        {
            var limbDamage = (before - Health) / MaxHealth;
            if (PlayerHealth.IncomingLimbDamagePerk is { } perk) limbDamage = perk(limbDamage);
            if (double.IsFinite(limbDamage) && limbDamage > 0) limbs.ApplyDamage(limb, limbDamage);
        }
    }

    public double Buff(TrackedActorValue actorValue) =>
        _buffs.Count == 0 && _withdrawalBuffs.Count == 0 && _abilityBuffs.Count == 0 ? 0.0 : Buff(actorValue.ToString());

    public double Buff(string actorValue)
    {
        double sum = 0.0;
        for (int i = 0; i < _buffs.Count; i++)
            if (string.Equals(_buffs[i].Buff.ActorValue, actorValue, StringComparison.OrdinalIgnoreCase) && !Outranked(i)) sum += _buffs[i].Buff.Amount;
        return sum + Sum(_withdrawalBuffs, actorValue) + Sum(_abilityBuffs, actorValue);
    }

    public double BuffExcludingSourcePrefix(string actorValue, string prefix)
    {
        double sum = 0.0;
        for (int i = 0; i < _buffs.Count; i++)
        {
            var buff = _buffs[i].Buff;
            if (!string.Equals(buff.ActorValue, actorValue, StringComparison.OrdinalIgnoreCase) || Outranked(i)) continue;
            if (buff.Source is { } source && source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            sum += buff.Amount;
        }
        return sum + Sum(_withdrawalBuffs, actorValue) + Sum(_abilityBuffs, actorValue);
    }

    private static double Sum(List<ActiveBuff> buffs, string actorValue)
    {
        double sum = 0.0;
        for (int i = 0; i < buffs.Count; i++)
            if (string.Equals(buffs[i].ActorValue, actorValue, StringComparison.OrdinalIgnoreCase)) sum += buffs[i].Amount;
        return sum;
    }

    public void SetAbilities(IReadOnlyList<ActiveBuff> abilities, bool partial = false)
    {
        var (clipped, spent) = (_clipped, _spent);
        if (!partial)
        {
            _clipped = _spent = default;
            AwaitsAbilities = false;
        }
        if (_abilityBuffs.SequenceEqual(abilities))
        {
            ApplyRadiationLimit();
            return;
        }
        _abilityBuffs = [.. abilities];
        var health = Health > 0 ? Health + clipped.Health : 0;
        var actionPoints = ActionPoints + clipped.ActionPoints;
        Fit(health, actionPoints, spent);
        if (partial) _clipped = (health - Health, actionPoints - ActionPoints);
        Changed?.Invoke();
    }

    private void Fit(double health, double actionPoints, (double Health, double ActionPoints) spent)
    {
        Health = health;
        var limit = HealthCeiling;
        var ceiling = Math.Min(health, limit);
        var spendable = RadiationSettings.PerkRadsUnread?.Invoke() == true ? MaxHealth : limit;
        Health = Math.Max(Math.Min(1, ceiling), Math.Min(ceiling, spendable - spent.Health));
        ActionPoints = Math.Max(0, Math.Min(actionPoints, EffectiveMaxActionPoints - spent.ActionPoints));
    }

    public bool HasActiveBuffFrom(string groupKey) => _buffs.Exists(entry => ChemAddictionTracker.Same(entry.Buff.SourceGroupKey ?? entry.Buff.SourceChemId, groupKey) || ChemAddictionTracker.Same(entry.Buff.SourceGroupKey ?? entry.Buff.SourceChemId ?? entry.Buff.Source, groupKey));

    public void AddHealth(double amount) => AddHealth(amount, DamageSource.Other);

    public void AddHealth(double amount, DamageSource source)
    {
        if (amount < 0 && PlayerHealth.GodMode) return;
        if (amount < 0) amount = -PlayerHealth.IncomingDamage(-amount, source).Damage;
        Move(Health, amount, HealthCeiling, v => Health = v, ref _clipped.Health, ref _spent.Health);
    }

    internal void AddRecoverableHealthLoss(double amount, DamageSource source = DamageSource.Other)
    {
        if (!(amount < 0) || Health <= 0 || PlayerHealth.GodMode) return;
        var scaled = PlayerHealth.IncomingDamage(-amount, source).Damage;
        if (double.IsNaN(scaled) || scaled <= 0) return;
        var floor = Math.Min(1.0, Health);
        var maxLoss = Math.Max(0.0, Health - floor);
        var applied = Math.Min(scaled, maxLoss);
        if (applied > 0) Move(Health, -applied, HealthCeiling, v => Health = v, ref _clipped.Health, ref _spent.Health);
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

    public void AddActionPoints(double amount) => Move(ActionPoints, amount, EffectiveMaxActionPoints, v => ActionPoints = v, ref _clipped.ActionPoints, ref _spent.ActionPoints);

    public void AddRads(double amount) => AddRads(amount, exposure: false);

    public void AddRads(double amount, bool exposure)
    {
        if (!double.IsFinite(amount)) return;
        var delta = amount > 0 && exposure ? amount * ResistanceFactor(TrackedActorValue.RadResistExposure) : amount;
        var next = Math.Max(0, Rads + delta);
        if (!double.IsFinite(next) || next == Rads) return;
        var gained = next - Rads;
        if (exposure && next > Rads) NoteRadiation(ingested: false);
        Rads = next;
        if (gained > 0) ApplyPerkRadiationHealing(gained);
        if (Health > HealthCeiling) Health = HealthCeiling;
        Changed?.Invoke();
    }

    private void ApplyPerkRadiationHealing(double gained)
    {
        if (PlayerHealth.GodMode || Health <= 0 || RadiationSettings.PerkHealthPerRad is not { } perk) return;
        if (perk() is not { } scale) { _unhealedRads += gained; return; }
        if (scale == 0 || !double.IsFinite(scale)) return;
        var healed = (float)scale * (float)gained;
        var max = HealthCeiling;
        TrackSpending(Health + healed, healed, max, ref _clipped.Health, ref _spent.Health);
        Health = Math.Max(0, Math.Min(Health + healed, max));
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

    public void QueueFatigue(double total, double seconds) => Queue(total, seconds, Vital.Fatigue);
    public void QueueFatigue(double total, double seconds, string source) => Queue(total, seconds, Vital.Fatigue, source);
    public void QueueFatigue(double total, double seconds, string source, string effect) => Queue(total, seconds, Vital.Fatigue, source, effect);

    public void QueueDamage(double total, double seconds)
    {
        if (!double.IsFinite(total) || total == 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        _damages.Add(new Damage(-Math.Abs(total) / seconds, seconds, "", "", ++_nextEntryId));
        Changed?.Invoke();
    }
    public void QueueDamage(double total, double seconds, string source) => QueueDamage(total, seconds, source, "");
    public void QueueDamage(double total, double seconds, string source, string effect)
    {
        if (!double.IsFinite(total) || total == 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        _damages.Add(new Damage(-Math.Abs(total) / seconds, seconds, source ?? "", effect ?? "", ++_nextEntryId));
        Changed?.Invoke();
    }

    private void Queue(double total, double seconds, Vital target) => Queue(total, seconds, target, "", "");
    private void Queue(double total, double seconds, Vital target, string source) => Queue(total, seconds, target, source, "");
    private void Queue(double total, double seconds, Vital target, string source, string effect)
    {
        if (!double.IsFinite(total) || total == 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        if (total < 0 && (target == Vital.Health || (target == Vital.ActionPoints && string.IsNullOrEmpty(source)))) return;
        _heals.Add(new Heal(total / seconds, seconds, target, source ?? "", effect ?? "", ++_nextEntryId));
        Changed?.Invoke();
    }

    public void AddBuff(TrackedActorValue actorValue, double amount, double seconds)
    {
        if (actorValue == TrackedActorValue.None) return;
        AddBuff(actorValue.ToString(), amount, seconds);
    }

    public void AddBuff(string actorValue, double amount, double seconds) => AddBuff(actorValue, amount, seconds, "");
    public void AddBuff(string actorValue, double amount, double seconds, string source) => AddBuffFromEffect(actorValue, amount, seconds, source, "");
    public void AddBuffFromEffect(string actorValue, double amount, double seconds, string? source, string? effect, string? peak = null)
    {
        if (!double.IsFinite(amount) || amount == 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        Hold(new ActiveBuff(actorValue, amount, seconds, source ?? "", effect ?? "", Peak: peak));
    }
    public void AddBuffTagged(string actorValue, double amount, double seconds, string source, string effect, string? sourceChemId, string? sourceGroupKey)
    {
        if (!double.IsFinite(amount) || amount == 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        Hold(new ActiveBuff(actorValue, amount, seconds, source ?? "", effect ?? "", sourceChemId, sourceGroupKey));
    }
    public void AddBuffAsChem(string actorValue, double amount, double seconds, string source, string effect, string sourceChemId, string sourceGroupKey, string? peak = null)
    {
        if (!double.IsFinite(amount) || amount == 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        Hold(new ActiveBuff(actorValue, amount, seconds, source ?? "", effect ?? "", sourceChemId, sourceGroupKey, peak));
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
        var rebuilt = false;
        ChangeBuffs(() => rebuilt = RebuildWithdrawal());
        if (rebuilt) Changed?.Invoke();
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
        if (!double.IsFinite(dt) || dt <= 0) return;
        _addiction.TickMonitors(dt);
        if (_unhealedRads > 0)
        {
            var owed = _unhealedRads;
            _unhealedRads = 0;
            var before = Health;
            ApplyPerkRadiationHealing(owed);
            if (Health != before) Changed?.Invoke();
        }
        if (_limitDeferred)
        {
            _limitDeferred = false;
            ApplyRadiationLimit();
        }
        if (_heals.Count == 0 && _damages.Count == 0 && _buffs.Count == 0 && _trackedEffects.Count == 0) return;
        ExpireTrackedEffects(dt);
        var expiredGroups = ExpireBuffs(dt);
        if (Health <= 0) { _heals.Clear(); _damages.Clear(); return; }
        var gain = 0d;
        var points = 0d;
        var rads = 0d;
        var fatigue = 0d;
        var damage = 0d;
        for (var i = _heals.Count - 1; i >= 0; i--)
        {
            var step = Math.Min(dt, _heals[i].Left);
            var amount = _heals[i].Rate * step;
            if (_heals[i].Target == Vital.ActionPoints) points += amount;
            else if (_heals[i].Target == Vital.Rads) rads += amount;
            else if (_heals[i].Target == Vital.Fatigue) fatigue += amount;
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
        AddFatigue(fatigue);
        if (Health <= 0) { _heals.Clear(); _damages.Clear(); }
        if (expiredGroups.Count > 0)
        {
            foreach (var group in expiredGroups) _addiction.BeginWithdrawal(group);
            RebuildWithdrawal();
            Health = Math.Min(Health, HealthCeiling);
            ActionPoints = Math.Min(ActionPoints, EffectiveMaxActionPoints);
            Changed?.Invoke();
        }
    }

    private void ExpireTrackedEffects(double dt)
    {
        var removed = false;
        for (var i = _trackedEffects.Count - 1; i >= 0; i--)
        {
            if (double.IsPositiveInfinity(_trackedEffects[i].Left)) continue;
            if (_trackedEffects[i].Left - dt <= 0)
            {
                _trackedEffects.RemoveAt(i);
                removed = true;
            }
            else _trackedEffects[i] = _trackedEffects[i] with { Left = _trackedEffects[i].Left - dt };
        }
        if (removed) Changed?.Invoke();
    }

    private List<string> ExpireBuffs(double dt)
    {
        var expired = new List<string>();
        var derivedExpired = new List<string>();
        if (_buffs.Count == 0) return expired;
        var mark = Mark();
        for (var i = _buffs.Count - 1; i >= 0; i--)
        {
            if (_buffs[i].Buff.Left - dt <= 0)
            {
                var group = _buffs[i].Buff.SourceGroupKey ?? _buffs[i].Buff.SourceChemId;
                if (group is not null) expired.Add(group);
                if (IsDerivedStatSource(_buffs[i].Buff.ActorValue)) derivedExpired.Add(_buffs[i].Buff.ActorValue);
                _buffs.RemoveAt(i);
            }
            else _buffs[i] = _buffs[i] with { Buff = _buffs[i].Buff with { Left = _buffs[i].Buff.Left - dt } };
        }
        Settle(mark);
        Health = Math.Min(Health, HealthCeiling);
        ActionPoints = Math.Min(ActionPoints, EffectiveMaxActionPoints);
        for (var i = 0; i < derivedExpired.Count; i++) DerivedStatBuffChanged?.Invoke(derivedExpired[i]);
        Changed?.Invoke();
        return expired.Where(group => !HasActiveBuffFrom(group)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void SpendActionPoints(double cost)
    {
        if (double.IsFinite(cost) && cost > 0) Move(ActionPoints, -cost, EffectiveMaxActionPoints, v => ActionPoints = v, ref _clipped.ActionPoints, ref _spent.ActionPoints);
    }

    private void Move(double current, double amount, double max, Action<double> set, ref double held, ref double spent)
    {
        if (!double.IsFinite(amount)) return;
        TrackSpending(current + amount, amount, max, ref held, ref spent);
        var next = Math.Clamp(current + amount, 0, max);
        if (next == current) return;
        set(next);
        Changed?.Invoke();
    }

    private void TrackSpending(double wanted, double amount, double max, ref double held, ref double spent)
    {
        if (_clipped == (0, 0) && _spent == (0, 0)) return;
        held += Math.Max(0, wanted - max);
        spent = Math.Max(0, spent - amount);
    }

    private static double Clean(double value) => double.IsFinite(value) ? Math.Max(0, value) : 0;
}
}
