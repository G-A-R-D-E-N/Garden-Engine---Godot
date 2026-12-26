using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PlayerMoveReportTests
{
    const string Gun = "000100:a.esm";
    const string Caps = "00000f:fo4.esm";

    sealed class Actors(bool alive) : IActorRecords
    {
        public ActorSetup? Read(string refKey, string baseKey) => new("Vic", alive, [new(Gun, 2), new(Caps, 7)]);
    }

    sealed class Items : IItemRecords
    {
        public ItemRecord? Find(string id) => new(id, "WEAP", "Item " + id, 30, 1.5);
    }

    [Fact]
    public void The_container_menu_reports_only_the_moves_that_happened()
    {
        var moves = new List<(ContainerSide, string, int)>();
        var inventory = ActorInventory.Open("npc1", "base", new Actors(false), new ContainerLedger(), new TradeParty(new PlayerItems(), Caps, _ => 1), out _)!;
        var rules = new RecordContainerRules(inventory, new Items(), moved: (from, id, count) => moves.Add((from, id, count)));

        rules.Transfer(ContainerSide.Container, Gun, 5);
        rules.Transfer(ContainerSide.Container, Gun, 2);

        Assert.Equal(new[] { (ContainerSide.Container, Gun, 2) }, moves);
    }

    [Fact]
    public void A_trade_reports_each_line_and_the_caps_paid()
    {
        var moves = new List<(ContainerSide, string, int)>();
        var player = new PlayerItems();
        player.Add(Caps, 30);
        var vendor = ActorInventory.Open("npc1", "base", new Actors(true), new ContainerLedger(), new TradeParty(player, Caps, _ => 1), out _)!;
        vendor.Traded = (from, id, count) => moves.Add((from, id, count));

        Assert.True(vendor.Commit([new BarterLine(BarterSide.Vendor, Gun, 1)], -20).Ok);

        Assert.Equal(new[] { (ContainerSide.Container, Gun, 1), (ContainerSide.Player, Caps, 20) }, moves);
    }

    [Fact]
    public void Only_exposure_and_noted_doses_count_as_radiation_damage()
    {
        var vitals = new PlayerVitals(100, 100, 50, 50);

        vitals.AddRads(5);
        Assert.Equal((false, false), vitals.TakeRadiation());
        vitals.AddRads(5, exposure: true);
        vitals.NoteRadiation(ingested: true);
        Assert.Equal((true, true), vitals.TakeRadiation());
        Assert.Equal((false, false), vitals.TakeRadiation());
    }
}
