using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;
using Xunit;

namespace OpenCw.Ui.Tests;

[Collection("PlayerHealth")]
public sealed class CombatVatsStatsParityTests
{
    [Fact]
    public void ArmorPenetrationReducesEffectiveResistanceBeforePowerLawCurve()
    {
        var settings = TestResistance.Every(TestResistance.Rule(0.25f));
        var profile = new DamageResistanceProfile(Ballistic: 100);

        var unpenetrated = DamageResistanceCurve.Mitigate(50, DamageType.Ballistic, profile, settings, armorPenetration: 0.0);
        var penetrated30 = DamageResistanceCurve.Mitigate(50, DamageType.Ballistic, profile, settings, armorPenetration: 0.30);
        var fullPenetration = DamageResistanceCurve.Mitigate(50, DamageType.Ballistic, profile, settings, armorPenetration: 1.0);

        Assert.True(penetrated30 > unpenetrated);
        Assert.Equal(50.0, fullPenetration, 6);
        Assert.Equal(70.0, DamageResistanceCurve.EffectiveResistance(100, 0.30), 6);
        Assert.Equal(0.0, DamageResistanceCurve.EffectiveResistance(100, 1.5), 6);
        Assert.Equal(100.0, DamageResistanceCurve.EffectiveResistance(100, double.NaN), 6);
        Assert.True(double.IsPositiveInfinity(DamageResistanceCurve.EffectiveResistance(double.PositiveInfinity, 0.5)));
    }

    [Fact]
    public void HostileMagicEffectUsesSuppliedGmstMitigationSettings()
    {
        var vitals = new PlayerVitals(200, 200, 100, 100);
        var records = new StubMagicRecords(new Dictionary<string, MagicEffectInfo>
        {
            ["MGEF_POISON"] = new(MagicEffectKind.ValueModifier, VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag, TrackedActorValue.Health, ResistActorValue: "PoisonResist"),
        });
        var customSettings = new DamageMitigationSettings(Poison: TestResistance.Rule());
        var effects = new[] { new ConsumableEffect("MGEF_POISON", 40, 0, false) };

        Assert.True(VitalsEffects.ApplyHostile(vitals, "SPEL_POISON", effects, records, _ => 80, customSettings));

        Assert.Equal(190, vitals.Health, 6);
    }

    [Fact]
    public void RangedSneakAttackAppliesGmstGunMultiplierInBuildAndForTarget()
    {
        var fields = new Dictionary<string, string>
        {
            ["WEAP\\AnimationType"] = "9",
            ["WEAP\\BaseDamage"] = "25",
            ["WEAP\\Ammo"] = "AMMO_10MM",
            ["WEAP\\Capacity"] = "12",
            ["WEAP\\MaxRange"] = "2000",
            ["WEAP\\ProjectileCount"] = "1",
            ["WEAP\\Speed"] = "1",
            ["WEAP\\AnimationFireSeconds"] = "0.2",
        };
        var pistol = WeaponInfo.Read(p => fields.GetValueOrDefault(p), p => fields.GetValueOrDefault(p), _ => 5);
        var settings = MeleeCombatSettings.Read(name => name == "fCombatSneakGunMult" ? 2.5 : null);

        var store = new PlayerItems();
        store.Add("AMMO_10MM", 24);
        var controller = new WeaponController(store)
        {
            MeleeSettings = settings,
            IsSneaking = true,
            AttackerUndetectedProvider = () => true,
        };
        var hits = new List<WeaponAttack>();
        controller.Attacked += hits.Add;
        Assert.True(controller.Equip("W_PISTOL", pistol, clip: 12));
        controller.Draw();

        Assert.Equal(FireResult.Fired, controller.Fire());
        var shot = Assert.Single(hits);
        Assert.True(shot.SneakAttack);
        Assert.Equal(2.5, shot.SneakMult, 6);
        Assert.Equal(75.0, shot.TotalDamage, 6);

        var detected = shot.ForTarget("NPC_1", attackerUndetected: false, settings);
        Assert.False(detected.SneakAttack);
        Assert.Equal(1.0, detected.SneakMult, 6);
        Assert.Equal(30.0, detected.TotalDamage, 6);

        var undetected = detected.ForTarget("NPC_1", attackerUndetected: true, settings);
        Assert.True(undetected.SneakAttack);
        Assert.Equal(2.5, undetected.SneakMult, 6);
        Assert.Equal(75.0, undetected.TotalDamage, 6);
    }

    [Fact]
    public void MeleePowerAttackPreservesRecordStaggerMagnitudeVerbatim()
    {
        var fields = new Dictionary<string, string>
        {
            ["WEAP\\AnimationType"] = "4",
            ["WEAP\\BaseDamage"] = "15",
            ["WEAP\\Reach"] = "100",
            ["WEAP\\Speed"] = "1",
            ["WEAP\\ActionPointCost"] = "10",
            ["WEAP\\AnimationAttackSeconds"] = "0.5",
            ["WEAP\\Stagger"] = "0",
        };
        var bat = WeaponInfo.Read(p => fields.GetValueOrDefault(p), _ => null);
        var store = new PlayerItems();
        var controller = new WeaponController(store)
        {
            ActionPointsProvider = () => 100,
            ActionPointsSpender = _ => { },
        };
        var hits = new List<WeaponAttack>();
        controller.Attacked += hits.Add;
        Assert.True(controller.Equip("W_BAT", bat, clip: 0));
        controller.Draw();

        Assert.Equal(FireResult.Fired, controller.Fire(powerAttack: true));
        var swing = Assert.Single(hits);
        Assert.True(swing.PowerAttack);
        Assert.Equal(0, swing.StaggerMagnitude);
    }

    [Fact]
    public void RederiveWithUnbuffedRadiationResistanceBaseDoesNotDoubleCountOrLeakAfterBuffExpiry()
    {
        PlayerHealth.Detach();
        try
        {
            var baseStats = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                ["Health"] = 100,
                ["ActionPoints"] = 70,
                ["Endurance"] = 5,
                ["Agility"] = 5,
                ["RadResistExposure"] = 20,
                ["RadResistIngestion"] = 10,
            };

            double? DerivationStat(string av)
            {
                if (!baseStats.TryGetValue(av, out var baseVal)) return null;
                if (string.Equals(av, "RadResistExposure", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(av, "RadResistIngestion", StringComparison.OrdinalIgnoreCase))
                    return baseVal;
                return Math.Max(0.0, baseVal + (PlayerHealth.Current?.Buff(av) ?? 0.0));
            }

            var vitals = PlayerHealth.EnsureFrom(DerivationStat, level: 1);
            Assert.NotNull(vitals);
            Assert.Equal(20.0, vitals!.ResistancePercent(TrackedActorValue.RadResistExposure), 6);

            vitals.AddBuff(TrackedActorValue.RadResistExposure, 30, 10);
            vitals.AddBuff(TrackedActorValue.Agility, 2, 5);
            PlayerHealth.Rederive(DerivationStat, level: 1);

            Assert.Equal(50.0, vitals.ResistancePercent(TrackedActorValue.RadResistExposure), 6);
            Assert.Equal(PlayerHealth.MaxActionPointsFor(7), vitals.MaxActionPoints, 6);

            vitals.Tick(6);
            PlayerHealth.Rederive(DerivationStat, level: 1);
            Assert.Equal(50.0, vitals.ResistancePercent(TrackedActorValue.RadResistExposure), 6);
            Assert.Equal(PlayerHealth.MaxActionPointsFor(5), vitals.MaxActionPoints, 6);

            vitals.Tick(5);
            PlayerHealth.Rederive(DerivationStat, level: 1);
            Assert.Equal(20.0, vitals.ResistancePercent(TrackedActorValue.RadResistExposure), 6);
        }
        finally
        {
            PlayerHealth.Detach();
        }
    }

    [Fact]
    public void VatsHostAppliesPerkHitChanceMultiplier()
    {
        var scene = new StubVatsScene();
        var bodyParts = new StubBodyPartSource();
        var settings = VatsTestSettings.Exe;

        var baseline = new VatsHost(scene, bodyParts, settings).Snapshot();
        var boosted = new VatsHost(scene, bodyParts, settings, () => 1.5).Snapshot();

        var baseChance = Assert.Single(Assert.Single(baseline.Targets).Parts).HitChance;
        var boostedChance = Assert.Single(Assert.Single(boosted.Targets).Parts).HitChance;
        Assert.True(boostedChance > baseChance);
    }

    [Fact]
    public void ExplosionResolveHitsAppliesArmorResistanceAndVatsDamageScale()
    {
        var explosion = new ExplosionInfo(new ExplosionBlast(100f, 50f), new ExplosionRadii(100f, 500f));
        var settings = TestResistance.Every(TestResistance.Rule(0.5f));
        var hits = ExplosionDelivery.ResolveHits(
            explosion,
            [
                new ExplosionTarget("unarmored", 50, Resistance: 0, IsPlayer: false, Visible: true),
                new ExplosionTarget("armored", 50, Resistance: 100, IsPlayer: false, Visible: true),
                new ExplosionTarget("player_vats", 50, Resistance: 100, IsPlayer: true, Visible: true, DamageScale: 0.1),
            ],
            settings);

        Assert.Equal(3, hits.Count);
        Assert.Equal(100.0, hits[0].MitigatedDamage, 6);
        Assert.True(hits[1].MitigatedDamage < hits[0].MitigatedDamage);
        Assert.Equal(hits[1].MitigatedDamage * 0.1, hits[2].MitigatedDamage, 6);
    }

    [Fact]
    public void HazardPlanAllowsActionPointsAndPoisonAndRadiationEffects()
    {
        var hazard = new HazardInfo(100f, 5f, 0.5f, 1u, false, "SPEL_HAZ");
        var hostile = VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag;
        var records = new StubMagicRecords(new Dictionary<string, MagicEffectInfo>
        {
            ["MGEF_AP"] = new(MagicEffectKind.ValueModifier, hostile, TrackedActorValue.ActionPoints),
            ["MGEF_RAD"] = new(MagicEffectKind.ValueModifier, hostile, TrackedActorValue.Rads, ResistActorValue: "RadResistExposure"),
            ["MGEF_POISON"] = new(MagicEffectKind.ValueModifier, hostile, TrackedActorValue.Health, ResistActorValue: "PoisonResist"),
        });

        var plan = HazardDamage.Plan(hazard, 2,
        [
            new ConsumableEffect("MGEF_AP", 10, 0, false),
            new ConsumableEffect("MGEF_RAD", 20, 0, false),
            new ConsumableEffect("MGEF_POISON", 15, 0, false),
        ], records);

        Assert.Empty(plan.Skipped);
        Assert.Equal(3, plan.Specs.Count);
        Assert.Contains(plan.Specs, s => s.ActorValue == TrackedActorValue.ActionPoints && s.Amount == 10.0);
        Assert.Contains(plan.Specs, s => s.ActorValue == TrackedActorValue.Rads && s.Resist == DamageType.Radiation && s.Amount == 20.0);
        Assert.Contains(plan.Specs, s => s.ActorValue == TrackedActorValue.Health && s.Resist == DamageType.Poison && s.Amount == 15.0);
    }

    [Fact]
    public void ShotCastRangeUsesProjectileRangeBeyondFalloffMaxRange()
    {
        Assert.Equal(10000.0, RangedFalloff.ShotCastRangeUnits(2000.0, 10000.0, 1.0), 6);
        Assert.Equal(3000.0, RangedFalloff.ShotCastRangeUnits(2000.0, null, 1.5), 6);
        Assert.Equal(2000.0, RangedFalloff.ShotCastRangeUnits(2000.0, 500.0, 1.0), 6);
    }

    [Fact]
    public void PlayerHealthIncomingDamageAppliesVatsReductionAndGuardsInvalidScale()
    {
        PlayerHealth.Detach();
        try
        {
            PlayerHealth.VatsDamageTaken = 0.1;
            Assert.Equal(10.0, PlayerHealth.IncomingDamage(100.0, DamageSource.Ranged).Damage, 6);

            PlayerHealth.VatsDamageTaken = double.NaN;
            Assert.Equal(100.0, PlayerHealth.IncomingDamage(100.0, DamageSource.Ranged).Damage, 6);

            PlayerHealth.VatsDamageTaken = -0.5;
            Assert.Equal(100.0, PlayerHealth.IncomingDamage(100.0, DamageSource.Ranged).Damage, 6);
        }
        finally
        {
            PlayerHealth.Detach();
        }
    }

    [Fact]
    public void VitalsEffectsEnforcesSinglePeakHolderRadResistFallbackAndOneHpFloor()
    {
        var vitals = new PlayerVitals(100, 100, 100, 100);
        vitals.SetResistanceBase(TrackedActorValue.RadResistExposure, 50);
        var records = new StubMagicRecords(new Dictionary<string, MagicEffectInfo>
        {
            ["MGEF_PEAK_A"] = new(MagicEffectKind.PeakValueModifier, 0u, TrackedActorValue.Strength, Keywords: ["KW_PEAK"]),
            ["MGEF_PEAK_B"] = new(MagicEffectKind.PeakValueModifier, 0u, TrackedActorValue.Strength, Keywords: ["KW_PEAK"]),
            ["MGEF_RAD_HOSTILE"] = new(MagicEffectKind.ValueModifier, VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag, TrackedActorValue.Rads, ResistActorValue: "RadResistExposure"),
            ["MGEF_RECOVER_DRAIN"] = new(MagicEffectKind.ValueModifier, VitalsEffects.RecoverFlag | VitalsEffects.DetrimentalFlag, TrackedActorValue.Health),
        });

        Assert.True(VitalsEffects.Apply(vitals, "chem1", [new ConsumableEffect("MGEF_PEAK_A", 2, 60, false)], records));
        Assert.True(VitalsEffects.Apply(vitals, "chem2", [new ConsumableEffect("MGEF_PEAK_B", 5, 60, false)], records));
        Assert.Equal(5.0, vitals.Buff(TrackedActorValue.Strength), 6);

        Assert.True(VitalsEffects.ApplyHostile(vitals, "trap", [new ConsumableEffect("MGEF_RAD_HOSTILE", 40, 0, false)], records));
        Assert.Equal(20.0, vitals.Rads, 6);

        Assert.True(VitalsEffects.Apply(vitals, "debuff", [new ConsumableEffect("MGEF_RECOVER_DRAIN", 500, 0, false)], records));
        Assert.Equal(1.0, vitals.Health, 6);
    }

    [Fact]
    public void VitalsEffectsEnforcesOneHpFloorAfterVatsDamageScaling()
    {
        var records = new StubMagicRecords(new Dictionary<string, MagicEffectInfo>
        {
            ["MGEF_RECOVER_DRAIN"] = new(MagicEffectKind.ValueModifier, VitalsEffects.RecoverFlag | VitalsEffects.DetrimentalFlag, TrackedActorValue.Health),
        });

        PlayerHealth.Detach();
        try
        {
            PlayerHealth.VatsDamageTaken = 2.0;

            var lethal = new PlayerVitals(100, 100, 100, 100);
            Assert.True(VitalsEffects.Apply(lethal, "debuff", [new ConsumableEffect("MGEF_RECOVER_DRAIN", 500, 0, false)], records));
            Assert.Equal(1.0, lethal.Health, 6);

            var scaledOver = new PlayerVitals(100, 100, 100, 100);
            Assert.True(VitalsEffects.Apply(scaledOver, "debuff", [new ConsumableEffect("MGEF_RECOVER_DRAIN", 60, 0, false)], records));
            Assert.Equal(1.0, scaledOver.Health, 6);

            var partial = new PlayerVitals(100, 100, 100, 100);
            Assert.True(VitalsEffects.Apply(partial, "debuff", [new ConsumableEffect("MGEF_RECOVER_DRAIN", 20, 0, false)], records));
            Assert.Equal(60.0, partial.Health, 6);
        }
        finally
        {
            PlayerHealth.Detach();
        }
    }

    [Fact]
    public void PlayerVitalsTargetBypassesInferredBallisticMitigationForActionPoints()
    {
        var settings = TestResistance.Every(TestResistance.Rule(0.5f));
        var profile = new DamageResistanceProfile(Ballistic: 500, Energy: 500);

        var unresistedVitals = new PlayerVitals(100, 100, 100, 100);
        var unresistedTarget = new PlayerVitalsTarget(unresistedVitals, () => profile, () => settings);
        Assert.True(unresistedTarget.Change(TrackedActorValue.ActionPoints, -20, (DamageType?)null));
        Assert.Equal(80.0, unresistedVitals.ActionPoints, 6);

        var explicitVitals = new PlayerVitals(100, 100, 100, 100);
        var explicitTarget = new PlayerVitalsTarget(explicitVitals, () => profile, () => settings);
        Assert.True(explicitTarget.Change(TrackedActorValue.ActionPoints, -20, DamageType.Energy));
        Assert.True(explicitVitals.ActionPoints > 80.0);

        var healthVitals = new PlayerVitals(100, 100, 100, 100);
        var healthTarget = new PlayerVitalsTarget(healthVitals, () => profile, () => settings);
        Assert.True(healthTarget.Change(TrackedActorValue.Health, -20, (DamageType?)null));
        Assert.True(healthVitals.Health > 80.0);
    }

    [Fact]
    public void VatsHostReflectsPartialBodyPartVisibilityInHitChance()
    {
        var bodyParts = new StubBodyPartSource();
        var settings = VatsTestSettings.Exe;
        var full = new VatsHost(new StubVatsScene(1.0f), bodyParts, settings).Snapshot();
        var partial = new VatsHost(new StubVatsScene(VatsPartVisibility.Fraction((dx, dy) => dx >= 0f && dy == 0f, 0.2f)), bodyParts, settings).Snapshot();

        var fullChance = Assert.Single(Assert.Single(full.Targets).Parts).HitChance;
        var partialChance = Assert.Single(Assert.Single(partial.Targets).Parts).HitChance;
        Assert.True(fullChance > partialChance);
        Assert.True(partialChance > 0);
    }

    private sealed class StubMagicRecords(IReadOnlyDictionary<string, MagicEffectInfo> map) : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) => map.TryGetValue(effectKey, out var info) ? info : null;
    }

    private sealed class StubBodyPartSource : IBodyPartSource
    {
        public IReadOnlyList<VatsBodyPartData> Parts(string baseKey) =>
            [new VatsBodyPartData("Torso", "Spine", "Torso", 0, 1.0f, 0, 100, 50)];
    }

    private sealed class StubVatsScene(float visibility = 0.8f) : IVatsScene
    {
        public string? InitialTargetId => "NPC_1";
        public VatsShooter? Shooter() => new(5f, 0, 100, 100, 0.0, false, 9, 2000f, null, 0f);
        public IReadOnlyList<VatsCandidate> Candidates() =>
            [new VatsCandidate("NPC_1", "Raider", 3, 80, true, "BASE_1", 1000f, [])];
        public VatsPartState? PartState(VatsCandidate candidate, VatsBodyPart part) =>
            new(visibility, 20, 80, false, new VatsPoint(400, 300));
        public bool StillValid() => true;
    }
}

public class PowerAttackDataTests
{
    private static FakeRecordReader PlayerOfRace(string[] events, string[] multipliers)
    {
        var reader = new FakeRecordReader();
        reader.Add("000007:Fallout4.esm", "NPC_", "Player").Links["RNAM"] = ["013746:Fallout4.esm"];
        var race = reader.Add("013746:Fallout4.esm", "RACE", "HumanRace");
        race.Lists["RACE\\AttackEvent"] = events;
        race.Lists["RACE\\AttackDamageMult"] = multipliers;
        return reader;
    }

    [Fact]
    public void MultiplierComesFromThePlayerRaceStandingPowerAttackRow() =>
        Assert.Equal(1.5, PowerAttackData.DamageMultiplier(PlayerOfRace(["meleeattackStart", "meleeattackPowerStart"], ["1", "1.5"])));

    [Fact]
    public void NoStandingRowOrUnpairedRowsLeaveTheMultiplierUnread()
    {
        Assert.Null(PowerAttackData.DamageMultiplier(PlayerOfRace(["meleeattackStart"], ["1"])));
        Assert.Null(PowerAttackData.DamageMultiplier(PlayerOfRace(["meleeattackStart", "meleeattackPowerStart"], ["1.5"])));
        Assert.Null(PowerAttackData.DamageMultiplier(new FakeRecordReader()));
    }
}

public class WeaponAimConeTests
{
    private static WeaponInfo Read(string? aimModel, string? maxAngle) => WeaponInfo.Read(
        _ => null,
        path => path == "WEAP\\AimModel" ? aimModel : null,
        linkedField: (key, path) => key == aimModel && path == "AMDL\\ConeOfFireMaxAngle" ? maxAngle : null);

    [Fact]
    public void AimConeComesFromTheLinkedAimModel() =>
        Assert.Equal(3.5f, Read("000800:Fallout4.esm", "3.5").AimConeMaxDegrees);

    [Fact]
    public void NoAimModelOrUnreadAngleLeavesNoCone()
    {
        Assert.Null(Read(null, "3.5").AimConeMaxDegrees);
        Assert.Null(Read("000800:Fallout4.esm", null).AimConeMaxDegrees);
    }
}
