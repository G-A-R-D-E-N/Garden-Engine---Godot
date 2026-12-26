namespace OpenCw.Ui.Tests
{
using global::System;
using global::OpenCommonwealth.Services.Combat;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Vats;
using Xunit;

public class DeathForceSettingsTests
{
    static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        var values = new (string Name, string Value)[]
        {
            ("fDeathForceDamageMin", "100"), ("fDeathForceDamageMax", "1100"), ("fDeathForceForceMin", "200"), ("fDeathForceForceMax", "900"),
            ("fDeathForceRangedDamageMin", "0"), ("fDeathForceRangedDamageMax", "10"), ("fDeathForceRangedForceMin", "1"), ("fDeathForceRangedForceMax", "3"),
        };
        for (var i = 0; i < values.Length; i++)
            reader.Add($"0000{20 + i}:Test.esm", "GMST", values[i].Name).Scalars[GmstSettings.FloatPath] = values[i].Value;
        return reader;
    }

    [Fact]
    public void ForceRisesWithDamageInsideTheRecordWindow()
    {
        var settings = DeathForceRecordSettings.Read(Reader());
        Assert.Equal(200, settings.ForceFor(0, false));
        Assert.Equal(200, settings.ForceFor(100, false));
        Assert.Equal(550, settings.ForceFor(600, false));
        Assert.Equal(550, settings.ForceFor(-600, false));
        Assert.Equal(900, settings.ForceFor(99999, false));
        Assert.Equal(2, settings.ForceFor(5, true));
    }

    [Fact]
    public void UnreadSettingsPushNothing()
    {
        Assert.Equal(DeathForceSettings.None, DeathForceSettings.Read(_ => null));
        Assert.Equal(0, DeathForceSettings.None.ForceFor(50, false));
    }

    [Fact]
    public void ForceScalesByMultiplierAndActorMassFormula()
    {
        var reader = Reader();
        reader.Add("000090:Test.esm", "GMST", DeathForceSettings.MassBaseSetting).Scalars[GmstSettings.FloatPath] = "0.5";
        reader.Add("000091:Test.esm", "GMST", DeathForceSettings.MassMultSetting).Scalars[GmstSettings.FloatPath] = "0.25";
        var settings = DeathForceRecordSettings.Read(reader);
        Assert.Equal(0.5, settings.MassBase);
        Assert.Equal(0.25, settings.MassMult);
        // base force at damage 600 melee = 550; denom = 2.0 * 0.25 + 0.5 = 1.0; mult = 2.0 => 1100
        Assert.Equal(1100, settings.ForceFor(600, ranged: false, actorMass: 2.0, forceMultiplier: 2.0), 6);
        // denom = 6.0 * 0.25 + 0.5 = 2.0; mult = 1.0 => 275
        Assert.Equal(275, settings.ForceFor(600, ranged: false, actorMass: 6.0, forceMultiplier: 1.0), 6);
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
