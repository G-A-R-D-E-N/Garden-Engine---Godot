using System.Text;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;
using MapMarker = OpenCommonwealth.Services.Ui.PipBoy.MapMarker;

namespace OpenCw.Ui.Tests;

public class SupplyLineTests
{
    static SupplyLineGraph Linked()
    {
        var graph = new SupplyLineGraph();
        Assert.True(graph.TryAdd("a", "b", "p1", out _, out _));
        Assert.True(graph.TryAdd("b", "c", "p2", out _, out _));
        return graph;
    }

    static PlayerItems Stock(string id, int count)
    {
        var items = new PlayerItems();
        items.Add(id, count);
        return items;
    }

    [Fact]
    public void AProvisionerWalksOneBidirectionalLineAndTheNextSettlementJoinsTransitively()
    {
        var graph = Linked();

        Assert.Equal(new[] { "a", "b", "c" }, graph.ComponentOf("a"));
        Assert.True(graph.IsConnected("c", "a"));
        Assert.False(graph.TryAdd("a", "c", "p1", out var rejected, out var reason));
        Assert.Null(rejected);
        Assert.Contains("already walks", reason);
        Assert.False(graph.TryAdd("b", "a", "p3", out _, out var duplicate));
        Assert.Contains("already linked", duplicate);
        Assert.True(graph.RemoveByProvisioner("p1"));
        Assert.Equal(new[] { "b", "c" }, graph.ComponentOf("c"));
        Assert.False(graph.IsConnected("a", "c"));
    }

    [Fact]
    public void SharedStoresStayLocalFirstThenReachAcrossTheWholeComponent()
    {
        var graph = Linked();
        var local = Stock("steel", 2);
        var middle = Stock("steel", 3);
        var far = Stock("steel", 4);
        var stores = new Dictionary<string, IReadOnlyList<PlayerItems>>
        {
            ["a"] = [local],
            ["b"] = [middle],
            ["c"] = [far],
        };

        var ordered = SharedWorkshopPool.OrderedStores("a", id => stores[id], graph);

        Assert.Same(local, ordered[0]);
        Assert.Equal(9, ordered.Sum(store => store.CountOf("steel")));
        var pool = new ComponentPool(new FakeRecordReader(), new PlayerItems(), ordered);
        Assert.True(pool.Consume([new WorkshopMaterial("steel", "Steel", 5)]));
        Assert.Equal(0, local.CountOf("steel"));
        Assert.Equal(0, middle.CountOf("steel"));
        Assert.Equal(4, far.CountOf("steel"));
    }

    [Fact]
    public void LocationSharedWorkshopsFollowTheOwnStoreOnce()
    {
        var own = new PlayerItems();
        var walked = new PlayerItems();
        var scripted = new PlayerItems();
        var graph = new SupplyLineGraph();
        Assert.True(graph.TryAdd("a", "b", "ann", out _, out _));
        var stores = new Dictionary<string, IReadOnlyList<PlayerItems>> { ["a"] = [own], ["b"] = [walked], ["c"] = [scripted] };

        var ordered = SharedWorkshopPool.OrderedStores("a", id => stores[id], graph, ["c", "B", "a"]);

        Assert.Equal(3, ordered.Count);
        Assert.Same(own, ordered[0]);
        Assert.Same(walked, ordered[1]);
        Assert.Same(scripted, ordered[2]);
    }

    [Fact]
    public void SurplusFoodAndWaterPoolAcrossLinkedSettlementsOnly()
    {
        var graph = Linked();
        SettlementSurplus Local(string id) => id switch
        {
            "a" => new SettlementSurplus(2, 1),
            "b" => new SettlementSurplus(3, 4),
            "c" => new SettlementSurplus(5, 6),
            _ => new SettlementSurplus(100, 100),
        };

        Assert.Equal(new SettlementSurplus(10, 11), SharedWorkshopPool.SurplusFor("b", Local, graph));
        Assert.True(SharedWorkshopPool.SurplusFor("a", Local, graph).Food >= 9 && SharedWorkshopPool.SurplusFor("a", Local, graph).Water >= 10);
        Assert.False(SharedWorkshopPool.SurplusFor("a", Local, graph).Food >= 11);
    }

    [Fact]
    public void SupplySectionsRoundTripAndRejectMalformedRows()
    {
        var graph = Linked();
        var loaded = new SupplyLineGraph();

        loaded.Apply(graph.Sections());

        Assert.Equal(graph.Links, loaded.Links);
        Assert.True(loaded.IsConnected("a", "c"));
        Assert.Throws<FormatException>(() => loaded.Apply(new Dictionary<string, byte[]>
        {
            [SupplyLineGraph.SectionName] = Encoding.UTF8.GetBytes("[{\"id\":\"x\",\"a\":\"a\",\"b\":\"b\",\"provisioner\":\"p\"}]"),
        }));
        Assert.Equal(graph.Links, loaded.Links);
    }

    [Fact]
    public void CaravanAssignmentNeedsThePerkAndARosterDestination()
    {
        var home = new SettlementInfo("a", "A", [new SettlementMetric("Food", 1, 0), new SettlementMetric("Water", 2, 0)]);
        var far = new SettlementInfo("c", "C", [new SettlementMetric("Food", 4, 0), new SettlementMetric("Water", 5, 0)]);
        var graph = new SupplyLineGraph();
        var allowed = false;
        var provider = new SettlerAssignmentsProvider(
            new WorkshopRoster(home, () => [new SettlerInfo("p1", "Pam", "a")], () => Array.Empty<WorkObject>()),
            new SettlerAssignments(), supply: graph, destinations: () => [home, far], canAssignCaravan: () => allowed);

        var blocked = provider.AssignCaravan("p1", "c");

        Assert.False(blocked.Ok);
        Assert.Equal(SupplyLineGate.LocalLeaderText, blocked.Reason);
        Assert.False(provider.Settlers.Single().CanCaravan);
        allowed = true;
        Assert.True(provider.AssignCaravan("p1", "c").Ok);
        Assert.Equal(SettlerJob.Provisioner, provider.Settlers.Single().Job);
        Assert.Equal(new SettlementSurplus(5, 7), provider.SurplusFor("a"));
        Assert.True(provider.Unassign("p1").Ok);
        Assert.Empty(provider.Routes);
    }

    [Fact]
    public void MovingASettlerReportsTheMoveBeforeTheRouteItKeeps()
    {
        SettlementInfo[] places = [new("a", "A", []), new("b", "B", []), new("c", "C", [])];
        var graph = new SupplyLineGraph();
        var sent = new List<string>();
        var provider = new SettlerAssignmentsProvider(
            new WorkshopRoster(places[0], () => [new SettlerInfo("p1", "Pam", "a")], () => Array.Empty<WorkObject>()),
            new SettlerAssignments(), supply: graph, destinations: () => places)
        {
            CaravanAssigned = (settler, destination) => sent.Add("caravan " + settler + " " + destination),
            HomeMoved = (settler, destination) => sent.Add("home " + settler + " " + destination),
        };

        Assert.True(provider.MoveHome("p1", "a").Ok);
        Assert.Empty(sent);
        Assert.True(provider.AssignCaravan("p1", "c").Ok);
        Assert.True(provider.MoveHome("p1", "b").Ok);

        Assert.Equal(new[] { "caravan p1 c", "home p1 b", "caravan p1 c" }, sent);
    }

    [Fact]
    public void TheGateReadsTheCaravanKeywordAndLocalLeaderPerkFromRecords()
    {
        var reader = new FakeRecordReader();
        reader.Add("k1", "KYWD", SupplyLineGate.CaravanKeywordEditorId);
        reader.Add("perk1", "PERK", "LocalLeader01");

        Assert.False(SupplyLineGate.CanAssign(reader, _ => 0));
        Assert.True(SupplyLineGate.CanAssign(reader, _ => 1));
        Assert.False(SupplyLineGate.CanAssign(null, _ => 1));
        Assert.False(SupplyLineGate.CanAssign(new FakeRecordReader(), _ => 1));
    }

    [Fact]
    public void MapSpansSkipMissingSameAndNonFiniteMarkers()
    {
        var a = new MapMarker("a", "A", "settlement", 1, 2);
        var b = new MapMarker("b", "B", "settlement", 3, 4);
        var model = new MapModel(new MapBounds(0, 0, 10, 10), 100, 100, [a, b]);
        model.SetSupplyLines([("a", "b"), ("a", "missing"), ("a", "a")]);

        Assert.Equal(new SupplyLineMapSpan("a", "b", 1, 2, 3, 4), model.SupplyLines.Single());
        Assert.Null(SupplyLineMap.Span(a, a));
        Assert.Null(SupplyLineMap.Span(a, b with { X = double.NaN }));
    }

    [Fact]
    public void OverlayPreservesUnsettleableCanMoveAndMoveReasonWhenAnotherDestinationExists()
    {
        var home = new SettlementInfo("a", "Sanctuary", Array.Empty<SettlementMetric>());
        var far = new SettlementInfo("b", "Red Rocket", Array.Empty<SettlementMetric>());
        var companion = new SettlerInfo("c1", "Dogmeat", "a") { CanMove = false, MoveReason = "Cannot move this actor." };
        var provider = new SettlerAssignmentsProvider(
            new WorkshopRoster(home, () => [companion], () => Array.Empty<WorkObject>()),
            new SettlerAssignments(), destinations: () => [home, far]);

        var overlaid = provider.Settlers.Single();

        Assert.False(overlaid.CanMove);
        Assert.Equal("Cannot move this actor.", overlaid.MoveReason);
    }
}
