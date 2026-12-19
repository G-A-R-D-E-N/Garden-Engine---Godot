namespace OpenCw.Ui.Tests
{
using global::System;
using global::OpenCommonwealth.Services.Combat;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Vats;
using Xunit;

public class DeathForceSettingsTests
{
    static string? Gmst(string id, string? forceMax, string? forceMin, string? damageMax) => id switch
    {
        DeathForceSettings.MaxForceSetting => forceMax,
        DeathForceSettings.MinForceSetting => forceMin,
        DeathForceSettings.MaxDamageSetting => damageMax,
        _ => null,
    };

    [Fact]
    public void GmstForceCurveScalesWithDamageBetweenMinAndMax()
    {
        var settings = DeathForceSettings.Read(id => Gmst(id, "900", "200", "1000"));
        Assert.Equal(200, settings.ForceFor(0));
        Assert.Equal(200, settings.ForceFor(-5));
        Assert.Equal(550, settings.ForceFor(500));
        Assert.Equal(900, settings.ForceFor(1000));
        Assert.Equal(900, settings.ForceFor(99999));
        Assert.Equal(0.5, settings.DamageFraction(500));
    }

    [Fact]
    public void MissingOrInvalidGmstsKeepTheVanillaDefaults()
    {
        var settings = DeathForceSettings.Read(_ => null);
        Assert.Equal(DeathForceSettings.Default, settings);
        Assert.Equal(DeathForceSettings.Default, DeathForceSettings.Read(id => Gmst(id, "NaN", "-1", "lots")));
        Assert.Equal(DeathForceSettings.Default, DeathForceSettings.Read(null!));
    }

    [Fact]
    public void AZeroMinForceIsKeptWhileOtherInvalidValuesFallBack()
    {
        var settings = DeathForceSettings.Read(id => Gmst(id, "0", "0", "0"));
        Assert.Equal(DeathForceSettings.Default.MaxForce, settings.MaxForce);
        Assert.Equal(0, settings.MinForce);
        Assert.Equal(DeathForceSettings.Default.MaxDamage, settings.MaxDamage);
    }

    [Theory]
    [InlineData("50", 0.5)]
    [InlineData("0", 0)]
    [InlineData("100", 1)]
    [InlineData("101", 1)]
    [InlineData("-5", 0)]
    [InlineData("lots", 0)]
    [InlineData(null, 0)]
    public void DismemberChanceReadsTheIntegerGmstsAndClamps(string? raw, double expected)
    {
        Assert.Equal(expected, DeathForceSettings.DismemberChance(id => id == DeathForceSettings.DismemberChanceSetting ? raw : null));
    }

    [Fact]
    public void ChanceIsZeroWhenTheReaderIsMissing()
    {
        Assert.Equal(0, DeathForceSettings.DismemberChance(null!));
    }

    [Theory]
    [InlineData(true, true, false, false, 0.5, 0.1, true)]
    [InlineData(true, true, false, false, 0.5, 0.9, false)]
    [InlineData(true, false, true, true, 0, 0.9, true)]
    [InlineData(true, false, true, false, 1, 0, false)]
    [InlineData(true, false, false, true, 1, 0, false)]
    [InlineData(false, true, true, true, 1, 0, false)]
    [InlineData(true, true, false, false, 1.5, 0.5, true)]
    [InlineData(true, true, false, false, 0.5, double.NaN, false)]
    public void SeverGateCombinesLethalFlagsChanceAndRoll(bool lethal, bool severable, bool explodable, bool exploded, double chance, double roll, bool expected)
    {
        Assert.Equal(expected, DeathDismemberment.Severs(lethal, severable, explodable, exploded, chance, roll));
    }

    [Theory]
    [InlineData(true, false, true, true, 0.5, 0.1, true, true)]
    [InlineData(true, false, true, true, 0.5, 0.9, true, false)]
    [InlineData(true, false, true, true, 0, 0.0, true, false)]
    [InlineData(true, false, true, true, 0.5, 0.9, false, true)]
    [InlineData(true, true, true, false, 0.5, 0.1, true, true)]
    [InlineData(false, false, true, true, 1, 0, true, false)]
    public void SeverGateHonoursTheAbsoluteChanceFlag(bool lethal, bool severable, bool explodable, bool exploded, double chance, double roll, bool absolute, bool expected)
    {
        Assert.Equal(expected, DeathDismemberment.Severs(lethal, severable, explodable, exploded, chance, roll, absolute));
    }
}

public class DeathForceRecordSettingsTests
{
    static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        var max = reader.Add("000020:Test.esm", "GMST", DeathForceSettings.MaxForceSetting);
        max.Scalars[GmstSettings.FloatPath] = "900";
        var min = reader.Add("000021:Test.esm", "GMST", DeathForceSettings.MinForceSetting);
        min.Scalars[GmstSettings.FloatPath] = "200";
        var dmg = reader.Add("000022:Test.esm", "GMST", DeathForceSettings.MaxDamageSetting);
        dmg.Scalars[GmstSettings.FloatPath] = "1000";
        var chance = reader.Add("000023:Test.esm", "GMST", DeathForceSettings.DismemberChanceSetting);
        chance.Scalars[GmstSettings.IntegerPath] = "25";
        chance.Scalars[GmstSettings.FloatPath] = "99";
        return reader;
    }

    [Fact]
    public void DeathForceGmstsAreReadThroughTheirSinglePaths()
    {
        var settings = DeathForceRecordSettings.Read(Reader());
        Assert.Equal(900, settings.MaxForce);
        Assert.Equal(200, settings.MinForce);
        Assert.Equal(1000, settings.MaxDamage);
        Assert.Equal(0.25, DeathForceRecordSettings.DismemberChance(Reader()));
    }

    [Fact]
    public void MissingDeathForceGmstsKeepTheDefaultsAndZeroChance()
    {
        var reader = new FakeRecordReader();
        Assert.Equal(DeathForceSettings.Default, DeathForceRecordSettings.Read(reader));
        Assert.Equal(0, DeathForceRecordSettings.DismemberChance(reader));
    }
}

public class DeathDismembermentSourceTests
{
    sealed class FakeParts : IBodyPartSource
    {
        public IReadOnlyList<VatsBodyPartData>? Rows { get; set; }

        public IReadOnlyList<VatsBodyPartData>? Parts(string actorBaseKey) => Rows;
    }

    static VatsBodyPartData Row(string node, byte flags, byte? segment = null) =>
        new(node, node, node, 6, 1f, flags, 100, 50, segment);

    [Fact]
    public void AllPartsKeepsSeverableAndExplodableRowsWithoutATarget()
    {
        var source = new FakeParts
        {
            Rows = [new VatsBodyPartData("Arm", "ArmNode", null, 6, 1f, (byte)VatsPartFlags.Severable, 100, 50, 4), Row("Expl", (byte)VatsPartFlags.Explodable)],
        };
        var parts = VatsBodyParts.AllParts(source, "A");
        Assert.Equal(2, parts.Count);
        Assert.True(parts[0].Severable);
        Assert.Equal((byte)4, parts[0].GeometrySegmentIndex);
        Assert.True(parts[1].Explodable);
    }

    [Fact]
    public void AllPartsIsEmptyWhenTheSourceHasNoRows()
    {
        Assert.Empty(VatsBodyParts.AllParts(new FakeParts(), "A"));
    }

    [Fact]
    public void ExplodableAbsoluteChanceIsExposedOnThePart()
    {
        var part = new VatsBodyPart("X", "X", "N", 1, 50, 1f, 100, VatsPartFlags.ExplodableAbsoluteChance);
        Assert.True(part.ExplodableAbsoluteChance);
        Assert.False(new VatsBodyPart("X", "X", "N", 1, 50, 1f, 100, VatsPartFlags.None).ExplodableAbsoluteChance);
    }
}
}
