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
        var settings = new DamageMitigationSettings(Coefficient: 0.15, Exponent: 0.365, MinMultiplier: 0.01, MaxMultiplier: 0.99);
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
    public void OmittedCoefficientFallbackMatchesArmorMitigationCurve()
    {
        var expOnly = new DamageMitigationSettings(Exponent: 0.366);
        var fromCurve = DamageResistanceCurve.Multiplier(40, 80, expOnly);
        var fromArmor = ArmorMitigation.DamageMultiplier(40, 80);

        Assert.Equal(fromArmor, fromCurve, 6);
    }

    [Fact]
    public void HostileMagicEffectUsesSuppliedGmstMitigationSettings()
    {
        var vitals = new PlayerVitals(200, 200, 100, 100);
        var records = new StubMagicRecords(new Dictionary<string, MagicEffectInfo>
        {
            ["MGEF_POISON"] = new(MagicEffectKind.ValueModifier, VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag, TrackedActorValue.Health, ResistActorValue: "PoisonResist"),
        });
        var customSettings = new DamageMitigationSettings(Coefficient: 0.5, Exponent: 0.5, MinMultiplier: 0.1, MaxMultiplier: 0.9);
        var effects = new[] { new ConsumableEffect("MGEF_POISON", 40, 0, false) };

        Assert.True(VitalsEffects.ApplyHostile(vitals, "SPEL_POISON", effects, records, _ => 80, customSettings));

        var expectedDamage = 40 * DamageResistanceCurve.Multiplier(40, 80, customSettings);
        Assert.Equal(200 - expectedDamage, vitals.Health, 6);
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

    private sealed class StubMagicRecords(IReadOnlyDictionary<string, MagicEffectInfo> map) : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) => map.TryGetValue(effectKey, out var info) ? info : null;
    }

    private sealed class StubBodyPartSource : IBodyPartSource
    {
        public IReadOnlyList<VatsBodyPartData> Parts(string baseKey) =>
            [new VatsBodyPartData("Torso", "Spine", "Torso", 0, 1.0f, 0, 100, 50)];
    }

    private sealed class StubVatsScene : IVatsScene
    {
        public string? InitialTargetId => "NPC_1";
        public VatsShooter? Shooter() => new(5f, 0, 100, 100, 0.0, false, 9, 2000f, null, 0f);
        public IReadOnlyList<VatsCandidate> Candidates() =>
            [new VatsCandidate("NPC_1", "Raider", 3, 80, true, "BASE_1", 1000f, [])];
        public VatsPartState? PartState(VatsCandidate candidate, VatsBodyPart part) =>
            new(0.8f, 20, 80, false, new VatsPoint(400, 300));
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
