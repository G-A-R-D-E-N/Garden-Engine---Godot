using System.Numerics;
using OpenCommonwealth.Services.Weapons;
using Radicle.Interop;
using Xunit;
using Vector3 = System.Numerics.Vector3;

namespace OpenCw.Ui.Tests.Weapons;

public sealed class CompositeWeaponAssemblerTests
{
    private static WeaponConnectPoint Point(string name, float x, float y, float z) => new(name, new Vector3(x, y, z), Quaternion.Identity, 1f);

    private static WeaponPartModel Part(string key, string[] targets, params WeaponConnectPoint[] parents) => new(key, parents, targets);

    [Fact]
    public void ModsLandOnTheirConnectPointsAndMuzzleRidesTheBarrel()
    {
        var receiver = Part("receiver", [], Point("P-Barrel", 0, 10, 0), Point("P-Mag", 0, 0, -3));
        var muzzle = Part("muzzle", ["P-Muzzle"]);
        var barrel = Part("barrel", ["P-Barrel"], Point("P-Muzzle", 0, 20, 0));
        var magazine = Part("mag", ["p-mag"]);

        var placed = CompositeWeaponAssembler.Assemble(receiver, [muzzle, barrel, magazine]);

        Assert.Equal(["receiver", "barrel", "mag", "muzzle"], placed.Select(p => p.Key));
        Assert.Equal(new Vector3(0, 10, 0), placed[1].World.Translation);
        Assert.Equal(new Vector3(0, 0, -3), placed[2].World.Translation);
        Assert.Equal(new Vector3(0, 30, 0), placed[3].World.Translation);
        Assert.Equal(1, placed[3].ParentIndex);
        Assert.All(placed, p => Assert.True(p.Attached));
    }

    [Fact]
    public void ParentRotationAndTakenSlotsAreRespected()
    {
        var turned = new WeaponConnectPoint("P-Barrel", new Vector3(1, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2), 1f);
        var receiver = Part("receiver", [], turned);
        var barrel = Part("barrel", ["P-Barrel"], Point("P-Muzzle", 0, 5, 0));
        var muzzle = Part("muzzle", ["P-Muzzle"]);
        var second = Part("second", ["P-Barrel"]);

        var placed = CompositeWeaponAssembler.Assemble(receiver, [barrel, muzzle, second]);

        Assert.Equal(-4f, placed[2].World.Translation.X, 4);
        Assert.Equal("second", placed[3].Key);
        Assert.False(placed[3].Attached);
        Assert.Equal(Matrix4x4.Identity, placed[3].World);
    }

    [Fact]
    public void ConnectPointInfoMapsQuaternionOrderAndWorldPosition()
    {
        var info = new NifConnectPointInfo(3, "n", "root", "P-Sight", [0.7071068f, 0, 0, 0.7071068f], new Radicle.Interop.Vector3(9, 9, 9), 0f, new Radicle.Interop.Vector3(1, 2, 3),
            NifConnectPointResolution.Resolved, true);

        var point = WeaponConnectPoint.From(info);
        var model = WeaponPartModel.From("rec", new NifConnectPointSet([info], ["P-Barrel"], false));

        Assert.Equal(new Vector3(1, 2, 3), point.Position);
        Assert.Equal(1f, point.Scale);
        Assert.Equal(0.7071068f, point.Rotation.Z, 4);
        Assert.Equal("P-Sight", Assert.Single(model.Parents).Name);
        Assert.Equal(["P-Barrel"], model.ChildTargets);
    }

    [Fact]
    public void ToGodotMatrixMapsNifZUpUnitsToGodotYUpMeters()
    {
        var nif = Matrix4x4.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2) * Matrix4x4.CreateTranslation(70f, 140f, 35f);
        var godot = CompositeWeaponAssembler.ToGodotMatrix(nif, 1f / 70f);

        Assert.Equal(new Vector3(1f, 0.5f, -2f), godot.Translation);
        var xImg = Vector3.TransformNormal(Vector3.UnitX, godot);
        var yImg = Vector3.TransformNormal(Vector3.UnitY, godot);
        var zImg = Vector3.TransformNormal(Vector3.UnitZ, godot);
        Assert.Equal(0f, xImg.X, 4);
        Assert.Equal(-1f, xImg.Z, 4);
        Assert.Equal(1f, yImg.Y, 4);
        Assert.Equal(1f, zImg.X, 4);
    }

    [Fact]
    public void Fo4ChildConnectPointPrefixesMatchParentConnectPoints()
    {
        var receiver = Part("receiver", [], Point("P-Barrel", 0, 12, 0), Point("P-Grip", 0, -4, -2));
        var barrel = Part("barrel", ["C-Barrel"], Point("P-Muzzle", 0, 18, 0));
        var grip = Part("grip", ["c-grip"]);
        var muzzle = Part("muzzle", ["C-Muzzle"]);
        var scope = Part("scope", ["C-Scope"]);

        var placed = CompositeWeaponAssembler.Assemble(receiver, [muzzle, grip, barrel, scope]);

        Assert.Equal(["receiver", "grip", "barrel", "muzzle", "scope"], placed.Select(p => p.Key));
        Assert.True(placed[1].Attached);
        Assert.Equal("P-Grip", placed[1].PointName);
        Assert.True(placed[2].Attached);
        Assert.Equal("P-Barrel", placed[2].PointName);
        Assert.True(placed[3].Attached);
        Assert.Equal("P-Muzzle", placed[3].PointName);
        Assert.Equal(new Vector3(0, 30, 0), placed[3].World.Translation);
        Assert.False(placed[4].Attached);
    }

    [Fact]
    public void DegenerateOrNonFiniteConnectPointSanitizesToFiniteIdentity()
    {
        var zeroQuat = WeaponConnectPoint.From(new NifConnectPointInfo(0, "n", "r", "P-Barrel", [0f, 0f, 0f, 0f], default, float.PositiveInfinity, new Radicle.Interop.Vector3(float.NaN, float.PositiveInfinity, float.NegativeInfinity), NifConnectPointResolution.Resolved, true));
        var nanQuat = WeaponConnectPoint.From(new NifConnectPointInfo(1, "n", "r", "P-Sight", [float.NaN, 0f, 0f, 1f], default, float.NaN, new Radicle.Interop.Vector3(1f, 2f, 3f), NifConnectPointResolution.Resolved, true));
        var infQuat = WeaponConnectPoint.From(new NifConnectPointInfo(2, "n", "r", "P-Grip", [float.PositiveInfinity, 0f, 0f, 0f], default, -2f, new Radicle.Interop.Vector3(0f, 0f, 0f), NifConnectPointResolution.Resolved, true));

        Assert.Equal(Quaternion.Identity, zeroQuat.Rotation);
        Assert.Equal(Vector3.Zero, zeroQuat.Position);
        Assert.Equal(1f, zeroQuat.Scale);
        Assert.Equal(Matrix4x4.Identity, zeroQuat.Local);
        Assert.Equal(Quaternion.Identity, nanQuat.Rotation);
        Assert.Equal(1f, nanQuat.Scale);
        Assert.Equal(Quaternion.Identity, infQuat.Rotation);
        Assert.Equal(1f, infQuat.Scale);
    }
}
