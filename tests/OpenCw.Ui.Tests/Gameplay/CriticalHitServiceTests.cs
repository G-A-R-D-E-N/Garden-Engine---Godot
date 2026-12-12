using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Simulation.Services;
using Xunit;

namespace OpenCw.Ui.Tests;

public class CriticalHitServiceTests
{
    private static FakeRecordReader ReaderWithGmsts()
    {
        var reader = new FakeRecordReader();
        void Gmst(string id, string editorId, string value)
        {
            var record = reader.Add(id, "GMST", editorId);
            record.Scalars[GmstSettings.FloatPath] = value;
            record.Scalars[GmstSettings.IntegerPath] = value;
        }
        Gmst("000001:Fallout4.esm", CriticalHitService.MeterMaxSetting, "250");
        Gmst("000002:Fallout4.esm", CriticalHitService.FillBaseSetting, "10");
        Gmst("000003:Fallout4.esm", CriticalHitService.FillLuckSetting, "2.5");
        Gmst("000004:Fallout4.esm", CriticalHitService.CritDamageSetting, "1.8");
        Gmst("000005:Fallout4.esm", CriticalHitService.VatsDamageSetting, "0.9");
        Gmst("000006:Fallout4.esm", CriticalHitService.PlayerDamageSetting, "1");
        reader.Add("000007:Fallout4.esm", "GMST", CriticalHitService.MaxBankedSetting).Scalars[GmstSettings.IntegerPath] = "3";
        return reader;
    }

    [Fact]
    public void ReadDecodesEverySettingFromTheRecords()
    {
        var settings = CriticalHitService.Read(ReaderWithGmsts());

        Assert.True(settings.IsValid);
        Assert.Equal(250, settings.MeterMax);
        Assert.Equal(10, settings.FillBase);
        Assert.Equal(2.5, settings.FillLuckMultiplier);
        Assert.Equal(1.8, settings.CritDamageMultiplier);
        Assert.Equal(0.9, settings.VatsDamageMultiplier);
        Assert.Equal(1, settings.PlayerDamageMultiplier);
        Assert.Equal(3, settings.MaxBanked);
    }

    [Fact]
    public void MissingSettingsAreInvalidInsteadOfInvented()
    {
        var settings = CriticalHitService.Read(new FakeRecordReader());

        Assert.False(settings.IsValid);
    }

    [Fact]
    public void WeaponFactsDefaultToNeutralOnlyWhenFieldsAreMissing()
    {
        var reader = ReaderWithGmsts();
        _ = reader.Add("000010:Fallout4.esm", "WEAP", "WeaponPlain");
        var crit = reader.Add("000011:Fallout4.esm", "WEAP", "WeaponCrit");
        crit.Scalars[CriticalHitService.WeaponCritDamagePath] = "1.5";
        crit.Scalars[CriticalHitService.WeaponCritChargePath] = "2";

        Assert.Equal(WeaponCriticalFacts.None, CriticalHitService.WeaponOf(reader, "000010:Fallout4.esm"));
        Assert.Equal(new WeaponCriticalFacts(1.5, 2), CriticalHitService.WeaponOf(reader, "000011:Fallout4.esm"));
        Assert.Equal(WeaponCriticalFacts.None, CriticalHitService.WeaponOf(reader, "missing"));
    }

    [Fact]
    public void ChargeScalesWithDamageLuckAndWeaponCharge()
    {
        var settings = new CriticalHitSettings(250, 10, 2.5, 1.8, 0.9, 1, 3);
        var weapon = new WeaponCriticalFacts(1.5, 2);

        Assert.Equal(0, CriticalHitService.ChargeForHit(settings, luck: 0, weapon, damageDealt: 0));
        Assert.Equal(100 * ((10 + 2.5 * 6) * 2) / 250 * 250, CriticalHitService.ChargeForHit(settings, 6, weapon, 100), precision: 9);
        Assert.Equal(0, CriticalHitService.ChargeForHit(settings, luck: -1, weapon, damageDealt: 100));
    }

    [Fact]
    public void CritBonusUsesSettingsAndWeaponMultipliers()
    {
        var settings = new CriticalHitSettings(250, 10, 2.5, 1.8, 0.9, 1, 3);
        var weapon = new WeaponCriticalFacts(1.5, 2);

        Assert.Equal(100 * (1.8 * 1.5 - 1), CriticalHitService.CritBonusDamage(settings, weapon, 100), precision: 9);
        Assert.Equal(0, CriticalHitService.CritBonusDamage(settings, weapon, 0));
    }

    [Fact]
    public void InvalidSettingsRefuseChargeAndBonus()
    {
        var settings = CriticalHitService.Read(new FakeRecordReader());

        Assert.Equal(0, CriticalHitService.ChargeForHit(settings, 10, WeaponCriticalFacts.None, 100));
        Assert.Equal(0, CriticalHitService.CritBonusDamage(settings, WeaponCriticalFacts.None, 100));
        Assert.Equal(1, CriticalHitService.CritDamageMultiplier(settings, WeaponCriticalFacts.None));
    }

    [Fact]
    public void DamageCalculatorUsesSourcedMultiplierNotTheLegacyDefault()
    {
        var settings = new CriticalHitSettings(250, 10, 2.5, 1.8, 0.9, 1, 3);
        var weapon = new WeaponCriticalFacts(1.5, 2);
        var part = new VatsBodyPart("Torso", "Torso", null, 0, 60, 1f, 75, VatsPartFlags.None);

        var result = VatsDamageCalculator.Compute(100, part, settings, weapon, new VatsShotModifiers(IsCritical: true));

        Assert.Equal(100, result.PartDamage);
        Assert.Equal(100 * (1.8 * 1.5 - 1), result.CriticalBonusDamage, precision: 9);
        Assert.Equal(100 * 1.8 * 1.5, result.FinalDamage, precision: 9);
    }

    [Fact]
    public void DamageCalculatorAppliesSourcedPlayerDamageScale()
    {
        var settings = new CriticalHitSettings(250, 10, 2.5, 1.8, 0.5, 2, 3);
        var weapon = new WeaponCriticalFacts(1.5, 2);
        var part = new VatsBodyPart("Torso", "Torso", null, 0, 60, 1f, 75, VatsPartFlags.None);

        var result = VatsDamageCalculator.Compute(100, part, settings, weapon, new VatsShotModifiers(IsCritical: true));

        Assert.Equal(200, result.PartDamage);
        Assert.Equal(200 * (1.8 * 1.5 - 1), result.CriticalBonusDamage, precision: 9);
        Assert.Equal(200 * 1.8 * 1.5, result.FinalDamage, precision: 9);
        Assert.Equal(2, CriticalHitService.VatsDamageScale(settings, attackerIsPlayer: true));
        Assert.Equal(0.5, CriticalHitService.VatsDamageScale(settings, attackerIsPlayer: false));
    }

    [Fact]
    public void DamageCalculatorWithInvalidSettingsDealsNoCriticalBonus()
    {
        var settings = CriticalHitService.Read(new FakeRecordReader());
        var part = new VatsBodyPart("Torso", "Torso", null, 0, 60, 1f, 75, VatsPartFlags.None);

        var result = VatsDamageCalculator.Compute(100, part, settings, WeaponCriticalFacts.None, new VatsShotModifiers(IsCritical: true, BonusMultiplier: 3));

        Assert.Equal(0, result.CriticalBonusDamage);
        Assert.Equal(100, result.FinalDamage);
    }

    [Fact]
    public void MeterReconfiguresThresholdAndBankFromSettings()
    {
        var meter = new VatsCritMeter();

        Assert.True(meter.Configure(250, 3));
        Assert.Equal(250, meter.Threshold);
        Assert.Equal(3, meter.MaxBanked);
        Assert.False(meter.Configure(double.NaN, 2));
        Assert.Equal(250, meter.Threshold);
    }

    [Fact]
    public void MeterChargeHitBanksWithRecordSourcedCharge()
    {
        var settings = new CriticalHitSettings(250, 10, 2.5, 1.8, 0.9, 1, 3);
        var meter = new VatsCritMeter(threshold: settings.MeterMax, maxBanked: settings.MaxBanked);

        var charge = CriticalHitService.ChargeForHit(settings, luck: 6, weapon: WeaponCriticalFacts.None, damageDealt: 10);

        Assert.Equal(250, charge);
        Assert.Equal(1, meter.RecordHitCharge(charge));
        Assert.True(meter.HasCrit);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-4, 1)]
    [InlineData(99, VatsCritMeter.AbsoluteMaxBanked)]
    [InlineData(3, 3)]
    public void MeterConfigureClampsMaxBanked(int maxBanked, int expected)
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 2);

        Assert.True(meter.Configure(50.0, maxBanked));
        Assert.Equal(50.0, meter.Threshold);
        Assert.Equal(expected, meter.MaxBanked);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-5.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void MeterConfigureRejectsInvalidThresholdWithoutChangingState(double threshold)
    {
        var meter = new VatsCritMeter(threshold: 80.0, maxBanked: 3);
        Assert.Equal(1, meter.RecordHitCharge(90.0));

        Assert.False(meter.Configure(threshold, 2));
        Assert.Equal(80.0, meter.Threshold);
        Assert.Equal(3, meter.MaxBanked);
        Assert.Equal(1, meter.BankedCrits);
        Assert.Equal(10.0, meter.ChargeIntoNext);
    }

    [Fact]
    public void MeterConfigureClampsBankedCritsWhenBankShrinks()
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 3);
        Assert.Equal(3, meter.RecordHitCharge(350.0));
        Assert.Equal(3, meter.BankedCrits);

        Assert.True(meter.Configure(100.0, 1));

        Assert.Equal(1, meter.MaxBanked);
        Assert.Equal(1, meter.BankedCrits);
        Assert.Equal(0.0, meter.ChargeIntoNext);
        Assert.Equal(1.0, meter.Fraction, 12);
    }

    [Fact]
    public void MeterConfigureClearsChargeWhenShrunkenBankStaysFull()
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 3);
        Assert.Equal(2, meter.RecordHitCharge(250.0));
        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(50.0, meter.ChargeIntoNext);

        Assert.True(meter.Configure(100.0, 2));

        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(0.0, meter.ChargeIntoNext);
        Assert.Equal(1.0, meter.Fraction, 12);
    }

    [Fact]
    public void MeterConfigureBanksChargeWhenThresholdDropsBelowIt()
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 2);
        Assert.Equal(0, meter.RecordHitCharge(80.0));
        Assert.Equal(0, meter.BankedCrits);
        Assert.Equal(80.0, meter.ChargeIntoNext);

        Assert.True(meter.Configure(50.0, 2));

        Assert.Equal(50.0, meter.Threshold);
        Assert.Equal(1, meter.BankedCrits);
        Assert.Equal(30.0, meter.ChargeIntoNext);
    }

    [Fact]
    public void MeterConfigureBanksMultipleCritsWhenThresholdDropsFarEnough()
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 3);
        Assert.Equal(0, meter.RecordHitCharge(80.0));

        Assert.True(meter.Configure(30.0, 3));

        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(20.0, meter.ChargeIntoNext);
    }

    [Fact]
    public void MeterConfigureCapsBankedCritsWhenThresholdDropsAndDropsOvershoot()
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 2);
        Assert.Equal(0, meter.RecordHitCharge(90.0));

        Assert.True(meter.Configure(30.0, 2));

        Assert.Equal(2, meter.BankedCrits);
        Assert.Equal(0.0, meter.ChargeIntoNext);
        Assert.Equal(1.0, meter.Fraction, 12);
    }

    [Fact]
    public void MeterConfigureKeepsChargeWhenThresholdStaysAboveIt()
    {
        var meter = new VatsCritMeter(threshold: 100.0, maxBanked: 2);
        Assert.Equal(0, meter.RecordHitCharge(40.0));

        Assert.True(meter.Configure(80.0, 2));

        Assert.Equal(0, meter.BankedCrits);
        Assert.Equal(40.0, meter.ChargeIntoNext);
        Assert.Equal(0.5, meter.Fraction, 12);
    }
}
