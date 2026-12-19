using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public class PlayerGearSyncTests
{
    const string Player = "000014:Fallout4.esm", Npc = "0000AA:Test.esm";
    const string Rifle = "000001:Test.esm", Pistol = "000002:Test.esm", Helmet = "000003:Test.esm", Hat = "000004:Test.esm",
        Chest = "000005:Test.esm", Unreadable = "000006:Test.esm";

    static readonly WeaponInfo Gun = new(new WeaponCore(9, "AMMO1", 30, 20, 100, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));

    sealed class Fixture
    {
        public readonly PlayerItems Items = new();
        public readonly PlayerEquipment Gear = new();
        public readonly WeaponController Weapons;
        public readonly InventoryEquipBinding Binding;
        public readonly ActorEquipment Script = new();
        public readonly ReferenceItemEvents Events = new(new EventRegistrations());
        public readonly LiveInventoryService Service;
        public readonly PlayerGearSync Sync;

        public Fixture(bool attach = true)
        {
            var reader = new FakeRecordReader();
            reader.Add(Rifle, "WEAP", name: "Rifle");
            reader.Add(Pistol, "WEAP", name: "Pistol");
            reader.Add(Helmet, "ARMO", name: "Helmet").Scalars[PlayerInventoryItems.ArmorMaskPath] = "1";
            reader.Add(Hat, "ARMO", name: "Hat").Scalars[PlayerInventoryItems.ArmorMaskPath] = "3";
            reader.Add(Chest, "ARMO", name: "Chest").Scalars[PlayerInventoryItems.ArmorMaskPath] = "4";
            reader.Add(Unreadable, "ARMO", name: "Unreadable");
            Weapons = new WeaponController(Items);
            var host = new WeaponInventoryHost(Weapons, Items, _ => Gun);
            Binding = new InventoryEquipBinding(new InventoryEquipDependencies(Items, Gear, Weapons, host), new InventoryEquipRecords(new RecordItems(reader), reader));
            var access = new LedgerInventoryAccess(new ContainerLedger(), Items, key => key == Player, _ => Array.Empty<InventoryStack>());
            Service = new LiveInventoryService(access, Script, new ObjectModStack(_ => null, _ => false, (_, _) => false), Events,
                SlotOf, _ => null, _ => null, (_, _) => { });
            Sync = new PlayerGearSync(Script, Player, key => key == Player, () => Gear, () => Binding);
            if (attach) Gear.Changed += Sync.Pull;
        }

        static EquipSlot? SlotOf(string item) => item switch
        {
            Rifle or Pistol => new EquipSlot(0, true),
            Helmet => new EquipSlot(1, false),
            Hat => new EquipSlot(3, false),
            Chest => new EquipSlot(4, false),
            Unreadable => new EquipSlot(8, false),
            _ => null,
        };

        public int Queued(string name) => Events.Queued.Count(queued => queued.Name == name);
    }

    [Fact]
    public void ScriptEquipPutsArmorOnThePlayersRealGear()
    {
        var f = new Fixture();
        Assert.True(f.Service.EquipItem(Player, Helmet));
        Assert.True(f.Gear.IsEquipped(Helmet));
        Assert.Equal(1u, f.Gear.Armor.Single().Mask);
        Assert.True(f.Service.IsItemEquipped(Player, Helmet));
    }

    [Fact]
    public void ScriptUnequipTakesTheArmorOffTheRealGear()
    {
        var f = new Fixture();
        f.Service.EquipItem(Player, Chest);
        Assert.True(f.Service.UnequipItem(Player, Chest));
        Assert.False(f.Gear.IsEquipped(Chest));
        Assert.Empty(f.Gear.Armor);
    }

    [Fact]
    public void ScriptEquipDisplacesOverlappingArmorOnBothSides()
    {
        var f = new Fixture();
        f.Service.EquipItem(Player, Helmet);
        f.Service.EquipItem(Player, Hat);
        Assert.Equal(new[] { Hat }, f.Gear.Armor.Select(worn => worn.Id));
        Assert.False(f.Service.IsItemEquipped(Player, Helmet));
        Assert.True(f.Service.IsItemEquipped(Player, Hat));
    }

    [Fact]
    public void ScriptUnequipAllAndSlotClearTheRealGear()
    {
        var f = new Fixture();
        f.Service.EquipItem(Player, Hat);
        f.Service.EquipItem(Player, Chest);
        f.Service.UnequipSlot(Player, 2);
        Assert.Equal(new[] { Hat }, f.Gear.Armor.Select(worn => worn.Id));
        f.Service.UnequipAll(Player);
        Assert.Empty(f.Gear.Armor);
    }

    [Fact]
    public void RemovingAWornItemTakesItOffTheRealGear()
    {
        var f = new Fixture();
        f.Service.EquipItem(Player, Chest);
        Assert.True(f.Service.RemoveItem(Player, Chest, 1));
        Assert.Empty(f.Gear.Armor);
    }

    [Fact]
    public void ScriptEquipOfAWeaponDrawsOnTheWeaponController()
    {
        var f = new Fixture();
        f.Service.EquipItem(Player, Rifle);
        Assert.Equal(Rifle, f.Weapons.WeaponKey);
        Assert.Equal(Rifle, f.Gear.Weapon?.Id);
        f.Service.EquipItem(Player, Pistol);
        Assert.Equal(Pistol, f.Weapons.WeaponKey);
        Assert.False(f.Service.IsItemEquipped(Player, Rifle));
        f.Service.UnequipItem(Player, Pistol);
        Assert.Null(f.Weapons.WeaponKey);
        Assert.Null(f.Gear.Weapon);
    }

    [Fact]
    public void PipBoyEquipIsVisibleToScriptIsEquipped()
    {
        var f = new Fixture();
        f.Items.Add(Helmet, 1);
        f.Items.Add(Rifle, 1);
        Assert.True(f.Binding.Handle(new InventoryEvent(InventoryEventKind.Equip, Helmet))!.Done);
        Assert.True(f.Binding.Handle(new InventoryEvent(InventoryEventKind.Equip, Rifle))!.Done);
        Assert.True(f.Service.IsItemEquipped(Player, Helmet));
        Assert.True(f.Service.IsItemEquipped(Player, Rifle));
        Assert.True(f.Binding.Handle(new InventoryEvent(InventoryEventKind.Unequip, Helmet))!.Done);
        Assert.False(f.Service.IsItemEquipped(Player, Helmet));
        Assert.True(f.Binding.Handle(new InventoryEvent(InventoryEventKind.Unequip, Rifle))!.Done);
        Assert.False(f.Service.IsItemEquipped(Player, Rifle));
    }

    [Fact]
    public void PipBoyEquipDisplacingAPieceRemovesItFromTheScriptStore()
    {
        var f = new Fixture();
        f.Items.Add(Helmet, 1);
        f.Items.Add(Hat, 1);
        f.Binding.Handle(new InventoryEvent(InventoryEventKind.Equip, Helmet));
        f.Binding.Handle(new InventoryEvent(InventoryEventKind.Equip, Hat));
        Assert.False(f.Service.IsItemEquipped(Player, Helmet));
        Assert.True(f.Service.IsItemEquipped(Player, Hat));
        Assert.Equal(new[] { Hat }, f.Script.WornBy(Player));
    }

    [Fact]
    public void GearWornBeforeTheSyncExistedReachesTheScriptStoreOnPull()
    {
        var f = new Fixture(attach: false);
        f.Items.Add(Chest, 1);
        f.Gear.Wear(Chest, ItemState.Plain, 4);
        Assert.False(f.Service.IsItemEquipped(Player, Chest));
        f.Sync.Pull();
        Assert.True(f.Service.IsItemEquipped(Player, Chest));
        Assert.Equal(4u, f.Script.OccupiedMask(Player));
    }

    [Fact]
    public void OtherActorsNeverTouchThePlayersGear()
    {
        var f = new Fixture();
        f.Items.Add(Helmet, 1);
        f.Binding.Handle(new InventoryEvent(InventoryEventKind.Equip, Helmet));
        Assert.True(f.Service.AddItem(Npc, Chest, 1));
        Assert.True(f.Service.EquipItem(Npc, Chest));
        Assert.True(f.Service.IsItemEquipped(Npc, Chest));
        Assert.Equal(new[] { Helmet }, f.Gear.Armor.Select(worn => worn.Id));
        Assert.False(f.Script.IsEquipped(Npc, Helmet));
    }

    [Fact]
    public void OneScriptEquipQueuesExactlyOneEquippedEventAndNeverLoops()
    {
        var f = new Fixture();
        f.Service.EquipItem(Player, Hat);
        Assert.Equal(1, f.Queued(ReferenceItemEvents.Equipped));
        Assert.Equal(0, f.Queued(ReferenceItemEvents.Unequipped));
        f.Service.EquipItem(Player, Helmet);
        Assert.Equal(2, f.Queued(ReferenceItemEvents.Equipped));
        Assert.Equal(1, f.Queued(ReferenceItemEvents.Unequipped));
    }

    [Fact]
    public void PipBoyEquipQueuesNoScriptItemEvents()
    {
        var f = new Fixture();
        f.Items.Add(Helmet, 1);
        f.Binding.Handle(new InventoryEvent(InventoryEventKind.Equip, Helmet));
        Assert.Equal(0, f.Events.Pending);
    }

    [Fact]
    public void ALaterScriptChangeKeepsAWeaponTheControllerHeldBeforeTheSync()
    {
        var f = new Fixture();
        f.Items.Add(Rifle, 1);
        Assert.True(f.Weapons.Equip(Rifle, Gun, 0, ItemState.Plain));
        f.Service.EquipItem(Player, Helmet);
        f.Service.EquipItem(Player, Chest);
        Assert.Equal(Rifle, f.Weapons.WeaponKey);
        Assert.True(f.Service.IsItemEquipped(Player, Rifle));
        Assert.Equal(2, f.Gear.Armor.Count);
    }

    [Fact]
    public void ModdedItemsStayWornAfterThePipBoyReconciles()
    {
        var f = new Fixture();
        f.Items.DefaultState = _ => new ItemState(["mod"]);
        f.Service.EquipItem(Player, Chest);
        var state = f.Items.Entries.Single(entry => entry.Id == Chest).State;
        Assert.False(state.IsPlain);
        f.Binding.NewModel();
        Assert.True(f.Gear.IsEquipped(Chest, state));
        Assert.True(f.Service.IsItemEquipped(Player, Chest));
    }

    [Fact]
    public void AnEquipThePipBoyRefusesIsRolledBackOutOfTheScriptStore()
    {
        var f = new Fixture();
        Assert.False(f.Service.EquipItem(Player, Unreadable));
        Assert.Empty(f.Gear.Armor);
        Assert.False(f.Service.IsItemEquipped(Player, Unreadable));
        Assert.Equal(0, f.Queued(ReferenceItemEvents.Equipped));
    }

    [Fact]
    public void ReleasingTheSessionStoreStopsSyncingIt()
    {
        var f = new Fixture();
        PlayerGearSync.Current = f.Sync;
        PlayerGearSync.Release(new ActorEquipment());
        Assert.Same(f.Sync, PlayerGearSync.Current);
        PlayerGearSync.Release(f.Script);
        Assert.Null(PlayerGearSync.Current);
        f.Script.Equip(Player, Helmet, new EquipSlot(1, false), false);
        Assert.False(f.Gear.IsEquipped(Helmet));
    }

    [Fact]
    public void ScriptPreventRemovalAndPreventEquipHoldAgainstTheRealGear()
    {
        var f = new Fixture();
        Assert.True(f.Service.EquipItem(Player, Chest, preventRemoval: true));
        Assert.True(f.Gear.IsEquipped(Chest));
        f.Binding.Handle(new InventoryEvent(InventoryEventKind.Unequip, Chest));
        f.Sync.Pull();
        Assert.True(f.Gear.IsEquipped(Chest));
        Assert.True(f.Service.IsItemEquipped(Player, Chest));

        var g = new Fixture();
        Assert.True(g.Service.EquipItem(Player, Helmet));
        Assert.True(g.Service.UnequipItem(Player, Helmet, preventEquip: true));
        Assert.False(g.Gear.IsEquipped(Helmet));
        g.Sync.Pull();
        Assert.False(g.Gear.IsEquipped(Helmet));
        Assert.False(g.Script.IsEquipped(Player, Helmet));
    }

    [Fact]
    public void BlockedPieceAlreadyOnRealGearIsRemovedOnPull()
    {
        var f = new Fixture();
        Assert.True(f.Service.EquipItem(Player, Helmet));
        Assert.True(f.Gear.IsEquipped(Helmet));
        f.Script.Unequip(Player, Helmet, preventEquip: true);
        f.Gear.Wear(Helmet, ItemState.Plain, 1);
        f.Sync.Pull();
        Assert.False(f.Gear.IsEquipped(Helmet));
        Assert.False(f.Script.IsEquipped(Player, Helmet));
        Assert.True(f.Script.IsEquipBlocked(Player, Helmet));
    }

    [Fact]
    public void PinnedPieceCannotBeDisplacedByPipBoyEquip()
    {
        var f = new Fixture();
        f.Items.Add(Helmet, 1);
        f.Items.Add(Hat, 1);
        Assert.True(f.Service.EquipItem(Player, Helmet, preventRemoval: true));
        Assert.True(f.Gear.IsEquipped(Helmet));
        f.Binding.Handle(new InventoryEvent(InventoryEventKind.Equip, Hat));
        f.Sync.Pull();
        Assert.True(f.Gear.IsEquipped(Helmet));
        Assert.False(f.Gear.IsEquipped(Hat));
        Assert.True(f.Script.IsEquipped(Player, Helmet));
        Assert.True(f.Script.IsRemovalPrevented(Player, Helmet));
        Assert.False(f.Script.IsEquipped(Player, Hat));
    }

    [Fact]
    public void PreventEquipPieceCurrentlyOnRealGearIsRemovedCleanlyWithoutDuplication()
    {
        var f = new Fixture(attach: false);
        f.Items.Add(Rifle, 1);
        f.Items.Add(Helmet, 1);
        Assert.True(f.Service.EquipItem(Player, Helmet));
        Assert.True(f.Service.EquipItem(Player, Rifle));
        Assert.True(f.Gear.IsEquipped(Rifle));
        Assert.True(f.Service.UnequipItem(Player, Rifle, preventEquip: true));
        Assert.False(f.Gear.IsEquipped(Rifle));
        Assert.Null(f.Weapons.WeaponKey);
        f.Gear.SetWeapon(Rifle, ItemState.Plain);
        Assert.True(f.Gear.IsEquipped(Rifle));
        var before = f.Queued(ReferenceItemEvents.Equipped);
        f.Sync.Pull();
        Assert.False(f.Gear.IsEquipped(Rifle));
        Assert.Null(f.Weapons.WeaponKey);
        Assert.Equal(before, f.Queued(ReferenceItemEvents.Equipped));
        Assert.True(f.Script.IsEquipBlocked(Player, Rifle));
    }

    [Fact]
    public void PinnedEquipThroughGearSyncRaisesNoDuplicateEquippedEvent()
    {
        var f = new Fixture();
        Assert.True(f.Service.EquipItem(Player, Chest, preventRemoval: true));
        Assert.Equal(1, f.Queued(ReferenceItemEvents.Equipped));
        f.Binding.Handle(new InventoryEvent(InventoryEventKind.Unequip, Chest));
        var afterUnequipBeforePull = f.Queued(ReferenceItemEvents.Equipped);
        f.Sync.Pull();
        Assert.True(f.Gear.IsEquipped(Chest));
        Assert.True(f.Service.IsItemEquipped(Player, Chest));
        Assert.Equal(afterUnequipBeforePull, f.Queued(ReferenceItemEvents.Equipped));
        f.Sync.Pull();
        Assert.Equal(afterUnequipBeforePull, f.Queued(ReferenceItemEvents.Equipped));
    }

    [Fact]
    public void PipBoyMirrorDoesNotDisplaceAPinnedPieceOrReequipABlockedOne()
    {
        var f = new Fixture(attach: false);
        f.Items.Add(Helmet, 1);
        f.Items.Add(Hat, 1);
        f.Items.Add(Chest, 1);
        Assert.True(f.Service.EquipItem(Player, Helmet, preventRemoval: true));
        Assert.True(f.Service.EquipItem(Player, Chest));
        f.Script.Unequip(Player, Chest, true);
        f.Gear.Wear(Hat, ItemState.Plain, 3);
        f.Gear.Wear(Chest, ItemState.Plain, 4);
        f.Sync.Pull();
        Assert.True(f.Gear.IsEquipped(Helmet));
        Assert.False(f.Gear.IsEquipped(Hat));
        Assert.False(f.Gear.IsEquipped(Chest));
        Assert.True(f.Script.IsEquipped(Player, Helmet));
        Assert.True(f.Script.IsRemovalPrevented(Player, Helmet));
        Assert.False(f.Script.IsEquipped(Player, Hat));
        Assert.False(f.Script.IsEquipped(Player, Chest));
        Assert.True(f.Script.IsEquipBlocked(Player, Chest));
    }

    [Fact]
    public void RealGearReportsOnlyRealChanges()
    {
        var gear = new PlayerEquipment();
        var items = new PlayerItems();
        var raised = 0;
        gear.Changed += () => raised++;
        gear.SetWeapon(Rifle, ItemState.Plain);
        gear.SetWeapon(Rifle, ItemState.Plain);
        Assert.Equal(1, raised);
        gear.Reconcile(items);
        Assert.Null(gear.Weapon);
        Assert.Equal(2, raised);
        gear.Reconcile(items);
        gear.ClearWeapon();
        Assert.False(gear.Remove(Helmet));
        gear.Clear();
        Assert.Equal(2, raised);
        gear.Wear(Helmet, ItemState.Plain, 1);
        Assert.Equal(3, raised);
        Assert.True(gear.Remove(Helmet));
        Assert.Equal(4, raised);
    }
}
