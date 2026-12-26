using System;
using System.IO;
using OpenCommonwealth.Editor.Assets;
using Xunit;

namespace OpenCw.Ui.Tests.EditorStudio.Assets;

public sealed class PbrmEditorBridgeTests : IDisposable
{
    private readonly string _tempRoot;

    public PbrmEditorBridgeTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"garden_pbrm_bridge_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup races.
        }
    }

    [Fact]
    public void BuildGuiLaunchPlan_ReportsHelpfulMessageWhenBinaryMissing()
    {
        var plan = PbrmEditorBridgeModel.BuildGuiLaunchPlan(_tempRoot, "materials/weapons/10mm.bgsm");

        Assert.False(plan.IsAvailable);
        Assert.Null(plan.ExecutablePath);
        Assert.Single(plan.Arguments);
        Assert.Equal("materials/weapons/10mm.bgsm", plan.Arguments[0]);
        Assert.Contains("CMake", plan.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildGuiLaunchPlan_FindsVendoredBinaryFromRepoOrOpencwRoot()
    {
        var binDir = Path.Combine(
            _tempRoot,
            "opencw", "addons", "garden_engine_tools", "tools", "pbrm_editor", "build", "Release");
        Directory.CreateDirectory(binDir);
        var exePath = Path.Combine(binDir, "pbrm_editor.exe");
        File.WriteAllBytes(exePath, [0x4D, 0x5A]);

        var fromRepo = PbrmEditorBridgeModel.BuildGuiLaunchPlan(_tempRoot, "materials/test.pbrm");
        Assert.True(fromRepo.IsAvailable);
        Assert.Equal(Path.GetFullPath(exePath), fromRepo.ExecutablePath);

        var opencwDir = Path.Combine(_tempRoot, "opencw");
        var fromOpencw = PbrmEditorBridgeModel.BuildGuiLaunchPlan(opencwDir, null);
        Assert.True(fromOpencw.IsAvailable);
        Assert.Equal(Path.GetFullPath(exePath), fromOpencw.ExecutablePath);
        Assert.Empty(fromOpencw.Arguments);
    }
}
