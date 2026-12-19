namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::OpenCommonwealth.Services.Ui.PipBoy;

public static class PlayerHealth
{
    public static PlayerVitals? Current { get; private set; }

    public static bool GodMode { get; set; }

    public static double DamageResistance { get; set; }

    public static ArmorMitigationCurve? MitigationCurve { get; set; }

    public static PlayerVitalsCurve VitalsCurve { get; set; } = PlayerVitalsCurve.Default;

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

    public static Func<double, DamageSource, MeleeBlockOutcome>? IncomingBlockSource { get; set; }

    /* Constraint: return the whole outcome so Blocked stays readable. */
    public static MeleeBlockOutcome IncomingDamage(double amount, DamageSource source)
    {
        if (!double.IsFinite(amount) || amount <= 0) return new MeleeBlockOutcome(amount, false);
        amount = SurvivalDamage.Taken(amount, source);
        if (IncomingBlockSource is not { } block || !MeleeCombat.CanBlock(source)) return new MeleeBlockOutcome(amount, false);
        var outcome = block(amount, source);
        return double.IsFinite(outcome.Damage) && outcome.Damage >= 0 ? outcome : new MeleeBlockOutcome(amount, false);
    }

    public static IEffectTarget? Target => Current is { } vitals
        ? new PlayerVitalsTarget(vitals, ResistanceProfileSource, MitigationSettingsSource, () => BuffResistances(vitals), PlayerLimbs.Current, DamageResistance, MitigationCurve)
        : null;

    public static void Irradiate(double rads, double seconds = 1) => (Target as PlayerVitalsTarget)?.Irradiate(rads, seconds);

    public static DamageResistanceProfile? BuffResistances(PlayerVitals vitals)
    {
        double ballistic = 0, energy = 0, radiation = 0, poison = 0;
        foreach (var buff in vitals.Buffs)
            DamageResistanceBuffs.Accumulate(buff.ActorValue, buff.Amount, ref ballistic, ref energy, ref radiation, ref poison);
        return new(ballistic, energy, radiation, poison);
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

    public static double MaxHealthFor(double endurance, int level) => VitalsCurve.MaxHealthFor(endurance, level);

    public static double MaxActionPointsFor(double agility) => VitalsCurve.MaxActionPointsFor(agility);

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
        IncomingBlockSource = null;
        DamageResistance = 0;
        MitigationCurve = null;
        VitalsCurve = PlayerVitalsCurve.Default;
        _defaultEndurance = null;
        _derivedFrom = null;
    }
}
}
