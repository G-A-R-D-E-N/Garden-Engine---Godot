using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using Vector3 = System.Numerics.Vector3;

namespace OpenCw.Ui.Tests.Play;

public sealed class NavPrecutsTests
{
    private const string Plugin = "Test.esm";

    private static NavmeshTriangle Face(uint flags = 0) => new([0, 1, 2], [-1, -1, -1], 0f, 0, flags);

    private static NavmeshGeometry Geometry(params NavmeshPrecut[] precuts) => new(0, null!,
        [new(0, 0, 0), new(70, 0, 0), new(0, 70, 0)], Enumerable.Repeat(Face(), 8).ToArray(), [], [], [], precuts);

    [Fact]
    public void ATriangleListedByTwoReferencesReturnsOnlyWhenBothAreScrapped()
    {
        var mesh = NavPrecuts.Mesh("mesh", Geometry(new(new FormKey(Plugin, 1), [7]), new(new FormKey(Plugin, 2), [7])), _ => true)!;
        var ledger = new ContainerLedger();
        var changes = 0;
        ledger.TakenChanged += () => changes++;
        int[] Disabled() => NavPrecuts.Disabled(mesh, reference => !ledger.IsTaken(reference)).ToArray();

        Assert.Equal(new[] { 7 }, Disabled());
        ledger.MarkTaken(mesh.Cuts[0].Reference);
        ledger.MarkTaken(mesh.Cuts[0].Reference);
        Assert.Equal(new[] { 7 }, Disabled());
        Assert.Equal(1, changes);
        ledger.MarkTaken(mesh.Cuts[1].Reference);
        Assert.Empty(Disabled());
        ledger.Clear();
        Assert.Equal(new[] { 7 }, Disabled());
        Assert.Equal(3, changes);
    }

    [Fact]
    public void PrecutsKeepOnlyCuttingReferencesAndExistingTriangles()
    {
        var geometry = Geometry(new(new FormKey(Plugin, 1), [2, 99]), new(new FormKey(Plugin, 2), [3]), new(null, [4]));

        var cut = Assert.Single(NavPrecuts.Mesh("mesh", geometry, reference => reference.LocalId == 1)!.Cuts);

        Assert.Equal(RecordKey.Format(Plugin, 1), cut.Reference);
        Assert.Equal(new[] { 2 }, cut.Triangles);
        Assert.Null(NavPrecuts.Mesh("mesh", geometry, _ => false));
    }

    [Fact]
    public void AReferenceCutsOnlyWhenARecipeCreatesItsBase()
    {
        var reader = new FakeRecordReader();
        reader.AddRecipe("000001:Test.esm", "000010:Test.esm", "", []);
        reader.AddRecipe("000002:Test.esm", "000020:Test.esm", "", []);
        reader.Add("000020:Test.esm", "FLST").Links["LNAM"] = ["000021:Test.esm"];
        reader.Add("000021:Test.esm", "FLST").Links["LNAM"] = ["000022:Test.esm", "000020:Test.esm"];
        var bases = NavPrecuts.WorkshopBases(reader);
        bool Cuts(string signature, string placedBase)
        {
            reader.Add("000100:Test.esm", signature).PlacedBase = placedBase;
            return NavPrecuts.Qualifies(reader, bases, "000100:Test.esm");
        }

        Assert.True(Cuts("REFR", "000010:Test.esm"));
        Assert.True(Cuts("REFR", "000022:Test.esm"));
        Assert.False(Cuts("REFR", "000030:Test.esm"));
        Assert.False(Cuts("ACHR", "000010:Test.esm"));
    }

    [Fact]
    public void APolygonOrALinkEndMatchesOnlyItsOwnTriangle()
    {
        var triangle = NavPrecuts.Mesh("mesh", Geometry(new NavmeshPrecut(new FormKey(Plugin, 1), [0])), _ => true)!.Triangle(0).ToArray();
        var inside = (triangle[0] + triangle[1] + triangle[2]) / 3f;

        Assert.Equal(new Vector3(0f, 0f, -70f) * WorldScale.Fo4ToGodot, triangle[2]);
        Assert.True(NavPrecuts.SameTriangle(triangle, triangle[2], triangle[0], triangle[1]));
        Assert.False(NavPrecuts.SameTriangle(triangle, triangle[0], triangle[1], triangle[1] + Vector3.UnitX));
        Assert.False(NavPrecuts.SameTriangle(triangle, triangle[0], triangle[1], triangle[1]));
        Assert.False(NavPrecuts.SameTriangle(triangle, triangle[2], triangle[2], triangle[2]));
        Assert.True(NavPrecuts.Covers(triangle, inside));
        Assert.False(NavPrecuts.Covers(triangle, inside + new Vector3(0f, 3f, 0f)));
        Assert.False(NavPrecuts.Covers(triangle, inside + new Vector3(3f, 0f, 0f)));
    }

    [Fact]
    public void AnEmbeddedNavmeshStaysInTheObjectsLocalSpace()
    {
        var geometry = new StaticNavmeshGeometry(0, 0, [new(70, 0, 0), new(0, 70, 0), new(0, 0, 70)], [Face(5)], [],
            0, 0, 0, 0, 0, 0f, 0f, new(0, 0, 0), new(0, 0, 0));
        var side = 70f * WorldScale.Fo4ToGodot;

        var data = NavPrecuts.Embedded("piece", geometry);

        Assert.Equal(new[] { side, 0f, 0f, 0f, 0f, -side, 0f, side, 0f }, data.Vertices);
        Assert.Equal(new[] { 0, 1, 2 }, data.Triangles);
        Assert.Equal(new uint[] { 5 }, data.TriangleFlags);
    }
}
