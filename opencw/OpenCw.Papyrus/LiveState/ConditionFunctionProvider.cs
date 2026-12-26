using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Dialogue;
using ConditionRunOn = global::Radicle.Interop.ConditionRunOn;
using FormKey = global::Radicle.Interop.FormKey;
using RadicleCondition = global::Radicle.Interop.RadicleCondition;
using RecipeCondition = global::Radicle.Interop.RecipeCondition;
using QuestState = OpenCommonwealth.Services.Papyrus.Quest.QuestState;

namespace OpenCommonwealth.Services.Papyrus.LiveState;

// Invariant: null means unknown and is never false; a member the host cannot answer stays null.
public interface IConditionFacts
{
    double? Level => null;

    bool? HasPerk(FormKey perk) => null;

    bool? HasKeyword(FormKey keyword) => null;

    bool? WornHasKeyword(FormKey keyword) => null;

    bool? InFaction(FormKey faction) => null;

    // Constraint: the rank is -1 for a non-member, which is what GetFactionRank compares.
    int? FactionRank(FormKey faction) => null;

    bool? IsId(FormKey form) => null;

    FormKey? BaseForm => null;

    bool? IsReference(FormKey reference) => null;

    bool? IsRace(FormKey race) => null;

    bool? IsVoiceType(FormKey voice) => null;

    bool? InCell(FormKey cell) => null;

    bool? SameSexAsPc => null;

    double? CurrentTime => null;

    bool? IsAliasRef(FormKey? quest, int alias) => null;

    // Constraint: the subject's sex ordinal, the number the CTDA sex parameter holds.
    int? Sex => null;

    bool? IsDead => null;

    // Constraint: 0 to 1, what GetHealthPercentage compares.
    double? HealthFraction => null;

    double? ActorValue(FormKey actorValue) => null;

    int? ItemsHeld(FormKey item) => null;

    double? Global(FormKey global) => null;

    // Constraint: 0 none, 1 fighting, 2 searching, as CombatStateConditions reads it.
    int? CombatState => null;

    bool? IsSneaking => null;

    bool? IsMoving => null;

    bool? IsAiming => null;

    bool? IsSprinting => null;

    bool? IsBlocking => null;

    // Constraint: a fresh 0 to 100 roll on every read.
    double? RandomPercent => null;

    IQuestState? Quests => null;
}

public static class ConditionFunctionProvider
{
    private delegate double? FactEvaluator(RadicleCondition row, FormKey? param1, IConditionFacts facts);

    private static readonly ushort? GlobalValueFunctionId = Radicle.Interop.ConditionFunctions.Id("GetGlobalValue");
    private static readonly ushort? GetIsIdFunctionId = Radicle.Interop.ConditionFunctions.Id("GetIsID");
    private static readonly HashSet<ushort> ScalarParam1Functions = BuildIds("GetIsSex", "GetIsAliasRef");
    private static readonly HashSet<ushort> ScalarParam2Functions = BuildIds("GetStageDone");

    private static readonly IReadOnlyDictionary<ushort, FactEvaluator> Evaluators = BuildEvaluators(
        ("GetLevel", (_, _, facts) => facts.Level),
        ("GetDead", (_, _, facts) => Flag(facts.IsDead)),
        ("GetHealthPercentage", (_, _, facts) => facts.HealthFraction),
        ("GetIsSex", (row, _, facts) => facts.Sex is { } sex ? (sex == row.Param1 ? 1.0 : 0.0) : null),
        ("GetCombatState", (_, _, facts) => facts.CombatState),
        ("IsSneaking", (_, _, facts) => Flag(facts.IsSneaking)),
        ("IsMoving", (_, _, facts) => Flag(facts.IsMoving)),
        ("GetInIronSights", (_, _, facts) => Flag(facts.IsAiming)),
        ("IsSprinting", (_, _, facts) => Flag(facts.IsSprinting)),
        ("IsBlocking", (_, _, facts) => Flag(facts.IsBlocking)),
        ("GetRandomPercent", (_, _, facts) => facts.RandomPercent),
        ("SameSexAsPC", (_, _, facts) => Flag(facts.SameSexAsPc)),
        ("GetCurrentTime", (_, _, facts) => facts.CurrentTime),
        ("GetIsAliasRef", (row, param1, facts) => Flag(facts.IsAliasRef(param1, row.Param1))),
        ("HasPerk", (_, form, facts) => form is { } f ? Flag(facts.HasPerk(f)) : null),
        ("HasKeyword", (_, form, facts) => form is { } f ? Flag(facts.HasKeyword(f)) : null),
        ("WornHasKeyword", (_, form, facts) => form is { } f ? Flag(facts.WornHasKeyword(f)) : null),
        ("GetItemCount", (_, form, facts) => form is { } f ? facts.ItemsHeld(f) : null),
        ("GetGlobalValue", (_, form, facts) => form is { } f ? facts.Global(f) : null),
        ("GetInFaction", (_, form, facts) => form is { } f ? Flag(facts.InFaction(f)) : null),
        ("GetFactionRank", (_, form, facts) => form is { } f ? facts.FactionRank(f) : null),
        ("GetIsID", (_, form, facts) => form is { } f ? Flag(facts.IsId(f)) : null),
        ("GetIsReference", (_, form, facts) => form is { } f ? Flag(facts.IsReference(f)) : null),
        ("GetIsRace", (_, form, facts) => form is { } f ? Flag(facts.IsRace(f)) : null),
        ("GetIsVoiceType", (_, form, facts) => form is { } f ? Flag(facts.IsVoiceType(f)) : null),
        ("GetInCell", (_, form, facts) => form is { } f ? Flag(facts.InCell(f)) : null),
        ("GetValue", (_, form, facts) => form is { } f ? facts.ActorValue(f) : null),
        ("GetStage", (_, form, facts) => form is { } f ? KnownQuests(facts, f)?.StageOf(f) : null),
        ("GetStageDone", (row, form, facts) => form is { } f && KnownQuests(facts, f) is { } done ? Flag(done.StageDone(f, row.Param2)) : null),
        ("GetQuestRunning", (_, form, facts) => form is { } f && KnownQuests(facts, f) is { } running ? Flag(running.StateOf(f) == QuestState.Running) : null),
        ("GetQuestCompleted", (_, form, facts) => form is { } f && KnownQuests(facts, f) is { } completed ? Flag(completed.IsCompleted(f)) : null));

    public static bool Answers(ushort function) => Evaluators.ContainsKey(function);

    // Requires: param1 is the row's first parameter as a form key, or null when the slot is not a form.
    public static double? Value(RadicleCondition row, FormKey? param1, IConditionFacts facts) =>
        Evaluators.TryGetValue(row.Function, out var eval) ? eval(row, param1, facts) : null;

    public static CtdaInput Input(RadicleCondition row, FormKey? param1, FormKey? comparisonGlobal, IConditionFacts facts) =>
        CtdaEvaluator.Input(Rule(row), Value(row, param1, facts), () => comparisonGlobal is { } global ? facts.Global(global) : null);

    public static CtdaInput Input(
        RadicleCondition row,
        FormKey? param1,
        FormKey? comparisonGlobal,
        CtdaContext context,
        Func<string, IConditionFacts?> factsOf,
        Func<FormKey, double?>? globalOf = null,
        IQuestState? quests = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(factsOf);
        var rule = Rule(row);
        var info = Radicle.Interop.ConditionFunctions.Info(row.Function);
        var isFormParam = info?.TakesFormParam ?? (param1 is not null);
        var isQuestFn = info?.FirstParamIsQuest ?? false;
        var isGlobalFn = GlobalValueFunctionId is { } globalId && row.Function == globalId;
        var requiresSubject = !isQuestFn && !isGlobalFn;
        var meta = new CtdaParamMeta(
            Param0IsReference: isFormParam && !isQuestFn && !isGlobalFn,
            Param0IsForm: isFormParam,
            Param1IsReference: false,
            Param1IsForm: false,
            RequiresSubject: requiresSubject);
        var rawParam0 = (row.FlagsByte & (CtdaEvaluator.FlagUseAliases | CtdaEvaluator.FlagUsePackageData)) != 0
            ? OpenCommonwealth.Core.EngineValue.FromInt(row.Param1)
            : param1 is { } f
                ? OpenCommonwealth.Core.EngineValue.FromString(f.ToString())
                : OpenCommonwealth.Core.EngineValue.FromInt(row.Param1);
        var rawParam1 = OpenCommonwealth.Core.EngineValue.FromInt(row.Param2);
        var resolved = CtdaEvaluator.Resolve(rule, row.Unknown3, rawParam0, rawParam1, meta, context);
        if (resolved.SubjectMissing) return CtdaEvaluator.Unknown;

        var subjectFacts = resolved.SubjectRef is { Length: > 0 } subjectKey ? factsOf(subjectKey) : null;
        if (requiresSubject && subjectFacts is null) return CtdaEvaluator.Unknown;

        var effectiveParam1 = param1;
        var effectiveRow = row;
        if ((row.FlagsByte & (CtdaEvaluator.FlagUseAliases | CtdaEvaluator.FlagUsePackageData)) != 0)
        {
            var usesPackageData = (row.FlagsByte & CtdaEvaluator.FlagUseAliases) == 0
                && (row.FlagsByte & CtdaEvaluator.FlagUsePackageData) != 0;
            if (meta.Param0IsReference)
            {
                if (resolved.Param0.Kind == OpenCommonwealth.Core.EngineValueKind.String
                    && resolved.Param0.Text is { Length: > 0 } text
                    && TryParseFormKey(text, out var parsed))
                {
                    effectiveParam1 = GetIsIdFunctionId is { } isId && row.Function == isId
                        ? (factsOf(text)?.BaseForm ?? parsed)
                        : parsed;
                }
                else
                {
                    effectiveParam1 = null;
                }
            }
            else if (isFormParam && (row.FlagsByte & CtdaEvaluator.FlagUseAliases) == 0)
            {
                effectiveParam1 = null;
            }
            else if (TryAsConditionInt(resolved.Param0, out var int0))
            {
                effectiveRow = effectiveRow with { Param1 = int0 };
            }
            else if (usesPackageData && ScalarParam1Functions.Contains(row.Function))
            {
                return CtdaEvaluator.Unknown;
            }

            if (TryAsConditionInt(resolved.Param1, out var int1))
            {
                effectiveRow = effectiveRow with { Param2 = int1 };
            }
            else if (usesPackageData && ScalarParam2Functions.Contains(row.Function))
            {
                return CtdaEvaluator.Unknown;
            }
        }

        double? ReadComparisonGlobal() => comparisonGlobal is { } global
            ? globalOf?.Invoke(global) ?? subjectFacts?.Global(global)
            : null;

        var effectiveFacts = subjectFacts ?? (!requiresSubject && (quests is not null || globalOf is not null)
            ? new SharedConditionFacts(quests, globalOf)
            : null);

        var value = effectiveFacts is not null
            ? Value(effectiveRow, effectiveParam1, effectiveFacts)
            : isGlobalFn && effectiveParam1 is { } g
                ? globalOf?.Invoke(g)
                : null;
        return CtdaEvaluator.InputResolved(rule, value, ReadComparisonGlobal);
    }

    private sealed class SharedConditionFacts(IQuestState? quests, Func<FormKey, double?>? globalOf) : IConditionFacts
    {
        public IQuestState? Quests => quests;
        public double? Global(FormKey global) => globalOf?.Invoke(global);
    }

    // Invariant: an empty list is true, a missing subject is unevaluable, and a row run on any other subject than runOn is unknown; a RadicleException from a fact read propagates.
    public static CtdaVerdict Verdict(IReadOnlyList<RecipeCondition> conditions, IConditionFacts? facts, uint runOn = (uint)ConditionRunOn.Subject)
    {
        if (conditions.Count == 0) return CtdaVerdict.True;
        if (facts is null) return CtdaVerdict.Unevaluable;
        var rules = conditions.Select(c => Rule(c.Row)).ToArray();
        var inputs = conditions.Select(c => c.Row.RunOn == runOn ? Input(c.Row, c.Param1, c.Global, facts) : CtdaEvaluator.Unknown).ToArray();
        return CtdaEvaluator.Evaluate(rules, inputs).Verdict;
    }

    public static CtdaVerdict Verdict(
        IReadOnlyList<RecipeCondition> conditions,
        CtdaContext context,
        Func<string, IConditionFacts?> factsOf,
        Func<FormKey, double?>? globalOf = null)
    {
        if (conditions.Count == 0) return CtdaVerdict.True;
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(factsOf);
        var rules = conditions.Select(c => Rule(c.Row)).ToArray();
        var inputs = conditions.Select(c => Input(c.Row, c.Param1, c.Global, context, factsOf, globalOf)).ToArray();
        return CtdaEvaluator.Evaluate(rules, inputs).Verdict;
    }

    private static bool TryParseFormKey(string key, out FormKey form)
    {
        form = default;
        var split = key.IndexOf(':');
        if (split <= 0 || split == key.Length - 1
            || !uint.TryParse(key.AsSpan(0, split), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var local))
            return false;
        form = new FormKey(key[(split + 1)..], local);
        return true;
    }

    private static IQuestState? KnownQuests(IConditionFacts facts, FormKey quest) => facts.Quests is { } quests && quests.IsKnown(quest) ? quests : null;

    private static CtdaRule Rule(RadicleCondition row) => new(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference);

    private static double? Flag(bool? value) => value is { } v ? (v ? 1.0 : 0.0) : null;

    private static bool TryAsConditionInt(OpenCommonwealth.Core.EngineValue value, out int result)
    {
        if (value.Kind == OpenCommonwealth.Core.EngineValueKind.Int)
        {
            result = unchecked((int)value.Integer);
            return true;
        }
        if (value.Kind == OpenCommonwealth.Core.EngineValueKind.Float && double.IsFinite(value.Real))
        {
            result = unchecked((int)value.Real);
            return true;
        }
        if (value.Kind == OpenCommonwealth.Core.EngineValueKind.Bool)
        {
            result = value.Flag ? 1 : 0;
            return true;
        }
        result = 0;
        return false;
    }

    private static HashSet<ushort> BuildIds(params string[] names)
    {
        var ids = new HashSet<ushort>();
        foreach (var name in names)
            if (Radicle.Interop.ConditionFunctions.Id(name) is { } id) ids.Add(id);
        return ids;
    }

    private static IReadOnlyDictionary<ushort, FactEvaluator> BuildEvaluators(params (string Name, FactEvaluator Evaluator)[] rows)
    {
        var table = new Dictionary<ushort, FactEvaluator>();
        foreach (var (name, evaluator) in rows)
            if (Radicle.Interop.ConditionFunctions.Id(name) is { } id) table[id] = evaluator;
        return table;
    }
}

// Requires: actor is one subject's facts and store, when given, supplies the globals and quests every subject shares.
public sealed class ActorConditionFacts(ActorFacts actor, LiveStateStore? store = null, FormKey? contextQuest = null) : IConditionFacts
{
    public double? Level => actor.Level;

    public bool? HasPerk(FormKey perk) => actor.HasPerk?.Invoke(perk) ?? actor.Perks?.Contains(perk);

    public bool? HasKeyword(FormKey keyword) => actor.Keywords?.Contains(keyword);

    public bool? WornHasKeyword(FormKey keyword) => actor.WornKeywords?.Contains(keyword);

    public bool? InFaction(FormKey faction) => actor.Factions is { } factions ? factions.TryGetValue(faction, out var rank) && rank >= 0 : null;

    public int? FactionRank(FormKey faction) => actor.Factions is { } factions ? (factions.TryGetValue(faction, out var rank) ? rank : -1) : null;

    public bool? IsId(FormKey form) => actor.Base is { } own ? own == form : null;

    public FormKey? BaseForm => actor.Base;

    public bool? IsReference(FormKey reference) => actor.Ref is { } own ? own == reference : null;

    public bool? IsRace(FormKey race) => actor.Race is { } own ? own == race : null;

    public bool? IsVoiceType(FormKey voice) => actor.Voice is { } own ? own == voice : null;

    public bool? InCell(FormKey cell) => actor.Cell is { } own ? own == cell : null;

    public bool? SameSexAsPc => actor.Sex is { } own && store?.Actor(LiveStateStore.PlayerKey)?.Sex is { } player ? own == player : null;

    public double? CurrentTime => store?.HourOfDay;

    public bool? IsAliasRef(FormKey? quest, int alias) =>
        (quest ?? contextQuest) is { } q && alias >= 0 && store?.CurrentAliases is { } aliases && actor.Ref is { } reference
            ? aliases.IsAliasRef(q, alias, reference, actor.Base)
            : null;

    public int? Sex => actor.Sex;

    public bool? IsDead => actor.Dead;

    public double? HealthFraction => actor.HealthPercentage;

    public double? ActorValue(FormKey actorValue) => actor.Values is { } values && values.TryGetValue(actorValue, out var value) ? value : null;

    public int? ItemsHeld(FormKey item) => actor.Items?.Invoke(item);

    public double? Global(FormKey global) => store?.GlobalValue(global);

    public int? CombatState => actor.CombatState;

    public bool? IsSneaking => actor.IsSneaking;

    public double? RandomPercent => store?.RandomPercentProvider?.Invoke() ?? Random.Shared.Next(0, 100);

    public IQuestState? Quests => store?.CurrentQuests;
}
