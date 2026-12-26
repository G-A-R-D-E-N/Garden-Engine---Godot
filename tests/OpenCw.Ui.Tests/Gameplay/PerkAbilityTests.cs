using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCw.Ui.Tests.Gameplay;

public class PerkAbilityTests
{
    [Fact]
    public void AbilitiesRaiseValuesButAreNotSaved()
    {
        var vitals = new PlayerVitals(100, 100, 50, 50);
        var toughness = new ActiveBuff("Health", 20, double.PositiveInfinity, "ability:test");

        vitals.SetAbilities([toughness]);
        Assert.Equal(120, vitals.MaxHealth);
        Assert.Contains(toughness, vitals.Buffs);
        Assert.Empty(vitals.Capture().Buffs);

        vitals.AddHealth(20);
        vitals.SetAbilities([]);
        Assert.Equal(100, vitals.Health);
    }

    [Fact]
    public void ReappliedAbilitiesGiveBackTheSavedValues()
    {
        ActiveBuff[] abilities = [new("Health", 20, double.PositiveInfinity, "ability:test"), new("ActionPoints", 20, double.PositiveInfinity, "ability:test")];
        var saved = new PlayerVitals(100, 100, 50, 50);
        saved.SetAbilities(abilities);
        saved.AddHealth(20);
        saved.AddActionPoints(20);
        var loaded = new PlayerVitals(100, 100, 50, 50);

        loaded.Restore(saved.Capture());
        loaded.SetAbilities(abilities);

        Assert.Equal(120, loaded.Health);
        Assert.Equal(70, loaded.ActionPoints);
        loaded.SetAbilities([]);
        Assert.Equal(100, loaded.Health);
        Assert.Equal(50, loaded.ActionPoints);
    }

    [Fact]
    public void APartialAbilityListKeepsTheSavedValuesForTheRetry()
    {
        ActiveBuff[] abilities = [new("Health", 20, double.PositiveInfinity, "ability:test"), new("ActionPoints", 20, double.PositiveInfinity, "ability:test")];
        var loaded = new PlayerVitals(100, 100, 50, 50);
        loaded.Restore(loaded.Capture() with { Health = 120, ActionPoints = 70 });

        loaded.SetAbilities([], partial: true);
        loaded.SetAbilities([abilities[0]], partial: true);
        loaded.SetAbilities(abilities);

        Assert.Equal(120, loaded.Health);
        Assert.Equal(70, loaded.ActionPoints);
    }

    [Fact]
    public void HealingAndSavingWhileAbilitiesArePartialKeepTheTrueValues()
    {
        ActiveBuff[] abilities = [new("Health", 20, double.PositiveInfinity, "ability:test"), new("ActionPoints", 20, double.PositiveInfinity, "ability:test")];
        var loaded = new PlayerVitals(100, 100, 50, 50);
        loaded.Restore(loaded.Capture() with { Health = 110, ActionPoints = 60 });
        loaded.SetAbilities([], partial: true);

        loaded.AddHealth(100);
        loaded.AddHealth(-30);
        loaded.AddActionPoints(100);
        loaded.AddActionPoints(-30);
        var saved = PlayerVitalsSave.Read(PlayerVitalsSave.Sections(loaded.Capture(), new PlayerLimbs()))!.Vitals!;
        var reloaded = new PlayerVitals(100, 100, 50, 50);
        reloaded.Restore(saved);
        reloaded.SetAbilities(abilities);
        loaded.SetAbilities(abilities);

        Assert.Equal((90d, 40d), (reloaded.Health, reloaded.ActionPoints));
        Assert.Equal((90d, 40d), (loaded.Health, loaded.ActionPoints));
        reloaded.Restore(saved with { BaseMaxHealth = 5 });
        Assert.Equal(1, reloaded.Health);
    }

    [Fact]
    public void HealingAfterTheHeldValuesAreUsedUpRepaysTheSpending()
    {
        ActiveBuff[] abilities = [new("Health", 20, double.PositiveInfinity, "ability:test"), new("ActionPoints", 20, double.PositiveInfinity, "ability:test")];
        var loaded = new PlayerVitals(100, 100, 50, 50);
        loaded.Restore(loaded.Capture() with { Health = 110, ActionPoints = 60 });
        loaded.AddHealth(-20);
        loaded.AddActionPoints(-20);
        loaded.SetAbilities(abilities, partial: true);

        loaded.AddHealth(30);
        loaded.AddActionPoints(30);
        loaded.SetAbilities([.. abilities, new("CarryWeight", 5, double.PositiveInfinity, "ability:test")]);

        Assert.Equal((120d, 70d), (loaded.Health, loaded.ActionPoints));
    }

    [Fact]
    public void ListedSpellConditionsReadTheListedFacts()
    {
        var reader = HealthEffectReader();
        var spell = Typed(reader, Spell(reader, "000210:Test.esm", 7, Unheld, "GetInFaction"));

        var buffs = PerkAbilities.Read(reader, new Dictionary<string, int>(), new PlayerRecipeFacts(new PlayerItems(), () => 1), [spell], reader, new MemberFacts());

        Assert.Equal([7.0], buffs.Select(buff => buff.Amount));
    }

    private const string Health = "000900:Test.esm";
    private const string Effect = "000901:Test.esm";
    private const string Chained = "000100:Test.esm";
    private const string Next = "000101:Test.esm";
    private const string Ranked = "000102:Test.esm";
    private const string Unheld = "000103:Test.esm";
    private const string Actor = "000300:Test.esm";
    private const string Race = "000301:Test.esm";

    [Fact]
    public void AbilitiesComeFromHeldRanksWhoseConditionsPass()
    {
        var reader = new FakeRecordReader();
        reader.Add(Health, "AVIF", "Health");
        var effect = reader.Add(Effect, "MGEF");
        effect.Scalars["MGEF\\Archetype"] = "0";
        effect.Scalars["MGEF\\Flags"] = "0";
        effect.Scalars["MGEF\\ActorValue"] = Health;
        reader.Add(Chained, "PERK").Scalars["PERK\\NextPerk"] = Next;
        reader.Records[Chained].RankSpells[1] = [Spell(reader, "000201:Test.esm", 1)];
        reader.Add(Next, "PERK").RankSpells[1] = [Spell(reader, "000202:Test.esm", 2, Chained)];
        var ranked = reader.Add(Ranked, "PERK");
        ranked.RankSpells[1] = [Spell(reader, "000203:Test.esm", 4)];
        ranked.RankSpells[2] = [Spell(reader, "000204:Test.esm", 8), Spell(reader, "000205:Test.esm", 16, Unheld)];

        var buffs = PerkAbilities.Read(reader, new Dictionary<string, int> { [Chained] = 2, [Ranked] = 2 },
            new PlayerRecipeFacts(new PlayerItems(), () => 1));

        Assert.Equal([1.0, 2.0, 8.0], buffs.Select(buff => buff.Amount).Order());
    }

    [Fact]
    public void AbilityConditionsSeeTheActorsFactionsAndIdentity()
    {
        var reader = new FakeRecordReader();
        reader.Add(Health, "AVIF", "Health");
        var effect = reader.Add(Effect, "MGEF");
        effect.Scalars["MGEF\\Archetype"] = "0";
        effect.Scalars["MGEF\\Flags"] = "0";
        effect.Scalars["MGEF\\ActorValue"] = Health;
        reader.Add(Ranked, "PERK").RankSpells[1] =
            [Spell(reader, "000206:Test.esm", 32, Unheld, "GetInFaction"), Spell(reader, "000207:Test.esm", 64, Unheld, "GetIsID")];

        var buffs = PerkAbilities.Read(reader, new Dictionary<string, int> { [Ranked] = 1 }, new MemberFacts());

        Assert.Equal([32.0, 64.0], buffs.Select(buff => buff.Amount).Order());
    }

    [Fact]
    public void AnAbilityEffectKeepsItsMagicEffectConditionsForLaterTests()
    {
        var reader = HealthEffectReader();
        reader.Records[Effect].Conditions = 1;
        reader.Records[Effect].Rows = [ActiveSpellEffectTests.Row("GetGlobalValue", ActiveSpellEffectTests.SurvivalGlobal)];
        var ability = Typed(reader, Spell(reader, "000208:Test.esm", 3));

        var found = PerkAbilities.Find(reader, new Dictionary<string, int>(), [ability]);

        Assert.True(found.Conditional);
        Assert.Empty(found.Passing((_, _) => false));
        Assert.Equal([3.0], found.Passing((_, _) => true).Select(buff => buff.Amount));
    }

    [Fact]
    public void ListedSpellsGiveBuffsOnlyWhenTheyAreAbilities()
    {
        var reader = HealthEffectReader();
        var ability = Typed(reader, Spell(reader, "000208:Test.esm", 3));
        var castable = Typed(reader, Spell(reader, "000209:Test.esm", 5), "Spell");

        var buffs = PerkAbilities.Read(reader, new Dictionary<string, int>(), new MemberFacts(), [ability, castable, ability]);

        Assert.Equal([3.0], buffs.Select(buff => buff.Amount));
    }

    [Fact]
    public void ListedSpellsComeFromTheSpellListOwnerAndTheRace()
    {
        var reader = new FakeRecordReader();
        var npc = reader.Add(Actor, "NPC_");
        npc.Scalars["NPC_\\Race"] = Race;
        npc.Links["SPLO"] = ["000208:Test.esm"];
        reader.Add(Race, "RACE").Links["SPLO"] = ["000209:Test.esm"];
        reader.InventoryTemplates[Actor] = (NpcTemplateReason.Own, Actor, null);

        Assert.Equal(["000208:Test.esm", "000209:Test.esm"], PerkAbilities.ListedSpells(reader, Actor));
        Assert.Equal(0, reader.FailureCount);

        reader.Failing.Add(Race + "|SPLO");

        Assert.Equal(["000208:Test.esm"], PerkAbilities.ListedSpells(reader, Actor));
        Assert.True(reader.FailureCount > 0);
    }

    [Fact]
    public void AFailedListedSpellGivesNoBuffAndLeavesPerkBuffsReadable()
    {
        FakeRecordReader World()
        {
            var reader = HealthEffectReader();
            reader.Add(Ranked, "PERK").RankSpells[1] = [Spell(reader, "000203:Test.esm", 4)];
            Typed(reader, Spell(reader, "000208:Test.esm", 3));
            return reader;
        }
        var perks = World();
        var own = World();
        own.Failing.Add("000208:Test.esm|Conditions");

        var buffs = PerkAbilities.Read(perks, new Dictionary<string, int> { [Ranked] = 1 }, new MemberFacts(), ["000208:Test.esm"], own);

        Assert.Equal([4.0], buffs.Select(buff => buff.Amount));
        Assert.Equal(0, perks.FailureCount);
        Assert.True(own.FailureCount > 0);
    }

    private sealed class MemberFacts : IRecipeFacts
    {
        public double? Level => null;

        public bool? HasPerk(FormKey perk) => false;

        public bool? HasKeyword(FormKey keyword) => false;

        public bool? InFaction(FormKey faction) => true;

        public bool? IsId(FormKey form) => true;

        public double? Global(FormKey global) => null;

        public int ItemCount(FormKey item) => 0;
    }

    private static FakeRecordReader HealthEffectReader()
    {
        var reader = new FakeRecordReader();
        reader.Add(Health, "AVIF", "Health");
        var effect = reader.Add(Effect, "MGEF");
        effect.Scalars["MGEF\\Archetype"] = "0";
        effect.Scalars["MGEF\\Flags"] = "0";
        effect.Scalars["MGEF\\ActorValue"] = Health;
        return reader;
    }

    private static string Typed(FakeRecordReader reader, string spell, string type = "Ability")
    {
        reader.Records[spell].Scalars["SPEL\\Type"] = ((IRecordReader)reader).SchemaValue("SPEL", "SPEL\\Type", type)!.Value.ToString();
        return spell;
    }

    private static string Spell(FakeRecordReader reader, string id, double magnitude, string? requiredForm = null, string function = "HasPerk")
    {
        var spell = reader.Add(id, "SPEL");
        spell.SpellEffects = [new RecordSpellEffect(Effect, magnitude, 0)];
        if (requiredForm is not null)
            spell.EffectRows[0] = [new(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1), RadicleConditionFunctions.Id(function)!.Value, 0, 0, 0, 0, 0, 0, null, null),
                null, FakeRecordReader.Key(requiredForm), null, null)];
        return id;
    }
}
