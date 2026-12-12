using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Records;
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
        var vitals = new PlayerVitals(200, 200, 90, 90);
        vitals.AddRads(1000);
        vitals.SetResistanceBase(TrackedActorValue.RadResistExposure, 40);
        vitals.AddBuff(TrackedActorValue.RadResistIngestion, 25, 90);
        var read = PlayerVitalsSave.Read(PlayerVitalsSave.Sections(vitals.Capture(), new PlayerLimbs()));
        var fresh = new PlayerVitals(200, 200, 90, 90);
        PlayerVitalsSave.Apply(read, fresh, new PlayerLimbs());
        Assert.Equal((1000d, 40d, 25d, 170d), (fresh.Rads, fresh.ResistancePercent(TrackedActorValue.RadResistExposure), fresh.ResistancePercent(TrackedActorValue.RadResistIngestion), fresh.EffectiveMaxHealth));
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
        RadiationSettings.Reset();
        var vitals = new PlayerVitals(200, 200, 90, 90);
        vitals.AddRads(1000);
        Assert.Equal(170, vitals.EffectiveMaxHealth);
        Assert.Equal(170, vitals.Health);
        vitals.AddHealth(-70);
        Assert.Equal(100, vitals.Health);
        vitals.Rebase(250, 90);
        Assert.Equal(212.5, vitals.EffectiveMaxHealth, 6);
        Assert.Equal(142.5, vitals.Health, 6);
        vitals.Rebase(150, 90);
        Assert.Equal(127.5, vitals.EffectiveMaxHealth, 6);
        Assert.Equal(57.5, vitals.Health, 6);
        vitals.AddRads(9000);
        Assert.Equal(1.5, vitals.EffectiveMaxHealth, 6);
        Assert.Equal(1.5, vitals.Health, 6);
        vitals.Rebase(300, 90);
        Assert.Equal(3, vitals.EffectiveMaxHealth, 6);
        Assert.Equal(3, vitals.Health, 6);
    }

    [Fact]
    public void RadiationCapsEffectiveMaxHealthAndHealingRadsRestoresTheCeilingWithoutHealing()
    {
        var vitals = new PlayerVitals(200, 200, 90, 90);
        vitals.AddRads(1000);
        Assert.Equal(170, vitals.EffectiveMaxHealth);
        Assert.Equal(170, vitals.Health);
        Assert.Equal(0.15, vitals.RadiatedFraction, 9);
        vitals.AddHealth(50);
        Assert.Equal(170, vitals.Health);
        vitals.AddRads(-500);
        Assert.Equal(185, vitals.EffectiveMaxHealth);
        Assert.Equal(170, vitals.Health);
        vitals.AddHealth(50);
        Assert.Equal(185, vitals.Health);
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
        Assert.Equal(194, vitals.EffectiveMaxHealth);
        Assert.Equal(194, vitals.Health);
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
