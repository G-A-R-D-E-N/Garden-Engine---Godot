namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::System.Numerics;
using global::OpenCommonwealth.Services.Conditions;

public sealed record PairedIdle(string Key, string? AnimationFile, string? AnimationEvent, string? ParentKey, IReadOnlyDictionary<string, string?> Fields, IReadOnlyList<PairedCondition> Conditions, bool IsKillmove, bool IsStealthKill, bool IsPaired, string? PartnerKey);

public sealed record PairedCondition(CtdaRule Rule, string? FunctionName, string? Param1Key, string? GlobalKey, string? ReferenceKey, int? Param1Raw = null);

public enum PairedRole { Subject, Target, Reference }

public interface IPairedConditionFacts
{
    double? Level(PairedRole role);

    bool? HasKeyword(PairedRole role, string keywordKey);

    bool? IsForm(PairedRole role, string formKey);

    bool? IsRace(PairedRole role, string raceKey);

    int? Sex(PairedRole role);

    double? Global(string globalKey);
}

public enum PairedSettingKind { Chance, Duration, HealthThreshold, Separation, SneakMultiplier }

public sealed record PairedSettings
{
    public PairedSettings(double chance, double? durationSeconds, double? healthThreshold, double? separationMeters, double? sneakMultiplier = null)
    {
        Chance = chance;
        DurationSeconds = durationSeconds;
        HealthThreshold = healthThreshold;
        SeparationMeters = separationMeters;
        SneakMultiplier = sneakMultiplier;
    }

    public double Chance { get; init; }
    public double? DurationSeconds { get; init; }
    public double? HealthThreshold { get; init; }
    public double? SeparationMeters { get; init; }
    public double? SneakMultiplier { get; init; }

    public static PairedSettings Empty { get; } = new(0, null, null, null, null);

    public static PairedSettings FromClassified(IEnumerable<(PairedSettingKind Kind, double? Value)> rows) => FromClassified(rows, []);
    private static PairedSettings FromClassified(IEnumerable<(PairedSettingKind Kind, double? Value)> rows, object[] _)
    {
        if (rows is null) return Empty;
        double? Pick(PairedSettingKind kind) => rows
            .Where(row => row.Kind == kind)
            .Select(row => row.Value)
            .FirstOrDefault(value => value is { } number && double.IsFinite(number));
        return new PairedSettings(
            ChanceOf(Pick(PairedSettingKind.Chance)),
            Positive(Pick(PairedSettingKind.Duration)),
            Fraction(Pick(PairedSettingKind.HealthThreshold)),
            SeparationOf(Pick(PairedSettingKind.Separation)),
            Positive(Pick(PairedSettingKind.SneakMultiplier)));
    }
    private static double ChanceOf(double? raw) => raw is { } value ? Math.Clamp(value > 1 && value <= 100 ? value / 100 : value, 0, 1) : 0;
    private static double? Positive(double? raw) => raw is { } value && value > 0 && double.IsFinite(value) ? value : null;
    private static double? Fraction(double? raw) => raw is { } value && value >= 0 && value <= 1 ? value : null;
    private static double? SeparationOf(double? raw) => Positive(raw) is { } value ? Math.Clamp(value, 0.3, 5) : null;

    public double SneakMultiplierValue => SneakMultiplier is { } value && double.IsFinite(value) && value > 0 ? value : 1;
}

public enum PairedTriggerKind { LethalMelee, StealthStrike, ExplicitIdle }

public sealed record PairedRequest(PairedTriggerKind Kind, string AttackerKey, string VictimKey, bool WeaponIsMelee, bool AttackerSneaking, bool DamageWouldKill, bool VictimCanDie, double? VictimHealthFraction, string? ExplicitIdleKey, double PendingDamage = 0, IReadOnlyList<TypedDamageChannel>? Channels = null);

public sealed record PairedChoice(PairedIdle AttackerIdle, PairedIdle? VictimIdle, PairedTriggerKind Kind, double PendingDamage, IReadOnlyList<TypedDamageChannel>? Channels = null);

public static class PairedTrigger
{
    public static PairedChoice? Evaluate(PairedRequest request, IReadOnlyList<PairedIdle> candidates, PairedSettings settings, IPairedConditionFacts? facts, Func<double> roll, uint playerReference = 0)
    {
        if (!Usable(request, candidates, settings, roll)) return null;
        if (request.Kind == PairedTriggerKind.ExplicitIdle) return Explicit(request, candidates, facts, playerReference);
        return Rolled(request, candidates, settings, facts, roll, playerReference);
    }
    private static bool Usable(PairedRequest request, IReadOnlyList<PairedIdle> candidates, PairedSettings settings, Func<double> roll)
    {
        if (request is null || candidates is null || settings is null || roll is null) return false;
        if (string.IsNullOrWhiteSpace(request.AttackerKey) || string.IsNullOrWhiteSpace(request.VictimKey)) return false;
        if (string.Equals(request.AttackerKey, request.VictimKey, StringComparison.OrdinalIgnoreCase)) return false;
        return Gate(request, settings);
    }
    private static bool Gate(PairedRequest request, PairedSettings settings)
    {
        if (request.Kind != PairedTriggerKind.ExplicitIdle && !HealthUsable(request)) return false;
        if (settings.HealthThreshold is { } threshold && request.Kind == PairedTriggerKind.LethalMelee && request.VictimHealthFraction is { } present && present > threshold) return false;
        if (request.Kind == PairedTriggerKind.LethalMelee && (!request.WeaponIsMelee || !request.DamageWouldKill)) return false;
        return request.Kind != PairedTriggerKind.StealthStrike || request.AttackerSneaking;
    }
    private static bool HealthUsable(PairedRequest request) =>
        request.VictimCanDie && request.VictimHealthFraction is { } fraction && double.IsFinite(fraction) && fraction >= 0 && fraction <= 1;
    private static PairedChoice? Explicit(PairedRequest request, IReadOnlyList<PairedIdle> candidates, IPairedConditionFacts? facts, uint playerReference)
    {
        if (string.IsNullOrWhiteSpace(request.ExplicitIdleKey)) return null;
        var chosen = candidates.FirstOrDefault(idle => string.Equals(idle.Key, request.ExplicitIdleKey, StringComparison.OrdinalIgnoreCase));
        if (chosen is null || !ConditionsPass(chosen, facts, playerReference)) return null;
        var chosenVictim = VictimSide(chosen, candidates);
        if (chosenVictim is not null && !ConditionsPass(chosenVictim, facts, playerReference)) return null;
        return new PairedChoice(chosen, chosenVictim, request.Kind, request.PendingDamage, request.Channels);
    }
    private static PairedChoice? Rolled(PairedRequest request, IReadOnlyList<PairedIdle> candidates, PairedSettings settings, IPairedConditionFacts? facts, Func<double> roll, uint playerReference)
    {
        if (settings.Chance <= 0) return null;
        var rolled = roll();
        if (!double.IsFinite(rolled) || rolled < 0 || rolled >= settings.Chance) return null;
        foreach (var idle in candidates.OrderBy(idle => idle.Key, StringComparer.OrdinalIgnoreCase))
        {
            var eligible = request.Kind == PairedTriggerKind.StealthStrike
                ? idle.IsStealthKill || idle.IsKillmove
                : idle.IsKillmove;
            if (!eligible) continue;
            if (!ConditionsPass(idle, facts, playerReference)) continue;
            var victim = VictimSide(idle, candidates);
            if (victim is not null && !ConditionsPass(victim, facts, playerReference)) continue;
            return new PairedChoice(idle, victim, request.Kind, request.PendingDamage, request.Channels);
        }
        return null;
    }

    private static PairedIdle? VictimSide(PairedIdle attacker, IReadOnlyList<PairedIdle> candidates) =>
        attacker.PartnerKey is { } partner ? candidates.FirstOrDefault(idle => string.Equals(idle.Key, partner, StringComparison.OrdinalIgnoreCase)) : null;

    public static bool ConditionsPass(PairedIdle idle, IPairedConditionFacts? facts, uint playerReference = 0)
    {
        ArgumentNullException.ThrowIfNull(idle);
        if (idle.Conditions.Count == 0) return true;
        if (facts is null) return false;
        var rules = new List<CtdaRule>(idle.Conditions.Count);
        var inputs = new List<CtdaInput>(idle.Conditions.Count);
        foreach (var condition in idle.Conditions)
        {
            rules.Add(condition.Rule);
            var role = RoleOf(condition, playerReference);
            var value = role is { } pairedRole ? ValueOf(condition, pairedRole, facts) : null;
            inputs.Add(value is null ? CtdaEvaluator.Unknown : CtdaEvaluator.Input(condition.Rule, value, () => condition.GlobalKey is { } global ? facts.Global(global) : null));
        }
        return CtdaEvaluator.Evaluate(rules, inputs).Verdict == CtdaVerdict.True;
    }

    private static PairedRole? RoleOf(PairedCondition condition, uint playerReference) => condition.Rule.RunOn switch
    {
        1 => PairedRole.Target,
        2 when condition.Rule.Reference == playerReference => PairedRole.Reference,
        0 => PairedRole.Subject,
        _ => null,
    };

    private static double? ValueOf(PairedCondition condition, PairedRole role, IPairedConditionFacts facts) => condition.FunctionName switch
    {
        "GetLevel" => facts.Level(role),
        "HasKeyword" => condition.Param1Key is { } keyword ? Bool(facts.HasKeyword(role, keyword)) : null,
        "GetIsID" => condition.Param1Key is { } form ? Bool(facts.IsForm(role, form)) : null,
        "GetRace" or "GetIsRace" => condition.Param1Key is { } race ? Bool(facts.IsRace(role, race)) : null,
        "GetIsSex" => facts.Sex(role) is { } sex && condition.Param1Raw is { } wanted ? Bool(sex == wanted) : null,
        "GetGlobalValue" => condition.Param1Key is { } global ? facts.Global(global) : null,
        "GetDead" => 0,
        _ => null,
    };

    private static double? Bool(bool? value) => value is { } known ? known ? 1 : 0 : null;
}

public static class PairedAlignment
{
    public static Vector3 Facing(double yawRadians)
    {
        var yaw = double.IsFinite(yawRadians) ? yawRadians : 0;
        return new((float)Math.Sin(yaw), 0, (float)Math.Cos(yaw));
    }

    public static double YawToward(Vector3 from, Vector3 to)
    {
        var delta = to - from;
        delta.Y = 0;
        return delta.LengthSquared() < 1e-8 ? 0 : Math.Atan2(delta.X, delta.Z);
    }

    public static (Vector3 AttackerPosition, double AttackerYaw, double VictimYaw) Align(Vector3 attackerPosition, Vector3 victimPosition, double attackerYaw, double victimYaw, double separationMeters)
    {
        var offset = attackerPosition - victimPosition;
        offset.Y = 0;
        var lengthSq = offset.LengthSquared();
        var current = float.IsFinite(lengthSq) ? MathF.Sqrt(lengthSq) : 0f;
        var direction = current > 1e-4f ? offset / current : Facing(attackerYaw);
        var separation = double.IsFinite(separationMeters) && separationMeters >= 0 ? separationMeters : current;
        var placed = victimPosition + direction * (float)separation;
        placed.Y = victimPosition.Y;
        var planar = placed - victimPosition;
        planar.Y = 0;
        if (planar.LengthSquared() < 1e-8)
        {
            var safeAttackerYaw = double.IsFinite(attackerYaw) ? attackerYaw : 0;
            var safeVictimYaw = double.IsFinite(victimYaw) ? victimYaw : 0;
            return (placed, safeAttackerYaw, safeVictimYaw);
        }
        return (placed, YawToward(placed, victimPosition), YawToward(victimPosition, placed));
    }
}

public enum PairedPhase { Aligning, Playing, Done, Cancelled }

public sealed class PairedSession
{
    private readonly SurvivalDamageScales _admitted = SurvivalDamage.Scales;

    public PairedSession(PairedChoice choice, string attackerKey, string victimKey, double durationSeconds)
    {
        Choice = choice ?? throw new ArgumentNullException(nameof(choice));
        AttackerKey = attackerKey;
        VictimKey = victimKey;
        DurationSeconds = durationSeconds;
    }

    public PairedChoice Choice { get; }
    public string AttackerKey { get; }
    public string VictimKey { get; }
    public double DurationSecondsValue => double.IsFinite(DurationSeconds) && DurationSeconds > 0 ? DurationSeconds : 0;
    public double DurationSeconds { get; }
    public double ElapsedSeconds { get; private set; }
    public PairedPhase Phase { get; private set; } = PairedPhase.Playing;
    public bool Locked => Phase == PairedPhase.Playing;
    public bool Completed => Phase == PairedPhase.Done;
    public bool Cancelled => Phase == PairedPhase.Cancelled;
    public string? CancelReason { get; private set; }

    public event Action<PairedSession>? CompletedNow;
    public event Action<PairedSession>? CancelledNow;

    public bool Tick(double seconds)
    {
        if (Phase != PairedPhase.Playing || !double.IsFinite(seconds) || seconds < 0) return false;
        ElapsedSeconds += seconds;
        if (DurationSecondsValue <= 0) return false;
        if (ElapsedSeconds < DurationSecondsValue) return false;
        return CompleteNow();
    }

    public bool CompleteNow()
    {
        if (Phase != PairedPhase.Playing) return false;
        Phase = PairedPhase.Done;
        SurvivalDamage.DeliverAt(_admitted, () => CompletedNow?.Invoke(this));
        return true;
    }

    public void Cancel(string reason)
    {
        if (Phase != PairedPhase.Playing) return;
        Phase = PairedPhase.Cancelled;
        CancelReason = string.IsNullOrWhiteSpace(reason) ? "cancelled" : reason;
        CancelledNow?.Invoke(this);
    }
}
}
