using System.Linq;
using OpenCommonwealth;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public class RootMotionOnceTests
{
    [Fact]
    public void A_one_shot_clip_travels_its_length_once_and_never_wraps()
    {
        var arc = RootMotionArc.Create(1f, Enumerable.Repeat(new RootMotionSample(0f, 0f, -0.25f, 0f), 4).ToArray())!;

        Assert.Equal(-0.25f, arc.Once(0f, 0.25f).Z, 3);
        Assert.Equal(-0.25f, arc.Once(0.75f, 0.5f).Z, 3);
        Assert.Equal(0f, arc.Once(1f, 0.5f).Z);
    }

    [Fact]
    public void A_short_detour_around_a_corner_is_not_a_straight_route()
    {
        Assert.False(LungeRoute.IsStraight([(0f, 0f), (0.03f, 0.04f), (0.06f, 0f)]));
        Assert.False(LungeRoute.IsStraight([(0f, 0f), (0.03f, 0.003f), (0.06f, 0f)]));
        Assert.False(LungeRoute.IsStraight([(0f, 0f), (0.09f, 0f), (0.06f, 0f)]));
        Assert.True(LungeRoute.IsStraight([(0f, 0f), (0.03f, 0f), (0.06f, 0f)]));
        Assert.True(LungeRoute.IsStraight([(1000f, 1000f), (1000.03f, 1000.03f), (1000.06f, 1000.06f)]));
    }
}
