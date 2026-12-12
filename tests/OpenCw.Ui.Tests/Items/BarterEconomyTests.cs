namespace OpenCw.Ui.Tests.Items;

using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

public class BarterEconomyTests
{
    const string Caps = "00000f:fo4.esm";
    const string Gun = "000100:a.esm";
    const string Chest = "000900:a.esm";

    sealed class Actors : IActorRecords
    {
        public ActorSetup? Read(string refKey, string baseKey) => new("Vic", true, []);
    }

    sealed class Chests : IContainerRecords
    {
        public int Reads { get; private set; }
        public List<InventoryStack> Stock { get; } = [new(Gun, 2), new(Caps, 100)];

        public ContainerSetup? Read(string refKey, string baseKey)
        {
            Reads++;
            return new ContainerSetup("Chest", false, false, Stock);
        }
    }

    static void GmstInt(FakeRecordReader reader, string id, string editorId, string value) =>
        reader.Add(id, "GMST", editorId).Scalars[GmstSettings.IntegerPath] = value;

    static void GmstFloat(FakeRecordReader reader, string id, string editorId, string value) =>
        reader.Add(id, "GMST", editorId).Scalars[GmstSettings.FloatPath] = value;

    [Fact]
    public void Read_picks_up_the_real_esm_gmst_values_including_fMinBuyMult()
    {
        var reader = new FakeRecordReader();
        GmstFloat(reader, "000001:fo4.esm", "fBarterMax", "3.5");
        GmstFloat(reader, "000002:fo4.esm", "fBarterMin", "2");
        GmstFloat(reader, "000003:fo4.esm", "fBarterBuyMax", "1.2");
        GmstFloat(reader, "000004:fo4.esm", "fBarterSellMax", "0.8");
        GmstFloat(reader, "000005:fo4.esm", "fMinBuyMult", "1.05");

        Assert.Equal(new BarterSettings(3.5f, 2f, 1.2f, 0.8f, BuyMin: 1.05f), BarterSettings.Read(reader));
    }

    [Fact]
    public void Defaults_match_the_vanilla_esm_when_no_gmst_exists()
    {
        Assert.Equal(new BarterSettings(3.5f, 2f, 1.2f, 0.8f, BuyMin: 1.05f),
            BarterSettings.Read(new FakeRecordReader()));
    }

    [Fact]
    public void RespawnDays_comes_from_iDaysToRespawnVendor_and_defaults_to_two()
    {
        var reader = new FakeRecordReader();
        GmstInt(reader, "000010:fo4.esm", "iDaysToRespawnVendor", "5");
        Assert.Equal(5, BarterSettings.RespawnDays(reader));
        Assert.Equal(BarterSettings.DefaultRespawnDays, BarterSettings.RespawnDays(new FakeRecordReader()));

        var zero = new FakeRecordReader();
        GmstInt(zero, "000010:fo4.esm", "iDaysToRespawnVendor", "0");
        Assert.Equal(BarterSettings.DefaultRespawnDays, BarterSettings.RespawnDays(zero));
    }

    [Fact]
    public void Buy_is_clamped_between_fMinBuyMult_and_fBarterBuyMax()
    {
        var s = BarterSettings.Read(new FakeRecordReader());

        Assert.Equal(1.2f, BarterFormula.Multiplier(s, 0f, selling: false), 4);

        Assert.Equal(1.2f, BarterFormula.Multiplier(s, 10f, selling: false), 4);

        Assert.Equal(0.5f, BarterFormula.Multiplier(s, 10f, selling: true), 4);

        Assert.Equal(0.8f, BarterFormula.Multiplier(new BarterSettings(1.1f, 1.1f, 1.2f, 0.8f), 10f, selling: true), 4);
    }

    [Fact]
    public void Vendor_restocks_after_iDaysToRespawnVendor_in_game_hours()
    {
        var ledger = new ContainerLedger();
        var chests = new Chests();
        var player = new PlayerItems();
        player.Replace([new InventoryStack(Caps, 500)]);


        var first = ActorInventory.OpenVendor("npc1", "base", Chest, "chestbase", new Actors(), chests, ledger, player, Caps,
            BarterPricing.Factor, out var r1, nowGameHours: 0, respawnDays: 2);
        Assert.NotNull(first);
        Assert.Equal("", r1);
        Assert.Equal(1, chests.Reads);
        Assert.Equal(2, ledger.Find(Chest)!.CountOf(Gun));


        ledger.Find(Chest)!.Replace([new InventoryStack(Caps, 7)]);
        var early = ActorInventory.OpenVendor("npc1", "base", Chest, "chestbase", new Actors(), chests, ledger, player, Caps,
            BarterPricing.Factor, out _, nowGameHours: 47, respawnDays: 2);
        Assert.NotNull(early);
        Assert.Equal(1, chests.Reads);
        Assert.Equal(0, ledger.Find(Chest)!.CountOf(Gun));


        var restocked = ActorInventory.OpenVendor("npc1", "base", Chest, "chestbase", new Actors(), chests, ledger, player, Caps,
            BarterPricing.Factor, out var r3, nowGameHours: 48, respawnDays: 2);
        Assert.NotNull(restocked);
        Assert.Equal("", r3);
        Assert.Equal(2, chests.Reads);
        Assert.Equal(2, ledger.Find(Chest)!.CountOf(Gun));
        Assert.Equal(100, ledger.Find(Chest)!.CountOf(Caps));
        Assert.Equal(48, ledger.VendorSeededAt(Chest));
    }

    [Fact]
    public void Vendor_restocks_when_existing_chest_has_no_seed_timestamp()
    {
        var ledger = new ContainerLedger();
        var chests = new Chests();
        var player = new PlayerItems();
        var frozen = ledger.Freeze(Chest, [new InventoryStack(Gun, 1), new InventoryStack(Caps, 3)]);
        Assert.Null(ledger.VendorSeededAt(Chest));
        Assert.True(ledger.VendorRestockDue(Chest, 10, respawnDays: 2));

        var opened = ActorInventory.OpenVendor("npc1", "base", Chest, "chestbase", new Actors(), chests, ledger, player, Caps,
            BarterPricing.Factor, out var refusal, nowGameHours: 10, respawnDays: 2);

        Assert.NotNull(opened);
        Assert.Equal("", refusal);
        Assert.Equal(1, chests.Reads);
        Assert.Same(frozen, ledger.Find(Chest));
        Assert.Equal(2, ledger.Find(Chest)!.CountOf(Gun));
        Assert.Equal(100, ledger.Find(Chest)!.CountOf(Caps));
        Assert.Equal(10, ledger.VendorSeededAt(Chest));
    }

    [Fact]
    public void Vendor_does_not_restock_or_seed_when_game_clock_is_nan()
    {
        var ledger = new ContainerLedger();
        var chests = new Chests();
        var player = new PlayerItems();
        ledger.Freeze(Chest, [new InventoryStack(Caps, 7)]);
        Assert.False(ledger.VendorRestockDue(Chest, double.NaN, respawnDays: 2));
        Assert.False(ledger.VendorRestockDue(Chest, double.PositiveInfinity, respawnDays: 2));
        Assert.False(ledger.VendorRestockDue(Chest, -1, respawnDays: 2));

        var opened = ActorInventory.OpenVendor("npc1", "base", Chest, "chestbase", new Actors(), chests, ledger, player, Caps,
            BarterPricing.Factor, out var refusal, nowGameHours: double.NaN, respawnDays: 2);

        Assert.NotNull(opened);
        Assert.Equal("", refusal);
        Assert.Equal(0, chests.Reads);
        Assert.Equal(0, ledger.Find(Chest)!.CountOf(Gun));
        Assert.Equal(7, ledger.Find(Chest)!.CountOf(Caps));
        Assert.Null(ledger.VendorSeededAt(Chest));

        var freshLedger = new ContainerLedger();
        var freshChests = new Chests();
        var fresh = ActorInventory.OpenVendor("npc1", "base", Chest, "chestbase", new Actors(), freshChests, freshLedger, player, Caps,
            BarterPricing.Factor, out _, nowGameHours: double.NaN, respawnDays: 2);
        Assert.NotNull(fresh);
        Assert.Equal(1, freshChests.Reads);
        Assert.Equal(2, freshLedger.Find(Chest)!.CountOf(Gun));
        Assert.Null(freshLedger.VendorSeededAt(Chest));
    }

    [Fact]
    public void Vendor_restock_preserves_default_item_state()
    {
        var ledger = new ContainerLedger
        {
            DefaultState = id => new ItemState(["restocked-mod"])
        };
        var chests = new Chests();
        var player = new PlayerItems();
        var opened = ActorInventory.OpenVendor("npc1", "base", Chest, "chestbase", new Actors(), chests, ledger, player, Caps,
            BarterPricing.Factor, out _, nowGameHours: 0, respawnDays: 2);
        Assert.NotNull(opened);
        var defaultState = new ItemState(["restocked-mod"]);
        Assert.Equal(2, ledger.Find(Chest)!.CountOf(Gun, defaultState));
        Assert.Equal(0, ledger.Find(Chest)!.CountOf(Gun, ItemState.Plain));

        var restocked = ActorInventory.OpenVendor("npc1", "base", Chest, "chestbase", new Actors(), chests, ledger, player, Caps,
            BarterPricing.Factor, out _, nowGameHours: 48, respawnDays: 2);
        Assert.NotNull(restocked);
        Assert.Equal(2, chests.Reads);
        Assert.Equal(2, ledger.Find(Chest)!.CountOf(Gun, defaultState));
        Assert.Equal(0, ledger.Find(Chest)!.CountOf(Gun, ItemState.Plain));
        Assert.Equal(100, ledger.Find(Chest)!.CountOf(Caps, defaultState));
    }

    [Fact]
    public void OpenVendor_requires_a_resolved_caps_id()
    {
        Assert.Throws<ArgumentException>(() => ActorInventory.OpenVendor("npc1", "base", Chest, "chestbase",
            new Actors(), new Chests(), new ContainerLedger(), new PlayerItems(), "", BarterPricing.Factor, out _));
    }

    [Fact]
    public void VendorSeeds_survive_a_save_round_trip()
    {
        var ledger = new ContainerLedger();
        ledger.MarkVendorSeeded(Chest, 123.5);
        var player = new PlayerItems();

        var sections = ContainerStateSave.Sections(ledger, player);
        var restored = new ContainerLedger();
        ContainerStateSave.Apply(sections, restored, new PlayerItems());

        Assert.Equal(123.5, restored.VendorSeededAt(Chest));
        Assert.True(restored.VendorRestockDue(Chest, 123.5 + 48, respawnDays: 2));
        Assert.False(restored.VendorRestockDue(Chest, 123.5 + 47, respawnDays: 2));
    }

    [Fact]
    public void Caps_resolution_uses_the_radicle_misc_lookup_and_falls_back_to_vanilla()
    {
        Assert.Equal("00abcd:mod.esm",
            BarterPricing.ResolveCapsItemId((id, sig) => id == "Caps001" && sig == "MISC" ? "00abcd:mod.esm" : null));
        Assert.Equal(BarterPricing.CapsItemId, BarterPricing.ResolveCapsItemId((_, _) => null));
        Assert.Equal("00000F:Fallout4.esm", BarterPricing.CapsItemId);
    }

    [Fact]
    public void TradeHeadings_fall_back_when_no_heading_gmst_exists_in_the_esm()
    {


        var headings = new TradeHeadings(new FakeRecordReader());
        Assert.Equal("Your items", headings.Text(TradeHeading.BarterPlayer));
        Assert.Equal("Vendor items", headings.Text(TradeHeading.BarterVendor));
        Assert.Equal("Your items", headings.Text(TradeHeading.ContainerPlayer));
    }
}

