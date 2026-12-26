using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCommonwealth.Tests;

public sealed class CrimeGoldDialogueTests
{
    private static readonly FormKey Settlement = new("Fallout4.esm", 0x2CB4);
    private static readonly FormKey Voice = new("Fallout4.esm", 0xF61BB);
    private static readonly FormKey Player = new("Fallout4.esm", 0x14);

    private static readonly ushort Total = Id("GetCrimeGold");
    private static readonly ushort Violent = Id("GetCrimeGoldViolent");
    private static readonly ushort Nonviolent = Id("GetCrimeGoldNonviolent");

    private static ushort Id(string name) => Radicle.Interop.ConditionFunctions.Id(name)!.Value;

    private static InfoCondition Row(ushort function, ConditionRunOn runOn, FormKey? param, bool referenceIsPlayer = false, byte flags = 0, int alias = 0) =>
        new(new ConditionRule(flags, 0, function, (uint)runOn, 0), param, null, 0, referenceIsPlayer, null, 0,
            new Radicle.Interop.Record(new IntPtr(1), null!), new RadicleCondition(flags, 0, function, 0, 0, 0, (uint)runOn, 0, alias, null, null));

    private static ConditionInput Answer(InfoCondition row, CrimeGoldReader? gold, Func<int, ActorFacts?>? alias = null)
    {
        var npc = new ActorFacts(null, null, new Dictionary<FormKey, int>(), null, null, false);
        var source = new DialogueSource(npc, 12, () => npc with { Ref = Player }, Player, _ => null, Alias: alias);
        var store = new LiveStateStore { CrimeGold = gold };
        return DialogueConditionValues.ValuesFrom((_, rows, _) => rows.Select(_ => new ConditionInput(false, 0, false, 0, 0, 0)).ToList(),
            store, [row], false, source)[0];
    }

    private static int Held(FormKey faction, bool violent) => faction != Settlement ? 0 : violent ? 1000 : 40;

    [Fact]
    public void Crime_gold_rows_on_the_player_answer_from_the_ledger()
    {
        double Value(ushort function) => Answer(Row(function, ConditionRunOn.Reference, Settlement, true), Held).Value;

        Assert.Equal(1040, Value(Total));
        Assert.Equal(1000, Value(Violent));
        Assert.Equal(40, Value(Nonviolent));
    }

    [Fact]
    public void Crime_gold_rows_stay_unknown_without_a_ledger_a_faction_or_the_player()
    {
        Assert.False(Answer(Row(Total, ConditionRunOn.Reference, Settlement, true), null).Known);
        Assert.False(Answer(Row(Total, ConditionRunOn.Reference, null, true), Held).Known);
        Assert.False(Answer(Row(Total, ConditionRunOn.Subject, Settlement), Held).Known);
        Assert.False(Answer(Row(Total, ConditionRunOn.Reference, Settlement, true, 0x02), Held).Known);
    }

    [Fact]
    public void Crime_gold_alias_rows_answer_only_when_the_alias_holds_the_player()
    {
        var row = Row(Total, ConditionRunOn.QuestAlias, Settlement, alias: 7);
        var npc = new ActorFacts(null, null, null, null, null, null);

        Assert.Equal(1040, Answer(row, Held, id => id == 7 ? npc with { Ref = Player } : null).Value);
        Assert.False(Answer(row, Held, id => id == 7 ? npc with { Ref = new FormKey("Fallout4.esm", 0x99) } : null).Known);
        Assert.False(Answer(row, Held, _ => null).Known);
        Assert.False(Answer(row, Held).Known);
    }

    [Fact]
    public void Only_an_ownerless_line_that_asks_crime_gold_takes_its_quest_conditions()
    {
        var gold = Row(Total, ConditionRunOn.Reference, Settlement, true);
        var voiced = Row(ConditionFunctions.GetIsVoiceType, ConditionRunOn.Subject, Voice) with { Rule = new ConditionRule(0, 0x3F800000, ConditionFunctions.GetIsVoiceType, 0, 0) };

        Assert.True(DialogueRules.TakesQuestConditions(null, [gold]));
        Assert.False(DialogueRules.TakesQuestConditions(null, [voiced, gold]));
        Assert.False(DialogueRules.TakesQuestConditions(Player, [gold]));
        Assert.False(DialogueRules.TakesQuestConditions(null, []));
    }

    [Fact]
    public void A_voiced_or_owned_line_takes_quest_conditions_when_the_quest_asks_crime_gold()
    {
        var voiced = Row(ConditionFunctions.GetIsVoiceType, ConditionRunOn.Subject, Voice) with { Rule = new ConditionRule(0, 0x3F800000, ConditionFunctions.GetIsVoiceType, 0, 0) };

        Assert.True(DialogueRules.TakesQuestConditions(null, [voiced], true));
        Assert.True(DialogueRules.TakesQuestConditions(Player, [], true));
        Assert.False(DialogueRules.TakesQuestConditions(Player, [], false));
    }

    [Fact]
    public void An_alias_only_line_takes_its_quest_conditions_without_asking_crime_gold_itself()
    {
        var alias = Row(ConditionFunctions.GetIsAliasRef, ConditionRunOn.Subject, null) with { Rule = new ConditionRule(0, 0x3F800000, ConditionFunctions.GetIsAliasRef, 0, 0) };
        var voiced = Row(ConditionFunctions.GetIsVoiceType, ConditionRunOn.Subject, Voice) with { Rule = new ConditionRule(0, 0x3F800000, ConditionFunctions.GetIsVoiceType, 0, 0) };

        Assert.True(DialogueRules.TakesQuestConditions(null, [alias]));
        Assert.False(DialogueRules.TakesQuestConditions(null, [voiced, alias]));
        Assert.False(DialogueRules.TakesQuestConditions(null, [Row(ConditionFunctions.GetStage, ConditionRunOn.Subject, null)]));
    }

    [Fact]
    public void A_quest_condition_list_ends_its_own_group_before_the_line_rows()
    {
        const byte atLeast = 0x60;
        DialogueCondition Held(byte flags, ushort function) =>
            new(flags, BitConverter.SingleToUInt32Bits(1), function, 0, 0, 0, (uint)ConditionRunOn.Subject, 0, -1, null, null);

        const byte chained = atLeast | ConditionFunctions.FlagOr;
        var closed = DialogueRules.EndingGroup([Held(chained, Total), Held(chained, Violent)]);

        Assert.Equal([chained, atLeast], closed.Select(c => c.FlagsByte));
        Assert.Equal([Total, Violent], closed.Select(c => c.Function));
        Assert.Empty(DialogueRules.EndingGroup([]));
    }

    private static IReadOnlyList<InfoCondition> Parsed(RadicleEnvironment environment, FormKey info)
    {
        var record = environment.Winner(info)!.Value;
        var rows = environment.DialogueInfo(record).Conditions;
        return environment.ConditionParameters(record, rows.Select(row => ConditionFunctions.ToRadicle(row)).ToArray())
            .Select((typed, i) => DialogueRules.ConditionFrom(rows[i], typed, _ => null, record)).ToList();
    }

    [Fact]
    public void The_public_verdict_decides_crime_gold_rows_read_from_records()
    {
        const byte atLeast = 0x60;
        const string plugin = "CrimeGold.esp";
        using var file = PluginFile.Create(plugin);
        file.SetNextFormId(0x800);
        var faction = file.CreateFaction(null, null);
        var quest = file.CreateRawRecord("QUST", 131);
        var topic = file.CreateDialogueTopic(new FormKey(plugin, quest.LocalId), new DialogueTopicDraft(null, null, 50));
        FormKey Line(ushort function, float gold) => file.CreateDialogueInfo(new FormKey(plugin, topic.LocalId), new DialogueInfoDraft(0, 0, [],
            [new DialogueCondition(atLeast, BitConverter.SingleToUInt32Bits(gold), function, 0, checked((int)faction.LocalId), 0, (uint)ConditionRunOn.Subject, 0, -1, null, null)]));
        var cases = new (string Name, FormKey Info, bool Eligible)[]
        {
            ("total at the held amount", Line(Total, 1040), true),
            ("total one above the held amount", Line(Total, 1041), false),
            ("violent at the held amount", Line(Violent, 1000), true),
            ("violent above the held amount", Line(Violent, 1001), false),
            ("nonviolent at the held amount", Line(Nonviolent, 40), true),
            ("nonviolent above the held amount", Line(Nonviolent, 41), false),
        };
        var directory = Directory.CreateTempSubdirectory("garden-crime-gold-");
        try
        {
            var path = Path.Combine(directory.FullName, "CrimeGold.esp");
            File.WriteAllBytes(path, file.ToBytes());
            using var environment = RadicleEnvironment.Load(new[] { path });
            var npc = new ActorFacts(null, null, new Dictionary<FormKey, int>(), null, null, false);
            var source = new DialogueSource(npc, 12, () => npc with { Ref = Player }, Player, _ => null);
            var held = new LiveStateStore { CrimeGold = (key, violent) => key != faction ? 0 : violent ? 1000 : 40 };
            var empty = new LiveStateStore();

            var wrong = cases.Where(c => DialogueConditionValues.Verdict(RecordEnvironmentAdapter.Of(environment), held, Parsed(environment, c.Info), true, source).Eligible != c.Eligible)
                .Select(c => c.Name);
            Assert.Empty(wrong);

            var parsed = Parsed(environment, cases[0].Info);
            Assert.NotNull(parsed[0].Source);
            Assert.NotNull(parsed[0].Row);
            Assert.Equal(faction, parsed[0].Param);
            var unanswered = DialogueConditionValues.Verdict(RecordEnvironmentAdapter.Of(environment), empty, parsed, true, source);
            Assert.False(unanswered.Eligible);
            Assert.Equal(Total, unanswered.Unevaluable);
            Assert.False(DialogueConditionValues.Verdict(RecordEnvironmentAdapter.Of(environment), held, parsed, false, source).Eligible);
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(600.0, 400.0, 512.0, 600.0)]
    [InlineData(null, 400.0, 512.0, 400.0)]
    [InlineData(null, null, 512.0, 512.0)]
    [InlineData(0.0, -5.0, 512.0, 512.0)]
    [InlineData(double.NaN, null, null, null)]
    public void ResolveMaxDistanceFo4Units_takes_first_positive_setting(double? dialogueMax, double? pipboyMax, double? engineDefault, double? expected)
    {
        Assert.Equal(expected, DialogueRules.ResolveMaxDistanceFo4Units(dialogueMax, pipboyMax, engineDefault));
    }

    [Theory]
    [InlineData(false, 0.0, null, true)]
    [InlineData(true, 2.0, 500.0, false)]
    [InlineData(true, 7.0, 500.0, false)]
    [InlineData(true, 8.0, 500.0, true)]
    [InlineData(true, 250.0, 500.0, true)]
    [InlineData(true, 5.0, 512.0, false)]
    [InlineData(true, 10.0, 512.0, true)]
    [InlineData(true, 250.0, null, false)]
    [InlineData(true, 250.0, 0.0, false)]
    [InlineData(true, 250.0, -10.0, false)]
    [InlineData(true, double.NaN, 500.0, false)]
    public void IsSceneSpeakerOutOfRange_rejects_unloaded_and_distant_speakers(bool speakerLoaded, double distanceMeters, double? maxFo4Units, bool expectedOutOfRange)
    {
        Assert.Equal(expectedOutOfRange, DialogueRules.IsSceneSpeakerOutOfRange(speakerLoaded, distanceMeters, maxFo4Units, 70.0));
    }
}
