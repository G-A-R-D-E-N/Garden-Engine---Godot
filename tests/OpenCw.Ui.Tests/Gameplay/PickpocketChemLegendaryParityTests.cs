using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCw.Ui.Tests;

public class PickpocketChemLegendaryParityTests
{
    private sealed class StubActorRecords(ActorSetup setup) : IActorRecords
    {
        public ActorSetup? Read(string refKey, string baseKey) => setup;
    }

    private sealed class StubItemRecords(Dictionary<string, ItemRecord> map) : IItemRecords
    {
        public ItemRecord? Find(string id) => map.GetValueOrDefault(id);
    }

    private sealed class StubPerkSource(
        IReadOnlyList<HeldPerk> held,
        Dictionary<FormKey, PerkEntryPointsRecord> records,
        IRecipeFacts? playerFacts = null,
        IRecipeFacts? targetFacts = null) : IBarterPerkSource
    {
        public IReadOnlyList<HeldPerk> Held(BarterActor actor) => actor == BarterActor.Player ? held : [];
        public PerkEntryPointsRecord? EntryPoints(FormKey perk) => records.GetValueOrDefault(perk);
        public IRecipeFacts? Facts(BarterActor actor) => actor == BarterActor.Player ? playerFacts : targetFacts;
    }

    private sealed class SimpleConditionFacts(IReadOnlySet<string>? keywords = null, bool sleeping = false) : IConditionFacts
    {
        public bool? HasKeyword(FormKey keyword) => keywords?.Contains(RecordKey.Format(keyword)) == true;
        public int? SleepState => sleeping ? 3 : 0;
    }

    private static PickpocketTarget OpenTarget(bool invulnerable = false) =>
        new((int)NpcLifeState.Alive, NpcStates.NormalKnock, RaceAllows: true, AliasForbids: false, AngryWithPlayer: false, AlreadyCaught: false, IsMount: false, IsInvulnerable: invulnerable);

    [Fact]
    public void ReversePickpocketAppliesPlantChanceMultiplierAndMovesItem()
    {
        var items = new StubItemRecords(new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["000010:Test.esm"] = new("000010:Test.esm", "MISC", "Bottle", 10, 1),
        });
        var player = new PlayerItems();
        player.Add("000010:Test.esm", 3);
        var ledger = new ContainerLedger();
        var settings = new PickpocketSettings(ActorSkillBase: 50, ActorSkillMult: 0, TargetSkillBase: 0, TargetSkillMult: 0, AmountBase: 0, AmountMult: 0, WeightBase: 0, WeightMult: 0, MinChance: 5, MaxChance: 95, PlantChanceMult: 0.5f);
        var pick = new PickpocketContext(settings, 1, 1, items, OpenTarget(), PlayerSneaking: true, Roll: () => 20);
        var inv = ActorInventory.OpenPickpocket("ref1", "npc1", new StubActorRecords(new("Target", true, [])), ledger, new TradeParty(player, "caps", _ => 1), pick, out _)!;

        Assert.Equal(25, inv.Chance(ContainerSide.Player, "000010:Test.esm", 1));
        var res = inv.Transfer(ContainerSide.Player, "000010:Test.esm", 2);

        Assert.Equal(TransferStatus.Done, res.Status);
        Assert.Equal(1, player.CountOf("000010:Test.esm"));
        Assert.Equal(2, ledger.Find("ref1")!.CountOf("000010:Test.esm"));
    }

    [Fact]
    public void PlantingExplosiveForcesQtyOneArmsLiveExplosiveAndLimitsToOnePerSession()
    {
        var grenadeId = "0000E5:Test.esm";
        var items = new StubItemRecords(new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [grenadeId] = new(grenadeId, "WEAP", "Frag Grenade", 50, 0.5),
        });
        var player = new PlayerItems();
        player.Add(grenadeId, 3);
        var ledger = new ContainerLedger();
        var plantedIds = new List<string>();
        var pick = new PickpocketContext(
            new PickpocketSettings(), 10, 1, items, OpenTarget(), PlayerSneaking: true,
            Roll: () => 0,
            CanPlantExplosive: id => string.Equals(id, grenadeId, StringComparison.OrdinalIgnoreCase),
            PlantExplosive: id => { plantedIds.Add(id); return true; },
            ActiveExplosiveLabel: _ => "Live Frag Grenade");
        var inv = ActorInventory.OpenPickpocket("ref2", "npc2", new StubActorRecords(new("Raider", true, [])), ledger, new TradeParty(player, "caps", _ => 1), pick, out _)!;

        var first = inv.Transfer(ContainerSide.Player, grenadeId, 3);

        Assert.Equal(TransferStatus.Done, first.Status);
        Assert.True(inv.PlantedExplosive);
        Assert.Equal([grenadeId], plantedIds);
        Assert.Equal(2, player.CountOf(grenadeId));
        Assert.Equal(1, ledger.Find("ref2")!.CountOf(grenadeId));
        Assert.Equal("Live Frag Grenade", inv.CustomNameOf(ContainerSide.Container, grenadeId));

        var second = inv.Transfer(ContainerSide.Player, grenadeId, 2);
        Assert.Equal(TransferStatus.Done, second.Status);
        Assert.Single(plantedIds);
        Assert.Equal(0, player.CountOf(grenadeId));
    }

    [Fact]
    public void PlantingExplosiveSkippedOnInvulnerableTarget()
    {
        var grenadeId = "0000E5:Test.esm";
        var items = new StubItemRecords(new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [grenadeId] = new(grenadeId, "WEAP", "Frag Grenade", 50, 0.5),
        });
        var player = new PlayerItems();
        player.Add(grenadeId, 2);
        var ledger = new ContainerLedger();
        var planted = false;
        var pick = new PickpocketContext(
            new PickpocketSettings(), 10, 1, items, OpenTarget(invulnerable: true), PlayerSneaking: true,
            Roll: () => 0,
            CanPlantExplosive: _ => true,
            PlantExplosive: _ => { planted = true; return true; });
        var inv = ActorInventory.OpenPickpocket("ref3", "npc3", new StubActorRecords(new("Essential", true, [])), ledger, new TradeParty(player, "caps", _ => 1), pick, out _)!;

        var res = inv.Transfer(ContainerSide.Player, grenadeId, 2);

        Assert.Equal(TransferStatus.Done, res.Status);
        Assert.False(planted);
        Assert.False(inv.PlantedExplosive);
        Assert.Equal(0, player.CountOf(grenadeId));
    }

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(0, false, false)]
    [InlineData(10, true, false)]
    public void EquippedItemsAreGatedByDetectionAndPerk(int detectionLevel, bool hasPerk, bool expectedAllowed)
    {
        var gun = "000020:Test.esm";
        var loose = "000021:Test.esm";
        var items = new StubItemRecords(new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [gun] = new(gun, "WEAP", "10mm Pistol", 50, 3),
            [loose] = new(loose, "MISC", "Desk Fan", 10, 2),
        });
        var player = new PlayerItems();
        var ledger = new ContainerLedger();
        var setup = new ActorSetup("Guard", true, [new(gun, 1), new(loose, 1)]);
        var equipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { gun };
        var pick = new PickpocketContext(
            new PickpocketSettings(), 10, 1, items, OpenTarget(), PlayerSneaking: true,
            Roll: () => 0,
            DetectionLevel: detectionLevel,
            EquippedItems: equipped,
            CanPickpocketEquipped: _ => hasPerk);
        var inv = ActorInventory.OpenPickpocket("ref4", "npc4", new StubActorRecords(setup), ledger, new TradeParty(player, "caps", _ => 1), pick, out _)!;

        Assert.Equal(expectedAllowed, inv.ContainerStacks.Any(s => s.Id == gun));
        Assert.Equal(expectedAllowed, inv.Chance(ContainerSide.Container, gun, 1) > 0);
        var res = inv.Transfer(ContainerSide.Container, gun, 1);
        Assert.Equal(expectedAllowed ? TransferStatus.Done : TransferStatus.Refused, res.Status);
    }

    [Fact]
    public void AliasForbiddenItemIsHiddenAndRefusedInPickpocket()
    {
        var key = "000030:Test.esm";
        var items = new StubItemRecords(new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [key] = new(key, "KEYM", "Quest Key", 0, 0),
        });
        var player = new PlayerItems();
        var ledger = new ContainerLedger();
        var pick = new PickpocketContext(
            new PickpocketSettings(), 10, 1, items, OpenTarget(), PlayerSneaking: true,
            Roll: () => 0,
            ItemForbiddenByAlias: id => string.Equals(id, key, StringComparison.OrdinalIgnoreCase));
        var inv = ActorInventory.OpenPickpocket("ref5", "npc5", new StubActorRecords(new("QuestNpc", true, [new(key, 1)])), ledger, new TradeParty(player, "caps", _ => 1), pick, out _)!;

        Assert.Empty(inv.ContainerStacks);
        Assert.Equal(0, inv.Chance(ContainerSide.Container, key, 1));
        Assert.Equal(TransferStatus.Refused, inv.Transfer(ContainerSide.Container, key, 1).Status);
    }

    [Fact]
    public void PickpocketPerksStacksMultiplePerksAcrossOpsAndEvaluatesItemAndTargetTabs()
    {
        var perkA = new FormKey("Test.esm", 0x100);
        var perkB = new FormKey("Test.esm", 0x101);
        var perkEq = new FormKey("Test.esm", 0x102);
        var perkExp = new FormKey("Test.esm", 0x103);
        var weapKw = new FormKey("Test.esm", 0x200);
        var itemTabCond = new RecipeCondition(
            new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), Radicle.Interop.ConditionFunctions.Id("HasKeyword")!.Value, 0, 0, 0, 0, 0, 0, null, null),
            null, weapKw, null, null);
        var records = new Dictionary<FormKey, PerkEntryPointsRecord>
        {
            [perkA] = new(perkA, [new PerkEntryPointEffect(0, 10, PickpocketPerks.ModPickpocketChance, PerkEntryPointEvaluator.AddValue, (byte)1, 25f, [])]),
            [perkB] = new(perkB, [new PerkEntryPointEffect(0, 20, PickpocketPerks.ModPickpocketChance, PerkEntryPointEvaluator.MultiplyValue, (byte)1, 1.5f, [new PerkEntryPointTab(2, [itemTabCond])])]),
            [perkEq] = new(perkEq, [new PerkEntryPointEffect(0, 0, PickpocketPerks.CanPickpocketEquippedItem, PerkEntryPointEvaluator.SetValue, (byte)1, 1f, [new PerkEntryPointTab(2, [itemTabCond])])]),
            [perkExp] = new(perkExp, [new PerkEntryPointEffect(0, 0, PickpocketPerks.CanPlantExplosiveEntryPoint, PerkEntryPointEvaluator.SetValue, (byte)1, 1f, [])]),
        };
        var source = new StubPerkSource([new(perkA, 1), new(perkB, 1), new(perkEq, 1), new(perkExp, 1)], records);
        var matchingItem = new SimpleConditionFacts(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { RecordKey.Format(weapKw) });
        var nonMatchingItem = new SimpleConditionFacts(new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        var modForItem = PickpocketPerks.ModifierForItem(source, null, id => id == "gun" ? matchingItem : nonMatchingItem)!;
        // (40 + 25) * 1.5 = 97.5 for matching weapon, 40 + 25 = 65 for non-matching item
        Assert.Equal(97.5f, modForItem("gun", 40f), 2);
        Assert.Equal(65f, modForItem("junk", 40f), 2);
        Assert.True(PickpocketPerks.CanPickpocketEquipped(source, null, matchingItem));
        Assert.False(PickpocketPerks.CanPickpocketEquipped(source, null, nonMatchingItem));
        Assert.True(PickpocketPerks.CanPlantExplosive(source));
    }

    [Fact]
    public void NpcInteractionTargetPropagatesAliasHostilityAndInvulnerableFlags()
    {
        var snap = new NpcSnapshot(
            Alive: true, Enabled: true, InCombat: false, Sleeping: false, HasItems: () => true,
            RaceFlags: 1u << NpcInteraction.RaceAllowPickpocketBit,
            AliasForbidsPickpocket: true, AngryWithPlayer: true, Invulnerable: true);

        var target = NpcInteraction.Target(snap);

        Assert.True(target.AliasForbids);
        Assert.True(target.AngryWithPlayer);
        Assert.True(target.IsInvulnerable);
        Assert.False(PickpocketRules.AllowsPickpocket(target));
    }

    [Fact]
    public void ChemAddictionUsesDefaultThresholdAppliesModAddictionChanceItemTabAndCuresMonitors()
    {
        Assert.Equal(PerkSubject.Weapon, PerkEntryPointSubjects.Of(PerkEntryPointEvaluator.ModAddictionChance, 1));

        var vitals = new PlayerVitals(100, 100, 100, 100);
        var chem = new ChemDefinition("chem_jet", "group_jet", 0.5, [new ChemWithdrawal("group_jet", "Agility", -1)], MonitorThreshold: null);
        var magic = new DictionaryMagicEffects(new Dictionary<string, MagicEffectInfo>
        {
            ["eff_ap"] = new(MagicEffectKind.ValueModifier, VitalsEffects.RecoverFlag, TrackedActorValue.ActionPoints),
            ["eff_cure"] = new(MagicEffectKind.CureAddiction, 0, TrackedActorValue.None),
        });

        // First dose: usage monitor magnitude 20 <= default threshold 25 -> no addiction even on roll 0.0
        VitalsEffects.Apply(vitals, [new(ChemAddictionTracker.UsageMonitorEffect, 20, 600), new("eff_ap", 10, 60)], magic, chem, roll: 0.0, source: "chem_jet");
        Assert.False(vitals.Addiction.IsAddicted("group_jet"));
        Assert.Single(vitals.Addiction.Monitors);

        // Second dose: usage monitor magnitude reaches 40 -> (40 - 25) * 0.01 = 0.15; Party Boy / Chem Resistant scaling to 0 blocks it
        VitalsEffects.Apply(vitals, [new(ChemAddictionTracker.UsageMonitorEffect, 20, 600), new("eff_ap", 10, 60)], magic, chem, roll: 0.05, source: "chem_jet", odds: _ => 0.0);
        Assert.False(vitals.Addiction.IsAddicted("group_jet"));

        // Third dose without immunity: total 60 -> (60 - 25) * 0.01 = 0.35 -> roll 0.10 succeeds
        VitalsEffects.Apply(vitals, [new(ChemAddictionTracker.UsageMonitorEffect, 20, 600), new("eff_ap", 10, 60)], magic, chem, roll: 0.10, source: "chem_jet");
        Assert.True(vitals.Addiction.IsAddicted("group_jet"));

        // CureAddiction clears both addictions and monitors
        vitals.Addiction.Monitor("other_chem", 15, 300);
        VitalsEffects.Apply(vitals, [new("eff_cure", 1, 0)], magic);
        Assert.False(vitals.Addiction.IsAddicted("group_jet"));
        Assert.Empty(vitals.Addiction.Monitors);
    }

    [Fact]
    public void LegendaryActorMutatesOnceAtHalfHealthAndRestoresFullHp()
    {
        var state = new ActorState(20, null) { IsLegendary = true };
        state.SetHealth(200f);
        var mutations = 0;
        state.Mutated += _ => mutations++;

        // Above 50% HP: no mutation
        state.Damage(90f, "player");
        Assert.False(state.HasMutated);
        Assert.Equal(110f, state.Health);
        Assert.Equal(0, mutations);

        // Drops to <= 50% HP: mutates once and heals to full HP
        state.Damage(20f, "player");
        Assert.True(state.HasMutated);
        Assert.Equal(200f, state.Health);
        Assert.Equal(1.5, state.LegendaryDamageMultiplier);
        Assert.Equal(1, mutations);

        // Drops below 50% HP a second time: does not mutate again
        state.Damage(120f, "player");
        Assert.Equal(80f, state.Health);
        Assert.Equal(1, mutations);
    }

    [Fact]
    public void LegendaryLootModsSelectsMatchingFormTypeAndAttachesToItemState()
    {
        var reader = new FakeRecordReader();
        reader.Add("000100:Test.esm", "WEAP", "LaserGun", "Laser Gun");
        var weapMod = reader.Add("000200:Test.esm", "OMOD", "mod_Legendary_Weapon_Furious");
        weapMod.Scalars[LegendaryLootMods.FormTypePath] = ItemRecordTypes.FormType("WEAP");
        weapMod.Flags = DefaultItemMods.LegendaryModFlag;
        var armoMod = reader.Add("000201:Test.esm", "OMOD", "mod_Legendary_Armor_Powered");
        armoMod.Scalars[LegendaryLootMods.FormTypePath] = ItemRecordTypes.FormType("ARMO");
        armoMod.Flags = DefaultItemMods.LegendaryModFlag;

        var state = new DefaultItemMods().ForLegendary(reader, "000100:Test.esm", ["000201:Test.esm", "000200:Test.esm"], _ => 0);

        Assert.Contains("000200:Test.esm", state.Mods);
        Assert.DoesNotContain("000201:Test.esm", state.Mods);
    }

    [Fact]
    public void RecordChemRecordsDoesNotCacheTransientThresholdFailure()
    {
        var reader = new FakeRecordReader();
        var chem = reader.Add("000300:Test.esm", "ALCH", "TestJet");
        chem.Scalars[RecordChemRecords.AddictionChancePath] = "0.5";
        var gmst = reader.Add("000301:Test.esm", "GMST", RecordChemRecords.AddictionChanceGmst);
        gmst.Scalars[GmstSettings.FloatPath] = "40";
        reader.Failing.Add("000301:Test.esm|" + GmstSettings.FloatPath);
        var records = new RecordChemRecords(reader, new DictionaryMagicEffects([]));

        var first = records.Of("000300:Test.esm");
        Assert.Equal(RecordChemRecords.DefaultMonitorThreshold, first!.Value.MonitorThreshold);

        reader.Failing.Clear();
        var second = records.Of("000300:Test.esm");
        Assert.Equal(40.0, second!.Value.MonitorThreshold);
    }

    [Fact]
    public void PlantingExplosiveReportsMovedCountOneAndRejectsNonPositiveCounts()
    {
        var grenadeId = "0000E5:Test.esm";
        var items = new StubItemRecords(new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [grenadeId] = new(grenadeId, "WEAP", "Frag Grenade", 50, 0.5),
        });
        var player = new PlayerItems();
        player.Add(grenadeId, 3);
        var ledger = new ContainerLedger();
        var pick = new PickpocketContext(
            new PickpocketSettings(), 10, 1, items, OpenTarget(), PlayerSneaking: true,
            Roll: () => 0,
            CanPlantExplosive: id => string.Equals(id, grenadeId, StringComparison.OrdinalIgnoreCase),
            PlantExplosive: _ => true,
            ActiveExplosiveLabel: _ => "Live Frag Grenade");
        var inv = ActorInventory.OpenPickpocket("ref_plant", "npc_plant", new StubActorRecords(new("Raider", true, [])), ledger, new TradeParty(player, "caps", _ => 1), pick, out _)!;
        var moved = new List<(ContainerSide Side, string Id, int Count)>();
        var rules = new RecordContainerRules(inv, items, moved: (side, id, count) => moved.Add((side, id, count)));

        Assert.Equal(TransferStatus.Refused, rules.Transfer(ContainerSide.Player, grenadeId, 0).Status);
        Assert.Equal(TransferStatus.Refused, rules.Transfer(ContainerSide.Player, grenadeId, -1).Status);
        Assert.Empty(moved);
        Assert.False(inv.PlantedExplosive);

        var planted = rules.Transfer(ContainerSide.Player, grenadeId, 3);
        Assert.Equal(TransferStatus.Done, planted.Status);
        Assert.Equal([(ContainerSide.Player, grenadeId, 1)], moved);

        var normal = rules.Transfer(ContainerSide.Player, grenadeId, 2);
        Assert.Equal(TransferStatus.Done, normal.Status);
        Assert.Equal((ContainerSide.Player, grenadeId, 2), moved[^1]);
    }

    [Fact]
    public void ContainerEntriesFiltersEquippedAndAliasForbiddenItemsInPickpocketMode()
    {
        var gun = "000020:Test.esm";
        var key = "000030:Test.esm";
        var loose = "000021:Test.esm";
        var items = new StubItemRecords(new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [gun] = new(gun, "WEAP", "10mm Pistol", 50, 3),
            [key] = new(key, "KEYM", "Quest Key", 0, 0),
            [loose] = new(loose, "MISC", "Desk Fan", 10, 2),
        });
        var setup = new ActorSetup("Guard", true, [new(gun, 1), new(key, 1), new(loose, 1)]);
        var pick = new PickpocketContext(
            new PickpocketSettings(), 10, 1, items, OpenTarget(), PlayerSneaking: true,
            Roll: () => 0,
            DetectionLevel: 10,
            EquippedItems: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { gun },
            CanPickpocketEquipped: _ => true,
            ItemForbiddenByAlias: id => string.Equals(id, key, StringComparison.OrdinalIgnoreCase));
        var inv = ActorInventory.OpenPickpocket("ref_entries", "npc_entries", new StubActorRecords(setup), new ContainerLedger(), new TradeParty(new PlayerItems(), "caps", _ => 1), pick, out _)!;

        Assert.Equal([loose], inv.ContainerEntries.Select(e => e.Id).ToArray());
        Assert.Equal([loose], inv.ContainerStacks.Select(s => s.Id).ToArray());
    }

    [Fact]
    public void PickpocketPerksWithholdsPermissionsWhenPlayerOwnerConditionIsUnknown()
    {
        var perkEq = new FormKey("Test.esm", 0x301);
        var perkExp = new FormKey("Test.esm", 0x302);
        var perkChance = new FormKey("Test.esm", 0x303);
        var kw = new FormKey("Test.esm", 0x400);
        var unknownOwnerCond = new RecipeCondition(
            new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), Radicle.Interop.ConditionFunctions.Id("WornHasKeyword")!.Value, 0, 0, 0, 0, 0, 0, null, null),
            null, kw, null, null);
        var records = new Dictionary<FormKey, PerkEntryPointsRecord>
        {
            [perkEq] = new(perkEq, [new PerkEntryPointEffect(0, 0, PickpocketPerks.CanPickpocketEquippedItem, PerkEntryPointEvaluator.SetValue, (byte)1, 1f, [new PerkEntryPointTab(0, [unknownOwnerCond])])]),
            [perkExp] = new(perkExp, [new PerkEntryPointEffect(0, 0, PickpocketPerks.CanPlantExplosiveEntryPoint, PerkEntryPointEvaluator.SetValue, (byte)1, 1f, [new PerkEntryPointTab(0, [unknownOwnerCond])])]),
            [perkChance] = new(perkChance, [new PerkEntryPointEffect(0, 0, PickpocketPerks.ModPickpocketChance, PerkEntryPointEvaluator.AddValue, (byte)1, 15f, [new PerkEntryPointTab(0, [unknownOwnerCond])])]),
        };
        var missingFacts = new StubPerkSource([new(perkEq, 1), new(perkExp, 1), new(perkChance, 1)], records, playerFacts: null);
        Assert.False(PickpocketPerks.CanPickpocketEquipped(missingFacts));
        Assert.False(PickpocketPerks.CanPlantExplosive(missingFacts));
        Assert.Equal(55f, PickpocketPerks.Modifier(missingFacts)!(40f));

        var unevaluableFacts = new PlayerRecipeFacts(new PlayerItems(), () => 1, null);
        var unknownSource = new StubPerkSource([new(perkEq, 1), new(perkExp, 1), new(perkChance, 1)], records, playerFacts: unevaluableFacts);
        Assert.False(PickpocketPerks.CanPickpocketEquipped(unknownSource));
        Assert.False(PickpocketPerks.CanPlantExplosive(unknownSource));
        Assert.Equal(55f, PickpocketPerks.Modifier(unknownSource)!(40f));
    }

    [Fact]
    public void NpcActorStatePersistsAndRestoresHasMutatedWithoutEmittingMutated()
    {
        var mutated = new OpenCommonwealth.Services.NpcActorState("r_mut", "b_mut", 1, 2, 3, 0, 0, 0, 1, true, true, 120f, OpenCommonwealth.Services.NpcLife.Alive)
        {
            HasMutated = true,
        };
        var json = OpenCommonwealth.Services.NpcActorStateFile.Serialize([mutated]);
        var loaded = Assert.Single(OpenCommonwealth.Services.NpcActorStateFile.Deserialize(json));
        Assert.True(loaded.HasMutated);

        var oldJson = """{"version":3,"actors":[{"ref":"r_old","base":"b_old","position":[0,0,0],"rotation":[0,0,0,1],"enabled":true,"alive":true,"life":"Alive","space":"world"}]}""";
        var oldLoaded = Assert.Single(OpenCommonwealth.Services.NpcActorStateFile.Deserialize(oldJson));
        Assert.False(oldLoaded.HasMutated);

        var actor = new ActorState(20, null) { IsLegendary = true };
        actor.SetHealth(200f);
        var events = 0;
        actor.Mutated += _ => events++;
        actor.RestoreSaveFields(false, 0, 0f, false, false, hasMutated: true);
        Assert.True(actor.HasMutated);
        Assert.Equal(0, events);

        actor.RestoreSaveFields(false, 0, 0f, false, false, hasMutated: false);
        Assert.False(actor.HasMutated);
        Assert.Equal(0, events);
    }

    [Fact]
    public void LegendaryNpcLootUsesWinnerOmodsAndSkipsDefaultModdedNonMatchingItem()
    {
        var reader = new FakeRecordReader();
        var dfob = reader.Add("000500:Test.esm", "DFOB", LegendaryTemplates.KeywordDefaultObject);
        var legKw = "000501:Test.esm";
        reader.Add(legKw, "KYWD", "Legendary");
        dfob.Scalars["DFOB\\Object"] = legKw;
        var npc = reader.Add("000502:Test.esm", "NPC_", "LegRaider", "Legendary Raider");
        npc.Links["KWDA"] = [legKw];
        reader.InventoryTemplates["000502:Test.esm"] = (Radicle.Interop.Native.NpcTemplateReason.Own, "000502:Test.esm", null);
        var weap = reader.Add("000510:Test.esm", "WEAP", "PipeGun", "Pipe Gun");
        var defaultMod = reader.Add("000511:Test.esm", "OMOD", "mod_Default");
        weap.Lists["WEAP\\ObjectTemplateDefault"] = ["1"];
        weap.Lists["WEAP\\ObjectTemplateIncludeCount"] = ["1"];
        weap.Lists["WEAP\\ObjectTemplateIncludeMod"] = ["1"];
        weap.RawForms[1u] = "000511:Test.esm";
        reader.Add("000520:Test.esm", "ARMO", "LeatherArm", "Leather Arm");
        var armoLegMod = reader.Add("000521:Test.esm", "OMOD", "mod_Legendary_Armor");
        armoLegMod.Scalars[LegendaryLootMods.FormTypePath] = ItemRecordTypes.FormType("ARMO");
        armoLegMod.Flags = DefaultItemMods.LegendaryModFlag;
        npc.Lists["NPC_\\ItemObject"] = ["000510:Test.esm", "000520:Test.esm"];
        npc.Lists["NPC_\\ItemCount"] = ["1", "1"];
        var outfit = reader.Add("000530:Test.esm", "OTFT", "LegOutfit");
        npc.Links[NpcLootPlan.DefaultOutfitLink] = ["000530:Test.esm"];
        outfit.Links[NpcLootPlan.OutfitItemsLink] = ["000510:Test.esm", "000520:Test.esm"];
        var saved = RadicleNpcInventoryRecords.LegendaryModTable;
        RadicleNpcInventoryRecords.LegendaryModTable = null;
        try
        {
            var setup = new RadicleNpcInventoryRecords(reader, 10, dead: true).Read("000599:Test.esm", "000502:Test.esm");
            Assert.NotNull(setup);
            Assert.True(setup.Complete);
            var entry = Assert.Single(setup.DeathEntries!);
            Assert.Equal("000520:Test.esm", entry.Id);
            Assert.Contains("000521:Test.esm", entry.State.Mods);
            Assert.DoesNotContain(defaultMod.EditorId!, entry.State.Mods);

            reader.Failing.Add(LegendaryTemplates.KeywordDefaultObject);
            var failed = new RadicleNpcInventoryRecords(reader, 10, dead: true).Read("000599:Test.esm", "000502:Test.esm");
            Assert.NotNull(failed);
            Assert.False(failed.Complete);
        }
        finally
        {
            RadicleNpcInventoryRecords.LegendaryModTable = saved;
        }
    }

    [Fact]
    public void OpenPickpocketSeedsOutfitOnceAndSkipsOnCorpseAfterSaveRoundTrip()
    {
        var armor = "000601:Test.esm";
        var coin = "000602:Test.esm";
        var items = new StubItemRecords(new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [armor] = new(armor, "ARMO", "Vault Suit", 20, 1),
            [coin] = new(coin, "MISC", "Bottle", 1, 1),
        });
        var setup = new ActorSetup("Settler", true, [new(coin, 1)]) { OutfitStacks = [new(armor, 1)] };
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        var pick = new PickpocketContext(
            new PickpocketSettings(), 10, 1, items, OpenTarget(), PlayerSneaking: true,
            Roll: () => 0,
            DetectionLevel: 0,
            EquippedItems: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { armor },
            CanPickpocketEquipped: _ => true);

        var inv = ActorInventory.OpenPickpocket("ref_outfit", "npc_outfit", new StubActorRecords(setup), ledger, new TradeParty(player, "caps", _ => 1), pick, out _)!;
        Assert.Contains(inv.ContainerStacks, s => s.Id == armor);
        Assert.True(ledger.HasOutfitSeeded("ref_outfit"));
        Assert.Equal(TransferStatus.Done, inv.Transfer(ContainerSide.Container, armor, 1).Status);

        var sections = ContainerStateSave.Sections(ledger, player);
        var restoredLedger = new ContainerLedger();
        var restoredPlayer = new PlayerItems();
        ContainerStateSave.Apply(sections, restoredLedger, restoredPlayer);
        Assert.True(restoredLedger.HasOutfitSeeded("ref_outfit"));

        var reader = new FakeRecordReader();
        var deadNpc = reader.Add("000610:Test.esm", "NPC_", "Settler", "Settler");
        deadNpc.Links[NpcLootPlan.DefaultOutfitLink] = ["000611:Test.esm"];
        deadNpc.Lists["NPC_\\ItemObject"] = [];
        deadNpc.Lists["NPC_\\ItemCount"] = [];
        reader.InventoryTemplates["000610:Test.esm"] = (Radicle.Interop.Native.NpcTemplateReason.Own, "000610:Test.esm", null);
        reader.Add("000611:Test.esm", "OTFT", "Outfit").Links[NpcLootPlan.OutfitItemsLink] = [armor];
        reader.Add(armor, "ARMO", "Suit", "Suit");
        var deadRecords = new RadicleNpcInventoryRecords(reader, 1, dead: true) { SkipWornOnDeath = restoredLedger.HasOutfitSeeded };
        var deadSetup = deadRecords.Read("ref_outfit", "000610:Test.esm")!;
        Assert.True(deadSetup.Complete);
        Assert.DoesNotContain(deadSetup.DeathStacks!, s => s.Id == armor);
    }

    private sealed class DictionaryMagicEffects(Dictionary<string, MagicEffectInfo> map) : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) => map.GetValueOrDefault(effectKey);
    }
}
