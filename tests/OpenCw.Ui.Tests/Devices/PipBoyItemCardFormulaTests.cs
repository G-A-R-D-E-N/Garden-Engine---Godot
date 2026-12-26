using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{
public class PipBoyItemCardFormulaTests
{
    private const string PistolId = "000100:Test.esm";
    private const string BoltRifleId = "000101:Test.esm";
    private const string SwordId = "000102:Test.esm";
    private const string Ammo10mmId = "000200:Test.esm";
    private const string Ammo308Id = "000201:Test.esm";
    private const string NonPlayableAmmoId = "000202:Test.esm";
    private const string FusionCoreId = "000203:Test.esm";
    private const string AimModelId = "000300:Test.esm";
    private const string ZoomId = "000301:Test.esm";
    private const string EnergyDmgtId = "000400:Test.esm";
    private const string RadDmgtId = "000401:Test.esm";
    private const string PoisonDmgtId = "000402:Test.esm";
    private const string EnergyResistAvId = "000410:Test.esm";
    private const string RadResistAvId = "000411:Test.esm";
    private const string PoisonResistAvId = "000412:Test.esm";
    private const string PowerArmorTorsoId = "000500:Test.esm";
    private const string PowerArmorModId = "000501:Test.esm";
    private const string JunkFanId = "000600:Test.esm";
    private const string ScrewsId = "000601:Test.esm";
    private const string SteelId = "000602:Test.esm";

    private static FakeRecordReader CreateFullReader()
    {
        var reader = new FakeRecordReader();
        AddGmst(reader, "000900:Test.esm", PipBoyItemCardStats.DispRoFMultSetting, 10.0);
        AddGmst(reader, "000901:Test.esm", PipBoyItemCardStats.DispRangeMaxMultSetting, 0.0468);
        AddGmst(reader, "000902:Test.esm", PipBoyItemCardStats.DispRangeMinMultSetting, 0.0);
        AddGmst(reader, "000903:Test.esm", PipBoyItemCardStats.AccuracyConeMinSetting, 0.0);
        AddGmst(reader, "000904:Test.esm", PipBoyItemCardStats.AccuracyConeMaxSetting, 20.0);
        AddGmst(reader, "000905:Test.esm", PipBoyItemCardStats.AccuracyConeWeightSetting, 0.5);
        AddGmst(reader, "000906:Test.esm", PipBoyItemCardStats.AccuracyRecoilMinSetting, 0.0);
        AddGmst(reader, "000907:Test.esm", PipBoyItemCardStats.AccuracyRecoilMaxSetting, 10.0);
        AddGmst(reader, "000908:Test.esm", PipBoyItemCardStats.AccuracyRecoilWeightSetting, 0.3);
        AddGmst(reader, "000909:Test.esm", PipBoyItemCardStats.AccuracyFovMinSetting, 1.0);
        AddGmst(reader, "00090A:Test.esm", PipBoyItemCardStats.AccuracyFovMaxSetting, 12.0);
        AddGmst(reader, "00090B:Test.esm", PipBoyItemCardStats.AccuracyFovWeightSetting, 0.2);
        AddGmst(reader, "00090C:Test.esm", PipBoyItemCardStats.VatsMeleeChanceSetting, 0.95);

        reader.Add(EnergyResistAvId, "AVIF", editorId: "EnergyResist");
        reader.Add(RadResistAvId, "AVIF", editorId: "RadResist");
        reader.Add(PoisonResistAvId, "AVIF", editorId: "PoisonResist");
        reader.Add(EnergyDmgtId, "DMGT", editorId: "dtEnergy").Scalars["DMGT\\ActorValue"] = EnergyResistAvId;
        reader.Add(RadDmgtId, "DMGT", editorId: "dtRadiation").Scalars["DMGT\\ActorValue"] = RadResistAvId;
        reader.Add(PoisonDmgtId, "DMGT", editorId: "dtPoison").Scalars["DMGT\\ActorValue"] = PoisonResistAvId;

        var ammo10 = reader.Add(Ammo10mmId, "AMMO", name: "10mm Round");
        ammo10.Scalars[PipBoyItemCardStats.AmmoShortNamePath] = "10mm";
        ammo10.Scalars[PipBoyItemCardStats.AmmoDamagePath] = "2";

        var ammo308 = reader.Add(Ammo308Id, "AMMO", name: ".308 Round");
        ammo308.Scalars[PipBoyItemCardStats.AmmoShortNamePath] = ".308";

        var npAmmo = reader.Add(NonPlayableAmmoId, "AMMO", name: "NPC Ammo");
        npAmmo.Scalars[PipBoyItemCardStats.AmmoShortNamePath] = "NPC";
        npAmmo.Scalars[PipBoyItemCardStats.AmmoFlagsPath] = "2";

        var core = reader.Add(FusionCoreId, "AMMO", name: "Fusion Core");
        core.Scalars[PipBoyItemCardStats.AmmoHealthPath] = "500";

        var aim = reader.Add(AimModelId, "AMDL");
        aim.Scalars[PipBoyItemCardStats.AimMinConePath] = "2";
        aim.Scalars[PipBoyItemCardStats.AimMaxConePath] = "6";
        aim.Scalars[PipBoyItemCardStats.AimIronSightsMultPath] = "0.5";
        aim.Scalars[PipBoyItemCardStats.AimRecoilMinPath] = "1";
        aim.Scalars[PipBoyItemCardStats.AimRecoilMaxPath] = "3";
        aim.Scalars[PipBoyItemCardStats.AimRunawayShotsPath] = "4";

        reader.Add(ZoomId, "ZOOM").Scalars[PipBoyItemCardStats.ZoomFovMultPath] = "6.5";

        var pistol = reader.Add(PistolId, "WEAP", name: "10mm Pistol");
        pistol.Scalars[PlayerInventoryItems.WeaponDamagePath] = "18";
        pistol.Scalars[PipBoyItemCardStats.WeaponAmmoPath] = Ammo10mmId;
        pistol.Scalars[PipBoyItemCardStats.WeaponAnimationTypePath] = "9";
        pistol.Scalars[PipBoyItemCardStats.WeaponSpeedPath] = "1";
        pistol.Scalars[PipBoyItemCardStats.WeaponAttackDelayPath] = "0.25";
        pistol.Scalars[PipBoyItemCardStats.WeaponMinRangePath] = "100";
        pistol.Scalars[PipBoyItemCardStats.WeaponMaxRangePath] = "1000";
        pistol.Scalars[PipBoyItemCardStats.WeaponAccuracyBonusPath] = "5";
        pistol.Scalars[PipBoyItemCardStats.WeaponAimModelPath] = AimModelId;
        pistol.Scalars[PipBoyItemCardStats.WeaponZoomPath] = ZoomId;
        pistol.Lists["WEAP\\DamageType"] = [EnergyDmgtId, RadDmgtId];
        pistol.Lists["WEAP\\DamageAmount"] = ["12", "5"];

        var bolt = reader.Add(BoltRifleId, "WEAP", name: "Hunting Rifle");
        bolt.Scalars[PlayerInventoryItems.WeaponDamagePath] = "37";
        bolt.Scalars[PipBoyItemCardStats.WeaponAmmoPath] = Ammo308Id;
        bolt.Scalars[PipBoyItemCardStats.WeaponAnimationTypePath] = "9";
        bolt.Scalars[PipBoyItemCardStats.WeaponSpeedPath] = "1";
        bolt.Scalars[PipBoyItemCardStats.WeaponFlagsPath] = (1u << 22).ToString(CultureInfo.InvariantCulture);
        bolt.Scalars[PipBoyItemCardStats.WeaponFireSecondsPath] = "0.5";
        bolt.Scalars[PipBoyItemCardStats.WeaponBoltSecondsPath] = "1.5";

        var sword = reader.Add(SwordId, "WEAP", name: "Combat Knife");
        sword.Scalars[PlayerInventoryItems.WeaponDamagePath] = "14";
        sword.Scalars[PipBoyItemCardStats.WeaponAnimationTypePath] = "2";
        sword.Scalars[PipBoyItemCardStats.WeaponMeleeSpeedPath] = "3";
        sword.Scalars[PipBoyItemCardStats.WeaponAttackDelayPath] = "0.2";
        sword.Scalars[PipBoyItemCardStats.WeaponMaxRangePath] = "500";
        sword.Scalars[PipBoyItemCardStats.WeaponAimModelPath] = AimModelId;

        var pa = reader.Add(PowerArmorTorsoId, "ARMO", name: "T-60 Torso");
        pa.Scalars[PlayerInventoryItems.ArmorRatingPath] = "120";
        pa.Scalars[DamageResistanceRecords.EnergyPath] = "90";
        pa.Scalars[DamageResistanceRecords.RadiationPath] = "300";
        pa.Scalars[DamageResistanceRecords.PoisonPath] = "15";
        pa.Scalars[PipBoyItemCardStats.ArmorHealthPath] = "100";
        pa.Scalars[PlayerInventoryItems.ArmorMaskPath] = "1";

        reader.Add(PowerArmorModId, "OMOD", name: "Titanium Plating").OmodRows =
        [
            new OmodPropertyEntry((byte)OmodValueType.Int, 2, DamageResistanceRecords.ArmorRatingProperty, 30, 0, 0, null),
            new OmodPropertyEntry((byte)OmodValueType.Float, 2, 11, BitConverter.SingleToUInt32Bits(20f), 0, 0, null),
            new OmodPropertyEntry((byte)OmodValueType.FormInt, 2, DamageResistanceRecords.ArmorDamageTypeValuesProperty, 0x000400, 25, 0, new FormKey("Test.esm", 0x000400)),
        ];

        reader.Add(ScrewsId, "CMPO", name: "Screws");
        reader.Add(SteelId, "CMPO", name: "Steel");
        reader.Add(JunkFanId, "MISC", name: "Desk Fan").Parts((ScrewsId, 2), (SteelId, 3));

        return reader;
    }

    private static void AddGmst(FakeRecordReader reader, string key, string editorId, double value)
    {
        reader.Add(key, GmstSettings.Signature, editorId: editorId)
            .Scalars[GmstSettings.FloatPath] = value.ToString("R", CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Ranged_weapon_computes_exact_gmst_formulas_multi_damage_and_ammo_count()
    {
        var reader = CreateFullReader();
        var entries = new[]
        {
            new ItemEntry(PistolId, ItemState.Plain, 1),
            new ItemEntry(Ammo10mmId, ItemState.Plain, 42),
            new ItemEntry(BoltRifleId, ItemState.Plain, 1),
        };
        var built = PlayerInventoryItems.BuildEntries(entries, new RecordItems(reader), reader: reader);
        var pistol = built.Single(i => i.Id == PistolId).StatList.ToDictionary(s => s.Name);

        Assert.Equal(20.0, pistol[PlayerInventoryItems.DamageStat].Value, 4);
        Assert.Equal(12.0, pistol[PipBoyItemCardStats.EnergyDamageStat].Value, 4);
        Assert.Equal(5.0, pistol[PipBoyItemCardStats.RadiationDamageStat].Value, 4);
        Assert.Equal(42.0, pistol["10mm"].Value, 4);
        Assert.Equal(40.0, pistol[PipBoyItemCardStats.FireRateStat].Value, 4);
        Assert.Equal(46.8, pistol[PipBoyItemCardStats.RangeStat].Value, 4);

        var expectedCone = 1.0 - ((2.0 + 6.0) * 0.5 / 20.0);
        var expectedRecoil = 1.0 - (((1.0 + 3.0) * 4.0 / 4.0) / 10.0);
        var expectedFov = (6.5 - 1.0) / (12.0 - 1.0);
        var expectedAcc = (0.5 * expectedCone + 0.3 * expectedRecoil + 0.2 * expectedFov + 0.05) * 100.0;
        Assert.Equal(expectedAcc, pistol[PipBoyItemCardStats.AccuracyStat].Value, 4);

        var bolt = built.Single(i => i.Id == BoltRifleId).StatList.ToDictionary(s => s.Name);
        Assert.Equal(5.0, bolt[PipBoyItemCardStats.FireRateStat].Value, 4);
        Assert.Equal(0.0, bolt[".308"].Value, 4);
    }

    [Fact]
    public void Ranged_weapon_omits_gmst_rows_when_gmsts_are_missing_and_hides_non_playable_ammo()
    {
        var reader = new FakeRecordReader();
        var npAmmo = reader.Add(NonPlayableAmmoId, "AMMO", name: "Hidden");
        npAmmo.Scalars[PipBoyItemCardStats.AmmoFlagsPath] = "2";
        var gun = reader.Add(PistolId, "WEAP", name: "Bare Gun");
        gun.Scalars[PlayerInventoryItems.WeaponDamagePath] = "15";
        gun.Scalars[PipBoyItemCardStats.WeaponAmmoPath] = NonPlayableAmmoId;
        gun.Scalars[PipBoyItemCardStats.WeaponAnimationTypePath] = "9";
        gun.Scalars[PipBoyItemCardStats.WeaponAttackDelayPath] = "0.2";
        gun.Scalars[PipBoyItemCardStats.WeaponMaxRangePath] = "500";
        gun.Scalars[PipBoyItemCardStats.WeaponAimModelPath] = AimModelId;

        var stats = PlayerInventoryItems.GearStats("WEAP", reader, PistolId);
        var only = Assert.Single(stats!);
        Assert.Equal(PlayerInventoryItems.DamageStat, only.Name);
        Assert.Equal(15.0, only.Value);
    }

    [Fact]
    public void Weapon_omods_fold_typed_damage_range_fire_rate_ammo_and_totals()
    {
        var reader = CreateFullReader();
        var mods = new RadicleObjectMods(_ =>
        [
            new OmodPropertyEntry((byte)OmodValueType.FormFloat, 2, WeaponDamageChannels.DamageTypeValuesProperty, 0x000402, BitConverter.SingleToUInt32Bits(7f), 0, new FormKey("Test.esm", 0x000402)),
            new OmodPropertyEntry((byte)OmodValueType.Float, 2, WeaponProperty.MaxRange, BitConverter.SingleToUInt32Bits(1000f), 0, 0, null),
            new OmodPropertyEntry((byte)OmodValueType.FormInt, 0, WeaponProperty.Ammo, 0x000201, 0, 0, new FormKey("Test.esm", 0x000201)),
        ]);
        var state = new ItemState(["mod1"]);
        var stats = PlayerInventoryItems.GearStats("WEAP", reader, PistolId, state, mods)!.ToDictionary(s => s.Name);

        Assert.Equal(18.0, stats[PlayerInventoryItems.DamageStat].Value, 4);
        Assert.Equal(7.0, stats[PipBoyItemCardStats.PoisonDamageStat].Value, 4);
        Assert.Equal(93.6, stats[PipBoyItemCardStats.RangeStat].Value, 4);
        Assert.True(stats.ContainsKey(".308"));
        Assert.False(stats.ContainsKey("10mm"));

        var equipment = new PlayerEquipment();
        equipment.SetWeapon(PistolId, state);
        var totals = PlayerInventoryItems.DamageTotals(equipment, reader, mods)!.ToDictionary(t => t.Kind);
        Assert.Equal(18.0, totals[PlayerInventoryItems.PhysicalKind].Value, 4);
        Assert.Equal(12.0, totals[PipBoyItemCardStats.EnergyKind].Value, 4);
        Assert.Equal(5.0, totals[PipBoyItemCardStats.RadiationKind].Value, 4);
        Assert.Equal(7.0, totals[PipBoyItemCardStats.PoisonKind].Value, 4);
    }

    [Fact]
    public void Accuracy_counts_a_mods_zoom_fov_rows()
    {
        var reader = CreateFullReader();
        var add = new OmodPropertyEntry((byte)OmodValueType.Float, 2, WeaponProperty.FovMult, BitConverter.SingleToUInt32Bits(1f), 0, 0, null);

        var plain = PipBoyItemCardStats.ComputeAccuracyScore(reader, PistolId, [], 4)!.Value;
        var zoomed = PipBoyItemCardStats.ComputeAccuracyScore(reader, PistolId, [add], 4)!.Value;

        Assert.Equal(0.2 / 11.0, zoomed - plain, 4);
    }

    [Fact]
    public void Melee_weapon_shows_speed_label_instead_of_ranged_stats_and_vats_melee_accuracy_uses_gmst()
    {
        var reader = CreateFullReader();
        var stats = PlayerInventoryItems.GearStats("WEAP", reader, SwordId)!.ToDictionary(s => s.Name);

        Assert.Equal("Fast", stats[PipBoyItemCardStats.SpeedStat].DisplayValue);
        Assert.Equal(3.0, stats[PipBoyItemCardStats.SpeedStat].Value);
        Assert.False(stats.ContainsKey(PipBoyItemCardStats.FireRateStat));
        Assert.False(stats.ContainsKey(PipBoyItemCardStats.RangeStat));
        Assert.False(stats.ContainsKey(PipBoyItemCardStats.AccuracyStat));

        Assert.Equal("Very Slow", PipBoyItemCardStats.MeleeSpeedLabel(0));
        Assert.Equal("Slow", PipBoyItemCardStats.MeleeSpeedLabel(1));
        Assert.Equal("Medium", PipBoyItemCardStats.MeleeSpeedLabel(2));
        Assert.Equal("Fast", PipBoyItemCardStats.MeleeSpeedLabel(3));
        Assert.Equal("Very Fast", PipBoyItemCardStats.MeleeSpeedLabel(4));

        var bareMelee = reader.Add("000109:Test.esm", "WEAP", name: "Bat");
        bareMelee.Scalars[PipBoyItemCardStats.WeaponAnimationTypePath] = "5";
        Assert.Equal(0.95, PipBoyItemCardStats.ComputeAccuracyScore(reader, "000109:Test.esm", [], 0));
    }

    [Fact]
    public void Armor_resists_power_armor_health_fusion_core_charge_misc_components_and_item_card_rendering()
    {
        var reader = CreateFullReader();
        var paState = new ItemState([PowerArmorModId], condition: 0.75);
        var paStats = PlayerInventoryItems.GearStats("ARMO", reader, PowerArmorTorsoId, paState)!.ToDictionary(s => s.Name);

        Assert.Equal(150.0, paStats[PlayerInventoryItems.ResistStat].Value, 4);
        Assert.Equal(115.0, paStats[PipBoyItemCardStats.EnergyResistStat].Value, 4);
        Assert.Equal(300.0, paStats[PipBoyItemCardStats.RadiationResistStat].Value, 4);
        Assert.Equal(15.0, paStats[PipBoyItemCardStats.PoisonResistStat].Value, 4);
        Assert.Equal("90/120", paStats[PipBoyItemCardStats.HealthStat].DisplayValue);
        Assert.Equal(90.0, paStats[PipBoyItemCardStats.HealthStat].Value);

        var equipment = new PlayerEquipment();
        equipment.Wear(PowerArmorTorsoId, paState, 1u);
        var resistTotals = PlayerInventoryItems.ResistTotals(equipment, reader)!.ToDictionary(t => t.Kind);
        Assert.Equal(150.0, resistTotals[PlayerInventoryItems.PhysicalKind].Value, 4);
        Assert.Equal(115.0, resistTotals[PipBoyItemCardStats.EnergyKind].Value, 4);
        Assert.Equal(300.0, resistTotals[PipBoyItemCardStats.RadiationKind].Value, 4);
        Assert.Equal(15.0, resistTotals[PipBoyItemCardStats.PoisonKind].Value, 4);

        var coreState = new ItemState([], condition: 0.64);
        var coreStats = PlayerInventoryItems.GearStats("AMMO", reader, FusionCoreId, coreState)!;
        var charge = Assert.Single(coreStats);
        Assert.Equal(PipBoyItemCardStats.ChargeStat, charge.Name);
        Assert.Equal("64/100", charge.DisplayValue);
        Assert.Null(PlayerInventoryItems.GearStats("AMMO", reader, Ammo10mmId));

        var junkStats = PlayerInventoryItems.GearStats("MISC", reader, JunkFanId)!;
        Assert.Equal([new ItemStat("Screws", 2), new ItemStat("Steel", 3)], junkStats);

        var view = new InventoryListView(new InventoryModel(
        [
            new InventoryItem(PowerArmorTorsoId, "T-60 Torso", "Apparel", 20, 400) { Stats = [paStats[PipBoyItemCardStats.HealthStat]] },
        ]));
        view.SelectTab(1);
        var bindings = PipboyInvArt.Page(view);
        var healthCard = bindings.Sprites.Single(s => s.Overrides is not null && s.Overrides[ItemCardArt.LabelField].Text == PipBoyItemCardStats.HealthStat);
        Assert.Equal("90/120", healthCard.Overrides![ItemCardArt.ValueField].Text);
    }
}
}
