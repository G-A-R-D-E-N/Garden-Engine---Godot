using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class VatsPlaybackAndCritTests
{
    sealed class Sink : IVatsShotSink
    {
        public bool CriticalArmed { get; set; }
        public int Spent { get; private set; }
        public int Consumed { get; private set; }
        public int DamageCalls { get; private set; }
        public bool RoundsOk { get; set; } = true;

        public bool CanTarget(string targetId) => true;
        public bool TryConsumeRound()
        {
            if (!RoundsOk) return false;
            Consumed++;
            return true;
        }
        public void SpendActionPoints(int cost) => Spent += cost;
        public void ApplyDamage(string targetId, string partId)
        {
            DamageCalls++;
            CriticalArmed = false;
        }
    }

    sealed class PerkSource : IBarterPerkSource
    {
        public List<HeldPerk> Player { get; } = new();
        public Dictionary<FormKey, PerkEntryPointsRecord> Perks { get; } = new();
        public IReadOnlyList<HeldPerk> Held(BarterActor actor) => Player;
        public PerkEntryPointsRecord? EntryPoints(FormKey perk) => Perks.GetValueOrDefault(perk);
        public IRecipeFacts? Facts(BarterActor actor) => null;
    }

    static void Gmst(FakeRecordReader reader, string id, string editorId, string value) =>
        reader.Add(id, "GMST", editorId).Scalars[GmstSettings.FloatPath] = value;

    static FakeRecordReader ReaderWithTimescales()
    {
        var reader = new FakeRecordReader();
        Gmst(reader, "000001:Fallout4.esm", VatsPlaybackSettings.MenuTimeScaleSetting, "0.2");
        Gmst(reader, "000002:Fallout4.esm", VatsPlaybackSettings.PlaybackTimeScaleSetting, "0.35");
        Gmst(reader, "000003:Fallout4.esm", VatsPlaybackSettings.TargetUpdateSetting, "0.11");
        Gmst(reader, "000004:Fallout4.esm", VatsPlaybackSettings.ShotBurstTimeSetting, "0.42");
        Gmst(reader, "000005:Fallout4.esm", VatsPlaybackSettings.MaxEngageDistanceSetting, "1234");
        Gmst(reader, "000006:Fallout4.esm", VatsPlaybackSettings.CriticalChargeBaseSetting, "50");
        Gmst(reader, "000007:Fallout4.esm", VatsPlaybackSettings.CriticalChargeMultSetting, "1.5");
        return reader;
    }

    static VatsPlaybackSettings Settings(double menu = 0.2, double playback = 0.35, double burst = 0.42, double update = 0.11, double baseCharge = 50, double chargeMult = 1.5, double critMult = 1.0, double bonus = 0.0, int banked = 1) =>
        new(menu, playback, update, burst, 1234, baseCharge, chargeMult, critMult, bonus, banked);

    static VatsSnapshot Snapshot(bool criticalReady = true) =>
        new(
            [new VatsTarget("t1", "T1", 1, 100, true, [], [new VatsPart("p0", "P0", 50, 100, false, 20), new VatsPart("p1", "P1", 90, 100, false, 15)])],
            100, 100, 0.5, criticalReady, true);

    static PerkSource PerkSourceWith(byte entryPoint, float value, byte function = 2)
    {
        var perk = new FormKey("a.esm", 0xF10);
        var source = new PerkSource();
        source.Player.Add(new HeldPerk(perk, 1));
        source.Perks[perk] = new PerkEntryPointsRecord(perk, [new PerkEntryPointEffect(0, 0, entryPoint, function, 1, value, [])]);
        return source;
    }

    [Fact]
    public void GmstTimeScalesDriveMenuAndPlaybackDilation()
    {
        var settings = VatsPlaybackSettings.Read(ReaderWithTimescales());

        Assert.Equal(0.2, settings.MenuTimeScale, 5);
        Assert.Equal(0.35, settings.PlaybackTimeScale, 5);
        Assert.Equal(0.11, settings.TargetUpdateSeconds, 5);
        Assert.Equal(0.42, settings.ShotBurstSeconds, 5);
        Assert.Equal(0.42, settings.ShotIntervalSeconds, 5);
        Assert.Equal(1234, settings.MaxEngageDistance, 5);
        Assert.Equal(75.0, settings.CriticalThreshold, 5);
        Assert.True(settings.HasTimeScale);
        Assert.Equal(0.2, VatsTimeScale.Resolve(settings), 5);
    }

    [Fact]
    public void TimeScaleFallsBackToPlaybackSettingWhenMenuIsAbsent()
    {
        var settings = Settings(menu: 0.0, playback: 0.35);

        Assert.Equal(0.35, VatsTimeScale.Resolve(settings));
        Assert.True(settings.HasTimeScale);
    }

    [Fact]
    public void MissingGmstDegradesToNoSlowMotionAndDefaultCritCharge()
    {
        var settings = VatsPlaybackSettings.Read(new FakeRecordReader());

        Assert.Equal(0.0, settings.MenuTimeScale);
        Assert.Equal(0.0, settings.PlaybackTimeScale);
        Assert.False(settings.HasTimeScale);
        Assert.Equal(0.0, VatsTimeScale.Resolve(settings));
        Assert.Equal(VatsCritMeter.DefaultThreshold, settings.CriticalThreshold);
        Assert.Equal(0.0, settings.ShotIntervalSeconds);
        Assert.Equal(VatsCritMeter.DefaultMaxBanked, settings.MaxBankedCrits);
    }

    [Fact]
    public void UnreadableGmstValuesDegradeToDefaults()
    {
        var reader = new FakeRecordReader();
        Gmst(reader, "000001:Fallout4.esm", VatsPlaybackSettings.MenuTimeScaleSetting, "not a number");
        Gmst(reader, "000002:Fallout4.esm", VatsPlaybackSettings.CriticalChargeBaseSetting, "NaN");

        var settings = VatsPlaybackSettings.Read(reader);

        Assert.Equal(0.0, settings.MenuTimeScale);
        Assert.Equal(VatsCritMeter.DefaultThreshold, settings.CriticalThreshold);
    }

    [Fact]
    public void TimeScaleCapturesOnceAndRestoresExactlyOnce()
    {
        var scale = 1.0;
        var sets = new List<double>();
        var driver = new VatsTimeScale(() => scale, value => { scale = value; sets.Add(value); });
        var settings = Settings();

        driver.Apply(settings);
        driver.Apply(Settings(menu: 0.5));

        Assert.Equal(0.5, scale);
        Assert.True(driver.IsActive);

        driver.Restore();
        driver.Restore();

        Assert.Equal(1.0, scale);
        Assert.False(driver.IsActive);
        Assert.Equal([0.2, 0.5, 1.0], sets);
    }

    [Fact]
    public void TimeScaleRestoresCapturedNonUnitScale()
    {
        var scale = 2.5;
        var driver = new VatsTimeScale(() => scale, value => scale = value);

        driver.Apply(Settings());
        Assert.Equal(0.2, scale);

        driver.Restore();
        Assert.Equal(2.5, scale);
    }

    [Fact]
    public void TimeScaleWithNoGmstLeavesScaleUntouched()
    {
        var scale = 1.0;
        var calls = 0;
        var driver = new VatsTimeScale(() => scale, _ => calls++);

        driver.Apply(VatsPlaybackSettings.Read(new FakeRecordReader()));

        Assert.Equal(0, calls);
        Assert.Equal(1.0, scale);
    }

    [Fact]
    public void MultiShotQueueSpendsApPerShotAndRollsPerShot()
    {
        var sink = new Sink();
        var rolls = new Queue<double>([0.1, 0.99, 0.1]);
        var queue = new[]
        {
            new VatsQueued("t1", "p0", 20),
            new VatsQueued("t1", "p1", 15),
            new VatsQueued("t1", "p0", 20),
        };

        var shots = VatsExecution.Run(queue, Snapshot(), sink, rolls.Dequeue);

        Assert.Equal([VatsShotResult.Hit, VatsShotResult.Miss, VatsShotResult.Hit], shots.Select(s => s.Result).ToArray());
        Assert.Equal([50, 90, 50], shots.Select(s => s.Chance).ToArray());
        Assert.Equal(55, sink.Spent);
        Assert.Equal(3, sink.Consumed);
        Assert.Equal(2, sink.DamageCalls);
    }

    [Fact]
    public void SkippedShotSpendsNoApAndConsumesNoRound()
    {
        var sink = new Sink { RoundsOk = false };

        var shots = VatsExecution.Run([new VatsQueued("t1", "p0", 20)], Snapshot(), sink, () => 0.0);

        Assert.Equal(VatsShotResult.Skipped, shots[0].Result);
        Assert.Equal(0, sink.Spent);
        Assert.Equal(0, sink.Consumed);
        Assert.Equal(0, sink.DamageCalls);
    }

    [Fact]
    public void ArmedCriticalGuaranteesHitAndClearsAfterSpend()
    {
        var sink = new Sink { CriticalArmed = true };

        var shots = VatsExecution.Run([new VatsQueued("t1", "p0", 20), new VatsQueued("t1", "p0", 20)], Snapshot(), sink, () => 0.99);

        Assert.Equal([VatsShotResult.Hit, VatsShotResult.Miss], shots.Select(s => s.Result).ToArray());
        Assert.False(sink.CriticalArmed);
        Assert.Equal(40, sink.Spent);
        Assert.Equal(1, sink.DamageCalls);
    }

    [Fact]
    public void GmstCriticalChargeBanksAtScaledThreshold()
    {
        var settings = VatsPlaybackSettings.Read(ReaderWithTimescales());
        var meter = new VatsCritMeter(threshold: settings.CriticalThreshold, maxBanked: settings.MaxBankedCrits);

        Assert.Equal(0, meter.RecordHit(74.0));
        Assert.False(meter.HasCrit);
        Assert.Equal(1, meter.RecordHit(1.0));
        Assert.True(meter.HasCrit);
        Assert.Equal(1, meter.BankedCrits);
    }

    [Fact]
    public void ReconfiguredMeterBanksAndSpendsPerMasteredSettings()
    {
        var settings = Settings(baseCharge: 40, chargeMult: 1.0, banked: 2);
        var meter = new VatsCritMeter();
        meter.Reconfigure(settings.CriticalThreshold, settings.MaxBankedCrits);

        Assert.Equal(40.0, meter.Threshold);
        Assert.Equal(2, meter.MaxBanked);
        Assert.Equal(1, meter.RecordHit(40.0));
        Assert.Equal(1, meter.RecordHit(40.0));
        Assert.Equal(2, meter.BankedCrits);
        Assert.True(meter.TrySpendCrit());
        Assert.Equal(1, meter.BankedCrits);
        Assert.True(meter.TrySpendCrit());
        Assert.False(meter.TrySpendCrit());
    }

    [Fact]
    public void ReconfigureRescalesExistingChargeAgainstNewThreshold()
    {
        var meter = new VatsCritMeter();
        meter.RecordHit(60.0);

        meter.Reconfigure(50.0, 2);

        Assert.Equal(1, meter.BankedCrits);
        Assert.Equal(10.0, meter.ChargeIntoNext);
    }

    [Fact]
    public void PerkModifiersAdjustThresholdDamageAndBankCap()
    {
        var addCharge = VatsPlaybackSettings.Read(ReaderWithTimescales(), PerkSourceWith(VatsPerkEntryPoints.ModCriticalChargeAdd, 25f));
        Assert.Equal(100.0, addCharge.CriticalThreshold);
        var multDmg = VatsPlaybackSettings.Read(ReaderWithTimescales(), PerkSourceWith(VatsPerkEntryPoints.ModCriticalDamageMult, 1.5f, function: 3));
        Assert.Equal(150.0, VatsDamageCalculator.Compute(100.0, null, new VatsShotModifiers(IsCritical: true, CriticalMultiplier: multDmg.CriticalDamageMultiplier, BonusCriticalDamage: multDmg.BonusCriticalDamage)).FinalDamage);
        var addDmg = VatsPlaybackSettings.Read(ReaderWithTimescales(), PerkSourceWith(VatsPerkEntryPoints.ModCriticalDamageAdd, 25f));
        Assert.Equal(125.0, VatsDamageCalculator.Compute(100.0, null, new VatsShotModifiers(IsCritical: true, CriticalMultiplier: addDmg.CriticalDamageMultiplier, BonusCriticalDamage: addDmg.BonusCriticalDamage)).FinalDamage);
        Assert.Equal(3, VatsPlaybackSettings.Read(ReaderWithTimescales(), PerkSourceWith(VatsPerkEntryPoints.ModMaxBankedCritsAdd, 2f)).MaxBankedCrits);
        var none = VatsPlaybackSettings.Read(ReaderWithTimescales(), null);
        Assert.Equal((75.0, 1.0, 0.0, 1), (none.CriticalThreshold, none.CriticalDamageMultiplier, none.BonusCriticalDamage, none.MaxBankedCrits));
        var sanitized = Settings().Mastered(criticalDamageMultiplier: 0.5, bonusCriticalDamage: -10, maxBankedCrits: 99, criticalThreshold: double.NaN);
        Assert.Equal((1.0, 0.0, VatsCritMeter.AbsoluteMaxBanked, 50.0), (sanitized.CriticalDamageMultiplier, sanitized.BonusCriticalDamage, sanitized.MaxBankedCrits, sanitized.CriticalThreshold));
    }
}
}
