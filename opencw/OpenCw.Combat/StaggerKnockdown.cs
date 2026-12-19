namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Globalization;

// Invariant: Normal can act, move and attack; every other phase blocks all three (the FO4 stagger/knockdown/get-up lockout).
public enum StaggerState
{
    Normal,
    Staggered,
    KnockedDown,
    Recovering,
}

public enum HitReaction
{
    None,
    Staggered,
    KnockedDown,
}

// Invariant: 0 = no reaction, 1-2 = stagger, >=3 = knockdown; the striking record's magnitude decides, never damage size.
public static class StaggerMagnitudeRules
{
    public const string WeaponStaggerPath = "WEAP\\Stagger";
    public const string ExplosionStaggerMagnitudePath = "EXPL\\StaggerMagnitude";

    public static int Clamp(int magnitude) => magnitude switch { < 0 => 0, > 4 => 4, _ => magnitude };

    public static HitReaction ReactionFor(int magnitude) => Clamp(magnitude) switch
    {
        >= 3 => HitReaction.KnockedDown,
        >= 1 => HitReaction.Staggered,
        _ => HitReaction.None,
    };

    public static int Read(Func<string, string?> field, string path)
    {
        if (field is null) return 0;
        string? text;
        try { text = field(path); } catch { return 0; }
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? Clamp(value) : 0;
    }
}

// Requires: duration/force cap come only from GMST fKnockbackTime/fKnockbackForceMax; defaults are the probed vanilla values (0.3s, 128).
public sealed record KnockbackSettings(double TimeSeconds = 0.3, double ForceMax = 128)
{
    public const string TimeSetting = "fKnockbackTime";
    public const string ForceMaxSetting = "fKnockbackForceMax";

    public static KnockbackSettings Default { get; } = new();

    public double TimeSecondsValue => double.IsFinite(TimeSeconds) && TimeSeconds > 0 ? TimeSeconds : Default.TimeSeconds;
    public double ForceMaxValue => double.IsFinite(ForceMax) && ForceMax > 0 ? ForceMax : Default.ForceMax;

    // Requires: gmstFloat maps a GMST EditorId to FloatValue text; unreadable settings keep their vanilla defaults.
    public static KnockbackSettings Read(Func<string, string?> gmstFloat)
    {
        if (gmstFloat is null) return Default;
        return new KnockbackSettings(Number(gmstFloat(TimeSetting), Default.TimeSeconds), Number(gmstFloat(ForceMaxSetting), Default.ForceMax));
    }

    private static double Number(string? text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value > 0 ? value : fallback;
}

public sealed record DeathForceSettings
{
    public const string MaxForceSetting = "fDeathForceForceMax";
    public const string MinForceSetting = "fDeathForceForceMin";
    public const string MaxDamageSetting = "fDeathForceDamageMax";
    public const string DismemberChanceSetting = "iDismemberLimbChance";

    public DeathForceSettings(double maxForce = 600, double minForce = 100, double maxDamage = 500)
    {
        MaxForce = maxForce;
        MinForce = minForce;
        MaxDamage = maxDamage;
    }

    public double MaxForce { get; init; }
    public double MinForce { get; init; }
    public double MaxDamage { get; init; }

    public static DeathForceSettings Default { get; } = new();

    public double MaxForceValue => double.IsFinite(MaxForce) && MaxForce > 0 ? MaxForce : Default.MaxForce;
    public double MinForceValue => double.IsFinite(MinForce) && MinForce >= 0 ? MinForce : Default.MinForce;
    public double MaxDamageValue => double.IsFinite(MaxDamage) && MaxDamage > 0 ? MaxDamage : Default.MaxDamage;
    public double DamageFraction(double damage) =>
        double.IsFinite(damage) && damage > 0 ? Math.Min(damage, MaxDamageValue) / MaxDamageValue : 0;
    public double ForceFor(double damage)
    {
        var span = Math.Max(0, MaxForceValue - MinForceValue);
        return MinForceValue + span * DamageFraction(damage);
    }
    public static DeathForceSettings Read(Func<string, string?> gmstFloat)
    {
        if (gmstFloat is null) return Default;
        return new DeathForceSettings(
            Number(gmstFloat(MaxForceSetting), Default.MaxForce),
            NumberOrZero(gmstFloat(MinForceSetting), Default.MinForce),
            Number(gmstFloat(MaxDamageSetting), Default.MaxDamage));
    }
    public static double DismemberChance(Func<string, string?> gmstInt)
    {
        if (gmstInt is null) return 0;
        return int.TryParse(gmstInt(DismemberChanceSetting), NumberStyles.Integer, CultureInfo.InvariantCulture, out var chance)
            ? Math.Clamp(chance, 0, 100) / 100.0
            : 0;
    }
    private static double Number(string? text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value > 0 ? value : fallback;
    private static double NumberOrZero(string? text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0 ? value : fallback;
}

public static class DeathDismemberment
{
    public static bool Severs(bool lethal, bool severable, bool explodable, bool exploded, double chance, double roll)
    {
        return Severs(lethal, severable, explodable, exploded, chance, roll, false);
    }

    public static bool Severs(bool lethal, bool severable, bool explodable, bool exploded, double chance, double roll, bool explodableAbsoluteChance)
    {
        if (!lethal) return false;
        if (exploded && explodable && !explodableAbsoluteChance) return true;
        if (exploded && explodable && explodableAbsoluteChance) return Rolled(chance, roll);
        if (!severable) return false;
        return Rolled(chance, roll);
    }

    public static bool Rolled(double chance, double roll) =>
        double.IsFinite(chance) && double.IsFinite(roll) && roll >= 0 && roll < Math.Clamp(chance, 0, 1);
}

// Invariant: one clock drives stagger and knockdown; a hit never downgrades a phase already running.
public sealed class StaggerClock
{
    private KnockbackSettings _settings;
    private double _recoverAfterSeconds;

    public StaggerClock(KnockbackSettings? settings = null)
    {
        _settings = settings ?? KnockbackSettings.Default;
    }

    public StaggerState State { get; private set; }
    public double PhaseLeftSeconds { get; private set; }
    public KnockbackSettings Settings => _settings;

    public bool CanAct => State == StaggerState.Normal;
    public bool CanMove => CanAct;
    public bool CanAttack => CanAct;

    public event Action<StaggerState, StaggerState>? PhaseChanged;

    private bool _flinchDue;

    // Constraint: true once for each hit that staggered, so later hits in the same window do not replay the flinch.
    public bool TakeFlinch()
    {
        var due = _flinchDue && State == StaggerState.Staggered;
        _flinchDue = false;
        return due;
    }

    // Requires: settings is non-null; an in-flight phase keeps its remaining ticks, only later hits use the new duration.
    public void UseSettings(KnockbackSettings settings) => _settings = settings ?? throw new ArgumentNullException(nameof(settings));

    public void Reset()
    {
        PhaseLeftSeconds = 0;
        _recoverAfterSeconds = 0;
        _flinchDue = false;
        SetState(StaggerState.Normal);
    }

    // Requires: magnitude is the already-clamped record value and the caller refused dead/invulnerable/essential-down victims.
    public HitReaction ApplyMagnitude(int magnitude)
    {
        var reaction = StaggerMagnitudeRules.ReactionFor(magnitude);
        if (reaction == HitReaction.None) return HitReaction.None;
        if (State is StaggerState.KnockedDown or StaggerState.Recovering && reaction == HitReaction.Staggered) return HitReaction.None;
        var duration = _settings.TimeSecondsValue;
        if (duration <= 0) return HitReaction.None;
        PhaseLeftSeconds = duration;
        _recoverAfterSeconds = duration * 0.5;
        _flinchDue = reaction == HitReaction.Staggered;
        SetState(reaction == HitReaction.KnockedDown ? StaggerState.KnockedDown : StaggerState.Staggered);
        return reaction;
    }

    // Requires: seconds includes the Recovering tail (its second half); both timed-knock spellings share this clock.
    public HitReaction ForceKnockdown(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return HitReaction.None;
        PhaseLeftSeconds = seconds;
        _recoverAfterSeconds = seconds * 0.5;
        SetState(StaggerState.KnockedDown);
        return HitReaction.KnockedDown;
    }

    public HitReaction ForceRecovering(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return HitReaction.None;
        PhaseLeftSeconds = seconds;
        SetState(StaggerState.Recovering);
        return HitReaction.None;
    }

    public HitReaction ForceStagger(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return HitReaction.None;
        if (State is StaggerState.KnockedDown or StaggerState.Recovering) return HitReaction.None;
        PhaseLeftSeconds = seconds;
        SetState(StaggerState.Staggered);
        return HitReaction.Staggered;
    }

    public void Tick(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return;
        if (State == StaggerState.Normal) return;
        PhaseLeftSeconds -= seconds;
        if (PhaseLeftSeconds <= 0)
        {
            Reset();
            return;
        }
        var tolerance = Math.Max(1e-9, _recoverAfterSeconds * 1e-9);
        if (State == StaggerState.KnockedDown && PhaseLeftSeconds <= _recoverAfterSeconds + tolerance)
            SetState(StaggerState.Recovering);
    }

    private void SetState(StaggerState next)
    {
        if (next == State) return;
        var previous = State;
        State = next;
        PhaseChanged?.Invoke(previous, next);
    }
}
}
