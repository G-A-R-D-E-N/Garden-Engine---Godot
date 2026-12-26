using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests
{
public class SettlementResourceTests
{
    [Fact]
    public void ValuesTheScriptsWroteOnTheBenchReplaceTheCountedOnes()
    {
        var counted = new WorkshopSettlement
        {
            Values = new System.Collections.Generic.Dictionary<SettlementStat, int> { [SettlementStat.Food] = 9, [SettlementStat.Water] = 9 },
        };
        var written = new System.Collections.Generic.Dictionary<string, double>
        {
            ["WorkshopRatingPopulation"] = 4,
            ["Food"] = 2,
            ["WorkshopRatingHappiness"] = 50,
            ["WorkshopRatingHappinessTarget"] = 60,
        };
        var shown = WorkshopBenchRatings.Over(counted, id => written.TryGetValue(id, out var value) ? value : null)!;

        Assert.Equal(2, shown.Values[SettlementStat.Food]);
        Assert.Equal(9, shown.Values[SettlementStat.Water]);
        Assert.Equal(4, shown.Values[SettlementStat.People]);
        Assert.Contains(SettlementStat.Food, shown.Alerts);
        Assert.Equal(1, shown.HappinessTrend);
        Assert.Same(counted, WorkshopBenchRatings.Over(counted, _ => null));
    }

    const string Crop = "000100:a.esm";
    const string Pump = "000101:a.esm";
    const string Turret = "000102:a.esm";
    const string Bed = "000103:a.esm";
    const string Generator = "000104:a.esm";
    const string Plain = "000105:a.esm";

    static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        void Av(string id, string editorId) => reader.Add(id, "AVIF", editorId);
        Av("000200:a.esm", "Food");
        Av("000201:a.esm", "Water");
        Av("000202:a.esm", "Safety");
        Av("000203:a.esm", "Power");
        Av("000204:a.esm", "WorkshopRatingHappiness");
        Av("000205:a.esm", "WorkshopRatingPopulation");
        Av("000206:a.esm", "Bed");
        Av("000207:a.esm", "WorkshopRatingHappinessCoverage");
        reader.Add("000210:a.esm", "KYWD", "WorkshopWorkObject");
        reader.Add("000211:a.esm", "KYWD", "WorkshopFoodPlant");
        reader.Add("000212:a.esm", "KYWD", "WorkshopWater");
        reader.Add("000213:a.esm", "KYWD", "WorkshopDefense");
        reader.Add("000214:a.esm", "KYWD", "WorkshopBed");
        return reader;
    }

    static void Props(FakeRecordReader reader, string id, string signature, string[] avIds, string[] amounts)
    {
        var record = reader.Records[id];
        record.Lists[signature + "\\PropertyActorValue"] = avIds;
        record.Lists[signature + "\\PropertyValue"] = amounts;
    }

    [Fact]
    public void Prps_amounts_override_role_keywords_and_float_values_round()
    {
        var reader = Reader();
        reader.Add(Crop, "STAT", "Mutfruit");
        reader.Records[Crop].Links["KWDA"] = ["000210:a.esm", "000211:a.esm"];
        Props(reader, Crop, "STAT", ["000200:a.esm"], ["6.0"]);

        var facts = SettlementResourceFacts.Of(reader, Crop);

        Assert.True(facts.RequiresWorker);
        Assert.Equal(6, facts.Produces.Food);
    }

    [Fact]
    public void Role_keywords_alone_produce_nothing_and_bed_requires_the_avif_row()
    {
        var reader = Reader();
        reader.Add(Pump, "STAT", "Pump");
        reader.Records[Pump].Links["KWDA"] = ["000210:a.esm", "000212:a.esm"];
        reader.Add(Bed, "FURN", "Bed");
        reader.Records[Bed].Links["KWDA"] = ["000214:a.esm"];
        Props(reader, Bed, "FURN", ["000207:a.esm"], ["3"]);

        var pump = SettlementResourceFacts.Of(reader, Pump);
        var bed = SettlementResourceFacts.Of(reader, Bed);

        Assert.Equal(0, pump.Produces.Water);
        Assert.False(bed.IsBed);
        Assert.Equal(3, bed.Produces.Happiness);
    }

    [Fact]
    public void Named_power_generated_rows_become_supply_and_unnamed_demand_rows_are_not_read()
    {
        var reader = Reader();
        PowerFixtures.Workshop(reader);
        reader.Add(Generator, "ACTI", "WorkshopGenerator");
        PowerFixtures.Keywords(reader, Generator, PowerNodeClassifier.ConnectionKeyword, PowerNodeClassifier.SwitchKeyword);
        PowerFixtures.Properties(reader, Generator, (PowerFixtures.PowerGeneratedAv, "20"), (PowerFixtures.UnnamedConsumerAv, "8"));
        reader.Add(Plain, "LIGH", "workshopLightbulbLight");
        PowerFixtures.Keywords(reader, Plain, PowerNodeClassifier.CanBePoweredKeyword);
        PowerFixtures.Properties(reader, Plain, (PowerFixtures.UnnamedLightAv, "5"));

        var settlement = new SettlementResourceCalculator(reader).Compute(new SettlementComputeRequest(
            [("g1", Generator), ("l1", Plain)], [], Population: 0, PreviousHappiness: 0, HasPreviousHappiness: false, BuildSize: 0.25));

        Assert.Equal(20, settlement.Values[SettlementStat.Power]);
        Assert.Empty(settlement.Alerts);
    }

    [Fact]
    public void Demand_over_supply_raises_a_power_deficit_alert()
    {
        var reader = Reader();
        PowerFixtures.Workshop(reader);
        reader.Add(Generator, "ACTI", "WorkshopGenerator");
        PowerFixtures.Keywords(reader, Generator, PowerNodeClassifier.ConnectionKeyword);
        PowerFixtures.Properties(reader, Generator, (PowerFixtures.PowerGeneratedAv, "2"));
        reader.Add(Plain, "ACTI", "WorkshopTurretLaser");
        PowerFixtures.Keywords(reader, Plain, PowerNodeClassifier.CanBePoweredKeyword);
        PowerFixtures.Properties(reader, Plain, (PowerFixtures.UnnamedConsumerAv, "5"));

        var settlement = new SettlementResourceCalculator(reader).Compute(new SettlementComputeRequest(
            [(nameof(Generator), Generator), (nameof(Plain), Plain)], [], Population: 0, PreviousHappiness: 0, HasPreviousHappiness: false, BuildSize: 0.0));

        Assert.True(settlement.Values.TryGetValue(SettlementStat.Power, out var net), "the power stat must be reported");
        Assert.Equal(-3, net);
        Assert.Contains(SettlementStat.Power, settlement.Alerts);
    }

    [Fact]
    public void Happiness_is_clamped_by_real_gmst_values_when_present()
    {
        var reader = Reader();
        reader.Add(Crop, "STAT", "Crop");
        Props(reader, Crop, "STAT", ["000204:a.esm"], ["60"]);
        reader.Add("000300:a.esm", "GMST", SettlementResourceCalculator.HappinessMaxGmstEditorId).Scalars[GmstSettings.FloatPath] = "50";
        reader.Add("000301:a.esm", "GMST", SettlementResourceCalculator.HappinessMinGmstEditorId).Scalars[GmstSettings.FloatPath] = "5";

        var settlement = new SettlementResourceCalculator(reader).Compute(new SettlementComputeRequest(
            [(nameof(Crop), Crop)], [], Population: 0, PreviousHappiness: 0, HasPreviousHappiness: false, BuildSize: 0.0));

        Assert.Equal(50, settlement.Values[SettlementStat.Happiness]);
    }

    [Fact]
    public void Unworked_crops_produce_nothing()
    {
        var reader = Reader();
        reader.Add(Crop, "STAT", "Crop");
        reader.Records[Crop].Links["KWDA"] = ["000210:a.esm", "000211:a.esm"];
        Props(reader, Crop, "STAT", ["000200:a.esm"], ["2"]);
        reader.Add(Bed, "FURN", "Bed");
        Props(reader, Bed, "FURN", ["000206:a.esm"], ["1"]);

        var settlement = new SettlementResourceCalculator(reader).Compute(new SettlementComputeRequest(
            [("c1", Crop), ("b1", Bed)], [], Population: 2, PreviousHappiness: 0, HasPreviousHappiness: false, BuildSize: 0.0));

        Assert.Equal(0, settlement.Values[SettlementStat.Food]);
        Assert.Equal(1, settlement.Values[SettlementStat.Beds]);
        Assert.Contains(SettlementStat.Food, settlement.Alerts);
        Assert.Contains(SettlementStat.Water, settlement.Alerts);
        Assert.Contains(SettlementStat.Beds, settlement.Alerts);
        Assert.DoesNotContain(SettlementStat.Happiness, settlement.Alerts);
    }

    [Fact]
    public void Fractional_food_adds_up_before_the_total_is_truncated()
    {
        var reader = Reader();
        reader.Add(Crop, "STAT", "Crop");
        Props(reader, Crop, "STAT", ["000200:a.esm"], ["0.5"]);

        var settlement = new SettlementResourceCalculator(reader).Compute(new SettlementComputeRequest(
            [("c1", Crop), ("c2", Crop), ("c3", Crop)],
            ["c1", "c2", "c3"], Population: 1, PreviousHappiness: 0, HasPreviousHappiness: false, BuildSize: 0.0));

        Assert.Equal(1, settlement.Values[SettlementStat.Food]);
    }

    [Fact]
    public void Assigned_work_counts_food_water_defense_and_record_happiness()
    {
        var reader = Reader();
        reader.Add(Crop, "STAT", "Crop");
        Props(reader, Crop, "STAT", ["000200:a.esm", "000204:a.esm"], ["2", "60"]);
        reader.Add(Pump, "STAT", "Pump");
        Props(reader, Pump, "STAT", ["000201:a.esm"], ["2"]);
        reader.Add(Turret, "STAT", "Turret");
        Props(reader, Turret, "STAT", ["000202:a.esm"], ["2"]);
        reader.Add(Bed, "FURN", "Bed");
        Props(reader, Bed, "FURN", ["000206:a.esm"], ["1"]);

        var settlement = new SettlementResourceCalculator(reader).Compute(new SettlementComputeRequest(
            [("c1", Crop), ("p1", Pump), ("t1", Turret), ("b1", Bed), ("b2", Bed)],
            ["c1"], Population: 2, PreviousHappiness: 0, HasPreviousHappiness: false, BuildSize: 0.0));

        Assert.Equal(2, settlement.Values[SettlementStat.Food]);
        Assert.Equal(2, settlement.Values[SettlementStat.Water]);
        Assert.Equal(2, settlement.Values[SettlementStat.Defense]);
        Assert.Equal(2, settlement.Values[SettlementStat.Beds]);
        Assert.Equal(60, settlement.Values[SettlementStat.Happiness]);
        Assert.Empty(settlement.Alerts);
    }

    [Fact]
    public void Happiness_from_records_flags_a_rising_trend_and_the_ledger_round_trips()
    {
        var reader = Reader();
        reader.Add(Crop, "STAT", "Crop");
        Props(reader, Crop, "STAT", ["000200:a.esm", "000204:a.esm"], ["2", "10"]);
        reader.Add(Pump, "STAT", "Pump");
        Props(reader, Pump, "STAT", ["000201:a.esm"], ["2"]);
        reader.Add(Bed, "FURN", "Bed");
        Props(reader, Bed, "FURN", ["000206:a.esm"], ["1"]);

        var settlement = new SettlementResourceCalculator(reader).Compute(new SettlementComputeRequest(
            [("c1", Crop), ("p1", Pump), ("b1", Bed), ("b2", Bed)],
            ["c1", "p1"], Population: 2, PreviousHappiness: 3, HasPreviousHappiness: true, BuildSize: 0.0));

        Assert.Equal(10, settlement.Values[SettlementStat.Happiness]);
        Assert.Equal(1, settlement.HappinessTrend);

        var ledger = new SettlementHappinessLedger();
        ledger.Record(settlement.Values[SettlementStat.Happiness]);
        var restored = new SettlementHappinessLedger();
        restored.Apply(ledger.Sections());
        Assert.True(restored.HasValue);
        Assert.Equal(10, restored.Value);
    }

    [Fact]
    public void An_empty_settlement_reports_zero_people_and_no_alerts()
    {
        var settlement = new SettlementResourceCalculator(Reader()).Compute(new SettlementComputeRequest(
            [], [], Population: 0, PreviousHappiness: 0, HasPreviousHappiness: false, BuildSize: 0.0));

        Assert.Equal(0, settlement.Values[SettlementStat.People]);
        Assert.Equal(0, settlement.Values[SettlementStat.Happiness]);
        Assert.Empty(settlement.Alerts);
    }

    [Fact]
    public void The_session_settlement_records_the_happiness_baseline_once()
    {
        var reader = Reader();
        reader.Add(Crop, "STAT", "Crop");
        Props(reader, Crop, "STAT", ["000200:a.esm", "000204:a.esm"], ["2", "7"]);
        reader.Add(Pump, "STAT", "Pump");
        Props(reader, Pump, "STAT", ["000201:a.esm"], ["2"]);
        reader.Add(Bed, "FURN", "Bed");
        Props(reader, Bed, "FURN", ["000206:a.esm"], ["1"]);
        var catalog = new RecordWorkshopCatalog(reader, new FakeStock(), ["000210:a.esm"]);
        var ledger = new SettlementHappinessLedger();
        var session = new WorkshopSession(catalog, new ComponentPool(reader, new PlayerItems()), _ => PlacementStatus.Valid, _ => true,
            new WorkshopSessionHooks
            {
                Resources = new WorkshopSessionResources(new SettlementResourceCalculator(reader),
                    () => [("c1", Crop), ("p1", Pump), ("b1", Bed), ("b2", Bed)],
                    () => ["c1", "p1"], () => 2, ledger),
            });

        var settlement = session.Settlement;

        Assert.NotNull(settlement);
        var trend = settlement.HappinessTrend;
        var afterFirst = session.Settlement!.HappinessTrend;

        Assert.Equal(2, settlement.Values[SettlementStat.People]);
        Assert.Equal(0, trend);
        Assert.Equal(0, afterFirst);
        Assert.True(ledger.HasValue);
        Assert.Equal(7, ledger.Value);
    }
}
}
