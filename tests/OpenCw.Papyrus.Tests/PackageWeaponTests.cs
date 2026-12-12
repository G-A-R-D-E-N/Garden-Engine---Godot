using OpenCommonwealth;
using OpenCommonwealth.Services.Papyrus;
using Radicle.Interop;
using Xunit;
using PackageBranchType = Radicle.Interop.Native.PackageBranchType;

namespace OpenCw.Papyrus.Tests;

public sealed class PackageWeaponTests
{
    [Fact]
    public void TheWeaponStepReadsItsSettingsByBindingPosition()
    {
        byte[] bindings = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 15, 16, 17, 19, 20, 23];
        var leaf = Node("UseWeapon", PackageBranchType.Procedure) with { InputBindings = bindings };
        var tree = Tree(leaf) with
        {
            Inputs = [Input(5, flag: true), Input(9, real: 2f), Input(10, real: 4f), Input(11, count: 3), Input(12, count: 2), Input(13, count: 5), Input(16, flag: true)],
        };

        Assert.Equal(new PackageWeaponUse(true, true, 2f, 4f, 3, 2, 5), PackageTreeConditions.WeaponUseOf(tree, leaf));
    }

    [Fact]
    public void ATravelInASequenceLeadsIntoItsWeaponStep()
    {
        var tree = Tree(
            Node("Sequence", PackageBranchType.Sequence, 1, 2),
            Node("Travel", PackageBranchType.Procedure),
            Node("UseWeapon", PackageBranchType.Procedure));

        Assert.Same(tree.Nodes[1], PackageTreeConditions.SelectLeaf(tree, forced: false, _ => RuleVerdict.True).Leaf);
        Assert.Same(tree.Nodes[2], PackageTreeConditions.StepAfter(tree, tree.Nodes[1], _ => RuleVerdict.True));
    }

    [Fact]
    public void AWeaponStepBesideOtherStepsIsLeftToThem()
    {
        var tree = Tree(
            Node("Simultaneous", PackageBranchType.Simultaneous, 1, 2),
            Node("UseWeapon", PackageBranchType.Procedure),
            Node("Travel", PackageBranchType.Procedure));

        var selected = PackageTreeConditions.SelectLeaf(tree, forced: false, _ => RuleVerdict.True);
        Assert.False(selected.Legacy);
        Assert.NotNull(selected.Leaf);
        Assert.Same(tree.Nodes[2], selected.Leaf);
        Assert.NotSame(tree.Nodes[1], selected.Leaf);
        Assert.Equal("Travel", selected.Leaf?.Name);
    }

    [Fact]
    public void AWeaponStepBesideStepsWithNoOtherEligibleLeafFallsBack()
    {
        var tree = Tree(
            Node("Simultaneous", PackageBranchType.Simultaneous, 1, 2),
            Node("UseWeapon", PackageBranchType.Procedure),
            Node("Wait", PackageBranchType.Procedure));

        var selected = PackageTreeConditions.SelectLeaf(tree, forced: false, _ => RuleVerdict.True);
        Assert.False(selected.Legacy);
        Assert.Same(tree.Nodes[2], selected.Leaf);
        Assert.NotSame(tree.Nodes[1], selected.Leaf);
        Assert.Equal("Wait", selected.Leaf?.Name);
    }

    [Fact]
    public void AWeaponStepOnItsOwnIsRun()
    {
        var tree = Tree(Node("Random", PackageBranchType.Stacked, 1), Node("UseWeapon", PackageBranchType.Procedure));

        Assert.Same(tree.Nodes[1], PackageTreeConditions.SelectLeaf(tree, forced: false, _ => RuleVerdict.True).Leaf);
    }

    [Fact]
    public void VolleysPauseBetweenThemAndStopAfterTheirCount()
    {
        var volleys = new WeaponVolleys(new PackageWeaponUse(InVolleys: true, WaitMin: 3f, WaitMax: 3f, Volleys: 2, ShotsMin: 2, ShotsMax: 2), 0.5f, new Random(1));

        float?[] gaps = [volleys.AfterShot(), volleys.AfterShot(), volleys.AfterShot(), volleys.AfterShot()];

        Assert.Equal(new float?[] { 0.5f, 3f, 0.5f, null }, gaps);
    }

    [Fact]
    public void WithoutVolleysTheWeaponKeepsItsOwnPace()
    {
        var volleys = new WeaponVolleys(new PackageWeaponUse(Volleys: 1), 0.5f, new Random(1));

        Assert.Equal(0.5f, volleys.AfterShot());
        Assert.Equal(0.5f, volleys.AfterShot());
    }

    [Theory]
    [InlineData(float.NaN, 3f, 0.5f)]
    [InlineData(-5f, float.PositiveInfinity, 0f)]
    [InlineData(3f, float.NaN, float.NaN)]
    public void BadNumbersFromARecordStillLeaveAGapBetweenShots(float waitMin, float waitMax, float shotSeconds)
    {
        var volleys = new WeaponVolleys(new PackageWeaponUse(InVolleys: true, WaitMin: waitMin, WaitMax: waitMax, Volleys: -1), shotSeconds, new Random(1));

        for (var shot = 0; shot < 3; shot++)
            Assert.True(volleys.AfterShot() is { } gap && float.IsFinite(gap) && gap > 0f);
    }

    private static PackageProcedureInput Input(byte index, bool flag = false, int count = 0, float real = 0f) =>
        new("", 0, 0, index, "", 0, default, flag, count, 0, real, null, null, null, null, null, null, false);

    private static PackageProcedureNode Node(string name, PackageBranchType type, params nuint[] children) =>
        new(type == PackageBranchType.Procedure, name, 0, (uint)children.Length, null, 0, 0, children, type,
            null, null, Array.Empty<byte>(), Array.Empty<BehaviorCondition>());

    private static PackageProcedureTree Tree(params PackageProcedureNode[] nodes) =>
        new(true, 0, 0, null, Array.Empty<PackageProcedureInput>(), nodes, 3, null, false);
}
