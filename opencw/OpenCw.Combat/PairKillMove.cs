namespace OpenCommonwealth.Services.Combat
{
using global::System;

public readonly record struct KillMovePlacement(double DistanceMeters, double AttackerToVictimCos, double VictimToAttackerCos)
{
    public const double MaxDistanceMeters = 2.5;
    public const double MinCos = 0.5;
}

public static class KillMovePlacementGate
{
    public static bool IsPairedReady(KillMovePlacement placement)
    {
        if (!double.IsFinite(placement.DistanceMeters) || !double.IsFinite(placement.AttackerToVictimCos) || !double.IsFinite(placement.VictimToAttackerCos)) return false;
        if (placement.DistanceMeters < 0 || placement.DistanceMeters > KillMovePlacement.MaxDistanceMeters) return false;
        return placement.AttackerToVictimCos >= KillMovePlacement.MinCos && placement.VictimToAttackerCos >= KillMovePlacement.MinCos;
    }
}

public sealed record KillMoveSettings(double? MaxHealthPercent, int? RandomPerThousand)
{
    public const string MaxHealthPercentSetting = "iKillMoveMaxHealthPercent";
    public const string MaxHealthPercentFloatSetting = "fKillMoveMaxHealthPercent";
    public const string RandomSetting = "iKillMoveRandom";

    public bool Live => MaxHealthPercent is { } percent && RandomPerThousand is { } chance
        && percent is >= 0 and <= 100 && chance is >= 0 and <= 1000;

    public double HealthFractionCap => MaxHealthPercent is { } percent ? Math.Clamp(percent, 0, 100) / 100.0 : 0;

    public int ChancePerThousandValue => RandomPerThousand is { } chance ? Math.Clamp(chance, 0, 1000) : 0;
}

public sealed record PairedIdleFacts(
    string IdleKey,
    string? AnimationFile,
    string? AnimationEvent,
    bool IsPaired,
    string? RelatedIdleKey,
    double? ReplayDelaySeconds,
    bool ConditionsPass)
{
    public bool HasPlayableSignal => !string.IsNullOrWhiteSpace(AnimationFile) || !string.IsNullOrWhiteSpace(AnimationEvent);
}

public enum KillMoveDecision
{
    SettingsMissing,
    WeaponNotMelee,
    VictimHealthUnknown,
    HealthAboveCap,
    RollMissed,
    AttackerIdleMissing,
    VictimIdleMissing,
    Ready,
}

public static class KillMoveGate
{
    public static KillMoveDecision Decide(
        KillMoveSettings settings,
        bool melee,
        double? victimHealthFraction,
        int rollPermille,
        PairedIdleFacts? attacker,
        PairedIdleFacts? victim)
    {
        if (settings is null || !settings.Live) return KillMoveDecision.SettingsMissing;
        if (!melee) return KillMoveDecision.WeaponNotMelee;
        if (victimHealthFraction is not { } fraction || !double.IsFinite(fraction)) return KillMoveDecision.VictimHealthUnknown;
        if (fraction > settings.HealthFractionCap) return KillMoveDecision.HealthAboveCap;
        if (settings.ChancePerThousandValue <= 0 || rollPermille < 0 || rollPermille >= settings.ChancePerThousandValue) return KillMoveDecision.RollMissed;
        if (attacker is null || !attacker.IsPaired || !attacker.ConditionsPass || !attacker.HasPlayableSignal) return KillMoveDecision.AttackerIdleMissing;
        if (victim is null || !victim.IsPaired || !victim.ConditionsPass || !victim.HasPlayableSignal) return KillMoveDecision.VictimIdleMissing;
        return KillMoveDecision.Ready;
    }
}

public sealed record KillMovePlan(
    string AttackerKey,
    string VictimKey,
    PairedIdleFacts AttackerIdle,
    PairedIdleFacts VictimIdle,
    double Damage,
    double DurationSeconds)
{
    public const double DefaultFallbackDurationSeconds = 3.0;

    public static KillMovePlan Create(string attackerKey, string victimKey, PairedIdleFacts attackerIdle, PairedIdleFacts victimIdle, double damage) =>
        Create(attackerKey, victimKey, attackerIdle, victimIdle, damage, DefaultFallbackDurationSeconds);

    public static KillMovePlan Create(string attackerKey, string victimKey, PairedIdleFacts attackerIdle, PairedIdleFacts victimIdle, double damage, double fallbackDurationSeconds)
    {
        var duration = Math.Max(attackerIdle.ReplayDelaySeconds ?? 0, victimIdle.ReplayDelaySeconds ?? 0);
        var fallback = double.IsFinite(fallbackDurationSeconds) && fallbackDurationSeconds > 0
            ? fallbackDurationSeconds
            : DefaultFallbackDurationSeconds;
        return new KillMovePlan(attackerKey, victimKey, attackerIdle, victimIdle, damage, double.IsFinite(duration) && duration > 0 ? duration : fallback);
    }
}

public enum KillMoveEndKind
{
    Completed,
    Interrupted,
    Aborted,
}

public enum KillMoveAdvance
{
    None,
    DamageDue,
    Ended,
}

public sealed class PairedKillMoveSession
{
    private KillMovePlan? _plan;
    private double _elapsed;

    public bool Active { get; private set; }
    public bool DamageDelivered { get; private set; }
    public string? AttackerKey => _plan?.AttackerKey;
    public string? VictimKey => _plan?.VictimKey;
    public double ElapsedSeconds => _elapsed;
    public double DurationSeconds => _plan?.DurationSeconds ?? 0;
    public double Damage => _plan?.Damage ?? 0;
    public KillMoveEndKind? EndKind { get; private set; }
    public string? EndReason { get; private set; }

    public event Action<PairedKillMoveSession>? DamageDue;
    public event Action<PairedKillMoveSession, KillMoveEndKind>? Ended;

    public bool Locks(string? attackerKey, string? victimKey) =>
        Active && attackerKey is not null && victimKey is not null
        && string.Equals(AttackerKey, attackerKey, StringComparison.OrdinalIgnoreCase)
        && string.Equals(VictimKey, victimKey, StringComparison.OrdinalIgnoreCase);

    public bool TryBegin(KillMovePlan plan)
    {
        if (Active || plan is null || string.IsNullOrWhiteSpace(plan.AttackerKey) || string.IsNullOrWhiteSpace(plan.VictimKey)) return false;
        if (string.Equals(plan.AttackerKey, plan.VictimKey, StringComparison.OrdinalIgnoreCase)) return false;
        if (!double.IsFinite(plan.Damage) || plan.Damage <= 0) return false;
        _plan = plan;
        _elapsed = 0;
        Active = true;
        DamageDelivered = false;
        EndKind = null;
        EndReason = null;
        return true;
    }

    public KillMoveAdvance Advance(double deltaSeconds, bool hitFrame)
    {
        if (!Active) return KillMoveAdvance.None;
        if (double.IsFinite(deltaSeconds) && deltaSeconds > 0) _elapsed += deltaSeconds;
        var effectiveDuration = DurationSeconds > 0 ? DurationSeconds : KillMovePlan.DefaultFallbackDurationSeconds;
        var timedOut = _elapsed >= effectiveDuration;
        if (!DamageDelivered && (hitFrame || timedOut))
        {
            DamageDelivered = true;
            DamageDue?.Invoke(this);
            if (timedOut) return Finish(KillMoveEndKind.Completed, "duration elapsed");
            return KillMoveAdvance.DamageDue;
        }
        if (DamageDelivered && timedOut) return Finish(KillMoveEndKind.Completed, "duration elapsed");
        return KillMoveAdvance.None;
    }

    public KillMoveAdvance Finish()
    {
        if (!Active) return KillMoveAdvance.None;
        return Finish(DamageDelivered ? KillMoveEndKind.Completed : KillMoveEndKind.Aborted, DamageDelivered ? "playback finished" : "playback finished before hit frame");
    }

    public bool Interrupt(string reason)
    {
        if (!Active) return false;
        Finish(KillMoveEndKind.Interrupted, string.IsNullOrWhiteSpace(reason) ? "interrupted" : reason);
        return true;
    }

    private KillMoveAdvance Finish(KillMoveEndKind kind, string reason)
    {
        Active = false;
        EndKind = kind;
        EndReason = reason;
        Ended?.Invoke(this, kind);
        return KillMoveAdvance.Ended;
    }
}
}
