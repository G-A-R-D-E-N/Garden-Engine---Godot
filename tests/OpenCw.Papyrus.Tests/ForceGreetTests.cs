using OpenCommonwealth;
using Radicle.Interop;
using Xunit;
using PackageBranchType = Radicle.Interop.Native.PackageBranchType;

namespace OpenCw.Papyrus.Tests;

public sealed class ForceGreetTests
{
    private static PackageProcedureNode Node(string name, PackageBranchType type, params nuint[] children) =>
        new(type == PackageBranchType.Procedure, name, 0, (uint)children.Length, null, 0, 0, children, type,
            null, null, Array.Empty<byte>(), Array.Empty<BehaviorCondition>());

    [Fact]
    public void OnlyTheTravelThatLeadsIntoAForceGreetGreets()
    {
        var nodes = new[]
        {
            Node("Stacked", PackageBranchType.Stacked, 1, 5),
            Node("Sequence", PackageBranchType.Sequence, 2, 4),
            Node("Simultaneous", PackageBranchType.Simultaneous, 3),
            Node("Travel", PackageBranchType.Procedure),
            Node("ForceGreet", PackageBranchType.Procedure),
            Node("Travel", PackageBranchType.Procedure),
        };
        var tree = new PackageProcedureTree(true, 0, 0, null, Array.Empty<PackageProcedureInput>(), nodes, 3, null, false);

        Assert.True(PackageTreeConditions.GreetsOnArrival(tree, nodes[3]));
        Assert.False(PackageTreeConditions.GreetsOnArrival(tree, nodes[5]));
    }

    [Theory]
    [InlineData(RuleVerdict.True, "ForceGreet", true)]
    [InlineData(RuleVerdict.Unevaluable, "ForceGreet", true)]
    [InlineData(RuleVerdict.False, "Travel", false)]
    public void AGreetBranchWithNoWalkGreetsUnlessItsConditionsFail(RuleVerdict verdict, string step, bool greets)
    {
        var near = new BehaviorCondition(0, 0, 0, 0, 0, 0, 0, 0, -1, null, null);
        var nodes = new[]
        {
            Node("Stacked", PackageBranchType.Stacked, 1, 4),
            Node("Simultaneous", PackageBranchType.Simultaneous, 2, 3) with { Conditions = new[] { near } },
            Node("ForceGreet", PackageBranchType.Procedure),
            Node("UseWeapon", PackageBranchType.Procedure),
            Node("Travel", PackageBranchType.Procedure),
        };
        var tree = new PackageProcedureTree(true, 0, 0, null, Array.Empty<PackageProcedureInput>(), nodes, 3, null, false);

        var leaf = PackageTreeConditions.SelectLeaf(tree, forced: false, _ => verdict).Leaf!;

        Assert.Equal(step, leaf.Name);
        Assert.Equal(greets, PackageTreeConditions.GreetsOnArrival(tree, leaf));
    }
}
