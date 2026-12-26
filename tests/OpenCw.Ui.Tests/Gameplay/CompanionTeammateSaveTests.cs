using System.Collections.Generic;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class CompanionTeammateSaveTests
{
    private const string Follower = "0001D162:Fallout4.esm";

    [Fact]
    public void TeammatesAndXpGiversRoundTrip()
    {
        var teammates = new PlayerTeammates();
        teammates.Set(Follower, true);
        teammates.SetGivesXp(Follower, true);

        var loaded = new PlayerTeammates();
        loaded.Apply(teammates.Sections());

        Assert.True(loaded.IsTeammate(Follower));
        Assert.True(loaded.GivesXp(Follower));
    }

    [Fact]
    public void GrantingTheFlagIsReportedButLoadingIsNot()
    {
        var teammates = new PlayerTeammates();
        var granted = new List<string>();
        teammates.Granted += granted.Add;
        teammates.Set(Follower, true);
        Assert.Equal([Follower], granted);

        var loaded = new PlayerTeammates();
        loaded.Granted += granted.Add;
        loaded.Apply(teammates.Sections());

        Assert.Single(granted);
    }

    [Fact]
    public void AWaitingTeammateIsNotAFollower()
    {
        var teammates = new PlayerTeammates();
        teammates.Set(Follower, true);
        teammates.IsWaiting = key => key == Follower;

        Assert.Empty(teammates.Followers(null));
    }

    [Fact]
    public void SaveWithoutTheSectionClearsTeammates()
    {
        var teammates = new PlayerTeammates();
        teammates.Set(Follower, true);

        teammates.Apply(new Dictionary<string, byte[]>());

        Assert.Equal(0, teammates.Count);
    }

    [Fact]
    public void ClearingTheFlagIsReportedButLoadingIsNot()
    {
        var teammates = new PlayerTeammates();
        var revoked = new List<string>();
        teammates.Revoked += revoked.Add;
        teammates.Set(Follower, true);

        teammates.Apply(new Dictionary<string, byte[]>());
        teammates.Clear();
        Assert.Empty(revoked);

        teammates.Set(Follower, false);

        Assert.Equal([Follower], revoked);
    }

    [Fact]
    public void ADismissedCompanionCanBeAskedAgain()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Follower, "000179FF:Fallout4.esm");
        Assert.False(CompanionRecruit.CanAsk(true, roster, Follower));

        Assert.True(roster.Dismiss(Follower));

        Assert.True(CompanionRecruit.CanAsk(true, roster, Follower));
    }

    [Fact]
    public void WaitingCompanionRespawnsOnlyAtItsSpotAndFollowForgetsIt()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Follower, "000179FF:Fallout4.esm");
        roster.Configure(Follower, CompanionState.Wait, CompanionDistance.Medium, CompanionStance.Defensive);
        roster.SetSpot(Follower, new CompanionSpot("cell:a", 1f, 2f, 3f));

        Assert.True(CompanionFollowRules.NeedsRespawn(roster.Current, false, true, "cell:a"));
        Assert.False(CompanionFollowRules.NeedsRespawn(roster.Current, false, true, "cell:b"));

        roster.Configure(Follower, CompanionState.Follow, CompanionDistance.Medium, CompanionStance.Defensive);

        Assert.Null(roster.Current!.Spot);
    }

    [Fact]
    public void SaveWithoutASpotStillLoadsTheCompanion()
    {
        var ledger = new ContainerLedger();
        ledger.Companions.Recruit(Follower, "000179FF:Fallout4.esm");
        var loaded = new ContainerLedger();

        ContainerStateSave.Apply(ContainerStateSave.Sections(ledger, new PlayerItems()), loaded, new PlayerItems());

        Assert.Null(loaded.Companions.Current!.Spot);
    }

    [Fact]
    public void WaitingSpotRoundTripsInTheContainerSave()
    {
        var ledger = new ContainerLedger();
        ledger.Companions.Recruit(Follower, "000179FF:Fallout4.esm");
        ledger.Companions.Configure(Follower, CompanionState.Wait, CompanionDistance.Medium, CompanionStance.Defensive);
        ledger.Companions.SetSpot(Follower, new CompanionSpot("cell:a", 1f, 2f, 3f));
        var loaded = new ContainerLedger();

        ContainerStateSave.Apply(ContainerStateSave.Sections(ledger, new PlayerItems()), loaded, new PlayerItems());

        Assert.Equal(new CompanionSpot("cell:a", 1f, 2f, 3f), loaded.Companions.Current!.Spot);
    }
}
