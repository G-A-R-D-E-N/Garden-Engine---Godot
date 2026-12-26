using OpenCommonwealth.Editor.World3D;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Editor.Tests.World3D;

public sealed class PieLaunchModelTests
{
    [Fact]
    public void BuildPlan_ValidInputsProduceNoWarnings()
    {
        var plan = PieLaunchModel.BuildPlan(
            cellFormKey: new FormKey("Fallout4.esm", 0x42),
            worldspaceFormKey: null,
            cameraPosition: new Vec3D(10f, 20f, 30f),
            cameraRotationRad: new Vec3D(0f, 1.5f, 0f),
            activePluginPath: @"E:\Mods\MyMod.esp",
            hasUnsavedEdits: false);

        Assert.True(plan.CanLaunch);
        Assert.True(plan.HasTargetLocation);
        Assert.False(plan.HasWarnings);
        Assert.Contains("CELL", PieLaunchModel.FormatStatusSummary(plan));
    }

    [Fact]
    public void BuildPlan_FlagsMissingTargetsAndUnsavedEdits()
    {
        var plan = PieLaunchModel.BuildPlan(
            cellFormKey: null,
            worldspaceFormKey: null,
            cameraPosition: Vec3D.Zero,
            cameraRotationRad: Vec3D.Zero,
            activePluginPath: null,
            hasUnsavedEdits: true,
            targetScenePath: "");

        Assert.True(plan.CanLaunch);
        Assert.False(plan.HasTargetLocation);
        Assert.True(plan.Warnings.Count >= 4);
        Assert.Contains("warning", PieLaunchModel.FormatStatusSummary(plan));
    }

    [Fact]
    public void BuildPlan_RejectsNonFiniteCameraPosition()
    {
        var plan = PieLaunchModel.BuildPlan(
            cellFormKey: new FormKey("Fallout4.esm", 1),
            worldspaceFormKey: null,
            cameraPosition: new Vec3D(float.NaN, 0f, 0f),
            cameraRotationRad: new Vec3D(float.PositiveInfinity, 0f, 0f),
            activePluginPath: "MyMod.esp");

        Assert.False(plan.CanLaunch);
        Assert.Equal(Vec3D.Zero, plan.SpawnRotationRad);
    }
}
