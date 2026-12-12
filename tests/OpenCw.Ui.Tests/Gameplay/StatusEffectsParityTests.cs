using System;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

namespace OpenCw.Ui.Tests;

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
        reader.Records[Poison].Scalars["MGEF\\ResistActorValue"] = LuckAv;
        var records = new RecordMagicEffects(reader);
        Assert.Equal("Luck", records.Of(Poison)?.ResistActorValue);
        var vitals = Vitals(100);
        Assert.True(VitalsEffects.ApplyHostile(vitals, "poison-src", [Effect(Poison, 4, 10)], records, _ => 100));
        Assert.Single(vitals.ActiveEffects);
        vitals.Tick(5);
        Assert.Equal(100 - ArmorMitigation.Mitigate(4, 100) * 5, vitals.Health, 6);
        Assert.Equal(1, vitals.DispelFrom("poison-src", Poison));
        Assert.Empty(vitals.ActiveEffects);
        vitals.Tick(5);
        Assert.Equal(100 - ArmorMitigation.Mitigate(4, 100) * 5, vitals.Health, 6);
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
