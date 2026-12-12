using OpenCommonwealth;
using OpenCommonwealth.Services.Papyrus;
using Radicle.Interop;
using Xunit;
using PackageBranchType = Radicle.Interop.Native.PackageBranchType;
using Vector3 = System.Numerics.Vector3;

namespace OpenCw.Papyrus.Tests;

public sealed class PackageFlightTests
{
    private const float Meter = OpenCommonwealth.Services.WorldScale.Fo4UnitsPerMeter;

    [Fact]
    public void AHoverReadsItsHeightFromTheSecondSlot()
    {
        var leaf = Node("Hover", PackageBranchType.Procedure) with { InputBindings = new byte[] { 1, 2 } };
        var tree = Tree(leaf) with { Inputs = [Input(2, 10f * Meter)] };

        var flight = PackageTreeConditions.FlightOf(tree, leaf);

        Assert.Equal(10f, flight.HeightMeters, 3);
        Assert.Equal(0f, flight.RingMeters);
    }

    [Fact]
    public void AnOrbitFliesBetweenItsTwoRadiiInItsDirection()
    {
        var leaf = Node("Orbit", PackageBranchType.Procedure) with { InputBindings = new byte[] { 0, 1, 4, 6, 8 } };
        var tree = Tree(leaf) with
        {
            Inputs = [Input(1, 30f * Meter), Input(4, 80f * Meter), Input(6, 50f * Meter), Input(8, -1f)],
        };

        var flight = PackageTreeConditions.FlightOf(tree, leaf);

        Assert.Equal(55f, flight.RingMeters, 3);
        Assert.Equal(50f, flight.HeightMeters, 3);
        Assert.Equal(-1, flight.Turn);
    }

    [Fact]
    public void AFlightStepWithAnUnansweredConditionLeavesTheTravelToRun()
    {
        var tree = Tree(
            Node("Sequence", PackageBranchType.Sequence, 1, 2),
            Node("Hover", PackageBranchType.Procedure) with { Conditions = new BehaviorCondition[1] },
            Node("Travel", PackageBranchType.Procedure));

        Assert.Same(tree.Nodes[2], PackageTreeConditions.SelectLeaf(tree, forced: false, _ => RuleVerdict.Unevaluable).Leaf);
        Assert.Same(tree.Nodes[1], PackageTreeConditions.SelectLeaf(tree, forced: false, _ => RuleVerdict.True).Leaf);
    }

    [Fact]
    public void AHoverClimbsToItsHeightAndStopsThere()
    {
        var flight = new PackageFlight(10f);

        var first = flight.Next(Vector3.Zero, Vector3.Zero, 4f);
        var last = flight.Next(flight.Next(first, Vector3.Zero, 4f), Vector3.Zero, 4f);

        Assert.Equal(new Vector3(0f, 4f, 0f), first);
        Assert.Equal(flight.Station(Vector3.Zero), last);
    }

    [Fact]
    public void AnOrbitStaysOnItsRingAndTurnsTheWayItWasTold()
    {
        var start = new Vector3(20f, 5f, 0f);

        var one = new PackageFlight(5f, 20f, 1).Next(start, Vector3.Zero, 2f);
        var other = new PackageFlight(5f, 20f, -1).Next(start, Vector3.Zero, 2f);

        Assert.Equal(20f, MathF.Sqrt(one.X * one.X + one.Z * one.Z), 3);
        Assert.Equal(5f, one.Y, 3);
        Assert.True(one.Z > 0f);
        Assert.True(other.Z < 0f);
    }

    [Fact]
    public void AnOrbitFliesInFromOutsideNoFasterThanItCan()
    {
        var start = new Vector3(100f, 5f, 0f);

        var next = new PackageFlight(5f, 20f).Next(start, Vector3.Zero, 2f);

        Assert.Equal(2f, Vector3.Distance(start, next), 3);
        Assert.True(next.X < start.X);
    }

    private static PackageProcedureInput Input(byte index, float real) =>
        new("", 0, 0, index, "", 0, default, false, 0, 0, real, null, null, null, null, null, null, false);

    private static PackageProcedureNode Node(string name, PackageBranchType type, params nuint[] children) =>
        new(type == PackageBranchType.Procedure, name, 0, (uint)children.Length, null, 0, 0, children, type,
            null, null, Array.Empty<byte>(), Array.Empty<BehaviorCondition>());

    private static PackageProcedureTree Tree(params PackageProcedureNode[] nodes) =>
        new(true, 0, 0, null, Array.Empty<PackageProcedureInput>(), nodes, 3, null, false);
}
