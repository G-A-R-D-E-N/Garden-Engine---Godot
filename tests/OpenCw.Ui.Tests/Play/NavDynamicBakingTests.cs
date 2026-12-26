using System;
using OpenCommonwealth.Services.Navigation;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class NavDynamicBakingTests
{
    private static float CrossY(NavPoint3 a, NavPoint3 b, NavPoint3 c)
    {
        float abx = b.X - a.X;
        float abz = b.Z - a.Z;
        float acx = c.X - a.X;
        float acz = c.Z - a.Z;
        return abz * acx - abx * acz;
    }

    [Fact]
    public void CylinderCapsuleAndSphereMatchBoxTopFaceWindingSign()
    {
        var box = NavShapeMath.BuildBoxTrianglePoints(2f, 2f, 2f);
        float boxTopCrossY = 0f;
        for (int i = 0; i + 2 < box.Length; i += 3)
        {
            if (box[i].Y > 0.9f && box[i + 1].Y > 0.9f && box[i + 2].Y > 0.9f)
            {
                boxTopCrossY = CrossY(box[i], box[i + 1], box[i + 2]);
                break;
            }
        }
        Assert.NotEqual(0f, boxTopCrossY);
        int expectedSign = MathF.Sign(boxTopCrossY);

        var cyl = NavGeometryHarvest.BuildCylinderFaces(0.5f, 2.0f, 8);
        Assert.Equal(8 * 12, cyl.Length);
        Assert.Equal(expectedSign, MathF.Sign(CrossY(cyl[0], cyl[1], cyl[2])));
        Assert.Equal(-expectedSign, MathF.Sign(CrossY(cyl[3], cyl[4], cyl[5])));

        var cap = NavGeometryHarvest.BuildCapsuleFaces(0.4f, 0.2f, 6);
        Assert.Equal(6 * 12, cap.Length);
        Assert.Equal(expectedSign, MathF.Sign(CrossY(cap[0], cap[1], cap[2])));
        float maxY = float.MinValue;
        for (int i = 0; i < cap.Length; i++)
            if (cap[i].Y > maxY) maxY = cap[i].Y;
        Assert.InRange(maxY, 0.39f, 0.41f);

        var sph = NavGeometryHarvest.BuildSphereFaces(1.5f, 8);
        Assert.Equal(8 * 6, sph.Length);
        Assert.Equal(expectedSign, MathF.Sign(CrossY(sph[0], sph[1], sph[2])));
        Assert.Equal(-expectedSign, MathF.Sign(CrossY(sph[3], sph[4], sph[5])));

        Assert.Empty(NavGeometryHarvest.BuildCylinderFaces(0f, 2f));
        Assert.Empty(NavGeometryHarvest.BuildCapsuleFaces(float.NaN, 2f));
        Assert.Empty(NavGeometryHarvest.BuildSphereFaces(-1f));
    }

    [Fact]
    public void FilterFiniteTrianglesDropsNonFiniteDegenerateAndTrailingVertices()
    {
        var a = new NavPoint3(0f, 0f, 0f);
        var b = new NavPoint3(1f, 0f, 0f);
        var c = new NavPoint3(0f, 0f, 1f);
        var bad = new NavPoint3(float.NaN, 0f, 0f);

        NavPoint3[] input =
        [
            a, b, c,
            a, bad, c,
            a, a, c,
            b, c,
        ];

        var filtered = NavGeometryHarvest.FilterFiniteTriangles(input);
        Assert.Equal(3, filtered.Length);
        Assert.Equal(a, filtered[0]);
        Assert.Equal(b, filtered[1]);
        Assert.Equal(c, filtered[2]);

        Assert.Empty(NavGeometryHarvest.FilterFiniteTriangles([a, b]));
    }

    [Fact]
    public void HeightMapFacesSkipNonFiniteCellsForBothFloatAndDoubleData()
    {
        float[] floatHeights =
        [
            0f, 1f, 2f,
            0f, float.NaN, 2f,
            0f, 1f, 2f,
        ];
        Assert.Empty(NavGeometryHarvest.BuildHeightMapFaces(3, 3, floatHeights));

        double[] doubleHeights =
        [
            0.0, 1.0, 2.0,
            0.5, 1.5, 2.5,
            1.0, 2.0, 3.0,
        ];
        var tris = NavGeometryHarvest.BuildHeightMapFaces(3, 3, doubleHeights);
        Assert.Equal(4 * 6, tris.Length);
    }

    [Fact]
    public void WorkshopEditClassifierMatchesFinalNavUpdateModeForCrateWallAndFloor()
    {
        var smallCrate = new NavAabb(0f, 0f, 0f, 0.6f, 0.6f, 0.6f);
        bool crateStructural = NavGeometryHarvest.IsStructuralBuild(smallCrate);
        Assert.False(crateStructural);
        Assert.Equal(
            NavUpdateMode.ObstacleCut,
            NavEditClassifier.Classify(crateStructural ? NavEditKind.StructureAdded : NavEditKind.ObstacleAdded, smallCrate));

        var thinTallWall = new NavAabb(0f, 0f, 0f, 3.0f, 2.6f, 0.25f);
        bool wallStructural = NavGeometryHarvest.IsStructuralBuild(thinTallWall);
        Assert.True(wallStructural);
        Assert.Equal(
            NavUpdateMode.TileRebake,
            NavEditClassifier.Classify(wallStructural ? NavEditKind.StructureAdded : NavEditKind.ObstacleAdded, thinTallWall));

        var foundationFloor = new NavAabb(0f, 0f, 0f, 4.0f, 0.4f, 4.0f);
        bool floorStructural = NavGeometryHarvest.IsStructuralBuild(foundationFloor);
        Assert.True(floorStructural);
        Assert.Equal(
            NavUpdateMode.TileRebake,
            NavEditClassifier.Classify(floorStructural ? NavEditKind.StructureAdded : NavEditKind.ObstacleAdded, foundationFloor));
    }

    [Fact]
    public void IntersectsXzDetectsScaledShapeOverlapsAccurately()
    {
        var tile = new NavAabb(0f, -5f, 0f, 16f, 10f, 16f);
        var overlapping = new NavAabb(15.5f, 0f, 2f, 22f, 3f, 8f);
        var disjoint = new NavAabb(17f, 0f, 2f, 22f, 3f, 8f);
        Assert.True(NavGeometryHarvest.IntersectsXz(overlapping, tile));
        Assert.False(NavGeometryHarvest.IntersectsXz(disjoint, tile));
    }
}
