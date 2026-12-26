using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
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
    Func<string, string, bool>? Carried = null,
    Func<string, IRecordReader, IConditionFacts?>? Facts = null,
    Func<string, bool?>? OverEncumbered = null,
    Func<string, string?>? Furniture = null,
    Func<string, FormKey, bool?>? HasKeyword = null,
    Func<string, double?>? HealthFraction = null)
{
    public string? Caster { get; init; }
    public string? CombatTarget { get; init; }
    public string? LinkedRef { get; init; }
    public Func<uint, string?>? ReferenceResolver { get; init; }
}

public sealed class KeywordDispel(IRecordReader records, Func<ActiveMagicEffects?> store, string actor)
{
    public bool Handles(ConsumableEffect effect) =>
        effect is { Conditional: false, Duration: <= 0 } && ActiveSpellEffects.DispelsWithKeywords(records, effect.EffectId);

    public bool Run(IReadOnlyList<ConsumableEffect> effects) =>
        store() is { } active && ActiveSpellEffects.DispelByKeywords(records, active, actor,
            effects.Where(Handles).Select(effect => effect.EffectId));
}

public sealed class EffectScaling
{
    private const byte ChemDuration = 13, SpellMagnitude = 29, SpellDuration = 30, IncomingMagnitude = 41, IncomingDuration = 42;
    private const uint DifficultyMagnitudeFlag = 1u << 19, DifficultyDurationFlag = 1u << 20;

    private readonly IMagicEffectRecords _records;
    private readonly Func<byte, double, string?, string?, double> _casterPerk;
    private readonly Func<byte, double, string?, string?, double> _targetPerk;
    private readonly Func<string, double?> _setting;
    private readonly GameDifficultyLevel _level;

    public EffectScaling(IMagicEffectRecords records, Func<byte, double, double> perk, Func<string, double?> setting, GameDifficultyLevel level)
        : this(records, (ep, v, _, _) => perk(ep, v), (ep, v, _, _) => perk(ep, v), setting, level)
    {
    }

    public EffectScaling(IMagicEffectRecords records,
        Func<byte, double, string?, string?, double> casterPerk,
        Func<byte, double, string?, string?, double> targetPerk,
        Func<string, double?> setting, GameDifficultyLevel level)
    {
        _records = records;
        _casterPerk = casterPerk;
        _targetPerk = targetPerk;
        _setting = setting;
        _level = level;
    }

    public ConsumableEffect Consumed(ConsumableEffect effect) => Consumed(effect, sourceItemKey: null);

    public ConsumableEffect Consumed(ConsumableEffect effect, string? sourceItemKey)
    {
        if (string.Equals(effect.EffectId, ChemAddictionTracker.UsageMonitorEffect, StringComparison.OrdinalIgnoreCase)
            || _records.Of(effect.EffectId) is not { } info) return effect;
        var (magnitude, duration) = Scale(info, effect.Magnitude, effect.Duration, playerCaster: true, consumed: true, sourceItemKey, targetKey: null);
        return effect with { Magnitude = magnitude, Duration = duration };
    }

    public RecordSpellEffect Cast(RecordSpellEffect effect, bool playerCaster) =>
        Cast(effect, playerCaster, spellKey: null, targetKey: null);

    public RecordSpellEffect Cast(RecordSpellEffect effect, bool playerCaster, string? spellKey, string? targetKey)
    {
        if (_records.Of(effect.EffectId) is not { } info) return effect;
        var (magnitude, duration) = Scale(info, effect.Magnitude, effect.Duration, playerCaster, consumed: false, spellKey, targetKey);
        return effect with { Magnitude = magnitude, Duration = duration };
    }

    private (double Magnitude, int Duration) Scale(MagicEffectInfo info, double magnitude, int duration, bool playerCaster, bool consumed, string? formKey, string? targetKey)
    {
        var hostile = (info.Flags & VitalsEffects.HostileFlag) != 0;
        var noDuration = VitalsEffects.HasNoDuration(info.Flags);
        var noMagnitude = VitalsEffects.HasNoMagnitude(info.Flags);
        double seconds = duration;
        if (consumed && !hostile && !noDuration) seconds = _casterPerk(ChemDuration, seconds, formKey, targetKey);
        if (playerCaster)
        {
            if (!noDuration) seconds = _casterPerk(SpellDuration, seconds, formKey, targetKey);
            if (!noMagnitude) magnitude = _casterPerk(SpellMagnitude, magnitude, formKey, targetKey);
        }
        if (!noDuration) seconds = _targetPerk(IncomingDuration, seconds, formKey, targetKey);
        if (!noMagnitude) magnitude = _targetPerk(IncomingMagnitude, magnitude, formKey, targetKey);
        if (!noMagnitude && (info.Flags & DifficultyMagnitudeFlag) != 0) magnitude *= Difficulty("fDiffMultEffectMagnitude_", hostile);
        if (!noDuration && (info.Flags & DifficultyDurationFlag) != 0) seconds *= Difficulty("fDiffMultEffectDuration_", hostile);
        return (magnitude, noDuration || duration <= 0 ? duration : (int)Math.Clamp(Math.Round(seconds), 1, int.MaxValue));
    }

    private double Difficulty(string prefix, bool hostile)
    {
        var suffix = _level switch
        {
            GameDifficultyLevel.VeryEasy => "VE",
            GameDifficultyLevel.Easy => "E",
            GameDifficultyLevel.Hard => "H",
            GameDifficultyLevel.VeryHard => "VH",
            GameDifficultyLevel.Survival => "TSV",
            _ => "N",
        };
        return _setting(prefix + suffix) is { } multiplier && multiplier > 0 ? hostile ? 1 / multiplier : multiplier : 1;
    }
}

public static class ActiveSpellEffects
{
    private static readonly CtdaOutcome Unreadable = new(CtdaVerdict.Unevaluable, 0, ushort.MaxValue, 0);
    private static readonly HashSet<string> Reported = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<ResolvedMagicModifier> Arrive(IRecordReader records, string spell, string target, ActiveMagicEffects active,
        ConditionSubject? known = null, Func<RecordSpellEffect, RecordSpellEffect>? scale = null) =>
        Arrive(records, spell, target, active, out _, known, scale);

    public static IReadOnlyList<ResolvedMagicModifier> Arrive(IRecordReader records, string spell, string target, ActiveMagicEffects active,
        out bool dispelled, ConditionSubject? known = null, Func<RecordSpellEffect, RecordSpellEffect>? scale = null)
    {
        var held = Eligible(records, spell, known ?? new ConditionSubject(target, active), scale);
        dispelled = DispelByKeywords(records, active, target, held.Where(effect => !effect.Inactive).Select(effect => effect.Effect.EffectId));
        return held.Where(effect => effect.Effect.Duration > 0)
            .Select(effect => Modifier(records, effect.Effect, target) with { Index = effect.Index, Inactive = effect.Inactive })
            .ToArray();
    }

    public static IReadOnlyList<ConsumableEffect> Instant(IRecordReader records, string spell, string target, ActiveMagicEffects active,
        ConditionSubject? known = null, Func<RecordSpellEffect, RecordSpellEffect>? scale = null) =>
        Eligible(records, spell, known ?? new ConditionSubject(target, active), scale).Where(effect => !effect.Inactive && effect.Effect.Duration <= 0)
            .Select(effect => new ConsumableEffect(effect.Effect.EffectId, effect.Effect.Magnitude, effect.Effect.Duration, ConditionsMet: true)).ToArray();

    private readonly record struct Arriving(RecordSpellEffect Effect, int Index, bool Inactive);

    private static Arriving[] Eligible(IRecordReader records, string spell, ConditionSubject subject,
        Func<RecordSpellEffect, RecordSpellEffect>? scale) =>
        (records.SpellEffects(spell) ?? [])
            .Select((effect, index) => Arrives(records, spell, scale?.Invoke(effect) ?? effect, index, subject))
            .OfType<Arriving>()
            .ToArray();

    public static bool IsHiddenInUi(IRecordReader records, string effectId) =>
        uint.TryParse(records.Scalar(effectId, "MGEF\\Flags"), out var flags) && VitalsEffects.IsHiddenInUI(flags);

    public static bool HasNoRefresh(IRecordReader records, string effectId) =>
        uint.TryParse(records.Scalar(effectId, "MGEF\\Flags"), out var flags) && VitalsEffects.HasNoRefresh(flags);

    public static bool DispelsWithKeywords(IRecordReader records, string effect) =>
        records.SchemaValue("MGEF", "MGEF\\Flags", "Dispel with Keywords") is { } mask
        && uint.TryParse(records.Scalar(effect, "MGEF\\Flags"), out var flags) && (flags & (uint)mask) != 0;

    public static bool DispelByKeywords(IRecordReader records, ActiveMagicEffects active, string target, IEnumerable<string> arriving)
    {
        var keywords = arriving.Where(effect => DispelsWithKeywords(records, effect))
            .SelectMany(records.KeywordsOf)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keywords.Count == 0) return false;
        var sources = active.CaptureAll()
            .Where(entry => Same(entry.Target, target) && records.KeywordsOf(entry.Effect).Any(keywords.Contains))
            .Select(entry => entry.Source)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        active.DispelAll(target, sources.Contains);
        return true;
    }

    public static int DispelDiseases(IRecordReader records, ActiveMagicEffects active, string target)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(active);
        var sources = active.CaptureAll()
            .Where(entry => Same(entry.Target, target)
                && SpellTypeDecoder.Of(records.Scalar(entry.Source, RecordChemRecords.SpellTypePath)) == SpellTypeKind.Disease)
            .Select(entry => entry.Source)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return sources.Count == 0 ? 0 : active.DispelAll(target, sources.Contains);
    }

    public static bool DeliversToSelf(IRecordReader records, string spell) =>
        records.SchemaValue("SPEL", "SPEL\\TargetType", "Self") is { } self && records.Scalar(spell, "SPEL\\TargetType") is { } type
        && long.TryParse(type, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) && code == self;

    public static HeldPerk[] GrantedPerks(IRecordReader records, ActiveMagicEffects active, string target) =>
        GrantedPerks(records, active.Capture().Where(entry => Same(entry.Target, target)).Select(entry => entry.Effect))
            .Select(perk => RecordKey.TryParse(perk, out var plugin, out var local) ? new HeldPerk(new FormKey(plugin, local), 1) : null)
            .OfType<HeldPerk>().ToArray();

    public static IReadOnlyList<string> GrantedPerks(IRecordReader records, IEnumerable<string> effects) =>
        effects.Select(effect => RecordRows.Link(records, effect, "MGEF\\PerkToApply"))
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static IReadOnlyList<ConsumableEffect>? Passing(IRecordReader records, string item,
        IReadOnlyList<IReadOnlyList<RecordCondition>>? conditions, ConditionSubject subject, bool keepInactive = false)
    {
        var reading = new RecordAlchEffects(records);
        if ((reading.Read(item) ?? reading.ReadSpell(item)) is not { } effects || conditions?.Count != effects.Count) return null;
        var passing = new List<ConsumableEffect>(effects.Count);
        for (var i = 0; i < effects.Count; i++)
        {
            var own = Verdict(records, conditions[i], subject);
            var rows = records.Conditions(effects[i].EffectId);
            var shared = rows is not null ? Verdict(records, rows, subject) : Unreadable;
            var index = conditions[i].Count > 0 || rows?.Count > 0 ? i : -1;
            if (own.Verdict == CtdaVerdict.False || shared.Verdict == CtdaVerdict.False)
            {
                if (keepInactive && effects[i].Duration > 0)
                    passing.Add(effects[i] with { Conditional = false, ConditionsMet = false, Index = index, Inactive = true });
                continue;
            }
            var unevaluable = own.Verdict != CtdaVerdict.True ? own : shared;
            if (unevaluable.Verdict != CtdaVerdict.True) Refused(item, effects[i].EffectId, unevaluable);
            var met = unevaluable.Verdict == CtdaVerdict.True;
            passing.Add(effects[i] with { Conditional = !met, ConditionsMet = met, Index = index });
        }
        return passing;
    }

    // Requires: modifier is set for a non-player actor; its effects move actor values in the store, not player vitals.
    public static bool Consume(ActiveMagicEffects active, string actor, string item, IReadOnlyList<ConsumableEffect> passing,
        Func<IReadOnlyList<ConsumableEffect>, bool> deliver, Func<ConsumableEffect, ResolvedMagicModifier>? modifier = null,
        IRecordReader? records = null)
    {
        if (!Same(actor, PlayerIdentity.PlayerRefKey) && modifier is null) return false;
        if (passing.Count == 0) return active.Dispel(actor, item) > 0;
        if (passing.All(e => e.Conditional)) return false;
        var instant = passing.Where(e => e is { Conditional: false, Duration: <= 0 }).ToArray();
        if (instant.Length > 0 && !deliver(instant)) return false;
        foreach (var effect in instant)
        {
            if (records is not null && new RecordMagicEffects(records).Of(effect.EffectId)?.Archetype == MagicEffectKind.Script)
                active.DeliveredInstantScript(actor, item, effect.EffectId, effect.Magnitude);
            else
                active.Delivered(actor, item, effect.EffectId);
        }
        var kept = passing.Where(e => e is { Conditional: false, Duration: > 0 })
            .Where(e => records is not null && HasNoRefresh(records, e.EffectId) && active.HasEffect(actor, item, e.EffectId))
            .Select(e => e.EffectId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (kept.Count == 0)
        {
            active.Dispel(actor, item);
        }
        else
        {
            var toRemove = active.CaptureAll()
                .Where(entry => Same(entry.Target, actor) && Same(entry.Source, item) && !kept.Contains(entry.Effect))
                .Select(entry => entry.Effect)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var effectId in toRemove) active.DispelEffect(actor, item, effectId);
        }
        foreach (var effect in passing.Where(e => e is { Conditional: false, Duration: > 0 }))
        {
            if (kept.Contains(effect.EffectId)) continue;
            var held = Same(actor, PlayerIdentity.PlayerRefKey)
                ? new ResolvedMagicModifier(effect.EffectId, "", effect.Magnitude, effect.Duration)
                : modifier!(effect);
            active.Apply(actor, item, held.Effect, held.ActorValue, held.Magnitude, held.DurationSeconds, index: effect.Index, inactive: effect.Inactive);
        }
        return true;
    }

    // Invariant: null is unknown and leaves the effect as it is.
    public static bool? Holds(IRecordReader records, ActiveMagicEffect entry, ConditionSubject subject)
    {
        if (records.EffectConditions(entry.Source, entry.Index) is not { } own || records.Conditions(entry.Effect) is not { } shared) return null;
        var first = Verdict(records, own, subject).Verdict;
        var second = Verdict(records, shared, subject).Verdict;
        if (first == CtdaVerdict.False || second == CtdaVerdict.False) return false;
        return first == CtdaVerdict.True && second == CtdaVerdict.True ? true : null;
    }

    public static bool Met(IRecordReader records, IReadOnlyList<RecordCondition> rows, ConditionSubject subject) =>
        Verdict(records, rows, subject).Verdict == CtdaVerdict.True;

    public static ResolvedMagicModifier Modifier(IRecordReader records, ConsumableEffect effect, string target) =>
        Modifier(records, new RecordSpellEffect(effect.EffectId, effect.Magnitude, effect.Duration), target);

    internal static bool IsHeld(IRecordReader records, MagicEffectInfo info) =>
        info.Archetype is MagicEffectKind.PeakValueModifier or MagicEffectKind.Fortify
        || info.Archetype == MagicEffectKind.ValueModifier && Flagged(records, info, "Recover");

    private static bool Flagged(IRecordReader records, MagicEffectInfo info, string name) =>
        records.SchemaValue("MGEF", "MGEF\\Flags", name) is { } mask && (info.Flags & (uint)mask) != 0;

    internal static ResolvedMagicModifier Modifier(IRecordReader records, RecordSpellEffect effect, string target)
    {
        var plain = new ResolvedMagicModifier(effect.EffectId, "", effect.Magnitude, effect.Duration);
        if (Same(target, PlayerIdentity.PlayerRefKey) || new RecordMagicEffects(records).Of(effect.EffectId) is not { } info) return plain;
        var held = IsHeld(records, info);
        var value = records.Scalar(effect.EffectId, "MGEF\\ActorValue") is { Length: > 0 } link ? link : records.FormLinks(effect.EffectId, "AVIF").FirstOrDefault();
        return held && value is not null
            ? plain with { ActorValue = value, Magnitude = Flagged(records, info, "Detrimental") ? -effect.Magnitude : effect.Magnitude }
            : plain;
    }

    private static Arriving? Arrives(IRecordReader records, string spell, RecordSpellEffect effect, int index, ConditionSubject subject)
    {
        var own = effect.Conditional ? records.SpellEffectConditions(spell, index) : [];
        var rows = records.Conditions(effect.EffectId);
        var first = effect.Conditional && own.Count == 0 ? Unreadable : Verdict(records, own, subject);
        var second = rows is not null ? Verdict(records, rows, subject) : Unreadable;
        var watched = own.Count > 0 || rows?.Count > 0 ? index : -1;
        if (first.Verdict == CtdaVerdict.False || second.Verdict == CtdaVerdict.False)
            return effect.Duration > 0 ? new Arriving(effect, watched, true) : null;
        var outcome = first.Verdict != CtdaVerdict.True ? first : second;
        if (outcome.Verdict == CtdaVerdict.True) return new Arriving(effect, watched, false);
        Refused(spell, effect.EffectId, outcome);
        return null;
    }

    private static void Refused(string source, string effect, CtdaOutcome outcome)
    {
        var name = global::Radicle.Interop.ConditionFunctions.Info(outcome.FirstUnevaluableFunction)?.Name ?? outcome.FirstUnevaluableFunction.ToString(CultureInfo.InvariantCulture);
        var reason = outcome.FirstUnevaluableFunction == Unreadable.FirstUnevaluableFunction ? "its conditions could not be read" : $"condition {name} cannot be evaluated here";
        if (!Reported.Add($"{source}|{effect}|{reason}")) return;
        GardenLog.Warn($"[Spells] {source}: effect {effect} was not applied because {reason}");
    }

    private static CtdaOutcome Verdict(IRecordReader records, IReadOnlyList<RecordCondition> rows, ConditionSubject subject)
    {
        var rules = rows.Select(c => new CtdaRule(c.Row.FlagsByte, c.Row.ComparisonRaw, c.Row.Function, c.Row.RunOn, c.Row.Reference)).ToArray();
        var inputs = rows.Select((c, index) => CtdaEvaluator.Input(rules[index], Value(records, c, subject),
            () => c.Global is { } global ? Global(records, global) : null)).ToArray();
        return CtdaEvaluator.Evaluate(rules, inputs);
    }

    private static string? ResolveRunOnActor(RecordCondition condition, ConditionSubject subject)
    {
        var runOn = condition.Row.RunOn;
        if (runOn == 0) return subject.Target;
        if (runOn == 1) return subject.Caster;
        if (runOn == 2)
        {
            if (condition.Row.Reference == PlayerIdentity.PlayerRefId) return PlayerIdentity.PlayerRefKey;
            return subject.ReferenceResolver?.Invoke(condition.Row.Reference);
        }
        if (runOn == 3) return subject.CombatTarget;
        if (runOn == 4) return subject.LinkedRef;
        return null;
    }

    private static double? Value(IRecordReader records, RecordCondition condition, ConditionSubject subject)
    {
        var actor = ResolveRunOnActor(condition, subject);
        if (actor is null) return null;
        var function = condition.Row.Function;
        if (function == Function("IsOverEncumbered")) return subject.OverEncumbered?.Invoke(actor) is { } over ? over ? 1 : 0 : null;
        if (function == Function("GetHealthPercentage") && subject.HealthFraction is { } health) return health(actor);
        if (condition.Param1 is { } parameter)
        {
            if (function == Function("GetGlobalValue")) return Global(records, parameter);
            if (function == Function("HasKeyword") && subject.HasKeyword is { } tagged) return tagged(actor, parameter) is { } marked ? marked ? 1 : 0 : null;
            var wanted = RecordKey.Format(parameter);
            if (function == Function("GetValue")) return subject.ActorValue?.Invoke(actor, wanted);
            if (function == Function("HasPerk")) return subject.HasPerk?.Invoke(actor, wanted) is { } has ? has ? 1 : 0 : null;
            if (function == Function("CurrentFurnitureHasKeyword")) return FurnitureHas(records, subject.Furniture?.Invoke(actor), wanted);
            if (function == Function("HasMagicEffect"))
                return subject.Active is not { } active ? null
                    : active.Capture().Any(entry => Same(entry.Target, actor) && Same(entry.Effect, wanted))
                        || subject.Carried?.Invoke(actor, wanted) == true ? 1 : 0;
        }
        return subject.Facts?.Invoke(actor, records) is { } facts ? ConditionFunctionProvider.Value(condition.Row, condition.Param1, facts) : null;
    }

    // Constraint: furniture is the base form in use, empty when the actor uses none and null when unknown.
    private static double? FurnitureHas(IRecordReader records, string? furniture, string keyword)
    {
        if (furniture is null) return null;
        if (furniture.Length == 0) return 0;
        var failures = records.FailureCount;
        var found = records.KeywordsOf(furniture).Any(entry => Same(entry, keyword));
        return records.FailureCount == failures ? found ? 1 : 0 : null;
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
