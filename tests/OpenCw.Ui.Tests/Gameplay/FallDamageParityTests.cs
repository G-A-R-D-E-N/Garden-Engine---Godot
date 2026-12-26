using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public class FallDamageParityTests
{
    [Fact]
    public void EvaluateAppliesFormulaPerkHookPowerArmorAndWaterImmunity()
    {
        var settings = new FallDamageSettings(600, 0.1, 2.0, SubmergedLimit: 0.5, HeightMinMult: 1.0, LegDamageMult: 0.5);
        // (700 - 600) * 0.1 = 10 => 10^2 = 100
        var normal = settings.Evaluate(700, submergedFraction: 0.1, roll: () => 0.1);
        Assert.Equal(100, normal.RawDamage, 6);
        Assert.Equal(100, normal.FinalDamage, 6);
        Assert.Equal(50, normal.LeftLegDamage, 6);
        Assert.Equal(50, normal.RightLegDamage, 6);

        // Perk halves falling damage
        var perked = settings.Evaluate(700, submergedFraction: 0.1, perkModifier: raw => raw * 0.5, roll: () => 0.9);
        Assert.Equal(100, perked.RawDamage, 6);
        Assert.Equal(50, perked.FinalDamage, 6);
        Assert.Equal(0, perked.LeftLegDamage, 6);
        Assert.Equal(0, perked.RightLegDamage, 6);

        // Power Armor immunity
        var inPa = settings.Evaluate(1200, submergedFraction: 0.0, inPowerArmor: true, roll: () => 0.0);
        Assert.Equal(0, inPa.FinalDamage);
        Assert.Equal(0, inPa.LeftLegDamage);
        Assert.Equal(0, inPa.RightLegDamage);

        // Water-landing immunity
        var inWater = settings.Evaluate(1200, submergedFraction: 0.6, roll: () => 0.0);
        Assert.Equal(0, inWater.FinalDamage);

        // NoFallDamage immunity
        var noFall = settings.Evaluate(1200, submergedFraction: 0.0, noFallDamage: true, roll: () => 0.0);
        Assert.Equal(0, noFall.FinalDamage);
    }

    [Fact]
    public void EvaluateSupportsNpcFallGmstTripletAndHeightMinMult()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "GMST", FallDamageSettings.HeightMinSetting).Scalars[GmstSettings.FloatPath] = "600";
        reader.Add("000002:Test.esm", "GMST", FallDamageSettings.MultSetting).Scalars[GmstSettings.FloatPath] = "0.1";
        reader.Add("000003:Test.esm", "GMST", FallDamageSettings.ExponentSetting).Scalars[GmstSettings.FloatPath] = "2";
        reader.Add("000004:Test.esm", "GMST", FallDamageSettings.NpcHeightMinSetting).Scalars[GmstSettings.FloatPath] = "300";
        reader.Add("000005:Test.esm", "GMST", FallDamageSettings.NpcMultSetting).Scalars[GmstSettings.FloatPath] = "0.1";
        reader.Add("000006:Test.esm", "GMST", FallDamageSettings.NpcExponentSetting).Scalars[GmstSettings.FloatPath] = "2";
        var settings = FallDamageSettings.Read(reader)!;

        // Player takes 0 at 400 units; NPC takes ((400 - 300) * 0.1)^2 = 100
        Assert.Equal(0, settings.Damage(400, 0, noFallDamage: false, isNpc: false));
        Assert.Equal(100, settings.Damage(400, 0, noFallDamage: false, isNpc: true), 6);

        // HeightMinMult scales threshold
        var scaled = settings with { HeightMinMult = 0.5 };
        Assert.Equal(100, scaled.Damage(400, 0), 6);
    }

    [Fact]
    public void MapTerrainFactsTreatsTwoToThe31SentinelAsDefaultWaterHeight()
    {
        var reader = new FakeRecordReader();
        var cell = reader.Add("000010:Test.esm", "CELL", "TestWaterCell");
        cell.Scalars[MapTerrainFacts.CellFlagsPath] = "2";
        cell.Scalars[MapTerrainFacts.CellWaterHeightPath] = "2147483648";
        Assert.Equal(2147483648.0f, MapTerrainFacts.DefaultHeightSentinel);
        Assert.Equal(-256f, MapTerrainFacts.CellWaterLevel(reader, "000010:Test.esm", 2, 2147483648.0f, -256f, float.NaN));
    }
}
