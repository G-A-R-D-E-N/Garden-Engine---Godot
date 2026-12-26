using System;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

public sealed class WorkshopRotationTests
{
    [Fact]
    public void Held_key_turns_at_the_given_speed_and_wraps()
    {
        Assert.Equal(0.5, WorkshopRotation.Turn(0, 1, 2, 0.25), 9);
        Assert.Equal(-0.5, WorkshopRotation.Turn(0, -1, 2, 0.25), 9);
        Assert.Equal(1.25, WorkshopRotation.Turn(1.25, 0, 2, 0.25), 9);
        Assert.Equal(0.5 - Math.PI, WorkshopRotation.Turn(Math.PI, 1, 2, 0.25), 9);
    }
}
