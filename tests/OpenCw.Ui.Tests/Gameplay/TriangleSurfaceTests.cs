using System;
using System.Numerics;
using OpenCommonwealth.Services.Audio;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class TriangleSurfaceTests
{
    private static readonly Vector3[] FloorAndWall =
    [
        new(0, 0, 0), new(2, 0, 0), new(0, 0, 2),
        new(0, 0, 0), new(0, 2, 0), new(0, 0, 2),
    ];

    [Fact]
    public void The_struck_triangle_is_the_nearest_one_to_the_hit_point()
    {
        Assert.Equal(0, TriangleSurfaces.Nearest(FloorAndWall, new Vector3(0.5f, 0.01f, 0.5f)));
        Assert.Equal(1, TriangleSurfaces.Nearest(FloorAndWall, new Vector3(0.01f, 1.0f, 0.5f)));
        Assert.Equal(-1, TriangleSurfaces.Nearest([], Vector3.Zero));
    }

    [Fact]
    public void Parts_of_the_same_shape_are_told_apart_by_where_they_sit()
    {
        (Vector3, string?)[] parts = [(new Vector3(0, 0, 0), "wood"), (new Vector3(3, 0, 0), "metal")];

        Assert.Equal("wood", TriangleSurfaces.MaterialAt(parts, new Vector3(0.2f, 0, 0)));
        Assert.Equal("metal", TriangleSurfaces.MaterialAt(parts, new Vector3(2.9f, 0, 0)));
        Assert.Null(TriangleSurfaces.MaterialAt([], Vector3.Zero));
    }

    [Fact]
    public void Boxes_turned_about_their_half_extents_keep_their_own_key()
    {
        var half = new Vector3(1, 2, 3);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(half), 1f);
        Vector3 x = new(half.X, 0, 0), y = new(0, half.Y, 0), z = new(0, 0, half.Z);

        Assert.Equal(TriangleSurfaces.Key(half), TriangleSurfaces.Key(Vector3.Transform(half, turn)));
        Assert.NotEqual(TriangleSurfaces.BoxKey(x, y, z),
            TriangleSurfaces.BoxKey(Vector3.Transform(x, turn), Vector3.Transform(y, turn), Vector3.Transform(z, turn)));
    }

    [Theory]
    [InlineData(0.5f, 3f, 0.5f, 9f)]
    [InlineData(-1f, 0f, -1f, 2f)]
    [InlineData(2f, 0f, 2f, 2f)]
    public void Distance_is_measured_to_the_triangle_not_its_plane(float x, float y, float z, float squared) =>
        Assert.Equal(squared, TriangleSurfaces.DistanceSquared(new Vector3(x, y, z), FloorAndWall[0], FloorAndWall[1], FloorAndWall[2]), 3);

    [Fact]
    public void A_triangle_keeps_its_key_when_its_corners_are_read_back() =>
        Assert.Equal(
            TriangleSurfaces.TriangleKey(FloorAndWall[0], FloorAndWall[1], FloorAndWall[2]),
            TriangleSurfaces.TriangleKey(new Vector3(0, 0, 2), new Vector3(0, 0, 0), new Vector3(2, 0, 0)));

    [Fact]
    public void Triangles_sharing_a_centre_keep_their_own_key()
    {
        Vector3[] narrow = [new(-1, 0, -1), new(1, 0, -1), new(0, 0, 2)];
        Vector3[] wide = [new(-2, 0, -1), new(2, 0, -1), new(0, 0, 2)];

        Assert.Equal(TriangleSurfaces.Centre(narrow), TriangleSurfaces.Centre(wide));
        Assert.NotEqual(
            TriangleSurfaces.TriangleKey(narrow[0], narrow[1], narrow[2]),
            TriangleSurfaces.TriangleKey(wide[0], wide[1], wide[2]));
    }
}
