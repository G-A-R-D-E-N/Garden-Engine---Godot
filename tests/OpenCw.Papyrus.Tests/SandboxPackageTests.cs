using OpenCommonwealth;
using Radicle.Interop;
using Xunit;
using PackageBranchType = Radicle.Interop.Native.PackageBranchType;

namespace OpenCw.Papyrus.Tests;

public sealed class SandboxPackageTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASandboxReadsWhetherItMayWander(bool allowed)
    {
        var leaf = new PackageProcedureNode(true, "Sandbox", 0, 0, null, 0, 0, Array.Empty<nuint>(),
            PackageBranchType.Procedure, null, null, new byte[] { 0, 1, 2, 3, 4, 5, 6 }, Array.Empty<BehaviorCondition>());
        PackageProcedureInput[] inputs =
        [
            new("", 0, 0, 0, "", 0, default, false, 0, 0, 0f, null, null, null, new PackageLocation(0, 0, 0, 512, null, null), null, null, false),
            new("", 0, 0, 6, "", 0, default, allowed, 0, 0, 0f, null, null, null, null, null, null, false),
        ];
        var tree = new PackageProcedureTree(true, 0, 0, null, inputs, [leaf], 3, null, false);

        Assert.Equal(allowed, PackageTreeConditions.SandboxOf(tree, leaf)!.AllowWandering);
    }
}
