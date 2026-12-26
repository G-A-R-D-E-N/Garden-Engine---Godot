using OpenCommonwealth.Services.Ui.Vats;
using Xunit;

namespace OpenCw.Ui.Tests;

public class VatsMeleeChanceTests
{
    static readonly VatsBodyPart Torso = new("Torso", "Torso", "Chest", 0, 60, 1f, 75, VatsPartFlags.None);

    static readonly VatsChanceSettings Melee = new() { MeleeChanceToHit = 0.6f, MeleeMaxDistance = 100f };

    static VatsAim Aim(float distance) => new(distance, 1, 0f, null, 0f, 6f, 2);

    static VatsPartState State() => new(1f, 20, 90, false, new VatsPoint(10, 20));

    [Theory]
    [InlineData(1.0, 60)]
    [InlineData(0.5, 30)]
    [InlineData(3.0, 95)]
    public void MeleeInReachUsesTheMeleeSettingAndThePerkFactor(double perk, int percent)
    {
        var rows = VatsPartChances.Build(Melee, [Torso], Aim(100f), _ => State(), perk);

        Assert.Equal(percent, Assert.Single(rows!).HitChance);
    }

    [Fact]
    public void MeleeBeyondReachOffersNothing() =>
        Assert.Empty(VatsPartChances.Build(Melee, [Torso], Aim(101f), _ => State())!);

    [Fact]
    public void MeleeStaysOffWhenEitherSettingIsUnread()
    {
        Assert.Null(VatsPartChances.Build(Melee with { MeleeChanceToHit = null }, [Torso], Aim(10f), _ => State()));
        Assert.Null(VatsPartChances.Build(Melee with { MeleeMaxDistance = null }, [Torso], Aim(10f), _ => State()));
    }

    [Fact]
    public void RecordsOverrideTheExeMeleeDefaults()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Fallout4.esm", "GMST", "fVATSMeleeMaxDistance").Scalars[VatsChanceSettings.FloatPath] = "250";

        var settings = VatsChanceSettings.Read(reader, name => name.StartsWith("fVATSMelee") ? 0.75 : VatsTestSettings.Number(name));

        Assert.Equal(0.75f, settings!.MeleeChanceToHit);
        Assert.Equal(250f, settings.MeleeMaxDistance);
    }
}

internal static class VatsTestSettings
{
    public static VatsChanceSettings Exe { get; } = new()
    {
        PartVisibilityMax = 0.8f, NonActorBodyTerm = 100f, ArmConditionBase = 0.2f, ArmConditionMult = 0.8f,
        WeaponDistanceMultiplier = 1f, DistanceTermMin = 0.01f, ConeDistanceMaxDegrees = 20f, ConeDistanceMult = 400f,
        ConeDistanceOffset = 300f, ConeDistanceBonus = 0.8f, WeaponBaseMultiplier = 0.007f, PerceptionMultiplier = 0.035f,
        DistanceMultiplier = 1f, BodyPartMultiplier = 0.031f, DistanceOffset = 0.001f,
    };

    public static double? Number(string name) =>
        name == "fVATSMaxChance" ? Exe.MaxChance
            : name.StartsWith("fVATSChance") && typeof(VatsChanceSettings).GetProperty(name["fVATSChance".Length..])?.GetValue(Exe) is float value
                ? value
                : null;
}
