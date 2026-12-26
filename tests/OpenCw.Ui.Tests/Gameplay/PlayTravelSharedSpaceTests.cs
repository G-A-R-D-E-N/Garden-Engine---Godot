using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PlayTravelSharedSpaceTests
{
    private const string InteriorA = "00012345:Fallout4.esm";
    private const string InteriorB = "00067890:Fallout4.esm";
    private const string Exterior = "0000DD01:Fallout4.esm";

    [Fact]
    public void AFollowerThatEnteredThePlayersInteriorSharesItsSpace() =>
        Assert.True(PlayTravelRouter.SharesSpace(InteriorA, true, "12345:fallout4.esm", true));

    [Fact]
    public void AnotherInteriorOrTheExteriorIsNotSharedFromInsideAnInterior()
    {
        Assert.False(PlayTravelRouter.SharesSpace(InteriorA, true, InteriorB, true));
        Assert.False(PlayTravelRouter.SharesSpace(InteriorA, true, Exterior, false));
    }

    [Fact]
    public void AnInteriorIsNotSharedFromTheExteriorButOtherExteriorCellsAre()
    {
        Assert.False(PlayTravelRouter.SharesSpace(Exterior, false, InteriorA, true));
        Assert.True(PlayTravelRouter.SharesSpace(Exterior, false, "0000DD02:Fallout4.esm", false));
    }

    [Fact]
    public void AnUnclassifiedCellIsTreatedAsShared() =>
        Assert.True(PlayTravelRouter.SharesSpace(InteriorA, true, Exterior, null));

    [Fact]
    public void ACarriedCompanionWithNoCellAncestorTakesThePlayersSeamlessInteriorOverTheGridCell()
    {
        var cell = PlayTravelRouter.NodeCell(null, null, InteriorA, Exterior);

        Assert.Equal(InteriorA, cell);
        Assert.True(PlayTravelRouter.SharesSpace(InteriorA, true, cell, true));
    }

    [Fact]
    public void ATargetUnderAnExteriorCellStaysOutsideASeamlessInteriorPlayersSpace()
    {
        var cell = PlayTravelRouter.NodeCell(Exterior, false, InteriorA, Exterior);

        Assert.Equal(Exterior, cell);
        Assert.False(PlayTravelRouter.SharesSpace(InteriorA, true, cell, false));
    }

    [Fact]
    public void ATargetUnderAnotherInteriorKeepsItsOwnCell() =>
        Assert.Equal(InteriorB, PlayTravelRouter.NodeCell(InteriorB, true, InteriorA, Exterior));

    [Fact]
    public void WithoutAPlayerInteriorTheGridCellWins() =>
        Assert.Equal(Exterior, PlayTravelRouter.NodeCell(null, null, null, Exterior));

    [Fact]
    public void ACompanionStillWaitingToArriveIsNotInThePlayersSpaceEvenInTheSameInterior()
    {
        Assert.True(PlayTravelRouter.SharesSpace(InteriorA, true, InteriorA, true, arrivalPending: false));
        Assert.False(PlayTravelRouter.SharesSpace(InteriorA, true, InteriorA, true, arrivalPending: true));
        Assert.False(PlayTravelRouter.SharesSpace(Exterior, false, Exterior, false, arrivalPending: true));
    }

    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, true, true)]
    public void MoveToNodeRefusesAPendingTargetForAnyMoverAndAnOutOfSpaceTargetOnlyForThePlayer(bool moverIsPlayer, bool pending, bool inSpace, bool allowed)
    {
        Assert.Equal(allowed, PlayTravelRouter.MoveToNodeAllowed(moverIsPlayer, pending, inSpace));
    }
}
