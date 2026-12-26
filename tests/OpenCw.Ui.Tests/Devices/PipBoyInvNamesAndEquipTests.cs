using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PipBoyInvNamesAndEquipTests
{
    [Fact]
    public void DisplayNameDropsOnlyStockOmodsFromDataAndKeepsEnglishLookalikes()
    {
        var reader = new FakeRecordReader();
        var weapon = reader.Add("00000010:Fallout4.esm", "WEAP", name: "10mm");
        reader.Add("00000001:Fallout4.esm", "OMOD", name: "Standard Grip");
        reader.Add("00000002:Fallout4.esm", "OMOD", name: "No Muzzle");
        reader.Add("00000005:Fallout4.esm", "OMOD", name: "Short Barrel");
        reader.Add("00000009:Fallout4.esm", "OMOD", editorId: "mod_10mm_Internal_Null");
        weapon.Lists["WEAP\\ObjectTemplateDefault"] = ["1"];
        weapon.Lists["WEAP\\ObjectTemplateIncludeCount"] = ["2"];
        weapon.Lists["WEAP\\ObjectTemplateIncludeMod"] = ["100", "101"];
        weapon.RawForms[100] = "00000001:Fallout4.esm";
        weapon.RawForms[101] = "00000002:Fallout4.esm";

        var state = new ItemState(["00000001:Fallout4.esm", "00000002:Fallout4.esm", "00000005:Fallout4.esm", "00000009:Fallout4.esm"]);

        Assert.Equal("10mm Short Barrel", PlayerInventoryItems.DisplayName("10mm", state, reader, "00000010:Fallout4.esm"));
        Assert.Equal("10mm Standard Grip No Muzzle", PlayerInventoryItems.DisplayName("10mm", state, reader));
    }

    [Fact]
    public void DisplayNameHonoursCustomNameAndSkipsObjectTemplateStockMods()
    {
        var reader = new FakeRecordReader();
        var weapon = reader.Add("00000010:Fallout4.esm", "WEAP", name: "10mm");
        reader.Add("00000064:Fallout4.esm", "OMOD", name: "Calibrated Receiver");
        reader.Add("00000065:Fallout4.esm", "OMOD", name: "Suppressor");
        weapon.Lists["WEAP\\ObjectTemplateDefault"] = ["1"];
        weapon.Lists["WEAP\\ObjectTemplateIncludeCount"] = ["1"];
        weapon.Lists["WEAP\\ObjectTemplateIncludeMod"] = ["100"];
        weapon.RawForms[100] = "00000064:Fallout4.esm";

        var stockOnly = new ItemState(["00000064:Fallout4.esm"]);
        var withCustomMod = new ItemState(["00000064:Fallout4.esm", "00000065:Fallout4.esm"]);
        var renamed = new ItemState(["00000064:Fallout4.esm", "00000065:Fallout4.esm"], customName: "Deliverer");

        Assert.Equal("10mm", PlayerInventoryItems.DisplayName("10mm", stockOnly, reader, "00000010:Fallout4.esm"));
        Assert.Equal("10mm Suppressor", PlayerInventoryItems.DisplayName("10mm", withCustomMod, reader, "00000010:Fallout4.esm"));
        Assert.Equal("Deliverer", PlayerInventoryItems.DisplayName("10mm", renamed, reader, "00000010:Fallout4.esm"));
    }

    [Fact]
    public void DisplayNameCapsAppendedCustomModsToAvoidRowOverflow()
    {
        var reader = new FakeRecordReader();
        reader.Add("00000001:Fallout4.esm", "OMOD", name: "Hardened");
        reader.Add("00000002:Fallout4.esm", "OMOD", name: "Long Barrel");
        reader.Add("00000003:Fallout4.esm", "OMOD", name: "Reflex Sight");
        reader.Add("00000004:Fallout4.esm", "OMOD", name: "Suppressor");

        var state = new ItemState(["00000001:Fallout4.esm", "00000002:Fallout4.esm", "00000003:Fallout4.esm", "00000004:Fallout4.esm"]);

        Assert.Equal("10mm Hardened Long Barrel", PlayerInventoryItems.DisplayName("10mm", state, reader));
    }

    [Fact]
    public void AcceptImmediatelyEquipsUnequipsUsesAndSwitchViewDrops()
    {
        var items = new[]
        {
            new InventoryItem("w1", "10mm", "Weapons", 3.5, 50, 1, Equipped: false) { Equippable = true, EquipSlot = "Weapon" },
            new InventoryItem("w2", "Combat Knife", "Weapons", 1.0, 25, 1, Equipped: true) { Equippable = true, EquipSlot = "Weapon" },
            new InventoryItem("a1", "Stimpak", "Aid", 0.1, 48, 3, Equipped: false) { Usable = true },
        };
        var model = new InventoryModel(items);
        var view = new InventoryListView(model);
        var events = new List<InventoryEvent>();
        view.Command += events.Add;

        model.SetCategory("Weapons");
        view.Refresh();
        view.Select(0);
        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.True(view.Handle(MenuInputAction.SwitchView));

        view.Select(1);
        Assert.True(view.Handle(MenuInputAction.Accept));

        model.SetCategory("Aid");
        view.Refresh();
        view.Select(0);
        Assert.True(view.Handle(MenuInputAction.Accept));

        Assert.Equal(new[]
        {
            new InventoryEvent(InventoryEventKind.Equip, "w1"),
            new InventoryEvent(InventoryEventKind.Drop, "w1", 1),
            new InventoryEvent(InventoryEventKind.Unequip, "w2"),
            new InventoryEvent(InventoryEventKind.Use, "a1"),
        }, events);
    }

    [Fact]
    public void NonActionableItemsHideAcceptHintShowDropHintAndTextNotesInspectOnAccept()
    {
        var reader = new FakeRecordReader();
        var note = reader.Add("n1", "NOTE", name: "Text Note");
        note.Scalars["NOTE\\Type"] = "0";
        note.Scalars["NOTE\\Text"] = "Hello Commonwealth";
        var holotapes = new PipBoyHolotapeService(reader, _ => ["n1"]);
        var items = new[]
        {
            new InventoryItem("j1", "Scrap Metal", "Junk", 1.0, 5, 1, Equipped: false),
            new InventoryItem("n1", "Text Note", "Misc", 0.0, 0, 1, Equipped: false) { IsHolotape = true },
        };
        var model = new InventoryModel(items);
        var view = new InventoryListView(model) { Holotapes = holotapes };
        var events = new List<InventoryEvent>();
        view.Command += events.Add;

        model.SetCategory("Junk");
        view.Refresh();
        view.Select(0);
        Assert.DoesNotContain(view.Hints, h => h.Action == MenuInputAction.Accept);
        Assert.Contains(view.Hints, h => h.Action == MenuInputAction.SwitchView && h.Label == "Drop");

        model.SetCategory("Misc");
        view.Refresh();
        view.Select(0);
        Assert.Contains(view.Hints, h => h.Action == MenuInputAction.Accept && h.Label == "View note");
        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Equal([new InventoryEvent(InventoryEventKind.InspectNote, "n1")], events);
    }
}
