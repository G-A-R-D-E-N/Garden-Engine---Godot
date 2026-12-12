using OpenCommonwealth;
using OpenCommonwealth.Services.Papyrus;
using Radicle.Interop;
using Xunit;
using PackageBranchType = Radicle.Interop.Native.PackageBranchType;

namespace OpenCw.Papyrus.Tests;

public sealed class PackageGuardTests
{
    [Fact]
    public void AGuardStepWatchesWithoutReplacingTheStepBesideIt()
    {
        var tree = Tree(
            Node("Simultaneous", PackageBranchType.Simultaneous, 1, 2),
            Node("GuardArea", PackageBranchType.Procedure),
            Node("Patrol", PackageBranchType.Procedure));

        var running = PackageTreeConditions.SelectLeaf(tree, forced: false, _ => RuleVerdict.True).Leaf!;

        Assert.Same(tree.Nodes[2], running);
        Assert.Same(tree.Nodes[1], PackageTreeConditions.GuardBeside(tree, running, _ => RuleVerdict.True));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AConditionedGuardRequiresAnAnswerOfTrue(bool onTheBranch)
    {
        var branch = Node("Simultaneous", PackageBranchType.Simultaneous, 1, 2);
        var guard = Node("GuardArea", PackageBranchType.Procedure);
        var tree = Tree(
            onTheBranch ? branch with { Conditions = new BehaviorCondition[1] } : branch,
            onTheBranch ? guard : guard with { Conditions = new BehaviorCondition[1] },
            Node("Sandbox", PackageBranchType.Procedure));

        Assert.Same(tree.Nodes[1], PackageTreeConditions.GuardBeside(tree, tree.Nodes[2], _ => RuleVerdict.True));
        Assert.Null(PackageTreeConditions.GuardBeside(tree, tree.Nodes[2], _ => RuleVerdict.Unevaluable));
        Assert.Null(PackageTreeConditions.GuardBeside(tree, tree.Nodes[2], _ => RuleVerdict.False));
    }

    [Fact]
    public void AStepOutsideTheGuardedBranchIsNotGuarded()
    {
        var tree = Tree(
            Node("Stacked", PackageBranchType.Stacked, 1, 4),
            Node("Simultaneous", PackageBranchType.Simultaneous, 2, 3),
            Node("GuardArea", PackageBranchType.Procedure),
            Node("Sleep", PackageBranchType.Procedure),
            Node("Sandbox", PackageBranchType.Procedure));

        Assert.Null(PackageTreeConditions.GuardBeside(tree, tree.Nodes[4], _ => RuleVerdict.True));
        Assert.Same(tree.Nodes[2], PackageTreeConditions.GuardBeside(tree, tree.Nodes[3], _ => RuleVerdict.True));
    }

    [Theory]
    [InlineData(false, true, true, true)]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, false)]
    public void AGuardKeepsTryingToWarnUntilTheWarningPlays(bool warned, bool inside, bool plays, bool expected)
    {
        var tried = false;
        Assert.Equal(expected, PackageTreeConditions.GuardWarned(warned, inside, () => { tried = true; return plays; }));
        Assert.Equal(inside && !warned, tried);
    }

    private static PackageProcedureNode Node(string name, PackageBranchType type, params nuint[] children) =>
        new(type == PackageBranchType.Procedure, name, 0, (uint)children.Length, null, 0, 0, children, type,
            null, null, Array.Empty<byte>(), Array.Empty<BehaviorCondition>());

    private static PackageProcedureTree Tree(params PackageProcedureNode[] nodes) =>
        new(true, 0, 0, null, Array.Empty<PackageProcedureInput>(), nodes, 3, null, false);
}
