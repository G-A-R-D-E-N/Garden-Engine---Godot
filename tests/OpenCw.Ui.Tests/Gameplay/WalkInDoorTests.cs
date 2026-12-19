using System.Numerics;
using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public class WalkInDoorTests
{
    private static readonly (ulong, Vector3)[] ShaftDoor = [(1, new Vector3(0, 6448, 0))];

    [Fact]
    public void RidingDownOntoADoorEntersItOnce()
    {
        var doors = new WalkInDoors();
        var entered = 0;
        for (var y = 8925f; y > 4800f; y -= 7f)
            if (doors.Step(new Vector3(100, y, 100), ShaftDoor) == 1) entered++;
        Assert.Equal(1, entered);
    }

    [Fact]
    public void RidingDownFromTheEdgeOfTheIntroControlLockStillEntersTheDoor()
    {
        var doors = new WalkInDoors();
        var entered = 0;
        for (var y = 8925f; y > 4800f; y -= 7f)
            if (doors.Step(new Vector3(0, y, 155), ShaftDoor) == 1) entered++;
        Assert.Equal(1, entered);
    }

    [Fact]
    public void PassingBesideADoorDoesNotEnterIt()
    {
        var doors = new WalkInDoors();
        for (var y = 8925f; y > 4800f; y -= 7f)
            Assert.Null(doors.Step(new Vector3(200, y, 0), ShaftDoor));
    }

    [Fact]
    public void ArrivingInsideADoorDoesNotEnterItUntilThePlayerLeaves()
    {
        var doors = new WalkInDoors();
        var home = new Vector3(0, 6448, 0);
        Assert.Null(doors.Step(new Vector3(0, 6448, 5000), ShaftDoor));
        Assert.Null(doors.Step(home, ShaftDoor));
        Assert.Null(doors.Step(home, ShaftDoor));
        Assert.Null(doors.Step(home + new Vector3(0, 0, 200), ShaftDoor));
        Assert.Equal(1UL, doors.Step(home + new Vector3(0, 0, 100), ShaftDoor));
    }

    [Fact]
    public void ListAndLazySequenceDoorsEnterOnTheSameStepAsTheArrayDoors()
    {
        var viaArray = new WalkInDoors();
        var viaList = new WalkInDoors();
        var viaLazy = new WalkInDoors();
        IEnumerable<(ulong Id, Vector3 At)> list = new List<(ulong Id, Vector3 At)>(ShaftDoor);
        var entered = 0;
        for (var y = 8925f; y > 4800f; y -= 7f)
        {
            var feet = new Vector3(100, y, 100);
            var expected = viaArray.Step(feet, ShaftDoor);
            Assert.Equal(expected, viaList.Step(feet, list));
            Assert.Equal(expected, viaLazy.Step(feet, Lazily(ShaftDoor)));
            if (expected == 1) entered++;
        }
        Assert.Equal(1, entered);
    }

    [Fact]
    public void ALazySequenceStepForgetsArmedDoorsAfterATeleport()
    {
        var walked = new WalkInDoors();
        Assert.Null(walked.Step(new Vector3(0, 6448, -250), Lazily(ShaftDoor)));
        Assert.Equal(1UL, walked.Step(new Vector3(0, 6448, 0), Lazily(ShaftDoor)));

        var teleported = new WalkInDoors();
        Assert.Null(teleported.Step(new Vector3(0, 6448, -300), Lazily(ShaftDoor)));
        Assert.Null(teleported.Step(new Vector3(0, 6448, 0), Lazily(ShaftDoor)));
    }

    private static IEnumerable<(ulong Id, Vector3 At)> Lazily((ulong, Vector3)[] doors)
    {
        foreach (var door in doors) yield return door;
    }
}

public class PlayerMovementKinematicsTests
{
    [Fact]
    public void Jump_and_swim_helpers_compute_expected_velocities_and_clamps()
    {
        Assert.Equal(4.0f, OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ComputeJumpVelocity(8f, 1f), 4);
        Assert.Equal(0.0f, OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ComputeJumpVelocity(-8f, 1f), 4);
        Assert.Equal(0.0f, OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ComputeJumpVelocity(float.NaN, 1f), 4);

        Assert.Equal(1.0, OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ComputeSwimIdleVerticalTarget(10.0, 1.6f, 5.0), 5);
        Assert.Equal(-1.0, OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ComputeSwimIdleVerticalTarget(1.0, 1.6f, 5.0), 5);
        Assert.Equal(0.4, OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ComputeSwimIdleVerticalTarget(7.0, 1.6f, 5.0), 5);

        Assert.Equal(2.0, OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ClampSwimRiseVelocity(5.0, 7.0, 1.6f, 5.2, 0.1f), 4);
        Assert.Equal(0.0, OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ClampSwimRiseVelocity(5.0, 6.0, 1.6f, 5.0, 0.1f), 4);
        Assert.Equal(-2.0, OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ClampSwimRiseVelocity(-2.0, 6.0, 1.6f, 5.0, 0.1f), 4);
    }

    [Fact]
    public void HorizontalStep_and_StepLandingValid_respect_ground_air_and_slope_bounds()
    {
        Assert.Equal(2.0f, OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ComputeHorizontalStep(9f, 1f, 20f, 10f, true, 0.25f, 0.1f), 4);
        Assert.Equal(0.25f, OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ComputeHorizontalStep(1f, 9f, 20f, 10f, false, 0.25f, 0.1f), 4);
        Assert.Equal(0f, OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ComputeHorizontalStep(9f, 1f, 20f, 10f, true, 0.25f, 0f), 4);

        Assert.True(OpenCommonwealth.Services.Physics.PlayerMovementKinematics.IsStepLandingValid(0.3f, 0.05f, 0.45f, 0.3f, 0.95, 0.7));
        Assert.False(OpenCommonwealth.Services.Physics.PlayerMovementKinematics.IsStepLandingValid(0.02f, 0.05f, 0.45f, 0.02f, 0.95, 0.7));
        Assert.False(OpenCommonwealth.Services.Physics.PlayerMovementKinematics.IsStepLandingValid(0.3f, 0.05f, 0.45f, 0.5f, 0.95, 0.7));
        Assert.False(OpenCommonwealth.Services.Physics.PlayerMovementKinematics.IsStepLandingValid(0.3f, 0.05f, 0.45f, 0.3f, 0.5, 0.7));
    }

    [Fact]
    public void AngleDifference_and_ShouldTriggerReversal_wrap_across_pi_boundary()
    {
        double diff = OpenCommonwealth.Services.Physics.PlayerMovementKinematics.AngleDifferenceRadians(Math.PI - 0.1, -Math.PI + 0.1);
        Assert.Equal(0.2, diff, 5);

        Assert.True(OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ShouldTriggerReversal(0.0, Math.PI, 2.0f, 2.0f));
        Assert.False(OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ShouldTriggerReversal(0.0, 0.3, 2.0f, 2.0f));
        Assert.False(OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ShouldTriggerReversal(0.0, Math.PI, 0.05f, 2.0f));
        Assert.False(OpenCommonwealth.Services.Physics.PlayerMovementKinematics.ShouldTriggerReversal(0.0, Math.PI, 2.0f, -1.0f));
    }
}
