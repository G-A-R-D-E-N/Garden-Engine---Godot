namespace OpenCw.Ui.Tests.Items;

using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;

public class BarterEconomyTests
{
    const string Caps = "00000f:fo4.esm";
    const string Gun = "000100:a.esm";
    const string Chest = "000900:a.esm";

    sealed class GunItemRecords : IItemRecords
    {
        public ItemRecord? Find(string id) => id == Gun ? new ItemRecord(Gun, "WEAP", "Gun", 40, 2) : null;
    }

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
    public void Buy_follows_charisma_and_never_drops_below_fBarterBuyMax()
    {
        var s = BarterSettings.Read(new FakeRecordReader());

        Assert.Equal(3.5f, BarterFormula.Multiplier(s, 0f, selling: false), 4);

        Assert.Equal(2.0f, BarterFormula.Multiplier(s, 10f, selling: false), 4);

        Assert.Equal(1.2f, BarterFormula.Multiplier(s, 10f, selling: false, perk: 0.5f), 4);

        Assert.Equal(0.5f, BarterFormula.Multiplier(s, 10f, selling: true), 4);

        Assert.Equal(0.8f, BarterFormula.Multiplier(new BarterSettings(1.1f, 1.1f, 1.2f, 0.8f), 10f, selling: true), 4);
        Assert.Equal(1.02f, BarterFormula.Multiplier(new BarterSettings(3.5f, 2.0f, BuyMax: 1.02f, SellMax: 0.8f, BuyMin: 1.5f), 10f, selling: false, perk: 0.4f), 4);
    }

    [Fact]
    public void Short_vendor_caps_confirms_with_VendorCapsTooLow_and_transfers_available_caps()
    {
        var ledger = new ContainerLedger();
        var player = Purse(10);
        player.Add(Gun, 1);
        var chests = new Chests();
        chests.Stock.Clear();
        chests.Stock.Add(new InventoryStack(Caps, 15));
        var vendor = Open(chests, ledger, player, 0, out _)!;
        var items = new GunItemRecords();
        var rules = new RecordBarterRules(vendor, items);
        var ctrl = new BarterController(rules);
        var boxes = new List<string>();
        ctrl.BoxRequested += boxes.Add;

        ctrl.Handle(MenuInputAction.Accept);
        Assert.Contains(new MenuTextLine("You receive 15 caps"), ctrl.DetailLines);
        ctrl.Handle(MenuInputAction.Favourite);
        Assert.True(ctrl.IsConfirming);
        Assert.Equal([BarterController.VendorCapsTooLowWord], boxes);

        ctrl.Handle(MenuInputAction.Accept);
        Assert.False(ctrl.IsConfirming);
        Assert.Equal(25, player.CountOf(Caps));
        Assert.Equal(0, vendor.VendorCaps);
        Assert.Equal(0, player.CountOf(Gun));
    }

    [Fact]
    public void Vendor_restocks_after_iDaysToRespawnVendor_in_game_hours()
    {
        var ledger = new ContainerLedger();
        var chests = new Chests();
        var player = new PlayerItems();
        player.Replace([new InventoryStack(Caps, 500)]);


        var first = Open(chests, ledger, player, 0, out var r1);
        Assert.NotNull(first);
        Assert.Equal("", r1);
        Assert.Equal(1, chests.Reads);
        Assert.Equal(2, ledger.Find(Chest)!.CountOf(Gun));


        ledger.Find(Chest)!.Replace([new InventoryStack(Caps, 7)]);
        var early = Open(chests, ledger, player, 47, out _);
        Assert.NotNull(early);
        Assert.Equal(1, chests.Reads);
        Assert.Equal(0, ledger.Find(Chest)!.CountOf(Gun));


        var restocked = Open(chests, ledger, player, 48, out var r3);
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

        var opened = Open(chests, ledger, player, 10, out var refusal);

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

        var opened = Open(chests, ledger, player, double.NaN, out var refusal);

        Assert.NotNull(opened);
        Assert.Equal("", refusal);
        Assert.Equal(0, chests.Reads);
        Assert.Equal(0, ledger.Find(Chest)!.CountOf(Gun));
        Assert.Equal(7, ledger.Find(Chest)!.CountOf(Caps));
        Assert.Null(ledger.VendorSeededAt(Chest));

        var freshLedger = new ContainerLedger();
        var freshChests = new Chests();
        var fresh = Open(freshChests, freshLedger, player, double.NaN, out _);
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
        var opened = Open(chests, ledger, player, 0, out _);
        Assert.NotNull(opened);
        var defaultState = new ItemState(["restocked-mod"]);
        Assert.Equal(2, ledger.Find(Chest)!.CountOf(Gun, defaultState));
        Assert.Equal(0, ledger.Find(Chest)!.CountOf(Gun, ItemState.Plain));

        var restocked = Open(chests, ledger, player, 48, out _);
        Assert.NotNull(restocked);
        Assert.Equal(2, chests.Reads);
        Assert.Equal(2, ledger.Find(Chest)!.CountOf(Gun, defaultState));
        Assert.Equal(0, ledger.Find(Chest)!.CountOf(Gun, ItemState.Plain));
        Assert.Equal(100, ledger.Find(Chest)!.CountOf(Caps, defaultState));
    }

    [Fact]
    public void OpenVendor_requires_a_resolved_caps_id()
    {
        Assert.Throws<ArgumentException>(() => ActorInventory.OpenVendor("npc1", "base", new VendorStock(Chest, "chestbase", new Actors(), new Chests()),
            new ContainerLedger(), new TradeParty(new PlayerItems(), "", BarterPricing.Factor), out _));
    }

    static ActorInventory? Open(Chests chests, ContainerLedger ledger, PlayerItems player, double hours, out string refusal) =>
        ActorInventory.OpenVendor("npc1", "base", new VendorStock(Chest, "chestbase", new Actors(), chests), ledger,
            new TradeParty(player, Caps, BarterPricing.Factor), out refusal, new VendorClock(hours, 2));

    static ActorInventory Vendor(ContainerLedger ledger, PlayerItems player, double total, double hours = 0)
    {
        var vendor = Open(new Chests(), ledger, player, hours, out _)!;
        vendor.InvestTotal = total;
        return vendor;
    }

    static PlayerItems Purse(int caps)
    {
        var player = new PlayerItems();
        player.Replace([new InventoryStack(Caps, caps)]);
        return player;
    }

    [Theory]
    [InlineData(500, 500, 500)]
    [InlineData(500, 499, 0)]
    [InlineData(0, 500, 0)]
    public void Invest_takes_the_whole_perk_total_or_nothing(double total, int purse, int amount)
    {
        var player = Purse(purse);
        var ledger = new ContainerLedger();
        var vendor = Vendor(ledger, player, total);

        Assert.Equal((amount > 0, amount), (vendor.CanInvest, vendor.InvestAmount));
        Assert.Equal(amount > 0, vendor.Invest().Ok);
        Assert.Equal(purse - amount, player.CountOf(Caps));
        Assert.Equal(100 + amount, ledger.Find(Chest)!.CountOf(Caps));
    }

    [Fact]
    public void Investment_happens_once_and_stays_through_a_save_and_a_restock()
    {
        var ledger = new ContainerLedger();
        var player = Purse(1200);
        Assert.True(Vendor(ledger, player, 500).Invest().Ok);

        var restored = new ContainerLedger();
        ContainerStateSave.Apply(ContainerStateSave.Sections(ledger, player), restored, new PlayerItems());
        var vendor = Vendor(restored, player, 500, hours: 48);

        Assert.Equal(600, vendor.VendorCaps);
        Assert.False(vendor.CanInvest);
        Assert.False(vendor.Invest().Ok);
        Assert.Equal(700, player.CountOf(Caps));
        Assert.Equal(200, Vendor(restored, player, 700).InvestAmount);
    }

    [Fact]
    public void Invest_keeps_the_caps_when_the_vendor_cannot_hold_them()
    {
        var ledger = new ContainerLedger();
        var player = Purse(500);
        var vendor = Vendor(ledger, player, 500);
        ledger.Find(Chest)!.Add(Caps, int.MaxValue - 200);

        Assert.False(vendor.Invest().Ok);
        Assert.Equal(500, player.CountOf(Caps));
    }

    [Fact]
    public void Invest_total_counts_the_first_rank_before_rank_records_are_restored()
    {
        const string First = "000811:a.esm";
        const string Second = "000812:a.esm";
        var reader = new FakeRecordReader();
        var first = reader.Add(First, "PERK");
        first.Scalars[RecordPlayerStatusSource.NextPerkPath] = Second;
        first.PerkEntries = new PerkEntryPointsRecord(FakeRecordReader.Key(First),
            [new PerkEntryPointEffect(0, 0, BarterPerks.InvestInVendor, PerkEntryPointEvaluator.AddValue, 1, 100f, [])]);
        reader.Add(Second, "PERK").PerkEntries = new PerkEntryPointsRecord(FakeRecordReader.Key(Second),
            [new PerkEntryPointEffect(0, 0, BarterPerks.InvestInVendor, PerkEntryPointEvaluator.AddValue, 1, 500f, [])]);
        var player = new PlayerPerks();
        player.Increment(First, 2);
        player.Increment(First, 2);

        Assert.Equal(600, BarterPerks.InvestTotal(new RadicleBarterPerks(reader, player, "vendor", null), reader));
    }

    [Fact]
    public void Invest_total_reads_the_perk_at_the_held_rank_of_the_chain()
    {
        const string First = "000811:a.esm";
        const string Second = "000812:a.esm";
        var reader = new FakeRecordReader();
        reader.Add(First, "PERK").Scalars[RecordPlayerStatusSource.NextPerkPath] = Second;
        reader.Add(Second, "PERK").PerkEntries = new PerkEntryPointsRecord(FakeRecordReader.Key(Second),
            [new PerkEntryPointEffect(0, 0, BarterPerks.InvestInVendor, PerkEntryPointEvaluator.AddValue, 1, 500f, [])]);
        var player = new PlayerPerks();
        player.Increment(First, 2);
        var perks = new RadicleBarterPerks(reader, player, "vendor", null);

        Assert.Equal(0, BarterPerks.InvestTotal(perks, reader));
        player.Increment(First, 2);
        Assert.Equal(500, BarterPerks.InvestTotal(perks, reader));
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

    [Fact]
    public void Vendor_policy_filters_buy_sell_list_invert_flag_and_stolen_goods()
    {
        var allowOnlyGun = new VendorTradePolicy(
            BuySellFormIds: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Gun },
            NotBuySellList: false,
            BuysStolen: false);
        Assert.True(allowOnlyGun.AllowsItem(Gun));
        Assert.False(allowOnlyGun.AllowsItem("000200:a.esm"));
        Assert.False(allowOnlyGun.AllowsStolen(true));
        Assert.True(allowOnlyGun.AllowsStolen(false));

        var inverted = allowOnlyGun with { NotBuySellList = true };
        Assert.False(inverted.AllowsItem(Gun));
        Assert.True(inverted.AllowsItem("000200:a.esm"));

        var fence = new VendorTradePolicy(BuysStolen: false, OnlyBuysStolen: true);
        Assert.True(fence.AllowsStolen(true));
        Assert.False(fence.AllowsStolen(false));

        var player = new PlayerItems();
        player.Add(Caps, 100);
        player.Add(Gun, ItemState.Plain.WithStolenOwner("000111:a.esm"), 1);
        var vendor = new PlayerItems();
        vendor.Add(Caps, 500);
        var ledger = new FakeLedger(player, vendor, Caps);
        var rules = new RecordBarterRules(ledger, new GunItemRecords(), vendorPolicy: allowOnlyGun);
        Assert.Equal(RecordBarterRules.StolenRefusalText, rules.Refusal(BarterSide.Player, Gun));
    }

    [Fact]
    public void Barter_controller_opens_quantity_picker_for_large_stacks()
    {
        var player = new PlayerItems();
        player.Add(Caps, 100);
        player.Add(Gun, 12);
        var vendor = new PlayerItems();
        vendor.Add(Caps, 1000);
        var ledger = new FakeLedger(player, vendor, Caps);
        var rules = new RecordBarterRules(ledger, new GunItemRecords());
        var controller = new BarterController(rules);

        Assert.True(controller.Handle(MenuInputAction.Accept));
        Assert.True(controller.IsPickingQuantity);
        Assert.Equal(12, controller.PickingMaxQuantity);
        Assert.True(controller.ConfirmQuantity(7));
        Assert.False(controller.IsPickingQuantity);
        Assert.Single(controller.Basket);
        Assert.Equal(7, controller.Basket[0].Count);
    }

    private sealed class FakeLedger(PlayerItems player, PlayerItems vendor, string caps) : IBarterLedger
    {
        public string VendorName => "Test Vendor";
        public int Revision => 1;
        public int PlayerCaps => player.CountOf(caps);
        public int VendorCaps => vendor.CountOf(caps);
        public IReadOnlyList<InventoryStack> PlayerStacks => player.Stacks.Where(s => s.Id != caps).ToList();
        public IReadOnlyList<InventoryStack> VendorStacks => vendor.Stacks.Where(s => s.Id != caps).ToList();
        public IReadOnlyList<ItemEntry> PlayerEntries => player.Entries.Where(e => e.Id != caps).ToList();
        public IReadOnlyList<ItemEntry> VendorEntries => vendor.Entries.Where(e => e.Id != caps).ToList();
        public bool CanInvest => false;
        public int InvestAmount => 0;
        public double PriceFactor(BarterSide side) => 1.0;
        public string Refusal(BarterSide side, string itemId) =>
            string.Equals(itemId, caps, StringComparison.OrdinalIgnoreCase) ? ActorInventory.CapsLineText : string.Empty;
        public ActionResult Commit(IReadOnlyList<BarterLine> basket, int playerNet) => new(true, string.Empty);
        public ActionResult Invest() => new(false, string.Empty);
    }
}

