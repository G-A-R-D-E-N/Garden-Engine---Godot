using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class SettlementParityTests
{
    private static FakeRecordReader ReaderWithAvs()
    {
        var reader = new FakeRecordReader();
        reader.Add("av-food:a.esm", "AVIF", "Food");
        reader.Add("av-water:a.esm", "AVIF", "Water");
        reader.Add("av-safety:a.esm", "AVIF", "Safety");
        reader.Add("av-power:a.esm", "AVIF", "Power");
        reader.Add("av-happy:a.esm", "AVIF", "WorkshopRatingHappiness");
        reader.Add("av-pop:a.esm", "AVIF", "WorkshopRatingPopulation");
        reader.Add("av-bed:a.esm", "AVIF", "Bed");
        reader.Add("av-scav:a.esm", "AVIF", SettlementResourceFacts.ScavengeAvEditorId);
        reader.Add("av-vendor:a.esm", "AVIF", SettlementResourceFacts.VendorAvEditorId);
        reader.Add("kw-work:a.esm", "KYWD", "WorkshopWorkObject");
        reader.Add("kw-guard:a.esm", "KYWD", WorkshopDefenseSettings.GuardPostKeywordEditorId);
        reader.Add("kw-turret:a.esm", "KYWD", "ActorTypeTurret");
        return reader;
    }

    private static void SetProps(FakeRecordReader reader, string id, string sig, string[] avs, string[] values)
    {
        reader.Records[id].Lists[sig + "\\PropertyActorValue"] = avs;
        reader.Records[id].Lists[sig + "\\PropertyValue"] = values;
    }

    [Fact]
    public void DailyHappinessTargetAndStepMoveTwentyPercentPerDay()
    {
        var calc = new SettlementResourceCalculator(ReaderWithAvs());

        Assert.Equal(0, calc.TargetHappiness(0, 10, 10, 10, 10, 20, 40));
        // Full food (20) + water (20) + bed (10) + shelter (10) + defense (20) = 80
        Assert.Equal(80, calc.TargetHappiness(4, 4, 4, 4, 4, 4, 0), 6);
        // Uncovered beds drop shelter share (+10 instead of +20 -> 70)
        Assert.Equal(70, calc.TargetHappiness(4, 4, 4, 4, 0, 4, 0), 6);
        // Bonus happiness from vendors lifts 80 -> 100 (80 / 4 = +20)
        Assert.Equal(100, calc.TargetHappiness(4, 4, 4, 4, 4, 4, 80), 6);
        // Moves 20% per day toward target: 50 -> 56 on day 1 toward 80
        Assert.Equal(56, calc.StepDailyHappiness(50, 80), 6);
        Assert.Equal(60.8, calc.StepDailyHappiness(56, 80), 6);
    }

    [Fact]
    public void LiveStatsPopulatePipBoyWorkshopsAndSharedSupplyClearsAlerts()
    {
        var reader = ReaderWithAvs();
        reader.Add("crop:a.esm", "STAT", "Mutfruit");
        reader.Records["crop:a.esm"].Links["KWDA"] = ["kw-work:a.esm"];
        SetProps(reader, "crop:a.esm", "STAT", ["av-food:a.esm"], ["1"]);

        var calc = new SettlementResourceCalculator(reader);
        var deficit = calc.Compute(new SettlementComputeRequest([("c1", "crop:a.esm")], ["c1"], 3, 50, false, 0.0));
        Assert.Contains(SettlementStat.Food, deficit.Alerts);
        Assert.Contains(SettlementStat.Water, deficit.Alerts);

        var supplied = calc.Compute(new SettlementComputeRequest([("c1", "crop:a.esm")], ["c1"], 3, 50, false, 0.0, SharedFood: 2, SharedWater: 3));
        Assert.DoesNotContain(SettlementStat.Food, supplied.Alerts);
        Assert.DoesNotContain(SettlementStat.Water, supplied.Alerts);

        var stats = new SettlementLiveStats();
        stats.Update("ws-1", "Sanctuary", people: 4, food: 4, water: 4, power: 10, defense: 12, beds: 4, happiness: 72, happinessTarget: 80, raiders: true);
        var settlements = new PlayerSettlements();
        settlements.Note("ws-1", "Sanctuary");

        var log = PlayerDataLogs.Workshops(settlements, stats.InfoOf)!;
        var shop = Assert.Single(log.Items);
        Assert.True(shop.Raiders);
        Assert.Equal("Sanctuary [RAIDERS]", WorkshopLog.RowText(shop));
        Assert.NotNull(shop.Metrics);
        Assert.Equal(72, shop.Metrics!.First(m => m.Name == "Happiness").Value);
        Assert.Equal(1, shop.Metrics!.First(m => m.Name == "Happiness").Rating);
    }

    [Fact]
    public void SettlerJobsClassifyFromActorValuesAndAllowMultiObjectUpToSixRating()
    {
        var reader = ReaderWithAvs();
        reader.Add("crop:a.esm", "STAT", "Mutfruit");
        SetProps(reader, "crop:a.esm", "STAT", ["av-food:a.esm"], ["1"]);
        reader.Add("guard:a.esm", "FURN", "GuardPost");
        SetProps(reader, "guard:a.esm", "FURN", ["av-safety:a.esm"], ["2"]);
        reader.Add("scav:a.esm", "FURN", "ScavStation");
        SetProps(reader, "scav:a.esm", "FURN", ["av-scav:a.esm"], ["1"]);
        reader.Add("shop:a.esm", "FURN", "BarStand");
        SetProps(reader, "shop:a.esm", "FURN", ["av-vendor:a.esm"], ["1"]);

        Assert.Equal((SettlerJob.Food, 1.0), SettlementResourceFacts.JobOf(reader, "crop:a.esm"));
        Assert.Equal((SettlerJob.Defense, 2.0), SettlementResourceFacts.JobOf(reader, "guard:a.esm"));
        Assert.Equal((SettlerJob.Scavenger, 1.0), SettlementResourceFacts.JobOf(reader, "scav:a.esm"));
        Assert.Equal((SettlerJob.Vendor, 1.0), SettlementResourceFacts.JobOf(reader, "shop:a.esm"));

        var assignments = new SettlerAssignments();
        for (var i = 1; i <= 6; i++)
            assignments.Assign("s1", $"crop-{i}", bed: false, SettlerJob.Food, 1.0);
        Assert.Equal(6, assignments.WorkObjectsOf("s1").Count);
        Assert.Equal(6.0, assignments.WorkRatingOf("s1"), 6);
        Assert.Equal(SettlerJob.Food, assignments.JobOf("s1"));

        // 7th crop evicts the oldest so total stays <= 6.0
        assignments.Assign("s1", "crop-7", bed: false, SettlerJob.Food, 1.0);
        Assert.Equal(6, assignments.WorkObjectsOf("s1").Count);
        Assert.Null(assignments.OwnerOf("crop-1"));
        Assert.Equal("s1", assignments.OwnerOf("crop-7"));

        // Round-trip multi-object assignments through save sections
        var restored = new SettlerAssignments();
        restored.Apply(assignments.Sections());
        Assert.Equal(6, restored.WorkObjectsOf("s1").Count);
        Assert.Equal(SettlerJob.Food, restored.JobOf("s1"));

        // Provider overlays actual job category instead of collapsing to Other
        var home = new SettlementInfo("ws-1", "Sanctuary", []);
        var roster = new WorkshopRoster(
            home,
            () => [new SettlerInfo("s1", "Marcy", "ws-1"), new SettlerInfo("s2", "Jun", "ws-1")],
            () =>
            [
                new WorkObject("g1", "Guard Post A", true, false, true, SettlerJob.Defense, 2.0),
                new WorkObject("g2", "Guard Post B", true, false, true, SettlerJob.Defense, 2.0),
                new WorkObject("v1", "Clinic", true, false, true, SettlerJob.Vendor, 1.0),
            ]);
        var provider = new SettlerAssignmentsProvider(roster, new SettlerAssignments());
        Assert.True(provider.AssignJob("s1", "g1").Ok);
        Assert.True(provider.AssignJob("s1", "g2").Ok);
        Assert.True(provider.AssignJob("s2", "v1").Ok);
        var marcy = provider.Settlers.First(s => s.Id == "s1");
        var jun = provider.Settlers.First(s => s.Id == "s2");
        Assert.Equal(SettlerJob.Defense, marcy.Job);
        Assert.Contains("Guard Post A", marcy.WorkObject);
        Assert.Contains("Guard Post B", marcy.WorkObject);
        Assert.Equal(SettlerJob.Vendor, jun.Job);
    }

    [Fact]
    public void AttackServiceComputesClampedChanceAndResolvesOffScreenDamage()
    {
        // High defense clamps to 0.02 minimum
        Assert.Equal(0.02, SettlementAttackService.DailyAttackChance(food: 10, water: 10, defense: 100, population: 10), 6);
        // Formula: 0.02 + 0.001*(200+200) - 0.01*(10+10) = 0.02 + 0.40 - 0.20 = 0.22
        Assert.Equal(0.22, SettlementAttackService.DailyAttackChance(food: 200, water: 200, defense: 10, population: 10), 6);
        // Huge resources clamp to 0.50 maximum
        Assert.Equal(0.50, SettlementAttackService.DailyAttackChance(food: 1000, water: 1000, defense: 0, population: 1), 6);

        var stats = new SettlementLiveStats();
        var attacks = new SettlementAttackService();
        var active = attacks.TryTriggerDailyAttack("ws-1", food: 200, water: 200, defense: 10, population: 10, currentDay: 10, roll: 0.10, stats: stats);
        Assert.NotNull(active);
        Assert.True(attacks.IsUnderAttack("ws-1"));
        Assert.True(stats.Get("ws-1")!.Raiders);

        // Loss damages at least one resource object and clears Raiders flag
        var loss = attacks.ResolveOffScreen("ws-1", defense: 5, population: 5, attackerStrength: active!.AttackerStrength, ["pump-1", "crop-1", "turret-1"], new Random(42), stats);
        Assert.False(loss.DefendersWin);
        Assert.NotEmpty(loss.DamagedObjectIds);
        Assert.False(attacks.IsUnderAttack("ws-1"));
        Assert.False(stats.Get("ws-1")!.Raiders);

        // Cooldown prevents immediate re-trigger on day 12
        Assert.Null(attacks.TryTriggerDailyAttack("ws-1", food: 200, water: 200, defense: 0, population: 5, currentDay: 12, roll: 0.0, stats: stats));
        // Triggers again after cooldown (day 18) and wins when defense >= strength
        var second = attacks.TryTriggerDailyAttack("ws-1", food: 20, water: 20, defense: 60, population: 10, currentDay: 18, roll: 0.0, stats: stats);
        Assert.NotNull(second);
        var win = attacks.ResolveOffScreen("ws-1", defense: 60, population: 10, attackerStrength: second!.AttackerStrength, ["pump-1"], new Random(42), stats);
        Assert.True(win.DefendersWin);
        Assert.Empty(win.DamagedObjectIds);
        Assert.False(stats.Get("ws-1")!.Raiders);
    }

    [Fact]
    public void TurretPowerDamageAndSharedPowerGridWorkCorrectly()
    {
        var reader = ReaderWithAvs();
        reader.Add("weap-mg:a.esm", "WEAP", "TurretMG");
        reader.Add("npc-turret:a.esm", "NPC_", "WorkshopTurretMachinegun");
        reader.Records["npc-turret:a.esm"].Links["CNTO"] = ["weap-mg:a.esm"];
        var mgItem = new WorkshopItem("r-mg", "Machinegun Turret") { Produces = new WorkshopOutput(Safety: 5), PowerRequired = 0 };
        Assert.True(WorkshopDefenseRecords.IsTurret(reader, "npc-turret:a.esm", mgItem));
        Assert.Equal("weap-mg:a.esm", WorkshopDefenseRecords.WeaponKeyOf(reader, "npc-turret:a.esm"));

        var weapon = new WeaponInfo(
            new WeaponCore(7, "ammo", 0, 12, 0, 2000, 1),
            new WeaponTiming(new WeaponAnimationTiming(0, 0, 0.5), new WeaponPerformance(0, 0, 0), WeaponTimingFlags.None),
            new WeaponLinks(null, null, null));
        var targets = new[] { new DefenseTarget("raider-1", 100, hostile: true, alive: true) };
        var settings = new WorkshopDefenseSettings(0.02, 0.01, 0.01, 7, 2, 1, null);

        // Unpowered mechanical turret (PowerRequired == 0) fires when undamaged, stops when damaged
        var operational = new WorkshopDefenseEvaluator(settings, [new DefenseObjectState("mg-1", 5, 0, true, false, "weap-mg:a.esm", false)], generatedPower: 0);
        Assert.True(operational.IsOperational("mg-1"));
        Assert.NotNull(operational.TryFire("mg-1", targets, 0, _ => weapon));

        var damaged = new WorkshopDefenseEvaluator(settings, [new DefenseObjectState("mg-1", 5, 0, true, false, "weap-mg:a.esm", false) { Damaged = true }], generatedPower: 0);
        Assert.False(damaged.IsOperational("mg-1"));
        Assert.Equal(0, damaged.Rating().TurretRating);
        Assert.Null(damaged.TryFire("mg-1", targets, 10, _ => weapon));

        // HasSharedPowerGrid checks same connected subnet
        var grid = new WorkshopPowerGrid();
        grid.Register(new PowerNodeState("gen", PowerNodeKind.Generator, 10, 0, 0, 0, 0, Connectable: true));
        grid.Register(new PowerNodeState("turret-a", PowerNodeKind.Consumer, 0, 2, 1, 0, 0, Connectable: true));
        grid.Register(new PowerNodeState("turret-b", PowerNodeKind.Consumer, 0, 2, 2, 0, 0, Connectable: true));
        Assert.False(grid.HasSharedPowerGrid("gen", "turret-a"));
        Assert.True(grid.Connect("gen", "turret-a").Connected);
        Assert.True(grid.HasSharedPowerGrid("gen", "turret-a"));
        Assert.False(grid.HasSharedPowerGrid("turret-a", "turret-b"));
    }

    [Fact]
    public void AttackServiceRoundTripsAndReplacesHistoryOnLoad()
    {
        var attacks = new SettlementAttackService();
        Assert.True(attacks.IsEmpty);
        var active = attacks.TryTriggerDailyAttack("ws-1", food: 200, water: 200, defense: 10, population: 10, currentDay: 100, roll: 0.05, stats: new SettlementLiveStats());
        Assert.NotNull(active);
        var day100Sections = attacks.Sections();
        Assert.False(attacks.IsEmpty);

        var restored = new SettlementAttackService();
        restored.Apply(day100Sections);
        Assert.True(restored.IsUnderAttack("ws-1"));
        Assert.Equal(100, restored.LastAttackDayOf("ws-1"));
        Assert.Equal(active, restored.ActiveOf("ws-1"));

        // Loading an earlier save with no attack section clears both active raid and cooldown history.
        restored.Apply(new Dictionary<string, byte[]>());
        Assert.False(restored.IsUnderAttack("ws-1"));
        Assert.Null(restored.LastAttackDayOf("ws-1"));
        Assert.True(restored.IsEmpty);

        // Day-10 attack is no longer blocked by old day-100 cooldown.
        var fresh = restored.TryTriggerDailyAttack("ws-1", food: 200, water: 200, defense: 10, population: 10, currentDay: 10, roll: 0.05, stats: new SettlementLiveStats());
        Assert.NotNull(fresh);

        // Malformed payload throws without mutating state.
        Assert.Throws<FormatException>(() => restored.Apply(new Dictionary<string, byte[]>
        {
            [SettlementAttackService.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"active\":{\"ws-1\":{\"triggerDay\":\"bad\"}}}"),
        }));
        Assert.True(restored.IsUnderAttack("ws-1"));
    }

    [Fact]
    public void SettlerAssignmentsBumpRevisionOnMetadataChangeAndRejectOversizedObjects()
    {
        var assignments = new SettlerAssignments();
        assignments.Assign("s1", "crop-1", bed: false);
        var revAfterLegacy = assignments.Revision;

        // Reassigning same owner with Food metadata changes JobOf/WorkRatingOf and bumps revision.
        Assert.Null(assignments.Assign("s1", "crop-1", bed: false, SettlerJob.Food, 2.0));
        Assert.True(assignments.Revision > revAfterLegacy);
        Assert.Equal(SettlerJob.Food, assignments.JobOf("s1"));
        Assert.Equal(2.0, assignments.WorkRatingOf("s1"), 6);

        // Repeating identical normalized metadata is a no-op.
        var revAfterMeta = assignments.Revision;
        Assert.Null(assignments.Assign("s1", "crop-1", bed: false, SettlerJob.Food, 2.0));
        Assert.Equal(revAfterMeta, assignments.Revision);

        // Single object exceeding capacity is rejected without evicting existing work.
        Assert.Throws<InvalidOperationException>(() => assignments.Assign("s1", "giant-crop", bed: false, SettlerJob.Food, 7.0));
        Assert.Equal("s1", assignments.OwnerOf("crop-1"));
        Assert.Null(assignments.OwnerOf("giant-crop"));
        Assert.Equal(2.0, assignments.WorkRatingOf("s1"), 6);

        // Same-owner metadata update exceeding capacity is also rejected.
        Assert.Throws<InvalidOperationException>(() => assignments.Assign("s1", "crop-1", bed: false, SettlerJob.Food, 7.0));
        Assert.Equal(2.0, assignments.WorkRatingOf("s1"), 6);

        // Unassigned settler also rejects an oversized object.
        Assert.Throws<InvalidOperationException>(() => assignments.Assign("s2", "giant-crop", bed: false, SettlerJob.Food, 7.0));
        Assert.Null(assignments.OwnerOf("giant-crop"));
        Assert.Empty(assignments.WorkObjectsOf("s2"));

        // Provider refuses oversized objects cleanly.
        var home = new SettlementInfo("ws-1", "Sanctuary", []);
        var roster = new WorkshopRoster(
            home,
            () => [new SettlerInfo("s2", "Jun", "ws-1")],
            () => [new WorkObject("giant-crop", "Giant Crop", true, false, true, SettlerJob.Food, 7.0)]);
        var provider = new SettlerAssignmentsProvider(roster, assignments);
        Assert.False(provider.AssignJob("s2", "giant-crop").Ok);
        Assert.Null(assignments.OwnerOf("giant-crop"));
    }

    [Fact]
    public void BenchOverlayPreservesSharedSupplyAlertsWhileKeepingProductionLocal()
    {
        var baseSettlement = new WorkshopSettlement
        {
            Values = new Dictionary<SettlementStat, int>
            {
                [SettlementStat.People] = 3,
                [SettlementStat.Food] = 1,
                [SettlementStat.Water] = 1,
                [SettlementStat.Beds] = 3,
            },
        };
        double? Bench(string id) => id switch
        {
            SettlementResourceFacts.PopulationAvEditorId => 3,
            SettlementResourceFacts.FoodAvEditorId => 1,
            SettlementResourceFacts.WaterAvEditorId => 1,
            SettlementResourceFacts.BedAvEditorId => 3,
            _ => null,
        };

        var withoutShared = WorkshopBenchRatings.Over(baseSettlement, Bench)!;
        Assert.Contains(SettlementStat.Food, withoutShared.Alerts);
        Assert.Contains(SettlementStat.Water, withoutShared.Alerts);

        var withShared = WorkshopBenchRatings.Over(baseSettlement, Bench, sharedFood: 2, sharedWater: 2)!;
        Assert.Equal(1, withShared.Values[SettlementStat.Food]);
        Assert.Equal(1, withShared.Values[SettlementStat.Water]);
        Assert.DoesNotContain(SettlementStat.Food, withShared.Alerts);
        Assert.DoesNotContain(SettlementStat.Water, withShared.Alerts);
    }

    [Fact]
    public void CalculatorExcludesBrokenUnoperationalAndDamagedOutputAndExposesRawHappinessBonus()
    {
        var reader = ReaderWithAvs();
        reader.Add("gmst-max:a.esm", "GMST", SettlementResourceCalculator.HappinessMaxGmstEditorId);
        reader.Records["gmst-max:a.esm"].Scalars[GmstSettings.FloatPath] = "100";
        reader.Add("pump:a.esm", "STAT", "WaterPump");
        SetProps(reader, "pump:a.esm", "STAT", ["av-water:a.esm"], ["5"]);
        reader.Add("shop:a.esm", "FURN", "Bar");
        SetProps(reader, "shop:a.esm", "FURN", ["av-happy:a.esm"], ["200"]);

        var calc = new SettlementResourceCalculator(reader);
        var totals = calc.Aggregate(new SettlementComputeRequest(
            [("p-broken", "pump:a.esm"), ("p-unpowered", "pump:a.esm"), ("p-damaged", "pump:a.esm"), ("shop-1", "shop:a.esm")],
            ["p-broken", "p-unpowered", "p-damaged", "shop-1"],
            Population: 10,
            PreviousHappiness: 50,
            HasPreviousHappiness: true,
            BuildSize: 0.0,
            IsBroken: id => id == "p-broken",
            IsOperational: id => id != "p-unpowered",
            DamageOf: (id, av) => id == "p-damaged" && av == SettlementResourceFacts.WaterAvEditorId ? 3 : 0));

        Assert.Equal(2, totals.Water);
        Assert.Equal(200, totals.HappinessPieces);
        // With raw bonus 200 and pop 10, bonusShare = 20 -> 80 + 20 = 100 (clamped)
        Assert.Equal(100, calc.TargetHappiness(10, 10, 10, 10, 10, 10, totals.HappinessPieces), 6);
    }

    [Fact]
    public void ProgressLedgerRoundTripsAndDayGateCountsEveryElapsedDay()
    {
        var gate = new SettlementDayGate();
        Assert.Equal(0, gate.AdvanceDays(24.0 * 1));
        // Jumping 3 full days applies 3 steps: 50 -> 56 -> 60.8 -> 64.64
        var elapsed = gate.AdvanceDays(24.0 * 4);
        Assert.Equal(3, elapsed);
        var calc = new SettlementResourceCalculator();
        var happiness = 50.0;
        for (var i = 0; i < elapsed; i++) happiness = calc.StepDailyHappiness(happiness, 80.0);
        Assert.Equal(64.64, happiness, 6);
        Assert.Equal(0, gate.AdvanceDays(24.0 * 4 + 5));

        var ledger = new SettlementProgressLedger();
        ledger.Set("ws-1", happiness, gate.LastDay!.Value);
        var restored = new SettlementProgressLedger();
        restored.Apply(ledger.Sections());
        var entry = restored.Get("ws-1");
        Assert.NotNull(entry);
        Assert.Equal(64.64, entry!.Happiness, 6);
        Assert.Equal(4.0, entry.LastProcessedDay);

        var restoredGate = new SettlementDayGate();
        restoredGate.Restore(entry.LastProcessedDay);
        Assert.Equal(0, restoredGate.AdvanceDays(24.0 * 4 + 12));
        Assert.Equal(1, restoredGate.AdvanceDays(24.0 * 5));
    }

    [Fact]
    public void ProviderSurplusSubtractsPopulationAndClampsAtZero()
    {
        var stats = new SettlementLiveStats();
        stats.Update("a", "A", people: 4, food: 4, water: 4, power: 0, defense: 0, beds: 4, happiness: 50, happinessTarget: 50, raiders: false);
        stats.Update("b", "B", people: 4, food: 4, water: 4, power: 0, defense: 0, beds: 4, happiness: 50, happinessTarget: 50, raiders: false);
        var infoA = stats.InfoOf("a")!;
        var infoB = stats.InfoOf("b")!;
        var graph = new SupplyLineGraph();
        Assert.True(graph.TryAdd("a", "b", "prov-1", out _, out _));

        var provider = new SettlerAssignmentsProvider(
            new WorkshopRoster(infoA, () => [], () => [], () => [infoB]),
            new SettlerAssignments(),
            supply: graph,
            destinations: () => [infoA, infoB]);

        Assert.Equal(new SettlementSurplus(0, 0), provider.SurplusFor("a"));
        // Gross production metrics remain unchanged.
        Assert.Equal(4, provider.Settlements.First(s => s.Id == "a").Metrics.First(m => m.Label == "Food").Value);
        Assert.Equal(4, provider.Settlements.First(s => s.Id == "a").Metrics.First(m => m.Label == "Water").Value);
    }
}
