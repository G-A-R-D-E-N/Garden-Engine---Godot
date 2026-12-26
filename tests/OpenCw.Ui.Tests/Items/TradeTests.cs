using System.Globalization;
using System.Text;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;
using LevelReason = Radicle.Interop.Native.LevelReason;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCw.Ui.Tests
{

public class RecordTradeTests
{
    sealed class BarterActors : IActorRecords
    {
        public ActorSetup? Read(string refKey, string baseKey) => new("Vendor", true, []);
    }

    [Fact]
    public void TradingTheSameWeaponBothWaysPreservesEachOriginalState()
    {
        var player = new PlayerItems();
        var ledger = new ContainerLedger();
        var vendor = ledger.Freeze("vendor", Array.Empty<InventoryStack>());
        var modded = new ItemState(["mod"]);
        player.Add("gun", ItemState.Plain, 1);
        player.Add("caps", 10);
        vendor.Add("gun", modded, 1);
        var inventory = ActorInventory.Open("vendor", "base", new BarterActors(), ledger, new TradeParty(player, "caps", _ => 1), out _)!;

        var result = inventory.Commit([new(BarterSide.Player, "gun", 1), new(BarterSide.Vendor, "gun", 1)], -3);

        Assert.True(result.Ok);
        Assert.Equal(1, player.CountOf("gun", modded));
        Assert.Equal(0, player.CountOf("gun", ItemState.Plain));
        Assert.Equal(1, vendor.CountOf("gun", ItemState.Plain));
        Assert.Equal(0, vendor.CountOf("gun", modded));
        Assert.Equal(7, player.CountOf("caps"));
        Assert.Equal(3, vendor.CountOf("caps"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TradeRefusesDestinationOverflowWithoutMovingStock(bool caps)
    {
        var player = new PlayerItems();
        var ledger = new ContainerLedger();
        var vendor = ledger.Freeze("vendor", Array.Empty<InventoryStack>());
        player.Add("gun", caps ? 1 : int.MaxValue);
        vendor.Add("gun", 1);
        if (caps) { player.Add("caps", int.MaxValue); vendor.Add("caps", 1); }
        var inventory = ActorInventory.Open("vendor", "base", new BarterActors(), ledger, new TradeParty(player, "caps", _ => 1), out _)!;

        var result = inventory.Commit([new(BarterSide.Vendor, "gun", 1)], caps ? 1 : 0);

        Assert.False(result.Ok);
        Assert.Equal(caps ? 1 : int.MaxValue, player.CountOf("gun"));
        Assert.Equal(1, vendor.CountOf("gun"));
        Assert.Equal(caps ? int.MaxValue : 0, player.CountOf("caps"));
        Assert.Equal(caps ? 1 : 0, vendor.CountOf("caps"));
    }

    static FakeRecordReader Items()
    {
        var reader = new FakeRecordReader();
        var gun = reader.Add("000001:a.esm", "WEAP", "Pipe", "Pipe Pistol");
        gun.Scalars["WEAP\\Value"] = "50";
        gun.Scalars["WEAP\\Weight"] = "3.5";
        reader.Add("000002:a.esm", "ALCH", "Tea", "Tea").Scalars["ALCH\\Value"] = "4";
        reader.Add("000003:a.esm", "MISC", "Cup", "Cup");
        reader.Add("000004:a.esm", "NPC_", "Npc");
        return reader;
    }

    sealed class FakeInventory : IContainerInventory
    {
        public ContainerMode Mode => ContainerMode.Loot;

        public string Title => "Footlocker";

        public double CarryLimit => 90;

        public int Revision => 4;

        public List<InventoryStack> Container { get; } = [new("000001:a.esm", 2), new("000009:a.esm", 1)];

        public List<InventoryStack> Player { get; } = [new("000002:a.esm", 5)];

        public IReadOnlyList<InventoryStack> ContainerStacks => Container;

        public IReadOnlyList<InventoryStack> PlayerStacks => Player;

        public string Refusal(ContainerSide from, string itemId, int count) => itemId == "000009:a.esm" ? "Locked." : string.Empty;

        public int Chance(ContainerSide from, string itemId) => 42;

        public int Chance(ContainerSide from, string itemId, int count) => Chance(from, itemId);

        public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count) =>
            new(TransferStatus.Done, from + itemId + count);
    }

    sealed class FakeLedger : IBarterLedger
    {
        public string VendorName => "Vic";

        public int Revision => 2;

        public int PlayerCaps { get; set; } = 100;

        public int VendorCaps { get; set; } = 100;

        public List<InventoryStack> Player { get; } = [new("000002:a.esm", 3)];

        public List<InventoryStack> Vendor { get; } = [new("000001:a.esm", 1)];

        public IReadOnlyList<InventoryStack> PlayerStacks => Player;

        public IReadOnlyList<InventoryStack> VendorStacks => Vendor;

        public bool CanInvest => true;

        public int InvestAmount => 20;

        public double Factor { get; set; } = 0.5;

        public string Blocked { get; set; } = string.Empty;

        public (IReadOnlyList<BarterLine> Basket, int Net)? Committed { get; private set; }

        public double PriceFactor(BarterSide side) => side == BarterSide.Player ? Factor : 1.5;

        public string Refusal(BarterSide side, string itemId) => itemId == Blocked ? "Quest item." : string.Empty;

        public ActionResult Commit(IReadOnlyList<BarterLine> basket, int playerNet)
        {
            Committed = (basket, playerNet);
            return new ActionResult(true);
        }

        public ActionResult Invest() => new(true, "invested");
    }

    [Fact]
    public void ContainerStacksTakeNameWeightAndValueFromRecords()
    {
        var rules = new RecordContainerRules(new FakeInventory(), new RecordItems(Items()));

        Assert.Equal(new ContainerStack("000001:a.esm", "Pipe Pistol", 2, 3.5, 50) { Category = TradeCategory.Weapons }, rules.ContainerStacks[0]);
        Assert.Equal(new ContainerStack("000009:a.esm", "000009:a.esm", 1), rules.ContainerStacks[1]);
        Assert.Equal(new ContainerStack("000002:a.esm", "Tea", 5, 0, 4) { Category = TradeCategory.Aid }, rules.PlayerStacks[0]);
    }

    [Fact]
    public void ContainerRulesForwardTheLiveState()
    {
        var rules = new RecordContainerRules(new FakeInventory(), new RecordItems(Items()));

        Assert.Equal((ContainerMode.Loot, "Footlocker", 90.0, 4), (rules.Mode, rules.Title, rules.CarryLimit, rules.Revision));
        Assert.Equal("Locked.", rules.Refusal(ContainerSide.Container, "000009:a.esm", 1));
        Assert.Equal(42, rules.Chance(ContainerSide.Player, "000002:a.esm"));
        Assert.Equal("Container000001:a.esm2", rules.Transfer(ContainerSide.Container, "000001:a.esm", 2).Reason);
    }

    [Fact]
    public void BarterVendorListHeaderComesFromTheSuppliedSource()
    {
        var rules = new RecordBarterRules(new FakeLedger(), new RecordItems(Items()), null, () => "Theirs");

        Assert.Equal("Theirs", rules.VendorListHeader);
        Assert.Equal(RecordBarterRules.MissingHeader, rules.PlayerListHeader);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void BarterVendorListHeaderIsBlankWhenNoSourceHasIt(string? supplied)
    {
        Assert.Equal(RecordBarterRules.MissingHeader, new RecordBarterRules(new FakeLedger(), new RecordItems(Items())).VendorListHeader);
        Assert.Equal(RecordBarterRules.MissingHeader, new RecordBarterRules(new FakeLedger(), new RecordItems(Items()), null, () => supplied).VendorListHeader);
    }

    [Fact]
    public void ContainerPlayerListHeaderComesFromTheSuppliedSource()
    {
        var rules = new RecordContainerRules(new FakeInventory(), new RecordItems(Items()), () => "Mine");

        Assert.Equal("Mine", rules.PlayerListHeader);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ContainerPlayerListHeaderIsBlankWhenNoSourceHasIt(string? supplied)
    {
        Assert.Equal(RecordContainerRules.MissingHeader, new RecordContainerRules(new FakeInventory(), new RecordItems(Items())).PlayerListHeader);
        Assert.Equal(RecordContainerRules.MissingHeader, new RecordContainerRules(new FakeInventory(), new RecordItems(Items()), () => supplied).PlayerListHeader);
    }

    [Fact]
    public void BarterPlayerListHeaderComesFromTheSuppliedSource()
    {
        var rules = new RecordBarterRules(new FakeLedger(), new RecordItems(Items()), () => "Mine");

        Assert.Equal("Mine", rules.PlayerListHeader);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void BarterPlayerListHeaderIsBlankWhenNoSourceHasIt(string? supplied)
    {
        Assert.Equal(RecordBarterRules.MissingHeader, new RecordBarterRules(new FakeLedger(), new RecordItems(Items())).PlayerListHeader);
        Assert.Equal(RecordBarterRules.MissingHeader, new RecordBarterRules(new FakeLedger(), new RecordItems(Items()), () => supplied).PlayerListHeader);
    }

    [Fact]
    public void TheRecordSourcesGiveBarterAndContainerListsTheirHeadingsInsteadOfBlanks()
    {
        var sources = new UiDataSources(Items());
        var container = sources.Container(new FakeInventory());
        var barter = sources.Barter(new FakeLedger());

        Assert.Equal(TradeHeadings.YourItems, container.PlayerListHeader);
        Assert.Equal(TradeHeadings.YourItems, barter.PlayerListHeader);
        Assert.Equal(TradeHeadings.VendorItems, barter.VendorListHeader);
        Assert.Equal("Mine", sources.Container(new FakeInventory(), () => "Mine").PlayerListHeader);
        Assert.Equal("Theirs", sources.Barter(new FakeLedger(), null, () => "Theirs").VendorListHeader);
    }

    [Fact]
    public void TradeHeadingsTakeTheGmstTextForAConfiguredIdAndFallBackOtherwise()
    {
        var reader = Items();
        reader.Add("000010:a.esm", "GMST", "sSomeHeading").Scalars[TradeHeadings.StringPath] = " Stash \0";
        reader.Add("000011:a.esm", "GMST", "sBlankHeading").Scalars[TradeHeadings.StringPath] = "  ";
        var ids = new Dictionary<TradeHeading, string>
        {
            [TradeHeading.ContainerPlayer] = "sSomeHeading",
            [TradeHeading.BarterPlayer] = "sBlankHeading",
            [TradeHeading.BarterVendor] = "sMissingHeading",
        };
        var headings = new TradeHeadings(reader, ids);

        Assert.Equal("Stash", headings.Text(TradeHeading.ContainerPlayer));
        Assert.Equal(TradeHeadings.YourItems, headings.Text(TradeHeading.BarterPlayer));
        Assert.Equal(TradeHeadings.VendorItems, headings.Text(TradeHeading.BarterVendor));
        Assert.Equal(TradeHeadings.YourItems, new TradeHeadings(reader).Text(TradeHeading.ContainerPlayer));
        Assert.Equal(TradeHeadings.VendorItems, new TradeHeadings(null, ids).Text(TradeHeading.BarterVendor));
    }

    [Fact]
    public void BarterStacksAreNamedFromRecords()
    {
        var rules = new RecordBarterRules(new FakeLedger(), new RecordItems(Items()));

        Assert.Equal([new BarterStack("000002:a.esm", "Tea", 3) { Category = TradeCategory.Aid }], rules.PlayerStacks);
        Assert.Equal([new BarterStack("000001:a.esm", "Pipe Pistol", 1) { Category = TradeCategory.Weapons }], rules.VendorStacks);
        Assert.Equal(("Vic", 2, 100, 100, true, 20), (rules.VendorName, rules.Revision, rules.PlayerCaps, rules.VendorCaps, rules.CanInvest, rules.InvestAmount));
    }

    [Fact]
    public void UnitPriceIsRecordValueTimesTheLedgerFactor()
    {
        var rules = new RecordBarterRules(new FakeLedger(), new RecordItems(Items()));

        Assert.Equal(25, rules.UnitPrice(BarterSide.Player, "000001:a.esm"));
        Assert.Equal(75, rules.UnitPrice(BarterSide.Vendor, "000001:a.esm"));
        Assert.Equal(2, rules.UnitPrice(BarterSide.Player, "000002:a.esm"));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void BadFactorMeansNoPrice(double factor)
    {
        var rules = new RecordBarterRules(new FakeLedger { Factor = factor }, new RecordItems(Items()));

        Assert.Equal(0, rules.UnitPrice(BarterSide.Player, "000001:a.esm"));
    }

    [Fact]
    public void TinyValuesStillCostOneCap()
    {
        var rules = new RecordBarterRules(new FakeLedger { Factor = 0.01 }, new RecordItems(Items()));

        Assert.Equal(1, rules.UnitPrice(BarterSide.Player, "000002:a.esm"));
    }

    [Fact]
    public void ItemsWithoutARecordValueAreRefused()
    {
        var rules = new RecordBarterRules(new FakeLedger { Blocked = "000002:a.esm" }, new RecordItems(Items()));

        Assert.Equal(0, rules.UnitPrice(BarterSide.Player, "000003:a.esm"));
        Assert.Equal(RecordBarterRules.NoPriceText, rules.Refusal(BarterSide.Player, "000003:a.esm"));
        Assert.Equal(RecordBarterRules.NoPriceText, rules.Refusal(BarterSide.Player, "000005:a.esm"));
        Assert.Equal("Quest item.", rules.Refusal(BarterSide.Player, "000002:a.esm"));
        Assert.Equal(string.Empty, rules.Refusal(BarterSide.Player, "000001:a.esm"));
    }

    [Fact]
    public void QuoteSumsLinesAndChecksCaps()
    {
        var rules = new RecordBarterRules(new FakeLedger { VendorCaps = 20, PlayerCaps = 50 }, new RecordItems(Items()));

        Assert.Equal(new BarterQuote(8, true), rules.Quote([new BarterLine(BarterSide.Player, "000002:a.esm", 4)]));
        Assert.Equal(new BarterQuote(-75, false, "Not enough caps."), rules.Quote([new BarterLine(BarterSide.Vendor, "000001:a.esm", 1)]));
        Assert.Equal(new BarterQuote(50, true), rules.Quote([new BarterLine(BarterSide.Player, "000001:a.esm", 2)]));
    }

    [Fact]
    public void CommitPassesTheNetToTheLedgerOnlyWhenAllowed()
    {
        var ledger = new FakeLedger();
        var rules = new RecordBarterRules(ledger, new RecordItems(Items()));

        Assert.True(rules.Commit([new BarterLine(BarterSide.Player, "000002:a.esm", 3)]).Ok);
        Assert.Equal(6, ledger.Committed!.Value.Net);

        ledger = new FakeLedger { PlayerCaps = 1 };
        rules = new RecordBarterRules(ledger, new RecordItems(Items()));
        var refused = rules.Commit([new BarterLine(BarterSide.Vendor, "000001:a.esm", 1)]);

        Assert.False(refused.Ok);
        Assert.Equal("Not enough caps.", refused.Reason);
        Assert.Null(ledger.Committed);
    }

    [Fact]
    public void CommitRefusesUnpricedLines()
    {
        var ledger = new FakeLedger();
        var rules = new RecordBarterRules(ledger, new RecordItems(Items()));

        var result = rules.Commit([new BarterLine(BarterSide.Player, "000003:a.esm", 1)]);

        Assert.False(result.Ok);
        Assert.Equal(RecordBarterRules.NoPriceText, result.Reason);
        Assert.Null(ledger.Committed);
    }

    [Fact]
    public void InvestGoesToTheLedger() =>
        Assert.Equal("invested", new RecordBarterRules(new FakeLedger(), new RecordItems(Items())).Invest().Reason);

    [Fact]
    public void MiscItemsAreTradableFromTheirScalarRows()
    {
        var reader = Items();
        var gear = reader.Add("000006:a.esm", "MISC", "Gear", "Gear");
        gear.Scalars["MISC\\Value"] = "30";
        gear.Scalars["MISC\\Weight"] = "0.5";
        var rules = new RecordBarterRules(new FakeLedger { Factor = 1 }, new RecordItems(reader));

        Assert.Equal(30, rules.UnitPrice(BarterSide.Player, "000006:a.esm"));
        Assert.Equal(string.Empty, rules.Refusal(BarterSide.Player, "000006:a.esm"));
    }

    [Fact]
    public void HugePricesAreClampedAndHugeTotalsRefused()
    {
        var reader = Items();
        reader.Add("000006:a.esm", "MISC", "Gold", "Gold").Scalars["MISC\\Value"] = "2147483647";
        var rules = new RecordBarterRules(new FakeLedger { Factor = 1 }, new RecordItems(reader));

        Assert.Equal(RecordBarterRules.MaxUnitPrice, rules.UnitPrice(BarterSide.Player, "000006:a.esm"));
        Assert.Equal(new BarterQuote(0, false, RecordBarterRules.TooLargeText), rules.Quote([new BarterLine(BarterSide.Player, "000006:a.esm", int.MaxValue)]));
        Assert.Equal(new BarterQuote(0, false, RecordBarterRules.TooLargeText),
            rules.Quote([.. Enumerable.Repeat(new BarterLine(BarterSide.Player, "000006:a.esm", int.MaxValue), 1000)]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void LinesWithoutAPositiveCountAreRefused(int count)
    {
        var ledger = new FakeLedger();
        var rules = new RecordBarterRules(ledger, new RecordItems(Items()));
        var basket = new[] { new BarterLine(BarterSide.Player, "000002:a.esm", count) };

        Assert.Equal(new BarterQuote(0, false, RecordBarterRules.BadCountText), rules.Quote(basket));
        Assert.Equal(RecordBarterRules.BadCountText, rules.Commit(basket).Reason);
        Assert.Null(ledger.Committed);
    }

    [Fact]
    public void ContainerRulesRejectMissingCollaborators()
    {
        Assert.Equal("inventory", Assert.Throws<ArgumentNullException>(() => new RecordContainerRules(null!, new RecordItems(Items()))).ParamName);
        Assert.Equal("items", Assert.Throws<ArgumentNullException>(() => new RecordContainerRules(new FakeInventory(), null!)).ParamName);
    }
}

public sealed class TradeMenuArtTests
{
    private const string M = ContainerArt.M;
    private const string BM = "FilterHolder_mc/Menu_mc/";
    private const string Caps = BM + "CapsTransferInfo_mc/";

    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes(
        "$TAKE\tTAKE\n$TAKE ALL\tTAKE ALL\n$EXIT\tEXIT\n$STEAL\tSTEAL\n$ACCEPT\tACCEPT\n$CANCEL\tCANCEL\n$TO STEAL\tTO STEAL\n$TO PLACE\tTO PLACE\n"));

    private static readonly SwfTranslations BarterWords = SwfTranslations.Parse(Encoding.UTF8.GetBytes(
        "$SELL\tSELL\n$BUY\tBUY\n$ACCEPT\tACCEPT\n$RESET\tRESET\n$INVEST\tINVEST\n$EXIT\tEXIT\n"));

    private sealed class Rules(ContainerMode mode) : IContainerRules
    {
        public ContainerMode Mode => mode;
        public string Title => "Crate";
        public string PlayerListHeader => "Pack";
        public double CarryLimit => double.PositiveInfinity;
        public int Revision => 0;
        public IReadOnlyList<ContainerStack> ContainerStacks { get; } = [new("a", "Alpha", 1, 1, 7), new("b", "Bulk", 40, 0.5, 3)];
        public IReadOnlyList<ContainerStack> PlayerStacks { get; } = [new("p", "Pebble", 2, 1, 4)];
        public string Refusal(ContainerSide from, string itemId, int count) => string.Empty;
        public int Chance(ContainerSide from, string itemId) => from == ContainerSide.Container ? 35 : 80;
        public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count) => new(TransferStatus.Done);
    }

    private static MenuInputAction? Press(IReadOnlyList<KeyBinding>? overrides, MenuKey key)
    {
        var changes = new MenuInputMapper { KeyOverrides = overrides }.Map(MenuInputEvent.FromKey(key, true));
        return changes.Count == 0 ? null : changes[0].Action;
    }

    private static IReadOnlyList<(string Key, char Glyph, string Text)> Bar(ContainerController c, bool pad) =>
        SwfHintBars.Build(TradeMenuArt.Resolve(c.Hints, Words), pad, c.Pick is null ? ContainerArt.KeyOverrides : ContainerArt.QuantityHintKeys)
            .Select(h => (h.Key, h.Glyph, h.Text)).ToList();

    private static IReadOnlyList<(string Key, char Glyph, string Text)> BarterBar(BarterController c, bool pad) =>
        SwfHintBars.Build(TradeMenuArt.Resolve(c.Hints, BarterWords), pad, BarterArt.KeyOverrides).Select(h => (h.Key, h.Glyph, h.Text)).ToList();

    [Fact]
    public void The_container_keys_take_all_on_R_and_the_barter_keys_accept_on_R_reset_on_T_invest_on_Q_with_TAB_to_exit()
    {
        Assert.Equal(MenuInputAction.Favourite, Press(ContainerArt.KeyOverrides, MenuKey.R));
        Assert.Equal(MenuInputAction.Back, Press(ContainerArt.KeyOverrides, MenuKey.Tab));
        Assert.Equal(MenuInputAction.Back, Press(ContainerArt.KeyOverrides, MenuKey.Escape));
        Assert.Equal(MenuInputAction.Accept, Press(ContainerArt.KeyOverrides, MenuKey.Enter));
        Assert.Equal(MenuInputAction.Accept, Press(ContainerArt.KeyOverrides, MenuKey.Space));
        Assert.Equal(MenuInputAction.Accept, Press(ContainerArt.KeyOverrides, MenuKey.E));
        Assert.Null(Press(ContainerArt.KeyOverrides, MenuKey.F));
        Assert.Equal(MenuInputAction.Favourite, Press(BarterArt.KeyOverrides, MenuKey.R));
        Assert.Equal(MenuInputAction.Compare, Press(BarterArt.KeyOverrides, MenuKey.T));
        Assert.Equal(MenuInputAction.TabNext, Press(BarterArt.KeyOverrides, MenuKey.Q));
        Assert.Equal(MenuInputAction.Back, Press(BarterArt.KeyOverrides, MenuKey.Tab));
        Assert.Null(Press(BarterArt.KeyOverrides, MenuKey.C));
        Assert.Null(Press(BarterArt.KeyOverrides, MenuKey.E));
    }

    [Fact]
    public void The_container_hint_bar_shows_the_real_words_and_keys_including_stealing_and_the_E_accept_of_the_quantity_picker()
    {
        var c = new ContainerController(new Rules(ContainerMode.Loot));

        Assert.Equal([("Enter", '\0', "TAKE"), ("TAB", '\0', "EXIT"), ("R", '\0', "TAKE ALL")], Bar(c, false));
        Assert.Equal([("A", 'A', "TAKE"), ("B", 'B', "EXIT"), ("X", 'C', "TAKE ALL")], Bar(c, true));
        Assert.Equal(["STEAL", "EXIT", "TAKE ALL"], Bar(new ContainerController(new Rules(ContainerMode.Steal)), false).Select(h => h.Text));
        c.Handle(MenuInputAction.Down);
        c.Handle(MenuInputAction.Accept);
        Assert.Equal([("E", '\0', "ACCEPT"), ("TAB", '\0', "CANCEL")], Bar(c, false));
        Assert.Equal([("A", 'A', "ACCEPT"), ("B", 'B', "CANCEL")], Bar(c, true));
    }

    [Fact]
    public void The_pickpocket_clip_shows_the_percentage_and_caption_for_the_focused_side_and_stays_empty_when_stealing()
    {
        var c = new ContainerController(new Rules(ContainerMode.Pickpocket));
        var b = ContainerArt.Build(c, null, true, Words);

        Assert.Equal("35% ", b.Text[M + "PickpocketInfo_mc/Percent_tf"]);
        Assert.Equal("TO STEAL", b.Text[M + "PickpocketInfo_mc/Caption_tf"]);
        Assert.Contains(M + "PickpocketInfo_mc/Percent_tf", b.Show);
        Assert.DoesNotContain(M + "PickpocketInfo_mc/Percent_tf", b.Hide);

        c.Handle(MenuInputAction.Right);
        b = ContainerArt.Build(c, null, true, Words);

        Assert.Equal("80% ", b.Text[M + "PickpocketInfo_mc/Percent_tf"]);
        Assert.Equal("TO PLACE", b.Text[M + "PickpocketInfo_mc/Caption_tf"]);
        var steal = new ContainerController(new Rules(ContainerMode.Steal));
        Assert.Contains(M + "PickpocketInfo_mc/Percent_tf", ContainerArt.Build(steal).Hide);
    }

    [Fact]
    public void Switching_to_a_list_plays_the_bartering_cue_for_the_destination_and_a_quantity_change_plays_the_quantity_cue()
    {
        Assert.Equal(["UIBarterHorizontalRight"], TradeMenuArt.Sounds(true, true, false));
        Assert.Equal(["UIBarterHorizontalLeft"], TradeMenuArt.Sounds(true, false, false));
        Assert.Equal(["UIMenuQuantity"], TradeMenuArt.Sounds(false, true, true));
        Assert.Empty(TradeMenuArt.Sounds(false, true, false));
    }

    [Fact]
    public void The_barter_hint_bar_shows_the_real_words_the_pad_keys_X_Y_and_RB_and_says_buy_on_the_vendor_list()
    {
        var c = new BarterController(new BarterControllerTests.FakeRules());

        Assert.Equal([("Enter", '\0', "SELL"), ("TAB", '\0', "EXIT"), ("T", '\0', "RESET"), ("R", '\0', "ACCEPT"), ("Q", '\0', "INVEST")], BarterBar(c, false));
        Assert.Equal([("A", 'A'), ("B", 'B'), ("Y", 'D'), ("X", 'C'), ("RB", 'L')], BarterBar(c, true).Select(h => (h.Key, h.Glyph)));
        c.Handle(MenuInputAction.Right);
        Assert.Equal("BUY", BarterBar(c, false)[0].Text);
    }

    [Fact]
    public void The_triggers_switch_sides_and_a_held_repeat_stays_on_the_chosen_side()
    {
        var barter = new BarterController(new BarterControllerTests.FakeRules());
        var container = new ContainerController(new Rules(ContainerMode.Loot));

        barter.Handle(MenuInputAction.PageDown);
        barter.Handle(MenuInputAction.PageDown);
        Assert.Equal(BarterSide.Vendor, barter.Side);
        barter.Handle(MenuInputAction.PageUp);
        barter.Handle(MenuInputAction.PageUp);
        Assert.Equal(BarterSide.Player, barter.Side);

        container.Handle(MenuInputAction.PageUp);
        container.Handle(MenuInputAction.PageUp);
        Assert.Equal(ContainerSide.Player, container.Side);
        container.Handle(MenuInputAction.PageDown);
        container.Handle(MenuInputAction.PageDown);
        Assert.Equal(ContainerSide.Container, container.Side);
    }

    [Fact]
    public void Selling_shows_the_left_arrow_toward_the_player_and_the_caps_change_and_an_empty_basket_hides_the_clip()
    {
        var rules = new BarterControllerTests.FakeRules();
        var c = new BarterController(rules);
        var b = BarterArt.Build(c, rules);

        foreach (var part in new[] { "TransferCaps_tf", "TransferCapsIcon_mc", "TotalCost_tf", "Background_mc", "CapsArrowLeft_mc", "CapsArrowRight_mc" })
            Assert.Contains(Caps + part, b.Hide);
        Assert.False(b.Text.ContainsKey(Caps + "TransferCaps_tf"));
        Assert.Equal("100", b.Text[BM + "PlayerInventory_mc/PlayerCaps_tf"]);
        Assert.Equal("100", b.Text[BM + "ContainerInventory_mc/VendorCaps_tf"]);

        c.Handle(MenuInputAction.Accept);
        b = BarterArt.Build(c, rules);

        Assert.Equal("10", b.Text[Caps + "TransferCaps_tf"]);
        Assert.Contains(Caps + "CapsArrowLeft_mc", b.Show);
        Assert.Contains(Caps + "CapsArrowRight_mc", b.Hide);
        Assert.Contains(Caps + "TotalCost_tf", b.Show);
        Assert.Equal("100 (+10)", b.Text[BM + "PlayerInventory_mc/PlayerCaps_tf"]);
        Assert.Equal("100 (-10)", b.Text[BM + "ContainerInventory_mc/VendorCaps_tf"]);
        foreach (var part in new[] { "TotalCost_tf", "TransferCaps_tf", "TransferCapsIcon_mc", "CapsArrowLeft_mc", "CapsArrowRight_mc" })
            Assert.DoesNotContain(Caps + part, b.Alpha.Keys);
    }

    [Fact]
    public void Buying_shows_the_right_arrow_toward_the_vendor_and_greys_the_clip_when_the_trade_cannot_be_afforded()
    {
        var rules = new BarterControllerTests.FakeRules { PlayerCaps = 5 };
        var c = new BarterController(rules);
        c.Handle(MenuInputAction.PageDown);
        c.Handle(MenuInputAction.Accept);
        var b = BarterArt.Build(c, rules);

        Assert.Equal("30", b.Text[Caps + "TransferCaps_tf"]);
        Assert.Contains(Caps + "CapsArrowRight_mc", b.Show);
        Assert.Contains(Caps + "CapsArrowLeft_mc", b.Hide);
        Assert.Equal("5 (-30)", b.Text[BM + "PlayerInventory_mc/PlayerCaps_tf"]);
        Assert.Equal("100 (+30)", b.Text[BM + "ContainerInventory_mc/VendorCaps_tf"]);
        Assert.Equal(0.5, b.Alpha[Caps + "CapsArrowRight_mc"]);
        Assert.Equal(0.5, b.Alpha[Caps + "TotalCost_tf"]);
    }

    sealed class FixedMetrics(Dictionary<string, double> widths) : ISwfMetrics
    {
        public bool Origin(string path, out double x, out double y) { x = y = 0; return widths.ContainsKey(path); }

        public bool TextSpan(string path, string value, out double left, out double right)
        {
            left = 0;
            if (!widths.TryGetValue(path, out right)) return false;
            return true;
        }
    }

    [Fact]
    public void Pickpocket_info_abuts_caption_to_percent_and_centers_on_stage_when_metrics_available()
    {
        var c = new ContainerController(new Rules(ContainerMode.Pickpocket));
        var metrics = new FixedMetrics(new()
        {
            [M + "PickpocketInfo_mc/Percent_tf"] = 48,
            [M + "PickpocketInfo_mc/Caption_tf"] = 92,
        });
        var b = ContainerArt.Build(c, null, true, Words, metrics);

        Assert.Equal(48 - ContainerArt.PickpocketCaptionDesignX, b.Place[M + "PickpocketInfo_mc/Caption_tf"].Tx, 6);
        Assert.Equal((ContainerArt.StageWidth - 140) / 2 - ContainerArt.PickpocketDesignX, b.Place[M + "PickpocketInfo_mc"].Tx, 6);
        Assert.DoesNotContain(M + "PickpocketInfo_mc", ContainerArt.Build(c, null, true, Words).Place.Keys);
    }

    [Fact]
    public void Barter_caps_transfer_translates_total_cost_shifts_background_and_centers_amount()
    {
        var rules = new BarterControllerTests.FakeRules();
        var words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$TOTAL COST\tTOTAL COST\n"));
        var metrics = new FixedMetrics(new() { [Caps + "TransferCaps_tf"] = 40 });
        var c = new BarterController(rules);
        c.Handle(MenuInputAction.Accept);
        var sell = BarterArt.Build(c, rules, null, true, words, metrics);

        Assert.Equal("TOTAL COST", sell.Text[Caps + "TotalCost_tf"]);
        Assert.Equal((BarterArt.CapsBackgroundLeftX - BarterArt.CapsTransferX - BarterArt.CapsBackgroundDesignX) * BarterArt.CapsTransferScale, sell.Place[Caps + "Background_mc"].Tx, 6);
        var expectedGap = BarterArt.TransferCapsTextDesignX - BarterArt.TransferCapsIconDesignX;
        var expectedIconX = (BarterArt.StageWidth - (expectedGap + 40 * BarterArt.TransferCapsTextScale)) / 2 - BarterArt.CapsTransferX;
        var expectedShift = (expectedIconX - BarterArt.TransferCapsIconDesignX) * BarterArt.CapsTransferScale;
        Assert.Equal(expectedShift, sell.Place[Caps + "TransferCapsIcon_mc"].Tx, 6);
        Assert.Equal(expectedShift, sell.Place[Caps + "TransferCaps_tf"].Tx, 6);

        var buy = new BarterController(rules);
        buy.Handle(MenuInputAction.PageDown);
        buy.Handle(MenuInputAction.Accept);
        var buyBindings = BarterArt.Build(buy, rules, null, true, words, metrics);
        Assert.Equal((BarterArt.CapsBackgroundRightX - BarterArt.CapsTransferX - BarterArt.CapsBackgroundDesignX) * BarterArt.CapsTransferScale, buyBindings.Place[Caps + "Background_mc"].Tx, 6);
    }

    [Fact]
    public void Inactive_side_brackets_close_hidden_arrow_gaps_matching_fo4_as3()
    {
        var active = SwfBracketLines.Polylines(new SwfBracket("p", "h", 320, 353, true), 11, 120);
        var inactive = SwfBracketLines.Polylines(new SwfBracket("p", "h", 320, 353, false), 11, 120);

        Assert.Equal(11, active[0][2].X, 6);
        Assert.Equal(11 + SwfBracketLines.InactiveLeftInset, inactive[0][2].X, 6);
        Assert.Equal(11 + 120 + SwfBracketLines.ArrowWidth, active[1][0].X, 6);
        Assert.Equal(11 + 120 + SwfBracketLines.ArrowWidth - SwfBracketLines.InactiveRightInset, inactive[1][0].X, 6);

        var c = new ContainerController(new Rules(ContainerMode.Loot));
        var cb = ContainerArt.Build(c);
        Assert.Contains(cb.Brackets, br => br.Header == ContainerArt.ContainerAnchor && br.ArrowsVisible);
        Assert.Contains(cb.Brackets, br => br.Header == ContainerArt.PlayerAnchor && !br.ArrowsVisible);
    }

    [Fact]
    public void The_barter_art_card_draws_only_card_rows_and_never_basket_totals_messages_or_the_leave_prompt()
    {
        var rules = new BarterControllerTests.FakeRules();
        var c = new BarterController(rules);
        Assert.Empty(BarterArt.Build(c, rules, null, false).Sprites);
        Assert.NotEmpty(BarterArt.Build(c, rules).Sprites);
        c.Handle(MenuInputAction.Accept);
        c.Handle(MenuInputAction.TabPrev);
        c.Handle(MenuInputAction.TabPrev);

        Assert.NotEmpty(c.Message);
        Assert.All(BarterArt.Build(c, rules).Sprites, s => Assert.Equal(ItemCardArt.Entry, s.Template));

        var staged = new BarterController(rules);
        staged.Handle(MenuInputAction.Accept);
        Assert.All(BarterArt.Build(staged, rules).Sprites, s => Assert.Equal(ItemCardArt.Entry, s.Template));
        staged.Handle(MenuInputAction.Back);
        Assert.True(staged.IsConfirming);
        Assert.Empty(BarterArt.Build(staged, rules).Sprites);
    }

    [Fact]
    public void A_refused_commit_requests_the_vendor_caps_box_only_when_the_vendor_is_short()
    {
        static List<string> Boxes(BarterControllerTests.FakeRules rules, MenuInputAction side)
        {
            var keys = new List<string>();
            var c = new BarterController(rules);
            c.BoxRequested += keys.Add;
            c.Handle(side);
            c.Handle(MenuInputAction.Accept);
            c.Handle(MenuInputAction.Favourite);
            return keys;
        }
        Assert.Empty(Boxes(new BarterControllerTests.FakeRules { PlayerCaps = 5 }, MenuInputAction.Right));
        Assert.Equal([BarterController.VendorCapsTooLowWord], Boxes(new BarterControllerTests.FakeRules { VendorCaps = 5 }, MenuInputAction.Left));
    }
}

public class BarterItemCardArtTests
{
    [Fact]
    public void The_barter_card_carries_the_selected_row_price_and_draws_three_sprites()
    {
        var rules = new BarterControllerTests.FakeRules();
        var ctrl = new BarterController(rules);

        Assert.Equal([new CardEntry(ItemCardArt.ValueKey, "10")], ctrl.CardEntries);
        Assert.Single(BarterArt.Build(ctrl, rules).Sprites);
        ctrl.Handle(MenuInputAction.Right);
        Assert.Equal(ItemCardArt.ValueKey, Assert.Single(ctrl.CardEntries).Label);
    }
}

public class BarterControllerEdgeTests
{
    sealed class StubRules : IBarterRules
    {
        public int Revision { get; set; }

        public List<BarterStack> Player { get; } = new() { new BarterStack("pipe", "Pipe", 2) };

        public List<BarterStack> Vendor { get; } = new() { new BarterStack("gun", "Rifle", 1) };

        public Func<BarterSide, string, int> Price { get; set; } = (side, _) => side == BarterSide.Player ? 10 : 30;

        public Func<IReadOnlyList<BarterLine>, BarterQuote> QuoteOf { get; set; } = _ => new BarterQuote(0, true);

        public Func<IReadOnlyList<BarterLine>, ActionResult> CommitOf { get; set; } = _ => new ActionResult(true);

        public Func<ActionResult> InvestOf { get; set; } = () => new ActionResult(true);

        public bool CanInvest { get; set; } = true;

        public int Commits { get; private set; }

        public string VendorName => "Vic";

        public string PlayerListHeader => "Mine";

        public string VendorListHeader => "Theirs";

        public int PlayerCaps => 100;

        public int VendorCaps => 100;

        public IReadOnlyList<BarterStack> PlayerStacks => Player;

        public IReadOnlyList<BarterStack> VendorStacks => Vendor;

        public int InvestAmount => 50;

        public int UnitPrice(BarterSide side, string itemId) => Price(side, itemId);

        public string Refusal(BarterSide side, string itemId) => string.Empty;

        public BarterQuote Quote(IReadOnlyList<BarterLine> basket) => QuoteOf(basket);

        public ActionResult Commit(IReadOnlyList<BarterLine> basket)
        {
            Commits++;
            return CommitOf(basket);
        }

        public ActionResult Invest() => InvestOf();
    }

    static (BarterController Ctrl, StubRules Rules) Make()
    {
        var rules = new StubRules();
        return (new BarterController(rules), rules);
    }

    [Fact]
    public void A_commit_press_after_an_unticked_revision_change_prunes_the_basket_and_asks_again_once()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Accept);
        rules.Player[0] = new BarterStack("pipe", "Pipe", 1);
        rules.Revision++;

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal(BarterController.ChangedText, ctrl.Message);
        Assert.Equal(new BarterLine(BarterSide.Player, "pipe", 1), ctrl.Basket.Single());
        Assert.Equal(0, rules.Commits);

        ctrl.Handle(MenuInputAction.Favourite);
        Assert.Equal(BarterController.CheckAgainText, ctrl.Message);
        Assert.Equal(0, rules.Commits);

        ctrl.Handle(MenuInputAction.Favourite);
        Assert.Equal(0, rules.Commits);
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(1, rules.Commits);
    }

    [Fact]
    public void A_stale_inventory_clamps_the_basket_and_blocks_the_next_commit_press_once()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Accept);
        rules.Player[0] = new BarterStack("pipe", "Pipe", 1);
        rules.Revision++;
        ctrl.Tick(0.1);

        Assert.Equal(BarterController.ChangedText, ctrl.Message);
        Assert.Equal(1, ctrl.Basket.Single().Count);

        ctrl.Handle(MenuInputAction.Favourite);
        Assert.Equal(BarterController.CheckAgainText, ctrl.Message);
        Assert.Equal(0, rules.Commits);

        ctrl.Handle(MenuInputAction.Favourite);
        Assert.Equal(0, rules.Commits);
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(1, rules.Commits);
    }

    [Fact]
    public void Taking_back_from_two_staged_leaves_one_staged()
    {
        var (ctrl, _) = Make();
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.TabPrev);

        Assert.Equal("Pipe x 1 (1 staged) - 10 caps", ctrl.List.RowText(0));
        Assert.Equal(1, ctrl.Basket.Single().Count);
    }

    [Fact]
    public void Reset_with_nothing_staged_says_so()
    {
        var (ctrl, _) = Make();

        ctrl.Handle(MenuInputAction.Compare);

        Assert.Equal(BarterController.NothingStagedText, ctrl.Message);
    }

    [Fact]
    public void The_detail_before_anything_is_staged_is_the_side_heading_and_the_unit_price()
    {
        var (ctrl, _) = Make();

        Assert.Equal(new[] { new MenuTextLine("Mine", LineTone.Heading), new MenuTextLine("Pipe: 10 caps each") }, ctrl.DetailLines);
    }

    [Fact]
    public void A_row_without_a_price_reads_dashes_in_the_list_and_the_detail()
    {
        var (ctrl, rules) = Make();
        rules.Price = (_, _) => -1;
        rules.Revision++;
        ctrl.Tick(0.1);

        Assert.Equal("Pipe x 2 - --", ctrl.List.RowText(0));
        Assert.Equal("Pipe: -- each", ctrl.DetailLines[1].Text);
    }

    [Fact]
    public void Selling_only_says_you_receive_and_buying_only_says_you_pay()
    {
        var (ctrl, rules) = Make();
        rules.QuoteOf = basket => new BarterQuote(10, true);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new MenuTextLine("You receive 10 caps"), ctrl.DetailLines[^1]);

        rules.QuoteOf = basket => new BarterQuote(-30, true);
        ctrl.Handle(MenuInputAction.TabPrev);
        ctrl.Handle(MenuInputAction.Right);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new MenuTextLine("You pay 30 caps"), ctrl.DetailLines[^1]);
    }

    [Fact]
    public void A_quote_that_is_zero_reads_as_receiving_nothing()
    {
        var (ctrl, rules) = Make();
        rules.QuoteOf = _ => new BarterQuote(0, true);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new MenuTextLine("You receive 0 caps"), ctrl.DetailLines[^1]);
    }

    [Fact]
    public void The_most_negative_net_is_shown_without_overflowing()
    {
        var (ctrl, rules) = Make();
        rules.QuoteOf = _ => new BarterQuote(int.MinValue, false, "No.");
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new MenuTextLine("You pay 2147483648 caps"), ctrl.DetailLines[^2]);
        Assert.Equal(new MenuTextLine("No.", LineTone.Bad), ctrl.DetailLines[^1]);
    }

    [Fact]
    public void A_refused_quote_without_text_says_not_available_in_the_detail_and_on_commit()
    {
        var (ctrl, rules) = Make();
        rules.QuoteOf = _ => new BarterQuote(5, false);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new MenuTextLine(BarterController.NotAvailableText, LineTone.Bad), ctrl.DetailLines[^1]);

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal(BarterController.NotAvailableText, ctrl.Message);
        Assert.Equal(0, rules.Commits);
    }

    [Fact]
    public void A_failed_commit_without_a_reason_says_the_standard_failure()
    {
        var (ctrl, rules) = Make();
        rules.CommitOf = _ => new ActionResult(false);
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Favourite);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(BarterController.FailedText, ctrl.Message);
        Assert.NotEmpty(ctrl.Basket);
    }

    [Fact]
    public void The_basket_lists_player_lines_before_vendor_lines_and_ids_in_ordinal_order()
    {
        var (ctrl, rules) = Make();
        rules.Player.Clear();
        rules.Player.AddRange(new[] { new BarterStack("b", "Bee", 1), new BarterStack("B", "Cap Bee", 1), new BarterStack("a", "Ay", 1) });
        rules.Revision++;
        ctrl.Tick(0.1);
        ctrl.Handle(MenuInputAction.Right);
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Left);
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(
            new[]
            {
                new BarterLine(BarterSide.Player, "B", 1),
                new BarterLine(BarterSide.Player, "a", 1),
                new BarterLine(BarterSide.Player, "b", 1),
                new BarterLine(BarterSide.Vendor, "gun", 1),
            },
            ctrl.Basket);
    }

    [Fact]
    public void Stacks_without_an_id_or_a_positive_count_are_not_listed()
    {
        var (ctrl, rules) = Make();
        rules.Player.Clear();
        rules.Player.AddRange(new[]
        {
            new BarterStack("", "Blank", 1), new BarterStack("  ", "Space", 1), new BarterStack("zero", "Zero", 0),
            new BarterStack("neg", "Neg", -2), new BarterStack("ok", "Ok", 3),
        });
        rules.Revision++;
        ctrl.Tick(0.1);

        Assert.Equal(new[] { "Ok x 3 - 10 caps" }, WorkshopTestHelpers.RowTexts(ctrl.List));
    }

    [Fact]
    public void Asking_to_discard_shows_the_question_and_confirm_and_cancel_hints()
    {
        var (ctrl, _) = Make();
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Back);

        Assert.Equal(new[] { new MenuTextLine("Drop the staged items and leave?", LineTone.Heading) }, ctrl.DetailLines);
        Assert.Equal(
            new[] { new MenuHint(MenuInputAction.Accept, "$ACCEPT"), new MenuHint(MenuInputAction.Back, "$CANCEL") },
            ctrl.Hints);
    }

    [Fact]
    public void Commit_asks_the_confirm_trade_box_and_only_a_yes_commits()
    {
        var (ctrl, rules) = Make();
        var keys = new List<string>();
        ctrl.BoxRequested += keys.Add;
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal([BarterController.ConfirmTradeWord], keys);
        Assert.True(ctrl.IsConfirming);
        Assert.Equal(0, rules.Commits);
        ctrl.Handle(MenuInputAction.Back);
        Assert.False(ctrl.IsConfirming);
        Assert.Equal(0, rules.Commits);
        Assert.NotEmpty(ctrl.Basket);
        ctrl.Handle(MenuInputAction.Favourite);
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(1, rules.Commits);
        Assert.Empty(ctrl.Basket);
    }

    [Fact]
    public void A_trade_or_invest_box_that_did_not_open_leaves_no_confirm_pending_but_the_cancel_box_stays()
    {
        var (ctrl, rules) = Make();
        ctrl.BoxRequested += _ => ctrl.BoxNotShown();
        ctrl.Handle(MenuInputAction.TabNext);
        Assert.False(ctrl.IsConfirming);
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Favourite);
        Assert.False(ctrl.IsConfirming);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(0, rules.Commits);
        ctrl.Handle(MenuInputAction.Back);
        Assert.True(ctrl.IsConfirming);
    }

    [Fact]
    public void A_revision_change_before_the_yes_resyncs_the_basket_and_does_not_commit()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Favourite);
        rules.Revision++;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(BarterController.ChangedText, ctrl.Message);
        Assert.Equal(0, rules.Commits);
        Assert.False(ctrl.IsConfirming);
        Assert.NotEmpty(ctrl.Basket);
    }

    [Fact]
    public void A_basket_pruned_by_a_tick_while_the_confirm_box_is_up_is_not_committed_by_a_yes()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Favourite);
        rules.Player[0] = new BarterStack("pipe", "Pipe", 1);
        rules.Revision++;
        ctrl.Tick(0.1);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(BarterController.ChangedText, ctrl.Message);
        Assert.Equal(0, rules.Commits);
        Assert.False(ctrl.IsConfirming);
    }

    [Fact]
    public void Leaving_with_a_basket_asks_the_cancel_trade_box_and_leaving_empty_asks_nothing()
    {
        var (ctrl, _) = Make();
        var keys = new List<string>();
        ctrl.BoxRequested += keys.Add;
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Back);

        Assert.Equal([BarterController.CancelTradeInProgressWord], keys);

        var (empty, _) = Make();
        empty.BoxRequested += keys.Add;
        empty.Handle(MenuInputAction.Back);
        Assert.Single(keys);
        Assert.True(empty.IsFinished);
    }

    [Fact]
    public void Invest_asks_the_invest_confirm_setting_box()
    {
        var (ctrl, _) = Make();
        var keys = new List<string>();
        ctrl.BoxRequested += keys.Add;

        ctrl.Handle(MenuInputAction.TabNext);

        Assert.Equal([BarterController.InvestConfirmSetting], keys);
    }

    [Fact]
    public void Browsing_hints_name_every_trade_action()
    {
        var (ctrl, _) = Make();

        Assert.Equal(
            new[]
            {
                new MenuHint(MenuInputAction.Accept, "$SELL"),
                new MenuHint(MenuInputAction.Favourite, "$ACCEPT"),
                new MenuHint(MenuInputAction.Compare, "$RESET"),
                new MenuHint(MenuInputAction.TabNext, "$INVEST"),
                new MenuHint(MenuInputAction.Back, "$EXIT"),
            },
            ctrl.Hints);
    }

    [Fact]
    public void A_successful_invest_says_invested_and_the_revision_it_caused_stays_silent()
    {
        var (ctrl, rules) = Make();
        rules.InvestOf = () =>
        {
            rules.Revision++;
            return new ActionResult(true);
        };
        ctrl.Handle(MenuInputAction.TabNext);

        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Tick(0.1);

        Assert.False(ctrl.IsConfirming);
        Assert.Equal("Invested.", ctrl.Message);
    }

    [Theory]
    [InlineData("Out of caps.", "Out of caps.")]
    [InlineData("", "That didn't work.")]
    public void A_failed_invest_shows_the_reason_or_the_standard_failure(string reason, string expected)
    {
        var (ctrl, rules) = Make();
        rules.InvestOf = () => new ActionResult(false, reason);
        ctrl.Handle(MenuInputAction.TabNext);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(expected, ctrl.Message);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void Input_arriving_while_the_rules_commit_is_swallowed()
    {
        var (ctrl, rules) = Make();
        var inner = new List<bool>();
        rules.CommitOf = _ =>
        {
            inner.Add(ctrl.Handle(MenuInputAction.Favourite));
            inner.Add(ctrl.Handle(MenuInputAction.Back));
            return new ActionResult(true);
        };
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Favourite);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { true, true }, inner);
        Assert.Equal(1, rules.Commits);
        Assert.False(ctrl.IsFinished);
        Assert.Empty(ctrl.Basket);
    }

    [Fact]
    public void A_finished_menu_ignores_further_input()
    {
        var (ctrl, _) = Make();
        ctrl.Handle(MenuInputAction.Back);

        Assert.True(ctrl.IsFinished);
        Assert.False(ctrl.Handle(MenuInputAction.Down));
    }

    [Fact]
    public void Staging_on_the_vendor_side_shows_the_staged_count_and_the_buy_price()
    {
        var (ctrl, _) = Make();
        ctrl.Handle(MenuInputAction.Right);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("Rifle x 0 (1 staged) - 30 caps", ctrl.List.RowText(0));
        Assert.Equal(new BarterLine(BarterSide.Vendor, "gun", 1), ctrl.Basket.Single());
    }

    [Fact]
    public void A_stack_name_missing_from_the_stacks_falls_back_to_the_item_id_in_the_basket_detail()
    {
        var (ctrl, rules) = Make();
        ctrl.Handle(MenuInputAction.Accept);
        rules.Player.Clear();
        rules.Player.Add(new BarterStack("other", "Other", 1));

        Assert.Contains("Sell pipe x 1", WorkshopTestHelpers.Texts(ctrl));
    }
}

public class BarterPerkTests
{
    static readonly FormKey Haggle = new("a.esm", 0xF01);
    static readonly FormKey Markup = new("a.esm", 0xF02);
    static readonly FormKey Gate = new("a.esm", 0xF03);

    sealed class FakeFacts : IRecipeFacts
    {
        public HashSet<FormKey> Perks { get; } = new();

        public double? Level => null;
        public bool? HasPerk(FormKey perk) => Perks.Contains(perk);
        public bool? HasKeyword(FormKey keyword) => null;
        public double? Global(FormKey global) => null;
        public int ItemCount(FormKey item) => 0;
    }

    sealed class Source : IBarterPerkSource
    {
        public List<HeldPerk> Player { get; } = new();
        public List<HeldPerk> Vendor { get; } = new();
        public Dictionary<FormKey, PerkEntryPointsRecord> Perks { get; } = new();
        public FakeFacts? PlayerFacts { get; set; }
        public FakeFacts? VendorFacts { get; set; }

        public IReadOnlyList<HeldPerk> Held(BarterActor actor) => actor == BarterActor.Player ? Player : Vendor;
        public PerkEntryPointsRecord? EntryPoints(FormKey perk) => Perks.GetValueOrDefault(perk);
        public IRecipeFacts? Facts(BarterActor actor) => actor == BarterActor.Player ? PlayerFacts : VendorFacts;
    }

    static PerkEntryPointEffect Row(byte entry, byte rank, float? value, byte function = BarterPerks.MultiplyValue,
        params PerkEntryPointTab[] tabs) =>
        new(rank, 0, entry, function, value is null ? null : (byte)1, value, tabs);

    static void Add(Source source, FormKey perk, params PerkEntryPointEffect[] effects) =>
        source.Perks[perk] = new PerkEntryPointsRecord(perk, effects);

    static PerkEntryPointTab Tab(sbyte runOn, string function, FormKey? param1, float value, uint conditionRunOn = 0) =>
        new(runOn, new[]
        {
            new RecipeCondition(
                new RadicleCondition(0, BitConverter.SingleToUInt32Bits(value), RadicleConditionFunctions.Id(function)!.Value, 0, 0, 0, conditionRunOn, 0, 0, null, null),
                null, param1, null, null),
        });

    static void Near(float expected, float actual) => Assert.InRange(actual, expected - 1e-5f, expected + 1e-5f);

    static readonly BarterSettings Esm = new(Max: 3, Min: 2, BuyMax: 1.2f, SellMax: 0.8f);

    [Fact]
    public void Player_entry_values_apply_rank_and_ignore_unknown_conditions()
    {
        var source = new Source();
        source.Player.Add(new HeldPerk(Haggle, 2));
        Add(source, Haggle, Row(PlayerPerkValues.HackingGuesses, 0, 9, 2),
            Row(PlayerPerkValues.HackingGuesses, 1, 1, 2),
            Row(PlayerPerkValues.HackingGuesses, 1, 8, 2, Tab(1, "HasPerk", Gate, 1)));
        Assert.Equal(5, PlayerPerkValues.Apply(source, PlayerPerkValues.HackingGuesses, 4));
        Assert.Equal(4, PlayerPerkValues.Apply(source, PlayerPerkValues.LockpickSweetSpot, 4));
    }

    [Fact]
    public void No_source_or_no_held_perk_leaves_the_price_unchanged()
    {
        Near(1f, BarterPerks.Modifier(null, false));
        Near(1f, BarterPerks.Modifier(new Source(), true));
        var source = new Source();
        Add(source, Haggle, Row(BarterPerks.ModBuyPrices, 0, 0.5f));
        Near(1f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void Buying_uses_the_buy_entry_and_selling_the_sell_entry()
    {
        var source = new Source();
        source.Player.Add(new HeldPerk(Haggle, 1));
        Add(source, Haggle, Row(BarterPerks.ModBuyPrices, 0, 0.75f), Row(BarterPerks.ModSellPrices, 0, 1.25f));

        Near(0.75f, BarterPerks.Modifier(source, false));
        Near(1.25f, BarterPerks.Modifier(source, true));
    }

    [Fact]
    public void Only_the_effect_row_matching_the_held_rank_applies()
    {
        var source = new Source();
        Add(source, Haggle, Row(BarterPerks.ModBuyPrices, 0, 0.9f), Row(BarterPerks.ModBuyPrices, 1, 0.8f), Row(BarterPerks.ModBuyPrices, 2, 0.7f));
        source.Player.Add(new HeldPerk(Haggle, 2));

        Near(0.8f, BarterPerks.Modifier(source, false));

        source.Player[0] = new HeldPerk(Haggle, 3);
        Near(0.7f, BarterPerks.Modifier(source, false));

        source.Player[0] = new HeldPerk(Haggle, 9);
        Near(1f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void A_held_rank_below_one_reads_the_first_effect_row()
    {
        var source = new Source();
        Add(source, Haggle, Row(BarterPerks.ModBuyPrices, 0, 0.9f));
        source.Player.Add(new HeldPerk(Haggle, 0));

        Near(0.9f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void Vendor_held_barter_perks_do_not_apply_only_player_perks_run_with_vendor_as_target()
    {
        var source = new Source();
        Add(source, Haggle, Row(BarterPerks.ModBuyPrices, 0, 0.5f));
        Add(source, Markup, Row(BarterPerks.ModBuyPrices, 0, 1.25f));
        source.Player.Add(new HeldPerk(Haggle, 1));
        source.Vendor.Add(new HeldPerk(Markup, 1));

        Near(0.5f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void All_standard_entry_point_math_functions_apply_for_barter_perks()
    {
        var source = new Source();
        source.Player.Add(new HeldPerk(Haggle, 1));
        Add(source, Haggle,
            Row(BarterPerks.ModBuyPrices, 0, 2f, function: OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.SetValue),
            Row(BarterPerks.ModBuyPrices, 0, 0.5f, function: OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.AddValue),
            Row(BarterPerks.ModBuyPrices, 0, 0.5f, function: OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.MultiplyValue));

        Near(1.25f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void Invalid_barter_perk_rows_are_ignored_and_valid_multiplier_survives()
    {
        var source = new Source();
        source.Player.Add(new HeldPerk(Haggle, 1));
        Add(source, Haggle,
            Row(BarterPerks.ModBuyPrices, 0, null),
            Row(BarterPerks.ModBuyPrices, 0, float.NaN),
            Row(BarterPerks.ModBuyPrices, 0, 0.5f));

        Near(0.5f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void A_perk_the_source_cannot_read_is_skipped()
    {
        var source = new Source();
        source.Player.Add(new HeldPerk(Haggle, 1));

        Near(1f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void A_tab_whose_conditions_are_false_for_the_holder_skips_the_row_and_a_true_one_keeps_it()
    {
        var source = new Source { PlayerFacts = new FakeFacts() };
        source.Player.Add(new HeldPerk(Haggle, 1));
        Add(source, Haggle, Row(BarterPerks.ModBuyPrices, 0, 0.5f, tabs: [Tab(0, "HasPerk", Gate, 1f)]));

        Near(1f, BarterPerks.Modifier(source, false));

        source.PlayerFacts.Perks.Add(Gate);
        Near(0.5f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void Without_facts_a_tabbed_row_applies_to_every_tab()
    {
        var source = new Source();
        source.Player.Add(new HeldPerk(Haggle, 1));
        Add(source, Haggle, Row(BarterPerks.ModBuyPrices, 0, 0.5f, tabs: [Tab(0, "HasPerk", Gate, 1f)]));

        Near(0.5f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void A_condition_the_facts_cannot_decide_keeps_the_row()
    {
        var source = new Source { PlayerFacts = new FakeFacts() };
        source.Player.Add(new HeldPerk(Haggle, 1));
        Add(source, Haggle, Row(BarterPerks.ModBuyPrices, 0, 0.5f, tabs: [Tab(0, "HasPerk", Gate, 1f, conditionRunOn: 1)]));

        Near(0.5f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void A_run_on_target_tab_is_judged_with_the_other_actor_s_facts()
    {
        var source = new Source { PlayerFacts = new FakeFacts(), VendorFacts = new FakeFacts() };
        source.Player.Add(new HeldPerk(Haggle, 1));
        Add(source, Haggle, Row(BarterPerks.ModBuyPrices, 0, 0.5f, tabs: [Tab(BarterPerks.RunOnTarget, "HasPerk", Gate, 1f)]));

        Near(1f, BarterPerks.Modifier(source, false));

        source.VendorFacts.Perks.Add(Gate);
        Near(0.5f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void Vendor_perks_with_target_conditions_are_ignored()
    {
        var source = new Source { PlayerFacts = new FakeFacts(), VendorFacts = new FakeFacts() };
        source.Vendor.Add(new HeldPerk(Markup, 1));
        Add(source, Markup, Row(BarterPerks.ModBuyPrices, 0, 0.5f, tabs: [Tab(BarterPerks.RunOnTarget, "HasPerk", Gate, 1f)]));

        Near(1f, BarterPerks.Modifier(source, false));
        source.PlayerFacts.Perks.Add(Gate);
        Near(1f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void Other_tab_subjects_retain_holder_condition_behavior()
    {
        var source = new Source { PlayerFacts = new FakeFacts() };
        source.Player.Add(new HeldPerk(Haggle, 1));
        Add(source, Haggle, Row(BarterPerks.ModBuyPrices, 0, 0.5f, tabs: [Tab(2, "HasPerk", Gate, 1f)]));

        Near(1f, BarterPerks.Modifier(source, false));
        source.PlayerFacts.Perks.Add(Gate);
        Near(0.5f, BarterPerks.Modifier(source, false));
    }

    [Fact]
    public void Every_tab_must_pass()
    {
        var source = new Source { PlayerFacts = new FakeFacts() };
        source.PlayerFacts.Perks.Add(Gate);
        source.Player.Add(new HeldPerk(Haggle, 1));
        Add(source, Haggle, Row(BarterPerks.ModBuyPrices, 0, 0.5f, tabs: [Tab(0, "HasPerk", Gate, 1f), Tab(0, "HasPerk", Markup, 1f)]));

        Near(1f, BarterPerks.Modifier(source, false));
    }

    [Theory]
    [InlineData(0.4f, 1.2f)]
    [InlineData(0.8f, 2f)]
    public void The_buy_floor_applies_after_the_perk(float perk, float expected) =>
        Near(expected, BarterFormula.Multiplier(Esm, 5f, false, perk));

    [Theory]
    [InlineData(1.25f, 0.5f)]
    [InlineData(3f, 0.8f)]
    public void The_sell_cap_applies_after_the_perk(float perk, float expected) =>
        Near(expected, BarterFormula.Multiplier(Esm, 5f, true, perk));

    [Fact]
    public void The_pricing_function_carries_each_side_s_perk_modifier()
    {
        var source = new Source();
        source.Player.Add(new HeldPerk(Haggle, 1));
        Add(source, Haggle, Row(BarterPerks.ModBuyPrices, 0, 0.8f), Row(BarterPerks.ModSellPrices, 0, 1.25f));

        var prices = BarterPricing.For(Esm, 5f, source);

        Near(2f, (float)prices(BarterSide.Vendor));
        Near(0.5f, (float)prices(BarterSide.Player));
        Assert.Equal(1.0, BarterPricing.For(Esm, null, source)(BarterSide.Vendor));
    }
}

public class VendorBarterTests
{
    const string Caps = "00000f:fo4.esm";
    const string Gun = "000100:a.esm";
    const string Tea = "000101:a.esm";
    const string Chest = "000900:a.esm";

    sealed class Actors : IActorRecords
    {
        public ActorSetup? Read(string refKey, string baseKey) => refKey == "bad" ? null : new ActorSetup("Vic", true, [new("ignored:a.esm", 9)]);
    }

    sealed class Chests : IContainerRecords
    {
        public int Reads { get; private set; }

        public ContainerSetup? Read(string refKey, string baseKey)
        {
            Reads++;
            return refKey == Chest ? new ContainerSetup("Chest", false, false, [new(Gun, 2), new(Caps, 100)]) : null;
        }
    }

    sealed class Items : IItemRecords
    {
        public ItemRecord? Find(string id) => id switch
        {
            Gun => new ItemRecord(id, "WEAP", "Gun", 30, 1),
            Tea => new ItemRecord(id, "ALCH", "Tea", 5, 0.1),
            _ => null,
        };
    }

    static ActorInventory Open(Chests chests, ContainerLedger ledger, PlayerItems player, string npc = "npc1", string chest = Chest)
    {
        var inventory = ActorInventory.OpenVendor(npc, "base", new VendorStock(chest, "chestbase", new Actors(), chests), ledger, new TradeParty(player, Caps, BarterPricing.Factor), out var refusal);
        Assert.Equal(string.Empty, refusal);
        return inventory!;
    }

    static PlayerItems Player(params InventoryStack[] stacks)
    {
        var player = new PlayerItems();
        player.Replace(stacks);
        return player;
    }

    [Fact]
    public void StockAndCapsComeFromTheChestNotTheActor()
    {
        var ledger = new ContainerLedger();
        var inventory = Open(new Chests(), ledger, Player());

        Assert.Equal("Vic", inventory.VendorName);
        Assert.Equal(new[] { new InventoryStack(Gun, 2) }, ((IBarterLedger)inventory).VendorStacks);
        Assert.Equal(100, inventory.VendorCaps);
        Assert.Equal(new[] { Chest }, ledger.References);
    }

    [Fact]
    public void PricesAreValueOneToOneBothWays()
    {
        var inventory = Open(new Chests(), new ContainerLedger(), Player());
        var rules = new RecordBarterRules(inventory, new Items());

        Assert.Equal(30, rules.UnitPrice(BarterSide.Vendor, Gun));
        Assert.Equal(5, rules.UnitPrice(BarterSide.Player, Tea));
    }

    [Fact]
    public void BuyAndSellMoveItemsAndCapsAndSurviveSaveRoundTrip()
    {
        var chests = new Chests();
        var ledger = new ContainerLedger();
        var player = Player(new InventoryStack(Caps, 80), new InventoryStack(Tea, 4));
        var rules = new RecordBarterRules(Open(chests, ledger, player), new Items());

        var result = rules.Commit([new(BarterSide.Vendor, Gun, 2), new(BarterSide.Player, Tea, 4)]);

        Assert.True(result.Ok);
        Assert.Equal(2, player.CountOf(Gun));
        Assert.Equal(0, player.CountOf(Tea));
        Assert.Equal(40, player.CountOf(Caps));
        Assert.Equal(140, ledger.Find(Chest)!.CountOf(Caps));

        var sections = ContainerStateSave.Sections(ledger, player);
        var restoredLedger = new ContainerLedger();
        var restoredPlayer = new PlayerItems();
        ContainerStateSave.Apply(sections, restoredLedger, restoredPlayer);
        var reopened = Open(chests, restoredLedger, restoredPlayer);

        Assert.Equal(1, chests.Reads);
        Assert.Equal(140, reopened.VendorCaps);
        Assert.Equal(new[] { new InventoryStack(Tea, 4) }, ((IBarterLedger)reopened).VendorStacks);
        Assert.Equal(40, reopened.PlayerCaps);
    }

    [Fact]
    public void RefusesWhenPlayerLacksCapsOrVendorIsShort()
    {
        var ledger = new ContainerLedger();
        var player = Player(new InventoryStack(Caps, 10), new InventoryStack(Tea, 100));
        var rules = new RecordBarterRules(Open(new Chests(), ledger, player), new Items());

        Assert.False(rules.Commit([new(BarterSide.Vendor, Gun, 1)]).Ok);
        Assert.True(rules.Commit([new(BarterSide.Player, Tea, 100)]).Ok);
        Assert.Equal(0, ledger.Find(Chest)!.CountOf(Caps));
        Assert.Equal(110, player.CountOf(Caps));
        Assert.Equal(0, player.CountOf(Tea));
    }

    [Fact]
    public void TwoVendorsSharingAChestShareOneStock()
    {
        var chests = new Chests();
        var ledger = new ContainerLedger();
        var player = Player(new InventoryStack(Caps, 100));
        Assert.True(new RecordBarterRules(Open(chests, ledger, player, "npcA"), new Items()).Commit([new(BarterSide.Vendor, Gun, 2)]).Ok);

        var other = Open(chests, ledger, player, "npcB");

        Assert.Empty(((IBarterLedger)other).VendorStacks);
        Assert.Equal(1, chests.Reads);
    }

    [Fact]
    public void MissingChestOrActorRefusesWithoutFreezing()
    {
        var ledger = new ContainerLedger();
        var chestless = ActorInventory.OpenVendor("npc1", "b", new VendorStock("nochest", "cb", new Actors(), new Chests()), ledger, new TradeParty(Player(), Caps, BarterPricing.Factor), out var r1);
        var actorless = ActorInventory.OpenVendor("bad", "b", new VendorStock(Chest, "cb", new Actors(), new Chests()), ledger, new TradeParty(Player(), Caps, BarterPricing.Factor), out var r2);

        Assert.Null(chestless);
        Assert.Null(actorless);
        Assert.Equal(ActorInventory.NoStockText, r1);
        Assert.Equal(ActorInventory.MissingText, r2);
        Assert.Empty(ledger.References);
    }
}

public class VendorLookupEvidenceTests
{
    [Fact]
    public void CapsItemIsCaps001InFallout4Esm()
    {
        Assert.Equal("00000F:Fallout4.esm", BarterPricing.CapsItemId);
    }

    [Fact]
    public void VendorKeywordsResolveByEditorId()
    {
        var reader = new FakeRecordReader();
        reader.Add("000101:Mod.esm", "KYWD", "VendorContainerKeyword01");
        reader.Add("000102:Mod.esm", "KYWD", "VendorContainerKeyword02");
        reader.Add("000103:Mod.esm", "KYWD", "VendorContainerKeyword03");
        reader.Add("000104:Mod.esm", "KYWD", "VendorContainerKeyword04");
        reader.Add("000105:Mod.esm", "KYWD", "VendorContainerKeyword05");
        reader.Add("000106:Mod.esm", "KYWD", "VendorContainerKeyword06");
        var keywords = RadicleVendorLookup.ResolveKeywords(reader);
        Assert.Equal(6, keywords.Count);
        Assert.Contains("000101:Mod.esm", keywords);
        Assert.Contains("000106:Mod.esm", keywords);
        Assert.DoesNotContain("000001:Fallout4.esm", keywords);
        Assert.DoesNotContain("00000F:Fallout4.esm", keywords);
    }

    [Fact]
    public void VendorKeywordsFailClosedWhenRecordsAreAbsent()
    {
        Assert.Empty(RadicleVendorLookup.ResolveKeywords(new FakeRecordReader()));
        Assert.Empty(new RadicleVendorLookup(new FakeRecordReader()).VendorKeywords);
        var incomplete = new FakeRecordReader();
        incomplete.Add("000101:Mod.esm", "KYWD", "VendorContainerKeyword01");
        Assert.Empty(RadicleVendorLookup.ResolveKeywords(incomplete));
    }

    [Fact]
    public void AKeywordLinkedChestResolvesThroughVendorChests()
    {
        var reader = new FakeRecordReader();
        reader.Add("000101:Mod.esm", "KYWD", "VendorContainerKeyword01");
        reader.Add("000102:Mod.esm", "KYWD", "VendorContainerKeyword02");
        reader.Add("000103:Mod.esm", "KYWD", "VendorContainerKeyword03");
        reader.Add("000104:Mod.esm", "KYWD", "VendorContainerKeyword04");
        reader.Add("000105:Mod.esm", "KYWD", "VendorContainerKeyword05");
        reader.Add("000106:Mod.esm", "KYWD", "VendorContainerKeyword06");
        var chests = new VendorChests(new Linked(new RadicleVendorLookup(reader), ("000101:Mod.esm", "ABCDEF:Fallout4.esm"), ("000001:Fallout4.esm", "000002:Fallout4.esm")));

        Assert.Equal("ABCDEF:Fallout4.esm", chests.ChestKey("npc", "base"));
    }

    sealed class Linked : IVendorRecords
    {
        private readonly IVendorRecords _inner;
        private readonly (string, string)[] _links;

        public Linked(IVendorRecords inner, params (string, string)[] links)
        {
            _inner = inner;
            _links = links;
        }

        public IReadOnlySet<string> VendorKeywords => _inner.VendorKeywords;

        public IEnumerable<(string Keyword, string Reference)> LinkedRefs(string npcRefKey) => _links;

        public IEnumerable<string?> FactionChests(string npcBaseKey) => [];
    }

    [Fact]
    public void Caps_item_resolves_by_editor_id_and_falls_back_to_the_fixed_id()
    {
        Assert.Equal("00abcd:mod.esm", BarterPricing.ResolveCapsItemId((id, sig) => id == "Caps001" && sig == "MISC" ? "00abcd:mod.esm" : null));
        Assert.Equal(BarterPricing.CapsItemId, BarterPricing.ResolveCapsItemId((_, _) => null));
        Assert.Equal(BarterPricing.CapsItemId, BarterPricing.ResolveCapsItemId((_, _) => ""));
    }
}

public class VendorChestsTests
{
    private sealed class Fake(params (string, string)[] linked) : IVendorRecords
    {
        public IReadOnlySet<string> VendorKeywords { get; } = new HashSet<string> { "kw01", "kw05" };
        public string?[] Factions { get; init; } = [];
        public IEnumerable<(string Keyword, string Reference)> LinkedRefs(string npcRefKey) => linked;
        public IEnumerable<string?> FactionChests(string npcBaseKey) => Factions;
    }

    [Fact]
    public void Keyword_linked_chests_come_first_in_link_order_then_faction_chests()
    {
        var chests = new VendorChests(new Fake(("kw05", "chestB"), ("other", "door"), ("kw01", "chestA")) { Factions = ["fac"] });
        Assert.Equal(["chestB", "chestA", "fac"], chests.Resolve("r", "b"));
        Assert.Equal("chestB", chests.ChestKey("r", "b"));
    }

    [Fact]
    public void The_first_chest_is_the_keyword_one_even_when_a_faction_also_names_a_chest()
    {
        var chests = new VendorChests(new Fake(("kw01", "chestA")) { Factions = ["fac"] });
        Assert.Equal("chestA", chests.ChestKey("r", "b"));
    }

    [Fact]
    public void The_faction_chest_is_used_when_no_keyword_link_names_one()
    {
        var chests = new VendorChests(new Fake(("other", "door")) { Factions = [null, "facA", "facB"] });
        Assert.Equal("facA", chests.ChestKey("r", "b"));
        Assert.Equal(["facA", "facB"], chests.Resolve("r", "b"));
    }

    [Fact]
    public void No_keyword_link_and_no_faction_chest_gives_no_chest()
    {
        var chests = new VendorChests(new Fake { Factions = [null, ""] });
        Assert.Null(chests.ChestKey("r", "b"));
    }

    [Fact]
    public void Duplicates_and_empty_references_are_dropped()
    {
        var chests = new VendorChests(new Fake(("kw01", "chestA")) { Factions = [null, "", "chestA", "chestC"] });
        Assert.Equal(["chestA", "chestC"], chests.Resolve("r", "b"));
    }

    [Fact]
    public void Non_vendor_keywords_alone_give_no_chest()
    {
        var chests = new VendorChests(new Fake(("other", "x")));
        Assert.Empty(chests.Resolve("r", "b"));
        Assert.Null(chests.ChestKey("r", "b"));
    }
}

public class CrimeLedgerTests
{
    const string Settlers = "000044:Fallout4.esm";
    const string Gunners = "000055:Fallout4.esm";
    const string Npc = "000999:Fallout4.esm";
    const string Gun = "000100:a.esm";
    const string Ref = "000ABC:Fallout4.esm";

    static StubCrimeFacts Facts(IEnumerable<string> factions, int value = 10, double? multiplier = 1, int? pickpocketGold = null, bool ignoresPickpocket = false) =>
        new(factions, value, multiplier, pickpocketGold, ignoresPickpocket);

    static CrimeLedger Ledger(ICrimeFacts? facts = null) => new() { Facts = facts ?? Facts([Settlers]), Formula = CrimeLedger.BountyFor };

    [Fact]
    public void A_witnessed_pickpocket_adds_the_victim_faction_amount_once_and_not_per_item()
    {
        var ledger = Ledger(Facts([Settlers], pickpocketGold: 25));

        ledger.Report(CrimeKind.Pickpocket, Settlers, Gun, 2, Ref, witnessed: true);

        Assert.Equal(25, ledger.Bounty(Settlers));
    }

    [Fact]
    public void A_zero_faction_pickpocket_amount_adds_no_bounty_and_the_event_is_kept()
    {
        var ledger = Ledger(Facts([Settlers], pickpocketGold: 0));

        ledger.Report(CrimeKind.Pickpocket, Settlers, Gun, 2, Ref, witnessed: true);

        Assert.Equal(0, ledger.Bounty(Settlers));
        Assert.Equal(CrimeKind.Pickpocket, ledger.Events[0].Kind);
    }

    [Fact]
    public void A_faction_that_ignores_pickpocket_adds_no_bounty_but_still_logs_and_tallies_the_event()
    {
        var ledger = Ledger(Facts([Settlers], pickpocketGold: 25, ignoresPickpocket: true));

        ledger.Report(CrimeKind.Pickpocket, Settlers, Gun, 2, Ref, witnessed: true);

        Assert.Equal(0, ledger.Bounty(Settlers));
        Assert.Equal(CrimeKind.Pickpocket, ledger.Events[0].Kind);
        Assert.Equal(20, ledger.StolenValue(Settlers, witnessed: true));
    }

    [Fact]
    public void A_witnessed_theft_from_a_faction_adds_value_times_count_times_the_setting_as_bounty()
    {
        var ledger = Ledger(Facts([Settlers], value: 50, multiplier: 0.5));

        var crime = ledger.Report(CrimeKind.Theft, Settlers, Gun, 2, Ref, witnessed: true);

        Assert.Equal(new CrimeEvent(CrimeKind.Theft, Settlers, Settlers, Gun, 2, 100, true, Ref), crime);
        Assert.Equal(50, ledger.Bounty(Settlers));
        Assert.Equal(100, ledger.StolenValue(Settlers, witnessed: true));
        Assert.Equal(0, ledger.StolenValue(Settlers, witnessed: false));
    }

    [Fact]
    public void An_unwitnessed_theft_is_tallied_but_adds_no_bounty()
    {
        var ledger = Ledger(Facts([Settlers], value: 50, multiplier: 1));

        ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: false);

        Assert.Equal(0, ledger.Bounty(Settlers));
        Assert.Equal(50, ledger.StolenValue(Settlers, witnessed: false));
    }

    [Fact]
    public void An_absent_steal_setting_adds_no_bounty_and_invents_no_default()
    {
        var ledger = Ledger(Facts([Settlers], value: 50, multiplier: null));

        ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: true);

        Assert.Equal(0, ledger.Bounty(Settlers));
        Assert.Equal(50, ledger.StolenValue(Settlers, witnessed: true));
    }

    [Fact]
    public void A_trespass_with_no_flat_amount_is_recorded_but_adds_no_bounty_row_or_stolen_value()
    {
        var ledger = Ledger(Facts([Settlers], value: 50, multiplier: 1));

        ledger.Report(CrimeKind.Trespass, Settlers, Gun, 1, Ref, witnessed: true);

        Assert.Equal(0, ledger.Bounty(Settlers));
        Assert.Single(ledger.Events);
        Assert.Empty(ledger.Factions);
        Assert.Equal(0, ledger.StolenValue(Settlers, witnessed: true));
    }

    [Fact]
    public void A_theft_from_an_owner_that_is_no_faction_is_kept_as_an_event_only()
    {
        var ledger = Ledger();

        var crime = ledger.Report(CrimeKind.Theft, Npc, Gun, 1, Ref, witnessed: true);

        Assert.Null(crime.Faction);
        Assert.Single(ledger.Events);
        Assert.Empty(ledger.Factions);
        Assert.Equal(0, ledger.Bounty(Npc));
    }

    [Fact]
    public void A_report_with_no_facts_or_throwing_facts_is_still_recorded_with_value_zero()
    {
        foreach (var facts in new ICrimeFacts?[] { null, new StubCrimeFacts([], throwAll: true) })
        {
            var ledger = new CrimeLedger { Facts = facts };

            var crime = ledger.Report(CrimeKind.Theft, Settlers, Gun, 3, Ref, witnessed: true);

            Assert.Equal(new CrimeEvent(CrimeKind.Theft, Settlers, null, Gun, 3, 0, true, Ref), crime);
            Assert.Single(ledger.Events);
        }
    }

    [Fact]
    public void A_count_below_one_is_taken_as_one_and_a_huge_value_saturates()
    {
        var ledger = Ledger(Facts([Settlers], value: int.MaxValue, multiplier: 1));

        var crime = ledger.Report(CrimeKind.Theft, Settlers, Gun, 0, Ref, witnessed: true);
        ledger.Report(CrimeKind.Theft, Settlers, Gun, 5, Ref, witnessed: true);

        Assert.Equal(1, crime.Count);
        Assert.Equal(int.MaxValue, ledger.Bounty(Settlers));
        Assert.Equal(int.MaxValue, ledger.StolenValue(Settlers, witnessed: true));
    }

    [Theory]
    [InlineData(5, 0.5, 2)]
    [InlineData(4, 0.5, 2)]
    [InlineData(100, 1.0, 100)]
    [InlineData(1, 0.5, 1)]
    [InlineData(0, 1.0, 1)]
    [InlineData(100, 0.0, 0)]
    [InlineData(100, -1.0, 0)]
    [InlineData(100, double.NaN, 0)]
    [InlineData(100, double.PositiveInfinity, 0)]
    public void Bounty_truncates_with_a_floor_of_one_and_ignores_a_setting_that_cannot_apply(int value, double multiplier, int expected)
    {
        Assert.Equal(expected, CrimeLedger.BountyFor(value, multiplier));
    }

    [Fact]
    public void Bounty_is_zero_with_no_setting()
    {
        Assert.Equal(0, CrimeLedger.BountyFor(100, null));
    }

    [Fact]
    public void Only_the_newest_events_are_kept_past_the_cap_while_tallies_keep_counting()
    {
        var ledger = Ledger(Facts([Settlers], value: 1, multiplier: 1));

        for (var i = 0; i < CrimeLedger.MaxEvents + 10; i++)
            ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, "r" + i, witnessed: true);

        Assert.Equal(CrimeLedger.MaxEvents, ledger.Events.Count);
        Assert.Equal("r10", ledger.Events[0].Ref);
        Assert.Equal(CrimeLedger.MaxEvents + 10, ledger.Bounty(Settlers));
    }

    [Fact]
    public void An_empty_ledger_writes_no_section_and_clear_empties_it()
    {
        var ledger = Ledger();
        Assert.Empty(ledger.Sections());

        ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: true);
        Assert.False(ledger.IsEmpty);
        ledger.Clear();

        Assert.True(ledger.IsEmpty);
    }

    [Fact]
    public void The_ledger_round_trips_through_its_section()
    {
        var saved = Ledger(Facts([Settlers, Gunners], value: 20, multiplier: 0.5));
        saved.Report(CrimeKind.Theft, Settlers, Gun, 2, Ref, witnessed: true);
        saved.Report(CrimeKind.Theft, Gunners, Gun, 1, "r2", witnessed: false);
        saved.Report(CrimeKind.Pickpocket, Npc, Gun, 1, Npc, witnessed: true);

        var loaded = new CrimeLedger();
        loaded.Apply(saved.Sections());

        Assert.Equal(saved.Events, loaded.Events);
        Assert.Equal(saved.Factions.OrderBy(pair => pair.Key), loaded.Factions.OrderBy(pair => pair.Key));
        Assert.Equal(20, loaded.Bounty(Settlers));
        Assert.Equal(20, loaded.StolenValue(Gunners, witnessed: false));
    }

    [Fact]
    public void Legacy_bounty_loads_as_nonviolent_and_new_buckets_round_trip()
    {
        var ledger = new CrimeLedger();
        var old = "{\"version\":1,\"events\":[],\"factions\":[{\"faction\":\"f\",\"bounty\":37,\"witnessed\":4,\"unwitnessed\":2}]}";
        ledger.Apply(new Dictionary<string, byte[]> { [CrimeLedger.SectionName] = Encoding.UTF8.GetBytes(old) });
        Assert.Equal(37, ledger.CrimeGold("f", false));
        Assert.Equal(0, ledger.CrimeGold("f", true));
        Assert.True(ledger.ModifyCrimeGold("f", 12, true));
        Assert.True(ledger.ModifyCrimeGold("f", -7, false));
        var loaded = new CrimeLedger();
        loaded.Apply(ledger.Sections());
        Assert.Equal(30, loaded.CrimeGold("f", false));
        Assert.Equal(12, loaded.CrimeGold("f", true));
        Assert.Equal(42, loaded.Bounty("f"));
    }

    [Fact]
    public void Applying_a_save_without_the_section_clears_the_ledger()
    {
        var ledger = Ledger();
        ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: true);

        ledger.Apply(new Dictionary<string, byte[]>());

        Assert.True(ledger.IsEmpty);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"version\":2,\"events\":[],\"factions\":[]}")]
    [InlineData("{\"version\":1,\"factions\":[]}")]
    [InlineData("{\"version\":1,\"events\":[]}")]
    [InlineData("{\"version\":1,\"events\":[{\"kind\":\"Arson\",\"owner\":\"a\",\"item\":\"b\",\"count\":1,\"value\":1,\"witnessed\":true}],\"factions\":[]}")]
    [InlineData("{\"version\":1,\"events\":[{\"kind\":\"Theft\",\"owner\":\"a\",\"item\":\"b\",\"count\":0,\"value\":1,\"witnessed\":true}],\"factions\":[]}")]
    [InlineData("{\"version\":1,\"events\":[],\"factions\":[{\"faction\":\"f\",\"bounty\":-1,\"witnessed\":0,\"unwitnessed\":0}]}")]
    public void A_malformed_or_unknown_version_section_throws_and_keeps_the_current_ledger(string json)
    {
        var ledger = Ledger();
        ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: true);

        Assert.Throws<FormatException>(() =>
            ledger.Apply(new Dictionary<string, byte[]> { [CrimeLedger.SectionName] = Encoding.UTF8.GetBytes(json) }));

        Assert.Single(ledger.Events);
    }

    static ActivationTarget Loose(string? owner, bool noCrime = false, int rank = 0, int count = 3) =>
        new(Ref, Gun, "Weapon", new HashSet<string>(), count, owner, noCrime, rank);

    [Fact]
    public void Taking_an_owned_item_the_player_may_not_have_records_an_unwitnessed_theft()
    {
        var ledger = Ledger(Facts([Settlers], value: 7, multiplier: 1));
        var pickup = new ItemPickup(new PlayerItems(), _ => false, _ => { }, crimes: ledger);

        pickup.ActivateTarget(Loose(Settlers));

        var crime = Assert.Single(ledger.Events);
        Assert.Equal(new CrimeEvent(CrimeKind.Theft, Settlers, Settlers, Gun, 3, 21, false, Ref), crime);
        Assert.Equal(0, ledger.Bounty(Settlers));
    }

    [Fact]
    public void Taking_an_unowned_allowed_or_no_crime_item_records_nothing()
    {
        var ledger = Ledger();
        var items = new PlayerItems();

        new ItemPickup(items, _ => false, _ => { }, crimes: ledger).ActivateTarget(Loose(null));
        new ItemPickup(items, _ => true, _ => { }, crimes: ledger).ActivateTarget(Loose(Settlers));
        new ItemPickup(items, _ => false, _ => { }, crimes: ledger).ActivateTarget(Loose(Settlers, noCrime: true));

        Assert.True(ledger.IsEmpty);
    }

    [Fact]
    public void A_pickup_without_a_ledger_still_works()
    {
        var items = new PlayerItems();

        var result = new ItemPickup(items, _ => false, _ => { }).ActivateTarget(Loose(Settlers));

        Assert.Equal(ActivationStatus.Handled, result.Status);
        Assert.Equal(3, items.CountOf(Gun));
    }

    [Fact]
    public void A_runtime_joined_faction_turns_the_same_pickup_from_theft_into_a_plain_take()
    {
        var factions = new PlayerFactions();
        var ledger = Ledger();
        var pickup = new ItemPickup(new PlayerItems(), target => factions.Rank(target.Owner!, null) >= target.OwnerRank, _ => { }, crimes: ledger);

        pickup.ActivateTarget(Loose(Settlers, rank: 1));
        Assert.Single(ledger.Events);

        factions.SetRank(Settlers, 1);
        pickup.ActivateTarget(Loose(Settlers, rank: 1));
        Assert.Single(ledger.Events);

        factions.Leave(Settlers);
        pickup.ActivateTarget(Loose(Settlers, rank: 1));
        Assert.Equal(2, ledger.Events.Count);
    }

    static PlacedContainerInventory Open(string? owner, bool owned, PlayerItems? player, CrimeLedger? crimes) =>
        PlacedContainerInventory.Open(Ref, "000123:Fallout4.esm",
            new StubContainerRecords((_, _) => new("Footlocker", owned, false, new[] { new InventoryStack(Gun, 4) }, owner)),
            new ContainerLedger(), player ?? new PlayerItems(), out _, crimes: crimes)!;

    [Fact]
    public void Taking_from_a_stolen_container_records_the_count_but_putting_back_does_not()
    {
        var ledger = Ledger(Facts([Settlers], value: 5, multiplier: 1));
        var player = new PlayerItems();
        var container = Open(Settlers, owned: true, player, ledger);

        Assert.Equal(TransferStatus.Done, container.Transfer(ContainerSide.Container, Gun, 3).Status);
        var crime = Assert.Single(ledger.Events);
        Assert.Equal(3, crime.Count);
        Assert.Equal(15, crime.Value);
        Assert.False(crime.Witnessed);

        Assert.Equal(TransferStatus.Done, container.Transfer(ContainerSide.Player, Gun, 1).Status);
        Assert.Single(ledger.Events);
    }

    [Fact]
    public void A_refused_transfer_an_unowned_container_and_a_container_with_no_owner_record_nothing()
    {
        var ledger = Ledger();

        Assert.Equal(TransferStatus.Refused, Open(Settlers, true, null, ledger).Transfer(ContainerSide.Container, Gun, 99).Status);
        Open(Settlers, owned: false, null, ledger).Transfer(ContainerSide.Container, Gun, 1);
        Open(null, owned: true, null, ledger).Transfer(ContainerSide.Container, Gun, 1);

        Assert.True(ledger.IsEmpty);
    }

    [Fact]
    public void A_caught_pickpocket_records_a_witnessed_theft_and_a_clean_one_records_nothing()
    {
        var target = new PickpocketTarget(0, 0, true, false, false, false, false);
        ActorInventory Pick(CrimeLedger ledger, int roll)
        {
            var context = new PickpocketContext(new PickpocketSettings(), 5, 5, new StubItemRecords(id => new(id, "MISC", "Item " + id, 10, 1)), target, true, () => roll, Crimes: ledger);
            return ActorInventory.OpenPickpocket("npc1", "base", new StubActorRecords((_, _) => new("Vic", false, [new(Gun, 3)], true)), new ContainerLedger(), new TradeParty(new PlayerItems(), "00000f:fo4.esm", _ => 1), context, out _)!;
        }

        var caughtLedger = Ledger();
        Assert.Equal(TransferStatus.Caught, Pick(caughtLedger, 99).Transfer(ContainerSide.Container, Gun, 2).Status);
        var crime = Assert.Single(caughtLedger.Events);
        Assert.Equal(CrimeKind.Pickpocket, crime.Kind);
        Assert.True(crime.Witnessed);
        Assert.Equal(2, crime.Count);
        Assert.Null(crime.Faction);

        var cleanLedger = Ledger();
        Assert.Equal(TransferStatus.Done, Pick(cleanLedger, 0).Transfer(ContainerSide.Container, Gun, 1).Status);
        Assert.True(cleanLedger.IsEmpty);
    }

    static UiDataSources Sources(float? steal)
    {
        var reader = new FakeRecordReader();
        reader.Add(Settlers, "FACT", "Settlers");
        reader.Add(Npc, "NPC_", "Vic");
        reader.Add(Gun, "WEAP", "Pipe").Scalars["WEAP\\Value"] = "50";
        if (steal is { } value)
            reader.Add("000010:a.esm", "GMST", "fCrimeGoldSteal").Scalars[PickpocketSettings.FloatPath] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new UiDataSources(reader);
    }

    [Fact]
    public void Record_facts_read_the_faction_item_value_and_steal_setting_from_the_records()
    {
        var facts = new RecordCrimeFacts(() => Sources(0.5f));

        Assert.Equal(Settlers, facts.FactionOf(Settlers));
        Assert.Null(facts.FactionOf(Npc));
        Assert.Equal(50, facts.ValueOf(Gun));
        Assert.Equal(0.5, facts.StealMultiplier);
    }

    [Fact]
    public void Record_facts_without_the_setting_or_the_sources_answer_unknown_and_never_throw()
    {
        var noSetting = new RecordCrimeFacts(() => Sources(null));
        Assert.Null(noSetting.StealMultiplier);

        foreach (var facts in new[] { new RecordCrimeFacts(() => null), new RecordCrimeFacts(() => throw new InvalidOperationException()) })
        {
            Assert.Null(facts.FactionOf(Settlers));
            Assert.Equal(0, facts.ValueOf(Gun));
            Assert.Null(facts.StealMultiplier);
        }
    }
}

public class CrimeFlatAmountTests
{
    const string Settlers = "000044:Fallout4.esm";
    const string Guards = "000066:Fallout4.esm";
    const string Bed = "000300:a.esm";
    const string BedRef = "000301:a.esm";
    const string Actor = "000F10:a.esm";

    static readonly CrimeSettings Amounts = new(Attack: 7, Murder: 9, Pickpocket: 3, Trespass: 5, StealHorse: 11, MinValue: 13, Escape: 15);

    static StubCrimeFacts Facts(CrimeSettings? settings, bool throwSettings = false) => new([Settlers], value: 50, settings: settings, throwSettings: throwSettings);

    static WitnessCandidate Seeing() => new("npc", true, false, 5, 20, true, Guards);

    static CrimeLedger Ledger(CrimeSettings? settings, IWitnessSource? source = null) =>
        new() { Facts = Facts(settings), Witnesses = source, Formula = CrimeLedger.BountyFor };

    [Fact]
    public void Each_kind_takes_its_own_flat_amount_and_a_theft_takes_none()
    {
        Assert.Equal(3, CrimeLedger.FlatAmount(CrimeKind.Pickpocket, Amounts));
        Assert.Equal(5, CrimeLedger.FlatAmount(CrimeKind.Trespass, Amounts));
        Assert.Equal(7, CrimeLedger.FlatAmount(CrimeKind.Attack, Amounts));
        Assert.Equal(9, CrimeLedger.FlatAmount(CrimeKind.Murder, Amounts));
        Assert.Null(CrimeLedger.FlatAmount(CrimeKind.Theft, Amounts));
        Assert.Null(CrimeLedger.FlatAmount(CrimeKind.Trespass, null));
    }

    [Fact]
    public void A_pickpocket_takes_the_victim_faction_amount_when_it_is_not_zero_and_the_setting_otherwise()
    {
        Assert.Equal(25, CrimeLedger.FlatAmount(CrimeKind.Pickpocket, Amounts, 25));
        Assert.Equal(3, CrimeLedger.FlatAmount(CrimeKind.Pickpocket, Amounts, 0));
        Assert.Equal(3, CrimeLedger.FlatAmount(CrimeKind.Pickpocket, Amounts, null));
        Assert.Equal(7, CrimeLedger.FlatAmount(CrimeKind.Attack, Amounts, 25));
        Assert.Null(CrimeLedger.FlatAmount(CrimeKind.Pickpocket, null, 0));
    }

    [Fact]
    public void A_witnessed_pickpocket_adds_the_flat_amount_and_still_tallies_the_stolen_value()
    {
        var ledger = Ledger(Amounts);

        ledger.Report(CrimeKind.Pickpocket, Settlers, "000100:a.esm", 2, Actor, witnessed: true);

        Assert.Equal(3, ledger.Bounty(Settlers));
        Assert.Equal(100, ledger.StolenValue(Settlers, witnessed: true));
    }

    [Fact]
    public void A_witnessed_trespass_adds_the_flat_amount_without_any_stolen_value()
    {
        var ledger = Ledger(Amounts, new StubWitnessSource(Seeing()));

        var crime = ledger.Report(CrimeKind.Trespass, Settlers, Bed, 1, BedRef, witnessed: false);

        Assert.True(crime.Witnessed);
        Assert.Equal(5, ledger.Bounty(Settlers));
        Assert.Equal(0, ledger.StolenValue(Settlers, witnessed: true));
        Assert.Equal(0, ledger.StolenValue(Settlers, witnessed: false));
    }

    [Fact]
    public void An_unwitnessed_trespass_adds_no_bounty_and_no_row()
    {
        var ledger = Ledger(Amounts, new StubWitnessSource());

        var crime = ledger.Report(CrimeKind.Trespass, Settlers, Bed, 1, BedRef, witnessed: false);

        Assert.False(crime.Witnessed);
        Assert.Equal(0, ledger.Bounty(Settlers));
        Assert.Empty(ledger.Factions);
        Assert.Single(ledger.Events);
    }

    [Fact]
    public void A_witness_that_ignores_stealing_still_sees_a_trespass_but_not_a_theft()
    {
        var ledger = new CrimeLedger { Facts = new StubCrimeFacts([Settlers], value: 50, settings: Amounts, ignoresStealing: Guards), Witnesses = new StubWitnessSource(Seeing()), Formula = CrimeLedger.BountyFor };

        Assert.True(ledger.Report(CrimeKind.Trespass, Settlers, Bed, 1, BedRef, witnessed: false).Witnessed);
        Assert.False(ledger.Report(CrimeKind.Theft, Settlers, Bed, 1, BedRef, witnessed: false).Witnessed);
    }

    [Fact]
    public void A_merged_attack_still_reports_the_bounty_it_added()
    {
        var ledger = Ledger(Amounts);
        var reported = new List<(bool Recorded, int Bounty)>();
        ledger.Reported += (_, recorded, bounty) => reported.Add((recorded, bounty));

        ledger.Report(CrimeKind.Attack, Settlers, Actor, 1, Actor, witnessed: true);
        ledger.Report(CrimeKind.Attack, Settlers, Actor, 1, Actor, witnessed: true);

        Assert.Equal(new[] { (true, 7), (false, 7) }, reported);
    }

    [Fact]
    public void A_witnessed_attack_and_murder_add_their_flat_amounts_to_the_faction_row()
    {
        var ledger = Ledger(Amounts);

        ledger.Report(CrimeKind.Attack, Settlers, Actor, 1, Actor, witnessed: true);
        ledger.Report(CrimeKind.Murder, Settlers, Actor, 1, Actor, witnessed: true);

        Assert.Equal(16, ledger.Bounty(Settlers));
        Assert.Equal(0, ledger.StolenValue(Settlers, witnessed: true));
    }

    [Fact]
    public void A_missing_negative_or_unreadable_setting_adds_nothing_and_the_event_is_still_kept()
    {
        foreach (var ledger in new[]
                 {
                     Ledger(null), Ledger(new CrimeSettings(null, null, null, null, null, null, null)),
                     Ledger(new CrimeSettings(-4, -4, -4, -4, null, null, null)), new CrimeLedger { Facts = Facts(null, throwSettings: true) },
                 })
        {
            ledger.Report(CrimeKind.Attack, Settlers, Actor, 1, Actor, witnessed: true);
            ledger.Report(CrimeKind.Murder, Settlers, Actor, 1, Actor, witnessed: true);

            Assert.Equal(0, ledger.Bounty(Settlers));
            Assert.Empty(ledger.Factions);
            Assert.Equal(2, ledger.Events.Count);
        }
    }

    [Fact]
    public void A_flat_amount_for_an_owner_with_no_faction_is_not_tallied()
    {
        var ledger = Ledger(Amounts);

        ledger.Report(CrimeKind.Attack, Actor, Actor, 1, Actor, witnessed: true);

        Assert.Empty(ledger.Factions);
    }

    [Fact]
    public void The_new_kinds_and_a_flat_bounty_survive_the_section()
    {
        var saved = Ledger(Amounts);
        saved.Report(CrimeKind.Murder, Settlers, Actor, 1, Actor, witnessed: true);

        var loaded = new CrimeLedger();
        loaded.Apply(saved.Sections());

        Assert.Equal(saved.Events, loaded.Events);
        Assert.Equal(9, loaded.Bounty(Settlers));
    }

    [Fact]
    public void A_script_crime_faction_is_kept_none_apart_from_absent_and_case_insensitive()
    {
        var overrides = new CrimeFactionOverrides();

        overrides.Set(Actor, Guards);
        overrides.Set("000F11:a.esm", null);

        Assert.True(overrides.TryGet(Actor.ToLowerInvariant(), out var faction));
        Assert.Equal(Guards, faction);
        Assert.True(overrides.TryGet("000F11:a.esm", out var none));
        Assert.Null(none);
        Assert.False(overrides.TryGet("000F12:a.esm", out _));
        Assert.Throws<ArgumentException>(() => overrides.Set(" ", Guards));

        overrides.Set(Actor, null);
        Assert.True(overrides.TryGet(Actor, out var cleared));
        Assert.Null(cleared);
    }

    [Fact]
    public void Script_crime_factions_round_trip_through_the_ledger_section_and_count_as_state()
    {
        var saved = new CrimeLedger();
        Assert.True(saved.IsEmpty);
        saved.CrimeFactions.Set(Actor, Guards);
        saved.CrimeFactions.Set("000F11:a.esm", null);
        Assert.False(saved.IsEmpty);

        var loaded = new CrimeLedger();
        loaded.Apply(saved.Sections());

        Assert.True(loaded.CrimeFactions.TryGet(Actor, out var faction));
        Assert.Equal(Guards, faction);
        Assert.True(loaded.CrimeFactions.TryGet("000F11:a.esm", out var none));
        Assert.Null(none);
        Assert.Empty(loaded.Events);
    }

    [Fact]
    public void A_section_without_overrides_loads_and_clears_the_ones_held()
    {
        var plain = new CrimeLedger { Facts = Facts(Amounts) };
        plain.Report(CrimeKind.Theft, Settlers, "000100:a.esm", 1, BedRef, witnessed: true);
        var ledger = new CrimeLedger();
        ledger.CrimeFactions.Set(Actor, Guards);

        ledger.Apply(plain.Sections());

        Assert.True(ledger.CrimeFactions.IsEmpty);
        Assert.Single(ledger.Events);
    }

    [Fact]
    public void A_malformed_override_row_is_refused_and_leaves_the_ledger_untouched()
    {
        var ledger = new CrimeLedger();
        ledger.CrimeFactions.Set(Actor, Guards);
        var bad = Encoding.UTF8.GetBytes("{\"version\":1,\"events\":[],\"factions\":[],\"crimeFactions\":[{\"faction\":\"000066:Fallout4.esm\"}]}");

        Assert.Throws<FormatException>(() => ledger.Apply(new Dictionary<string, byte[]> { [CrimeLedger.SectionName] = bad }));

        Assert.True(ledger.CrimeFactions.TryGet(Actor, out var faction));
        Assert.Equal(Guards, faction);
    }

    [Fact]
    public void Clear_drops_the_script_crime_factions_too()
    {
        var ledger = new CrimeLedger();
        ledger.CrimeFactions.Set(Actor, Guards);

        ledger.Clear();

        Assert.True(ledger.IsEmpty);
    }

    static ActivationTarget Target(string? owner, bool noCrime = false, string refKey = BedRef, string baseKey = Bed) =>
        new(refKey, baseKey, "Furniture", new HashSet<string> { "furniture" }, 0, owner, noCrime);

    [Fact]
    public void An_owned_bed_the_player_is_not_allowed_is_a_trespass_against_its_owner()
    {
        var ledger = Ledger(Amounts, new StubWitnessSource(Seeing()));

        var crime = TrespassReports.Report(ledger, Target(Settlers), _ => false);

        Assert.NotNull(crime);
        Assert.Equal(CrimeKind.Trespass, crime!.Kind);
        Assert.Equal(Settlers, crime.Owner);
        Assert.Equal(Bed, crime.Item);
        Assert.Equal(BedRef, crime.Ref);
        Assert.True(crime.Witnessed);
        Assert.Equal(5, ledger.Bounty(Settlers));
    }

    [Fact]
    public void An_unowned_no_crime_or_permitted_use_reports_nothing()
    {
        var ledger = Ledger(Amounts, new StubWitnessSource(Seeing()));

        Assert.Null(TrespassReports.Report(ledger, Target(null), _ => false));
        Assert.Null(TrespassReports.Report(ledger, Target(" "), _ => false));
        Assert.Null(TrespassReports.Report(ledger, Target(Settlers, noCrime: true), _ => false));
        Assert.Null(TrespassReports.Report(ledger, Target(Settlers), _ => true));
        Assert.Null(TrespassReports.Report(ledger, Target(Settlers, baseKey: ""), _ => false));
        Assert.Empty(ledger.Events);
    }

    [Fact]
    public void A_witnessed_trespass_on_a_reference_is_not_charged_twice_but_an_unwitnessed_one_does_not_hide_a_later_witness()
    {
        var ledger = Ledger(Amounts, new StubWitnessSource(Seeing()));
        var unseen = Ledger(Amounts, new StubWitnessSource());

        Assert.NotNull(TrespassReports.Report(unseen, Target(Settlers), _ => false));
        unseen.Witnesses = new StubWitnessSource(Seeing());
        Assert.NotNull(TrespassReports.Report(unseen, Target(Settlers), _ => false));
        Assert.Null(TrespassReports.Report(unseen, Target(Settlers), _ => false));
        Assert.Equal(5, unseen.Bounty(Settlers));
        Assert.NotNull(TrespassReports.Report(ledger, Target(Settlers), _ => false));
        Assert.NotNull(TrespassReports.Report(ledger, Target(Settlers, refKey: "000302:a.esm"), _ => false));
        Assert.Equal(10, ledger.Bounty(Settlers));
    }

    [Fact]
    public void Witnessed_trespass_repeat_deduplicates_report_but_still_reports_live_witness_status()
    {
        var ledger = Ledger(Amounts, new StubWitnessSource(Seeing()));

        var first = TrespassReports.Report(ledger, Target(Settlers), _ => false, out var firstWitnessed);
        Assert.NotNull(first);
        Assert.True(firstWitnessed);

        var repeat = TrespassReports.Report(ledger, Target(Settlers), _ => false, out var repeatWitnessed);
        Assert.Null(repeat);
        Assert.True(repeatWitnessed);
        Assert.Equal(5, ledger.Bounty(Settlers));

        var allowed = TrespassReports.Report(ledger, Target(Settlers), _ => true, out var allowedWitnessed);
        Assert.Null(allowed);
        Assert.False(allowedWitnessed);

        ledger.Witnesses = new StubWitnessSource();
        var unseen = TrespassReports.Report(ledger, Target(Settlers), _ => false, out var unseenWitnessed);
        Assert.Null(unseen);
        Assert.False(unseenWitnessed);
    }

    [Fact]
    public void An_unwitnessed_repeat_on_a_reference_is_not_recorded_but_a_later_witnessed_one_is()
    {
        var ledger = Ledger(Amounts, new StubWitnessSource());

        Assert.NotNull(TrespassReports.Report(ledger, Target(Settlers), _ => false));
        Assert.Null(TrespassReports.Report(ledger, Target(Settlers), _ => false));
        Assert.Single(ledger.Events);
        ledger.Witnesses = new StubWitnessSource(Seeing());
        var witnessed = TrespassReports.Report(ledger, Target(Settlers), _ => false);

        Assert.NotNull(witnessed);
        Assert.True(witnessed!.Witnessed);
        Assert.Equal(2, ledger.Events.Count);
        Assert.Equal(5, ledger.Bounty(Settlers));
    }

    [Fact]
    public void A_failing_owner_check_throws_and_records_nothing()
    {
        var ledger = Ledger(Amounts);

        Assert.Throws<InvalidOperationException>(() => TrespassReports.Report(ledger, Target(Settlers), _ => throw new InvalidOperationException()));

        Assert.Empty(ledger.Events);
    }

    [Fact]
    public void The_dispatcher_tells_the_observer_after_a_handler_ran_and_not_for_an_unhandled_target()
    {
        var seen = new List<(string Ref, ActivationStatus Status)>();
        var previous = ActivationDispatcher.Dispatched;
        ActivationDispatcher.Dispatched = (target, result) => { lock (seen) seen.Add((target.RefKey, result.Status)); };
        try
        {
            var dispatcher = new ActivationDispatcher();
            dispatcher.Register(new DelegateActivationHandler(target => target.RefKey == "000A01:a.esm", _ => new ActivationResult(ActivationStatus.Handled)));

            dispatcher.Dispatch(Target(Settlers, refKey: "000A01:a.esm"));
            dispatcher.Dispatch(Target(Settlers, refKey: "000A02:a.esm"));
        }
        finally { ActivationDispatcher.Dispatched = previous; }

        lock (seen)
        {
            Assert.Contains(("000A01:a.esm", ActivationStatus.Handled), seen);
            Assert.DoesNotContain(seen, entry => entry.Ref == "000A02:a.esm");
        }
    }
}

public class WitnessModelTests
{
    const string Settlers = "000044:Fallout4.esm";
    const string Guards = "000066:Fallout4.esm";
    const string Npc = "000999:Fallout4.esm";
    const string Gun = "000100:a.esm";
    const string Ref = "000ABC:Fallout4.esm";

    static WitnessCandidate Seeing() => new("npc", true, false, 5, 20, true, Guards);

    static StubCrimeFacts Facts() => new([Settlers], value: 50);

    [Fact]
    public void A_living_awake_witness_in_range_with_sight_and_a_crime_faction_sees_a_theft()
    {
        Assert.True(WitnessRules.Sees(Seeing(), CrimeKind.Theft));
        Assert.True(WitnessRules.Sees(Seeing() with { Distance = 20 }, CrimeKind.Theft));
    }

    [Fact]
    public void Any_missing_condition_means_no_witness()
    {
        var seeing = Seeing();

        Assert.False(WitnessRules.Sees(seeing with { Alive = false }, CrimeKind.Theft));
        Assert.False(WitnessRules.Sees(seeing with { Asleep = true }, CrimeKind.Theft));
        Assert.False(WitnessRules.Sees(seeing with { LineOfSight = false }, CrimeKind.Theft));
        Assert.False(WitnessRules.Sees(seeing with { Distance = 20.5 }, CrimeKind.Theft));
        Assert.False(WitnessRules.Sees(seeing with { Distance = double.NaN }, CrimeKind.Theft));
        Assert.False(WitnessRules.Sees(seeing with { CrimeFaction = null }, CrimeKind.Theft));
        Assert.False(WitnessRules.Sees(seeing with { CrimeFaction = " " }, CrimeKind.Theft));
    }

    [Fact]
    public void Any_member_faction_that_ignores_stealing_takes_the_witness_out_of_a_theft_only()
    {
        const string Caravan = "000077:Fallout4.esm";
        var ledger = new CrimeLedger
        {
            Facts = new StubCrimeFacts([Settlers], value: 50, ignoresStealing: Caravan),
            Witnesses = new StubWitnessSource(Seeing() with { Factions = [Caravan] }),
        };

        Assert.False(ledger.Seen(CrimeKind.Theft, Settlers));
        Assert.True(ledger.Seen(CrimeKind.Trespass, Settlers));
    }

    [Fact]
    public void A_hidden_sneaking_player_is_not_seen_stealing()
    {
        var unaware = Seeing() with { PlayerUnnoticed = true };

        Assert.False(WitnessRules.Sees(unaware, CrimeKind.Theft));
        Assert.True(WitnessRules.Sees(unaware, CrimeKind.Attack));
    }

    [Fact]
    public void One_witness_among_blind_ones_is_enough_and_nobody_is_not()
    {
        static bool Seen(params WitnessCandidate[] candidates) => new CrimeLedger { Witnesses = new StubWitnessSource(candidates) }.Seen(CrimeKind.Theft);

        Assert.False(Seen());
        Assert.False(Seen(Seeing() with { Asleep = true }));
        Assert.True(Seen(Seeing() with { Asleep = true }, Seeing()));
    }

    [Fact]
    public void A_theft_is_witnessed_when_the_source_has_a_witness_and_feeds_the_formula()
    {
        var ledger = new CrimeLedger { Facts = Facts(), Witnesses = new StubWitnessSource(Seeing()), Formula = CrimeLedger.BountyFor };

        var crime = ledger.Report(CrimeKind.Theft, Settlers, Gun, 2, Ref, witnessed: false);

        Assert.True(crime.Witnessed);
        Assert.Equal(100, ledger.StolenValue(Settlers, witnessed: true));
        Assert.Equal(0, ledger.StolenValue(Settlers, witnessed: false));
        Assert.Equal(100, ledger.Bounty(Settlers));
    }

    [Fact]
    public void A_theft_nobody_saw_or_a_failing_source_stays_unwitnessed()
    {
        foreach (IWitnessSource? source in new IWitnessSource?[] { null, new StubWitnessSource(), new StubWitnessSource(Seeing() with { Asleep = true }), new StubWitnessSource { Throw = true } })
        {
            var ledger = new CrimeLedger { Facts = Facts(), Witnesses = source, Formula = CrimeLedger.BountyFor };

            var crime = ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: false);

            Assert.False(crime.Witnessed);
            Assert.Equal(50, ledger.StolenValue(Settlers, witnessed: false));
            Assert.Equal(0, ledger.Bounty(Settlers));
        }
    }

    [Fact]
    public void A_caller_that_already_knows_it_was_witnessed_keeps_that_and_a_pickpocket_asks_nobody()
    {
        var source = new StubWitnessSource();
        var ledger = new CrimeLedger { Facts = Facts(), Witnesses = source, Formula = CrimeLedger.BountyFor };

        Assert.True(ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: true).Witnessed);
        Assert.False(ledger.Report(CrimeKind.Pickpocket, Settlers, Gun, 1, Ref, witnessed: false).Witnessed);
        Assert.Equal(0, source.Calls);
    }

    [Fact]
    public void Without_a_formula_a_witnessed_theft_is_tallied_and_adds_no_bounty()
    {
        var ledger = new CrimeLedger { Facts = Facts(), Witnesses = new StubWitnessSource(Seeing()) };

        var crime = ledger.Report(CrimeKind.Theft, Settlers, Gun, 1, Ref, witnessed: false);

        Assert.True(crime.Witnessed);
        Assert.Equal(50, ledger.StolenValue(Settlers, witnessed: true));
        Assert.Equal(0, ledger.Bounty(Settlers));
    }

    [Fact]
    public void A_caught_pickpocket_is_tallied_but_never_goes_through_the_steal_formula()
    {
        var ledger = new CrimeLedger { Facts = Facts(), Formula = CrimeLedger.BountyFor };

        ledger.Report(CrimeKind.Pickpocket, Settlers, Gun, 2, Ref, witnessed: true);

        Assert.Equal(100, ledger.StolenValue(Settlers, witnessed: true));
        Assert.Equal(0, ledger.Bounty(Settlers));
    }

    static string Num(float value) => value.ToString(CultureInfo.InvariantCulture);

    static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        reader.Add(Settlers, "FACT", "Settlers");
        reader.Add(Guards, "FACT", "Guards");
        reader.Add(Npc, "NPC_", "Vic");
        return reader;
    }

    [Fact]
    public void An_npc_owner_resolves_through_the_host_hook_and_a_faction_never_does()
    {
        var calls = new List<string>();
        var facts = new RecordCrimeFacts(() => new UiDataSources(Reader()), key => { calls.Add(key); return key == Npc ? Guards : null; });

        Assert.Equal(Settlers, facts.FactionOf(Settlers));
        Assert.Equal(Guards, facts.FactionOf(Npc));
        Assert.Equal(new[] { Npc }, calls.ToArray());
    }

    [Fact]
    public void A_throwing_host_hook_answers_no_faction()
    {
        var facts = new RecordCrimeFacts(() => new UiDataSources(Reader()), _ => throw new InvalidOperationException());

        Assert.Null(facts.FactionOf(Npc));
    }

    static string Flag(string name) =>
        ((uint)(Radicle.Interop.RecordFieldSchemaEx.ValueOf("FACT", "FACT\\Flags", name) ?? throw new InvalidOperationException(name))).ToString(CultureInfo.InvariantCulture);

    [Fact]
    public void A_faction_set_to_use_defaults_takes_the_game_setting_and_any_other_takes_its_own_multiplier()
    {
        var reader = Reader();
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionFlagsPath] = Flag("Crime Gold - Use Defaults");
        reader.Records[Guards].Scalars[RecordCrimeFacts.FactionFlagsPath] = "0";
        reader.Records[Guards].Scalars[RecordCrimeFacts.FactionStealPath] = Num(2.5f);
        reader.Add("000010:a.esm", "GMST", "fCrimeGoldSteal").Scalars[PickpocketSettings.FloatPath] = Num(0.5f);
        var facts = new RecordCrimeFacts(() => new UiDataSources(reader));

        Assert.Equal(0.5, facts.StealMultiplierFor(Settlers));
        Assert.Equal(2.5, facts.StealMultiplierFor(Guards));
    }

    [Fact]
    public void An_unreadable_faction_row_has_no_multiplier_and_no_fallback()
    {
        var reader = Reader();
        reader.Records[Guards].Scalars[RecordCrimeFacts.FactionFlagsPath] = "0";
        var facts = new RecordCrimeFacts(() => new UiDataSources(reader));

        Assert.Null(facts.StealMultiplierFor(Settlers));
        Assert.Null(facts.StealMultiplierFor(Guards));
        Assert.Null(new RecordCrimeFacts(() => null).StealMultiplierFor(Guards));
    }

    [Fact]
    public void The_crime_gold_integers_come_from_the_integer_rows_and_an_absent_one_is_null()
    {
        var reader = Reader();
        reader.Add("000011:a.esm", "GMST", "iCrimeGoldAttack").Scalars[RecordCrimeFacts.IntegerPath] = "40";
        reader.Add("000012:a.esm", "GMST", "iCrimeGoldTrespass").Scalars[RecordCrimeFacts.IntegerPath] = "5";
        reader.Add("000013:a.esm", "GMST", "iCrimeGoldMinValue").Scalars[RecordCrimeFacts.IntegerPath] = "not a number";
        ICrimeFacts facts = new RecordCrimeFacts(() => new UiDataSources(reader));

        Assert.Equal(new CrimeSettings(40, null, null, 5, null, null, null), facts.Settings);
        Assert.Null(new RecordCrimeFacts(() => null).Settings);
    }

    [Fact]
    public void An_ignore_flag_applies_to_its_own_crime_and_an_unreadable_row_does_not_ignore()
    {
        var reader = Reader();
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionFlagsPath] = Flag("Ignore Crimes: Stealing");
        reader.Records[Guards].Scalars[RecordCrimeFacts.FactionFlagsPath] = Flag("Crime Gold - Use Defaults");
        var facts = new RecordCrimeFacts(() => new UiDataSources(reader), isMember: (_, _) => false);

        Assert.True(facts.FactionDismisses(Settlers, CrimeKind.Theft, Npc));
        Assert.False(facts.FactionDismisses(Settlers, CrimeKind.Murder, Npc));
        Assert.False(facts.FactionDismisses(Settlers, CrimeKind.Theft, Settlers));
        Assert.False(facts.FactionDismisses(Guards, CrimeKind.Theft, Npc));
        Assert.False(facts.FactionDismisses(Npc, CrimeKind.Theft, Npc));
        Assert.False(new RecordCrimeFacts(() => null).FactionDismisses(Settlers, CrimeKind.Theft, Npc));
    }

    [Fact]
    public void Only_the_victims_crime_faction_and_its_allies_side_with_a_murder_victim()
    {
        const string Allies = "000077:Fallout4.esm";
        var facts = new RecordCrimeFacts(() => new UiDataSources(Reader()), npcFaction: _ => Guards, isAlly: (witness, _) => witness == Allies);

        Assert.True(facts.SidesWith(Guards, Npc));
        Assert.True(facts.SidesWith(Allies, Npc));
        Assert.False(facts.SidesWith(Settlers, Npc));
        Assert.False(new RecordCrimeFacts(() => null, npcFaction: _ => null).SidesWith(Guards, Npc));
    }

    [Fact]
    public void A_member_victim_is_covered_by_the_members_flag_and_not_by_the_ignore_flags()
    {
        var reader = Reader();
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionFlagsPath] = Flag("Ignore Crimes: Pickpocket");
        reader.Records[Guards].Scalars[RecordCrimeFacts.FactionFlagsPath] = Flag("Do Not Report Crimes Against Members");
        var member = new RecordCrimeFacts(() => new UiDataSources(reader), isMember: (_, _) => true);
        var outsider = new RecordCrimeFacts(() => new UiDataSources(reader), isMember: (_, _) => false);

        Assert.False(member.FactionDismisses(Settlers, CrimeKind.Pickpocket, Npc));
        Assert.True(outsider.FactionDismisses(Settlers, CrimeKind.Pickpocket, Npc));
        Assert.True(member.FactionDismisses(Guards, CrimeKind.Murder, Npc));
        Assert.False(outsider.FactionDismisses(Guards, CrimeKind.Murder, Npc));
    }

    [Fact]
    public void The_pickpocket_crime_gold_is_the_faction_u16_and_an_unreadable_one_is_null()
    {
        var reader = Reader();
        reader.Records[Settlers].Scalars[RecordCrimeFacts.FactionPickpocketPath] = "25";
        reader.Records[Guards].Scalars[RecordCrimeFacts.FactionPickpocketPath] = "0";
        reader.Records[Npc].Scalars[RecordCrimeFacts.FactionPickpocketPath] = "70000";
        var facts = new RecordCrimeFacts(() => new UiDataSources(reader));

        Assert.Equal((int?)25, facts.PickpocketCrimeGold(Settlers));
        Assert.Equal((int?)0, facts.PickpocketCrimeGold(Guards));
        Assert.Null(facts.PickpocketCrimeGold(Npc));
        Assert.Null(facts.PickpocketCrimeGold("000777:a.esm"));
        Assert.Null(new RecordCrimeFacts(() => null).PickpocketCrimeGold(Settlers));
    }
}

public class PickpocketTests
{
    const string Caps = "00000f:fo4.esm";
    const string Gun = "000100:a.esm";

    static readonly PickpocketSettings Esm = new(
        ActorSkillBase: 20, ActorSkillMult: 1, TargetSkillBase: 20, TargetSkillMult: -0.25f,
        AmountBase: 0, AmountMult: -0.1f, WeightBase: 0, WeightMult: -4, MinChance: 0, MaxChance: 90, PlantChanceMult: 1);

    static readonly PickpocketTarget Sleeper = new(0, 0, true, false, false, false, false);

    static StubItemRecords Items(int value, double weight = 1.0) => new(id => new(id, "MISC", "Item " + id, value, weight));

    static StubActorRecords Actors(bool complete = true) => new((_, _) => new("Vic", false, [new(Gun, 3), new(Caps, 5)], complete));

    static ActorInventory Open(PickpocketTarget target, Func<int> roll, bool sneaking = true, PlayerItems? player = null, ContainerLedger? ledger = null, Func<float, float>? perk = null)
    {
        var pick = new PickpocketContext(Esm, 5, 5, Items(10, 1), target, sneaking, roll, perk);
        var inventory = ActorInventory.OpenPickpocket("npc1", "base", Actors(), ledger ?? new ContainerLedger(), new TradeParty(player ?? new PlayerItems(), Caps, _ => 1), pick, out var refusal);
        Assert.Equal(string.Empty, refusal);
        return inventory!;
    }

    [Fact]
    public void Vanilla_settings_give_the_hand_computed_chance()
    {
        Assert.Equal(39, PickpocketFormula.Chance(Esm, 5, 5, 10, 1, false));
    }

    [Fact]
    public void Exe_defaults_fill_every_setting()
    {
        Assert.Equal(47, PickpocketFormula.Chance(new PickpocketSettings(), 5, 5, 10, 1, false));
    }

    [Theory]
    [InlineData(6, 44)]
    [InlineData(7, 43)]
    public void The_fraction_rounds_up_from_one_half(float perception, int expected)
    {
        Assert.Equal(expected, PickpocketFormula.Chance(Esm, 5, perception, 0, 0, false));
    }

    [Fact]
    public void Chance_clamps_to_the_maximum_before_rounding()
    {
        Assert.Equal(90, PickpocketFormula.Chance(Esm with { MaxChance = 90.4f }, 5, 5, 0, 0, false, x => x * 3));
        Assert.Equal(90, PickpocketFormula.Chance(Esm, 5, 5, 0, 0, false, x => x * 3));
    }

    [Fact]
    public void Chance_clamps_to_the_minimum()
    {
        Assert.Equal(0, PickpocketFormula.Chance(Esm, 5, 5, 10, 100, false));
        Assert.Equal(5, PickpocketFormula.Chance(new PickpocketSettings(), 5, 5, 10, 100, false));
    }

    [Fact]
    public void Placing_scales_the_chance_after_the_perk_entry()
    {
        var plant = Esm with { PlantChanceMult = 0.5f };
        Assert.Equal(44, PickpocketFormula.Chance(plant, 5, 6, 0, 0, false));
        Assert.Equal(22, PickpocketFormula.Chance(plant, 5, 6, 0, 0, true));
        Assert.Equal(27, PickpocketFormula.Chance(plant, 5, 6, 0, 0, true, x => x + 10));
    }

    [Fact]
    public void Stolen_value_has_a_floor_of_one_and_weight_scales_with_count()
    {
        Assert.Equal(1, PickpocketFormula.StolenValue(0, 5));
        Assert.Equal(12, PickpocketFormula.StolenValue(3, 4));
        Assert.Equal(1, PickpocketFormula.StolenValue(3, 0));
        Assert.Equal(2.5f, PickpocketFormula.StolenWeight(0.5, 5));
    }

    [Fact]
    public void A_roll_below_the_chance_succeeds()
    {
        Assert.True(PickpocketFormula.Succeeds(39, 38));
        Assert.False(PickpocketFormula.Succeeds(39, 39));
        Assert.False(PickpocketFormula.Succeeds(0, 0));
        Assert.True(PickpocketFormula.Succeeds(100, PickpocketFormula.RollCount - 1));
    }

    [Fact]
    public void Read_takes_values_from_the_GMST_records_and_defaults_the_rest()
    {
        var reader = new FakeRecordReader();
        Gmst(reader, "000001:fo4.esm", "fPickPocketActorSkillBase", "20");
        Gmst(reader, "000002:fo4.esm", "fPickPocketAmountMult", "-0.1");
        Gmst(reader, "000003:fo4.esm", "fPickPocketMaxChance", "not a number");

        var settings = PickpocketSettings.Read(reader);

        Assert.Equal(20f, settings.ActorSkillBase);
        Assert.Equal(-0.1f, settings.AmountMult);
        Assert.Equal(95f, settings.MaxChance);
        Assert.Equal(new PickpocketSettings() with { ActorSkillBase = 20, AmountMult = -0.1f }, settings);
    }

    static void Gmst(FakeRecordReader reader, string id, string editorId, string value) =>
        reader.Add(id, "GMST", editorId).Scalars[PickpocketSettings.FloatPath] = value;

    [Theory]
    [InlineData(true, 0, 0, true, false, false, false, false, PickpocketOffer.Open)]
    [InlineData(false, 0, 0, true, false, false, false, false, PickpocketOffer.NotOffered)]
    [InlineData(true, 2, 0, true, false, false, false, false, PickpocketOffer.NotOffered)]
    [InlineData(true, 0, 0, false, false, false, false, false, PickpocketOffer.NotOffered)]
    [InlineData(true, 0, 0, true, true, false, false, false, PickpocketOffer.NotOffered)]
    [InlineData(true, 0, 0, true, false, false, false, true, PickpocketOffer.NotOffered)]
    [InlineData(true, 0, 0, true, false, true, false, false, PickpocketOffer.AlreadyCaught)]
    [InlineData(true, 0, 0, true, false, false, true, false, PickpocketOffer.AlreadyCaught)]
    [InlineData(true, 0, 3, true, false, false, true, false, PickpocketOffer.Open)]
    [InlineData(true, 0, 7, true, false, false, true, false, PickpocketOffer.AlreadyCaught)]
    public void Offer_follows_the_activation_predicates(
        bool sneaking, int life, int knock, bool race, bool alias, bool angry, bool caught, bool mount, PickpocketOffer expected)
    {
        Assert.Equal(expected, PickpocketRules.Offer(new PickpocketTarget(life, knock, race, alias, angry, caught, mount), sneaking));
    }

    [Fact]
    public void A_ghost_is_not_offered_the_pickpocket_route()
    {
        Assert.Equal(PickpocketOffer.NotOffered, PickpocketRules.Offer(new PickpocketTarget(0, 0, true, false, false, false, false, IsGhost: true), true));
        Assert.Equal(PickpocketOffer.Open, PickpocketRules.Offer(new PickpocketTarget(0, 0, true, false, false, false, false, IsGhost: false), true));
    }

    [Fact]
    public void A_player_teammate_is_not_offered_the_pickpocket_route()
    {
        Assert.Equal(PickpocketOffer.NotOffered, PickpocketRules.Offer(new PickpocketTarget(0, 0, true, false, false, false, false, IsPlayerTeammate: true), true));
    }

    [Fact]
    public void Open_refuses_when_the_offer_is_withheld()
    {
        var pick = new PickpocketContext(Esm, 5, 5, Items(10, 1), Sleeper, false);
        var inventory = ActorInventory.OpenPickpocket("npc1", "base", Actors(), new ContainerLedger(), new TradeParty(new PlayerItems(), Caps, _ => 1), pick, out var refusal);

        Assert.Null(inventory);
        Assert.Equal(ActorInventory.NotOfferedText, refusal);
    }

    [Fact]
    public void Open_names_the_actor_that_already_caught_the_player()
    {
        var pick = new PickpocketContext(Esm, 5, 5, Items(10, 1), Sleeper with { AlreadyCaught = true }, true);
        var inventory = ActorInventory.OpenPickpocket("npc1", "base", Actors(), new ContainerLedger(), new TradeParty(new PlayerItems(), Caps, _ => 1), pick, out var refusal);

        Assert.Null(inventory);
        Assert.Equal("Vic has already caught you.", refusal);
    }

    [Fact]
    public void Pickpocket_mode_is_reported_and_the_card_chance_uses_the_formula()
    {
        var inventory = Open(Sleeper, () => 0);

        Assert.Equal(ContainerMode.Pickpocket, inventory.Mode);
        Assert.Equal(39, inventory.Chance(ContainerSide.Container, Gun));
        Assert.Equal(34, inventory.Chance(ContainerSide.Container, Gun, 2));
    }

    [Fact]
    public void A_successful_roll_moves_the_stolen_items()
    {
        var player = new PlayerItems();
        var inventory = Open(Sleeper, () => 38, player: player);

        var result = inventory.Transfer(ContainerSide.Container, Gun, 1);

        Assert.Equal(TransferStatus.Done, result.Status);
        Assert.Equal(1, player.CountOf(Gun));
        Assert.Equal(2, inventory.ContainerStacks.Single(s => s.Id == Gun).Count);
        Assert.False(inventory.WasCaught);
    }

    [Fact]
    public void A_failed_roll_reports_caught_and_moves_nothing()
    {
        var player = new PlayerItems();
        var inventory = Open(Sleeper, () => 39, player: player);

        var result = inventory.Transfer(ContainerSide.Container, Gun, 1);

        Assert.Equal(TransferStatus.Caught, result.Status);
        Assert.Equal(ActorInventory.CaughtText, result.Reason);
        Assert.Equal(0, player.CountOf(Gun));
        Assert.True(inventory.WasCaught);
    }

    [Fact]
    public void A_knocked_out_target_skips_the_roll()
    {
        var player = new PlayerItems();
        var inventory = Open(Sleeper with { KnockState = 3 }, () => 99, player: player);

        Assert.Equal(TransferStatus.Done, inventory.Transfer(ContainerSide.Container, Gun, 1).Status);
        Assert.Equal(1, player.CountOf(Gun));
    }

    [Fact]
    public void Placing_an_item_rolls_like_stealing_and_a_failed_roll_is_caught()
    {
        var player = new PlayerItems();
        player.Add(Gun, 2);
        var roll = 0;
        var inventory = Open(Sleeper, () => roll, player: player);

        Assert.Equal(39, inventory.Chance(ContainerSide.Player, Gun));
        Assert.Equal(TransferStatus.Done, inventory.Transfer(ContainerSide.Player, Gun, 1).Status);
        Assert.Equal(1, player.CountOf(Gun));
        Assert.Equal(4, inventory.ContainerStacks.Single(s => s.Id == Gun).Count);

        roll = 39;
        Assert.Equal(TransferStatus.Caught, inventory.Transfer(ContainerSide.Player, Gun, 1).Status);
        Assert.Equal(1, player.CountOf(Gun));
        Assert.True(inventory.WasCaught);
    }

    [Fact]
    public void Taking_more_than_the_actor_holds_is_refused_before_rolling()
    {
        var rolled = false;
        var inventory = Open(Sleeper, () => { rolled = true; return 0; });

        Assert.Equal(TransferStatus.Refused, inventory.Transfer(ContainerSide.Container, Gun, 9).Status);
        Assert.False(rolled);
    }

    [Fact]
    public void Loot_mode_is_unchanged_for_a_dead_actor()
    {
        var inventory = ActorInventory.Open("npc1", "base", Actors(), new ContainerLedger(), new TradeParty(new PlayerItems(), Caps, _ => 1), out _)!;

        Assert.Equal(ContainerMode.Loot, inventory.Mode);
        Assert.Equal(0, inventory.Chance(ContainerSide.Container, Gun, 3));
    }

    static ActorInventory? Reopen(ContainerLedger ledger, PlayerItems player, PickpocketTarget target, out string refusal) =>
        ActorInventory.OpenPickpocket("npc1", "base", Actors(), ledger, new TradeParty(player, Caps, _ => 1), new PickpocketContext(Esm, 5, 5, Items(10, 1), target with { AlreadyCaught = target.AlreadyCaught || ledger.IsCaught("npc1") }, true, () => 0), out refusal);

    [Fact]
    public void A_caught_attempt_is_kept_in_the_ledger_and_the_next_open_names_the_actor()
    {
        var ledger = new ContainerLedger();
        var inventory = Open(Sleeper, () => 39, ledger: ledger);

        Assert.Equal(TransferStatus.Caught, inventory.Transfer(ContainerSide.Container, Gun, 1).Status);

        Assert.True(ledger.IsCaught("npc1"));
        Assert.Null(Reopen(ledger, new PlayerItems(), Sleeper, out var refusal));
        Assert.Equal("Vic has already caught you.", refusal);
        Assert.Equal(new[] { new InventoryStack(Gun, 3), new InventoryStack(Caps, 5) }, ledger.Find("npc1")!.Stacks);
    }

    [Fact]
    public void A_successful_steal_does_not_mark_the_actor_and_a_knocked_out_caught_actor_opens_again()
    {
        var ledger = new ContainerLedger();
        Open(Sleeper, () => 0, ledger: ledger).Transfer(ContainerSide.Container, Gun, 1);
        Assert.False(ledger.IsCaught("npc1"));

        ledger.MarkCaught("npc1");

        Assert.NotNull(Reopen(ledger, new PlayerItems(), Sleeper with { KnockState = 3 }, out var refusal));
        Assert.Equal(string.Empty, refusal);
    }

    [Fact]
    public void The_caught_mark_survives_save_and_load_and_a_new_save_without_it_clears_it()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        Open(Sleeper, () => 39, ledger: ledger, player: player).Transfer(ContainerSide.Container, Gun, 1);

        var sections = ContainerStateSave.Sections(ledger, player);
        var loaded = new ContainerLedger();
        ContainerStateSave.Apply(sections, loaded, new PlayerItems());

        Assert.True(loaded.IsCaught("NPC1"));
        Assert.Equal(new[] { "npc1" }, loaded.Caught);
        Assert.Null(Reopen(loaded, new PlayerItems(), Sleeper, out _));

        ContainerStateSave.Apply(new Dictionary<string, byte[]>(), loaded, new PlayerItems());
        Assert.False(loaded.IsCaught("npc1"));
    }

    [Fact]
    public void A_caught_mark_alone_makes_the_ledger_non_empty_and_a_save_without_the_key_still_loads()
    {
        var ledger = new ContainerLedger();
        ledger.MarkCaught("npc1");
        Assert.False(ledger.IsEmpty);
        Assert.True(ContainerStateSave.Sections(ledger, new PlayerItems()).ContainsKey(ContainerStateSave.SectionName));

        var older = new Dictionary<string, byte[]>
        {
            [ContainerStateSave.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"version\":1,\"player\":[],\"containers\":[]}"),
        };
        var loaded = new ContainerLedger();
        loaded.MarkCaught("stale");
        ContainerStateSave.Apply(older, loaded, new PlayerItems());
        Assert.Empty(loaded.Caught);
    }

    [Theory]
    [InlineData("\"caught\":[\"\"]")]
    [InlineData("\"caught\":\"npc1\"")]
    [InlineData("\"caught\":[7]")]
    public void A_malformed_caught_list_fails_the_load_and_leaves_the_ledger_alone(string caught)
    {
        var sections = new Dictionary<string, byte[]>
        {
            [ContainerStateSave.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"version\":1,\"player\":[],\"containers\":[]," + caught + "}"),
        };
        var ledger = new ContainerLedger();
        ledger.Freeze("kept", new[] { new InventoryStack(Gun, 1) });

        Assert.Throws<FormatException>(() => ContainerStateSave.Apply(sections, ledger, new PlayerItems()));

        Assert.Equal(new[] { "kept" }, ledger.References);
        Assert.Empty(ledger.Caught);
    }

    [Fact]
    public void Stolen_items_stay_gone_when_the_same_actor_is_looted_as_a_corpse_after_a_save()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        Open(Sleeper, () => 38, ledger: ledger, player: player).Transfer(ContainerSide.Container, Gun, 1);

        var sections = ContainerStateSave.Sections(ledger, player);
        var loadedLedger = new ContainerLedger();
        var loadedPlayer = new PlayerItems();
        ContainerStateSave.Apply(sections, loadedLedger, loadedPlayer);
        var corpse = ActorInventory.Open("npc1", "base", Actors(), loadedLedger, new TradeParty(loadedPlayer, Caps, _ => 1), out var refusal)!;

        Assert.Equal(string.Empty, refusal);
        Assert.Equal(new[] { new InventoryStack(Gun, 2), new InventoryStack(Caps, 5) }, corpse.ContainerStacks);
        Assert.Equal(1, loadedPlayer.CountOf(Gun));
        Assert.Equal(TransferStatus.Done, corpse.Transfer(ContainerSide.Container, Caps, 5).Status);
        Assert.Equal(5, loadedPlayer.CountOf(Caps));
    }
}

public class PickpocketPerkTests
{
    const string Caps = "00000f:fo4.esm";
    const string Gun = "000100:a.esm";
    const byte SetValue = 1;
    const byte CanPickpocketEquippedItem = 0x3D;

    static readonly FormKey Pickpocket01 = new("a.esm", 0xF01);
    static readonly FormKey Pickpocket02 = new("a.esm", 0xF02);
    static readonly FormKey Pickpocket04 = new("a.esm", 0xF04);

    static readonly PickpocketSettings Esm = new(
        ActorSkillBase: 20, ActorSkillMult: 1, TargetSkillBase: 20, TargetSkillMult: -0.25f,
        AmountBase: 0, AmountMult: -0.1f, WeightBase: 0, WeightMult: -4, MinChance: 0, MaxChance: 90, PlantChanceMult: 1);

    static readonly PickpocketTarget Sleeper = new(0, 0, true, false, false, false, false);

    sealed class Source : IBarterPerkSource
    {
        public List<HeldPerk> Player { get; } = new();
        public List<HeldPerk> Vendor { get; } = new();
        public Dictionary<FormKey, PerkEntryPointsRecord> Perks { get; } = new();

        public IReadOnlyList<HeldPerk> Held(BarterActor actor) => actor == BarterActor.Player ? Player : Vendor;
        public PerkEntryPointsRecord? EntryPoints(FormKey perk) => Perks.GetValueOrDefault(perk);
        public IRecipeFacts? Facts(BarterActor actor) => null;
    }

    static PerkEntryPointEffect Row(byte entry, byte function, float value, byte rank = 0) =>
        new(rank, 0, entry, function, (byte)1, value, Array.Empty<PerkEntryPointTab>());

    static Source Hold(Source source, FormKey perk, int rank, params PerkEntryPointEffect[] effects)
    {
        source.Player.Add(new HeldPerk(perk, rank));
        source.Perks[perk] = new PerkEntryPointsRecord(perk, effects);
        return source;
    }

    static int Chance(Func<float, float>? perk) => PickpocketFormula.Chance(Esm, 5, 5, 10, 1, false, perk);

    [Fact]
    public void Without_a_perk_there_is_no_modifier()
    {
        Assert.Null(PickpocketPerks.Modifier(null));
        Assert.Null(PickpocketPerks.Modifier(new Source()));
        Assert.Equal(39, Chance(PickpocketPerks.Modifier(null)));
    }

    [Fact]
    public void Add_value_lifts_the_hand_computed_chance_by_its_value_before_the_clamp()
    {
        var source = Hold(new Source(), Pickpocket01, 1, Row(PickpocketPerks.ModPickpocketChance, PickpocketPerks.AddValue, 25));

        Assert.Equal(64, Chance(PickpocketPerks.Modifier(source)));
    }

    [Fact]
    public void Several_held_perks_stack_before_the_clamp()
    {
        var source = Hold(new Source(), Pickpocket01, 1, Row(PickpocketPerks.ModPickpocketChance, PickpocketPerks.AddValue, 25));
        Hold(source, Pickpocket02, 1, Row(PickpocketPerks.ModPickpocketChance, PickpocketPerks.AddValue, 50));

        Assert.Equal(90, Chance(PickpocketPerks.Modifier(source)));
    }

    [Fact]
    public void Other_functions_apply_and_unrelated_entry_points_leave_chance_unchanged()
    {
        Assert.Equal(25, Chance(PickpocketPerks.Modifier(Hold(new Source(), Pickpocket01, 1, Row(PickpocketPerks.ModPickpocketChance, SetValue, 25)))));
        Assert.Equal(90, Chance(PickpocketPerks.Modifier(Hold(new Source(), Pickpocket01, 1, Row(PickpocketPerks.ModPickpocketChance, BarterPerks.MultiplyValue, 25)))));
        Assert.Equal(39, Chance(PickpocketPerks.Modifier(Hold(new Source(), Pickpocket01, 1, Row(CanPickpocketEquippedItem, PickpocketPerks.AddValue, 25)))));
    }

    [Fact]
    public void The_perk_cannot_lift_the_chance_past_the_maximum()
    {
        var perk = PickpocketPerks.Modifier(Hold(new Source(), Pickpocket04, 1, Row(PickpocketPerks.ModPickpocketChance, PickpocketPerks.AddValue, 100)));
        var pick = new PickpocketContext(Esm, 5, 5, new StubItemRecords(id => new(id, "MISC", "Item " + id, 10, 1.0)), Sleeper, true, Perk: perk);

        var inventory = ActorInventory.OpenPickpocket("npc1", "base", new StubActorRecords((_, _) => new("Vic", false, [new(Gun, 3)])), new ContainerLedger(), new TradeParty(new PlayerItems(), Caps, _ => 1), pick, out var refusal);

        Assert.Equal(string.Empty, refusal);
        Assert.Equal(90, inventory!.Chance(ContainerSide.Container, Gun));
    }
}

public class PickpocketSkillsTests
{
    static readonly PickpocketSettings Esm = new(
        ActorSkillBase: 20, ActorSkillMult: 1, TargetSkillBase: 20, TargetSkillMult: -0.25f,
        AmountBase: 0, AmountMult: -0.1f, WeightBase: 0, WeightMult: -4, MinChance: 0, MaxChance: 90, PlantChanceMult: 1);

    static FormKey Key(uint id) => new("Fallout4.esm", id);

    static float? Resolve(Dictionary<FormKey, float?> stored, Dictionary<FormKey, FormKey> templates, FormKey npc) =>
        PickpocketSkills.Resolve(key => stored.GetValueOrDefault(key), key => templates.TryGetValue(key, out var template) ? template : null, npc);

    static (Dictionary<FormKey, float?> Stored, Dictionary<FormKey, FormKey> Templates) Chain(int hops)
    {
        var stored = new Dictionary<FormKey, float?> { [Key((uint)(0x100 + hops))] = 12 };
        var templates = new Dictionary<FormKey, FormKey>();
        for (var i = 0; i < hops; i++) templates[Key((uint)(0x100 + i))] = Key((uint)(0x101 + i));
        return (stored, templates);
    }

    [Theory]
    [InlineData(7f, 3f, true, 7f)]
    [InlineData(0f, 12f, true, 12f)]
    [InlineData(null, 12f, true, 12f)]
    [InlineData(0f, null, false, 0f)]
    public void A_stored_value_above_zero_wins_and_a_zero_or_absent_one_takes_the_template(float? own, float? template, bool templated, float expected)
    {
        var stored = new Dictionary<FormKey, float?>();
        if (own is not null) stored[Key(1)] = own;
        if (template is not null) stored[Key(2)] = template;
        var templates = new Dictionary<FormKey, FormKey> { [Key(1)] = templated ? Key(2) : Key(1) };
        Assert.Equal<float?>(expected, Resolve(stored, templates, Key(1)));
    }

    [Fact]
    public void An_absent_value_without_a_template_is_null()
    {
        var templates = new Dictionary<FormKey, FormKey> { [Key(1)] = Key(1) };
        Assert.Null(Resolve(new Dictionary<FormKey, float?>(), templates, Key(1)));
    }

    [Fact]
    public void A_stored_zero_with_a_blocked_template_link_is_null()
    {
        var stored = new Dictionary<FormKey, float?> { [Key(1)] = 0 };
        Assert.Null(Resolve(stored, new Dictionary<FormKey, FormKey>(), Key(1)));
    }

    [Fact]
    public void A_template_that_stores_nothing_is_null()
    {
        var stored = new Dictionary<FormKey, float?> { [Key(1)] = 0 };
        var templates = new Dictionary<FormKey, FormKey> { [Key(1)] = Key(2) };
        Assert.Null(Resolve(stored, templates, Key(1)));
    }

    [Fact]
    public void The_template_chain_is_followed_for_eight_hops_and_no_further()
    {
        var eight = Chain(8);
        Assert.Equal<float?>(12, Resolve(eight.Stored, eight.Templates, Key(0x100)));
        var nine = Chain(9);
        Assert.Null(Resolve(nine.Stored, nine.Templates, Key(0x100)));
    }

    [Fact]
    public void A_zero_perception_without_a_template_gives_the_hand_computed_chance()
    {
        var stored = new Dictionary<FormKey, float?> { [Key(1)] = 0 };
        var perception = Resolve(stored, new Dictionary<FormKey, FormKey> { [Key(1)] = Key(1) }, Key(1));
        Assert.Equal<float?>(0, perception);
        Assert.Equal(40, PickpocketFormula.Chance(Esm, 5, perception!.Value, 10, 1, false));
    }

    [Fact]
    public void A_stats_templated_target_answers_unproven_and_takes_the_template_stored_value()
    {
        var stored = new Dictionary<FormKey, float?> { [Key(2)] = 6 };
        var templates = new Dictionary<FormKey, FormKey> { [Key(1)] = Key(2), [Key(2)] = Key(2) };
        Assert.Equal<float?>(6, Resolve(stored, templates, Key(1)));
    }

    [Fact]
    public void A_stats_templated_target_whose_template_is_unproven_too_is_null()
    {
        var templates = new Dictionary<FormKey, FormKey> { [Key(1)] = Key(2), [Key(2)] = Key(2) };
        Assert.Null(Resolve(new Dictionary<FormKey, float?>(), templates, Key(1)));
    }

    [Fact]
    public void A_stored_perception_and_agility_give_the_hand_computed_chance()
    {
        var stored = new Dictionary<FormKey, float?> { [Key(1)] = 8 };
        var perception = Resolve(stored, new Dictionary<FormKey, FormKey> { [Key(1)] = Key(1) }, Key(1));
        Assert.Equal<float?>(8, perception);
        Assert.Equal(42, PickpocketFormula.Chance(Esm, 9, perception!.Value, 10, 1, false));
    }
}

public class RecordTradeRulesEdgeTests
{
    const string Tea = "000002:a.esm";
    const string Pipe = "000001:a.esm";
    const string Cup = "000003:a.esm";
    const string Gold = "000006:a.esm";

    sealed class StubLedger : IBarterLedger
    {
        public double Player { get; set; } = 0.5;

        public double Vendor { get; set; } = 1.5;

        public int PlayerCaps { get; set; } = 1000;

        public int VendorCaps { get; set; } = 1000;

        public Dictionary<string, string> Refusals { get; } = new();

        public List<InventoryStack> Stacks { get; } = new();

        public List<(IReadOnlyList<BarterLine> Basket, int Net)> Commits { get; } = new();

        public string VendorName => "Vic";

        public int Revision => 0;

        public IReadOnlyList<InventoryStack> PlayerStacks => Stacks;

        public IReadOnlyList<InventoryStack> VendorStacks => Stacks;

        public bool CanInvest => false;

        public int InvestAmount => 0;

        public double PriceFactor(BarterSide side) => side == BarterSide.Player ? Player : Vendor;

        public string Refusal(BarterSide side, string itemId) => Refusals.GetValueOrDefault(itemId, string.Empty);

        public ActionResult Commit(IReadOnlyList<BarterLine> basket, int playerNet)
        {
            Commits.Add((basket, playerNet));
            return new ActionResult(true);
        }

        public ActionResult Invest() => new(true);
    }

    static FakeRecordReader Items()
    {
        var reader = new FakeRecordReader();
        reader.Add(Pipe, "WEAP", "Pipe", "Pipe Pistol").Scalars["WEAP\\Value"] = "50";
        reader.Add(Tea, "ALCH", "Tea", "Tea").Scalars["ALCH\\Value"] = "4";
        reader.Add(Cup, "MISC", "Cup", "Cup");
        reader.Add(Gold, "MISC", "Gold", "Gold").Scalars["MISC\\Value"] = "2147483647";
        return reader;
    }

    static RecordBarterRules Rules(StubLedger ledger, FakeRecordReader? reader = null) => new(ledger, new RecordItems(reader ?? Items()));

    static BarterLine Sell(string id, int count) => new(BarterSide.Player, id, count);

    static BarterLine Buy(string id, int count) => new(BarterSide.Vendor, id, count);

    [Theory]
    [InlineData("5", 0.5, 3)]
    [InlineData("7", 0.5, 4)]
    [InlineData("3", 1.5, 5)]
    [InlineData("1", 0.5, 1)]
    [InlineData("10", 1.0, 10)]
    [InlineData("50", 2.0, 100)]
    public void A_unit_price_rounds_halves_up_and_never_drops_below_one_cap(string value, double factor, int expected)
    {
        var reader = Items();
        reader.Records[Tea].Scalars["ALCH\\Value"] = value;
        var rules = Rules(new StubLedger { Player = factor }, reader);

        Assert.Equal(expected, rules.UnitPrice(BarterSide.Player, Tea));
    }

    [Theory]
    [InlineData("-5")]
    [InlineData("0")]
    [InlineData("1.5")]
    [InlineData("lots")]
    public void A_record_value_that_is_not_a_positive_whole_number_has_no_price_and_is_refused(string value)
    {
        var reader = Items();
        reader.Records[Tea].Scalars["ALCH\\Value"] = value;
        var rules = Rules(new StubLedger(), reader);

        Assert.Equal(0, rules.UnitPrice(BarterSide.Player, Tea));
        Assert.Equal(RecordBarterRules.NoPriceText, rules.Refusal(BarterSide.Player, Tea));
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void An_infinite_price_factor_means_no_price(double factor)
    {
        Assert.Equal(0, Rules(new StubLedger { Vendor = factor }).UnitPrice(BarterSide.Vendor, Pipe));
    }

    [Fact]
    public void A_huge_factor_clamps_the_price_to_the_maximum()
    {
        Assert.Equal(RecordBarterRules.MaxUnitPrice, Rules(new StubLedger { Player = 1e12 }).UnitPrice(BarterSide.Player, Tea));
    }

    [Fact]
    public void The_ledger_refusal_wins_over_the_missing_price_text()
    {
        var ledger = new StubLedger();
        ledger.Refusals[Cup] = "Quest item.";

        Assert.Equal("Quest item.", Rules(ledger).Refusal(BarterSide.Player, Cup));
    }

    [Fact]
    public void A_mixed_basket_nets_what_the_player_earns_against_what_the_player_pays()
    {
        var rules = Rules(new StubLedger());

        Assert.Equal(new BarterQuote(-67, true), rules.Quote([Sell(Tea, 4), Buy(Pipe, 1)]));
    }

    [Fact]
    public void A_basket_that_cancels_out_is_a_free_trade()
    {
        var rules = Rules(new StubLedger { PlayerCaps = 0, VendorCaps = 0 });

        Assert.Equal(new BarterQuote(0, true), rules.Quote([Sell(Pipe, 3), Buy(Pipe, 1)]));
    }

    [Fact]
    public void An_empty_basket_quotes_zero_and_can_commit()
    {
        Assert.Equal(new BarterQuote(0, true), Rules(new StubLedger()).Quote([]));
    }

    [Fact]
    public void The_player_may_spend_exactly_all_their_caps_but_not_one_more()
    {
        Assert.Equal(new BarterQuote(-67, true), Rules(new StubLedger { PlayerCaps = 67 }).Quote([Sell(Tea, 4), Buy(Pipe, 1)]));
        Assert.Equal(new BarterQuote(-67, false, "Not enough caps."),
            Rules(new StubLedger { PlayerCaps = 66 }).Quote([Sell(Tea, 4), Buy(Pipe, 1)]));
    }

    [Fact]
    public void The_vendor_may_pay_out_exactly_all_their_caps_but_not_one_more()
    {
        Assert.Equal(new BarterQuote(8, true), Rules(new StubLedger { VendorCaps = 8 }).Quote([Sell(Tea, 4)]));
        Assert.Equal(new BarterQuote(8, true), Rules(new StubLedger { VendorCaps = 7 }).Quote([Sell(Tea, 4)]));
    }

    [Fact]
    public void One_line_without_a_count_spoils_an_otherwise_good_basket()
    {
        Assert.Equal(new BarterQuote(0, false, RecordBarterRules.BadCountText), Rules(new StubLedger()).Quote([Sell(Tea, 4), Buy(Pipe, 0)]));
    }

    [Fact]
    public void A_total_just_inside_the_int_range_is_quoted_and_one_line_more_is_too_large()
    {
        var rules = Rules(new StubLedger { Player = 1, VendorCaps = int.MaxValue });

        Assert.Equal(new BarterQuote(2_140_000_000, true), rules.Quote([Sell(Gold, 214)]));
        Assert.Equal(new BarterQuote(0, false, RecordBarterRules.TooLargeText), rules.Quote([Sell(Gold, 215)]));
    }

    [Fact]
    public void Commit_reports_the_first_refused_line_in_basket_order()
    {
        var ledger = new StubLedger();
        ledger.Refusals[Tea] = "Quest item.";
        var rules = Rules(ledger);

        Assert.Equal(new ActionResult(false, "Quest item."), rules.Commit([Sell(Tea, 1), Sell(Cup, 1)]));
        Assert.Equal(new ActionResult(false, RecordBarterRules.NoPriceText), rules.Commit([Sell(Cup, 1), Sell(Tea, 1)]));
        Assert.Empty(ledger.Commits);
    }

    [Fact]
    public void Commit_hands_the_ledger_the_basket_and_the_quoted_net()
    {
        var ledger = new StubLedger();
        var basket = new[] { Sell(Tea, 4), Buy(Pipe, 1) };

        var result = Rules(ledger).Commit(basket);

        Assert.True(result.Ok);
        Assert.Equal(basket, ledger.Commits.Single().Basket);
        Assert.Equal(-67, ledger.Commits.Single().Net);
    }

    [Fact]
    public void A_stack_with_no_record_is_named_by_its_id_in_the_barter_lists()
    {
        var ledger = new StubLedger();
        ledger.Stacks.Add(new InventoryStack("000099:a.esm", 3));

        Assert.Equal(new BarterStack("000099:a.esm", "000099:a.esm", 3), Rules(ledger).PlayerStacks.Single());
    }

    [Fact]
    public void An_item_with_a_record_but_no_value_or_weight_lists_as_zero_in_a_container()
    {
        var inventory = new StubInventory();
        inventory.Player.Add(new InventoryStack(Cup, 2));
        var rules = new RecordContainerRules(inventory, new RecordItems(Items()));

        Assert.Equal(new ContainerStack(Cup, "Cup", 2), rules.PlayerStacks.Single());
        Assert.Equal(0, rules.PlayerStacks.Single().Value);
        Assert.Equal(0.0, rules.PlayerStacks.Single().Weight);
    }

    [Fact]
    public void Rules_need_their_dependencies()
    {
        Assert.Throws<ArgumentNullException>(() => new RecordBarterRules(null!, new RecordItems(Items())));
        Assert.Throws<ArgumentNullException>(() => new RecordBarterRules(new StubLedger(), null!));
        Assert.Throws<ArgumentNullException>(() => new RecordContainerRules(null!, new RecordItems(Items())));
        Assert.Throws<ArgumentNullException>(() => new RecordContainerRules(new StubInventory(), null!));
    }

    sealed class StubInventory : IContainerInventory
    {
        public List<InventoryStack> Player { get; } = new();

        public ContainerMode Mode => ContainerMode.Loot;

        public string Title => "Crate";

        public double CarryLimit => double.PositiveInfinity;

        public int Revision => 0;

        public IReadOnlyList<InventoryStack> ContainerStacks => Array.Empty<InventoryStack>();

        public IReadOnlyList<InventoryStack> PlayerStacks => Player;

        public string Refusal(ContainerSide from, string itemId, int count) => string.Empty;

        public int Chance(ContainerSide from, string itemId) => 0;

        public int Chance(ContainerSide from, string itemId, int count) => Chance(from, itemId);

        public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count) => new(TransferStatus.Done);
    }
}

public class NpcLootPlanTests
{
    const string Raider = "000010:Fallout4.esm";
    const string Template = "000011:Fallout4.esm";
    const string Outfit = "000020:Fallout4.esm";
    const string Armor = "000021:Fallout4.esm";
    const string Hat = "000022:Fallout4.esm";
    const string Death = "000030:Fallout4.esm";
    const string TemplateDeath = "000031:Fallout4.esm";
    const string Gun = "000040:Fallout4.esm";
    const string Ammo = "000041:Fallout4.esm";

    static FakeRecordReader Reader() => new();

    static FakeRecord Npc(FakeRecordReader reader, string id, string? outfit = null, string? death = null)
    {
        var record = reader.Add(id, "NPC_");
        if (outfit is not null) record.Links["DOFT"] = [outfit];
        if (death is not null) record.Links["INAM"] = [death];
        return record;
    }

    static void AddOutfit(FakeRecordReader reader, string id, params string[] items) => reader.Add(id, "OTFT").Links["INAM"] = items;

    static readonly InventoryStack[] None = [];

    static string? Own(string id) => id;

    static InventoryStack Stack(string id, int count) => new(id, count);

    [Fact]
    public void An_npc_that_keeps_its_own_inventory_carries_its_rows_its_outfit_and_its_death_item()
    {
        var reader = Reader();
        Npc(reader, Raider, Outfit, Death);
        AddOutfit(reader, Outfit, Armor, Hat);

        var plan = NpcLootPlan.Plan(Raider, reader, Own, id => id == Raider ? new[] { Stack(Gun, 1), Stack(Ammo, 12) } : null);

        Assert.NotNull(plan);
        Assert.Equal(new[] { Stack(Gun, 1), Stack(Ammo, 12) }, plan!.Carried);
        Assert.Equal(new[] { Stack(Armor, 1), Stack(Hat, 1) }, plan.Worn);
        Assert.Equal(Death, plan.DeathItem);
    }

    [Fact]
    public void A_templated_inventory_comes_from_the_template_source_with_its_outfit()
    {
        var reader = Reader();
        Npc(reader, Raider, outfit: null);
        Npc(reader, Template, Outfit);
        AddOutfit(reader, Outfit, Armor);

        var plan = NpcLootPlan.Plan(Raider, reader, id => id == Raider ? Template : null, id => id == Template ? new[] { Stack(Gun, 1) } : new[] { Stack(Ammo, 99) });

        Assert.Equal(new[] { Stack(Gun, 1) }, plan!.Carried);
        Assert.Equal(new[] { Stack(Armor, 1) }, plan.Worn);
    }

    [Fact]
    public void The_death_item_is_the_npcs_own_and_is_not_taken_from_the_template_source()
    {
        var reader = Reader();
        Npc(reader, Raider, death: Death);
        Npc(reader, Template, death: TemplateDeath);

        Assert.Equal(Death, NpcLootPlan.Plan(Raider, reader, _ => Template, _ => None)!.DeathItem);

        reader.Records[Raider].Links.Remove("INAM");
        Assert.Null(NpcLootPlan.Plan(Raider, reader, _ => Template, _ => None)!.DeathItem);
    }

    [Fact]
    public void A_stopped_template_chain_or_an_unreadable_source_leaves_the_loot_undecided()
    {
        var reader = Reader();
        Npc(reader, Raider);

        Assert.Null(NpcLootPlan.Plan(Raider, reader, _ => null, _ => None));
        Assert.Null(NpcLootPlan.Plan(Raider, reader, Own, _ => null));
    }

    [Fact]
    public void A_default_outfit_that_is_not_an_otft_record_adds_nothing()
    {
        var reader = Reader();
        Npc(reader, Raider, Armor);
        reader.Add(Armor, "ARMO");

        Assert.Empty(NpcLootPlan.Plan(Raider, reader, Own, _ => None)!.Worn);

        Npc(reader, Template, "0000FF:Fallout4.esm");
        Assert.Empty(NpcLootPlan.Plan(Template, reader, Own, _ => None)!.Worn);
    }

    [Fact]
    public void Merge_sums_a_repeated_item_across_the_parts_in_first_seen_order()
    {
        var merged = NpcLootPlan.Merge(new[] { Stack(Gun, 1), Stack(Ammo, 5) }, new[] { Stack(Ammo, 7), Stack(Armor, 1) }, new[] { Stack(Hat, 0) });

        Assert.Equal(new[] { Stack(Gun, 1), Stack(Ammo, 12), Stack(Armor, 1) }, merged);
    }

    [Theory]
    [InlineData(NpcTemplateReason.Own, Template)]
    [InlineData(NpcTemplateReason.TemplateNpc, Template)]
    [InlineData(NpcTemplateReason.NoLink, Template)]
    [InlineData(NpcTemplateReason.LeveledList, Raider)]
    [InlineData(NpcTemplateReason.NotNpc, Raider)]
    [InlineData(NpcTemplateReason.TooDeep, null)]
    [InlineData(NpcTemplateReason.NotFound, null)]
    [InlineData(NpcTemplateReason.Undecodable, null)]
    public void A_template_chain_ending_at_a_leveled_list_uses_the_npcs_own_rows_and_other_stops_are_undecided(NpcTemplateReason reason, string? expected)
    {
        Assert.Equal(expected, RadicleNpcInventoryRecords.ChooseSource(Raider, reason, Template));
    }

    [Theory]
    [InlineData(12u, LevelReason.Fixed, 5u, 12u)]
    [InlineData(0u, LevelReason.Fixed, 5u, 5u)]
    [InlineData(12u, LevelReason.TemplateStatsUnproven, 5u, 5u)]
    [InlineData(12u, LevelReason.LevelMultUnproven, 0u, 1u)]
    public void The_death_roll_uses_the_proven_actor_level_and_otherwise_the_player_level(uint level, LevelReason reason, uint player, uint expected)
    {
        Assert.Equal(expected, RadicleNpcInventoryRecords.DeathRollLevel(level, reason, player));
    }
}

public class NpcInventoryRunsTests
{
    const string Npc = "000800:Fallout4.esm";

    static InventoryStack Row(uint id, int count) => new(RecordKey.Format("Fallout4.esm", id), count);

    static FakeRecordReader Reader(string[] items, string[] counts)
    {
        var reader = new FakeRecordReader();
        var record = reader.Add(Npc, "NPC_");
        record.Lists["NPC_\\ItemObject"] = items;
        record.Lists["NPC_\\ItemCount"] = counts;
        return reader;
    }

    [Fact]
    public void RowsBecomeStacksInStoredOrderWithFormattedKeys()
    {
        var reader = Reader(["001234:Fallout4.esm", "000005:Fallout4.esm"], ["3", "1"]);

        Assert.Equal(new[] { new InventoryStack("001234:Fallout4.esm", 3), new InventoryStack("000005:Fallout4.esm", 1) }, RecordRows.NpcItems(reader, Npc));
    }

    [Fact]
    public void NonPositiveCountsAreReadAndThenSkippedByTheRuns()
    {
        var reader = Reader(["000001:Fallout4.esm", "000002:Fallout4.esm", "000003:Fallout4.esm"], ["0", "-4", "2"]);

        var stacks = RecordRows.NpcItems(reader, Npc)!;

        Assert.Equal(new[] { Row(1, 0), Row(2, -4), Row(3, 2) }, stacks);
        Assert.Equal(new[] { Row(3, 2) }, RadicleNpcInventoryRecords.Runs(stacks));
    }

    [Fact]
    public void RowsPastTheCapAreDropped()
    {
        var many = Enumerable.Range(1, RadicleContainerRecords.MaxItemRuns + 10).Select(i => Row((uint)i, 1));

        Assert.Equal(RadicleContainerRecords.MaxItemRuns, RadicleNpcInventoryRecords.Runs(many).Count);
    }

    [Fact]
    public void AnNpcWithNoItemsIsAReadableEmptyList()
    {
        Assert.Empty(RecordRows.NpcItems(Reader([], []), Npc)!);
    }

    [Fact]
    public void ANullItemAnUnparsableCountOrUnevenRowsMakeTheInventoryUnreadable()
    {
        Assert.Null(RecordRows.NpcItems(Reader(["000001:Fallout4.esm", ""], ["1", "1"]), Npc));
        Assert.Null(RecordRows.NpcItems(Reader(["000001:Fallout4.esm", "000000:Fallout4.esm"], ["1", "1"]), Npc));
        Assert.Null(RecordRows.NpcItems(Reader(["000001:Fallout4.esm"], [""]), Npc));
        Assert.Null(RecordRows.NpcItems(Reader(["000001:Fallout4.esm"], ["many"]), Npc));
        Assert.Null(RecordRows.NpcItems(Reader(["000001:Fallout4.esm", "000002:Fallout4.esm"], ["1"]), Npc));
    }

    [Fact]
    public void AMissingRecordOrRowIsUnreadable()
    {
        Assert.Null(RecordRows.NpcItems(new FakeRecordReader(), Npc));
        var reader = new FakeRecordReader();
        reader.Add(Npc, "NPC_").Lists["NPC_\\ItemObject"] = ["000001:Fallout4.esm"];
        Assert.Null(RecordRows.NpcItems(reader, Npc));
    }
}

public class NpcFactionRowsTests
{
    const string Npc = "000800:Fallout4.esm";
    const string Vendors = "000A01:Fallout4.esm";
    const string Raiders = "000A03:Fallout4.esm";

    static FakeRecordReader World(string[] factions, string[] ranks)
    {
        var reader = new FakeRecordReader();
        var record = reader.Add(Npc, "NPC_");
        record.Lists["NPC_\\Faction"] = factions;
        record.Lists["NPC_\\FactionRank"] = ranks;
        return reader;
    }

    [Fact]
    public void EachMembershipKeepsItsSignedRankInStoredOrder()
    {
        Assert.Equal(new[] { (Raiders, -2), (Vendors, 3) }, RecordRows.NpcFactions(World([Raiders, Vendors], ["-2", "3"]), Npc));
    }

    [Fact]
    public void ANpcWithNoFactionsIsAReadableEmptyList()
    {
        Assert.Empty(RecordRows.NpcFactions(World([], []), Npc)!);
    }

    [Fact]
    public void AnEmptyFactionLinkOrAZeroFactionMakesTheWholeListUnreadable()
    {
        Assert.Null(RecordRows.NpcFactions(World([Vendors, ""], ["1", "2"]), Npc));
        Assert.Null(RecordRows.NpcFactions(World([Vendors, "000000:Fallout4.esm"], ["1", "2"]), Npc));
    }

    [Fact]
    public void AnUnparsableRankMakesTheWholeListUnreadable()
    {
        Assert.Null(RecordRows.NpcFactions(World([Vendors, Raiders], ["1", "x"]), Npc));
    }

    [Fact]
    public void UnevenFactionAndRankListsAreUnreadable()
    {
        Assert.Null(RecordRows.NpcFactions(World([Vendors, Raiders], ["1"]), Npc));
    }

    [Fact]
    public void AnAbsentNpcIsUnreadable()
    {
        Assert.Null(RecordRows.NpcFactions(new FakeRecordReader(), Npc));
    }
}

public class FactionChestsRowsTests
{
    const string Npc = "000800:Fallout4.esm";
    const string Vendors = "000A01:Fallout4.esm";
    const string Settlers = "000A02:Fallout4.esm";
    const string Raiders = "000A03:Fallout4.esm";
    const string ChestA = "000C01:Fallout4.esm";
    const string ChestB = "000C02:Fallout4.esm";

    static FakeRecordReader World(params string[] factions)
    {
        var reader = new FakeRecordReader();
        reader.Add(Npc, "NPC_").Lists["NPC_\\Faction"] = factions;
        reader.Add(Vendors, "FACT").Scalars["FACT\\MerchantContainer"] = ChestA;
        reader.Add(Settlers, "FACT");
        reader.Add(Raiders, "FACT").Scalars["FACT\\MerchantContainer"] = ChestB;
        return reader;
    }

    [Fact]
    public void EachFactionWithAMerchantContainerGivesItsChestInMembershipOrder()
    {
        Assert.Equal(new[] { ChestB, ChestA }, RadicleVendorLookup.Chests(World(Raiders, Settlers, Vendors), Npc));
    }

    [Fact]
    public void ADuplicateMembershipKeepsBothChestsAndAZeroChestIsSkipped()
    {
        var reader = World(Vendors, Vendors, Raiders);
        reader.Records[Raiders].Scalars["FACT\\MerchantContainer"] = "000000:Fallout4.esm";

        Assert.Equal(new[] { ChestA, ChestA }, RadicleVendorLookup.Chests(reader, Npc));
    }

    [Fact]
    public void AnUnknownFactionRecordIsSkipped()
    {
        Assert.Equal(new[] { ChestA }, RadicleVendorLookup.Chests(World("000FFF:Fallout4.esm", Vendors), Npc));
    }

    [Fact]
    public void AnEmptyFactionLinkMakesTheWholeListUnreadable()
    {
        Assert.Empty(RadicleVendorLookup.Chests(World(Vendors, ""), Npc));
    }

    [Fact]
    public void ANpcWithNoFactionsOrNoRecordHasNoChests()
    {
        Assert.Empty(RadicleVendorLookup.Chests(World(), Npc));
        Assert.Empty(RadicleVendorLookup.Chests(new FakeRecordReader(), Npc));
    }
}

public class LinkedRefsRowsTests
{
    private static FakeRecordReader Reader(string signature, string keywordPath, string referencePath, string[] keywords, string[] references)
    {
        var reader = new FakeRecordReader();
        var record = reader.Add("000800:Fallout4.esm", signature);
        record.Lists[keywordPath] = keywords;
        record.Lists[referencePath] = references;
        return reader;
    }

    [Fact]
    public void An_actor_reads_its_pairs_from_the_ACHR_rows_in_link_order()
    {
        var reader = Reader("ACHR", "ACHR\\LinkedReferenceKeyword", "ACHR\\LinkedReference",
            ["1102EE:Fallout4.esm", "000F00:Fallout4.esm"], ["000A01:Fallout4.esm", "000A02:Fallout4.esm"]);
        Assert.Equal(new[] { ("1102EE:Fallout4.esm", "000A01:Fallout4.esm"), ("000F00:Fallout4.esm", "000A02:Fallout4.esm") }, RecordRows.LinkedRefs(reader, "000800:Fallout4.esm").ToArray());
    }

    [Fact]
    public void A_placed_object_reads_the_REFR_rows_where_the_keyword_row_is_named_differently()
    {
        var reader = Reader("REFR", "REFR\\LinkedKeyword", "REFR\\LinkedReference", ["1102EE:Fallout4.esm"], ["000A01:Fallout4.esm"]);
        Assert.Equal(new[] { ("1102EE:Fallout4.esm", "000A01:Fallout4.esm") }, RecordRows.LinkedRefs(reader, "000800:Fallout4.esm").ToArray());
    }

    [Fact]
    public void A_keyword_only_entry_is_dropped_and_the_pairs_around_it_keep_their_index()
    {
        var reader = Reader("ACHR", "ACHR\\LinkedReferenceKeyword", "ACHR\\LinkedReference",
            ["1102EE:Fallout4.esm", "1102EF:Fallout4.esm", "1102FD:Fallout4.esm"], ["000A01:Fallout4.esm", "", "000A03:Fallout4.esm"]);
        Assert.Equal(["1102EE:Fallout4.esm", "1102FD:Fallout4.esm"], RecordRows.LinkedRefs(reader, "000800:Fallout4.esm").Select(link => link.Keyword));
        Assert.Equal(["000A01:Fallout4.esm", "000A03:Fallout4.esm"], RecordRows.LinkedRefs(reader, "000800:Fallout4.esm").Select(link => link.Reference));
    }

    [Fact]
    public void A_null_keyword_link_is_dropped()
    {
        var reader = Reader("ACHR", "ACHR\\LinkedReferenceKeyword", "ACHR\\LinkedReference", ["000000:Fallout4.esm"], ["000A01:Fallout4.esm"]);
        Assert.Empty(RecordRows.LinkedRefs(reader, "000800:Fallout4.esm"));
    }

    [Fact]
    public void Lists_of_different_length_or_another_signature_or_a_missing_record_give_no_links()
    {
        var uneven = Reader("ACHR", "ACHR\\LinkedReferenceKeyword", "ACHR\\LinkedReference", ["1102EE:Fallout4.esm"], []);
        Assert.Empty(RecordRows.LinkedRefs(uneven, "000800:Fallout4.esm"));
        var other = Reader("NPC_", "ACHR\\LinkedReferenceKeyword", "ACHR\\LinkedReference", ["1102EE:Fallout4.esm"], ["000A01:Fallout4.esm"]);
        Assert.Empty(RecordRows.LinkedRefs(other, "000800:Fallout4.esm"));
        Assert.Empty(RecordRows.LinkedRefs(new FakeRecordReader(), "000800:Fallout4.esm"));
    }

    [Fact]
    public void Default_links_are_the_null_keyword_entries_with_a_reference_in_link_order()
    {
        var reader = Reader("REFR", "REFR\\LinkedKeyword", "REFR\\LinkedReference",
            ["000000:Fallout4.esm", "1102EE:Fallout4.esm", "", "1102EF:Fallout4.esm", "000000:Fallout4.esm"],
            ["000A01:Fallout4.esm", "000A02:Fallout4.esm", "000A03:Fallout4.esm", "", ""]);
        Assert.Equal(["000A01:Fallout4.esm", "000A03:Fallout4.esm"], RecordRows.DefaultLinkedRefs(reader, "000800:Fallout4.esm"));
        Assert.Equal(new[] { ("1102EE:Fallout4.esm", "000A02:Fallout4.esm") }, RecordRows.LinkedRefs(reader, "000800:Fallout4.esm").ToArray());
    }

    [Fact]
    public void Default_links_are_empty_for_uneven_lists_another_signature_or_a_missing_record()
    {
        var uneven = Reader("REFR", "REFR\\LinkedKeyword", "REFR\\LinkedReference", ["000000:Fallout4.esm"], []);
        Assert.Empty(RecordRows.DefaultLinkedRefs(uneven, "000800:Fallout4.esm"));
        var other = Reader("NPC_", "REFR\\LinkedKeyword", "REFR\\LinkedReference", ["000000:Fallout4.esm"], ["000A01:Fallout4.esm"]);
        Assert.Empty(RecordRows.DefaultLinkedRefs(other, "000800:Fallout4.esm"));
        Assert.Empty(RecordRows.DefaultLinkedRefs(new FakeRecordReader(), "000800:Fallout4.esm"));
    }

    [Fact]
    public void An_actor_reads_its_default_links_from_the_ACHR_rows_as_the_complement_of_its_pairs()
    {
        var reader = Reader("ACHR", "ACHR\\LinkedReferenceKeyword", "ACHR\\LinkedReference",
            ["000000:Fallout4.esm", "1102EE:Fallout4.esm", ""],
            ["000A01:Fallout4.esm", "000A02:Fallout4.esm", "000A03:Fallout4.esm"]);
        Assert.Equal(["000A01:Fallout4.esm", "000A03:Fallout4.esm"], RecordRows.DefaultLinkedRefs(reader, "000800:Fallout4.esm"));
        Assert.Equal(["000A02:Fallout4.esm"], RecordRows.LinkedRefs(reader, "000800:Fallout4.esm").Select(link => link.Reference));
    }

    [Fact]
    public void A_default_link_with_a_zero_local_or_unparsable_reference_is_dropped()
    {
        var reader = Reader("REFR", "REFR\\LinkedKeyword", "REFR\\LinkedReference",
            ["000000:Fallout4.esm", "", "1102EE:Fallout4.esm"],
            ["000000:Fallout4.esm", "not-a-form", "000A01:Fallout4.esm"]);
        Assert.Empty(RecordRows.DefaultLinkedRefs(reader, "000800:Fallout4.esm"));
    }

    [Fact]
    public void A_keyworded_entry_is_never_a_default_link_even_with_an_unparsable_reference()
    {
        var reader = Reader("REFR", "REFR\\LinkedKeyword", "REFR\\LinkedReference",
            ["1102EE:Fallout4.esm"], ["not-a-form"]);
        Assert.Empty(RecordRows.DefaultLinkedRefs(reader, "000800:Fallout4.esm"));
        Assert.Empty(RecordRows.LinkedRefs(reader, "000800:Fallout4.esm"));
    }

    [Fact]
    public void Default_links_keep_link_order_across_plugins()
    {
        var reader = Reader("REFR", "REFR\\LinkedKeyword", "REFR\\LinkedReference",
            ["000000:Fallout4.esm", "1102EE:Fallout4.esm", "000000:Fallout4.esm"],
            ["000A01:Fallout4.esm", "000A02:Fallout4.esm", "000a01:a.esp"]);
        Assert.Equal(["000A01:Fallout4.esm", "000A01:a.esp"], RecordRows.DefaultLinkedRefs(reader, "000800:Fallout4.esm"));
    }

    [Fact]
    public void A_record_without_the_two_columns_gives_no_default_links()
    {
        var reader = new FakeRecordReader();
        reader.Add("000800:Fallout4.esm", "REFR");
        Assert.Empty(RecordRows.DefaultLinkedRefs(reader, "000800:Fallout4.esm"));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;


public class BarterFormulaTests
{
    const string Caps = "00000f:fo4.esm";
    const string Gun = "000100:a.esm";
    const string Tea = "000101:a.esm";
    const string Chest = "000900:a.esm";

    static readonly BarterSettings Esm = new(Max: 3, Min: 2, BuyMax: 1.2f, SellMax: 0.8f);

    static void Near(float expected, float actual) => Assert.InRange(actual, expected - 1e-5f, expected + 1e-5f);

    [Theory]
    [InlineData(0f, 3f, 1f / 3f)]
    [InlineData(5f, 2.5f, 0.4f)]
    [InlineData(10f, 2f, 0.5f)]
    public void The_multiplier_interpolates_from_max_to_min_with_charisma_and_the_sell_side_is_the_inverse(float charisma, float buy, float sell)
    {
        Near(buy, BarterFormula.Multiplier(Esm, charisma, false));
        Near(sell, BarterFormula.Multiplier(Esm, charisma, true));
    }

    [Fact]
    public void Buying_never_costs_less_than_the_value_and_is_floored_at_the_buy_setting()
    {
        Near(1.2f, BarterFormula.Multiplier(new BarterSettings(0.5f, 0.5f, 1.2f, 0.95f, BuyMin: 1.0f), 5, false));
        Near(1.5f, BarterFormula.Multiplier(new BarterSettings(1.1f, 1.1f, 1.5f, 0.95f, BuyMin: 1.05f), 5, false));
        Near(1.2f, BarterFormula.Multiplier(new BarterSettings(1.1f, 1.1f, 1.2f, 0.95f, BuyMin: 1.05f), 5, false));
        Near(3f, BarterFormula.Multiplier(new BarterSettings(3f, 3f, 1.2f, 0.8f, BuyMin: 1.05f), 0, false));
    }

    [Fact]
    public void Selling_is_capped_at_the_sell_setting()
    {
        Near(0.5f, BarterFormula.Multiplier(new BarterSettings(1.25f, 1.25f, 1.05f, 0.5f), 5, true));
        Near(0.8f, BarterFormula.Multiplier(new BarterSettings(1.25f, 1.25f, 1.05f, 0.95f), 5, true));
    }

    [Theory]
    [InlineData(0.5f)]
    [InlineData(0f)]
    [InlineData(-2f)]
    public void A_sell_inverse_outside_zero_to_one_resets_to_one_before_the_cap(float margin)
    {
        var settings = new BarterSettings(margin, margin, 1.05f, 2f);

        Near(1f, BarterFormula.Multiplier(settings, 5, true));
        Near(0.95f, BarterFormula.Multiplier(settings with { SellMax = 0.95f }, 5, true));
    }

    [Fact]
    public void Read_takes_the_four_settings_from_the_GMST_records_and_defaults_the_rest()
    {
        var reader = new FakeRecordReader();
        Gmst(reader, "000001:fo4.esm", "fBarterMax", "3.5");
        Gmst(reader, "000002:fo4.esm", "fBarterMin", "2");
        Gmst(reader, "000003:fo4.esm", "fBarterBuyMax", "1.2");
        Gmst(reader, "000004:fo4.esm", "fBarterSellMax", "not a number");

        Assert.Equal(new BarterSettings(3.5f, 2f, 1.2f, 0.8f), BarterSettings.Read(reader));
        Assert.Equal(new BarterSettings(3.5f, 2f, 1.2f, 0.8f, BuyMin: 1.05f), BarterSettings.Read(new FakeRecordReader()));
    }

    static void Gmst(FakeRecordReader reader, string id, string editorId, string value) =>
        reader.Add(id, "GMST", editorId).Scalars[PickpocketSettings.FloatPath] = value;

    [Fact]
    public void The_player_side_sells_and_the_vendor_side_buys_and_an_unknown_charisma_keeps_one_to_one()
    {
        var prices = BarterPricing.For(Esm, 10);

        Assert.Equal(0.5, prices(BarterSide.Player), 4);
        Assert.Equal(2.0, prices(BarterSide.Vendor), 4);
        Assert.Equal(1.0, BarterPricing.For(Esm, null)(BarterSide.Vendor));
        Assert.Equal(1.0, BarterPricing.For(Esm, float.NaN)(BarterSide.Player));
        Assert.Equal(1.0, BarterPricing.For(Esm, float.PositiveInfinity)(BarterSide.Player));
    }

    sealed class Actors : IActorRecords
    {
        public ActorSetup? Read(string refKey, string baseKey) => new("Vic", true, []);
    }

    sealed class Chests : IContainerRecords
    {
        public ContainerSetup? Read(string refKey, string baseKey) => new("Chest", false, false, [new(Gun, 2), new(Caps, 100)]);
    }

    sealed class Items : IItemRecords
    {
        public ItemRecord? Find(string id) => id switch
        {
            Gun => new ItemRecord(id, "WEAP", "Gun", 30, 1),
            Tea => new ItemRecord(id, "ALCH", "Tea", 5, 0.1),
            _ => null,
        };
    }

    [Fact]
    public void A_vendor_trade_prices_both_directions_by_the_formula_and_moves_the_net_caps()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        player.Replace([new InventoryStack(Caps, 100), new InventoryStack(Tea, 4)]);
        var inventory = ActorInventory.OpenVendor("npc1", "base", new VendorStock(Chest, "chestbase", new Actors(), new Chests()), ledger, new TradeParty(player, Caps, BarterPricing.For(Esm, 10)), out var refusal)!;
        var rules = new RecordBarterRules(inventory, new Items());

        Assert.Equal(string.Empty, refusal);
        Assert.Equal(60, rules.UnitPrice(BarterSide.Vendor, Gun));
        Assert.Equal(3, rules.UnitPrice(BarterSide.Player, Tea));

        var basket = new BarterLine[] { new(BarterSide.Vendor, Gun, 1), new(BarterSide.Player, Tea, 4) };
        Assert.Equal(-48, rules.Quote(basket).PlayerNet);
        Assert.True(rules.Commit(basket).Ok);

        Assert.Equal(52, player.CountOf(Caps));
        Assert.Equal(1, player.CountOf(Gun));
        Assert.Equal(0, player.CountOf(Tea));
        Assert.Equal(148, ledger.Find(Chest)!.CountOf(Caps));
        Assert.Equal(4, ledger.Find(Chest)!.CountOf(Tea));
    }

    [Theory]
    [InlineData("Invest %u caps?", true)]
    [InlineData("", false)]
    public void The_invest_prompt_fills_the_amount_into_the_setting_text_and_is_empty_without_it(string template, bool shown)
    {
        var player = new PlayerItems();
        player.Replace([new InventoryStack(Caps, 100)]);
        var inventory = ActorInventory.OpenVendor("npc1", "base", new VendorStock(Chest, "chestbase", new Actors(), new Chests()), new ContainerLedger(), new TradeParty(player, Caps, BarterPricing.For(Esm, 10)), out _)!;
        var rules = new RecordBarterRules(inventory, new Items(), investPrompt: () => template);

        Assert.Equal(shown ? "Invest " + rules.InvestAmount + " caps?" : string.Empty, rules.InvestPrompt);
    }

    [Fact]
    public void A_dearer_buy_price_is_refused_when_the_player_cannot_cover_it()
    {
        var player = new PlayerItems();
        player.Replace([new InventoryStack(Caps, 35)]);
        var inventory = ActorInventory.OpenVendor("npc1", "base", new VendorStock(Chest, "chestbase", new Actors(), new Chests()), new ContainerLedger(), new TradeParty(player, Caps, BarterPricing.For(Esm, 10)), out _)!;
        var rules = new RecordBarterRules(inventory, new Items());

        Assert.False(rules.Quote([new(BarterSide.Vendor, Gun, 1)]).CanCommit);
        Assert.False(rules.Commit([new(BarterSide.Vendor, Gun, 1)]).Ok);
        Assert.Equal(35, player.CountOf(Caps));
    }
}

public class TradeCategoryAndWeightWarningTests
{
    sealed class CategoryContainerRules : IContainerRules
    {
        public int Revision { get; set; }
        public ContainerMode Mode => ContainerMode.Loot;
        public string Title => "Footlocker";
        public string PlayerListHeader => "MY INVENTORY";
        public double CarryLimit { get; set; } = 200;
        public IReadOnlyList<ContainerStack> ContainerStacks { get; set; } = AllCategoryContainerStacks();
        public IReadOnlyList<ContainerStack> PlayerStacks { get; set; } =
        [
            new ContainerStack("p_weap", "10mm Pistol", 1, 3.5, 50) { Category = TradeCategory.Weapons },
            new ContainerStack("p_aid", "Stimpak", 2, 0.1, 48) { Category = TradeCategory.Aid },
            new ContainerStack("p_ammo", "10mm Round", 24, 0, 2) { Category = TradeCategory.Ammo },
        ];
        public string Refusal(ContainerSide side, string itemId, int count) => string.Empty;
        public int Chance(ContainerSide side, string itemId) => 0;
        public ContainerTransferResult Transfer(ContainerSide side, string itemId, int count) => new(TransferStatus.Done);
    }

    sealed class CategoryBarterRules : IBarterRules
    {
        public int Revision { get; set; }
        public string VendorName => "Arturo";
        public string PlayerListHeader => "PLAYER";
        public string VendorListHeader => "ARTURO";
        public int PlayerCaps => 250;
        public int VendorCaps => 500;
        public double PlayerWeight { get; set; } = 110;
        public double CarryLimit { get; set; } = 200;
        public IReadOnlyList<BarterStack> PlayerStacks { get; set; } = AllCategoryBarterStacks();
        public IReadOnlyList<BarterStack> VendorStacks { get; set; } =
        [
            new BarterStack("v_weap", "Laser Musket", 1) { Category = TradeCategory.Weapons },
            new BarterStack("v_ammo", "Fusion Cell", 12) { Category = TradeCategory.Ammo },
        ];
        public bool CanInvest => false;
        public int InvestAmount => 500;
        public int UnitPrice(BarterSide side, string itemId) => 10;
        public string Refusal(BarterSide side, string itemId) => string.Empty;
        public BarterQuote Quote(IReadOnlyList<BarterLine> basket) => new(0, true);
        public ActionResult Commit(IReadOnlyList<BarterLine> basket) => new(true);
        public ActionResult Invest() => new(false);
    }

    static ContainerStack[] AllCategoryContainerStacks() =>
    [
        new ContainerStack("c_weap", "Pipe Rifle", 1, 4, 40) { Category = TradeCategory.Weapons },
        new ContainerStack("c_armo", "Leather Chest", 1, 5, 25) { Category = TradeCategory.Apparel },
        new ContainerStack("c_aid", "Purified Water", 3, 0.5, 20) { Category = TradeCategory.Aid },
        new ContainerStack("c_misc", "Bobby Pin", 4, 0, 1) { Category = TradeCategory.Misc },
        new ContainerStack("c_junk", "Desk Fan", 1, 3, 4) { Category = TradeCategory.Junk },
        new ContainerStack("c_mods", "Long Barrel", 1, 1, 15) { Category = TradeCategory.Mods },
        new ContainerStack("c_ammo", ".38 Round", 18, 0, 1) { Category = TradeCategory.Ammo },
    ];

    static BarterStack[] AllCategoryBarterStacks() =>
    [
        new BarterStack("b_weap", "Pipe Rifle", 1) { Category = TradeCategory.Weapons },
        new BarterStack("b_armo", "Leather Chest", 1) { Category = TradeCategory.Apparel },
        new BarterStack("b_aid", "Purified Water", 3) { Category = TradeCategory.Aid },
        new BarterStack("b_misc", "Bobby Pin", 4) { Category = TradeCategory.Misc },
        new BarterStack("b_junk", "Desk Fan", 1) { Category = TradeCategory.Junk },
        new BarterStack("b_mods", "Long Barrel", 1) { Category = TradeCategory.Mods },
        new BarterStack("b_ammo", ".38 Round", 18) { Category = TradeCategory.Ammo },
    ];

    [Fact]
    public void Trade_categories_wrap_across_all_eight_filters_and_map_signatures()
    {
        var category = TradeCategory.All;
        var visited = new List<TradeCategory>();
        for (var i = 0; i < TradeCategories.Count; i++)
        {
            visited.Add(category);
            category = TradeCategories.Step(category, 1);
        }

        Assert.Equal(
            [
                TradeCategory.All,
                TradeCategory.Weapons,
                TradeCategory.Apparel,
                TradeCategory.Aid,
                TradeCategory.Misc,
                TradeCategory.Junk,
                TradeCategory.Mods,
                TradeCategory.Ammo,
            ],
            visited);
        Assert.Equal(TradeCategory.All, category);
        Assert.Equal(TradeCategory.Ammo, TradeCategories.Step(TradeCategory.All, -1));
        Assert.Equal(TradeCategory.Weapons, TradeCategories.FromSignature("WEAP"));
        Assert.Equal(TradeCategory.Apparel, TradeCategories.FromSignature("ARMO"));
        Assert.Equal(TradeCategory.Aid, TradeCategories.FromSignature("ALCH"));
        Assert.Equal(TradeCategory.Ammo, TradeCategories.FromSignature("AMMO"));
        Assert.Equal(TradeCategory.Junk, TradeCategories.FromItemCategory("Junk"));
        Assert.Equal(TradeCategory.Mods, TradeCategories.FromItemCategory("Mods"));
    }

    [Fact]
    public void Container_category_cycling_filters_all_categories_clamps_selection_and_updates_headers()
    {
        var rules = new CategoryContainerRules();
        var ctrl = new ContainerController(rules);
        var words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$InventoryCategoryWeapons\tWeapons\n$InventoryCategoryAmmo\tAmmo"));

        Assert.Equal(7, ctrl.Rows.RowCount);
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Down);
        Assert.Equal(3, ctrl.Rows.SelectedIndex);

        var expectedByCategory = new (TradeCategory Category, string ExpectedId, string ExpectedHeader)[]
        {
            (TradeCategory.Weapons, "c_weap", "WEAPONS"),
            (TradeCategory.Apparel, "c_armo", "APPAREL"),
            (TradeCategory.Aid, "c_aid", "AID"),
            (TradeCategory.Misc, "c_misc", "MISC"),
            (TradeCategory.Junk, "c_junk", "JUNK"),
            (TradeCategory.Mods, "c_mods", "MODS"),
            (TradeCategory.Ammo, "c_ammo", "AMMO"),
        };

        foreach (var (expectedCategory, expectedId, expectedHeader) in expectedByCategory)
        {
            ctrl.Handle(MenuInputAction.TabNext);
            Assert.Equal(expectedCategory, ctrl.ActiveCategory);
            Assert.Equal(0, ctrl.Rows.SelectedIndex);
            Assert.Equal(1, ctrl.Rows.RowCount);
            var row = ctrl.Rows.Selected!;
            Assert.Equal(expectedId, row.Id);
            var art = ContainerArt.Build(ctrl, translations: words);
            Assert.Equal(expectedHeader, art.Text[ContainerArt.M + "ContainerInventory_mc/ContainerListHeader/textField"]);
            Assert.Equal("MY INVENTORY", art.Text[ContainerArt.M + "PlayerInventory_mc/PlayerListHeader/textField"]);
        }

        ctrl.Handle(MenuInputAction.TabNext);
        Assert.Equal(TradeCategory.All, ctrl.ActiveCategory);
        Assert.Equal(7, ctrl.Rows.RowCount);
        Assert.Equal("FOOTLOCKER", ContainerArt.Build(ctrl, translations: words).Text[ContainerArt.M + "ContainerInventory_mc/ContainerListHeader/textField"]);

        ctrl.Handle(MenuInputAction.Right);
        Assert.Equal(ContainerSide.Player, ctrl.Side);
        ctrl.SetCategory(ContainerSide.Player, TradeCategory.Junk);
        Assert.Equal(ContainerSide.Player, ctrl.Side);
        Assert.Equal(0, ctrl.Rows.RowCount);
        Assert.Null(ctrl.Rows.Selected);
        Assert.Equal(-1, ctrl.Rows.SelectedIndex);
        Assert.Equal("JUNK", ContainerArt.Build(ctrl, translations: words).Text[ContainerArt.M + "PlayerInventory_mc/PlayerListHeader/textField"]);
    }

    [Fact]
    public void Barter_category_cycling_filters_all_categories_clamps_selection_and_updates_headers()
    {
        var rules = new CategoryBarterRules();
        var ctrl = new BarterController(rules);
        var words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$InventoryCategoryWeapons\tWeapons\n$InventoryCategoryAid\tAid"));

        Assert.Equal(7, ctrl.Rows.RowCount);
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Down);
        Assert.Equal(3, ctrl.Rows.SelectedIndex);

        var expectedByCategory = new (TradeCategory Category, string ExpectedId, string ExpectedHeader)[]
        {
            (TradeCategory.Weapons, "b_weap", "WEAPONS"),
            (TradeCategory.Apparel, "b_armo", "APPAREL"),
            (TradeCategory.Aid, "b_aid", "AID"),
            (TradeCategory.Misc, "b_misc", "MISC"),
            (TradeCategory.Junk, "b_junk", "JUNK"),
            (TradeCategory.Mods, "b_mods", "MODS"),
            (TradeCategory.Ammo, "b_ammo", "AMMO"),
        };

        foreach (var (expectedCategory, expectedId, expectedHeader) in expectedByCategory)
        {
            ctrl.Handle(MenuInputAction.SwitchView);
            Assert.Equal(expectedCategory, ctrl.ActiveCategory);
            Assert.Equal(0, ctrl.Rows.SelectedIndex);
            Assert.Equal(1, ctrl.Rows.RowCount);
            var row = ctrl.Rows.Selected!;
            Assert.Equal(expectedId, row.Id);
            var art = BarterArt.Build(ctrl, rules, translations: words);
            Assert.Equal(expectedHeader, art.Text["FilterHolder_mc/Menu_mc/PlayerInventory_mc/PlayerListHeader/textField"]);
            Assert.Equal("ARTURO", art.Text["FilterHolder_mc/Menu_mc/ContainerInventory_mc/ContainerListHeader/textField"]);
            Assert.Single(art.Lists[BarterArt.PlayerAnchor]);
        }

        ctrl.Handle(MenuInputAction.SwitchView);
        Assert.Equal(TradeCategory.All, ctrl.ActiveCategory);
        Assert.Equal(7, ctrl.Rows.RowCount);
        Assert.Equal("PLAYER", BarterArt.Build(ctrl, rules, translations: words).Text["FilterHolder_mc/Menu_mc/PlayerInventory_mc/PlayerListHeader/textField"]);

        ctrl.Handle(MenuInputAction.Right);
        ctrl.SetCategory(BarterSide.Vendor, TradeCategory.Aid);
        Assert.Equal(0, ctrl.Rows.RowCount);
        Assert.Null(ctrl.Rows.Selected);
        Assert.Equal(-1, ctrl.Rows.SelectedIndex);
        Assert.Empty(BarterArt.Build(ctrl, rules, translations: words).Lists[BarterArt.VendorAnchor]);
    }

    [Fact]
    public void Container_and_barter_weight_field_tints_warning_red_only_when_over_encumbered()
    {
        const string weightPath = "FilterHolder_mc/Menu_mc/PlayerInventory_mc/PlayerWeight_tf";
        var containerRules = new CategoryContainerRules
        {
            CarryLimit = 200,
            PlayerStacks = [new ContainerStack("p_heavy", "Minigun", 1, 180, 300) { Category = TradeCategory.Weapons }],
        };
        var containerCtrl = new ContainerController(containerRules);
        Assert.DoesNotContain(weightPath, ContainerArt.Build(containerCtrl).SpeechTint.Keys);

        containerRules.PlayerStacks = [new ContainerStack("p_heavy", "Minigun", 1, 205, 300) { Category = TradeCategory.Weapons }];
        containerRules.Revision++;
        containerCtrl.Tick(0.1);
        Assert.Equal(TradeMenuArt.OverEncumberedRgb, ContainerArt.Build(containerCtrl).SpeechTint[weightPath]);

        containerRules.PlayerStacks = [new ContainerStack("p_heavy", "Minigun", 1, 200, 300) { Category = TradeCategory.Weapons }];
        containerRules.Revision++;
        containerCtrl.Tick(0.1);
        Assert.DoesNotContain(weightPath, ContainerArt.Build(containerCtrl).SpeechTint.Keys);

        var barterRules = new CategoryBarterRules { PlayerWeight = 150, CarryLimit = 200 };
        var barterCtrl = new BarterController(barterRules);
        Assert.DoesNotContain(weightPath, BarterArt.Build(barterCtrl, barterRules).SpeechTint.Keys);

        barterRules.PlayerWeight = 210;
        barterRules.Revision++;
        barterCtrl.Tick(0.1);
        Assert.Equal(TradeMenuArt.OverEncumberedRgb, BarterArt.Build(barterCtrl, barterRules).SpeechTint[weightPath]);

        barterRules.PlayerWeight = 199;
        barterRules.Revision++;
        barterCtrl.Tick(0.1);
        Assert.DoesNotContain(weightPath, BarterArt.Build(barterCtrl, barterRules).SpeechTint.Keys);
    }

    [Fact]
    public void Record_items_classify_junk_and_loose_mods_for_container_and_barter_rules()
    {
        var reader = new FakeRecordReader();
        var fan = reader.Add("000010:a.esm", "MISC", "DeskFan", "Desk Fan");
        fan.Lists["MISC\\ComponentObject"] = ["000099:a.esm"];
        fan.Lists["MISC\\ComponentCount"] = ["2"];
        reader.Add("000011:a.esm", "MISC", "LongBarrel", "Long Barrel");
        reader.Add("000012:a.esm", "MISC", "BobbyPin", "Bobby Pin");
        reader.Add("000020:a.esm", "OMOD", "ModLongBarrel").Scalars["OMOD\\LooseMod"] = "000011:a.esm";

        var items = new RecordItems(reader);
        Assert.Equal(TradeCategory.Junk, TradeCategories.FromItemCategory(items.CategoryOf(items.Find("000010:a.esm")!)));
        Assert.Equal(TradeCategory.Mods, TradeCategories.FromItemCategory(items.CategoryOf(items.Find("000011:a.esm")!)));
        Assert.Equal(TradeCategory.Misc, TradeCategories.FromItemCategory(items.CategoryOf(items.Find("000012:a.esm")!)));
    }

    [Fact]
    public void Barter_keyboard_override_cycles_categories_and_container_take_all_ignores_empty_filter()
    {
        var changes = new MenuInputMapper { KeyOverrides = BarterArt.KeyOverrides }.Map(MenuInputEvent.FromKey(MenuKey.S, true));
        Assert.Equal(MenuInputAction.SwitchView, Assert.Single(changes).Action);
        var containerPrev = new MenuInputMapper { KeyOverrides = ContainerArt.KeyOverrides }.Map(MenuInputEvent.FromKey(MenuKey.Q, true));
        var containerNext = new MenuInputMapper { KeyOverrides = ContainerArt.KeyOverrides }.Map(MenuInputEvent.FromKey(MenuKey.T, true));
        Assert.Equal(MenuInputAction.TabPrev, Assert.Single(containerPrev).Action);
        Assert.Equal(MenuInputAction.TabNext, Assert.Single(containerNext).Action);

        var barterRules = new CategoryBarterRules();
        var barter = new BarterController(barterRules);
        barter.Handle(MenuInputAction.Sort);
        Assert.Equal(TradeCategory.Weapons, barter.ActiveCategory);

        var containerRules = new CategoryContainerRules
        {
            ContainerStacks = [new ContainerStack("c_weap", "Pipe Rifle", 1, 4, 40) { Category = TradeCategory.Weapons }],
            PlayerStacks = [new ContainerStack("p_aid", "Stimpak", 2, 0.1, 48) { Category = TradeCategory.Aid }],
        };
        var container = new ContainerController(containerRules);
        container.SetCategory(ContainerSide.Container, TradeCategory.Junk);
        Assert.Contains(container.Hints, h => h.Action == MenuInputAction.Favourite);

        var tookAll = false;
        container.TookAll += () => tookAll = true;
        container.Handle(MenuInputAction.Favourite);
        Assert.True(tookAll);

        var handoffRules = new CategoryContainerRules
        {
            ContainerStacks = [new ContainerStack("c_weap", "Pipe Rifle", 1, 4, 40) { Category = TradeCategory.Weapons }],
            PlayerStacks = [new ContainerStack("p_aid", "Stimpak", 2, 0.1, 48) { Category = TradeCategory.Aid }],
        };
        var handoff = new ContainerController(handoffRules);
        handoff.SetCategory(ContainerSide.Player, TradeCategory.Junk);
        handoffRules.ContainerStacks = [];
        handoffRules.Revision++;
        handoff.Tick(0.1);
        Assert.Equal(ContainerSide.Container, handoff.Side);
    }
}

}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;


internal sealed class StubActorRecords(Func<string, string, ActorSetup?> read) : IActorRecords
{
    public ActorSetup? Read(string refKey, string baseKey) => read(refKey, baseKey);
}

internal sealed class StubItemRecords(Func<string, ItemRecord?> find) : IItemRecords
{
    public ItemRecord? Find(string id) => find(id);
}

internal sealed class StubContainerRecords(Func<string, string, ContainerSetup?> read) : IContainerRecords
{
    public int Reads { get; private set; }

    public ContainerSetup? Read(string refKey, string baseKey)
    {
        Reads++;
        return read(refKey, baseKey);
    }
}

internal sealed class StubWitnessSource(params WitnessCandidate[] candidates) : IWitnessSource
{
    public int Calls { get; private set; }
    public bool Throw { get; init; }

    public IReadOnlyList<WitnessCandidate> Candidates()
    {
        Calls++;
        return Throw ? throw new InvalidOperationException() : candidates;
    }
}

internal sealed class StubCrimeFacts(
    IEnumerable<string> factions, int value = 10, double? multiplier = 1, int? pickpocketGold = null,
    bool ignoresPickpocket = false, CrimeSettings? settings = null, bool throwAll = false, bool throwSettings = false,
    bool? tracksCrime = null, CrimeFactionValues? factionValues = null, int? escapeGold = null, bool attackOnSight = false,
    string? ignoresStealing = null) : ICrimeFacts
{
    readonly HashSet<string> _factions = new(factions, StringComparer.OrdinalIgnoreCase);
    public string? FactionOf(string owner) => throwAll ? throw new InvalidOperationException() : (_factions.Contains(owner) ? owner : null);
    public int ValueOf(string item) => throwAll ? throw new InvalidOperationException() : value;
    public double? StealMultiplier => throwAll ? throw new InvalidOperationException() : multiplier;
    public CrimeSettings? Settings => throwSettings ? throw new InvalidOperationException() : settings;
    public int? PickpocketCrimeGold(string faction) => pickpocketGold;
    public bool FactionDismisses(string faction, CrimeKind kind, string victim) =>
        (ignoresPickpocket && kind == CrimeKind.Pickpocket) || (kind == CrimeKind.Theft && faction == ignoresStealing);
    public bool? TracksCrime(string faction) => tracksCrime;
    public CrimeFactionValues? FactionValues(string faction) => factionValues;
    public int? EscapeCrimeGold(string faction) => escapeGold;
    public bool AttackOnSight(string faction) => attackOnSight;
}
}

