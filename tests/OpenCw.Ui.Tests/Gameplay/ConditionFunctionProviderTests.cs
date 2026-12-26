using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class ConditionFunctionProviderTests
{
    private const byte Equal = 0;
    private const byte NotEqual = 0x20;
    private const byte Greater = 0x40;
    private const byte AtLeast = 0x60;
    private const byte Less = 0x80;

    private static readonly FormKey Form = new("Synthetic.esp", 0x200);
    private static readonly FormKey Other = new("Synthetic.esp", 0x201);

    private sealed class Facts : IConditionFacts
    {
        public double? Level { get; init; }
        public bool? Perk { get; init; }
        public bool? Keyword { get; init; }
        public bool? Worn { get; init; }
        public bool? Faction { get; init; }
        public int? Rank { get; init; }
        public bool? Id { get; init; }
        public bool? Race { get; init; }
        public int? Sex { get; init; }
        public bool? IsDead { get; init; }
        public double? HealthFraction { get; init; }
        public double? Value { get; init; }
        public int? Held { get; init; }
        public double? GlobalValue { get; init; }
        public int? CombatState { get; init; }
        public bool? IsSneaking { get; init; }
        public bool? IsMoving { get; init; }
        public bool? IsAiming { get; init; }
        public bool? IsSprinting { get; init; }
        public bool? IsBlocking { get; init; }
        public double? RandomPercent { get; init; }
        public IQuestState? Quests { get; init; }

        bool? IConditionFacts.HasPerk(FormKey perk) => Perk;
        bool? IConditionFacts.HasKeyword(FormKey keyword) => Keyword;
        bool? IConditionFacts.WornHasKeyword(FormKey keyword) => Worn;
        bool? IConditionFacts.InFaction(FormKey faction) => Faction;
        int? IConditionFacts.FactionRank(FormKey faction) => Rank;
        bool? IConditionFacts.IsId(FormKey form) => Id;
        bool? IConditionFacts.IsRace(FormKey race) => Race;
        double? IConditionFacts.ActorValue(FormKey actorValue) => Value;
        int? IConditionFacts.ItemsHeld(FormKey item) => Held;
        double? IConditionFacts.Global(FormKey global) => GlobalValue;
    }

    private sealed class FakeQuests(QuestState state, int stage, params int[] done) : IQuestState
    {
        public bool Known { get; init; } = true;
        public bool IsKnown(FormKey quest) => Known;
        public QuestState StateOf(FormKey quest) => state;
        public int StageOf(FormKey quest) => stage;
        public bool StageDone(FormKey quest, int stageNumber) => done.Contains(stageNumber);
    }

    private sealed class ItemFacts(int count) : IRecipeFacts
    {
        public double? Level => null;
        public bool? HasPerk(FormKey perk) => null;
        public bool? HasKeyword(FormKey keyword) => null;
        public bool? InFaction(FormKey faction) => null;
        public bool? IsId(FormKey form) => null;
        public double? Global(FormKey global) => null;
        public int ItemCount(FormKey item) => count;
    }

    private static RecipeCondition Row(string function, byte op, float expected, int param1 = 0, int param2 = 0, uint runOn = 0, bool form = true) =>
        new(new RadicleCondition(op, BitConverter.SingleToUInt32Bits(expected), RadicleConditionFunctions.Id(function)!.Value, 0, param1, param2, runOn, 0, 0, null, null),
            null, form ? Form : null, null, null);

    private static CtdaVerdict Run(IConditionFacts? facts, params RecipeCondition[] rows) => ConditionFunctionProvider.Verdict(rows, facts);

    [Fact]
    public void SexComparesTheOrdinalToTheConditionParameter()
    {
        Assert.Equal(CtdaVerdict.True, Run(new Facts { Sex = 1 }, Row("GetIsSex", Equal, 1, param1: 1, form: false)));
        Assert.Equal(CtdaVerdict.False, Run(new Facts { Sex = 0 }, Row("GetIsSex", Equal, 1, param1: 1, form: false)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts(), Row("GetIsSex", Equal, 1, param1: 1, form: false)));
    }

    [Fact]
    public void FactionRankSeesNonMembersAsMinusOne()
    {
        Assert.Equal(CtdaVerdict.True, Run(new Facts { Rank = 2 }, Row("GetFactionRank", AtLeast, 1)));
        Assert.Equal(CtdaVerdict.False, Run(new Facts { Rank = -1 }, Row("GetFactionRank", AtLeast, 0)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts(), Row("GetFactionRank", AtLeast, 0)));
    }

    [Theory]
    [InlineData("GetInFaction")]
    [InlineData("GetIsID")]
    [InlineData("GetIsRace")]
    [InlineData("HasPerk")]
    [InlineData("HasKeyword")]
    [InlineData("WornHasKeyword")]
    public void FlagFunctionsAnswerTrueFalseAndUndecided(string function)
    {
        Facts Of(bool? answer) => new()
        {
            Faction = answer, Id = answer, Race = answer, Perk = answer, Keyword = answer, Worn = answer,
        };

        Assert.Equal(CtdaVerdict.True, Run(Of(true), Row(function, Equal, 1)));
        Assert.Equal(CtdaVerdict.False, Run(Of(false), Row(function, Equal, 1)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(Of(null), Row(function, Equal, 1)));
    }

    [Fact]
    public void FormFunctionsWithoutAFormParameterAreUndecided()
    {
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts { Perk = true }, Row("HasPerk", Equal, 1, form: false)));
    }

    [Fact]
    public void ActorValueIsComparedAsANumber()
    {
        Assert.Equal(CtdaVerdict.True, Run(new Facts { Value = 7 }, Row("GetValue", AtLeast, 5)));
        Assert.Equal(CtdaVerdict.False, Run(new Facts { Value = 3 }, Row("GetValue", AtLeast, 5)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts(), Row("GetValue", AtLeast, 5)));
    }

    [Fact]
    public void DeadAndHealthFractionAnswerOnlyWhenTheSubjectKnowsThem()
    {
        Assert.Equal(CtdaVerdict.True, Run(new Facts { IsDead = true }, Row("GetDead", Equal, 1, form: false)));
        Assert.Equal(CtdaVerdict.False, Run(new Facts { IsDead = false }, Row("GetDead", Equal, 1, form: false)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts(), Row("GetDead", Equal, 1, form: false)));
        Assert.Equal(CtdaVerdict.True, Run(new Facts { HealthFraction = 0.25 }, Row("GetHealthPercentage", Less, 0.5f, form: false)));
        Assert.Equal(CtdaVerdict.False, Run(new Facts { HealthFraction = 0.75 }, Row("GetHealthPercentage", Less, 0.5f, form: false)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts(), Row("GetHealthPercentage", Less, 0.5f, form: false)));
    }

    [Fact]
    public void CombatStateAndSneakingAnswerOnlyWhenKnown()
    {
        Assert.Equal(CtdaVerdict.True, Run(new Facts { CombatState = 1 }, Row("GetCombatState", Equal, 1, form: false)));
        Assert.Equal(CtdaVerdict.False, Run(new Facts { CombatState = 0 }, Row("GetCombatState", Equal, 1, form: false)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts(), Row("GetCombatState", Equal, 1, form: false)));
        Assert.Equal(CtdaVerdict.True, Run(new Facts { IsSneaking = true }, Row("IsSneaking", Equal, 1, form: false)));
        Assert.Equal(CtdaVerdict.False, Run(new Facts { IsSneaking = false }, Row("IsSneaking", Equal, 1, form: false)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts(), Row("IsSneaking", Equal, 1, form: false)));
    }

    [Fact]
    public void PlayerStateFunctionsReadTheSubject()
    {
        var facts = new Facts { IsMoving = false, IsAiming = true, IsSprinting = false, IsBlocking = true, RandomPercent = 40 };

        Assert.Equal(CtdaVerdict.True, Run(facts, Row("IsMoving", Equal, 0, form: false)));
        Assert.Equal(CtdaVerdict.True, Run(facts, Row("GetInIronSights", Equal, 1, form: false)));
        Assert.Equal(CtdaVerdict.False, Run(facts, Row("IsSprinting", Equal, 1, form: false)));
        Assert.Equal(CtdaVerdict.True, Run(facts, Row("IsBlocking", Equal, 1, form: false)));
        Assert.Equal(CtdaVerdict.True, Run(facts, Row("GetRandomPercent", Less, 50, form: false)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts(), Row("IsMoving", Equal, 0, form: false)));
        Assert.Equal(CtdaVerdict.True, Run(new PlayerRecipeFacts(new PlayerItems(), live: facts), Row("GetInIronSights", Equal, 1, form: false)));
    }

    [Fact]
    public void QuestFunctionsReadTheQuestState()
    {
        var running = new Facts { Quests = new FakeQuests(QuestState.Running, 20, 10, 20) };
        Assert.Equal(CtdaVerdict.True, Run(running, Row("GetStage", AtLeast, 20)));
        Assert.Equal(CtdaVerdict.False, Run(running, Row("GetStage", Greater, 20)));
        Assert.Equal(CtdaVerdict.True, Run(running, Row("GetStageDone", Equal, 1, param2: 10)));
        Assert.Equal(CtdaVerdict.False, Run(running, Row("GetStageDone", Equal, 1, param2: 30)));
        Assert.Equal(CtdaVerdict.True, Run(running, Row("GetQuestRunning", Equal, 1)));
        Assert.Equal(CtdaVerdict.False, Run(running, Row("GetQuestCompleted", Equal, 1)));
        Assert.Equal(CtdaVerdict.True, Run(new Facts { Quests = new FakeQuests(QuestState.Completed, 0) }, Row("GetQuestCompleted", Equal, 1)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts(), Row("GetStage", AtLeast, 20)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts(), Row("GetQuestRunning", Equal, 1)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts { Quests = new FakeQuests(QuestState.Running, 20) { Known = false } }, Row("GetQuestRunning", Equal, 1)));
    }

    [Fact]
    public void LevelItemsAndGlobalsStillAnswer()
    {
        Assert.Equal(CtdaVerdict.True, Run(new Facts { Level = 10 }, Row("GetLevel", AtLeast, 5, form: false)));
        Assert.Equal(CtdaVerdict.False, Run(new Facts { Level = 2 }, Row("GetLevel", AtLeast, 5, form: false)));
        Assert.Equal(CtdaVerdict.True, Run(new Facts { Held = 3 }, Row("GetItemCount", Greater, 2)));
        Assert.Equal(CtdaVerdict.True, Run(new Facts { GlobalValue = 4 }, Row("GetGlobalValue", Equal, 4)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts(), Row("GetGlobalValue", Equal, 4)));
    }

    [Fact]
    public void RecipeFactsAnswerItemCountsThroughTheirOwnCounter()
    {
        Assert.Equal(CtdaVerdict.True, Run(new ItemFacts(3), Row("GetItemCount", Greater, 2)));
        Assert.Equal(CtdaVerdict.False, Run(new ItemFacts(1), Row("GetItemCount", Greater, 2)));
    }

    [Fact]
    public void FunctionsWithoutEngineDataStayUndecided()
    {
        var everything = new Facts { Level = 1, Perk = true, Keyword = true, Value = 1, IsDead = true };
        Assert.False(ConditionFunctionProvider.Answers(RadicleConditionFunctions.Id("GetDistance")!.Value));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(everything, Row("GetRandomPercent", Less, 50, form: false)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(everything, Row("GetDistance", Less, 50)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(everything, Row("EPMagic_SpellHasKeyword", Equal, 1)));
    }

    [Fact]
    public void RowsRunOnAnotherSubjectAreUndecided()
    {
        Assert.Equal(CtdaVerdict.Unevaluable, Run(new Facts { Perk = true }, Row("HasPerk", Equal, 1, runOn: 1)));
        Assert.Equal(CtdaVerdict.True, ConditionFunctionProvider.Verdict([Row("HasPerk", Equal, 1, runOn: 1)], new Facts { Perk = true }, 1));
    }

    [Fact]
    public void AMissingSubjectIsUndecidedAndNoRowsIsTrue()
    {
        Assert.Equal(CtdaVerdict.Unevaluable, Run(null, Row("HasPerk", Equal, 1)));
        Assert.Equal(CtdaVerdict.True, Run(null));
    }

    [Fact]
    public void OneUndecidedAndRowDoesNotHideAFalseOne()
    {
        var facts = new Facts { Perk = false };
        Assert.Equal(CtdaVerdict.False, Run(facts, Row("HasPerk", Equal, 1), Row("GetDistance", Less, 5)));
    }

    [Fact]
    public void PerkTabsReadTheSharedProviderThroughHolds()
    {
        var facts = new Facts { Sex = 1, IsDead = false };
        Assert.True(PerkEntryPointEvaluator.Holds([Row("GetIsSex", Equal, 1, param1: 1, form: false), Row("GetDead", Equal, 0, form: false)], facts));
        Assert.False(PerkEntryPointEvaluator.Holds([Row("GetIsSex", Equal, 1, param1: 0, form: false)], facts));
        Assert.Null(PerkEntryPointEvaluator.Holds([Row("GetDistance", Less, 5)], facts));
        Assert.Null(PerkEntryPointEvaluator.Holds([Row("GetIsSex", Equal, 1, param1: 1, form: false)], null));
        Assert.True(PerkEntryPointEvaluator.Holds([], null));
    }

    [Fact]
    public void ActorFactsFeedTheSameProvider()
    {
        var actor = new ActorFacts(
            Base: Form, Race: Other, Factions: new Dictionary<FormKey, int> { [Form] = 2 }, Keywords: new HashSet<FormKey> { Other },
            Level: 8, Dead: false, Values: new Dictionary<FormKey, double?> { [Form] = 6 }, Sex: 0, Items: _ => 4, CombatState: 2);
        var facts = new ActorConditionFacts(actor);

        Assert.Equal(CtdaVerdict.True, Run(facts, Row("GetIsID", Equal, 1)));
        Assert.Equal(CtdaVerdict.True, Run(facts, Row("GetInFaction", Equal, 1)));
        Assert.Equal(CtdaVerdict.True, Run(facts, Row("GetFactionRank", Equal, 2)));
        Assert.Equal(CtdaVerdict.False, Run(facts, Row("HasKeyword", Equal, 1)));
        Assert.Equal(CtdaVerdict.True, Run(facts, Row("GetLevel", AtLeast, 8, form: false)));
        Assert.Equal(CtdaVerdict.True, Run(facts, Row("GetDead", Equal, 0, form: false)));
        Assert.Equal(CtdaVerdict.True, Run(facts, Row("GetValue", Equal, 6)));
        Assert.Equal(CtdaVerdict.True, Run(facts, Row("GetIsSex", Equal, 1, param1: 0, form: false)));
        Assert.Equal(CtdaVerdict.True, Run(facts, Row("GetItemCount", Equal, 4)));
        Assert.Equal(CtdaVerdict.True, Run(facts, Row("GetCombatState", Equal, 2, form: false)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(facts, Row("GetGlobalValue", Equal, 1)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(facts, Row("GetStage", Equal, 1)));
    }

    [Fact]
    public void AnActorValueTheSubjectCannotReadIsUndecidedAndARealZeroIsKnown()
    {
        var unread = new ActorConditionFacts(new ActorFacts(null, null, null, null, null, null, Values: new Dictionary<FormKey, double?> { [Form] = null }));
        var zero = new ActorConditionFacts(new ActorFacts(null, null, null, null, null, null, Values: new Dictionary<FormKey, double?> { [Form] = 0 }));
        var absent = new ActorConditionFacts(new ActorFacts(null, null, null, null, null, null, Values: new Dictionary<FormKey, double?>()));

        Assert.Equal(CtdaVerdict.Unevaluable, Run(unread, Row("GetValue", Equal, 0)));
        Assert.Equal(CtdaVerdict.Unevaluable, Run(absent, Row("GetValue", Equal, 0)));
        Assert.Equal(CtdaVerdict.True, Run(zero, Row("GetValue", Equal, 0)));
        Assert.Equal(CtdaVerdict.False, Run(zero, Row("GetValue", Greater, 0)));
    }
}
