using System;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

namespace OpenCw.Ui.Tests;

[Collection("PlayerHealth")]
public class StatusEffectsParityTests : IDisposable
{
    private const string HealthAv = "000010:Test.esm";
    private const string LuckAv = "000013:Test.esm";
    private const string Heal = "000020:Test.esm";
    private const string Poison = "000022:Test.esm";
    private const string BuffLuck = "00002E:Test.esm";

    public void Dispose() => MagicEffectArchetypes.Schema = null;

    private static FakeRecordReader Reader()
    {
        MagicEffectArchetypes.Schema = RadiationTestArchetypeSchema.Instance;
        var reader = new FakeRecordReader();
        reader.Add(HealthAv, "AVIF", "Health");
        reader.Add(LuckAv, "AVIF", "Luck");
        Mgef(reader, Heal, "0", 0, HealthAv);
        Mgef(reader, Poison, "0", 4, HealthAv);
        Mgef(reader, BuffLuck, "34", 0, LuckAv);
        return reader;
    }

    private static void Mgef(FakeRecordReader reader, string id, string archetypeCode, uint flags, string actorValue)
    {
        var record = reader.Add(id, "MGEF", "mg_" + id);
        record.Scalars["MGEF\\Archetype"] = archetypeCode;
        record.Scalars["MGEF\\Flags"] = flags.ToString();
        record.Links["AVIF"] = [actorValue];
    }

    private static PlayerVitals Vitals(double health = 50) => new(100, health, 90, 40);

    private static ConsumableEffect Effect(string id, double magnitude = 20, int duration = 0) =>
        new(id, magnitude, duration, false);

    [Fact]
    public void HostileTimedEffectTicksDamageRespectsResistAvAndDispelsBySource()
    {
        var reader = Reader();
        reader.Records[Poison].Scalars["MGEF\\ResistValue"] = LuckAv;
        var records = new RecordMagicEffects(reader);
        Assert.Equal("Luck", records.Of(Poison)?.ResistActorValue);
        var vitals = Vitals(100);
        Assert.True(VitalsEffects.ApplyHostile(vitals, "poison-src", [Effect(Poison, 4, 10)], records, _ => 50));
        Assert.Single(vitals.ActiveEffects);
        vitals.Tick(5);
        Assert.Equal(90, vitals.Health, 6);
        Assert.Equal(1, vitals.DispelFrom("poison-src", Poison));
        Assert.Empty(vitals.ActiveEffects);
        vitals.Tick(5);
        Assert.Equal(90, vitals.Health, 6);
    }

    [Theory]
    [InlineData(Poison, "|MGEF\\ResistValue")]
    [InlineData(LuckAv, "|EDID")]
    public void AnUnreadResistanceTagIsNotTreatedAsUntagged(string record, string failure)
    {
        var reader = Reader();
        reader.Records[Poison].Scalars["MGEF\\ResistValue"] = LuckAv;
        reader.Failing.Add(record + failure);
        Assert.Null(new RecordMagicEffects(reader).Of(Poison));
    }

    [Fact]
    public void AnArrivingSpellDeliversEachInstantEffectOnce()
    {
        var reader = Reader();
        reader.Add("000014:Test.esm", "AVIF", "Rads");
        Mgef(reader, "000023:Test.esm", "0", VitalsEffects.DetrimentalFlag, "000014:Test.esm");
        var records = new RecordMagicEffects(reader);
        var vitals = Vitals(50);

        VitalsEffects.ApplyArriving(vitals, "spell-src", [Effect("000023:Test.esm", 10), Effect(Heal, 20), Effect(Poison, 5)], records);

        Assert.Equal(10, vitals.Rads);
        Assert.Equal(65, vitals.Health);
    }

    [Fact]
    public void TimedBuffAndHealAreTrackedForPipBoyAndSurviveSaveRoundTrip()
    {
        var records = new RecordMagicEffects(Reader());
        var vitals = Vitals(50);
        Assert.True(VitalsEffects.Apply(vitals, "chem-src", [Effect(BuffLuck, 2, 300)], records));
        Assert.True(VitalsEffects.Apply(vitals, "chem-src", [Effect(Heal, 4, 10)], records));
        var feeds = StatusEffectFeed.Of(vitals, records);
        Assert.Single(feeds);
        Assert.Equal(2, feeds[0].Lines.Count);
        var read = PlayerVitalsSave.Read(PlayerVitalsSave.Sections(vitals.Capture(), new PlayerLimbs()));
        var fresh = new PlayerVitals(100, 50, 90, 40);
        PlayerVitalsSave.Apply(read, fresh, new PlayerLimbs());
        Assert.Equal(2, fresh.ActiveEffects.Count);
        Assert.Equal(1, fresh.DispelEffect(BuffLuck));
        Assert.Single(fresh.ActiveEffects);
    }
}
