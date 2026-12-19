using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.PipBoy;

namespace OpenCommonwealth.Services.Combat;

public enum TrackedActorValue
{
    None,
    Strength,
    Perception,
    Endurance,
    Charisma,
    Intelligence,
    Agility,
    Luck,
    DamageResist,
    EnergyResist,
    CarryWeight,
    Health,
    ActionPoints,
    Rads,
    RadResistExposure,
    RadResistIngestion,
    Untracked,
}

public enum MagicEffectKind
{
    Other = -1,
    ValueModifier = 0,
    CureAddiction = 1,
    Stimpak = 2,
    PeakValueModifier = 3,
    Fortify = 4,
}

public sealed record MagicEffectInfo(MagicEffectKind Archetype, uint Flags, TrackedActorValue ActorValue, int Conditions = 0, string? ActorValueEditorId = null, string? ResistActorValue = null, IReadOnlyList<string>? Keywords = null)
{
    public MagicEffectInfo(MagicEffectKind archetype, uint flags, string? actorValue, int conditions = 0, string? resistActorValue = null, IReadOnlyList<string>? keywords = null)
        : this(archetype, flags, ParseTracked(actorValue), conditions, actorValue, resistActorValue, keywords)
    {
    }

    public string? ActorValueKey { get; init; }

    public string? ActorValueName => ActorValueEditorId ?? (ActorValue is TrackedActorValue.None or TrackedActorValue.Untracked ? null : ActorValue.ToString());

    public bool FixesAddiction => Archetype == MagicEffectKind.CureAddiction;

    public bool Equals(MagicEffectInfo? other) =>
        other is not null && Archetype == other.Archetype && Flags == other.Flags && ActorValue == other.ActorValue && Conditions == other.Conditions;

    public override int GetHashCode() => HashCode.Combine(Archetype, Flags, ActorValue, Conditions);

    private static TrackedActorValue ParseTracked(string? actorValue)
    {
        if (string.IsNullOrWhiteSpace(actorValue)) return TrackedActorValue.None;
        if (Enum.TryParse<TrackedActorValue>(actorValue, ignoreCase: true, out var parsed)
            && parsed is not (TrackedActorValue.None or TrackedActorValue.Untracked))
            return parsed;
        return TrackedActorValue.Untracked;
    }
}

public interface IArchetypeSchema
{
    IReadOnlyList<(string Name, uint Value)> Members(string signature, string path);
}

public static class MagicEffectArchetypes
{
    private static IArchetypeSchema? _schema;

    public static IArchetypeSchema? Schema
    {
        get => _schema;
        set => _schema = value;
    }

    public static MagicEffectKind KindOf(uint code, IArchetypeSchema? schema = null) =>
        TryGetValue(code, out var schemaKind, schema) ? schemaKind : MagicEffectKind.Other;

    public static bool TryGetValue(uint code, out MagicEffectKind kind, IArchetypeSchema? schema = null)
    {
        kind = MagicEffectKind.Other;
        var active = schema ?? _schema;
        if (active is null) return false;
        foreach (var (name, value) in active.Members("MGEF", "MGEF\\Archetype"))
        {
            if (value != code) continue;
            kind = KindOfName(name);
            return kind != MagicEffectKind.Other;
        }
        return false;
    }

    public static MagicEffectKind KindOfName(string? name)
    {
        if (string.Equals(name, nameof(MagicEffectKind.ValueModifier), StringComparison.OrdinalIgnoreCase)) return MagicEffectKind.ValueModifier;
        if (string.Equals(name, nameof(MagicEffectKind.Fortify), StringComparison.OrdinalIgnoreCase)) return MagicEffectKind.Fortify;
        if (string.Equals(name, nameof(MagicEffectKind.CureAddiction), StringComparison.OrdinalIgnoreCase)) return MagicEffectKind.CureAddiction;
        if (string.Equals(name, nameof(MagicEffectKind.Stimpak), StringComparison.OrdinalIgnoreCase)) return MagicEffectKind.Stimpak;
        if (string.Equals(name, nameof(MagicEffectKind.PeakValueModifier), StringComparison.OrdinalIgnoreCase)) return MagicEffectKind.PeakValueModifier;
        if (string.Equals(name, "Value Modifier", StringComparison.OrdinalIgnoreCase)) return MagicEffectKind.ValueModifier;
        if (string.Equals(name, "Cure Addiction", StringComparison.OrdinalIgnoreCase)) return MagicEffectKind.CureAddiction;
        if (string.Equals(name, "Peak Value Modifier", StringComparison.OrdinalIgnoreCase)) return MagicEffectKind.PeakValueModifier;
        return MagicEffectKind.Other;
    }
}

public interface IMagicEffectRecords
{
    MagicEffectInfo? Of(string effectKey);

    string Label(string effectKey) => effectKey;
}

public sealed record StatusEffectRow(string Source, string Effect, string ActorValue, double Magnitude, double RemainingSeconds, bool Hostile);

public static class VitalsEffects
{
    public const uint HostileFlag = 1u << 0;
    public const uint DetrimentalFlag = 1u << 2;

    private static bool IsBuffable(TrackedActorValue value) => value is not (TrackedActorValue.None or TrackedActorValue.Rads or TrackedActorValue.Untracked);

    private static bool IsRadResist(TrackedActorValue value) => value is TrackedActorValue.RadResistExposure or TrackedActorValue.RadResistIngestion;

    internal readonly record struct ChemBinding(ChemDefinition Chem, double? Roll)
    {
        public string? Group => string.IsNullOrWhiteSpace(Chem.ChemId) ? null : ChemAddictionTracker.GroupOf(Chem);
    }

    internal readonly record struct Options(Func<string, double?>? Resist = null, ChemBinding Binding = default, DamageMitigationSettings? Mitigation = null);

    internal readonly record struct Context(PlayerVitals Vitals, IReadOnlyList<ConsumableEffect> Effects, IMagicEffectRecords Records, string Source = "", bool? Hostile = null, Options Options = default)
    {
        public static Context For(DeliveryRequest request) =>
            new(request.Vitals, request.Effects, request.Records, request.Source ?? "", request.Hostile, new Options(request.Resist, request.Binding, request.Mitigation));
    }

    internal readonly record struct DeliveryRequest(PlayerVitals Vitals, IReadOnlyList<ConsumableEffect> Effects, IMagicEffectRecords Records)
    {
        public string Source { get; init; } = "";
        public bool? Hostile { get; init; }
        public Func<string, double?>? Resist { get; init; }
        public ChemBinding Binding { get; init; }
        public DamageMitigationSettings? Mitigation { get; init; }
    }

    private readonly record struct Delivery(ConsumableEffect Effect, Plan Plan, TrackedActorValue Target);

    public static bool Apply(PlayerVitals vitals, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records) =>
        ApplyCore(new Context(vitals, effects, records));

    public static bool Apply(PlayerVitals vitals, string source, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records) =>
        ApplyCore(new Context(vitals, effects, records, Source: source ?? ""));

    public static bool ApplyHostile(PlayerVitals vitals, string source, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records, Func<string, double?>? resist = null, DamageMitigationSettings? mitigation = null) =>
        ApplyCore(Context.For(new DeliveryRequest(vitals, effects, records) { Source = source, Hostile = true, Resist = resist, Mitigation = mitigation }));

    public static void ApplyArriving(PlayerVitals vitals, string source, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records, Func<string, double?>? resist = null, DamageMitigationSettings? mitigation = null)
    {
        foreach (var effect in effects)
            if (!ApplyHostile(vitals, source, [effect], records, resist, mitigation)) Apply(vitals, source, [effect], records);
    }

    public static bool Apply(PlayerVitals vitals, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records,
        ChemDefinition chem, double? roll = null) =>
        ApplyCore(new Context(vitals, effects, records, Options: new Options(Binding: new ChemBinding(chem, roll))));

    public static bool Apply(PlayerVitals vitals, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records,
        ChemDefinition chem, double? roll, string source) =>
        ApplyCore(new Context(vitals, effects, records, Source: source ?? "", Options: new Options(Binding: new ChemBinding(chem, roll))));

    private static void FinishChem(PlayerVitals vitals, ChemDefinition chem, string group, double? roll)
    {
        if (chem.Withdrawal.Count > 0) vitals.SetWithdrawalDebuffs(group, chem.Withdrawal);
        if (roll is { } value && vitals.Addiction.RollAddiction(chem, value))
        {
            if (!vitals.HasActiveBuffFrom(group))
            {
                vitals.Addiction.BeginWithdrawal(group);
                vitals.SetWithdrawalDebuffs(group, chem.Withdrawal);
            }
        }
        else if (vitals.Addiction.TryGet(group, out var state) && state.Phase == AddictionPhase.Withdrawing
            && vitals.HasActiveBuffFrom(group))
            vitals.Addiction.SuppressWithdrawal(group);
    }

    public static IReadOnlyList<string> Unapplied(IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records) =>
        effects.Count == 0
            ? ["no effects"]
            : effects.Select(effect => Classify(effect, records, null).Reason is { } reason ? $"{records.Label(effect.EffectId)}: {reason}" : null).OfType<string>().ToList();

    private static bool ApplyCore(Context request)
    {
        var vitals = request.Vitals;
        var hasChem = !string.IsNullOrWhiteSpace(request.Options.Binding.Chem.ChemId);
        var applied = false;
        var cured = false;
        foreach (var effect in request.Effects)
        {
            var plan = Classify(effect, request.Records, request.Hostile);
            if (plan.CuresAddiction)
            {
                cured = true;
                applied = true;
                continue;
            }
            if (plan.Target == TrackedActorValue.None) continue;
            applied |= Deliver(request, new Delivery(effect, plan, plan.Target));
        }
        if (cured) vitals.CureAddiction();
        if (applied && hasChem && !cured) FinishChem(vitals, request.Options.Binding.Chem, request.Options.Binding.Group!, request.Options.Binding.Roll);
        return applied;
    }

    private static bool Deliver(Context request, Delivery delivery) =>
        DeliverCore(request, delivery);

    private static bool DeliverCore(Context request, Delivery delivery)
    {
        var effect = delivery.Effect;
        var plan = delivery.Plan;
        var target = delivery.Target;
        var vitals = request.Vitals;
        var source = request.Source;
        var total = effect.Magnitude * effect.Duration;
        if (plan.Hostile) return DeliverHostile(request, delivery);
        if (IsRadResist(target))
        {
            if (plan.Timed is Timing.Buff or Timing.Total) AddTimedBuff(vitals, target, effect, plan, source, request.Options.Binding);
            else vitals.ChangeResistance(target, plan.Sign * effect.Magnitude);
            return true;
        }
        if (plan.Timed == Timing.Buff)
        {
            AddTimedBuff(vitals, target, effect, plan, source, request.Options.Binding);
            return true;
        }
        if (plan.Timed == Timing.Stimpak) { vitals.QueueHeal(total * vitals.EffectiveMaxHealth / 100, effect.Duration, source, effect.EffectId); return true; }
        if (target == TrackedActorValue.Rads && plan.Timed == Timing.Total) { vitals.QueueRads(plan.Sign * total * (plan.Sign > 0 ? vitals.IngestionFactor : 1), effect.Duration, source, effect.EffectId); return true; }
        if (target == TrackedActorValue.Rads) { vitals.AddRads(plan.Sign * effect.Magnitude * (plan.Sign > 0 ? vitals.IngestionFactor : 1)); return true; }
        if (plan.Timed == Timing.Total && target == TrackedActorValue.Health) { vitals.QueueHeal(total, effect.Duration, source, effect.EffectId); return true; }
        if (plan.Timed == Timing.Total) { vitals.QueueActionPoints(total, effect.Duration, source, effect.EffectId); return true; }
        if (target == TrackedActorValue.Health) vitals.AddHealth(effect.Magnitude);
        else vitals.AddActionPoints(effect.Magnitude);
        return true;
    }

    private static void AddTimedBuff(PlayerVitals vitals, TrackedActorValue target, ConsumableEffect effect, Plan plan, string source, ChemBinding binding)
    {
        if (binding.Group is not null) vitals.AddBuffAsChem(target.ToString(), plan.Sign * effect.Magnitude, effect.Duration, source, effect.EffectId, binding.Chem.ChemId, binding.Group);
        else vitals.AddBuffFromEffect(target.ToString(), plan.Sign * effect.Magnitude, effect.Duration, source, effect.EffectId);
    }

    private static bool DeliverHostile(Context request, Delivery delivery)
    {
        var effect = delivery.Effect;
        var target = delivery.Target;
        var vitals = request.Vitals;
        var source = request.Source;
        if (request.Records.Of(effect.EffectId) is not { } info) return false;
        var magnitude = effect.Magnitude;
        if (info.ResistActorValue is { } resistValue && request.Options.Resist?.Invoke(resistValue) is { } resistance)
            magnitude *= DamageResistanceCurve.Multiplier(magnitude, resistance, request.Options.Mitigation);
        if (!double.IsFinite(magnitude) || magnitude <= 0) return false;
        if (effect.Duration <= 0)
        {
            if (target == TrackedActorValue.Rads) vitals.AddRads(magnitude);
            else vitals.AddHealth(-magnitude);
            return true;
        }
        if (target == TrackedActorValue.Rads) vitals.QueueRads(magnitude * effect.Duration, effect.Duration, source, effect.EffectId);
        else vitals.QueueDamage(magnitude * effect.Duration, effect.Duration, source, effect.EffectId);
        return true;
    }

    private enum Timing
    {
        Instant,
        Stimpak,
        Total,
        Buff,
    }

    private readonly record struct Plan(TrackedActorValue Target, string? Reason, Timing Timed = Timing.Instant, double Sign = 1, bool CuresAddiction = false, bool Hostile = false);

    private static Plan Refuse(string reason) => new(TrackedActorValue.None, reason);

    private static bool HostileOrDetrimental(MagicEffectInfo info) => (info.Flags & (HostileFlag | DetrimentalFlag)) != 0;

    private static Plan Classify(ConsumableEffect effect, IMagicEffectRecords records, bool? hostile = null)
    {
        if (effect.Conditional) return Refuse("conditional effect");
        if (!double.IsFinite(effect.Magnitude) || effect.Magnitude <= 0) return Refuse("magnitude is not a positive number");
        if (records.Of(effect.EffectId) is not { } info) return Refuse("magic effect unreadable");
        if (info.Conditions != 0 && !effect.ConditionsMet) return Refuse("magic effect has its own conditions");
        return ClassifyArchetype(effect, info, hostile);
    }

    private static Plan ClassifyArchetype(ConsumableEffect effect, MagicEffectInfo info, bool? hostile = null)
    {
        if (info.FixesAddiction) return ClassifyCure(info);
        if (info.Archetype == MagicEffectKind.Stimpak) return ClassifyStimpak(effect, info);
        if (effect.Duration < 0) return Refuse("duration is negative");
        if (info.Archetype is not (MagicEffectKind.ValueModifier or MagicEffectKind.PeakValueModifier or MagicEffectKind.Fortify))
            return Refuse("archetype not evidenced");
        if (hostile == true) return HostilePlan(info, effect, (info.Flags & HostileFlag) != 0, (info.Flags & DetrimentalFlag) != 0);
        if ((info.Flags & HostileFlag) != 0) return Refuse("hostile or detrimental");
        if (info.Archetype == MagicEffectKind.Fortify) return ClassifyFortify(effect, info);
        return info.Archetype == MagicEffectKind.PeakValueModifier
            ? ClassifyPeak(effect, info)
            : ClassifyValue(effect, info);
    }

    private static Plan ClassifyCure(MagicEffectInfo info) =>
        HostileOrDetrimental(info) ? Refuse("hostile or detrimental") : new Plan(TrackedActorValue.None, null, CuresAddiction: true);

    private static Plan ClassifyStimpak(ConsumableEffect effect, MagicEffectInfo info)
    {
        if (HostileOrDetrimental(info)) return Refuse("hostile or detrimental");
        return effect.Duration > 0 ? new Plan(TrackedActorValue.Health, null, Timing.Stimpak) : Refuse("stimpak effect has no duration");
    }

    private static Plan ClassifyFortify(ConsumableEffect effect, MagicEffectInfo info)
    {
        var detrimental = (info.Flags & DetrimentalFlag) != 0;
        if (!IsRadResist(info.ActorValue)) return Refuse(Untracked(info.ActorValue));
        return effect.Duration > 0 ? new Plan(info.ActorValue, null, Timing.Buff, detrimental ? -1 : 1) : Refuse("fortify effect has no duration");
    }

    private static Plan ClassifyPeak(ConsumableEffect effect, MagicEffectInfo info)
    {
        if (effect.Duration <= 0) return Refuse("peak modifier has no duration");
        if (!IsBuffable(info.ActorValue)) return Refuse(Untracked(info.ActorValue));
        var detrimental = (info.Flags & DetrimentalFlag) != 0;
        if (detrimental && info.ActorValue is TrackedActorValue.Health or TrackedActorValue.ActionPoints) return Refuse("hostile or detrimental");
        return new Plan(info.ActorValue, null, Timing.Buff, detrimental ? -1 : 1);
    }

    private static Plan ClassifyValue(ConsumableEffect effect, MagicEffectInfo info)
    {
        var detrimental = (info.Flags & DetrimentalFlag) != 0;
        var timing = effect.Duration > 0 ? Timing.Total : Timing.Instant;
        if (info.ActorValue == TrackedActorValue.Rads) return new Plan(TrackedActorValue.Rads, null, timing, detrimental ? 1 : -1);
        if (IsRadResist(info.ActorValue)) return new Plan(info.ActorValue, null, timing, detrimental ? -1 : 1);
        if (detrimental) return Refuse("hostile or detrimental");
        if (info.ActorValue is TrackedActorValue.Health or TrackedActorValue.ActionPoints) return new Plan(info.ActorValue, null, timing);
        return Refuse(Untracked(info.ActorValue));
    }

    private static Plan HostilePlan(MagicEffectInfo info, ConsumableEffect effect, bool isHostile, bool detrimental)
    {
        if (!isHostile && !detrimental) return Refuse("not hostile or detrimental");
        if (info.ActorValue == TrackedActorValue.Rads) return new Plan(TrackedActorValue.Rads, null, effect.Duration > 0 ? Timing.Total : Timing.Instant, 1, Hostile: true);
        if (info.ActorValue == TrackedActorValue.Health) return new Plan(TrackedActorValue.Health, null, effect.Duration > 0 ? Timing.Total : Timing.Instant, -1, Hostile: true);
        return Refuse(Untracked(info.ActorValue));
    }

    private static string Untracked(TrackedActorValue value) =>
        value == TrackedActorValue.None ? "no actor value" : "actor value not tracked";
}
