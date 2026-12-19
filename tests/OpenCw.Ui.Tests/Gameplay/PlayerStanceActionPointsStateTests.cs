using OpenCommonwealth.Core;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class PlayerStanceActionPointsStateTests
{
    [Fact]
    public void ActionPoints_drain_exhaust_delay_and_recover_deterministically()
    {
        var state = new PlayerStanceActionPointsState();
        state.Initialize(standEyeHeight: 1.7f, maxActionPoints: 10f);
        Assert.Equal(1.7f, state.CurrentEye, 4);
        Assert.Equal(10f, state.ActionPoints, 4);
        Assert.True(state.CanSprint);

        Assert.False(state.UpdateActionPoints(0.5f, sprintingAndMoving: true, maxActionPoints: 10f, sprintCost: 10f, recovery: 5f, recoveryDelay: 1.0f));
        Assert.Equal(5f, state.ActionPoints, 4);
        Assert.Equal(1.0f, state.RecoveryDelay, 4);
        Assert.False(state.SprintExhausted);

        Assert.True(state.UpdateActionPoints(1.0f, sprintingAndMoving: true, maxActionPoints: 10f, sprintCost: 10f, recovery: 5f, recoveryDelay: 1.0f));
        Assert.Equal(0f, state.ActionPoints, 4);
        Assert.True(state.SprintExhausted);
        Assert.False(state.CanSprint);

        Assert.False(state.UpdateActionPoints(0.6f, sprintingAndMoving: false, maxActionPoints: 10f, sprintCost: 10f, recovery: 5f, recoveryDelay: 1.0f));
        Assert.Equal(0.4f, state.RecoveryDelay, 4);
        Assert.Equal(0f, state.ActionPoints, 4);

        Assert.False(state.UpdateActionPoints(0.4f, sprintingAndMoving: false, maxActionPoints: 10f, sprintCost: 10f, recovery: 5f, recoveryDelay: 1.0f));
        Assert.Equal(0f, state.RecoveryDelay, 4);

        Assert.False(state.UpdateActionPoints(3.0f, sprintingAndMoving: false, maxActionPoints: 10f, sprintCost: 10f, recovery: 5f, recoveryDelay: 1.0f));
        Assert.Equal(10f, state.ActionPoints, 4);

        state.SpendActionPoints(float.NaN, 2f);
        state.SpendActionPoints(0f, 2f);
        state.SpendActionPoints(-3f, 2f);
        Assert.Equal(10f, state.ActionPoints, 4);

        state.SpendActionPoints(4f, 1.5f);
        Assert.Equal(6f, state.ActionPoints, 4);
        Assert.Equal(1.5f, state.RecoveryDelay, 4);
    }

    [Fact]
    public void Crouch_wish_and_state_edge_reports_match_expected_transitions()
    {
        var state = new PlayerStanceActionPointsState();
        var heights = new PlayerCrouchHeights(CrouchHeight: 1.0f, StandHeight: 1.8f, CrouchEyeHeight: 0.9f, StandEyeHeight: 1.6f, Speed: 2.0f);

        float h1 = state.StepCrouch(0.2f, crouched: true, currentHeight: 1.8f, heights);
        Assert.Equal(1.4f, h1, 4);
        Assert.Equal(1.2f, state.CurrentEye, 4);

        float h2 = state.StepCrouch(1.0f, crouched: true, currentHeight: h1, heights);
        Assert.Equal(1.0f, h2, 4);
        Assert.Equal(0.9f, state.CurrentEye, 4);

        Assert.Equal((0f, 0f), PlayerStanceActionPointsState.ResolveWish(1f, 1f, allowsMovement: false, autoMove: true));
        Assert.Equal((0f, 1f), PlayerStanceActionPointsState.ResolveWish(0f, 0f, allowsMovement: true, autoMove: true));
        var norm = PlayerStanceActionPointsState.ResolveWish(3f, 4f, allowsMovement: true, autoMove: false);
        Assert.Equal(0.6f, norm.X, 4);
        Assert.Equal(0.8f, norm.Y, 4);

        state.ReportState(isOnFloor: false, isSwimming: false, isSneaking: true, out bool landed1, out bool? crouch1);
        Assert.False(landed1);
        Assert.Equal(true, crouch1);

        state.ReportState(isOnFloor: true, isSwimming: false, isSneaking: true, out bool landed2, out bool? crouch2);
        Assert.True(landed2);
        Assert.Null(crouch2);

        state.ReportState(isOnFloor: true, isSwimming: true, isSneaking: false, out bool landed3, out bool? crouch3);
        Assert.False(landed3);
        Assert.Equal(false, crouch3);
    }
}
