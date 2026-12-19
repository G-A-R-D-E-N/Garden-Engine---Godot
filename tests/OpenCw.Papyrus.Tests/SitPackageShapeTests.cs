using OpenCommonwealth;
using Radicle.Interop;
using Xunit;
using PackageBranchType = Radicle.Interop.Native.PackageBranchType;
using PackageInputValueKind = Radicle.Interop.Native.PackageInputValueKind;

namespace OpenCw.Papyrus.Tests;

public sealed class SitPackageShapeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStackedWalkToOwnSpotThenSitPackageHoldsPositionOrSitsOnItsReference(bool walkFirst)
    {
        BehaviorCondition[] walkGate = [Row()];
        BehaviorCondition[] sitGate = [Row()];
        BehaviorCondition[] eatGate = [Row()];
        var tree = new PackageProcedureTree(true, 0, 0, null,
        [
            Input(0, PackageInputValueKind.Target, target: new PackageTarget(0, (int)PackageTargetType.SpecificReference, 0x3F8AF, 0, new FormKey("Fallout4.esm", 0x3F8AF))),
            Input(6, PackageInputValueKind.Target, target: new PackageTarget(0, (int)PackageTargetType.ObjectType, 15, 0, null)),
            Input(10, PackageInputValueKind.Location, location: new PackageLocation(0, (int)PackageLocationType.NearSelf, 0, null, null, null)),
        ],
        [
            Node(false, "Stacked", PackageBranchType.Stacked, [1, 2], [], []),
            Node(true, "Travel", PackageBranchType.Procedure, [], [10, 255], walkGate),
            Node(false, "Sequence", PackageBranchType.Sequence, [3, 4], [], sitGate),
            Node(true, "Sit", PackageBranchType.Procedure, [], [0], []),
            Node(false, "Simultaneous", PackageBranchType.Simultaneous, [5, 6, 7], [], []),
            Node(true, "Sit", PackageBranchType.Procedure, [], [0], []),
            Node(true, "Wait", PackageBranchType.Procedure, [], [1, 2], []),
            Node(true, "Eat", PackageBranchType.Procedure, [], [6, 8], eatGate),
        ], 8, null, false);

        var asked = new List<IReadOnlyList<BehaviorCondition>>();
        var leaf = PackageTreeConditions.SelectLeaf(tree, forced: false, rows =>
        {
            asked.Add(rows);
            return ReferenceEquals(rows, walkGate) && !walkFirst ? RuleVerdict.False : RuleVerdict.True;
        }).Leaf;

        Assert.DoesNotContain(asked, rows => ReferenceEquals(rows, eatGate));
        if (walkFirst)
        {
            Assert.Same(tree.Nodes[1], leaf);
            Assert.True(PackageTreeTravel.Destination(tree, leaf) is { } place && PackageTreeTravel.IsOwnPosition(place));
            return;
        }
        Assert.Same(tree.Nodes[3], leaf);
        Assert.Contains(asked, rows => ReferenceEquals(rows, sitGate));
        Assert.Equal((byte)0, leaf!.InputBindings[0]);
    }

    private static BehaviorCondition Row() => new(0, 0, 14, 0, 0, 0, 0, 0, 0, null, null);

    private static PackageProcedureNode Node(bool leaf, string name, PackageBranchType type, nuint[] children, byte[] bindings, BehaviorCondition[] gate) =>
        new(leaf, name, (uint)gate.Length, (uint)children.Length, null, 0, 0, children, type, null, null, bindings, gate);

    private static PackageProcedureInput Input(byte index, PackageInputValueKind kind, PackageLocation? location = null, PackageTarget? target = null) =>
        new("", 0, 0, index, "", 0, kind, false, 0, 0, 0f, null, null, null, location, target, null, false);
}
