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

public sealed record DeathForceSettings(double MaxForce = 600, double MinForce = 100, double MaxDamage = 500)
{
    public const string MaxForceSetting = "fDeathForceForceMax";
    public const string MinForceSetting = "fDeathForceForceMin";
    public const string MaxDamageSetting = "fDeathForceDamageMax";
    public const string DismemberChanceSetting = "iDismemberLimbChance";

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
public sealed class StaggerClock(KnockbackSettings? settings = null)
{
    private KnockbackSettings _settings = settings ?? KnockbackSettings.Default;
    private double _recoverAfterSeconds;

    public StaggerState State { get; private set; }
    public double PhaseLeftSeconds { get; private set; }
    public KnockbackSettings Settings => _settings;

    public bool CanAct => State == StaggerState.Normal;
    public bool CanMove => CanAct;
    public bool CanAttack => CanAct;

    public event Action<StaggerState, StaggerState>? PhaseChanged;

    // Requires: settings is non-null; an in-flight phase keeps its remaining ticks, only later hits use the new duration.
    public void UseSettings(KnockbackSettings settings) => _settings = settings ?? throw new ArgumentNullException(nameof(settings));

    public void Reset()
    {
        PhaseLeftSeconds = 0;
        _recoverAfterSeconds = 0;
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
        switch (State)
        {
            case StaggerState.Staggered:
                PhaseLeftSeconds -= seconds;
                if (PhaseLeftSeconds <= 0) Reset();
                break;
            case StaggerState.KnockedDown:
                PhaseLeftSeconds -= seconds;
                // Invariant: the Recovering tail is the second half of this same clock.
                if (PhaseLeftSeconds > 0 && PhaseLeftSeconds <= _recoverAfterSeconds + double.Epsilon) SetState(StaggerState.Recovering);
                else if (PhaseLeftSeconds <= 0) Reset();
                break;
            case StaggerState.Recovering:
                PhaseLeftSeconds -= seconds;
                if (PhaseLeftSeconds <= 0) Reset();
                break;
        }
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
