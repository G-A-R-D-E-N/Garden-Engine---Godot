namespace OpenCw.Ui.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using OmodPropertyEntry = Radicle.Interop.OmodPropertyEntry;

public sealed class OmodDoorwayTests
{
    private const string Damage = "000B01:Fallout4.esm";
    private const string Mag = "000B03:Fallout4.esm";
    private const string Broken = "000B04:Fallout4.esm";

    private static uint F(float v) => BitConverter.SingleToUInt32Bits(v);

    private static OmodPropertyEntry Row(byte type, byte fn, ushort prop, uint v1) => new(type, fn, prop, v1, 0, 0f, null);

    private static WeaponInfo Rifle() => new(new WeaponCore(9, "AMMO1", 30, 20, 100, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(5, 0, 0), WeaponTimingFlags.None), new WeaponLinks(null, null, null));

    private static FakeRecordReader Feed()
    {
        var reader = new FakeRecordReader();
        reader.Add(Damage, "OMOD", "mod_damage").OmodRows = [Row(1, 1, WeaponProperty.AttackDamage, F(0.25f))];
        reader.Add(Mag, "OMOD", "mod_mag").OmodRows = [Row(0, 2, WeaponProperty.AmmoCapacity, 10)];
        reader.Add(Broken, "OMOD", "mod_broken");
        reader.Failing.Add(Broken);
        return reader;
    }

    [Fact]
    public void ReaderRowsPassThroughTheDoorway()
    {
        var reader = Feed();
        var mods = new RadicleObjectMods(reader.OmodProperties);
        var rows = mods.Properties(Damage);
        Assert.NotNull(rows);
        Assert.Equal(Row(1, 1, WeaponProperty.AttackDamage, F(0.25f)), Assert.Single(rows!));
        Assert.Equal([Damage], reader.OmodCalls);
    }

    [Fact]
    public void MissingAndFailingRowsReadAsNull()
    {
        var reader = Feed();
        var mods = new RadicleObjectMods(reader.OmodProperties);
        Assert.Null(mods.Properties("000B99:Fallout4.esm"));
        Assert.Null(mods.Properties(Broken));
        Assert.Equal(["000B99:Fallout4.esm", Broken], reader.OmodCalls);
    }

    [Fact]
    public void NullReaderReadsAsNull()
    {
        var mods = new RadicleObjectMods(_ => null);
        Assert.Null(mods.Properties(Damage));
    }

    [Fact]
    public void ModdedWeaponUsesReaderRows()
    {
        var reader = Feed();
        var store = new PlayerItems();
        store.Add("AMMO1", 50);
        var c = new WeaponController(store, mods: new RadicleObjectMods(reader.OmodProperties));
        Assert.True(c.Equip("W", Rifle(), clip: 100, item: new ItemState([Mag, Damage, Broken])));
        Assert.Equal(25, c.Weapon!.BaseDamage);
        Assert.Equal(40, c.Weapon.Capacity);
        Assert.Equal(40, c.Clip);
    }
}
}
