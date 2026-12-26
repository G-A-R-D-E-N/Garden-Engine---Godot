using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests;

public class ProvisionerLegsTests
{
    const double Arrive = 6;
    static readonly RouteInfo Line = new("route:p", "a", "b", "p");

    static System.Func<string, double?> Distances(double toA, double toB) =>
        key => key == "a" ? toA : key == "b" ? toB : null;

    [Fact]
    public void ASettlerStandingAtOneEndHeadsForTheOtherEnd()
    {
        var legs = new ProvisionerLegs();
        Assert.Equal("b", legs.Destination("p", Line, Distances(1, 900), Arrive));
        Assert.Equal("a", new ProvisionerLegs().Destination("p", Line, Distances(900, 1), Arrive));
    }

    [Fact]
    public void TheHeadingHoldsWhileTheWalkerIsCloserToTheFarEndOfTheRoadButNotYetThere()
    {
        var legs = new ProvisionerLegs();
        Assert.Equal("b", legs.Destination("p", Line, Distances(1, 900), Arrive));
        Assert.Equal("b", legs.Destination("p", Line, Distances(600, 300), Arrive));
        Assert.Equal("b", legs.Destination("p", Line, Distances(895, 7), Arrive));
    }

    [Fact]
    public void ArrivingTurnsTheProvisionerBackAndForthBetweenTheLinkedSettlements()
    {
        var legs = new ProvisionerLegs();
        Assert.Equal("b", legs.Destination("p", Line, Distances(1, 900), Arrive));
        Assert.Equal("a", legs.Destination("p", Line, Distances(900, 3), Arrive));
        Assert.Equal("a", legs.Destination("p", Line, Distances(450, 450), Arrive));
        Assert.Equal("b", legs.Destination("p", Line, Distances(2, 900), Arrive));
    }

    [Fact]
    public void ARemovedOrChangedRouteDropsTheHeadingAndAMissingPositionWaits()
    {
        var legs = new ProvisionerLegs();
        Assert.Equal("b", legs.Destination("p", Line, Distances(1, 900), Arrive));
        Assert.Null(legs.Destination("p", null, Distances(1, 900), Arrive));
        Assert.Equal("b", legs.Destination("p", Line, Distances(1, 900), Arrive));
        Assert.Equal("c", legs.Destination("p", new RouteInfo("route:p", "a", "c", "p"), key => key == "a" ? 1 : 500, Arrive));
        Assert.Null(new ProvisionerLegs().Destination("p", Line, key => key == "a" ? 1 : null, Arrive));
    }

    [Fact]
    public void EachProvisionerKeepsItsOwnHeadingAndForgetClearsIt()
    {
        var legs = new ProvisionerLegs();
        var other = new RouteInfo("route:q", "a", "b", "q");
        var seen = new Dictionary<string, string?>
        {
            ["p"] = legs.Destination("p", Line, Distances(1, 900), Arrive),
            ["q"] = legs.Destination("q", other, Distances(900, 1), Arrive),
        };
        Assert.Equal("b", seen["p"]);
        Assert.Equal("a", seen["q"]);
        legs.Forget("p");
        Assert.Equal("a", legs.Destination("p", Line, Distances(900, 1), Arrive));
    }
}
