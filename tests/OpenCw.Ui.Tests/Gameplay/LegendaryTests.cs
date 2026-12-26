using OpenCommonwealth.Services.Ui.Records;
using Xunit;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCw.Ui.Tests;

public class LegendaryRollTests
{
    private static readonly LegendaryRules Rules = new(1, 1, 3);

    private static bool[] Run(LegendaryRoll roll, LegendaryRules rules, int actors, double? chance, int draw = 99) =>
        Enumerable.Range(0, actors).Select(_ => roll.Roll(rules, chance, () => draw)).ToArray();

    [Fact]
    public void ASuccessNeedsTheGapToPassAgain()
    {
        Assert.Equal([false, false, false, true, false, false, false, true], Run(new LegendaryRoll(), Rules, 8, 100));
    }

    [Fact]
    public void AFailedDrawKeepsTheCounterRising()
    {
        var roll = new LegendaryRoll();

        Assert.DoesNotContain(true, Run(roll, Rules, 6, 0));
        Assert.True(roll.Roll(Rules, 100, () => 99));
    }

    [Fact]
    public void ActorsWithoutLegendaryDataStillCount()
    {
        var roll = new LegendaryRoll();

        Run(roll, Rules, 3, null);

        Assert.True(roll.Roll(Rules, 100, () => 0));
    }

    [Fact]
    public void TheThresholdIsTruncated()
    {
        Assert.Equal([false, true], Run(new LegendaryRoll(), new LegendaryRules(1, 0.5, 3), 2, 100));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void TheDrawMustBeBelowTheScaledChance(int draw, bool expected)
    {
        Assert.Equal(expected, new LegendaryRoll().Roll(new LegendaryRules(5, 0, 3), 0.5, () => draw));
    }

    [Fact]
    public void RulesAreReadForTheDifficultyAndAMissingSettingGivesNone()
    {
        var reader = new FakeRecordReader();
        Setting(reader, 1, LegendaryRules.RaritySetting, "GMST\\IntegerValue", "7");
        Setting(reader, 2, LegendaryRules.ChanceSettingPrefix + "H", "GMST\\FloatValue", "5");
        Setting(reader, 3, LegendaryRules.GapSettingPrefix + "H", "GMST\\FloatValue", "0.5");

        Assert.Equal(new LegendaryRules(5, 0.5, 7), LegendaryRules.Read(reader, 3));
        Assert.Null(LegendaryRules.Read(reader, 2));
    }

    private static void Setting(FakeRecordReader reader, uint local, string editorId, string path, string value) =>
        reader.Add($"{local:X6}:Test.esm", "GMST", editorId).Scalars[path] = value;
}

public class ActorTemplateChoiceTests
{
    private const string Npc = "000001:Test.esm", Legendary = "000002:Test.esm", Ref = "000009:Test.esm", List = "000003:Test.esm";

    private static uint Bits(params NpcTemplateSlot[] slots) => slots.Aggregate(0u, (bits, slot) => bits | 1u << (int)slot);

    [Fact]
    public void OnlyTemplatedCategoriesComeFromTheLegendaryNpc()
    {
        var choices = new ActorTemplateChoices();
        choices.SetRolled(Ref, Npc, Bits(NpcTemplateSlot.Inventory), Legendary);

        Assert.Equal(Legendary, choices.Root(Npc, Ref, NpcTemplateSlot.Inventory));
        Assert.Equal(Npc, choices.Root(Npc, Ref, NpcTemplateSlot.Stats));
        Assert.Equal(Npc, choices.Root(Npc, null, NpcTemplateSlot.Inventory));
    }

    [Fact]
    public void TheChoiceSurvivesASaveAndCountsAsRolled()
    {
        var choices = new ActorTemplateChoices();
        choices.SetRolled(Ref, Npc, Bits(NpcTemplateSlot.Stats), Legendary);
        choices.SetPick(Ref, List, Legendary);
        var loaded = new ActorTemplateChoices();

        loaded.Apply(choices.Sections());

        Assert.True(loaded.Rolled(Ref));
        Assert.Equal(Legendary, loaded.Root(Npc, Ref, NpcTemplateSlot.Stats));
        Assert.Equal(Legendary, loaded.Pick(Ref, List));
        loaded.Forget(Ref);
        Assert.False(loaded.Rolled(Ref));
    }

    [Fact]
    public void AWonDrawSurvivesASaveUntilTheReferenceIsForgotten()
    {
        var choices = new ActorTemplateChoices();
        choices.SetDrawn(Ref);
        var loaded = new ActorTemplateChoices();

        loaded.Apply(choices.Sections());

        Assert.True(loaded.Drawn(Ref));
        Assert.False(loaded.Rolled(Ref));
        loaded.Forget(Ref);
        Assert.False(loaded.Drawn(Ref));
    }

    [Fact]
    public void ASaveWithoutTheSectionClearsTheChoices()
    {
        var choices = new ActorTemplateChoices();
        choices.SetRolled(Ref, Npc, 0, Legendary);

        choices.Apply(new Dictionary<string, byte[]>());

        Assert.True(choices.IsEmpty);
    }

    [Theory]
    [InlineData("LVLN", true)]
    [InlineData("NPC_", false)]
    public void OnlyAnActorWithALeveledTemplateRolls(string linked, bool expected)
    {
        var reader = new FakeRecordReader();
        var npc = reader.Add(Npc, "NPC_");
        npc.Scalars[NpcRecordRows.TemplateFlagsPath] = "1";
        npc.Links["TPTA"] = [List];
        reader.Add(List, linked);

        Assert.Equal(expected, LegendaryTemplates.Eligible(reader, Npc));
    }
}
