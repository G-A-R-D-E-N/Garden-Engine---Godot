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

public sealed record DeathForceRange(double DamageMin, double DamageMax, double ForceMin, double ForceMax)
{
    public double ForceFor(double damage)
    {
        var span = DamageMax - DamageMin;
        var fraction = span > 0 && double.IsFinite(damage) ? Math.Clamp((Math.Abs(damage) - DamageMin) / span, 0, 1) : 0;
        var force = ForceMin + (ForceMax - ForceMin) * fraction;
        return double.IsFinite(force) && force > 0 ? force : 0;
    }
}

public sealed record DeathForceSettings(DeathForceRange Melee, DeathForceRange Ranged, double MassBase = 0, double MassMult = 0)
{
    public const string MassBaseSetting = "fDeathForceMassBase";
    public const string MassMultSetting = "fDeathForceMassMult";

    public static DeathForceSettings None { get; } = new(new(0, 0, 0, 0), new(0, 0, 0, 0));

    public static DeathForceSettings Read(Func<string, double?> setting)
    {
        DeathForceRange Range(string prefix) => new(
            setting(prefix + "DamageMin") ?? 0, setting(prefix + "DamageMax") ?? 0,
            setting(prefix + "ForceMin") ?? 0, setting(prefix + "ForceMax") ?? 0);
        return new DeathForceSettings(
            Range("fDeathForce"),
            Range("fDeathForceRanged"),
            setting(MassBaseSetting) ?? 0,
            setting(MassMultSetting) ?? 0);
    }

    public double ForceFor(double damage, bool ranged) => (ranged ? Ranged : Melee).ForceFor(damage);

    public double ForceFor(double damage, bool ranged, double actorMass, double forceMultiplier = 1.0)
    {
        var baseForce = ForceFor(damage, ranged);
        if (!(baseForce > 0) || !double.IsFinite(forceMultiplier) || !(forceMultiplier > 0)) return 0;
        var mass = double.IsFinite(actorMass) && actorMass > 0 ? actorMass : 0;
        var denom = mass * MassMult + MassBase;
        var scaled = denom > 0 && double.IsFinite(denom) ? baseForce * forceMultiplier / denom : baseForce * forceMultiplier;
        return double.IsFinite(scaled) && scaled > 0 ? scaled : 0;
    }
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

    public HitReaction RestoreKnockdown(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return HitReaction.None;
        var halfDefault = _settings.TimeSecondsValue * 0.5;
        PhaseLeftSeconds = seconds;
        _recoverAfterSeconds = halfDefault > 0 && seconds > halfDefault ? halfDefault : seconds * 0.5;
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

    // Constraint: call before Tick when a get-up has to run, so one long step cannot skip the Recovering phase.
    public void KeepGetUpTail(double seconds)
    {
        if (State == StaggerState.KnockedDown && PhaseLeftSeconds <= seconds) ForceRecovering(seconds * 2);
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
