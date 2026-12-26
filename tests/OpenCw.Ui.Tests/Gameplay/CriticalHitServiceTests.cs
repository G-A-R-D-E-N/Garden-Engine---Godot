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
        Gmst("000001:Fallout4.esm", "fVATSCriticalChargeLimit", "250");
        Gmst("000002:Fallout4.esm", "fVATSCriticalChargeBase", "5");
        Gmst("000003:Fallout4.esm", "fVATSCriticalChargeMult", "1.5");
        Gmst("000004:Fallout4.esm", "fVATSCriticalChargeBonusMult", "2");
        return reader;
    }

    private static CriticalHitSettings Settings() => new(250, 5, 1.5, 1, 1.8, 3);

    [Fact]
    public void ReadDecodesEverySettingFromTheRecords()
    {
        var settings = CriticalHitService.Read(ReaderWithGmsts(), _ => null);

        Assert.True(settings.IsValid);
        Assert.Equal(new CriticalHitSettings(250, 5, 1.5, 2, 1, VatsCritMeter.DefaultMaxBanked), settings);
    }

    [Fact]
    public void MeterLimitAndBonusComeFromTheExeWhenNoRecordOverridesThem()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Fallout4.esm", "GMST", "fVATSCriticalChargeBase").Scalars[GmstSettings.FloatPath] = "5";
        reader.Add("000002:Fallout4.esm", "GMST", "fVATSCriticalChargeMult").Scalars[GmstSettings.FloatPath] = "1.5";

        var settings = CriticalHitService.Read(reader, name => name switch
        {
            "fVATSCriticalChargeLimit" => 100,
            "fVATSCriticalChargeBonusMult" => 1,
            _ => null,
        });

        Assert.True(settings.IsValid);
        Assert.Equal(100, settings.MeterMax);
        Assert.Equal(13.5, CriticalHitService.ChargeForHit(settings, 5, new WeaponCriticalFacts(2, 1), 20));
        Assert.False(CriticalHitService.Read(reader, _ => null).IsValid);
    }

    [Fact]
    public void MissingSettingsAreInvalidInsteadOfInvented()
    {
        var settings = CriticalHitService.Read(new FakeRecordReader(), _ => null);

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
        Assert.Equal(0, WeaponCriticalFacts.None.ChargeBonus);
        Assert.Equal(WeaponCriticalFacts.None, CriticalHitService.WeaponOf(reader, "missing"));
    }

    [Fact]
    public void ChargeAddsLuckAndWeaponBonusPerHitWhateverTheDamage()
    {
        var weapon = new WeaponCriticalFacts(1.5, 2);

        Assert.Equal(0, CriticalHitService.ChargeForHit(Settings(), luck: 0, weapon, damageDealt: 0));
        Assert.Equal(16, CriticalHitService.ChargeForHit(Settings(), 6, weapon, 100));
        Assert.Equal(16, CriticalHitService.ChargeForHit(Settings(), 6, weapon, 1));
        Assert.Equal(0, CriticalHitService.ChargeForHit(Settings(), luck: -1, weapon, damageDealt: 100));
    }

    [Fact]
    public void CritBonusUsesSettingsAndWeaponMultipliers()
    {
        var settings = Settings();
        var weapon = new WeaponCriticalFacts(1.5, 2);

        Assert.Equal(100 * (1.8 * 1.5 - 1), CriticalHitService.CritBonusDamage(settings, weapon, 100), precision: 9);
        Assert.Equal(0, CriticalHitService.CritBonusDamage(settings, weapon, 0));
    }

    [Fact]
    public void InvalidSettingsRefuseChargeAndBonus()
    {
        var settings = CriticalHitService.Read(new FakeRecordReader(), _ => null);

        Assert.Equal(0, CriticalHitService.ChargeForHit(settings, 10, WeaponCriticalFacts.None, 100));
        Assert.Equal(0, CriticalHitService.CritBonusDamage(settings, WeaponCriticalFacts.None, 100));
        Assert.Equal(1, CriticalHitService.CritDamageMultiplier(settings, WeaponCriticalFacts.None));
    }

    [Fact]
    public void DamageCalculatorUsesSourcedMultiplierNotTheLegacyDefault()
    {
        var settings = Settings();
        var weapon = new WeaponCriticalFacts(1.5, 2);
        var part = new VatsBodyPart("Torso", "Torso", null, 0, 60, 1f, 75, VatsPartFlags.None);

        var result = VatsDamageCalculator.Compute(100, part, settings, weapon, new VatsShotModifiers(IsCritical: true));

        Assert.Equal(100, result.PartDamage);
        Assert.Equal(100 * (1.8 * 1.5 - 1), result.CriticalBonusDamage, precision: 9);
        Assert.Equal(100 * 1.8 * 1.5, result.FinalDamage, precision: 9);
    }

    [Fact]
    public void DamageCalculatorWithInvalidSettingsDealsNoCriticalBonus()
    {
        var settings = CriticalHitService.Read(new FakeRecordReader(), _ => null);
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
        var settings = Settings();
        var meter = new VatsCritMeter(threshold: settings.MeterMax, maxBanked: settings.MaxBanked);

        var charge = CriticalHitService.ChargeForHit(settings, luck: 6, weapon: WeaponCriticalFacts.None, damageDealt: 10);

        Assert.Equal(14, charge);
        Assert.Equal(1, meter.RecordHitCharge(charge * 18));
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
