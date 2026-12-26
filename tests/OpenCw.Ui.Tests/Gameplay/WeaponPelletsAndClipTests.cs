using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class WeaponPelletsAndClipTests
{
    private const string GunKey = "Fallout4.esm:0001F669";
    private const string OtherGunKey = "Fallout4.esm:0001F670";
    private const string ShellKey = "Fallout4.esm:0001F66C";
    private const string BulletKey = "Fallout4.esm:0001F66B";

    private static WeaponInfo Gun(string ammo, int capacity, double damage, int pellets, double ammoDamage = 0, float? coneMin = null, float? coneMax = null, float? ironMult = null) =>
        new(
            new WeaponCore(9, ammo, capacity, damage, 0, 3000, pellets),
            new WeaponTiming(new WeaponAnimationTiming(0.25, 2, 0), new WeaponPerformance(ammoDamage, 0, 0)),
            new WeaponLinks(null, null, null) { AimConeMinDegrees = coneMin, AimConeMaxDegrees = coneMax, AimConeIronSightsMultiplier = ironMult });

    private static (PlayerItems Items, WeaponController Weapons) Rig(int shells = 20)
    {
        var items = new PlayerItems();
        items.Add(GunKey, 1);
        items.Add(OtherGunKey, 1);
        items.Add(ShellKey, shells);
        items.Add(BulletKey, 100);
        return (items, new WeaponController(items));
    }

    private static WeaponAttack FireOnce(WeaponController weapons)
    {
        WeaponAttack? seen = null;
        weapons.Attacked += attack => seen = attack;
        weapons.TryRefillClip();
        weapons.Draw();
        Assert.Equal(FireResult.Fired, weapons.Fire());
        return Assert.IsType<WeaponAttack>(seen);
    }

    [Fact]
    public void Listed_damage_is_total_across_pellets()
    {
        var (_, weapons) = Rig();
        Assert.True(weapons.Equip(GunKey, Gun(ShellKey, 6, 40, 8, 10)));
        Assert.Equal(50.0, weapons.ListedDamage);
    }

    [Fact]
    public void Each_pellet_carries_an_equal_share_of_the_total()
    {
        var (_, weapons) = Rig();
        weapons.Equip(GunKey, Gun(ShellKey, 6, 40, 8, 8));
        var attack = FireOnce(weapons);
        Assert.Equal(8, attack.Pellets);
        Assert.Equal(6.0, attack.TotalDamage, 6);
        Assert.Equal(48.0, attack.TotalDamage * attack.Pellets, 6);
    }

    [Fact]
    public void Typed_damage_is_split_across_pellets()
    {
        var (_, weapons) = Rig();
        var info = Gun(ShellKey, 6, 32, 4) with { Typed = [new WeaponTypedDamage("Energy", 16)] };
        weapons.Equip(GunKey, info);
        var attack = FireOnce(weapons);
        Assert.Equal(8.0, attack.Damage, 6);
        Assert.Equal(4.0, attack.Typed.Single().Amount, 6);
        Assert.Equal(48.0, attack.TotalDamage * attack.Pellets, 6);
        var (_, singleWeapons) = Rig();
        singleWeapons.Equip(GunKey, Gun(BulletKey, 10, 25, 1, 5));
        var single = FireOnce(singleWeapons);
        Assert.Equal(1, single.Pellets);
        Assert.Equal(30.0, single.TotalDamage, 6);
    }

    [Fact]
    public void Attack_carries_the_aim_cone()
    {
        var (_, weapons) = Rig();
        weapons.Equip(GunKey, Gun(ShellKey, 6, 40, 8, 0, 2f, 6f, 0.5f));
        var attack = FireOnce(weapons);
        Assert.Equal(2f, attack.AimConeMinDegrees);
        Assert.Equal(6f, attack.AimConeMaxDegrees);
        Assert.Equal(6.0, attack.ConeDegrees(false), 6);
        Assert.Equal(1.0, attack.ConeDegrees(true), 6);
    }

    [Theory]
    [InlineData(null, null, null, false, 0.0)]
    [InlineData(2f, 6f, null, false, 6.0)]
    [InlineData(2f, 6f, null, true, 2.0)]
    [InlineData(2f, 6f, 0.25f, true, 0.5)]
    [InlineData(null, 6f, null, true, 6.0)]
    [InlineData(3f, null, null, false, 3.0)]
    [InlineData(-4f, -4f, null, false, 0.0)]
    public void Cone_degrees_follow_fo4_aim_fields(float? min, float? max, float? iron, bool aiming, double expected) =>
        Assert.Equal(expected, PelletSpread.ConeDegrees(min, max, iron, aiming), 6);

    [Fact]
    public void Pellet_offsets_stay_inside_the_cone_and_are_spread_out()
    {
        var random = new Random(7);
        var offsets = PelletSpread.Offsets(2000, 5, random.NextDouble);
        Assert.Equal(2000, offsets.Length);
        Assert.All(offsets, o => Assert.True(Math.Sqrt(o.YawDegrees * o.YawDegrees + o.PitchDegrees * o.PitchDegrees) <= 5 + 1e-9));
        Assert.True(offsets.Select(o => Math.Round(o.YawDegrees, 3)).Distinct().Count() > 1500);
        Assert.InRange(offsets.Average(o => o.YawDegrees), -0.4, 0.4);
        Assert.InRange(offsets.Average(o => o.PitchDegrees), -0.4, 0.4);
        Assert.Contains(offsets, o => o.YawDegrees > 2.5);
        Assert.Contains(offsets, o => o.YawDegrees < -2.5);
    }

    [Fact]
    public void Zero_cone_fires_every_pellet_down_the_centre_ray()
    {
        var offsets = PelletSpread.Offsets(8, 0, () => 0.9);
        Assert.Equal(8, offsets.Length);
        Assert.All(offsets, o => Assert.Equal((0.0, 0.0), o));
    }

    [Fact]
    public void Offsets_always_return_at_least_one_ray()
    {
        Assert.Single(PelletSpread.Offsets(0, 3, () => 0.5));
        Assert.Single(PelletSpread.Offsets(-2, 3, () => 0.5));
    }

    [Fact]
    public void Equip_then_refill_loads_a_full_magazine_from_reserve()
    {
        var (items, weapons) = Rig(20);
        weapons.Equip(GunKey, Gun(ShellKey, 6, 40, 8));
        Assert.Equal(0, weapons.Clip);
        Assert.True(weapons.TryRefillClip());
        Assert.Equal(6, weapons.Clip);
        Assert.Equal(14, items.CountOf(ShellKey));
        Assert.Equal(14, weapons.Reserve);
    }

    [Fact]
    public void Refill_takes_only_what_the_reserve_holds()
    {
        var (items, weapons) = Rig(4);
        weapons.Equip(GunKey, Gun(ShellKey, 6, 40, 8));
        weapons.TryRefillClip();
        Assert.Equal(4, weapons.Clip);
        Assert.Equal(0, items.CountOf(ShellKey));
    }

    [Fact]
    public void Unequip_returns_loaded_rounds_to_the_store()
    {
        var (items, weapons) = Rig(20);
        weapons.Equip(GunKey, Gun(ShellKey, 6, 40, 8));
        weapons.TryRefillClip();
        weapons.Unequip();
        Assert.Equal(0, weapons.Clip);
        Assert.Equal(20, items.CountOf(ShellKey));
        Assert.Null(weapons.Weapon);
        weapons.Equip(GunKey, Gun(ShellKey, 6, 40, 8));
        weapons.Unequip();
        Assert.Equal(20, items.CountOf(ShellKey));
    }

    [Fact]
    public void Dropping_the_held_weapon_through_sync_returns_the_loaded_rounds()
    {
        var (items, weapons) = Rig(20);
        weapons.Equip(GunKey, Gun(ShellKey, 6, 40, 8));
        weapons.TryRefillClip();
        Assert.True(items.Remove(GunKey, 1));
        weapons.SyncHeld();
        Assert.Null(weapons.WeaponKey);
        Assert.Equal(0, weapons.Clip);
        Assert.Equal(20, items.CountOf(ShellKey));
    }

    [Fact]
    public void Switching_to_another_weapon_returns_the_previous_clip()
    {
        var (items, weapons) = Rig(20);
        weapons.Equip(GunKey, Gun(ShellKey, 6, 40, 8));
        weapons.TryRefillClip();
        weapons.Equip(OtherGunKey, Gun(BulletKey, 10, 25, 1));
        Assert.Equal(20, items.CountOf(ShellKey));
        Assert.Equal(0, weapons.Clip);
        weapons.TryRefillClip();
        Assert.Equal(10, weapons.Clip);
        Assert.Equal(90, items.CountOf(BulletKey));
    }

    [Fact]
    public void Re_equipping_the_same_weapon_keeps_its_clip()
    {
        var (items, weapons) = Rig(20);
        var info = Gun(ShellKey, 6, 40, 8);
        weapons.Equip(GunKey, info);
        weapons.TryRefillClip();
        weapons.Equip(GunKey, info, weapons.Clip);
        Assert.Equal(6, weapons.Clip);
        Assert.Equal(14, items.CountOf(ShellKey));
        var save = weapons.Capture();
        weapons.Restore(save, _ => info);
        Assert.Equal(6, weapons.Clip);
        Assert.Equal(14, items.CountOf(ShellKey));
    }

    [Fact]
    public void Host_equip_auto_loads_the_clip_and_unequip_returns_it()
    {
        var (items, weapons) = Rig(20);
        var info = Gun(ShellKey, 6, 40, 8);
        var host = new WeaponInventoryHost(weapons, items, id => id == GunKey ? info : null);
        Assert.True(host.EquipWeapon(GunKey, ItemState.Plain));
        Assert.Equal(6, weapons.Clip);
        Assert.Equal(14, items.CountOf(ShellKey));
        host.UnequipWeapon();
        Assert.Equal(20, items.CountOf(ShellKey));
        Assert.Equal(0, weapons.Clip);
    }

    [Fact]
    public void Host_swapping_weapons_conserves_total_ammo()
    {
        var (items, weapons) = Rig(20);
        var shotgun = Gun(ShellKey, 6, 40, 8);
        var rifle = Gun(BulletKey, 10, 25, 1);
        var host = new WeaponInventoryHost(weapons, items, id => id == GunKey ? shotgun : rifle);
        host.EquipWeapon(GunKey, ItemState.Plain);
        host.EquipWeapon(OtherGunKey, ItemState.Plain);
        Assert.Equal(20, items.CountOf(ShellKey));
        Assert.Equal(10, weapons.Clip);
        Assert.Equal(100, items.CountOf(BulletKey) + weapons.Clip);
    }

    [Fact]
    public void Host_re_equip_of_the_held_weapon_does_not_reload_or_leak()
    {
        var (items, weapons) = Rig(20);
        var info = Gun(ShellKey, 6, 40, 8);
        var host = new WeaponInventoryHost(weapons, items, _ => info);
        host.EquipWeapon(GunKey, ItemState.Plain);
        host.EquipWeapon(GunKey, ItemState.Plain);
        Assert.Equal(6, weapons.Clip);
        Assert.Equal(14, items.CountOf(ShellKey));
    }

    [Fact]
    public void Same_key_equip_with_new_clip_and_failed_restore_conserve_ammo()
    {
        var (items, weapons) = Rig(20);
        var info = Gun(ShellKey, 6, 40, 8);
        weapons.Equip(GunKey, info);
        weapons.TryRefillClip();
        weapons.Equip(GunKey, info, 3);
        Assert.Equal(3, weapons.Clip);
        Assert.Equal(17, items.CountOf(ShellKey));

        var save = weapons.Capture();
        items.Remove(GunKey, 1);
        weapons.Restore(save, _ => info);
        Assert.Null(weapons.WeaponKey);
        Assert.Equal(0, weapons.Clip);
        Assert.Equal(20, items.CountOf(ShellKey));
    }
}
