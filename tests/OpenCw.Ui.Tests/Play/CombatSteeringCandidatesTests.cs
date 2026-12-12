using System;
using OpenCommonwealth.Services.Combat;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class CombatSteeringCandidatesTests
{
    [Fact]
    public void BuildFleeCandidatesProducesOrderedStraightAndFlankEscapePoints()
    {
        Span<(float X, float Y, float Z)> pts = stackalloc (float, float, float)[CombatSteeringCandidates.MaxFleeCandidates];
        int count = CombatSteeringCandidates.BuildFleeCandidates(10f, 2f, 0f, 0f, 0f, 15f, pts);

        Assert.Equal(6, count);
        Assert.InRange(pts[0].X, 24.99f, 25.01f);
        Assert.InRange(pts[0].Y, 1.99f, 2.01f);
        Assert.InRange(pts[0].Z, -0.01f, 0.01f);

        Assert.InRange(pts[1].X, 18.24f, 18.26f);
        Assert.InRange(pts[1].Z, -0.01f, 0.01f);

        Assert.True(pts[2].Z > 5f);
        Assert.True(pts[3].Z < -5f);
        Assert.InRange(pts[4].X, 9.99f, 10.01f);
        Assert.InRange(pts[5].X, 9.99f, 10.01f);
    }

    [Fact]
    public void BuildFleeCandidatesHandlesCoincidentThreatAndInvalidInputs()
    {
        Span<(float X, float Y, float Z)> pts = stackalloc (float, float, float)[CombatSteeringCandidates.MaxFleeCandidates];
        int count = CombatSteeringCandidates.BuildFleeCandidates(5f, 1f, 5f, 5f, 5f, 10f, pts);
        Assert.Equal(6, count);
        Assert.InRange(pts[0].X, 14.99f, 15.01f);
        Assert.InRange(pts[0].Z, 4.99f, 5.01f);

        Assert.Equal(0, CombatSteeringCandidates.BuildFleeCandidates(float.NaN, 0f, 0f, 0f, 0f, 10f, pts));
        Assert.Equal(0, CombatSteeringCandidates.BuildFleeCandidates(0f, 0f, 0f, 0f, 0f, 0f, pts));
    }

    [Fact]
    public void IsSnapOnFloorRejectsUpperOrLowerStorySnapsAndNonFiniteValues()
    {
        Assert.True(CombatSteeringCandidates.IsSnapOnFloor(0f, 1.2f));
        Assert.True(CombatSteeringCandidates.IsSnapOnFloor(3.0f, 0.5f));
        Assert.False(CombatSteeringCandidates.IsSnapOnFloor(0f, 3.2f));
        Assert.False(CombatSteeringCandidates.IsSnapOnFloor(float.NaN, 0f));
        Assert.False(CombatSteeringCandidates.IsSnapOnFloor(0f, float.PositiveInfinity));
    }

    [Fact]
    public void ShouldReplanFleeTriggersOnStaleNonFleeGoalLegEndOrThreatFlank()
    {
        Assert.True(CombatSteeringCandidates.ShouldReplanFlee(
            goalSet: true, goalIsFlee: false,
            selfX: 0f, selfZ: 0f, goalX: 15f, goalZ: 0f, threatX: -5f, threatZ: 0f, goalMoveMeters: 1f));

        Assert.True(CombatSteeringCandidates.ShouldReplanFlee(
            goalSet: false, goalIsFlee: true,
            selfX: 0f, selfZ: 0f, goalX: 15f, goalZ: 0f, threatX: -5f, threatZ: 0f, goalMoveMeters: 1f));

        Assert.False(CombatSteeringCandidates.ShouldReplanFlee(
            goalSet: true, goalIsFlee: true,
            selfX: 0f, selfZ: 0f, goalX: 15f, goalZ: 0f, threatX: -5f, threatZ: 0f, goalMoveMeters: 1f));

        Assert.False(CombatSteeringCandidates.ShouldReplanFlee(
            goalSet: true, goalIsFlee: true,
            selfX: 0f, selfZ: 0f, goalX: 0f, goalZ: 10f, threatX: -5f, threatZ: 0f, goalMoveMeters: 1f));

        Assert.True(CombatSteeringCandidates.ShouldReplanFlee(
            goalSet: true, goalIsFlee: true,
            selfX: 0f, selfZ: 0f, goalX: 0.8f, goalZ: 0f, threatX: -5f, threatZ: 0f, goalMoveMeters: 1f));

        Assert.True(CombatSteeringCandidates.ShouldReplanFlee(
            goalSet: true, goalIsFlee: true,
            selfX: 0f, selfZ: 0f, goalX: 15f, goalZ: 0f, threatX: 6f, threatZ: 0f, goalMoveMeters: 1f));
    }
}
