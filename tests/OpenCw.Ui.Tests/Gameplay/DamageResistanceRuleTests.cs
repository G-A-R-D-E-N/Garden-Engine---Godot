using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;
using FormKey = Radicle.Interop.FormKey;
using OmodPropertyEntry = Radicle.Interop.OmodPropertyEntry;
using OmodValueType = Radicle.Interop.OmodValueType;

namespace OpenCw.Ui.Tests;

static class TestResistance
{
    public static ResistanceRule Rule(float damageFactor = 0.5f, float exponent = 1f, float max = 0.875f, float min = 0.125f) =>
        new(damageFactor, 0f, 1f, 0f, exponent, max, min);

    public static DamageMitigationSettings Every(ResistanceRule rule) => new(rule, rule, rule, rule, rule, rule, rule);
}

public class DamageResistanceRuleTests
{
    const double Tolerance = 1e-4;

    static readonly string[] Families = ["Physical", "Energy", "Fire", "Frost", "Shock", "Rads", "Poison"];

    static readonly float[] DamageFactors = [0.5f, 0.4f, 0.3f, 0.25f, 0.2f, 0.15f, 0.1f];

    static readonly ResistanceRule CurveF = new(0.5f, 10f, 2f, 20f, 1f, 0.875f, 0.125f);

    static FakeRecordReader ExeDefaults()
    {
        var reader = new FakeRecordReader();
        for (var i = 0; i < Families.Length; i++)
        {
            void Default(string part, double value) => reader.EngineDefaults[DamageMitigationSettings.SettingName(Families[i], part)] = value;
            Default("DamageFactor", DamageFactors[i]);
            Default("DamageBase", 0);
            Default("ArmorFactor", 1);
            Default("ArmorBase", 0);
            Default("ArmorDmgReductionExp", 1);
            Default("MaxDamageReduction", 0.875);
            Default("MinDamageReduction", 0.03125);
        }
        return reader;
    }

    [Theory]
    [InlineData(100f, 40f, 0.6f)]
    [InlineData(100f, 0f, 1f)]
    [InlineData(100f, -5f, 1f)]
    [InlineData(100f, 1000f, 0.125f)]
    [InlineData(100f, 1f, 0.875f)]
    [InlineData(100f, float.PositiveInfinity, 0.125f)]
    public void TheCurveSharesDamageBetweenItsBounds(float damage, float resistance, float share)
    {
        Assert.Equal(share, CurveF.Share(damage, resistance), Tolerance);
    }

    [Fact]
    public void TheExponentShapesTheShareAndTheMinimumWins()
    {
        Assert.Equal(0.774597, (CurveF with { Exponent = 0.5f }).Share(100, 40), Tolerance);
        Assert.Equal(0.9, (CurveF with { MaxShare = 0.5f, MinShare = 0.9f }).Share(100, 40), Tolerance);
        Assert.Equal(0.125, (CurveF with { ArmorFactor = 0f, ArmorBase = 0f }).Share(100, 40), Tolerance);
        Assert.Equal(0.125, (CurveF with { DamageBase = -100f, Exponent = 0.5f }).Share(100, 40), Tolerance);
    }

    [Theory]
    [InlineData(30.0, 0.7)]
    [InlineData(150.0, 0.0)]
    [InlineData(-10.0, 1.0)]
    public void AResistanceWithoutACurveIsAFlatPercentage(double resistance, double share)
    {
        Assert.Equal(share, DamageResistanceCurve.FlatShare(resistance), Tolerance);
        Assert.Equal(share, DamageResistanceCurve.ShareAgainst("MagicResist", 100, resistance, DamageResistanceRecords.Settings(ExeDefaults())), Tolerance);
    }

    [Theory]
    [InlineData("DamageResist", 0.5)]
    [InlineData("EnergyResist", 0.4)]
    [InlineData("FireResist", 0.3)]
    [InlineData("FrostResist", 0.25)]
    [InlineData("ElectricResist", 0.2)]
    [InlineData("RadResistExposure", 0.15)]
    [InlineData("RadResistIngestion", 0.15)]
    [InlineData("PoisonResist", 0.1)]
    public void EachResistActorValuePicksItsOwnFamily(string actorValue, double share)
    {
        var settings = DamageResistanceRecords.Settings(ExeDefaults());

        Assert.Equal(share, DamageResistanceCurve.ShareAgainst(actorValue, 100, 100, settings), Tolerance);
    }

    [Fact]
    public void APluginRecordOverridesOnlyItsOwnFamily()
    {
        var reader = ExeDefaults();
        reader.Add("000001:Mod.esp", "GMST", "fPoisonMaxDamageReduction").Scalars[GmstSettings.FloatPath] = "0.0625";
        reader.Add("000002:Mod.esp", "GMST", "fEnergyMinDamageReduction").Scalars[GmstSettings.FloatPath] = "0.75";

        var settings = DamageResistanceRecords.Settings(reader);

        Assert.Equal(0.0625, DamageResistanceCurve.ShareAgainst("PoisonResist", 100, 100, settings), Tolerance);
        Assert.Equal(0.75, DamageResistanceCurve.ShareAgainst("EnergyResist", 100, 100, settings), Tolerance);
        Assert.Equal(0.5, DamageResistanceCurve.ShareAgainst("DamageResist", 100, 100, settings), Tolerance);
        Assert.Equal(0.3, DamageResistanceCurve.ShareAgainst("FireResist", 100, 100, settings), Tolerance);
    }

    [Fact]
    public void AFamilyMissingASettingIsNotAppliedAndTheGapIsReported()
    {
        var reader = ExeDefaults();
        reader.EngineDefaults.Remove("fEnergyArmorBase");
        var missing = new List<string>();

        var settings = DamageResistanceRecords.Settings(reader, missing);

        Assert.Equal("fEnergyArmorBase", Assert.Single(missing));
        Assert.Null(settings.Energy);
        Assert.Equal(100, DamageResistanceCurve.Mitigate(100, DamageType.Energy, new(Energy: 100), settings), Tolerance);
        Assert.Equal(50, DamageResistanceCurve.Mitigate(100, DamageType.Ballistic, new(Ballistic: 100), settings), Tolerance);
    }

    [Fact]
    public void ASettingThatFailsToReadLeavesTheSettingsIncompleteUntilItReads()
    {
        var reader = ExeDefaults();
        reader.Failing.Add("fEnergyArmorBase");
        Assert.False(DamageResistanceRecords.TrySettings(reader, null, out var partial));
        Assert.Null(partial.Energy);
        reader.Failing.Clear();
        Assert.True(DamageResistanceRecords.TrySettings(reader, null, out var complete));
        Assert.NotNull(complete.Energy);
    }

    [Fact]
    public void WithoutAnyRecordOrExeDefaultNothingIsMitigated()
    {
        var missing = new List<string>();

        var settings = DamageResistanceRecords.Settings(new FakeRecordReader(), missing);

        Assert.Equal(new DamageMitigationSettings(), settings);
        Assert.Equal(Families.Length * 7, missing.Count);
        Assert.Equal(100, DamageResistanceCurve.Mitigate(100, DamageType.Ballistic, new(Ballistic: 1000), settings), Tolerance);
    }

    [Theory]
    [InlineData("dtEnergy", null)]
    [InlineData("dtEnergyShield", "MagicResist")]
    public void ADamageTypeThatNamesNoFamilyAddsNoArmorResistance(string name, string? actorValue)
    {
        var reader = new FakeRecordReader();
        var armor = reader.Add("000010:Test.esm", "ARMO", "Armor");
        var type = reader.Add("000030:Test.esm", "DMGT", name);
        reader.Add("000040:Test.esm", "AVIF", actorValue ?? "MagicResist");
        if (actorValue is not null) type.Scalars["DMGT\\ActorValue"] = "000040:Test.esm";
        armor.Lists[DamageResistanceRecords.ResistanceTypePath] = ["000030:Test.esm"];
        armor.Lists[DamageResistanceRecords.ResistanceAmountPath] = ["20"];

        Assert.Equal(DamageResistanceProfile.Zero, DamageResistanceRecords.OfArmor(reader, "000010:Test.esm"));
    }

    [Theory]
    [InlineData(DamageType.Fire, "FireResist")]
    [InlineData(DamageType.Frost, "FrostResist")]
    [InlineData(DamageType.Electric, "ElectricResist")]
    [InlineData(DamageType.Energy, "EnergyResist")]
    public void AnArmorModDamageTypeRowFollowsTheDamageTypesResistActorValue(DamageType type, string actorValue)
    {
        var reader = new FakeRecordReader();
        reader.Add("000010:Test.esm", "ARMO", "Armor");
        reader.Add("000040:Test.esm", "AVIF", actorValue);
        reader.Add("000030:Test.esm", "DMGT", "dtUnlabelled").Scalars["DMGT\\ActorValue"] = "000040:Test.esm";
        reader.Add("000020:Test.esm", "OMOD", "mod_armor").OmodRows =
        [new OmodPropertyEntry((byte)OmodValueType.FormInt, FunctionType: 2, Property: DamageResistanceRecords.ArmorDamageTypeValuesProperty, Value1: 0u, Value2: 20u, Step: 0f, Value1Form: new FormKey("Test.esm", 0x30))];

        var profile = DamageResistanceRecords.OfArmor(reader, "000010:Test.esm", ["000020:Test.esm"]);

        Assert.Equal(20, profile.ResistanceOf(type));
    }

    [Theory]
    [InlineData(ObjectModMath.ArmorFormType, 25)]
    [InlineData("0", 25)]
    [InlineData(ObjectModMath.NoFormType, 25)]
    [InlineData(null, 25)]
    [InlineData(ObjectModMath.WeaponFormType, 10)]
    public void AModTargetingAnotherFormTypeAddsNoArmorRating(string? target, double expected)
    {
        var reader = new FakeRecordReader();
        reader.Add("000010:Test.esm", "ARMO", "Armor").Scalars[DamageResistanceRecords.RatingPath] = "10";
        var mod = reader.Add("000020:Test.esm", "OMOD", "mod_armor");
        mod.OmodRows =
        [new OmodPropertyEntry((byte)OmodValueType.Int, FunctionType: 2, Property: DamageResistanceRecords.ArmorRatingProperty, Value1: 15u, Value2: 0u, Step: 0f, Value1Form: null)];
        if (target is not null) mod.Scalars["OMOD\\FormType"] = target;

        Assert.Equal(expected, DamageResistanceRecords.OfArmor(reader, "000010:Test.esm", ["000020:Test.esm"]).Ballistic);
    }

    [Fact]
    public void RadiationExposureBuffsCountOnceAndIngestionNever()
    {
        var profile = DamageResistanceProfile.Zero.With("RadResistExposure", 30).With("RadResistIngestion", 40).With("FireResist", 5);

        Assert.Equal(30, profile.Radiation);
        Assert.Equal(5, profile.Fire);
    }

    [Fact]
    public void AnArmorRecordsDamageTypeRowsCountTowardItsResistance()
    {
        string[] actorValues = ["EnergyResist", "FireResist", "FrostResist", "ElectricResist"];
        var reader = new FakeRecordReader();
        var armor = reader.Add("000010:Test.esm", "ARMO", "Armor");
        armor.Scalars[DamageResistanceRecords.RatingPath] = "12";
        var types = new List<string>();
        for (var i = 0; i < actorValues.Length; i++)
        {
            reader.Add($"00004{i}:Test.esm", "AVIF", actorValues[i]);
            reader.Add($"00003{i}:Test.esm", "DMGT", $"dtUnlabelled{i}");
            reader.DamageTypeActorValues[$"00003{i}:Test.esm"] = $"00004{i}:Test.esm";
            types.Add($"00003{i}:Test.esm");
        }
        armor.Lists[DamageResistanceRecords.ResistanceTypePath] = [.. types];
        armor.Lists[DamageResistanceRecords.ResistanceAmountPath] = ["3", "4", "5", "6"];

        var profile = DamageResistanceRecords.OfArmor(reader, "000010:Test.esm");

        Assert.Equal(new DamageResistanceProfile(Ballistic: 12, Energy: 3, Fire: 4, Frost: 5, Electric: 6), profile);
    }

    [Theory]
    [InlineData(ObjectModMath.WeaponFormType, 1)]
    [InlineData(ObjectModMath.NoFormType, 1)]
    [InlineData(ObjectModMath.ArmorFormType, 0)]
    public void WeaponRowsSkipAModThatTargetsAnotherItemType(string target, int expected) =>
        Assert.Equal(expected, ObjectModMath.RowsOf(["mod"], new TargetedMod(target)).Count());

    private sealed class TargetedMod(string target) : IObjectModRecords
    {
        public IReadOnlyList<OmodPropertyEntry>? Properties(string modKey) =>
            [new((byte)OmodValueType.Float, 2, WeaponProperty.AttackDamage, 0u, 0u, 0f, null)];

        public OmodModProperties? Mod(string modKey) => new(target, Properties(modKey)!);
    }
}
