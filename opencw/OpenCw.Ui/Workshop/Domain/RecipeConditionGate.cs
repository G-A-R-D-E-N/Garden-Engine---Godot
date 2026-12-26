using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Workshop;
using CtdaRule = global::OpenCommonwealth.Services.Conditions.CtdaRule;
using FormKey = global::Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.Ui.Workbench;

public static class RecipeConditionGate
{
    private const byte FlagsNeedingMoreContext = 0x02 | 0x08 | 0x10;
    public const uint RunOnSubject = 0;
    public const uint RunOnTarget = 1;
    private const uint RunOnReference = 2;
    private const uint PlayerReference = OpenCommonwealth.Services.Interaction.PlayerIdentity.PlayerRefId;

    private static readonly CtdaInput Unknown = CtdaEvaluator.Unknown;
    private static readonly ushort? ItemKeywordFunction = RadicleConditionIds.Id("ModdedItemHasKeyword");

    // Invariant: unevaluable never passes. See docs/code-notes/workshop-recipes.md.
    public static bool Passes(IReadOnlyList<RecordCondition>? conditions, IRecipeFacts? facts) =>
        Evaluate(conditions, facts) == CtdaVerdict.True;

    // Precondition: a null condition list is unevaluable, never true.
    public static CtdaVerdict Evaluate(IReadOnlyList<RecordCondition>? conditions, IRecipeFacts? facts) =>
        conditions is null ? CtdaVerdict.Unevaluable : Verdict(conditions, facts, RunOnSubject);

    public static bool Passes(IReadOnlyList<RecordCondition>? conditions, IRecipeFacts? facts, Func<RecordCondition, double?> world) =>
        conditions is not null && Verdict(conditions, facts, RunOnSubject, world) == CtdaVerdict.True;

    public static bool ReadsItem(IReadOnlyList<RecordCondition>? conditions) =>
        conditions is not null && conditions.Any(c => c.Row.Function == ItemKeywordFunction);

    // Invariant: a null lookup means no item is chosen yet, so each item row takes whichever answer satisfies it.
    public static Func<RecordCondition, double?> ItemRows(Func<FormKey, bool?>? itemHas, IRecipeFacts? facts) =>
        Answered(function => function == ItemKeywordFunction,
            itemHas is null ? null : c => c.Param1 is { } keyword && itemHas(keyword) is { } has ? has ? 1.0 : 0.0 : null, facts);

    // Invariant: answers only the player's own rows of the functions named by mine; a null answer source takes whichever value satisfies the row.
    internal static Func<RecordCondition, double?> Answered(Func<ushort, bool> mine, Func<RecordCondition, double?>? answer, IRecipeFacts? facts) => c =>
    {
        if (!mine(c.Row.Function) || !OnPlayer(c.Row.RunOn, c.Row.Reference, RunOnSubject) || (c.Row.FlagsByte & FlagsNeedingMoreContext) != 0) return null;
        return answer is null ? Satisfying(c, facts) : answer(c);
    };

    // Invariant: every compare operator is met by the compared value or one of its two neighbouring floats.
    private static double Satisfying(RecordCondition c, IRecipeFacts? facts)
    {
        var rule = Rule(c);
        var compared = c.Global is { } global ? facts?.Global(global) ?? 0 : c.ComparisonFloat;
        var near = (float)compared;
        foreach (var candidate in new[] { near, MathF.BitIncrement(near), MathF.BitDecrement(near) })
        {
            var input = CtdaEvaluator.Input(rule, candidate, () => c.Global is { } comparison ? facts?.Global(comparison) : null);
            if (CtdaEvaluator.Evaluate([rule], [input]).Verdict == CtdaVerdict.True) return candidate;
        }
        return compared;
    }

    private static CtdaRule Rule(RecordCondition c) => new(c.Row.FlagsByte, c.Row.ComparisonRaw, c.Row.Function, c.Row.RunOn, c.Row.Reference);

    private static bool OnPlayer(uint runOn, uint reference, uint playerRunOn) =>
        runOn == playerRunOn || (runOn == RunOnReference && reference == PlayerReference);

    public static CtdaVerdict Verdict(IReadOnlyList<RecordCondition> conditions, IRecipeFacts? facts, uint playerRunOn, Func<RecordCondition, double?>? world = null)
    {
        if (conditions.Count == 0) return CtdaVerdict.True;
        if (facts is null) return CtdaVerdict.Unevaluable;
        var rules = conditions.Select(Rule).ToArray();
        var values = conditions.Select((c, i) => world?.Invoke(c) is { } known
            ? CtdaEvaluator.Input(rules[i], known, () => c.Global is { } comparison ? facts.Global(comparison) : null)
            : Value(c, facts, playerRunOn)).ToArray();
        try
        {
            return CtdaEvaluator.Evaluate(rules, values).Verdict;
        }
        catch (Exception ex) when (RadicleRecordFailures.IsRadicleFailure(ex))
        {
            return CtdaVerdict.Unevaluable;
        }
    }

    private static CtdaInput Value(RecordCondition c, IRecipeFacts facts, uint playerRunOn)
    {
        var row = c.Row;
        if (!OnPlayer(row.RunOn, row.Reference, playerRunOn) || (row.FlagsByte & FlagsNeedingMoreContext) != 0) return Unknown;
        return ConditionFunctionProvider.Input(row, c.Param1, c.Global, facts);
    }
}

internal static class RecipePerkRequirements
{
    private const string NextPerkPath = "PERK\\NextPerk";
    private const int MaxChainSteps = 16;
    private static readonly ushort? HasPerkFunction = RadicleConditionIds.Id("HasPerk");

    public static bool PassesWithoutPerks(IReadOnlyList<RecordCondition>? conditions, IRecipeFacts? facts, Func<RecordCondition, double?>? world = null)
    {
        if (conditions is null || facts is null) return false;
        var owned = new PerksAssumed(facts);
        return RecipeConditionGate.Verdict(conditions, facts, RecipeConditionGate.RunOnSubject,
            c => c.Row.Function == HasPerkFunction && RecipeConditionGate.Passes([c], owned) ? 1.0 : world?.Invoke(c)) == CtdaVerdict.True;
    }

    public static IReadOnlyList<WorkshopPerk> Extract(
        IRecordReader reader,
        IReadOnlyList<RecordCondition>? conditions,
        IRecipeFacts? facts,
        Dictionary<string, int>? rankCache = null,
        Func<RecordCondition, double?>? world = null)
    {
        if (HasPerkFunction is not { } fn || conditions is not { Count: > 0 })
            return [];
        return conditions.Select((c, i) => (Condition: c, Index: i))
            .Where(x => x.Condition.Row.Function == fn && x.Condition.Param1 is not null)
            .GroupBy(x => RecordKey.Format(x.Condition.Param1!.Value), StringComparer.OrdinalIgnoreCase)
            .Select(perk =>
            {
                var name = reader.Name(perk.Key) ?? reader.EditorId(perk.Key) ?? perk.Key;
                var rank = RankOf(reader, perk.Key, rankCache);
                var met = facts is not null && perk.All(x =>
                    RecipeConditionGate.Verdict(OrGroup(conditions, x.Index), facts, RecipeConditionGate.RunOnSubject, world) == CtdaVerdict.True);
                return new WorkshopPerk(name, rank, met);
            }).ToArray();
    }

    private static RecordCondition[] OrGroup(IReadOnlyList<RecordCondition> conditions, int index)
    {
        var start = index;
        while (start > 0 && (conditions[start - 1].Row.FlagsByte & 1) != 0) start--;
        var end = index;
        while (end < conditions.Count - 1 && (conditions[end].Row.FlagsByte & 1) != 0) end++;
        return conditions.Skip(start).Take(end - start + 1).ToArray();
    }

    public static int RankOf(IRecordReader reader, string perkKey, Dictionary<string, int>? cache = null)
    {
        if (cache is { Count: > 0 })
            return cache.GetValueOrDefault(perkKey);
        var failures = reader.FailureCount;
        var ranks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        PopulateRanks(reader, ranks);
        if (cache is not null && reader.FailureCount == failures)
            foreach (var (key, rank) in ranks)
                cache[key] = rank;
        return ranks.GetValueOrDefault(perkKey);
    }

    private static void PopulateRanks(IRecordReader reader, Dictionary<string, int> ranks)
    {
        var nextByPerk = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var hasIncoming = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in reader.Winners("PERK"))
        {
            if (RecordKey.TryParse(reader.Scalar(id, NextPerkPath), out var plugin, out var local) && local != 0)
            {
                var next = RecordKey.Format(plugin, local);
                nextByPerk[id] = next;
                hasIncoming.Add(next);
            }
        }
        foreach (var root in nextByPerk.Keys)
        {
            if (hasIncoming.Contains(root))
                continue;
            var step = root;
            for (var rank = 1; rank <= MaxChainSteps; rank++)
            {
                if (!ranks.TryAdd(step, rank) || !nextByPerk.TryGetValue(step, out var next))
                    break;
                step = next;
            }
        }
    }

    private sealed class PerksAssumed(IRecipeFacts inner) : IRecipeFacts
    {
        public double? Level => inner.Level;
        public bool? HasPerk(FormKey perk) => true;
        public bool? HasKeyword(FormKey keyword) => inner.HasKeyword(keyword);
        public bool? InFaction(FormKey faction) => inner.InFaction(faction);
        public bool? IsId(FormKey form) => inner.IsId(form);
        public double? Global(FormKey global) => inner.Global(global);
        public int ItemCount(FormKey item) => inner.ItemCount(item);
        public bool? WornHasKeyword(FormKey keyword) => inner.WornHasKeyword(keyword);
        public int? FactionRank(FormKey faction) => inner.FactionRank(faction);
        public bool? IsRace(FormKey race) => inner.IsRace(race);
        public int? Sex => inner.Sex;
        public bool? IsDead => inner.IsDead;
        public double? HealthFraction => inner.HealthFraction;
        public double? ActorValue(FormKey actorValue) => inner.ActorValue(actorValue);
        public int? CombatState => inner.CombatState;
        public bool? IsSneaking => inner.IsSneaking;
        public OpenCommonwealth.Services.Dialogue.IQuestState? Quests => inner.Quests;
    }
}
