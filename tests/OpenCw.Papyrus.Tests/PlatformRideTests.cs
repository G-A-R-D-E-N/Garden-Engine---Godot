namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OpenCommonwealth.Services.Papyrus.Events;
using Xunit;

public sealed class PlatformRideTests
{
    private static readonly Vector3 Min = new(-3, 0, -3);
    private static readonly Vector3 Max = new(3, 1, 3);

    [Fact]
    public void ABodyOnAMovingPlatformKeepsItsPlaceOnIt()
    {
        var at = Matrix4x4.Identity;
        var feet = new Vector3(2, 1, -1);
        var relative = feet;
        for (var tick = 1; tick <= 200; tick++)
        {
            var next = Matrix4x4.CreateRotationY(tick * 0.001f) * Matrix4x4.CreateTranslation(0, tick * -0.1f, 0);
            feet = PlatformRide.Carry(feet, [new PlatformPart(Min, Max, at, next)]);
            at = next;
            Assert.True(Vector3.Distance(Vector3.Transform(relative, at), feet) < 0.01f, $"tick {tick}: {feet}");
        }
        Assert.True(feet.Y < -18);
    }

    [Theory]
    [InlineData(4, 1, 0)]
    [InlineData(0, 4, 0)]
    [InlineData(0, -1, 0)]
    public void ABodyBesideAboveOrUnderThePlatformStays(float x, float y, float z)
    {
        var part = new PlatformPart(Min, Max, Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, -1, 0));
        Assert.Equal(new Vector3(x, y, z), PlatformRide.Carry(new Vector3(x, y, z), [part]));
    }

    [Theory]
    [InlineData(2.7f, -0.5f, 0.5f)]
    [InlineData(0.4f, -0.5f, -0.1f)]
    [InlineData(2.7f, 0f, 2.7f)]
    public void ASettlingBodyIsSetDownOntoAMovingFloorButNeverLifted(float start, float drop, float end)
    {
        var part = new PlatformPart(Min, Max, Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, drop, 0));
        var feet = PlatformRide.Carry(new Vector3(0, start, 0), [part], settle: true);
        Assert.Equal(end, feet.Y, 0.001f);
    }

    [Fact]
    public void ABodyIsCarriedOnceByTheHighestPartUnderIt()
    {
        var low = new PlatformPart(Min, Max, Matrix4x4.Identity, Matrix4x4.CreateTranslation(5, 0, 0));
        var high = new PlatformPart(Min, Max + new Vector3(0, 0.2f, 0), Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, -1, 0));
        Assert.True(Vector3.Distance(new Vector3(0, 0.2f, 0), PlatformRide.Carry(new Vector3(0, 1.2f, 0), [low, high, low])) < 0.001f);
    }

    [Fact]
    public void ABodyOnAStillPartAboveAMovingOneStays()
    {
        var moving = new PlatformPart(Min, Max, Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, -1, 0));
        var still = new PlatformPart(Min, Max + new Vector3(0, 0.2f, 0), Matrix4x4.Identity, Matrix4x4.Identity);
        Assert.Equal(new Vector3(0, 1.2f, 0), PlatformRide.Carry(new Vector3(0, 1.2f, 0), [moving, still]));
        Assert.Equal(new Vector3(0, 1.2f, 0), PlatformRide.Carry(new Vector3(0, 1.2f, 0), [still, moving]));
    }

    [Fact]
    public void ARotatedWallBesideTheRiderDoesNotHoldThem()
    {
        var floor = new PlatformPart(Min, Max, Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, -1, 0));
        var turn = Matrix4x4.CreateRotationY(MathF.PI / 4);
        var wall = new PlatformPart(new Vector3(-3, 0, -0.1f), new Vector3(3, 1.04f, 0.1f), turn, turn);
        var moved = PlatformRide.Carry(new Vector3(1.5f, 0.92f, 1.5f), [floor, wall]);
        Assert.True(Vector3.Distance(new Vector3(1.5f, -0.08f, 1.5f), moved) < 0.001f, $"{moved}");
        Assert.Equal(new Vector3(1, 0.92f, -1), PlatformRide.Carry(new Vector3(1, 0.92f, -1), [floor, wall]));
    }

    [Theory]
    [InlineData("a b c|b a b c|c a b c")]
    [InlineData("a|b|c")]
    public void OnlyEachEntrysOwnPoseIsKept(string evaluated)
    {
        string[] entries = ["a", "b", "c"];
        var poses = evaluated.Split('|').SelectMany(group => group.Split(' ').Select((name, i) => (Name: name, Own: i == 0))).ToList();
        var own = PlatformRide.OwnPoses(entries, poses, pose => pose.Name);
        Assert.Equal(entries, own.Select(pose => pose.Name).ToArray());
        Assert.All(own, pose => Assert.True(pose.Own));
    }

    [Fact]
    public void AnAbsentChannelKeepsTheRestPose()
    {
        var rest = Matrix4x4.CreateTranslation(1, 2, 3);
        var absent = new Vector3(-float.MaxValue);
        Assert.Equal(rest, PlatformRide.Local(rest, absent, new Vector4(-float.MaxValue), -float.MaxValue));
    }

    [Fact]
    public void ASnappingUpwardPlatformLiftsABodyItEngulfsInsteadOfLeavingItInside()
    {
        var snapUp = new PlatformPart(Min, Max, Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, 74f, 0));
        var standingOnHatch = new Vector3(0, 74.4f, 0);
        Assert.Equal(standingOnHatch, PlatformRide.Carry(standingOnHatch, [snapUp]));
        var lifted = PlatformRide.LiftIfInside(standingOnHatch, [snapUp]);
        Assert.Equal(75.02f, lifted.Y, 0.001f);
        Assert.Equal(0f, lifted.X);
        Assert.Equal(0f, lifted.Z);
    }

    [Fact]
    public void LiftIfInsideIgnoresDescendingOrUnrelatedBodies()
    {
        var dropDown = new PlatformPart(Min, Max, Matrix4x4.CreateTranslation(0, 20f, 0), Matrix4x4.CreateTranslation(0, 18f, 0));
        Assert.Equal(new Vector3(0, 18.4f, 0), PlatformRide.LiftIfInside(new Vector3(0, 18.4f, 0), [dropDown]));

        var snapUp = new PlatformPart(Min, Max, Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, 74f, 0));
        Assert.Equal(new Vector3(5, 74.4f, 0), PlatformRide.LiftIfInside(new Vector3(5, 74.4f, 0), [snapUp]));
        Assert.Equal(new Vector3(0, 76f, 0), PlatformRide.LiftIfInside(new Vector3(0, 76f, 0), [snapUp]));
    }
}
}
