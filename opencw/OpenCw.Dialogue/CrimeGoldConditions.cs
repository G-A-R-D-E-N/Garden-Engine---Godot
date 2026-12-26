using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

public static class CrimeGoldConditions
{
    private static readonly ushort Total = Id("GetCrimeGold");
    private static readonly ushort Violent = Id("GetCrimeGoldViolent");
    private static readonly ushort Nonviolent = Id("GetCrimeGoldNonviolent");

    public static bool Answers(ushort function) => function == Total || function == Violent || function == Nonviolent;

    public static double Gold(ushort function, FormKey faction, CrimeGoldReader gold) =>
        (function == Nonviolent ? 0d : gold(faction, violent: true)) + (function == Violent ? 0d : gold(faction, violent: false));

    internal static IReadOnlyList<ConditionInput> Fill(IReadOnlyList<ConditionInput> values, LiveStateStore store,
        IReadOnlyList<InfoCondition> conditions, bool playerSpoken, DialogueSource source)
    {
        if (store.CrimeGold is not { } gold) return values;
        var filled = values.ToArray();
        for (int i = 0; i < filled.Length; i++)
        {
            var c = conditions[i];
            if (!Answers(c.Rule.Function) || c.Param is not { } faction
                || (c.Rule.FlagsByte & ConditionFunctions.FlagsNeedingMoreContext) != 0 || !AsksPlayer(c, playerSpoken, source))
                continue;
            filled[i] = RadicleCtdaAdapter.Input(c.Rule, Gold(c.Rule.Function, faction, gold),
                () => c.ComparisonGlobal is { } g ? store.GlobalValue(g) : null);
        }
        return filled;
    }

    private static bool AsksPlayer(InfoCondition condition, bool playerSpoken, DialogueSource source)
    {
        var held = condition.Row is not { } row ? null : (ConditionRunOn)condition.Rule.RunOn switch
        {
            ConditionRunOn.QuestAlias => source.Alias?.Invoke((int)row.Unknown3)?.Ref,
            ConditionRunOn.Target => source.Target?.Ref,
            _ => null,
        };
        return held is not null
            ? held == source.PlayerRef
            : DialogueRules.TargetOf(condition.Rule.RunOn, condition.ReferenceIsPlayer, playerSpoken) == ConditionTarget.Player;
    }

    private static ushort Id(string name) =>
        Radicle.Interop.ConditionFunctions.Id(name) ?? throw new InvalidOperationException($"Radicle's condition table has no {name}.");
}
