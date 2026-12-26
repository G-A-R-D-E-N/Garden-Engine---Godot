using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public class InventoryParityTests
{
    private const string Rifle = "000001:Test.esm", Helmet = "000003:Test.esm", Gloves = "000004:Test.esm", Outfit = "000005:Test.esm",
        Boots = "000006:Test.esm", Ammo = "000008:Test.esm", AltAmmo = "00000A:Test.esm", Suit = "00000D:Test.esm";

    private const uint HelmetMask = 1u << 0, GlovesMask = (1u << 3) | (1u << 4), OutfitMask = (1u << 3) | (1u << 4) | (1u << 5), BootsMask = 1u << 9;

    private sealed class Host : IInventoryHost
    {
        public List<DroppedItem> Drops { get; } = [];
        public int Unequips { get; private set; }
        public HashSet<string> Pinned { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool EquipWeapon(string id, ItemState state) => true;
        public void UnequipWeapon() => Unequips++;
        public bool SpawnDrop(DroppedItem drop) { Drops.Add(drop); return true; }
        public IReadOnlyList<ConsumableEffect>? EffectsOf(string id) => null;
        public bool ApplyEffects(string id, IReadOnlyList<ConsumableEffect> effects) => false;
        public bool IsRemovalPrevented(string id) => Pinned.Contains(id);
    }

    private static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        reader.Add(Rifle, "WEAP", name: "Rifle").Scalars[PlayerInventoryItems.WeaponDamagePath] = "20";
        foreach (var (id, name, mask) in new[] { (Helmet, "Helmet", HelmetMask), (Gloves, "Gloves", GlovesMask), (Outfit, "Outfit", OutfitMask), (Boots, "Boots", BootsMask) })
            reader.Add(id, "ARMO", name: name).Scalars[PlayerInventoryItems.ArmorMaskPath] = mask.ToString();
        return reader;
    }

    private static (InventoryActions Actions, PlayerItems Items, PlayerEquipment Equipment, Host Host, FakeRecordReader Reader) Make()
    {
        var reader = Reader();
        var items = new PlayerItems();
        var equipment = new PlayerEquipment();
        var host = new Host();
        return (new InventoryActions(items, new RecordItems(reader), reader, equipment, host), items, equipment, host, reader);
    }

    private static InventoryModel Model(PlayerItems items, PlayerEquipment equipment, FakeRecordReader reader) =>
        new(PlayerInventoryItems.Build(items.Stacks, new RecordItems(reader), equipment, reader));

    private static InventoryItem Row(InventoryModel model, string id) => model.Items.Single(row => row.Id == id);

    [Fact]
    public void Armor_rows_keep_the_full_biped_bitmask_and_share_slots_by_overlap()
    {
        var (_, items, _, _, reader) = Make();
        foreach (var id in new[] { Outfit, Gloves, Helmet, Boots }) items.Add(id, 1);
        var model = Model(items, new PlayerEquipment(), reader);

        Assert.Equal(OutfitMask, Row(model, Outfit).EquipMask);
        Assert.NotEqual(Row(model, Outfit).EquipSlot, Row(model, Gloves).EquipSlot);
        Assert.True(Row(model, Outfit).SharesSlotWith(Row(model, Gloves)));
        Assert.True(Row(model, Gloves).SharesSlotWith(Row(model, Outfit)));
        Assert.False(Row(model, Outfit).SharesSlotWith(Row(model, Helmet)));
        Assert.False(Row(model, Outfit).SharesSlotWith(Row(model, Boots)));
    }

    [Fact]
    public void Equipping_a_full_body_outfit_unequips_overlapping_limb_armor_in_the_list_and_the_equipment()
    {
        var (actions, items, equipment, _, reader) = Make();
        foreach (var id in new[] { Helmet, Gloves, Outfit }) items.Add(id, 1);
        actions.Equip(Helmet);
        actions.Equip(Gloves);
        var model = Model(items, equipment, reader);
        Assert.True(Row(model, Gloves).Equipped);

        Assert.True(actions.Equip(Outfit).Done);
        model.SetEquipped(Outfit, true);

        Assert.Equal(new[] { Helmet, Outfit }, equipment.Armor.Select(piece => piece.Id).Order().ToArray());
        Assert.True(Row(model, Outfit).Equipped);
        Assert.False(Row(model, Gloves).Equipped);
        Assert.True(Row(model, Helmet).Equipped);
    }

    [Fact]
    public void Equipping_limb_armor_unequips_the_outfit_that_covers_it()
    {
        var (actions, items, equipment, _, reader) = Make();
        foreach (var id in new[] { Gloves, Outfit, Boots }) items.Add(id, 1);
        actions.Equip(Outfit);
        actions.Equip(Boots);

        Assert.True(actions.Equip(Gloves).Done);

        Assert.Equal(new[] { Gloves, Boots }, equipment.Armor.Select(piece => piece.Id).Order().ToArray());
        Assert.False(Row(Model(items, equipment, reader), Outfit).Equipped);
    }


    [Fact]
    public void Dropping_equipped_armor_unwears_it_and_spare_copies_keep_the_worn_one()
    {
        var (actions, items, equipment, host, reader) = Make();
        items.Add(Outfit, 1);
        items.Add(Helmet, 3);
        actions.Equip(Outfit);
        actions.Equip(Helmet);
        host.Pinned.Add(Outfit);
        Assert.False(actions.Drop(Outfit, 1).Done);
        host.Pinned.Remove(Outfit);

        Assert.True(actions.Drop(Outfit, 1).Done);
        Assert.True(actions.Drop(Helmet, 2).Done);

        Assert.Equal(Helmet, Assert.Single(equipment.Armor).Id);
        Assert.Equal(1, items.CountOf(Helmet));
        Assert.Equal(3, host.Drops.Sum(drop => drop.Count));

        var modded = new ItemState(["MOD_A"]);
        items.Add(Rifle, ItemState.Plain, 1);
        items.Add(Rifle, modded, 1);
        actions.Equip(Rifle, ItemState.Plain);
        var model = Model(items, equipment, reader);
        model.Select(model.Items.First(r => r.Id == Rifle && r.State.IsPlain).RowKey);
        var dropEvt = model.Drop(1);
        Assert.NotNull(dropEvt);
        Assert.Equal(ItemState.Plain, dropEvt.State);
    }

    [Fact]
    public void Weapon_stats_list_record_values_mod_overrides_and_sequential_range()
    {
        var reader = Reader();
        const string energyKey = "060A81:Fallout4.esm", energyAv = "0002EB:Fallout4.esm", ammoMod = "000498A2:Fallout4.esm", addMod = "00149CA4:Fallout4.esm";
        reader.Add(energyAv, "AVIF", editorId: DamageResistanceProfile.EnergyValue);
        reader.Add(energyKey, "DMGT", editorId: "dtEnergy").Scalars["DMGT\\ActorValue"] = energyAv;
        reader.Add(Ammo, "AMMO", name: "10mm Round");
        reader.Add(AltAmmo, "AMMO", name: ".308 Round");
        var rifle = reader.Records[Rifle].Scalars;
        rifle[PipBoyItemCardStats.WeaponMinRangePath] = "128";
        rifle[PipBoyItemCardStats.WeaponMaxRangePath] = "256";
        rifle[PipBoyItemCardStats.WeaponAmmoPath] = Ammo;
        reader.Add("000B01:Fallout4.esm", GmstSettings.Signature, editorId: PipBoyItemCardStats.DispRangeMaxMultSetting).Scalars[GmstSettings.FloatPath] = "1";
        reader.Add("000B02:Fallout4.esm", GmstSettings.Signature, editorId: PipBoyItemCardStats.DispRangeMinMultSetting).Scalars[GmstSettings.FloatPath] = "0";

        var stats = PlayerInventoryItems.GearStats("WEAP", reader, Rifle)!;
        Assert.Equal(new ItemStat(PlayerInventoryItems.DamageStat, 20), stats[0]);
        Assert.Contains(new ItemStat(PipBoyItemCardStats.RangeStat, 256), stats);
        Assert.Contains(new ItemStat("10mm Round", 0) { Text = "0" }, stats);
        Assert.DoesNotContain(InventoryModel.Compare(new InventoryItem("a", "A", "WEAP", 1, 1, 1) { Stats = stats }, new InventoryItem("b", "B", "WEAP", 1, 1, 1) { Stats = stats }).Rows, s => s.Name == "10mm Round");
        Assert.Equal(new[] { new ItemStat(PlayerInventoryItems.DamageStat, 20) }, PlayerInventoryItems.GearStats("WEAP", Reader(), Rifle));

        var mods = new FakeMods(new Dictionary<string, IReadOnlyList<Radicle.Interop.OmodPropertyEntry>>
        {
            [ammoMod] =
            [
                new((byte)Radicle.Interop.OmodValueType.FormInt, 0, WeaponProperty.Ammo, 0, 0, 0f, new Radicle.Interop.FormKey("Test.esm", 0x0A)),
                new((byte)Radicle.Interop.OmodValueType.FormFloat, 2, WeaponDamageChannels.DamageTypeValuesProperty, 0u, BitConverter.SingleToUInt32Bits(15f), 0f, new Radicle.Interop.FormKey("Fallout4.esm", 0x00060A81)),
                new((byte)Radicle.Interop.OmodValueType.Float, 1, WeaponProperty.MaxRange, BitConverter.SingleToUInt32Bits(0.5f), 0, 0.5f, null),
            ],
            [addMod] = [new((byte)Radicle.Interop.OmodValueType.Float, 2, WeaponProperty.MaxRange, BitConverter.SingleToUInt32Bits(128f), 0, 128f, null)],
        });
        var modded = PlayerInventoryItems.GearStats("WEAP", reader, Rifle, new ItemState([ammoMod, addMod]), mods)!;
        Assert.Contains(new ItemStat(".308 Round", 0) { Text = "0" }, modded);
        Assert.DoesNotContain(modded, stat => stat.Name == "10mm Round");
        Assert.Contains(new ItemStat(PipBoyItemCardStats.EnergyDamageStat, 15), modded);
        Assert.Contains(new ItemStat(PipBoyItemCardStats.RangeStat, 512), modded);
    }

    private sealed class FakeMods(Dictionary<string, IReadOnlyList<Radicle.Interop.OmodPropertyEntry>> entries) : IObjectModRecords
    {
        public IReadOnlyList<Radicle.Interop.OmodPropertyEntry>? Properties(string modKey) => entries.GetValueOrDefault(modKey);
    }

    [Fact]
    public void Armor_stats_and_resist_totals_include_energy_and_radiation_and_omit_empty_kinds()
    {
        var reader = Reader();
        var suit = reader.Add(Suit, "ARMO", name: "Suit").Scalars;
        suit[PlayerInventoryItems.ArmorRatingPath] = "12";
        suit[DamageResistanceRecords.EnergyPath] = "8";
        suit[DamageResistanceRecords.RadiationPath] = "30";
        reader.Records[Helmet].Scalars[PlayerInventoryItems.ArmorRatingPath] = "4";
        reader.Records[Helmet].Scalars[DamageResistanceRecords.EnergyPath] = "2";
        var equipment = new PlayerEquipment();
        equipment.Wear(Helmet, ItemState.Plain, HelmetMask);

        Assert.Equal(
            new[] { new ItemStat(PlayerInventoryItems.ResistStat, 12), new ItemStat(PipBoyItemCardStats.EnergyResistStat, 8), new ItemStat(PipBoyItemCardStats.RadiationResistStat, 30) },
            PlayerInventoryItems.GearStats("ARMO", reader, Suit));
        Assert.Equal(new[] { new DamageTotal(PlayerInventoryItems.PhysicalKind, 4), new DamageTotal(PlayerInventoryItems.EnergyKind, 2) },
            PlayerInventoryItems.ResistTotals(equipment, reader));
        equipment.Wear(Suit, ItemState.Plain, OutfitMask);
        Assert.Equal(new[] { new DamageTotal(PlayerInventoryItems.PhysicalKind, 16), new DamageTotal(PlayerInventoryItems.EnergyKind, 10), new DamageTotal(PlayerInventoryItems.RadiationKind, 30) },
            PlayerInventoryItems.ResistTotals(equipment, reader));
    }

    [Fact]
    public void World_pickup_toast_prefers_custom_name_of_dropped_item()
    {
        var store = new PlayerItems();
        var dropped = new DroppedItemStates();
        var token = dropped.Remember(new ItemState([], customName: "Kellogg's Pistol"));
        ItemTaken? taken = null;
        var pickup = new ItemPickup(store, _ => true, _ => { }, dropped: dropped) { NameOf = _ => "10mm Pistol" };
        pickup.Taken += e => taken = e;

        var result = pickup.ActivateTarget(new ActivationTarget(token, Rifle, "Weapon", new HashSet<string>(), 1, null, false));

        Assert.Equal("Kellogg's Pistol added", result.Detail);
        Assert.Equal("Kellogg's Pistol", taken?.Name);
        Assert.Equal("Kellogg's Pistol", PlayerInventoryItems.DisplayName("10mm Pistol", new ItemState([], customName: "Kellogg's Pistol"), null));
        var ledger = new ContainerLedger();
        ledger.Freeze("crate", [new ItemEntry(Rifle, new ItemState([], customName: "Kellogg's Pistol"), 1)]);
        var inv = PlacedContainerInventory.Open("crate", "base", new SingleContainer("Crate"), ledger, store, out _)!;
        var rules = new RecordContainerRules(inv, new RecordItems(Reader()));
        Assert.Equal("Kellogg's Pistol", Assert.Single(rules.ContainerStacks).Name);
        Assert.Equal("Kellogg's Pistol", Assert.Single(rules.PlayerStacks).Name);
    }

    private sealed class SingleContainer(string title) : IContainerRecords
    {
        public ContainerSetup? Read(string refKey, string baseKey) => new(title, false, false, []);
    }
}
