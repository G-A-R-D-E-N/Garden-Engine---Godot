using System;
using System.Collections.Generic;
using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class Wave8WiringTests
{
    [Fact]
    public void NativeWorldStatePersistsCellPublicOverride()
    {
        var state = new NativeWorldState();
        Assert.Null(state.IsCellPublicOverride("00001234:Fallout4.esm"));
        state.SetCellPublic("00001234:Fallout4.esm", true);
        Assert.True(state.IsCellPublicOverride("00001234:Fallout4.esm"));
        Assert.False(state.IsEmpty);

        var saved = state.Sections();
        var restored = new NativeWorldState();
        restored.Apply(saved);
        Assert.True(restored.IsCellPublicOverride("00001234:Fallout4.esm"));

        restored.SetCellPublic("00001234:Fallout4.esm", false);
        Assert.False(restored.IsCellPublicOverride("00001234:Fallout4.esm"));
    }

    [Fact]
    public void MapMarkerStoreAndFastTravelToggleVisibilityAndFastTravel()
    {
        var travel = new FastTravelState(key => new MapMarkerState(Visible: false, CanTravel: false, Discovered: false));
        travel.SetAllMarkerVisibility(["0000A001:Fallout4.esm", "0000A002:Fallout4.esm"], visible: true, canTravel: true);

        Assert.Contains("0000A001:Fallout4.esm", travel.KnownMarkerKeys);
        var m1 = travel.Marker("0000A001:Fallout4.esm");
        Assert.NotNull(m1);
        Assert.True(m1!.Value.Visible);
        Assert.True(m1.Value.CanTravel);
        Assert.True(m1.Value.Discovered);

        travel.SetAllMarkerVisibility(travel.KnownMarkerKeys, visible: false, canTravel: false);
        var hidden = travel.Marker("0000A001:Fallout4.esm");
        Assert.NotNull(hidden);
        Assert.False(hidden!.Value.Visible);
        Assert.False(hidden.Value.CanTravel);
        Assert.False(hidden.Value.Discovered);
    }

    [Fact]
    public void LimbCrippleEffectsTriggersRobotSelfDestructOnlyWhenRobotAndBothArmsCrippled()
    {
        const int leftArm = 1 << 2;
        const int rightArm = 1 << 3;

        Assert.False(LimbCrippleEffects.FromMask(leftArm | rightArm, headCrippled: false, isRobot: false).RobotSelfDestruct);
        Assert.False(LimbCrippleEffects.FromMask(leftArm, headCrippled: false, isRobot: true).RobotSelfDestruct);
        Assert.False(LimbCrippleEffects.FromMask(rightArm, headCrippled: false, isRobot: true).RobotSelfDestruct);
        Assert.True(LimbCrippleEffects.FromMask(leftArm | rightArm, headCrippled: false, isRobot: true).RobotSelfDestruct);
    }

    [Fact]
    public void PreferredWeaponFiveArgOverloadPrefersMeleeWhenRangedHasNoAmmo()
    {
        var pistol = new WeaponInfo(
            new WeaponCore(AnimationType: 7, AmmoKey: "0001F66A:Fallout4.esm", Capacity: 12, BaseDamage: 25, Reach: 0, MaxRange: 3000, ProjectileCount: 1),
            new WeaponTiming(new WeaponAnimationTiming(0.4, 1.5, 0.4), new WeaponPerformance(0, 1.0, 20)),
            new WeaponLinks(null, null, null));
        var blade = new WeaponInfo(
            new WeaponCore(AnimationType: 1, AmmoKey: null, Capacity: 0, BaseDamage: 18, Reach: 1.8, MaxRange: 0, ProjectileCount: 1),
            new WeaponTiming(new WeaponAnimationTiming(0.6, 0, 0.6), new WeaponPerformance(0, 1.0, 20)),
            new WeaponLinks(null, null, null));

        var pickedWithAmmo = NpcCombatProfile.PreferredWeapon([pistol, blade], style: null, distanceMeters: 15, hasAmmo: _ => true, unitsPerMeter: 70.0);
        Assert.Same(pistol, pickedWithAmmo);

        var pickedWithoutAmmo = NpcCombatProfile.PreferredWeapon([pistol, blade], style: null, distanceMeters: 15, hasAmmo: w => w.Kind != WeaponKind.Ranged, unitsPerMeter: 70.0);
        Assert.Same(blade, pickedWithoutAmmo);
    }

    [Fact]
    public void WeaponControllerPassesDirectionalPowerAttackAndAcknowledgesBoltCycle()
    {
        var store = new PlayerItems();
        store.Add("melee", 1);
        var melee = new WeaponInfo(
            new WeaponCore(AnimationType: 1, AmmoKey: null, Capacity: 0, BaseDamage: 20, Reach: 2.0, MaxRange: 0, ProjectileCount: 1),
            new WeaponTiming(new WeaponAnimationTiming(0.5, 0, 0.5), new WeaponPerformance(0, 1.0, 10)),
            new WeaponLinks(null, null, null));
        var wc = new WeaponController(store);
        wc.Equip("melee", melee);
        wc.Draw();
        wc.Update(1.0);

        bool wasHeld = false;
        wc.TickMeleeTrigger(fireHeld: true, dt: 0.05, ref wasHeld, PowerAttackDirection.Forward);
        wc.Update(0.6); // finish initial swing cooldown
        wc.TickMeleeTrigger(fireHeld: true, dt: 0.6, ref wasHeld, PowerAttackDirection.Forward);

        Assert.Equal(PowerAttackDirection.Forward, wc.LastPowerAttackDirection);

        // Bolt-action cycle request & acknowledgment
        var boltStore = new PlayerItems();
        boltStore.Add("rifle", 1);
        boltStore.Add("ammo", 5);
        var rifle = new WeaponInfo(
            new WeaponCore(AnimationType: 9, AmmoKey: "ammo", Capacity: 5, BaseDamage: 30, Reach: 0, MaxRange: 5000, ProjectileCount: 1),
            new WeaponTiming(new WeaponAnimationTiming(0.8, 2.0, 0.8), new WeaponPerformance(0, 1.0, 25), new WeaponTimingFlags { BoltAction = true }),
            new WeaponLinks(null, null, null));
        var rwc = new WeaponController(boltStore);
        bool boltRequested = false;
        rwc.BoltCycleRequested += () => boltRequested = true;
        rwc.Equip("rifle", rifle, clip: 5);
        rwc.Draw();
        rwc.Update(1.0);

        Assert.Equal(FireResult.Fired, rwc.Fire());
        Assert.True(boltRequested);
        Assert.True(rwc.NeedsBoltCycle);

        rwc.AcknowledgeBoltCycle();
        Assert.False(rwc.NeedsBoltCycle);
    }

    [Fact]
    public void DiseaseSystemContractPersistAndCureRoundTrip()
    {
        var vitals = new PlayerVitals(100, 100, 100, 100);
        var records = new EmptyEffects();

        Assert.False(DiseaseSystem.TryContract(vitals, "test_disease", [], records, diseaseResistPercent: 100.0, roll01: 0.99));
        Assert.False(vitals.HasDisease);

        Assert.True(DiseaseSystem.TryContract(vitals, "test_disease", [], records, diseaseResistPercent: 0.0, roll01: 0.5));
        Assert.True(vitals.HasDisease);
        Assert.Single(vitals.ActiveDiseases);

        var snap = vitals.Capture();
        var restored = new PlayerVitals(100, 100, 100, 100);
        restored.Restore(snap);
        Assert.True(restored.HasDisease);
        Assert.Contains(restored.ActiveDiseases, d => d.Source == "test_disease");

        Assert.True(VitalsEffects.CureDiseases(restored));
        Assert.False(restored.HasDisease);
    }

    private sealed class EmptyEffects : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) => null;
    }
}
