using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using FormKey = global::Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.Ui.Character;

public sealed record ConditionSubject(
    string Target,
    ActiveMagicEffects? Active = null,
    Func<string, string, double?>? ActorValue = null,
    Func<string, string, bool?>? HasPerk = null,
    Func<string, string, bool>? Carried = null);

public sealed class KeywordDispel(IRecordReader records, Func<ActiveMagicEffects?> store, string actor)
{
    public bool Handles(ConsumableEffect effect) =>
        effect is { Conditional: false, Duration: <= 0 } && ActiveSpellEffects.DispelsWithKeywords(records, effect.EffectId);

    public bool Run(IReadOnlyList<ConsumableEffect> effects) =>
        store() is { } active && ActiveSpellEffects.DispelByKeywords(records, active, actor,
            effects.Where(Handles).Select(effect => effect.EffectId));
}

public static class ActiveSpellEffects
{
    private static readonly CtdaOutcome Unreadable = new(CtdaVerdict.Unevaluable, 0, ushort.MaxValue, 0);

    public static IReadOnlyList<ResolvedMagicModifier> Arrive(IRecordReader records, string spell, string target, ActiveMagicEffects active,
        ConditionSubject? known = null)
    {
        var passing = Eligible(records, spell, known ?? new ConditionSubject(target, active));
        DispelByKeywords(records, active, target, passing.Select(effect => effect.EffectId));
        return passing.Where(effect => effect.Duration > 0)
            .Select(effect => Modifier(records, effect, target))
            .ToArray();
    }

    public static IReadOnlyList<ConsumableEffect> Instant(IRecordReader records, string spell, string target, ActiveMagicEffects active,
        ConditionSubject? known = null) =>
        Eligible(records, spell, known ?? new ConditionSubject(target, active)).Where(effect => effect.Duration <= 0)
            .Select(effect => new ConsumableEffect(effect.EffectId, effect.Magnitude, effect.Duration, ConditionsMet: true)).ToArray();

    private static RecordSpellEffect[] Eligible(IRecordReader records, string spell, ConditionSubject subject)
    {
        return (records.SpellEffects(spell) ?? [])
            .Where(effect => Arrives(records, spell, effect, subject))
            .ToArray();
    }

    public static bool DispelsWithKeywords(IRecordReader records, string effect) =>
        records.SchemaValue("MGEF", "MGEF\\Flags", "Dispel with Keywords") is { } mask
        && uint.TryParse(records.Scalar(effect, "MGEF\\Flags"), out var flags) && (flags & (uint)mask) != 0;

    public static bool DispelByKeywords(IRecordReader records, ActiveMagicEffects active, string target, IEnumerable<string> arriving)
    {
        var keywords = arriving.Where(effect => DispelsWithKeywords(records, effect))
            .SelectMany(records.KeywordsOf)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keywords.Count == 0) return false;
        var sources = active.Capture()
            .Where(entry => Same(entry.Target, target) && records.KeywordsOf(entry.Effect).Any(keywords.Contains))
            .Select(entry => entry.Source)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        active.DispelAll(target, sources.Contains);
        return true;
    }

    public static bool DeliversToSelf(IRecordReader records, string spell) =>
        records.SchemaValue("SPEL", "SPEL\\TargetType", "Self") is { } self && records.Scalar(spell, "SPEL\\TargetType") is { } type
        && long.TryParse(type, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) && code == self;

    public static double Experience(IRecordReader records, ActiveMagicEffects active, string target, double amount)
    {
        var perks = active.Capture().Where(entry => Same(entry.Target, target))
            .Select(entry => RecordRows.Link(records, entry.Effect, "MGEF\\PerkToApply"))
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(perk => RecordKey.TryParse(perk, out var plugin, out var local) ? new HeldPerk(new FormKey(plugin, local), 1) : null)
            .OfType<HeldPerk>().ToArray();
        var evaluator = new PerkEntryPointEvaluator(_ => perks, records.PerkEntryPoints, (_, _) => null);
        return evaluator.ApplyOr(PerkEntryPointEvaluator.ModExperience, "Player", amount);
    }

    public static IReadOnlyList<ConsumableEffect>? Passing(IRecordReader records, string item,
        IReadOnlyList<IReadOnlyList<RecordCondition>>? conditions, ConditionSubject subject)
    {
        if (new RecordAlchEffects(records).Read(item) is not { } effects || conditions?.Count != effects.Count) return null;
        var passing = new List<ConsumableEffect>(effects.Count);
        for (var i = 0; i < effects.Count; i++)
        {
            var own = Verdict(records, conditions[i], subject);
            var shared = records.Conditions(effects[i].EffectId) is { } rows ? Verdict(records, rows, subject) : Unreadable;
            if (own.Verdict == CtdaVerdict.False || shared.Verdict == CtdaVerdict.False) continue;
            var unevaluable = own.Verdict != CtdaVerdict.True ? own : shared;
            if (unevaluable.Verdict != CtdaVerdict.True) Refused(item, effects[i].EffectId, unevaluable);
            var met = unevaluable.Verdict == CtdaVerdict.True;
            passing.Add(effects[i] with { Conditional = !met, ConditionsMet = met });
        }
        return passing;
    }

    public static bool Consume(ActiveMagicEffects active, string actor, string item, IReadOnlyList<ConsumableEffect> passing,
        Func<IReadOnlyList<ConsumableEffect>, bool> deliver)
    {
        if (!Same(actor, PlayerIdentity.PlayerRefKey)) return false;
        if (passing.Count == 0) return active.Dispel(actor, item) > 0;
        if (passing.All(e => e.Conditional)) return false;
        var instant = passing.Where(e => e is { Conditional: false, Duration: <= 0 }).ToArray();
        if (instant.Length > 0 && !deliver(instant)) return false;
        active.Dispel(actor, item);
        foreach (var effect in passing.Where(e => e is { Conditional: false, Duration: > 0 }))
            active.Apply(actor, item, effect.EffectId, "", effect.Magnitude, effect.Duration);
        return true;
    }

    private static ResolvedMagicModifier Modifier(IRecordReader records, RecordSpellEffect effect, string target)
    {
        var plain = new ResolvedMagicModifier(effect.EffectId, "", effect.Magnitude, effect.Duration);
        if (Same(target, PlayerIdentity.PlayerRefKey) || new RecordMagicEffects(records).Of(effect.EffectId) is not { } info) return plain;
        bool Flagged(string name) => records.SchemaValue("MGEF", "MGEF\\Flags", name) is { } mask && (info.Flags & (uint)mask) != 0;
        var held = info.Archetype is MagicEffectKind.PeakValueModifier or MagicEffectKind.Fortify
            || info.Archetype == MagicEffectKind.ValueModifier && Flagged("Recover");
        var value = records.Scalar(effect.EffectId, "MGEF\\ActorValue") is { Length: > 0 } link ? link : records.FormLinks(effect.EffectId, "AVIF").FirstOrDefault();
        return held && value is not null
            ? plain with { ActorValue = value, Magnitude = Flagged("Detrimental") ? -effect.Magnitude : effect.Magnitude }
            : plain;
    }

    private static bool Arrives(IRecordReader records, string spell, RecordSpellEffect effect, ConditionSubject subject)
    {
        if (effect.Conditional)
        {
            GardenLog.Warn($"[Spells] {spell}: effect {effect.EffectId} has its own condition rows, which are not evaluated; the effect is not applied");
            return false;
        }
        var outcome = records.Conditions(effect.EffectId) is { } rows ? Verdict(records, rows, subject) : Unreadable;
        if (outcome.Verdict == CtdaVerdict.Unevaluable) Refused(spell, effect.EffectId, outcome);
        return outcome.Verdict == CtdaVerdict.True;
    }

    private static void Refused(string source, string effect, CtdaOutcome outcome)
    {
        var name = global::Radicle.Interop.ConditionFunctions.Info(outcome.FirstUnevaluableFunction)?.Name ?? outcome.FirstUnevaluableFunction.ToString(CultureInfo.InvariantCulture);
        var reason = outcome.FirstUnevaluableFunction == Unreadable.FirstUnevaluableFunction ? "its conditions could not be read" : $"condition {name} cannot be evaluated here";
        GardenLog.Warn($"[Spells] {source}: effect {effect} was not applied because {reason}");
    }

    private static CtdaOutcome Verdict(IRecordReader records, IReadOnlyList<RecordCondition> rows, ConditionSubject subject)
    {
        var rules = rows.Select(c => new CtdaRule(c.Row.FlagsByte, c.Row.ComparisonRaw, c.Row.Function, c.Row.RunOn, c.Row.Reference)).ToArray();
        var inputs = rows.Select((c, index) => CtdaEvaluator.Input(rules[index], Value(records, c, subject),
            () => c.Global is { } global ? Global(records, global) : null)).ToArray();
        return CtdaEvaluator.Evaluate(rules, inputs);
    }

    private static double? Value(IRecordReader records, RecordCondition condition, ConditionSubject subject)
    {
        var actor = condition.Row.RunOn == 0 ? subject.Target
            : condition.Row.RunOn == 2 && condition.Row.Reference == PlayerIdentity.PlayerRefId ? PlayerIdentity.PlayerRefKey : null;
        if (actor is null || condition.Param1 is not { } parameter) return null;
        var function = condition.Row.Function;
        if (function == Function("GetGlobalValue")) return Global(records, parameter);
        var wanted = RecordKey.Format(parameter);
        if (function == Function("GetValue")) return subject.ActorValue?.Invoke(actor, wanted);
        if (function == Function("HasPerk")) return subject.HasPerk?.Invoke(actor, wanted) is { } has ? has ? 1 : 0 : null;
        if (function != Function("HasMagicEffect") || subject.Active is not { } active) return null;
        return active.Capture().Any(entry => Same(entry.Target, actor) && Same(entry.Effect, wanted))
            || subject.Carried?.Invoke(actor, wanted) == true ? 1 : 0;
    }

    private static int? Function(string name) => global::Radicle.Interop.ConditionFunctions.Id(name);

    private static double? Global(IRecordReader records, FormKey key)
    {
        var id = RecordKey.Format(key);
        return GlobalVariables.Current.Get(id)
            ?? (double.TryParse(records.Scalar(id, "GLOB\\Value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null);
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
