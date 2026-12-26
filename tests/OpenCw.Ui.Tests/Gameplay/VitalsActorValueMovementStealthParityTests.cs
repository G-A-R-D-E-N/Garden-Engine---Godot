using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Simulation.Services;
using Xunit;

namespace OpenCw.Ui.Tests;

[Collection("PlayerHealth")]
public sealed class VitalsActorValueMovementStealthParityTests : IDisposable
{
    public void Dispose()
    {
        RadiationSettings.Reset();
        FatigueSettings.Reset();
        PlayerHealth.Detach();
    }

    [Fact]
    public void Radiation_ReducesMaxHealth_CapsHealing_KillsAtLethal_AndWiresLiveStatus()
    {
        Assert.True(RadiationSettings.Load(name => name switch
        {
            RadiationSettings.LethalRadsSetting => 1000f,
            RadiationSettings.HealthCurveSetting => 1f,
            RadiationSettings.HealthMinSetting => 0f,
            _ => null,
        }));

        var vitals = new PlayerVitals(200, 200, 100, 100);
        vitals.AddRads(400);

        Assert.Equal(120, vitals.EffectiveMaxHealth, 4);
        Assert.Equal(120, vitals.Health, 4);

        var status = new LivePlayerStatus(vitals: vitals);
        Assert.NotNull(status.Radiation);
        Assert.Equal(0.4, status.Radiation!.Value, 6);

        vitals.AddHealth(-50);
        Assert.Equal(70, vitals.Health, 4);
        vitals.AddHealth(500);
        Assert.Equal(120, vitals.Health, 4);

        vitals.AddRads(600);
        Assert.Equal(0, vitals.EffectiveMaxHealth, 4);
        Assert.Equal(0, vitals.Health, 4);
        Assert.True(new PlayerVitalsTarget(vitals).IsDead);
    }

    private sealed class TestLevelProvider(int level) : IActorLevelProvider
    {
        public int LevelOf(string reference) => level;
    }

    [Fact]
    public void Fatigue_CapsEffectiveMaxActionPoints_ClampsRecovery_AndPersistsInSnapshot()
    {
        Assert.True(FatigueSettings.Load(name => name switch
        {
            FatigueSettings.LethalFatigueSetting => 1000f,
            FatigueSettings.ActionPointsCurveSetting => 1f,
            FatigueSettings.ActionPointsMinSetting => 0f,
            _ => null,
        }));

        var vitals = new PlayerVitals(200, 200, 100, 100);
        vitals.AddFatigue(300);

        Assert.Equal(70, vitals.EffectiveMaxActionPoints, 4);
        Assert.Equal(70, vitals.ActionPoints, 4);
        Assert.Equal(0.3, vitals.FatiguedFraction, 6);

        var saved = PlayerVitalsSave.Read(PlayerVitalsSave.Sections(vitals.Capture(), new PlayerLimbs()));
        var restored = new PlayerVitals(200, 200, 100, 100);
        PlayerVitalsSave.Apply(saved, restored, new PlayerLimbs());
        Assert.Equal(300, restored.Fatigue, 4);
        Assert.Equal(70, restored.EffectiveMaxActionPoints, 4);
        Assert.Equal(70, restored.ActionPoints, 4);

        vitals.SpendActionPoints(20);
        Assert.Equal(50, vitals.ActionPoints, 4);
        vitals.AddActionPoints(100);
        Assert.Equal(70, vitals.ActionPoints, 4);

        vitals.AddFatigue(-300);
        Assert.Equal(100, vitals.EffectiveMaxActionPoints, 4);
        Assert.Equal(70, vitals.ActionPoints, 4);
    }

    [Fact]
    public void PlayerHealth_RederivesMaxHealth_WhenEffectiveEnduranceIsZero()
    {
        var vitals = PlayerHealth.Attach(105, 105, 100, 100);
        Assert.NotNull(vitals);
        PlayerHealth.Rederive(name => name switch
        {
            "Endurance" => 0,
            "Agility" => 4,
            _ => null,
        }, level: 3);
        Assert.Equal(85, vitals!.MaxHealth, 4);
    }

    [Fact]
    public void ActorStateService_InvalidatesAndRecomputesDerivedValuesOnStatAndLevelChanges()
    {
        var service = new ActorStateService();
        service.RegisterActorValueAlias("000002c4:Fallout4.esm", "Endurance");
        service.RegisterActorValueAlias("000002c2:Fallout4.esm", "Strength");
        service.RegisterActorValueAlias("000002c7:Fallout4.esm", "Agility");
        service.RegisterActorValueAlias("000002d4:Fallout4.esm", "Health");
        service.RegisterActorValueAlias("000002d5:Fallout4.esm", "ActionPoints");
        service.RegisterActorValueAlias("000002dc:Fallout4.esm", "CarryWeight");

        const string actor = "00000014:Fallout4.esm";
        service.SetState(actor, new ActorStateService.State());
        service.SetActorValue(actor, "000002c4:Fallout4.esm", 4);
        service.SetActorValue(actor, "000002c2:Fallout4.esm", 5);
        service.SetActorValue(actor, "000002c7:Fallout4.esm", 6);

        Assert.True(service.TryGetActorValue(actor, "Health", out var health1));
        Assert.Equal(100, health1.BaseValue, 4);
        Assert.True(service.TryGetActorValue(actor, "CarryWeight", out var carry1));
        Assert.Equal(250, carry1.BaseValue, 4);
        Assert.True(service.TryGetActorValue(actor, "ActionPoints", out var ap1));
        Assert.Equal(120, ap1.BaseValue, 4);

        Assert.True(service.DamageActorValue(actor, "Health", 25));
        Assert.True(service.ModifyActorValue(actor, "000002c4:Fallout4.esm", ActorValueModifierKind.Temporary, 2));
        Assert.True(service.TryGetActorValue(actor, "Health", out var healthBuffed));
        Assert.Equal(110, healthBuffed.BaseValue, 4);
        Assert.Equal(85, healthBuffed.CurrentValue, 4);

        Assert.True(service.SetActorLevel(actor, 3));
        Assert.True(service.TryGetActorValue(actor, "Health", out var healthLevel3));
        Assert.Equal(121, healthLevel3.BaseValue, 4);
        Assert.Equal(96, healthLevel3.CurrentValue, 4);

        Assert.True(service.ModifyActorValue(actor, "000002c2:Fallout4.esm", ActorValueModifierKind.Temporary, 3));
        Assert.True(service.TryGetActorValue(actor, "CarryWeight", out var carryBuffed));
        Assert.Equal(280, carryBuffed.BaseValue, 4);

        Assert.True(service.ModifyActorValue(actor, "000002c7:Fallout4.esm", ActorValueModifierKind.Temporary, 2));
        Assert.True(service.TryGetActorValue(actor, "ActionPoints", out var apBuffed));
        Assert.Equal(140, apBuffed.BaseValue, 4);
    }

    [Fact]
    public void ActorValueOverlay_RecomputesDerivedBases_AndLivePlayerStatusExposesCarryCapacity()
    {
        var overlay = new ActorValueOverlay();
        overlay.RegisterAlias("000002c4:Fallout4.esm", "Endurance");
        overlay.RegisterAlias("000002c2:Fallout4.esm", "Strength");
        overlay.RegisterAlias("000002c7:Fallout4.esm", "Agility");
        overlay.RegisterAlias("000002d4:Fallout4.esm", "Health");
        overlay.RegisterAlias("000002d5:Fallout4.esm", "ActionPoints");
        overlay.RegisterAlias("000002dc:Fallout4.esm", "CarryWeight");

        const string actor = "00000014:Fallout4.esm";
        overlay.Set(actor, "000002d4:Fallout4.esm", 100);
        overlay.Set(actor, "000002d5:Fallout4.esm", 100);
        overlay.Set(actor, "000002dc:Fallout4.esm", 200);
        overlay.Set(actor, "000002c4:Fallout4.esm", 5);
        overlay.Set(actor, "000002c2:Fallout4.esm", 6);
        overlay.Set(actor, "000002c7:Fallout4.esm", 7);

        Assert.Equal(105, overlay.BaseOf(actor, "000002d4:Fallout4.esm")!.Value, 4);
        Assert.Equal(260, overlay.BaseOf(actor, "000002dc:Fallout4.esm")!.Value, 4);
        Assert.Equal(130, overlay.BaseOf(actor, "000002d5:Fallout4.esm")!.Value, 4);

        overlay.Modify(actor, "000002c2:Fallout4.esm", ActorValueModifier.Temporary, 4);
        Assert.Equal(300, overlay.BaseOf(actor, "000002dc:Fallout4.esm")!.Value, 4);

        overlay.LevelProvider = new TestLevelProvider(3);
        overlay.NotifyLevelChanged(actor);
        Assert.Equal(115, overlay.BaseOf(actor, "000002d4:Fallout4.esm")!.Value, 4);

        double capacity = 260;
        var live = new LivePlayerStatus(carryCapacity: () => capacity);
        var wrapped = new RecordPlayerStatusSource(live, new FakeRecordReader());
        Assert.Equal(260, live.CarryCapacity);
        Assert.Equal(260, wrapped.CarryCapacity);
        capacity = 300;
        Assert.Equal(300, wrapped.CarryCapacity);
    }

    [Fact]
    public void ActorValueOverlay_UsesConfiguredDerivedFormulas_AndRestoreSnapshotSkipsRecompute()
    {
        var overlay = new ActorValueOverlay
        {
            DerivedFormulas = new ConfiguredDerivedActorValueFormulas(
                HealthBase: 100,
                HealthPerEndurance: 10,
                HealthPerLevelBase: 5,
                HealthPerLevelPerEndurance: 1,
                ActionPointsBase: 70,
                ActionPointsPerAgility: 12,
                CarryWeightBase: 200,
                CarryWeightPerStrength: 20),
        };
        overlay.RegisterAlias("000002c4:Fallout4.esm", "Endurance");
        overlay.RegisterAlias("000002c2:Fallout4.esm", "Strength");
        overlay.RegisterAlias("000002d4:Fallout4.esm", "Health");
        overlay.RegisterAlias("000002dc:Fallout4.esm", "CarryWeight");

        const string actor = "00000014:Fallout4.esm";
        overlay.Set(actor, "000002dc:Fallout4.esm", 200);
        overlay.Set(actor, "000002c2:Fallout4.esm", 6);
        Assert.Equal(320, overlay.BaseOf(actor, "000002dc:Fallout4.esm")!.Value, 4);

        overlay.RestoreSnapshot(
        [
            new SavedActorValue(actor, "000002d4:Fallout4.esm", new ActorValueState(500, 0, 0, 0)) { Revision = 7, ExplicitBase = true },
            new SavedActorValue(actor, "000002c4:Fallout4.esm", new ActorValueState(5, 0, 0, 0)) { Revision = 3, ExplicitBase = true },
        ]);
        Assert.Equal(500, overlay.BaseOf(actor, "000002d4:Fallout4.esm")!.Value, 4);
        Assert.Equal(7, overlay.Revision(actor, "000002d4:Fallout4.esm"));
        Assert.True(overlay.HasExplicitBase(actor, "000002d4:Fallout4.esm"));

        overlay.Set(actor, "000002c4:Fallout4.esm", 5);
        Assert.Equal(150, overlay.BaseOf(actor, "000002d4:Fallout4.esm")!.Value, 4);
    }

    [Fact]
    public void ActorStateService_SetActorValue_PreservesModifiersAndRecomputesDerived()
    {
        var service = new ActorStateService
        {
            DerivedConfig = new DerivedActorValueConfig(
                HealthBase: 80,
                HealthPerEndurance: 5,
                HealthPerLevelBase: 2.5,
                HealthPerLevelPerEndurance: 0.5,
                ActionPointsBase: 60,
                ActionPointsPerAgility: 10,
                CarryWeightBase: 200,
                CarryWeightPerStrength: 20),
        };
        const string actor = "00000014:Fallout4.esm";
        service.SetState(actor, new ActorStateService.State());
        service.SetActorValue(actor, "Strength", 4);
        Assert.True(service.ModifyActorValue(actor, "Strength", ActorValueModifierKind.Temporary, 2));
        Assert.True(service.SetActorValue(actor, "Strength", 5));
        Assert.True(service.TryGetActorValue(actor, "Strength", out var strength));
        Assert.Equal(5, strength.BaseValue, 4);
        Assert.Equal(7, strength.CurrentValue, 4);
        Assert.True(service.TryGetActorValue(actor, "CarryWeight", out var carry));
        Assert.Equal(340, carry.BaseValue, 4);
    }

    [Fact]
    public void PlayerVitals_BuffExcludingSourcePrefix_SkipsActiveEffectsAndKeepsOthers()
    {
        var vitals = new PlayerVitals(100, 100, 100, 100);
        vitals.AddBuff("SpeedMult", 15, 60, source: "active:00012345:Fallout4.esm");
        vitals.AddBuff("SpeedMult", 10, 60, source: "perk:move");
        vitals.SetAbilities([new ActiveBuff("SpeedMult", 5, double.PositiveInfinity)]);

        Assert.Equal(30, vitals.Buff("SpeedMult"), 4);
        Assert.Equal(15, vitals.BuffExcludingSourcePrefix("SpeedMult", "active:"), 4);
    }

    [Fact]
    public void PlayerVitals_FiresDerivedStatBuffChanged_OnSpecialBuffAddAndExpire()
    {
        var vitals = new PlayerVitals(100, 100, 100, 100);
        var changed = new List<string>();
        vitals.DerivedStatBuffChanged += av => changed.Add(av);

        vitals.AddBuff("Endurance", 2, 10);
        vitals.AddBuff("Strength", 3, 10);
        vitals.AddBuff("Agility", 1, 10);
        Assert.Equal(3, changed.Count);

        vitals.Tick(11);
        Assert.Equal(6, changed.Count);
    }

    [Fact]
    public void PlayerVitals_DefersDerivedStatNotifications_UntilOutermostChangeBuffsSettles()
    {
        var direct = new PlayerVitals(100, 100, 100, 100);
        direct.DerivedStatBuffChanged += av =>
        {
            if (string.Equals(av, "Endurance", StringComparison.OrdinalIgnoreCase))
                direct.Rebase(100 + 5 * direct.Buff("Endurance"), direct.MaxActionPoints);
        };
        direct.AddBuff("Endurance", 2, 30, source: "active:end");

        var nested = new PlayerVitals(100, 100, 100, 100);
        var events = new List<string>();
        var insideOuter = false;
        var sawEventInsideOuter = false;
        nested.DerivedStatBuffChanged += av =>
        {
            events.Add(av);
            if (insideOuter) sawEventInsideOuter = true;
            if (string.Equals(av, "Endurance", StringComparison.OrdinalIgnoreCase))
                nested.Rebase(100 + 5 * nested.Buff("Endurance"), nested.MaxActionPoints);
        };
        nested.ChangeBuffs(() =>
        {
            insideOuter = true;
            nested.AddBuffFromEffect("Endurance", 2, 30, "active:end", "eff:end");
            insideOuter = false;
        });

        Assert.False(sawEventInsideOuter);
        Assert.Equal(["Endurance"], events);
        Assert.Equal(direct.MaxHealth, nested.MaxHealth, 4);
        Assert.Equal(direct.Health, nested.Health, 4);
        Assert.Equal(110, nested.Health, 4);

        events.Clear();
        nested.ChangeBuffs(() =>
        {
            insideOuter = true;
            nested.DispelFrom("active:end", "eff:end");
            insideOuter = false;
        });
        Assert.False(sawEventInsideOuter);
        Assert.Equal(3, events.Count);
        Assert.Equal(100, nested.MaxHealth, 4);
    }

    [Fact]
    public void ActorValueOverlay_RecomputesRecordBackedDerivedValues_WithoutPriorOverlayEntries()
    {
        const string actor1 = "00000014:Fallout4.esm";
        const string actor2 = "00000015:Fallout4.esm";
        const string endKey = "000002c4:Fallout4.esm";
        const string strKey = "000002c2:Fallout4.esm";
        const string agiKey = "000002c7:Fallout4.esm";
        const string hpKey = "000002d4:Fallout4.esm";
        const string apKey = "000002d5:Fallout4.esm";
        const string cwKey = "000002dc:Fallout4.esm";

        double? ReadRecordBase(string reference, string value, out string source)
        {
            source = "record";
            return value switch
            {
                endKey => 4,
                agiKey => 5,
                strKey => 6,
                hpKey => 100,
                apKey => 110,
                cwKey => 260,
                _ => null,
            };
        }

        var overlay = new ActorValueOverlay { LevelProvider = new TestLevelProvider(3) };
        overlay.RegisterAlias(endKey, "Endurance");
        overlay.RegisterAlias(strKey, "Strength");
        overlay.RegisterAlias(agiKey, "Agility");
        overlay.RegisterAlias(hpKey, "Health");
        overlay.RegisterAlias(apKey, "ActionPoints");
        overlay.RegisterAlias(cwKey, "CarryWeight");

        var service = new LiveActorValueService(new ActorStateService(), overlay, new ActiveMagicEffects(), ReadRecordBase);

        Assert.True(service.ModifyActorValue(actor1, endKey, ActorValueModifierKind.Temporary, 2));
        Assert.True(service.TryGetActorValue(actor1, hpKey, out var hp1));
        Assert.Equal(80 + 5 * 6 + (2.5 + 0.5 * 6) * 2, hp1.BaseValue, 4);
        Assert.False(overlay.HasExplicitBase(actor1, hpKey));

        Assert.True(service.ModifyActorValue(actor1, agiKey, ActorValueModifierKind.Temporary, 2));
        Assert.True(service.TryGetActorValue(actor1, apKey, out var ap1));
        Assert.Equal(60 + 10 * 7, ap1.BaseValue, 4);

        Assert.True(service.ModifyActorValue(actor1, strKey, ActorValueModifierKind.Temporary, 3));
        Assert.True(service.TryGetActorValue(actor1, cwKey, out var cw1));
        Assert.Equal(200 + 10 * 9, cw1.BaseValue, 4);

        Assert.True(service.DamageActorValue(actor1, hpKey, 25));
        Assert.True(service.ModifyActorValue(actor1, endKey, ActorValueModifierKind.Temporary, 1));
        Assert.True(service.TryGetActorValue(actor1, hpKey, out var hpDamaged));
        Assert.Equal(80 + 5 * 7 + (2.5 + 0.5 * 7) * 2, hpDamaged.BaseValue, 4);
        Assert.Equal(-25, hpDamaged.DamageDelta, 4);

        Assert.False(overlay.Has(actor2, endKey));
        Assert.False(overlay.Has(actor2, hpKey));
        overlay.NotifyLevelChanged(actor2);
        Assert.True(service.TryGetActorValue(actor2, hpKey, out var hp2));
        Assert.Equal(80 + 5 * 4 + (2.5 + 0.5 * 4) * 2, hp2.BaseValue, 4);
        Assert.False(overlay.HasExplicitBase(actor2, hpKey));
    }

    [Fact]
    public void ActorStateService_ResolvesDerivedAliases_ConsistentlyOnReadAndWrite()
    {
        var service = new ActorStateService();
        service.RegisterActorValueAlias("000002c4:Fallout4.esm", "Endurance");
        service.RegisterActorValueAlias("000002c2:Fallout4.esm", "Strength");
        service.RegisterActorValueAlias("000002c7:Fallout4.esm", "Agility");
        service.RegisterActorValueAlias("000002d4:Fallout4.esm", "Health");
        service.RegisterActorValueAlias("000002d5:Fallout4.esm", "ActionPoints");
        service.RegisterActorValueAlias("000002dc:Fallout4.esm", "CarryWeight");

        const string actor = "00000014:Fallout4.esm";
        service.SetState(actor, new ActorStateService.State());
        service.SetActorValue(actor, "000002c4:Fallout4.esm", 4);
        service.SetActorValue(actor, "000002c2:Fallout4.esm", 5);
        service.SetActorValue(actor, "000002c7:Fallout4.esm", 6);

        Assert.True(service.TryGetActorValue(actor, "000002d4:Fallout4.esm", out var hpAlias));
        Assert.Equal(100, hpAlias.BaseValue, 4);
        Assert.True(service.TryGetActorValue(actor, "000002d5:Fallout4.esm", out var apAlias));
        Assert.Equal(120, apAlias.BaseValue, 4);
        Assert.True(service.TryGetActorValue(actor, "000002dc:Fallout4.esm", out var cwAlias));
        Assert.Equal(250, cwAlias.BaseValue, 4);

        Assert.True(service.DamageActorValue(actor, "000002d4:Fallout4.esm", 15));
        Assert.True(service.TryGetActorValue(actor, "Health", out var hpCanonical));
        Assert.Equal(85, hpCanonical.CurrentValue, 4);
        Assert.True(service.ModifyActorValue(actor, "000002dc:Fallout4.esm", ActorValueModifierKind.Temporary, 20));
        Assert.True(service.TryGetActorValue(actor, "CarryWeight", out var cwCanonical));
        Assert.Equal(270, cwCanonical.CurrentValue, 4);
    }

    [Fact]
    public void MovementFormulas_ApplyEquippedWeight_SpeedMult_AndCrippledLegs()
    {
        var settings = MovementEncumbranceSettings.Read(name => name switch
        {
            MovementEncumbranceSettings.WeightMinSetting => 0f,
            MovementEncumbranceSettings.WeightMaxSetting => 150f,
            MovementEncumbranceSettings.EncumEffectSetting => 0.4f,
            MovementEncumbranceSettings.EncumEffectNoWeaponSetting => 0.3f,
            MovementEncumbranceSettings.MinWeightFactorSetting => 0.5f,
            _ => null,
        });
        Assert.NotNull(settings);

        Assert.Equal(1f, settings!.EquippedWeightMultiplier(0f, weaponDrawn: true), 4);
        Assert.Equal(0.8f, settings.EquippedWeightMultiplier(75f, weaponDrawn: true), 4);
        Assert.Equal(0.85f, settings.EquippedWeightMultiplier(75f, weaponDrawn: false), 4);
        Assert.Equal(0.6f, settings.EquippedWeightMultiplier(200f, weaponDrawn: true), 4);

        Assert.Equal(1.25f, MovementSpeedModifiers.SpeedMultFactor(125f), 4);
        Assert.Equal(1f, MovementSpeedModifiers.SpeedMultFactor(null), 4);
        Assert.Equal(1f, MovementSpeedModifiers.SpeedMultFactor(0f), 4);

        var oneLeg = MovementSpeedModifiers.CrippledLegMultiplier(true, false, 0.7f, 0.4f);
        var bothLegs = MovementSpeedModifiers.CrippledLegMultiplier(true, true, 0.7f, 0.4f);
        Assert.Equal(0.7f, oneLeg, 4);
        Assert.Equal(0.4f, bothLegs, 4);

        var total = MovementSpeedModifiers.TotalMultiplier(75f, weaponDrawn: true, speedMultActorValue: 120f, crippledLegMult: oneLeg, encumbrance: settings);
        Assert.Equal(0.8f * 1.2f * 0.7f, total, 4);

        var offsetSettings = new MovementEncumbranceSettings(WeightMin: 20f, WeightMax: 120f, EncumEffect: 0.4f, EncumEffectNoWeapon: 0.2f, MinWeightFactor: 0.5f);
        Assert.Equal(1f, offsetSettings.EquippedWeightMultiplier(10f, weaponDrawn: true), 4);
        Assert.Equal(1f, offsetSettings.EquippedWeightMultiplier(20f, weaponDrawn: true), 4);
        Assert.Equal(0.8f, offsetSettings.EquippedWeightMultiplier(70f, weaponDrawn: true), 4);
        Assert.Equal(0.6f, offsetSettings.EquippedWeightMultiplier(150f, weaponDrawn: true), 4);
    }

    [Fact]
    public void StealthDetection_UsesArmorWeight_FovCone_AndDecaysOverTime()
    {
        var tracker = new StealthTracker(StealthTunables.FromGmst(name => name switch
        {
            StealthTunables.BootWeightBaseSetting => 0f,
            StealthTunables.BootWeightMultSetting => 0.02f,
            _ => null,
        }));

        float lightArmorGain = tracker.HearingGain(new HearingQuery(10f, 5f, LineOfSight: true, FromPlayer: true, EquippedArmorWeight: 0f));
        float heavyArmorGain = tracker.HearingGain(new HearingQuery(10f, 5f, LineOfSight: true, FromPlayer: true, EquippedArmorWeight: 50f));
        float occludedGain = tracker.HearingGain(new HearingQuery(10f, 5f, LineOfSight: false, FromPlayer: true, EquippedArmorWeight: 50f));

        Assert.True(heavyArmorGain > lightArmorGain);
        Assert.True(occludedGain < heavyArmorGain);

        tracker.AddNoise("player", heavyArmorGain);
        Assert.True(tracker.Awareness > 0f);
        tracker.Tick(10f);
        Assert.Equal(0f, tracker.Awareness);
        Assert.Equal(StealthState.Hidden, tracker.State);

        var rules = new SightRules
        {
            MaxDistance = 4096f,
            ExteriorDistanceMult = 1f,
            TargetObservedDistanceMult = 1f,
            FlyingDistanceMult = 1f,
            LargeActorDistanceMult = 1f,
            CombatNonTargetDistanceMult = 1f,
            LosDistanceAngle = 180f,
            LosDistanceMultExterior = 1f,
            LosDistanceMultInterior = 1f,
            ViewCone = 120f,
            VerticalUpMinAngle = 90f,
            VerticalUpMaxAngle = 90f,
            VerticalUpMult = 1f,
            VerticalDownMinAngle = 90f,
            VerticalDownMaxAngle = 90f,
            VerticalDownMult = 1f,
            LightLevelMax = 100f,
            NightEyeMult = 1f,
            DistanceExponent = 1f,
            VisualBaseValue = 0f,
            PerceptionSkillMin = 10f,
            PerceptionSkillMax = 50f,
            AlertMod = 0f,
            CombatMod = 0f,
            AmbushTargetMod = 0f,
            AgilitySkillMin = 5f,
            AgilitySkillMax = 30f,
            SkillMult = 1f,
            LightExteriorMult = 1f,
            LightInteriorMult = 1f,
            SneakLightMod = 0f,
            LightMoveMult = 0.5f,
            LightRunMult = 1f,
            StealthBoyMult = 0.2f,
            VisualMinValue = 25f,
            VisualMinAngle = 90f,
            VisualMinDistanceMin = 0f,
            VisualMinDistanceMax = 0f,
        };

        var behind = SightFormula.Evaluate(rules, new SightQuery { Distance = 200f, Angle = 150f, Light = 1f, Perception = 5f }, () => true);
        var inFront = SightFormula.Evaluate(rules, new SightQuery { Distance = 200f, Angle = 10f, Light = 1f, Perception = 5f }, () => true);
        Assert.False(behind.Detected);
        Assert.True(inFront.Detected);
    }
}
