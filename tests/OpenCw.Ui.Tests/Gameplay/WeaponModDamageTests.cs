using System.Collections.Generic;
using System.Linq;
using System;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services;
using OpenCommonwealth;
using Radicle.Interop;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using WeaponAnimTimings = OpenCommonwealth.Services.Combat.WeaponAnimTimings;
using Xunit;
using ConditionFunctions = Radicle.Interop.ConditionFunctions;
using OmodPropertyEntry = Radicle.Interop.OmodPropertyEntry;

namespace OpenCw.Ui.Tests;

[Collection("PlayerHealth")]
public sealed class LegendaryWeaponTests : IDisposable
{
    private const string HealthAv = "000010:Test.esm";
    private const string PoisonAv = "000011:Test.esm";
    private const string Bleed = "000020:Test.esm";
    private const string Poison = "000021:Test.esm";
    private const string Gated = "000022:Test.esm";
    private const string PerkEffect = "000023:Test.esm";
    private const string Ench = "000030:Test.esm";
    private const string PerkEnch = "000031:Test.esm";
    private const string Perk = "000040:Test.esm";
    private const string Instigating = "000050:Test.esm";
    private const string VsHumans = "000051:Test.esm";
    private const string Human = "000052:Test.esm";
    private const string WeaponAv = "000060:Test.esm";
    private const string Blast = "000070:Test.esm";
    private const string Bolt = "000071:Test.esm";

    public void Dispose()
    {
        MagicEffectArchetypes.Schema = null;
        RadiationSettings.Reset();
    }

    private static WeaponInfo Rifle() => new(new WeaponCore(9, "AMMO1", 30, 20, 100, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(5, 1, 30) { ReloadSpeed = 1 }), new WeaponLinks(null, null, null));

    private static OmodPropertyEntry Value(byte type, byte fn, ushort prop, float value) =>
        new(type, fn, prop, type == 1 ? BitConverter.SingleToUInt32Bits(value) : 0, 0, 0f, null);

    private static OmodPropertyEntry Link(byte fn, ushort prop, string form, float amount = 0, byte type = 4) =>
        new(type, fn, prop, 0, type == 6 ? BitConverter.SingleToUInt32Bits(amount) : 0, 0f, FakeRecordReader.Key(form));

    private sealed class Mods : IObjectModRecords
    {
        public IReadOnlyList<OmodPropertyEntry>? Properties(string modKey) =>
            modKey == "CONVERT" ? [Link(0, WeaponProperty.Ammo, "000002:Test.esm")] : [];

        public double? AmmoDamage(string ammoKey) => 40;
    }

    [Fact]
    public void WeaponPropertiesChangeFireRateReloadApCostAmmoAndEffects()
    {
        var modded = ObjectModMath.Apply(Rifle(), [
            Value(1, 1, WeaponProperty.Speed, 1f),
            Value(1, 1, WeaponProperty.ReloadSpeed, 0.25f),
            Value(1, 1, WeaponProperty.AttackActionPointCost, -0.5f),
            Link(0, WeaponProperty.OverrideProjectile, Bolt),
            Link(2, WeaponProperty.Enchantments, Ench),
            Link(2, WeaponProperty.Keywords, Instigating),
            Link(2, WeaponProperty.ActorValues, WeaponAv, 50, type: 6),
        ]);
        Assert.Equal(2, modded.Speed);
        Assert.Equal(0.25, modded.Scaled(modded.FireSeconds));
        Assert.Equal(0.8, modded.ReloadDurationSeconds, 6);
        Assert.Equal(15, modded.ActionPointCost);
        Assert.Equal(Bolt, modded.ProjectileKey, ignoreCase: true);
        Assert.Single(modded.Links.Enchantments);
        Assert.Single(modded.Links.Keywords);
        Assert.Equal(50, modded.Links.ActorValues[0].Amount);
    }

    [Fact]
    public void AnAmmoConversionRefundsTheClipAndLoadsTheNewAmmo()
    {
        var store = new PlayerItems();
        store.Add("W", ItemState.Plain, 1);
        store.Add("AMMO1", 5);
        var controller = new WeaponController(store, mods: new Mods());
        controller.Equip("W", Rifle(), clip: 10);
        store.Transform("W", ItemState.Plain, new ItemState(["CONVERT"]));
        controller.SyncHeld();
        Assert.Equal("000002:Test.esm", controller.Weapon!.AmmoKey, ignoreCase: true);
        Assert.Equal(40, controller.Weapon.AmmoDamage);
        Assert.Equal(0, controller.Clip);
        Assert.Equal(15, store.CountOf("AMMO1"));
    }

    [Fact]
    public void RecordTimingsFollowTheHeldWeaponsSpeed()
    {
        var timings = WeaponAnimTimings.Of(Rifle(), 1.0, null);
        var faster = ObjectModMath.Apply(Rifle(), [Value(1, 1, WeaponProperty.Speed, 1f)]);
        var held = timings.For(faster);
        Assert.Equal(1, held.ReloadSeconds, 6);
        Assert.Equal(0.5, held.Markers.MagInSeconds);
    }

    private static FakeRecordReader Records()
    {
        MagicEffectArchetypes.Schema = RadiationTestArchetypeSchema.Instance;
        var reader = new FakeRecordReader();
        reader.Add(HealthAv, "AVIF", "Health");
        reader.Add(PoisonAv, "AVIF", "PoisonResist");
        Mgef(reader, Bleed);
        Mgef(reader, Poison).Scalars["MGEF\\ResistValue"] = PoisonAv;
        var gated = Mgef(reader, Gated);
        gated.Conditions = 1;
        gated.Rows = [new RecordCondition(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), ConditionFunctions.Id("HasKeyword")!.Value, 0, 0, 0, 0, 0, 0, null, null), null, FakeRecordReader.Key(Human), null, null)];
        reader.Add(PerkEffect, "MGEF").Scalars["MGEF\\PerkToApply"] = Perk;
        reader.Add(Ench, "ENCH").Effects = [new(Bleed, 5, 5, false), new(Poison, 3, 10, false), new(Gated, 100, 5, false)];
        reader.Add(PerkEnch, "ENCH").Effects = [new(PerkEffect, 0, 0, false)];
        reader.Add(Perk, "PERK").PerkEntries = new PerkEntryPointsRecord(FakeRecordReader.Key(Perk), [
            new PerkEntryPointEffect(0, 1, PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.MultiplyValue, 1, 2f, [
                new(0, [Condition("WornHasKeyword", Instigating)]),
                new(2, [Condition("GetHealthPercentage", null)]),
            ]),
            new PerkEntryPointEffect(0, 2, PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.MultiplyOnePlusActorValueMult, 2, null, [
                new(0, [Condition("WornHasKeyword", VsHumans)]),
                new(2, [Condition("HasKeyword", Human)]),
            ], ActorValue: new PerkActorValue(FakeRecordReader.Key(WeaponAv), 0.01f)),
        ]);
        return reader;
    }

    private static FakeRecord Mgef(FakeRecordReader reader, string id)
    {
        var record = reader.Add(id, "MGEF", "mg_" + id);
        record.Scalars["MGEF\\Archetype"] = "0";
        record.Scalars["MGEF\\Flags"] = "5";
        record.Links["AVIF"] = [HealthAv];
        record.Conditions = 0;
        record.Rows = [];
        return record;
    }

    private static RecipeCondition Condition(string function, string? keyword) =>
        new(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), ConditionFunctions.Id(function)!.Value, 0, 0, 0, 0, 0, 0, null, null), null,
            keyword is null ? null : FakeRecordReader.Key(keyword), null, null);

    private sealed class TypedRecorder : IEffectTarget
    {
        public Dictionary<DamageType, double> Taken { get; } = [];

        public double Untyped { get; private set; }

        public bool IsDead => false;

        public bool Tracks(TrackedActorValue actorValue) => actorValue == TrackedActorValue.Health;

        public bool Change(TrackedActorValue actorValue, double amount) => Change(actorValue, amount, null);

        public bool Change(TrackedActorValue actorValue, double amount, DamageType? type)
        {
            if (type is { } typed) Taken[typed] = Taken.GetValueOrDefault(typed) - amount;
            else Untyped -= amount;
            return true;
        }
    }

    [Fact]
    public void OnHitEnchantmentsLeaveResistanceToATargetThatMitigatesItself()
    {
        var reader = Records();
        reader.Add(PoisonAv, "AVIF", "PoisonResist");
        var applier = new EffectApplier();
        var target = new TypedRecorder();
        WeaponHitEffects.ApplyOnHit(applier, target, reader, [Ench], null);
        applier.Tick(20);
        Assert.Equal(3 * 10, target.Taken[DamageType.Poison], 3);
        Assert.Equal(5 * 5, target.Untyped, 3);
    }

    [Theory]
    [InlineData(20.0)]
    [InlineData(1.0)]
    [InlineData(0.5)]
    public void OnHitEnchantmentsResistThePlayerOnceByMagnitudeHoweverTimeIsSliced(double step)
    {
        var reader = Records();
        reader.Add(PoisonAv, "AVIF", "PoisonResist");
        var vitals = new PlayerVitals(1000, 1000, 100, 100);
        var worn = new DamageResistanceProfile(Ballistic: 10, Poison: 10);
        var settings = TestResistance.Every(TestResistance.Rule());
        var applier = new EffectApplier();
        WeaponHitEffects.ApplyOnHit(applier, new PlayerVitalsTarget(vitals, () => worn, () => settings), reader, [Ench], null);
        for (var elapsed = 0.0; elapsed < 20; elapsed += step) vitals.Tick(step);
        Assert.Equal(1000 - (5 * 5) - (10 * DamageResistanceCurve.Mitigate(3, DamageType.Poison, worn, settings)), vitals.Health, 3);
    }

    [Fact]
    public void TimedDoseOnThePlayerOutlivesASaveAndLoad()
    {
        var reader = Records();
        reader.Add(PoisonAv, "AVIF", "PoisonResist");
        var vitals = new PlayerVitals(1000, 1000, 100, 100);
        var applier = new EffectApplier();
        Assert.True(WeaponHitEffects.ApplyOnHit(applier, new PlayerVitalsTarget(vitals), reader, [Ench], null));
        vitals.Tick(1);
        var loaded = new PlayerVitals(1000, 1000, 100, 100);
        loaded.Restore(PlayerVitalsSave.Read(PlayerVitalsSave.Sections(vitals.Capture(), new PlayerLimbs()))!.Vitals!);
        applier.Clear();
        loaded.Tick(20);
        Assert.Equal(1000 - (5 * 5) - (3 * 10), loaded.Health, 3);
        Assert.Equal(0, loaded.PendingDamage, 3);
    }

    [Fact]
    public void TimedActionPointDrainOnThePlayerOutlivesASaveAndLoad()
    {
        var vitals = new PlayerVitals(1000, 1000, 100, 100);
        Assert.True(VitalsEffects.ApplyHostile(vitals, "active:drain", [new ConsumableEffect("DRAIN", 3, 10, ConditionsMet: true)], new ActionPointEffect()));
        vitals.Tick(4);
        var loaded = new PlayerVitals(1000, 1000, 100, 100);
        loaded.Restore(PlayerVitalsSave.Read(PlayerVitalsSave.Sections(vitals.Capture(), new PlayerLimbs()))!.Vitals!);
        loaded.Tick(20);
        Assert.Equal(100 - (3 * 10), loaded.ActionPoints, 3);
        Assert.Equal(1000, loaded.Health, 3);
    }

    private sealed class ActionPointEffect : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) =>
            new(MagicEffectKind.ValueModifier, VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag, TrackedActorValue.ActionPoints);
    }

    [Fact]
    public void TimedRadiationDoseOnThePlayerKeepsExposureResistanceInTheSavedQueue()
    {
        const string radsAv = "000012:Test.esm";
        const string radHit = "000024:Test.esm";
        const string radEnch = "000032:Test.esm";
        var reader = Records();
        reader.Add(radsAv, "AVIF", "Rads");
        Mgef(reader, radHit).Links["AVIF"] = [radsAv];
        reader.Add(radEnch, "ENCH").Effects = [new(radHit, 4, 5, false)];
        var vitals = new PlayerVitals(1000, 1000, 100, 100);
        vitals.SetResistanceBase(TrackedActorValue.RadResistExposure, 50);
        Assert.False(WeaponHitEffects.ApplyOnHit(new EffectApplier(), new PlayerVitalsTarget(vitals), reader, [radEnch], null));
        vitals.Tick(5);
        Assert.Equal(4 * 5 * 0.5, vitals.Rads, 3);
    }

    [Theory]
    [InlineData(1000.0, true)]
    [InlineData(500.0, false)]
    public void InstantRadiationReachesThePlayerOnlyWhenItTakesHealth(double health, bool expected)
    {
        const string radsAv = "000012:Test.esm";
        const string radHit = "000024:Test.esm";
        const string radEnch = "000032:Test.esm";
        var reader = Records();
        reader.Add(radsAv, "AVIF", "Rads");
        Mgef(reader, radHit).Links["AVIF"] = [radsAv];
        reader.Add(radEnch, "ENCH").Effects = [new(radHit, 20, 0, false)];
        Assert.True(RadiationSettings.Load(name => name == RadiationSettings.LethalRadsSetting ? 1000f
            : name == RadiationSettings.HealthCurveSetting ? 1f
            : name == RadiationSettings.HealthMinSetting ? 0f : (float?)null));
        var vitals = new PlayerVitals(1000, health, 100, 100);
        Assert.Equal(expected, WeaponHitEffects.ApplyOnHit(new EffectApplier(), new PlayerVitalsTarget(vitals), reader, [radEnch], null));
        Assert.Equal(20, vitals.Rads, 3);
    }

    [Theory]
    [InlineData(ActorProtection.None, true)]
    [InlineData(ActorProtection.Essential, true)]
    [InlineData(ActorProtection.Invulnerable, false)]
    public void TimedEffectsStayScheduledOnActorsThatCannotTakeThem(ActorProtection protection, bool takes)
    {
        var state = new ActorState(1, null) { Protection = protection };
        Assert.False(state.TakesDamage);
        state.SetHealth(1000);
        var applier = new EffectApplier();
        Assert.True(WeaponHitEffects.ApplyOnHit(applier, new ActorStateTarget(state), Records(), [Ench], (_, amount) => amount));
        Assert.Equal(takes, state.TakesDamage);
        applier.Tick(20);
        Assert.Equal(takes, state.Health < 1000);
    }

    [Theory]
    [InlineData(0u, true)]
    [InlineData(5u, true)]
    [InlineData(0u, false)]
    [InlineData(5u, false)]
    public void OnHitEffectsReportWhetherTheyReachedTheTarget(uint duration, bool met)
    {
        const string single = "000033:Test.esm";
        var reader = Records();
        reader.Add(single, "ENCH").Effects = [new(Bleed, 5, duration, false)];
        if (!met) reader.Records[Bleed].Conditions = 1;
        var vitals = new PlayerVitals(1000, 1000, 100, 100);
        var state = new ActorState(1, null);
        state.SetHealth(1000);
        Assert.Equal(met, WeaponHitEffects.ApplyOnHit(new EffectApplier(), new PlayerVitalsTarget(vitals), reader, [single], null));
        Assert.Equal(met, WeaponHitEffects.ApplyOnHit(new EffectApplier(), new ActorStateTarget(state), reader, [single], (_, amount) => amount));
    }

    [Theory]
    [InlineData("PoisonResist", DamageType.Poison)]
    [InlineData("DamageResist", DamageType.Ballistic)]
    public void OnHitEnchantmentsDamageOverTimeAndRespectResistanceAndConditions(string resist, DamageType mitigatedAs)
    {
        var state = new ActorState(1, null);
        state.SetHealth(1000);
        var applier = new EffectApplier();
        var reader = Records();
        reader.Add(PoisonAv, "AVIF", resist);
        var mitigated = new List<DamageType>();
        var active = new ActiveMagicEffects();
        var victim = new ConditionSubject("Victim", active) { HasKeyword = (_, _) => false };
        HitEffects.Apply(applier, reader, Ench, [[], [], []], new HitEffect(new ActorStateTarget(state), "Attacker", victim)
        {
            Mitigate = (type, amount) => { mitigated.Add(type); return amount / 3; },
        });
        Assert.Equal([mitigatedAs], mitigated);
        Assert.Equal(2, applier.Active);
        Assert.Equal([Bleed, Poison], active.Capture().Select(row => row.Effect));
        Assert.All(active.Capture(), row => Assert.Equal("Attacker", row.Caster));
        applier.Tick(20);
        Assert.Equal(1000 - (5 * 5) - (1 * 10), state.Health!.Value, 3);
    }

    [Fact]
    public void ADirectOnHitEffectOnThePlayerResistsOnceByMagnitude()
    {
        var worn = new DamageResistanceProfile(Ballistic: 10, Poison: 10);
        var settings = TestResistance.Every(TestResistance.Rule());
        var vitals = new PlayerVitals(1000, 1000, 100, 100);
        var applier = new EffectApplier();
        var victim = new ConditionSubject("Victim") { HasKeyword = (_, _) => false };
        HitEffects.Apply(applier, Records(), Ench, [[], [], []], new HitEffect(new PlayerVitalsTarget(vitals, () => worn, () => settings), "Attacker", victim));
        applier.Tick(20);
        Assert.Equal(1000 - (5 * 5) - (10 * DamageResistanceCurve.Mitigate(3, DamageType.Poison, worn, settings)), vitals.Health, 3);
    }

    [Fact]
    public void ACallersMitigationReplacesTheArmorOfThePlayerTarget()
    {
        var worn = new DamageResistanceProfile(Ballistic: 10, Poison: 10);
        var settings = TestResistance.Every(TestResistance.Rule());
        var vitals = new PlayerVitals(1000, 1000, 100, 100);
        var applier = new EffectApplier();
        var victim = new ConditionSubject("Victim") { HasKeyword = (_, _) => false };
        HitEffects.Apply(applier, Records(), Ench, [[], [], []], new HitEffect(new PlayerVitalsTarget(vitals, () => worn, () => settings), "Attacker", victim)
        {
            Mitigate = (_, amount) => amount / 3,
        });
        applier.Tick(20);
        Assert.Equal(1000 - (5 * 5) - (1 * 10), vitals.Health, 3);
    }

    [Fact]
    public void AnOnHitEffectOnAnotherActorValueDamagesThatValue()
    {
        const string SpeedAv = "000012:Test.esm";
        const string Slow = "000024:Test.esm";
        var reader = Records();
        reader.Add(SpeedAv, "AVIF", "SpeedMult");
        Mgef(reader, Slow).Links["AVIF"] = [SpeedAv];
        reader.Add(Ench, "ENCH").Effects = [new(Slow, 4, 5, false)];
        var damaged = new List<(string, string, double)>();
        var state = new ActorState(1, null);
        state.SetHealth(1000);
        var applier = new EffectApplier();
        HitEffects.Apply(applier, reader, Ench, [[]], new HitEffect(new ActorStateTarget(state), "Attacker", new ConditionSubject("Victim"))
        {
            DamageActorValue = (who, value, amount) => damaged.Add((who, value, amount)),
        });
        Assert.Equal([("Victim", SpeedAv, 20.0)], damaged);
        Assert.Equal(0, applier.Active);
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 2)]
    public void AnOnHitEffectFollowsTheVictimCondition(bool human, int applied)
    {
        var state = new ActorState(1, null);
        state.SetHealth(1000);
        var applier = new EffectApplier();
        var victim = new ConditionSubject("Victim") { HasKeyword = (_, keyword) => human && keyword == FakeRecordReader.Key(Human) };
        HitEffects.Apply(applier, Records(), Ench, [[], [], []], new HitEffect(new ActorStateTarget(state), "Attacker", victim));
        Assert.Equal(applied, applier.Active);
    }

    [Theory]
    [InlineData(Instigating, 1.0, false, 2.0)]
    [InlineData(Instigating, 0.9, false, 1.0)]
    [InlineData(VsHumans, 0.9, true, 1.5)]
    [InlineData(VsHumans, 0.9, false, 1.0)]
    public void LegendaryPerkEnchantmentsScaleDamage(string legendary, double targetHealth, bool human, double expected)
    {
        var weapon = ObjectModMath.Apply(Rifle(), [
            Link(2, WeaponProperty.Enchantments, PerkEnch),
            Link(2, WeaponProperty.Keywords, legendary),
            Link(2, WeaponProperty.ActorValues, WeaponAv, 50, type: 6),
        ]);
        var target = new HitSubject(targetHealth, () => human ? [FakeRecordReader.Key(Human)] : []);
        var multiplier = WeaponHitEffects.DamageMultiplier(Records(), weapon, new HitSubject(1, () => null), target);
        Assert.Equal(expected, multiplier, 6);
    }

    [Fact]
    public void LegendaryMultiplierReachesTypedOnlyDamage()
    {
        var modded = ObjectModMath.Apply(Rifle(), [Link(2, WeaponProperty.Enchantments, PerkEnch), Link(2, WeaponProperty.Keywords, Instigating)]);
        var weapon = modded with
        {
            Core = modded.Core with { BaseDamage = 0 },
            Timing = modded.Timing with { Performance = modded.Timing.Performance with { AmmoDamage = 0 } },
            Typed = [new WeaponTypedDamage("energy", 18)],
        };
        Assert.Equal(2, WeaponHitEffects.DamageMultiplier(Records(), weapon, new HitSubject(1, () => null), new HitSubject(1, () => [])), 6);
        var attack = new WeaponAttack { WeaponKey = "w", Damage = 10, AmmoDamage = 5, Typed = weapon.Typed }.Multiplied(2);
        Assert.Equal(66, attack.TotalDamage, 6);
        Assert.Equal(36, attack.Typed[0].Amount, 6);
    }

    [Theory]
    [InlineData(true, 30.0)]
    [InlineData(false, 100.0)]
    public void AGrantedPerkLowersDamageFromTheAttackerItNames(bool human, double taken)
    {
        var reader = Records();
        reader.Add(Perk, "PERK").PerkEntries = new PerkEntryPointsRecord(FakeRecordReader.Key(Perk), [
            new PerkEntryPointEffect(0, 1, PerkEntryPointEvaluator.ModIncomingDamage, PerkEntryPointEvaluator.MultiplyValue, 1, 0.3f,
                [new(PerkEntryPointEvaluator.RunOnTarget, [Condition("HasKeyword", Human)])]),
        ]);
        var attacker = new HitSubject(1, () => human ? [FakeRecordReader.Key(Human)] : []);
        var owner = WeaponHitEffects.Facts(new HitSubject(1, () => []));
        var perks = ActiveSpellEffects.GrantedPerks(reader, [PerkEffect]);
        Assert.Equal(taken, WeaponHitEffects.IncomingDamage(reader, perks, 100, owner, attacker), 4);
    }

    [Fact]
    public void AnIncomingDamagePerkReadsTheOwnersStatByItsEditorId()
    {
        const string stat = "000099:Test.esm";
        var reader = Records();
        reader.Add(stat, "AVIF", "Toughness");
        reader.Add(Perk, "PERK").PerkEntries = new PerkEntryPointsRecord(FakeRecordReader.Key(Perk), [
            new PerkEntryPointEffect(0, 1, PerkEntryPointEvaluator.ModIncomingDamage, PerkEntryPointEvaluator.MultiplyOnePlusActorValueMult, 2, null, [],
                ActorValue: new PerkActorValue(FakeRecordReader.Key(stat), -0.01f)),
        ]);
        var owner = WeaponHitEffects.Facts(new HitSubject(1, () => []));
        var perks = ActiveSpellEffects.GrantedPerks(reader, [PerkEffect]);

        Assert.Equal(50, WeaponHitEffects.IncomingDamage(reader, perks, 100, owner, new HitSubject(1, () => []),
            name => name == "Toughness" ? 50 : null), 4);
    }

    [Theory]
    [InlineData("10", Blast)]
    [InlineData("8", null)]
    public void OnlyProjectilesFlaggedExplosiveDetonateOnImpact(string flags, string? expected)
    {
        var reader = new FakeRecordReader();
        var projectile = reader.Add(Bolt, "PROJ");
        foreach (var field in new[] { "Speed", "Gravity", "Range", "Lifetime", "Force", "CollisionRadius", "ExplosionProximity", "ExplosionTimer", "Type" })
            projectile.Scalars["PROJ\\" + field] = "1";
        projectile.Scalars["PROJ\\Flags"] = flags;
        projectile.Scalars["PROJ\\ExplosionType"] = Blast;
        Assert.Equal(expected, WeaponHitEffects.ImpactExplosion(reader, Bolt));
        var ammo = reader.Add("000072:Test.esm", "AMMO");
        ammo.Scalars["AMMO\\Projectile"] = Bolt;
        var fields = new Dictionary<string, string> { ["WEAP\\Ammo"] = "000072:Test.esm" };
        var launcher = WeaponInfo.Read(p => fields.GetValueOrDefault(p), p => fields.GetValueOrDefault(p), _ => 0);
        Assert.Null(launcher.ProjectileKey);
        Assert.Equal(expected, WeaponHitEffects.ImpactExplosion(reader, launcher));
    }
}

public sealed class WeaponDamageChannelTests
{
    private static OmodPropertyEntry TypedRow(byte function, uint damageType, float amount) =>
        new((byte)OmodValueType.FormFloat, function, WeaponDamageChannels.DamageTypeValuesProperty, 0u, System.BitConverter.SingleToUInt32Bits(amount), 0f, new FormKey("Test.esm", damageType));

    private static WeaponInfo Gun(IReadOnlyDictionary<string, string> fields) =>
        WeaponInfo.Read(p => fields.GetValueOrDefault(p), p => fields.GetValueOrDefault(p), _ => 0);

    private static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        reader.Add("000010:Test.esm", "AVIF", DamageResistanceProfile.EnergyValue);
        reader.Add("000011:Test.esm", "AVIF", DamageResistanceProfile.RadiationExposureValue);
        reader.Add("000001:Test.esm", "DMGT", "dtEnergy").Scalars["DMGT\\ActorValue"] = "000010:Test.esm";
        reader.Add("000002:Test.esm", "DMGT", "dtRadiationExposure").Scalars["DMGT\\ActorValue"] = "000011:Test.esm";
        var weapon = reader.Add("000100:Test.esm", "WEAP", "laser");
        weapon.Lists["WEAP\\DamageType"] = ["000001:Test.esm"];
        weapon.Lists["WEAP\\DamageAmount"] = ["24"];
        return reader;
    }

    [Fact]
    public void WeaponDamageRowsAndOmodRowsBecomeResistanceChannels()
    {
        var reader = Reader();
        var info = Gun(new Dictionary<string, string> { ["WEAP\\AnimationType"] = "9", ["WEAP\\BaseDamage"] = "6" })
            with { Typed = WeaponDamageChannels.Read(reader, "000100:Test.esm") };
        Assert.Equal(24, info.TypedDamage, 3);

        var modded = WeaponDamageChannels.Modded(info, [TypedRow(1, 1, 0.5f), TypedRow(2, 2, 10f)]);
        var channels = WeaponDamageChannels.Of(info.BaseDamage, modded.Typed, WeaponDamageChannels.Types(reader))!;

        Assert.Equal(6, channels.Single(c => c.Type == DamageType.Ballistic).Amount, 3);
        Assert.Equal(36, channels.Single(c => c.Type == DamageType.Energy).Amount, 3);
        Assert.Equal(10, channels.Single(c => c.Type == DamageType.Radiation).Amount, 3);
    }

    [Fact]
    public void AModThatZeroesTheOnlyTypedChannelLeavesAnExplicitBallisticAttack()
    {
        var reader = Reader();
        var info = Gun(new Dictionary<string, string> { ["WEAP\\AnimationType"] = "9", ["WEAP\\BaseDamage"] = "6" })
            with { Typed = WeaponDamageChannels.Read(reader, "000100:Test.esm") };

        var modded = WeaponDamageChannels.Modded(info, [TypedRow(0, 1, 0f)]);
        var channels = WeaponDamageChannels.Of(info.BaseDamage, modded.Typed, WeaponDamageChannels.Types(reader));

        Assert.Equal(new TypedDamageChannel(DamageType.Ballistic, 6), Assert.Single(channels!));
        Assert.Equal(new TypedDamageChannel(DamageType.Ballistic, 6), Assert.Single(WeaponDamageChannels.Of(6, [], WeaponDamageChannels.Types(reader))!));
    }

    [Fact]
    public void WeaponDamagePerksScaleEveryDamageChannel()
    {
        var perk = new FormKey("Test.esm", 0x500);
        var record = new PerkEntryPointsRecord(perk, [new PerkEntryPointEffect(0, 0, PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.MultiplyValue, (byte)1, 1.5f, [])]);
        var store = new PlayerItems();
        store.Add("AMMO1", 10);
        var controller = new WeaponController(store)
        {
            Perks = new PerkEntryPointEvaluator(_ => [new HeldPerk(perk, 1)], _ => record, (_, _) => true),
        };
        var info = new WeaponInfo(new WeaponCore(9, "AMMO1", 6, 6, 0, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(4, 0, 0), WeaponTimingFlags.None), new WeaponLinks(null, null, null))
            { Typed = [new WeaponTypedDamage("000001:Test.esm", 24)] };
        Assert.True(controller.Equip("000100:Test.esm", info, clip: 6));
        controller.Draw();

        var attacks = new List<WeaponAttack>();
        controller.Attacked += attacks.Add;
        controller.Fire();

        var attack = Assert.Single(attacks);
        Assert.Equal(9, attack.Damage, 3);
        Assert.Equal(6, attack.AmmoDamage, 3);
        Assert.Equal(36, Assert.Single(attack.Typed).Amount, 3);
    }

    [Fact]
    public void AMultiplyRowOnAChannelTheWeaponLacksLeavesTheOtherChannelsAlone()
    {
        var reader = Reader();
        var info = Gun(new Dictionary<string, string> { ["WEAP\\AnimationType"] = "9", ["WEAP\\BaseDamage"] = "6" })
            with { Typed = WeaponDamageChannels.Read(reader, "000100:Test.esm") };

        var modded = WeaponDamageChannels.Modded(info, [TypedRow(1, 2, 0.5f)]);

        var energy = Assert.Single(modded.Typed);
        Assert.Equal("000001:Test.esm", energy.TypeKey);
        Assert.Equal(24, energy.Amount, 3);
    }

    [Fact]
    public void DamageTypeResistLinkOnTheRecordWinsOverItsEditorId()
    {
        var reader = new FakeRecordReader();
        reader.Add("000010:Test.esm", "AVIF", "EnergyResist");
        reader.Add("000011:Test.esm", "AVIF", "FireResist");
        reader.Add("000001:Test.esm", "DMGT", "modPlasmaBurn").Scalars["DMGT\\ActorValue"] = "000010:Test.esm";
        reader.Add("000002:Test.esm", "DMGT", "dtPoison").Scalars["DMGT\\ActorValue"] = "000011:Test.esm";

        var types = WeaponDamageChannels.Types(reader);

        Assert.Equal(DamageType.Energy, types["000001:Test.esm"]);
        Assert.Equal(DamageType.Fire, types["000002:Test.esm"]);
    }

    [Fact]
    public void TypedDamageCountsTowardAttackTotal()
    {
        var store = new PlayerItems();
        var controller = new WeaponController(store);
        var info = Gun(new Dictionary<string, string> { ["WEAP\\AnimationType"] = "1", ["WEAP\\BaseDamage"] = "0", ["WEAP\\Speed"] = "1" })
            with { Typed = [new WeaponTypedDamage("000001:Test.esm", 18)] };
        Assert.True(controller.Equip("000100:Test.esm", info));
        controller.Draw();
        controller.Update(5);

        var attacks = new List<WeaponAttack>();
        controller.Attacked += attacks.Add;
        controller.Fire();

        Assert.Equal(18, Assert.Single(attacks).TotalDamage, 3);
    }

    [Fact]
    public void MeleeAttackMultipliersScaleTypedDamageLikeBaseDamage()
    {
        var settings = MeleeCombatSettings.Read(name => name == MeleeCombatSettings.PowerAttackDamageSettingId ? 1.5
            : name == MeleeCombatSettings.SneakAttackSettingId ? 3.0 : null);
        var controller = new WeaponController(new PlayerItems()) { MeleeSettings = settings };
        var info = Gun(new Dictionary<string, string> { ["WEAP\\AnimationType"] = "1", ["WEAP\\BaseDamage"] = "10", ["WEAP\\Speed"] = "1" })
            with { Typed = [new WeaponTypedDamage("000001:Test.esm", 18)] };
        Assert.True(controller.Equip("000100:Test.esm", info));
        controller.Draw();
        controller.Update(5);

        var attacks = new List<WeaponAttack>();
        controller.Attacked += attacks.Add;
        controller.Fire(powerAttack: true);

        var attack = Assert.Single(attacks);
        var sneaking = attack.ForTarget("target", true, settings);
        var seen = sneaking.ForTarget("target", false, settings);

        Assert.Equal((15.0, 27.0), (attack.Damage, Assert.Single(attack.Typed).Amount));
        Assert.Equal((45.0, 81.0), (sneaking.Damage, Assert.Single(sneaking.Typed).Amount));
        Assert.Equal((15.0, 27.0), (seen.Damage, Assert.Single(seen.Typed).Amount));
    }

    [Fact]
    public void UnreadTypedDamageDoesNotLandAsBallistic()
    {
        var vitals = new PlayerVitals(500, 500, 100, 100);

        Assert.False(new PlayerVitalsTarget(vitals, () => new DamageResistanceProfile(Ballistic: 0, Energy: 0)).Hit(100, DamageSource.Ranged, []));
        Assert.Empty(DamageResistanceCurve.Split(100, []));
        Assert.Equal(new TypedDamageChannel(DamageType.Ballistic, 100), Assert.Single(DamageResistanceCurve.Split(100, null)));
    }

    [Fact]
    public void PlayerHitMitigatesEachChannelByItsOwnResistance()
    {
        var channels = new[] { new TypedDamageChannel(DamageType.Ballistic, 1), new TypedDamageChannel(DamageType.Energy, 1) };
        var armoured = new PlayerVitals(500, 500, 100, 100);
        var mirrored = new PlayerVitals(500, 500, 100, 100);
        var bare = new PlayerVitals(500, 500, 100, 100);
        var settings = TestResistance.Every(TestResistance.Rule());

        Assert.True(new PlayerVitalsTarget(armoured, () => new DamageResistanceProfile(Ballistic: 10000, Energy: 0), () => settings).Hit(100, DamageSource.Ranged, channels));
        Assert.True(new PlayerVitalsTarget(mirrored, () => new DamageResistanceProfile(Ballistic: 0, Energy: 10000), () => settings).Hit(100, DamageSource.Ranged, channels));
        Assert.True(new PlayerVitalsTarget(bare, () => new DamageResistanceProfile(Ballistic: 0, Energy: 0), () => settings).Hit(100, DamageSource.Ranged, channels));

        Assert.Equal(400, bare.Health, 3);
        Assert.Equal(armoured.Health, mirrored.Health, 3);
        Assert.Equal(443.75, armoured.Health, 3);
    }

    [Fact]
    public void HazardMagicEffectDamageUsesItsResistActorValue()
    {
        var vitals = new PlayerVitals(500, 500, 100, 100);
        var target = new PlayerVitalsTarget(vitals, () => new DamageResistanceProfile(Ballistic: 10000, Energy: 0), () => TestResistance.Every(TestResistance.Rule()));
        var records = new EnergyEffect();
        var hazard = new HazardInfo(100, 10, 1, 0, false, "SPEL");

        var plan = HazardDamage.Plan(hazard, 1, [new ConsumableEffect("MGEF", 40, 0, false)], records);
        HazardDamage.Apply(new EffectApplier(), target, plan);

        Assert.Equal(DamageType.Energy, Assert.Single(plan.Specs).Resist);
        Assert.Equal(460, vitals.Health, 3);
    }

    private sealed class EnergyEffect : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) =>
            new(MagicEffectKind.ValueModifier, VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag, TrackedActorValue.Health, ResistActorValue: "EnergyResist");
    }
}

public class SecondaryThrowTests
{
    const string Player = "000014:Fallout4.esm", Rifle = "000001:Test.esm", Frag = "000002:Test.esm", Mine = "000003:Test.esm";

    static readonly WeaponInfo Gun = new(new WeaponCore(9, "AMMO1", 30, 20, 100, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));
    static readonly WeaponInfo Grenade = new(new WeaponCore(10, null, 0, 10, 100, 0, 1), new WeaponTiming(new WeaponAnimationTiming(0, 0, 0.5), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));

    sealed class Fixture
    {
        public readonly PlayerItems Items = new();
        public readonly PlayerEquipment Gear = new();
        public readonly WeaponController Weapons;
        public readonly InventoryEquipBinding Binding;
        public readonly ActorEquipment Script = new();
        public readonly LiveInventoryService Service;
        public readonly PlayerGearSync Sync;

        public Fixture(bool secondaryThrow = true, string? heldSlotItem = null)
        {
            var reader = new FakeRecordReader();
            reader.Add(Rifle, "WEAP", name: "Rifle");
            reader.Add(Frag, "WEAP", name: "Frag");
            reader.Add(Mine, "WEAP", name: "Mine");
            Items.Add(Rifle, 1);
            Items.Add(Frag, 2);
            Items.Add(Mine, 1);
            Weapons = new WeaponController(Items);
            EquipSlot? SlotOf(string item) => item == Rifle || item == heldSlotItem ? new EquipSlot(0, true) : new EquipSlot(0, false) { Grenade = true };
            var host = new WeaponInventoryHost(Weapons, Items, id => id == Rifle ? Gun : Grenade,
                new WeaponHostOptions { SecondaryThrow = secondaryThrow, EquipSlot = SlotOf });
            Binding = new InventoryEquipBinding(new InventoryEquipDependencies(Items, Gear, Weapons, host), new InventoryEquipRecords(new RecordItems(reader), reader));
            var access = new LedgerInventoryAccess(new ContainerLedger(), Items, key => key == Player, _ => Array.Empty<InventoryStack>());
            Service = new LiveInventoryService(access, Script, new ObjectModStack(_ => null, _ => false, (_, _) => false), new ReferenceItemEvents(new EventRegistrations()),
                SlotOf, _ => null, _ => null, (_, _) => { });
            Sync = new PlayerGearSync(Script, Player, key => key == Player, () => Gear, () => Binding) { SeparateGrenadeSlot = () => secondaryThrow };
            Gear.Changed += Sync.Pull;
        }

        public void Equip(string id) => Assert.True(Binding.Handle(new InventoryEvent(InventoryEventKind.Equip, id))!.Done);
    }

    [Fact]
    public void AThrownWeaponOutsideTheGrenadeSlotIsHeldLikePapyrusEquipsIt()
    {
        var f = new Fixture(heldSlotItem: Frag);
        f.Equip(Frag);

        Assert.Equal(Frag, f.Weapons.WeaponKey);
        Assert.Null(f.Gear.Throwable);
    }

    [Fact]
    public void AGrenadeEquipsBesideTheHeldGun()
    {
        var f = new Fixture();
        f.Equip(Rifle);
        f.Equip(Frag);
        Assert.Equal(Rifle, f.Weapons.WeaponKey);
        Assert.Equal(Rifle, f.Gear.Weapon!.Id);
        Assert.Equal(Frag, f.Gear.Throwable!.Id);
        f.Equip(Mine);
        Assert.Equal(Mine, f.Gear.Throwable!.Id);
        Assert.False(f.Gear.IsEquipped(Frag));
        Assert.True(f.Binding.Handle(new InventoryEvent(InventoryEventKind.Unequip, Mine))!.Done);
        Assert.Null(f.Gear.Throwable);
        Assert.Equal(Rifle, f.Weapons.WeaponKey);
    }

    [Fact]
    public void WithoutASecondaryThrowAGrenadeStillEquipsAsTheWeapon()
    {
        var f = new Fixture(secondaryThrow: false);
        f.Equip(Frag);
        Assert.Equal(Frag, f.Weapons.WeaponKey);
        Assert.Null(f.Gear.Throwable);
    }

    [Fact]
    public void WithoutASecondaryThrowARestoredGrenadePinIsDroppedAndThePinnedGunStays()
    {
        var f = new Fixture(secondaryThrow: false);
        f.Script.RestoreSnapshot(new ActorEquipmentSnapshot(
            [new SavedWornEquipment(Player, Rifle, new EquipSlot(0, true), true),
             new SavedWornEquipment(Player, Frag, new EquipSlot(0, false) { Grenade = true }, true)], []));
        f.Sync.Pull();

        Assert.Equal(Rifle, f.Weapons.WeaponKey);
        Assert.False(f.Script.IsEquipped(Player, Frag));
        Assert.True(f.Script.IsRemovalPrevented(Player, Rifle));
    }

    [Fact]
    public void EquippingTheSlotPutsAwayAGrenadeHeldAsTheWeapon()
    {
        var f = new Fixture();
        f.Weapons.Equip(Frag, Grenade);
        f.Equip(Mine);
        Assert.Null(f.Weapons.WeaponKey);
        Assert.Null(f.Gear.Weapon);
        Assert.Equal(Mine, f.Gear.Throwable!.Id);
    }

    [Fact]
    public void TheSlotEmptiesWhenTheLastOneIsSpent()
    {
        var f = new Fixture();
        f.Equip(Frag);
        f.Items.Remove(Frag, 1);
        f.Gear.Reconcile(f.Items);
        Assert.NotNull(f.Gear.Throwable);
        f.Items.Remove(Frag, 1);
        f.Gear.Reconcile(f.Items);
        Assert.Null(f.Gear.Throwable);
    }

    [Fact]
    public void AScriptGrenadeEquipKeepsTheGunOnBothSides()
    {
        var f = new Fixture();
        Assert.True(f.Service.EquipItem(Player, Rifle));
        Assert.True(f.Service.EquipItem(Player, Frag));
        Assert.Equal(Rifle, f.Weapons.WeaponKey);
        Assert.Equal(Frag, f.Gear.Throwable!.Id);
        Assert.True(f.Service.IsItemEquipped(Player, Rifle));
        Assert.True(f.Service.IsItemEquipped(Player, Frag));
        Assert.True(f.Service.UnequipItem(Player, Frag));
        Assert.Null(f.Gear.Throwable);
        Assert.Equal(Rifle, f.Weapons.WeaponKey);
    }

    [Fact]
    public void TheSlotSurvivesASaveAndAnOldSaveLoadsItEmpty()
    {
        var ledger = new ContainerLedger { Throwable = new ItemEntry(Frag, ItemState.Plain, 1) };
        var items = new PlayerItems();
        items.Add(Frag, 2);
        var loaded = new ContainerLedger();
        ContainerStateSave.Apply(ContainerStateSave.Sections(ledger, items), loaded, new PlayerItems());
        Assert.Equal(ledger.Throwable, loaded.Throwable);
        ledger.Throwable = null;
        ContainerStateSave.Apply(ContainerStateSave.Sections(ledger, items), loaded, new PlayerItems());
        Assert.Null(loaded.Throwable);
    }

    [Fact]
    public void TheHudCountsTheSlotOnlyWithTheWeaponDrawn()
    {
        var f = new Fixture();
        var hud = new HudState();
        f.Equip(Rifle);
        f.Weapons.SyncHud(hud, 2);
        Assert.Null(hud.Instruments.SecondaryCount);
        f.Weapons.Draw();
        f.Weapons.SyncHud(hud, 2);
        Assert.Equal(2, hud.Instruments.SecondaryCount);
        f.Weapons.SyncHud(hud);
        Assert.Null(hud.Instruments.SecondaryCount);
    }

    [Fact]
    public void ReloadKeyTapsOnReleaseAndHoldsOnceAfterTheDelay()
    {
        var key = new TapOrHold(0.4);
        Assert.Equal((false, false), key.Poll(true, 1.0));
        Assert.Equal((true, false), key.Poll(false, 1.2));
        Assert.Equal((false, false), key.Poll(true, 2.0));
        Assert.Equal((false, true), key.Poll(true, 2.5));
        Assert.Equal((false, false), key.Poll(true, 3.0));
        Assert.Equal((false, false), key.Poll(false, 3.1));
        key.Poll(true, 4.0);
        key.Reset();
        Assert.Equal((false, false), key.Poll(false, 4.1));
        Assert.Equal((true, false), new TapOrHold(null).Poll(true, 0));
    }

    [Fact]
    public void AThrowNeedsTheButtonHeldPastTheDelayThenReleased()
    {
        var hold = new ThrowHold(0.3);
        Assert.False(hold.Tick(true, false, 0.2));
        Assert.False(hold.Armed);
        Assert.False(hold.Tick(false, true, 0.016));
        Assert.False(hold.Tick(true, false, 0.2));
        Assert.False(hold.Tick(true, false, 0.2));
        Assert.True(hold.Armed);
        Assert.True(hold.Tick(false, true, 0.016));
        Assert.False(hold.Armed);
    }

    [Fact]
    public void ASuppressedButtonOrACooldownNeverThrows()
    {
        var hold = new ThrowHold(0.3);
        hold.Tick(true, false, 1);
        Assert.False(hold.Tick(false, false, 0.016));
        Assert.False(hold.Tick(false, true, 0.016));
        hold.Cool(0.5);
        hold.Tick(true, false, 0.4);
        Assert.False(hold.Armed);
        hold.Tick(true, false, 0.4);
        Assert.True(hold.Armed);
    }

    [Fact]
    public void ChangingTheEquippedThrowableRestartsTheCharge()
    {
        var hold = new ThrowHold(0.3);
        hold.Tick(true, false, 1, "frag");
        Assert.False(hold.Tick(false, true, 0.016, "mine"));
    }

    [Fact]
    public void ChannelsOfOneDamageTypeAreSummedBeforeResistance()
    {
        var channels = WeaponDamageChannels.Of(10, [new WeaponTypedDamage("a", 10)], new Dictionary<string, DamageType> { ["a"] = DamageType.Ballistic });
        Assert.Equal(new TypedDamageChannel(DamageType.Ballistic, 20), Assert.Single(channels!));
    }

    [Fact]
    public void WithoutAnIniDelayTheSecondaryThrowStaysUnavailable()
    {
        var hold = new ThrowHold(null);
        Assert.False(hold.Tick(true, false, 5));
        Assert.False(hold.Armed);
        Assert.False(hold.Tick(false, true, 0.016));
    }

    [Theory]
    [InlineData("", 0.25, 0.25)]
    [InlineData("[Controls]\nfThrowDelay=0.1\n", 0.25, 0.1)]
    [InlineData("[Controls]\nfThrowDelay=-1\n", 0.25, 0.25)]
    [InlineData("", -1.0, null)]
    [InlineData("", null, null)]
    public void TheIniDelayWinsOverTheExeDefault(string ini, double? exe, double? expected) =>
        Assert.Equal(expected, ThrowHold.DelayFrom(Fo4IniDocument.Parse(ini), name => name == "fThrowDelay:Controls" ? exe : null));
}
