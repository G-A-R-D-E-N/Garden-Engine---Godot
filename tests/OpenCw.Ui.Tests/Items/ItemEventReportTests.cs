using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public class ItemEventReportTests
{
    const string Player = "000014:Fallout4.esm", Crate = "0000AA:Test.esm", Loose = "0000BB:Test.esm";
    const string Ammo = "000001:Test.esm", Junk = "000002:Test.esm", Part = "000003:Test.esm";

    static (PlayerItems Items, List<(string Id, int Change)> Reports) Watched()
    {
        var items = new PlayerItems();
        var reports = new List<(string, int)>();
        items.Reported = (id, change) => reports.Add((id, change));
        return (items, reports);
    }

    [Fact]
    public void AMoveRaisesRemovedOnTheGiverBeforeAddedOnTheReceiver()
    {
        var events = new ReferenceItemEvents(new EventRegistrations());

        events.ItemMoved(Crate, Player, Junk, 2);

        var queued = events.Queued;
        Assert.Equal(new[] { ReferenceItemEvents.Removed, ReferenceItemEvents.Added }, queued.Select(e => e.Name));
        Assert.Equal(new[] { Crate, Player }, queued.Select(e => e.Owner));
        Assert.All(queued, e => Assert.Equal(2, e.Arguments[1].Integer));
    }

    [Fact]
    public void AWorldPickupHasNoSourceContainer()
    {
        var events = new ReferenceItemEvents(new EventRegistrations());

        events.ItemMoved(Loose, Player, Junk, 1, Loose);

        var added = Assert.Single(events.Queued);
        Assert.Equal(ReferenceItemEvents.Added, added.Name);
        Assert.Equal(PapyrusValue.None, added.Arguments[3]);
        Assert.NotEqual(PapyrusValue.None, added.Arguments[2]);
    }

    [Fact]
    public void ReportingTellsOnlyTheCountsAnActionChanged()
    {
        var (items, reports) = Watched();
        items.Add(Junk, 2);
        items.Add(Ammo, 5);

        var result = items.Reporting(() =>
        {
            items.Remove(Junk, 2);
            items.Add(Part, 3);
            return true;
        });

        Assert.True(result);
        Assert.Equal(new[] { (Junk, -2), (Part, 3) }, reports);
    }

    [Fact]
    public void AFiredRoundIsReportedAndAReloadIsNot()
    {
        var (items, reports) = Watched();
        items.Add(Ammo, 20);
        var weapons = new WeaponController(items);
        var gun = new WeaponInfo(new WeaponCore(9, Ammo, 6, 20, 0, 3000, 1), new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(5, 0, 0)), new WeaponLinks(null, null, null));
        Assert.True(weapons.Equip("W1", gun, 0));
        weapons.Draw();

        Assert.True(weapons.TryRefillClip());
        Assert.Empty(reports);
        Assert.True(weapons.TryConsumeRound());
        Assert.Equal(new[] { (Ammo, -1) }, reports);
    }

    [Fact]
    public void ABrokenPinIsReported()
    {
        var (items, reports) = Watched();
        items.Add(Junk, 1);
        var pins = new PlayerPinStock(items, Junk);

        Assert.True(pins.Take());
        Assert.False(pins.Take());
        Assert.Equal(new[] { (Junk, -1) }, reports);
    }
}
