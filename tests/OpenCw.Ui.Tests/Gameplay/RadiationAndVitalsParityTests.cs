using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

internal sealed class RadiationTestArchetypeSchema : IArchetypeSchema
{
    public static readonly RadiationTestArchetypeSchema Instance = new();

    private static readonly (string Name, uint Value)[] Entries =
    [
        ("Value Modifier", 0u),
        ("Fortify", 5u),
        ("Cure Addiction", 28u),
        ("Stimpak", 31u),
        ("Peak Value Modifier", 34u),
    ];

    public IReadOnlyList<(string Name, uint Value)> Members(string signature, string path) =>
        signature == "MGEF" && path == "MGEF\\Archetype" ? Entries : [];
}

[Collection("PlayerHealth")]
public sealed class RadiationAndVitalsParityTests : IDisposable
{
    private const uint Detrimental = 0x00000004;
    private const uint HostileDetrimental = 0x00000005;
    private const string RadsAv = "000012:Test.esm";
    private const string RadResistExposureAv = "000072:Test.esm";
    private const string RadResistIngestionAv = "000073:Test.esm";
    private const string Rads = "000024:Test.esm";
    private const string RadsDetrimental = "00002A:Test.esm";
    private const string RadX = "000070:Test.esm";
    private const string FortifyIngest = "000071:Test.esm";

    private sealed class FixedEffects(params (string Id, MagicEffectInfo Info)[] entries) : IMagicEffectRecords
    {
        private readonly Dictionary<string, MagicEffectInfo> _map = entries.ToDictionary(e => e.Id, e => e.Info, StringComparer.OrdinalIgnoreCase);

        public MagicEffectInfo? Of(string effectKey) => _map.GetValueOrDefault(effectKey);

        public string Label(string effectKey) => effectKey;
    }

    public void Dispose()
    {
        MagicEffectArchetypes.Schema = null;
        RadiationSettings.Reset();
    }

    private static void LoadRule(float lethal = 2000, float curve = 1, float minimum = 0) =>
        Assert.True(RadiationSettings.Load(name => name == RadiationSettings.LethalRadsSetting ? lethal
            : name == RadiationSettings.HealthCurveSetting ? curve
            : name == RadiationSettings.HealthMinSetting ? minimum : (float?)null));

    private static IReadOnlyDictionary<string, byte[]> Json(string json) =>
        new Dictionary<string, byte[]> { [PlayerVitalsSave.SectionName] = Encoding.UTF8.GetBytes(json) };

    private static FakeRecordReader Reader()
    {
        MagicEffectArchetypes.Schema = RadiationTestArchetypeSchema.Instance;
        var reader = new FakeRecordReader();
        reader.Add(RadsAv, "AVIF", "Rads");
        reader.Add(RadResistExposureAv, "AVIF", "RadResistExposure");
        reader.Add(RadResistIngestionAv, "AVIF", "RadResistIngestion");
        Mgef(reader, Rads, 0, 0, RadsAv);
        Mgef(reader, RadsDetrimental, 0, Detrimental, RadsAv);
        Mgef(reader, RadX, 5, 0, RadResistExposureAv);
        Mgef(reader, FortifyIngest, 5, 0, RadResistIngestionAv);
        return reader;
    }

    private static void Mgef(FakeRecordReader reader, string key, uint archetype, uint flags, string avif)
    {
        var row = reader.Add(key, "MGEF");
        row.Scalars["MGEF\\Archetype"] = archetype.ToString(CultureInfo.InvariantCulture);
        row.Scalars["MGEF\\Flags"] = flags.ToString(CultureInfo.InvariantCulture);
        row.Links["AVIF"] = [avif];
    }

    private static ConsumableEffect Effect(string id, double magnitude, int duration = 0) =>
        new(id, magnitude, duration);

    [Fact]
    public void Radiation_fields_survive_a_save_and_load_and_old_saves_default()
    {
        LoadRule();
        var vitals = new PlayerVitals(200, 200, 90, 90);
        vitals.AddRads(1000);
        vitals.SetResistanceBase(TrackedActorValue.RadResistExposure, 40);
        vitals.AddBuff(TrackedActorValue.RadResistIngestion, 25, 90);
        var read = PlayerVitalsSave.Read(PlayerVitalsSave.Sections(vitals.Capture(), new PlayerLimbs()));
        var fresh = new PlayerVitals(200, 200, 90, 90);
        PlayerVitalsSave.Apply(read, fresh, new PlayerLimbs());
        Assert.Equal((1000d, 40d, 25d, 100d), (fresh.Rads, fresh.ResistancePercent(TrackedActorValue.RadResistExposure), fresh.ResistancePercent(TrackedActorValue.RadResistIngestion), fresh.EffectiveMaxHealth));
        var old = PlayerVitalsSave.Read(Json("""{"version":2,"baseMaxHealth":100,"baseMaxActionPoints":90,"health":80,"actionPoints":90,"rads":10,"heals":[],"buffs":[],"limbs":[]}"""));
        var legacy = new PlayerVitals(100, 100, 90, 90);
        PlayerVitalsSave.Apply(old, legacy, new PlayerLimbs());
        Assert.Equal((10d, 0d, 0d), (legacy.Rads, legacy.ResistancePercent(TrackedActorValue.RadResistExposure), legacy.ResistancePercent(TrackedActorValue.RadResistIngestion)));
    }

    [Fact]
    public void ChangeResistanceReturnsTrueWhenBaseChangesEvenWhileSaturatedByBuff()
    {
        var vitals = new PlayerVitals(100, 100, 90, 90);
        vitals.SetResistanceBase(TrackedActorValue.RadResistExposure, 10);
        vitals.AddBuff(TrackedActorValue.RadResistExposure, 100, 60);
        Assert.Equal(100, vitals.ResistancePercent(TrackedActorValue.RadResistExposure));
        Assert.True(vitals.ChangeResistance(TrackedActorValue.RadResistExposure, 20));
        vitals.Tick(61);
        Assert.Equal(30, vitals.ResistancePercent(TrackedActorValue.RadResistExposure));
        vitals.SetResistanceBase(TrackedActorValue.RadResistExposure, 100);
        Assert.False(vitals.ChangeResistance(TrackedActorValue.RadResistExposure, 10));
    }

    [Fact]
    public void Rebase_preserves_damage_against_the_radiated_ceiling()
    {
        LoadRule();
        var vitals = new PlayerVitals(200, 200, 90, 90);
        vitals.AddRads(1000);
        Assert.Equal(100, vitals.EffectiveMaxHealth);
        Assert.Equal(100, vitals.Health);
        vitals.AddHealth(-50);
        Assert.Equal(50, vitals.Health);
        vitals.Rebase(250, 90);
        Assert.Equal(125, vitals.EffectiveMaxHealth, 5);
        Assert.Equal(75, vitals.Health, 5);
        vitals.Rebase(150, 90);
        Assert.Equal(75, vitals.EffectiveMaxHealth, 5);
        Assert.Equal(25, vitals.Health, 5);
        vitals.AddRads(980);
        Assert.Equal(1.5, vitals.EffectiveMaxHealth, 5);
        Assert.Equal(1.5, vitals.Health, 5);
        vitals.Rebase(300, 90);
        Assert.Equal(3, vitals.EffectiveMaxHealth, 5);
        Assert.Equal(3, vitals.Health, 5);
    }

    [Fact]
    public void RadiationCapsEffectiveMaxHealthAndHealingRadsRestoresTheCeilingWithoutHealing()
    {
        LoadRule();
        var vitals = new PlayerVitals(200, 200, 90, 90);
        vitals.AddRads(1000);
        Assert.Equal(100, vitals.EffectiveMaxHealth);
        Assert.Equal(100, vitals.Health);
        Assert.Equal(0.5, vitals.RadiatedFraction, 9);
        vitals.AddHealth(50);
        Assert.Equal(100, vitals.Health);
        vitals.AddRads(-500);
        Assert.Equal(150, vitals.EffectiveMaxHealth);
        Assert.Equal(100, vitals.Health);
        vitals.AddHealth(80);
        Assert.Equal(150, vitals.Health);
    }

    [Theory]
    [InlineData(1f, 0f, 0.0, 200.0)]
    [InlineData(1f, 0f, 100.0, 160.0)]
    [InlineData(1f, 0f, 500.0, 0.0)]
    [InlineData(1f, 0f, 600.0, 0.0)]
    [InlineData(2f, 0f, 100.0, 128.0)]
    [InlineData(2f, 0.25f, 600.0, 50.0)]
    [InlineData(1f, 0.25f, 100.0, 170.0)]
    [InlineData(1f, 0.25f, 500.0, 50.0)]
    [InlineData(1f, 0.25f, 600.0, 20.0)]
    [InlineData(-1f, 0f, 500.0, 200.0)]
    public void RadsSetTheHealthLimit(float curve, float minimum, double rads, double limit)
    {
        LoadRule(500, curve, minimum);
        var vitals = new PlayerVitals(200, 200, 90, 90);

        vitals.AddRads(rads);

        Assert.Equal(limit, vitals.EffectiveMaxHealth, 4);
        Assert.Equal(limit, vitals.Health, 4);
        Assert.Equal(limit == 0, new PlayerVitalsTarget(vitals).IsDead);
    }

    [Fact]
    public void LoweringRadsGivesNoHealthBackAndHealingStopsAtTheLimit()
    {
        LoadRule(500);
        var vitals = new PlayerVitals(200, 200, 90, 90);
        vitals.AddHealth(-20);
        vitals.AddRads(100);
        Assert.Equal(160, vitals.Health, 4);
        vitals.AddRads(-100);
        Assert.Equal(200, vitals.EffectiveMaxHealth, 4);
        Assert.Equal(160, vitals.Health, 4);

        var hurt = new PlayerVitals(200, 150, 90, 90);
        hurt.AddRads(100);
        Assert.Equal(150, hurt.Health, 4);
        hurt.AddHealth(30);
        Assert.Equal(160, hurt.Health, 4);
    }

    [Fact]
    public void TemporaryHealthBuffsRideOnTopOfTheLimitAndPermanentOnesRaiseIt()
    {
        LoadRule(500);
        var buffed = new PlayerVitals(200, 200, 90, 90);
        buffed.AddBuff(TrackedActorValue.Health, 100, 60);
        buffed.AddRads(100);
        Assert.Equal(260, buffed.EffectiveMaxHealth, 4);

        var gifted = new PlayerVitals(200, 200, 90, 90);
        gifted.SetAbilities([new ActiveBuff("Health", 100, 0)]);
        gifted.AddRads(100);
        Assert.Equal(240, gifted.EffectiveMaxHealth, 4);
    }

    [Fact]
    public void ThePerkFiltersTheRadsThatSetTheLimit()
    {
        LoadRule(500);
        RadiationSettings.PerkRads = rads => rads * 0.5;
        var vitals = new PlayerVitals(200, 200, 90, 90);

        vitals.AddRads(200);

        Assert.Equal(200, vitals.Rads);
        Assert.Equal(160, vitals.EffectiveMaxHealth, 4);
    }

    [Theory]
    [InlineData(100, 0.1, 110)]
    [InlineData(150, 1.5, 160)]
    [InlineData(200, 0.5, 160)]
    [InlineData(100, -0.1, 90)]
    public void ThePerkChangesHealthByItsValuePerRadOnlyWhenRadsRise(double start, double perRad, double expected)
    {
        LoadRule(500);
        RadiationSettings.PerkHealthPerRad = () => perRad;
        var vitals = new PlayerVitals(200, start, 90, 90);

        vitals.AddRads(100);
        Assert.Equal(expected, vitals.Health, 4);

        vitals.AddRads(-50);
        Assert.Equal(expected, vitals.Health, 4);
    }

    [Fact]
    public void HealthForGainedRadsIsPaidOnceThePerkReads()
    {
        LoadRule(500);
        double? perRad = null;
        RadiationSettings.PerkHealthPerRad = () => perRad;
        var vitals = new PlayerVitals(200, 100, 90, 90);
        vitals.AddRads(100);
        vitals.Tick(0.1);
        Assert.Equal(100, vitals.Health, 4);
        perRad = 0.5;
        vitals.Tick(0.1);
        vitals.Tick(0.1);
        Assert.Equal(150, vitals.Health, 4);
    }

    [Fact]
    public void GodModeHoldsTheLethalRadiationLimitBackUntilItIsTurnedOff()
    {
        LoadRule(500);
        RadiationSettings.PerkHealthPerRad = () => 1;
        PlayerHealth.Detach();
        try
        {
            var vitals = PlayerHealth.Attach(200, 200, 90, 90)!;
            PlayerHealth.GodMode = true;
            vitals.AddRads(600);
            Assert.Equal(200, vitals.Health);
            Assert.Equal(200, vitals.EffectiveMaxHealth);

            PlayerHealth.GodMode = false;

            Assert.Equal(0, vitals.Health);
        }
        finally { PlayerHealth.Detach(); }
    }

    [Fact]
    public void ALivingSaveIsNotClampedToDeathBeforeItsAbilitiesLoad()
    {
        LoadRule(1000);
        ActiveBuff[] abilities = [new ActiveBuff("Health", 100, 0)];
        var saved = new PlayerVitals(100, 100, 90, 90);
        saved.SetAbilities(abilities);
        saved.AddBuff(TrackedActorValue.Health, -60, 600);
        saved.AddRads(500);
        Assert.Equal(40, saved.Health, 4);

        var loaded = new PlayerVitals(100, 100, 90, 90);
        loaded.Restore(saved.Capture());
        loaded.Tick(0.1);
        Assert.Equal(40, loaded.Health, 4);

        loaded.SetAbilities(abilities);

        Assert.Equal(40, loaded.Health, 4);
        Assert.Equal(40, loaded.EffectiveMaxHealth, 4);
        Assert.False(loaded.AwaitsAbilities);
    }

    [Fact]
    public void ALethallyIrradiatedSaveDiesOnceItsAbilitiesLoad()
    {
        var saved = new PlayerVitals(200, 200, 90, 90);
        saved.AddRads(600);
        LoadRule(500);
        var loaded = new PlayerVitals(200, 200, 90, 90);

        loaded.Restore(saved.Capture());

        Assert.Equal(200, loaded.Health);
        Assert.True(loaded.AwaitsAbilities);
        loaded.SetAbilities([]);
        Assert.Equal(0, loaded.Health);
    }

    [Theory]
    [InlineData(100, 160)]
    [InlineData(600, 0)]
    public void AnUnreadRadiationPerkHoldsTheLimitBackUntilItReads(double rads, double health)
    {
        LoadRule(500);
        var unread = true;
        RadiationSettings.PerkRadsUnread = () => unread;
        var vitals = new PlayerVitals(200, 200, 90, 90);
        vitals.AddRads(rads);
        vitals.Tick(0.1);
        Assert.Equal(200, vitals.Health, 4);
        Assert.Equal(200, vitals.EffectiveMaxHealth, 4);
        var changes = 0;
        vitals.Changed += () => changes++;

        unread = false;
        vitals.Tick(0.1);
        vitals.Tick(0.1);

        Assert.Equal(health, vitals.Health, 4);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void AnUnreadRadiationPerkThatLeavesNoRadsIsStillReadAgain()
    {
        LoadRule(500);
        var unread = true;
        RadiationSettings.PerkRads = rads => unread ? 0 : rads;
        RadiationSettings.PerkRadsUnread = () => unread;
        var vitals = new PlayerVitals(200, 200, 90, 90);
        vitals.AddRads(100);
        Assert.Equal(200, vitals.Health, 4);

        unread = false;
        vitals.Tick(0.1);

        Assert.Equal(160, vitals.Health, 4);
    }

    [Fact]
    public void AbilitiesThatLoadWhilePerksAreUnreadStillLeaveALethalLimitToApply()
    {
        var saved = new PlayerVitals(200, 200, 90, 90);
        saved.AddRads(600);
        LoadRule(500);
        var unread = true;
        RadiationSettings.PerkRadsUnread = () => unread;
        var loaded = new PlayerVitals(200, 200, 90, 90);
        loaded.Restore(saved.Capture());
        loaded.SetAbilities([]);
        Assert.Equal(200, loaded.Health, 4);

        unread = false;
        loaded.Tick(0.1);

        Assert.Equal(0, loaded.Health);
    }

    [Fact]
    public void HealingWhilePerksAreUnreadStopsAtTheLimitThatWasRead()
    {
        LoadRule(500);
        RadiationSettings.PerkRadsUnread = () => true;
        var vitals = new PlayerVitals(200, 50, 90, 90);
        vitals.AddRads(100);

        vitals.AddHealth(500);

        Assert.Equal(160, vitals.Health, 4);
    }

    [Fact]
    public void ASaveLoadedWhilePerksAreUnreadKeepsItsHealth()
    {
        var saved = new PlayerVitals(200, 200, 90, 90);
        saved.AddRads(100);
        LoadRule(500);
        RadiationSettings.PerkRadsUnread = () => true;
        var loaded = new PlayerVitals(200, 20, 90, 90);

        loaded.Restore(saved.Capture());

        Assert.Equal(200, loaded.Health, 4);
    }

    [Fact]
    public void AbilityHealthSurvivesALoadWhilePerksAreUnread()
    {
        ActiveBuff[] abilities = [new ActiveBuff("Health", 100, 0)];
        var saved = new PlayerVitals(200, 200, 90, 90);
        saved.SetAbilities(abilities);
        saved.AddHealth(100);
        saved.AddRads(100);
        LoadRule(500);
        RadiationSettings.PerkRadsUnread = () => true;
        var loaded = new PlayerVitals(200, 200, 90, 90);

        loaded.Restore(saved.Capture());
        loaded.SetAbilities(abilities);

        Assert.Equal(300, loaded.Health, 4);
    }

    [Fact]
    public void AFullyResistedHostileEffectIsNotAppliedUnresisted()
    {
        var records = new FixedEffects(("rads", new MagicEffectInfo(MagicEffectKind.ValueModifier, Detrimental, TrackedActorValue.Rads, ResistActorValue: "MagicResist")));
        var vitals = new PlayerVitals(200, 200, 90, 90);

        VitalsEffects.ApplyArriving(vitals, "spell", [new ConsumableEffect("rads", 10, 0)], records, _ => 100);

        Assert.Equal(0, vitals.Rads);
    }

    [Fact]
    public void DetachingThePlayerForgetsThatTheVitalsCurveWasRead()
    {
        PlayerHealth.Detach();
        try
        {
            Assert.False(PlayerHealth.HasVitalsCurve);
            PlayerHealth.VitalsCurve = PlayerVitalsCurve.Default;
            Assert.True(PlayerHealth.HasVitalsCurve);

            PlayerHealth.Detach();

            Assert.False(PlayerHealth.HasVitalsCurve);
        }
        finally { PlayerHealth.Detach(); }
    }

    [Theory]
    [InlineData(RadiationSettings.LethalRadsSetting)]
    [InlineData(RadiationSettings.HealthCurveSetting)]
    [InlineData(RadiationSettings.HealthMinSetting)]
    public void AMissingRadiationSettingLeavesHealthUncappedAndIsReported(string absent)
    {
        var missing = new List<string>();

        Assert.False(RadiationSettings.Load(name => name == absent ? null : 1f, missing));

        var vitals = new PlayerVitals(200, 200, 90, 90);
        vitals.AddRads(1000);
        Assert.Equal(absent, Assert.Single(missing));
        Assert.Equal(200, vitals.EffectiveMaxHealth);
        Assert.Equal(200, vitals.Health);
    }

    [Fact]
    public void Radiation_row_shows_the_fraction_of_max_health_removed_by_rads()
    {
        LoadRule();
        var vitals = new PlayerVitals(100, 100, 50, 50);
        vitals.AddRads(500);

        var model = new PlayerStatusModel(new LivePlayerStatus(vitals: vitals));

        Assert.Equal(0.25, model.RadiationFraction!.Value, 6);
        vitals.AddRads(-500);
        Assert.Null(new PlayerStatusModel(new LivePlayerStatus(vitals: vitals)).RadiationFraction);
    }

    [Fact]
    public void ExposureResistanceScalesIncomingRadsAndIngestionResistanceDoesNotReduceHealing()
    {
        var vitals = new PlayerVitals(200, 200, 90, 90);
        vitals.SetResistanceBase(TrackedActorValue.RadResistExposure, 50);
        vitals.SetResistanceBase(TrackedActorValue.RadResistIngestion, 100);
        var target = new PlayerVitalsTarget(vitals);
        Assert.True(target.Change(TrackedActorValue.Rads, -100));
        Assert.Equal(50, vitals.Rads);
        var records = new RecordMagicEffects(Reader());
        Assert.True(VitalsEffects.Apply(vitals, [Effect(RadsDetrimental, 10)], records));
        Assert.Equal(50, vitals.Rads);
        Assert.True(VitalsEffects.Apply(vitals, [Effect(Rads, 60, 5)], records));
        vitals.Tick(5);
        Assert.Equal(0, vitals.Rads);
    }

    [Fact]
    public void FortifyRadiationResistanceChemsBuffForTheirDuration()
    {
        var vitals = new PlayerVitals(100, 100, 90, 90);
        var records = new RecordMagicEffects(Reader());
        Assert.True(VitalsEffects.Apply(vitals, [Effect(RadX, 100, 180), Effect(FortifyIngest, 25, 60)], records));
        Assert.Equal((100, 25), (vitals.ResistancePercent(TrackedActorValue.RadResistExposure), vitals.ResistancePercent(TrackedActorValue.RadResistIngestion)));
        vitals.Tick(60);
        Assert.Equal((100, 0), (vitals.ResistancePercent(TrackedActorValue.RadResistExposure), vitals.ResistancePercent(TrackedActorValue.RadResistIngestion)));
        vitals.Tick(120);
        Assert.Equal(0, vitals.ResistancePercent(TrackedActorValue.RadResistExposure));
    }

    [Fact]
    public void AHazardRadiationTickAddsRadsThroughExposureResistanceAndCapsHealth()
    {
        LoadRule();
        var schedule = new HazardSchedule();
        var hazard = new HazardInfo(4f, 0f, 0.5f, 0, 16, null);
        schedule.Add(hazard);
        var vitals = new PlayerVitals(200, 200, 90, 40);
        vitals.SetResistanceBase(TrackedActorValue.RadResistExposure, 50);
        var tick = Assert.Single(schedule.Advance(2));
        var records = new FixedEffects(("rads", new MagicEffectInfo(MagicEffectKind.ValueModifier, HostileDetrimental, TrackedActorValue.Rads)));
        var plan = HazardDamage.Plan(hazard, tick.Count, [new ConsumableEffect("rads", 200, 0)], records);
        var spec = Assert.Single(plan.Specs);
        Assert.Equal(TrackedActorValue.Rads, spec.ActorValue);
        Assert.Equal(EffectKind.Damage, spec.Kind);
        Assert.Equal(1, HazardDamage.Apply(new EffectApplier(), new PlayerVitalsTarget(vitals), plan));
        Assert.Equal(200, vitals.Rads);
        Assert.Equal(180, vitals.EffectiveMaxHealth, 4);
        Assert.Equal(180, vitals.Health, 4);
    }

    [Fact]
    public void A_new_session_without_a_load_order_invalidates_the_cached_set_and_its_failure_backoff()
    {
        var fail = false;
        var reads = 0;
        var builtin = 10f;
        var session = new MovementReadSession<float>(
            builtin,
            () =>
            {
                reads++;
                if (fail) throw new InvalidOperationException("reader closed");
                return 120f;
            });
        Assert.Equal(120f, session.Current(true, 4, false));
        fail = true;
        Assert.Equal(builtin, session.Current(true, 5, false));
        Assert.Equal(1, session.RetryIn);
        Assert.Equal(builtin, session.Current(false, 6, false));
        Assert.Equal(MovementReadGate.Unread, session.Session);
        Assert.Equal(0, session.RetryIn);
        fail = false;
        Assert.Equal(120f, session.Current(true, 6, false));
        Assert.Equal(6, session.Session);
        Assert.Equal(3, reads);
    }
}
