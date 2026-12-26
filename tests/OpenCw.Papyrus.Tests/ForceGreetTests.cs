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

    [Fact]
    public void TheGreetTopicIsTheForceGreetNodesFirstInput()
    {
        var topic = new PackageTopic(1, 0, null, "HELO");
        var input = new PackageProcedureInput("Topic", 0, 0, 4, "", 0, default, false, 0, 0, 0f,
            null, null, null, null, null, topic, false);
        var nodes = new[]
        {
            Node("Sequence", PackageBranchType.Sequence, 1, 2),
            Node("Travel", PackageBranchType.Procedure),
            Node("ForceGreet", PackageBranchType.Procedure) with { InputBindings = new byte[] { 4 } },
        };
        var tree = new PackageProcedureTree(true, 0, 0, null, new[] { input }, nodes, 3, null, false);

        Assert.Equal(topic, PackageTreeConditions.GreetTopicOf(tree, nodes[1]));
        Assert.Null(PackageTreeConditions.GreetTopicOf(tree with { Inputs = Array.Empty<PackageProcedureInput>() }, nodes[1]));
        Assert.Null(PackageTreeConditions.GreetTopicOf(tree with { Nodes = new[] { nodes[1] } }, nodes[1]));
        Assert.Null(PackageTreeConditions.GreetTopicOf(tree, null));
    }

    [Fact]
    public void TheGreetTopicComesFromTheGreetLeafThatWasSelected()
    {
        var first = new PackageTopic(1, 0, null, "FIRST");
        var second = new PackageTopic(1, 1, null, "SECOND");
        var inputs = new[]
        {
            new PackageProcedureInput("Topic", 0, 0, 4, "", 0, default, false, 0, 0, 0f,
                null, null, null, null, null, first, false),
            new PackageProcedureInput("Topic", 0, 0, 5, "", 0, default, false, 0, 0, 0f,
                null, null, null, null, null, second, false),
        };
        var nodes = new[]
        {
            Node("Stacked", PackageBranchType.Stacked, 1, 2),
            Node("ForceGreet", PackageBranchType.Procedure) with { InputBindings = new byte[] { 4 } },
            Node("Sequence", PackageBranchType.Sequence, 3, 4),
            Node("Travel", PackageBranchType.Procedure),
            Node("ForceGreet", PackageBranchType.Procedure) with { InputBindings = new byte[] { 5 } },
        };
        var tree = new PackageProcedureTree(true, 0, 0, null, inputs, nodes, 3, null, false);

        Assert.Equal(first, PackageTreeConditions.GreetTopicOf(tree, nodes[1]));
        Assert.Equal(second, PackageTreeConditions.GreetTopicOf(tree, nodes[3]));
    }

    [Fact]
    public void TheGreetPlacesAreTheForceGreetNodesSecondAndThirdInputs()
    {
        var wait = new PackageLocation(0, (int)PackageLocationType.NearEditorLocation, 0, 0, null, null);
        var player = new PackageLocation(0, (int)PackageLocationType.NearPackageStart, 0, 500, null, null);
        var input = new PackageProcedureInput("Topic", 0, 0, 4, "", 0, default, false, 0, 0, 0f,
            null, null, null, null, null, null, false);
        var inputs = new[] { input, input with { Index = 5, Location = wait }, input with { Index = 6, Location = player } };
        var nodes = new[] { Node("ForceGreet", PackageBranchType.Procedure) with { InputBindings = new byte[] { 4, 5, 6 } } };
        var tree = new PackageProcedureTree(true, 0, 0, null, inputs, nodes, 3, null, false);

        Assert.Equal((wait, player), PackageTreeConditions.GreetPlacesOf(tree, nodes[0]));
        Assert.Equal(default, PackageTreeConditions.GreetPlacesOf(tree, null));
        Assert.True(PackageLocationConditions.Within(500, (500, 0)));
        Assert.False(PackageLocationConditions.Within(500, (501, 0)));
        Assert.True(PackageLocationConditions.Within(0, (100, 100)));
    }

    [Fact]
    public void ALaterGreetBranchWhoseConditionsFailIsPassedOver()
    {
        var closed = new BehaviorCondition(0, 0, 0, 0, 0, 0, 0, 0, -1, null, null);
        var topic = new PackageTopic(1, 1, null, "OPEN");
        var input = new PackageProcedureInput("Topic", 0, 0, 5, "", 0, default, false, 0, 0, 0f,
            null, null, null, null, null, topic, false);
        var nodes = new[]
        {
            Node("Sequence", PackageBranchType.Sequence, 1, 2, 3),
            Node("Travel", PackageBranchType.Procedure),
            Node("ForceGreet", PackageBranchType.Procedure) with { Conditions = new[] { closed } },
            Node("ForceGreet", PackageBranchType.Procedure) with { InputBindings = new byte[] { 5 } },
        };
        var tree = new PackageProcedureTree(true, 0, 0, null, new[] { input }, nodes, 3, null, false);

        Assert.Equal(topic, PackageTreeConditions.GreetTopicOf(tree, nodes[1], _ => RuleVerdict.False));
        Assert.False(PackageTreeConditions.GreetsOnArrival(tree with { Nodes = nodes[..3] }, nodes[1], _ => RuleVerdict.False));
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
