using System.Numerics;
using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests;

public class CompanionLineTests
{
    [Fact]
    public void Followers_line_up_by_their_size_and_the_spacing()
    {
        Assert.Equal(new[] { 3f, 6f }, CompanionFollowRules.LineDistances(1f, [1f, 1f], 1f));
    }

    [Fact]
    public void A_point_follows_the_path_round_corners_and_stops_at_its_end()
    {
        Vector3[] path = [Vector3.Zero, new(2, 0, 0), new(2, 0, 2)];

        Assert.Equal(new Vector3(1, 0, 0), CompanionFollowRules.PointAlong(path, 1f));
        Assert.Equal(new Vector3(2, 0, 1), CompanionFollowRules.PointAlong(path, 3f));
        Assert.Equal(new Vector3(2, 0, 2), CompanionFollowRules.PointAlong(path, 10f));
    }
}
