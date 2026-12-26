using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using ConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCw.Ui.Tests;

public sealed class ActiveSpellEffectTests
{
    internal const string Spell = "05C528:Spells.esm";
    internal const string Effect = "05C527:Spells.esm";
    private const string Perk = "05C526:Spells.esm";
    internal const string SurvivalGlobal = "000812:Spells.esm";
    private const string Embrace = "0F3C1C:Spells.esm";

    private const string EmbraceSpell = "0F3C1D:Spells.esm";
    private const string SharedKeyword = "1C53CE:Spells.esm";

    private static readonly string Player = PlayerIdentity.PlayerRefKey;

    internal static RecordCondition Row(string function, string parameter, uint runOn = 0, uint reference = 0) =>
        new(new RadicleCondition(0, 0, ConditionFunctions.Id(function)!.Value, 0, 0, 0, runOn, reference, 0, null, null),
            null, FakeRecordReader.Key(parameter), null, null);

    internal static FakeRecordReader Records(string survival = "0")
    {
        var records = new FakeRecordReader();
        records.Add(Spell, "SPEL").SpellEffects = [new RecordSpellEffect(Effect, 1, 1440, false)];
        var effect = records.Add(Effect, "MGEF");
        effect.Rows = [Row("GetGlobalValue", SurvivalGlobal), Row("HasMagicEffect", Embrace, 2, PlayerIdentity.PlayerRefId)];
        effect.Scalars["MGEF\\PerkToApply"] = Perk;
        records.Add(SurvivalGlobal, "GLOB").Scalars["GLOB\\Value"] = survival;
        records.Add(Perk, "PERK").PerkEntries = new PerkEntryPointsRecord(FakeRecordReader.Key(Perk),
            [new PerkEntryPointEffect(0, 0, PerkEntryPointEvaluator.ModExperience, PerkEntryPointEvaluator.MultiplyValue, 1, 1.1f, [])]);
        return records;
    }

    private static MagicEffectApplication Application(FakeRecordReader records, ActiveMagicEffects active) =>
        new(active, (spell, _, target) => ActiveSpellEffects.Arrive(records, spell, target, active));

    [Fact]
    public void ACastAfterTheSleptHoursLastsItsFullRecordSecondsAndReplacesTheEarlierOne()
    {
        var active = new ActiveMagicEffects();
        var spells = Application(Records(), active);
        active.AdvanceTo(10, 20);
        Assert.True(spells.Apply(Spell, Player, Player));
        active.AdvanceTo(18, 20);
        Assert.Empty(active.Capture());

        Assert.True(spells.Apply(Spell, Player, Player));
        active.AdvanceTo(22, 20);
        Assert.Equal(720.0, Assert.Single(active.Capture()).RemainingSeconds, 6);
        Assert.True(spells.Apply(Spell, Player, Player));
        Assert.Equal(1440.0, Assert.Single(active.Capture()).RemainingSeconds, 6);
    }

    [Theory]
    [InlineData("2", 1.0)]
    [InlineData("6", -1.0)]
    [InlineData("0", 0.0)]
    public void ATimedCastOnAnNpcIsFoundByItsActorValueOnlyWhenTheRecordHoldsIt(string flags, double expected)
    {
        const string Npc = "000123:Spells.esm";
        const string Health = "0002D4:Spells.esm";
        var records = Records();
        var effect = records.Records[Effect];
        effect.Rows = [];
        effect.Scalars["MGEF\\Archetype"] = "0";
        effect.Scalars["MGEF\\Flags"] = flags;
        effect.Scalars["MGEF\\ActorValue"] = Health;
        var active = new ActiveMagicEffects();

        Assert.True(Application(records, active).Apply(Spell, Player, Npc));

        Assert.Equal(expected, active.Bonus(Npc, Health));
    }

    [Fact]
    public void AnEffectThatRanOutDuringSleepIsNotSavedOnceTheClockIsSettled()
    {
        var active = new ActiveMagicEffects();
        active.AdvanceTo(10, 20);
        Assert.True(Application(Records(), active).Apply(Spell, Player, Player));
        Assert.Single(ActiveMagicEffectsSave.Read(ActiveMagicEffectsSave.Sections(active)));

        active.AdvanceTo(18, 20);

        Assert.Empty(ActiveMagicEffectsSave.Read(ActiveMagicEffectsSave.Sections(active)));
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("1", false)]
    [InlineData("2", false)]
    [InlineData(null, false)]
    public void OnlyASelfTargetTypeFromTheRecordDeliversToTheCaster(string? targetType, bool expected)
    {
        var records = Records();
        if (targetType is not null) records.Records[Spell].Scalars["SPEL\\TargetType"] = targetType;

        Assert.Equal(expected, ActiveSpellEffects.DeliversToSelf(records, Spell));
        Assert.False(ActiveSpellEffects.DeliversToSelf(records, "000999:Spells.esm"));
    }

    [Fact]
    public void AnEffectWithNoConditionRowsStillApplies()
    {
        var records = Records();
        records.Records[Effect].Rows = [];
        var active = new ActiveMagicEffects();

        Assert.True(Application(records, active).Apply(Spell, Player, Player));
        Assert.Equal(Effect, Assert.Single(active.Capture()).Effect);
    }

    [Fact]
    public void TheEffectConditionsFromTheRecordHoldTheCastInactive()
    {
        var active = new ActiveMagicEffects();
        Assert.True(Application(Records(survival: "1"), active).Apply(Spell, Player, Player));
        Assert.Empty(active.Capture());
        Assert.True(Assert.Single(active.CaptureAll()).Inactive);
        active.Apply(Player, "embrace", Embrace, "", 1, 100);
        Assert.True(Application(Records(), active).Apply(Spell, Player, Player));
        Assert.Equal(Embrace, Assert.Single(active.Capture()).Effect);
    }

    [Fact]
    public void ACastEffectFollowsItsConditionWhileItLives()
    {
        var records = Records(survival: "1");
        var active = new ActiveMagicEffects();
        var subject = new ConditionSubject(Player, active);
        var changes = 0;
        Assert.True(Application(records, active).Apply(Spell, Player, Player));
        active.Changed += (_, _) => changes++;

        active.Retest(entry => ActiveSpellEffects.Holds(records, entry, subject));
        Assert.Empty(active.Capture());
        records.Records[SurvivalGlobal].Scalars["GLOB\\Value"] = "0";
        active.Retest(entry => ActiveSpellEffects.Holds(records, entry, subject));

        Assert.Equal(Effect, Assert.Single(active.Capture()).Effect);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void AnotherActorHoldsATimedConsumableAsAnActorValueModifier()
    {
        const string Npc = "000123:Test.esm";
        const string Value = "0002D4:Spells.esm";
        var active = new ActiveMagicEffects();
        ConsumableEffect timed = new(Weaken, 3, 30);

        Assert.True(ActiveSpellEffects.Consume(active, Npc, Potion, [timed], _ => false,
            effect => new ResolvedMagicModifier(effect.EffectId, Value, -effect.Magnitude, effect.Duration)));

        Assert.Equal(-3.0, active.Bonus(Npc, Value));
        Assert.False(ActiveSpellEffects.Consume(active, Npc, Potion, [new ConsumableEffect(Heal, 5, 0)], _ => false,
            effect => new ResolvedMagicModifier(effect.EffectId, "", effect.Magnitude, effect.Duration)));
    }

    [Fact]
    public void AStagePotionTakenBeforeItsValueActivatesLaterAndStopsAgain()
    {
        var records = PotionRecords();
        records.Records[Potion].EffectRows[0] = [Hunger(2)];
        var active = new ActiveMagicEffects();
        var stage = 1.0;
        var subject = new ConditionSubject(Player, active, ActorValue: (_, value) => value == HungerValue ? stage : null);
        bool? Holds(ActiveMagicEffect entry) => ActiveSpellEffects.Holds(records, entry, subject);

        var passing = ActiveSpellEffects.Passing(records, Potion, [[Hunger(2)], []], subject, keepInactive: true)!;
        Assert.True(ActiveSpellEffects.Consume(active, Player, Potion, passing, _ => true));
        Assert.Equal(Heal, Assert.Single(active.Capture()).Effect);
        var saved = ActiveMagicEffectsSave.Read(ActiveMagicEffectsSave.Sections(active));
        Assert.Contains(saved, entry => entry is { Effect: Weaken, Inactive: true, Index: 0 });

        stage = 2;
        active.Retest(Holds);
        Assert.Contains(active.Capture(), entry => entry.Effect == Weaken);

        stage = 3;
        active.Retest(Holds);
        Assert.DoesNotContain(active.Capture(), entry => entry.Effect == Weaken);
        Assert.Contains(active.CaptureAll(), entry => entry.Effect == Weaken);
    }

    [Fact]
    public void AnArrivingEffectThatDispelsWithKeywordsRemovesTheSpellSharingOne()
    {
        var records = Records();
        records.Records[Effect].Links["KWDA"] = [SharedKeyword];
        records.Add(EmbraceSpell, "SPEL").SpellEffects = [new RecordSpellEffect(Embrace, 1, 1440, false)];
        var embrace = records.Add(Embrace, "MGEF");
        embrace.Rows = [];
        embrace.Scalars["MGEF\\Flags"] = "274";
        embrace.Links["KWDA"] = [SharedKeyword];
        var active = new ActiveMagicEffects();
        var spells = Application(records, active);

        Assert.True(spells.Apply(Spell, Player, Player));
        Assert.True(spells.Apply(EmbraceSpell, Player, Player));

        var kept = Assert.Single(active.Capture());
        Assert.Equal((EmbraceSpell, Embrace), (kept.Source, kept.Effect));
        Assert.DoesNotContain(active.Capture(), entry => entry.Effect == Effect || entry.Source == Spell);
        Assert.True(spells.Apply(Spell, Player, Player));
        Assert.Equal(Embrace, Assert.Single(active.Capture()).Effect);
    }

    [Fact]
    public void ExperienceFollowsTheActiveEffectPerkThroughASaveAndLoad()
    {
        var records = Records();
        var active = new ActiveMagicEffects();
        Assert.Equal(100, Experience(records, active, Player, 100), 3);
        active.AdvanceTo(0, 20);
        Assert.True(Application(records, active).Apply(Spell, Player, Player));

        var loaded = new ActiveMagicEffects();
        loaded.AdvanceTo(500, 20);
        loaded.Restore(ActiveMagicEffectsSave.Read(ActiveMagicEffectsSave.Sections(active)));
        loaded.AdvanceTo(900, 20);

        Assert.Equal(1440, Assert.Single(loaded.Capture()).RemainingSeconds, 6);
        Assert.Equal(110, Experience(records, loaded, Player, 100), 3);
        Assert.Equal(100, Experience(records, loaded, "000999:Spells.esm", 100), 3);
    }

    private static double Experience(FakeRecordReader records, ActiveMagicEffects active, string target, double amount)
    {
        var perks = ActiveSpellEffects.GrantedPerks(records, active, target);
        return new PerkEntryPointEvaluator(_ => perks, records.PerkEntryPoints, (_, _) => null)
            .ApplyOr(PerkEntryPointEvaluator.ModExperience, "Player", amount);
    }

    internal const string Potion = "000857:Hunger.esm";
    private const string Weaken = "047663:Hunger.esm";
    private const string Heal = "047664:Hunger.esm";
    private const string HungerValue = "000856:Hunger.esm";

    private static RecordCondition Hunger(float stage) =>
        new(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(stage), ConditionFunctions.Id("GetValue")!.Value, 0, 0, 0, 0, 0, 0, null, null),
            null, FakeRecordReader.Key(HungerValue), null, null);

    internal static FakeRecordReader PotionRecords()
    {
        var records = new FakeRecordReader();
        records.Add(Potion, "ALCH").Effects = [new MagicEffectRow(Weaken, 2, 863913600, true), new MagicEffectRow(Heal, 4, 10, false)];
        records.Add(Weaken, "MGEF").Rows = [];
        records.Add(Heal, "MGEF").Rows = [];
        return records;
    }

    [Theory]
    [InlineData(2.0, true)]
    [InlineData(3.0, false)]
    public void APotionEffectAppliesOnlyAtItsHungerStage(double stage, bool weakens)
    {
        var passing = ActiveSpellEffects.Passing(PotionRecords(), Potion, [[Hunger(2)], []],
            new ConditionSubject(PlayerIdentity.PlayerRefKey, ActorValue: (_, value) => value == HungerValue ? stage : null));

        Assert.Equal(weakens ? new[] { Weaken, Heal } : new[] { Heal }, passing!.Select(effect => effect.EffectId));
        Assert.All(passing, effect => Assert.False(effect.Conditional));
    }

    [Fact]
    public void AnEffectWhoseOwnConditionsPassedReachesVitals()
    {
        var records = PotionRecords();
        records.Records[Heal].Rows = [Hunger(2)];
        var subject = new ConditionSubject(PlayerIdentity.PlayerRefKey, ActorValue: (_, _) => 2);
        var vitals = new PlayerVitals(100, 50, 50, 50);

        var instant = ActiveSpellEffects.Passing(records, Potion, [[], []], subject)!
            .Where(effect => effect.EffectId == Heal).Select(effect => effect with { Duration = 0 }).ToArray();

        Assert.True(VitalsEffects.Apply(vitals, Potion, instant, new ConditionedHealth()));
        Assert.Equal(54, vitals.Health);
    }

    private sealed class ConditionedHealth : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) => new(MagicEffectKind.ValueModifier, 0, TrackedActorValue.Health, Conditions: 1);
    }

    [Fact]
    public void ACarriedEffectAnswersHasMagicEffect()
    {
        var subject = new ConditionSubject(PlayerIdentity.PlayerRefKey, new ActiveMagicEffects(), Carried: (_, effect) => effect == Weaken);

        var passing = ActiveSpellEffects.Passing(PotionRecords(), Potion, [[Row("HasMagicEffect", Weaken)], []], subject);

        Assert.Equal(new[] { Heal }, passing!.Select(effect => effect.EffectId));
    }

    [Fact]
    public void TakingAStagePotionAgainAfterTheStageDroppedRemovesItsDebuff()
    {
        var active = new ActiveMagicEffects();
        var records = PotionRecords();
        var stage = 2.0;
        var subject = new ConditionSubject(PlayerIdentity.PlayerRefKey, ActorValue: (_, _) => stage);

        Assert.True(ActiveSpellEffects.Consume(active, subject.Target, Potion,
            ActiveSpellEffects.Passing(records, Potion, [[Hunger(2)], []], subject)!, _ => throw new InvalidOperationException()));
        Assert.Contains(active.Capture(), entry => entry.Effect == Weaken);

        stage = 1;
        Assert.True(ActiveSpellEffects.Consume(active, subject.Target, Potion,
            ActiveSpellEffects.Passing(records, Potion, [[Hunger(2)], []], subject)!, _ => throw new InvalidOperationException()));
        Assert.DoesNotContain(active.Capture(), entry => entry.Effect == Weaken);
    }

    private const string Cure = "0008AB:Disease.esm";
    private const string CureEffect = "0008AC:Disease.esm";
    private const string Disease = "000890:Disease.esm";
    private const string Sickness = "0008A9:Disease.esm";
    private const string DiseaseKeyword = "000891:Disease.esm";

    private static FakeRecordReader DiseaseRecords()
    {
        var records = new FakeRecordReader();
        var cure = records.Add(CureEffect, "MGEF");
        cure.Scalars["MGEF\\Flags"] = "770";
        cure.Links["KWDA"] = [DiseaseKeyword];
        records.Add(Sickness, "MGEF").Links["KWDA"] = [DiseaseKeyword];
        return records;
    }

    [Fact]
    public void ACureDispelsTheEffectsOfAnItemThatSharesItsKeyword()
    {
        var records = DiseaseRecords();
        var active = new ActiveMagicEffects();
        active.Apply(Player, Disease, Sickness, "", 1, 100);
        active.Apply(Player, "other", Heal, "", 1, 100);
        var cure = new KeywordDispel(records, () => active, Player);

        Assert.False(cure.Run([new ConsumableEffect(CureEffect, 1, 0, true)]));
        Assert.False(cure.Run([new ConsumableEffect(CureEffect, 1, 300)]));
        Assert.Equal(2, active.Capture().Count);

        Assert.True(cure.Run([new ConsumableEffect(CureEffect, 1, 0)]));
        Assert.Equal(Heal, Assert.Single(active.Capture()).Effect);
    }

    [Fact]
    public void UsingACureFromThePipBoyDispelsAndIsNotRefused()
    {
        var records = DiseaseRecords();
        var active = new ActiveMagicEffects();
        active.Apply(Player, Disease, Sickness, "", 1, 100);
        var items = new PlayerItems();
        var host = new WeaponInventoryHost(new WeaponController(items), items, _ => null, new WeaponHostOptions(
            new PlayerVitals(100, 50, 90, 40), new RecordMagicEffects(records), Dispel: new KeywordDispel(records, () => active, Player)));
        ConsumableEffect[] effects = [new(CureEffect, 1, 0)];

        Assert.Empty(host.Unapplied(Cure, effects));
        Assert.True(host.ApplyEffects(Cure, effects));
        Assert.Empty(active.Capture());
    }

    [Fact]
    public void AnInstantCureSpellDispelsWithoutHoldingAModifier()
    {
        var records = DiseaseRecords();
        records.Records[CureEffect].Rows = [];
        records.Add(Cure, "SPEL").SpellEffects = [new RecordSpellEffect(CureEffect, 1, 0, false)];
        var active = new ActiveMagicEffects();
        active.Apply(Player, Disease, Sickness, "", 1, 100);

        Assert.Empty(ActiveSpellEffects.Arrive(records, Cure, Player, active));
        Assert.Empty(active.Capture());
    }

    [Fact]
    public void AConsumableThatDeliversNothingIsNotUsed()
    {
        var active = new ActiveMagicEffects();
        ConsumableEffect instant = new(Heal, 5, 0), timed = new(Weaken, 1, 30);

        Assert.False(ActiveSpellEffects.Consume(active, PlayerIdentity.PlayerRefKey, Potion, [instant], _ => false));
        Assert.False(ActiveSpellEffects.Consume(active, PlayerIdentity.PlayerRefKey, Potion, [timed with { Conditional = true }], _ => true));
        Assert.True(ActiveSpellEffects.Consume(active, PlayerIdentity.PlayerRefKey, Potion, [instant], _ => true));
        active.Apply(PlayerIdentity.PlayerRefKey, Potion, Weaken, "", 7, 30);
        Assert.False(ActiveSpellEffects.Consume(active, PlayerIdentity.PlayerRefKey, Potion, [instant, timed], _ => false));
        Assert.Equal(7, Assert.Single(active.Capture()).Magnitude);
        Assert.False(ActiveSpellEffects.Consume(active, "000123:Test.esm", Potion, [timed], _ => true));
        Assert.DoesNotContain(active.Capture(), entry => entry.Target == "000123:Test.esm");
        Assert.True(ActiveSpellEffects.Consume(active, PlayerIdentity.PlayerRefKey, Potion, [], _ => throw new InvalidOperationException()));
        Assert.Empty(active.Capture());
        Assert.False(ActiveSpellEffects.Consume(active, PlayerIdentity.PlayerRefKey, Potion, [], _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void AnUnreadableConditionStaysConditionalAndAMismatchedRecordIsRefused()
    {
        var subject = new ConditionSubject(PlayerIdentity.PlayerRefKey);

        var passing = ActiveSpellEffects.Passing(PotionRecords(), Potion, [[Hunger(2)], []], subject);

        Assert.Equal(new[] { true, false }, passing!.Select(effect => effect.Conditional));
        Assert.Null(ActiveSpellEffects.Passing(PotionRecords(), Potion, [[]], subject));
        Assert.Null(ActiveSpellEffects.Passing(PotionRecords(), Potion, null, subject));
    }
}

[Collection("GardenDiagnosticsStatic")]
public sealed class UnevaluableSpellConditionTests : IDisposable
{
    private readonly List<string> _logged = [];

    public UnevaluableSpellConditionTests() => GardenLog.SetSink((_, message) => _logged.Add(message));

    public void Dispose() => GardenLog.SetSink(null);

    [Fact]
    public void ACastWhoseEffectConditionRunsOnAnUnsupportedSubjectIsNotAppliedAndLogsTheFunction()
    {
        var records = ActiveSpellEffectTests.Records();
        records.Records[ActiveSpellEffectTests.Effect].Rows = [ActiveSpellEffectTests.Row("GetGlobalValue", ActiveSpellEffectTests.SurvivalGlobal, runOn: 1)];

        var arrived = ActiveSpellEffects.Arrive(records, ActiveSpellEffectTests.Spell, PlayerIdentity.PlayerRefKey, new ActiveMagicEffects());

        Assert.Empty(arrived);
        Assert.Contains(_logged, message => message.Contains("GetGlobalValue") && message.Contains(ActiveSpellEffectTests.Effect));
    }

    [Fact]
    public void ACastEffectWithItsOwnConditionRowsIsNotAppliedAndLogsTheSpell()
    {
        var records = ActiveSpellEffectTests.Records();
        records.Records[ActiveSpellEffectTests.Spell].SpellEffects = [new RecordSpellEffect(ActiveSpellEffectTests.Effect, 1, 1440, true)];

        Assert.Empty(ActiveSpellEffects.Arrive(records, ActiveSpellEffectTests.Spell, PlayerIdentity.PlayerRefKey, new ActiveMagicEffects()));
        Assert.Contains(_logged, message => message.Contains(ActiveSpellEffectTests.Spell));
    }

    [Fact]
    public void APotionEffectWithAnUnsupportedConditionFunctionStaysConditionalAndLogsTheFunction()
    {
        var records = ActiveSpellEffectTests.PotionRecords();
        var subject = new ConditionSubject(PlayerIdentity.PlayerRefKey);

        var passing = ActiveSpellEffects.Passing(records, ActiveSpellEffectTests.Potion,
            [[ActiveSpellEffectTests.Row("GetInFaction", ActiveSpellEffectTests.SurvivalGlobal)], []], subject);

        Assert.Equal(new[] { true, false }, passing!.Select(effect => effect.Conditional));
        Assert.Contains(_logged, message => message.Contains("GetInFaction") && message.Contains(ActiveSpellEffectTests.Potion));
    }
}
