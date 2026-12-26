using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class CombatFeelTests
{
    private static WeaponInfo RangedWeapon(double reloadSeconds = 2.0) =>
        new(
            new WeaponCore(8, "ammo", 12, 20, 0, 2000, 1),
            new WeaponTiming(new WeaponAnimationTiming(0.15, reloadSeconds, 0), new WeaponPerformance(0, 1, 10)),
            new WeaponLinks(null, null, null));

    [Fact]
    public void RecoilWithZeroArcAndRotateMatchesPurePitchKick()
    {
        var recoil = new WeaponRecoil(1.0, 3.0, 1.5, 0, new WeaponRecoilCurve(1, 1, 0, 0));

        var (pitch, yaw) = recoil.KickRadians(0.5, 0.8, aiming: true);

        Assert.Equal(recoil.PitchKickRadians(0.5, aiming: true), pitch, 12);
        Assert.Equal(0.0, yaw, 12);
    }

    [Fact]
    public void RecoilArcAndRotateProduceHorizontalYawKick()
    {
        var recoil = new WeaponRecoil(2.0, 2.0, 1.0, 0, new WeaponRecoilCurve(1, 1, 60, 0));

        var (leftPitch, leftYaw) = recoil.KickRadians(0.5, 0.0, aiming: true);
        var (rightPitch, rightYaw) = recoil.KickRadians(0.5, 1.0, aiming: true);
        var rotated = new WeaponRecoil(2.0, 2.0, 1.0, 0, new WeaponRecoilCurve(1, 1, 0, 30));
        var (rotPitch, rotYaw) = rotated.KickRadians(0.5, 0.5, aiming: true);

        Assert.Equal(leftPitch, rightPitch, 12);
        Assert.Equal(-leftYaw, rightYaw, 12);
        Assert.True(Math.Abs(leftYaw) > 0.01);
        Assert.True(rotPitch > 0);
        Assert.True(rotYaw < 0);
    }

    [Fact]
    public void RecoilKickInterpolatesRecordRangeAndAppliesHipMultiplier()
    {
        var recoil = new WeaponRecoil(1.0, 3.0, 1.5, 4, new WeaponRecoilCurve(1, 1, 0, 0));

        var (minPitch, _) = recoil.KickRadians(0.0, 0.5, aiming: true);
        var (midPitch, _) = recoil.KickRadians(0.25, 0.5, aiming: true);
        var (maxPitch, _) = recoil.KickRadians(1.0, 0.5, aiming: true);
        var (hipPitch, _) = recoil.KickRadians(0.25, 0.5, aiming: false);

        Assert.Equal(recoil.PitchKickRadians(0.0, aiming: true), minPitch, 12);
        Assert.Equal(recoil.PitchKickRadians(0.25, aiming: true), midPitch, 12);
        Assert.Equal(recoil.PitchKickRadians(1.0, aiming: true), maxPitch, 12);
        Assert.True(maxPitch > midPitch && midPitch > minPitch);
        Assert.Equal(midPitch * 1.5, hipPitch, 12);
    }

    [Fact]
    public void CancelReloadAbortsReloadEmitsEventAndPreservesAmmo()
    {
        var store = new PlayerItems();
        store.Add("rifle", 1);
        store.Add("ammo", 24);
        var controller = new WeaponController(store);
        var phases = new List<WeaponAnimPhase>();
        controller.AnimPhase += e => phases.Add(e.Phase);
        controller.Equip("rifle", RangedWeapon(reloadSeconds: 2.0), clip: 0);
        controller.Draw();
        controller.SetReloadEvents([new WeaponAnimEvent(WeaponAnimPhase.MagIn, 1.0), new WeaponAnimEvent(WeaponAnimPhase.Bolt, 1.5)], 2.0);

        Assert.False(controller.CancelReload());
        Assert.True(controller.Reload());
        controller.Update(0.5);

        Assert.True(controller.CancelReload());
        Assert.Equal(WeaponState.Ready, controller.State);
        Assert.Equal(0, controller.Clip);
        Assert.Equal(24, store.CountOf("ammo"));
        Assert.Equal([WeaponAnimPhase.ReloadCancel], phases);

        controller.Update(3.0);
        Assert.Equal([WeaponAnimPhase.ReloadCancel], phases);
        Assert.Equal(0, controller.Clip);

        Assert.True(controller.Reload());
        controller.Update(2.1);
        Assert.Equal(12, controller.Clip);
        Assert.Equal(12, store.CountOf("ammo"));
        Assert.Equal([WeaponAnimPhase.ReloadCancel, WeaponAnimPhase.MagIn, WeaponAnimPhase.Bolt, WeaponAnimPhase.ReloadComplete], phases);
    }

    [Fact]
    public void EquipWhileReloadingCancelsActiveReloadAndEmitsCancelEvent()
    {
        var store = new PlayerItems();
        store.Add("rifle", 1);
        store.Add("pistol", 1);
        store.Add("ammo", 24);
        var controller = new WeaponController(store);
        var phases = new List<WeaponAnimPhase>();
        controller.AnimPhase += e => phases.Add(e.Phase);
        controller.Equip("rifle", RangedWeapon(reloadSeconds: 2.0), clip: 0);
        controller.Draw();
        Assert.True(controller.Reload());

        Assert.True(controller.Equip("pistol", RangedWeapon(reloadSeconds: 1.5), clip: 6));

        Assert.Equal(WeaponState.Ready, controller.State);
        Assert.Equal("pistol", controller.WeaponKey);
        Assert.Equal(6, controller.Clip);
        Assert.Contains(WeaponAnimPhase.ReloadCancel, phases);
        Assert.DoesNotContain(WeaponAnimPhase.ReloadComplete, phases);
    }

    [Fact]
    public void EquipDifferentItemStateOfSameWeaponCancelsReload()
    {
        var store = new PlayerItems();
        var modded = new ItemState(["mod_a"]);
        store.Add("rifle", 1);
        store.Add("rifle", modded, 1);
        store.Add("ammo", 24);
        var controller = new WeaponController(store);
        var phases = new List<WeaponAnimPhase>();
        controller.AnimPhase += e => phases.Add(e.Phase);
        controller.Equip("rifle", RangedWeapon(reloadSeconds: 2.0), clip: 0, item: ItemState.Plain);
        controller.Draw();
        Assert.True(controller.Reload());

        Assert.True(controller.Equip("rifle", RangedWeapon(reloadSeconds: 2.0), clip: 0, item: modded));

        Assert.Equal(WeaponState.Ready, controller.State);
        Assert.Equal(modded, controller.Item);
        Assert.Contains(WeaponAnimPhase.ReloadCancel, phases);
    }

    [Fact]
    public void SprintCancelReloadDoesNotImmediatelyAutoReloadWhileSprinting()
    {
        var store = new PlayerItems();
        store.Add("rifle", 1);
        store.Add("ammo", 24);
        var controller = new WeaponController(store);
        var phases = new List<WeaponAnimPhase>();
        controller.AnimPhase += e => phases.Add(e.Phase);
        controller.Equip("rifle", RangedWeapon(reloadSeconds: 2.0), clip: 0);
        controller.Draw();

        Assert.True(controller.Reload());
        Assert.Equal(WeaponState.Reloading, controller.State);

        controller.IsSprinting = true;
        Assert.True(controller.CancelReload());
        Assert.Equal(WeaponState.Ready, controller.State);
        Assert.Equal(FireResult.Empty, controller.Fire());
        Assert.False(controller.Reload());
        Assert.Equal(WeaponState.Ready, controller.State);
        Assert.Equal([WeaponAnimPhase.ReloadCancel], phases);

        controller.IsSprinting = false;
        Assert.True(controller.Reload());
        Assert.Equal(WeaponState.Reloading, controller.State);
    }
}

}
