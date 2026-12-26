using OpenCommonwealth.Editor.Forms;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Editor.Tests.Forms;

public sealed class ConflictMatrixModelTests
{
    private static readonly FormKey SampleKey = new("Fallout4.esm", 0x000123);

    [Fact]
    public void ClassifyField_IdentifiesIdenticalOverrideAndConflict()
    {
        Assert.Equal(FieldConflictStatus.Identical, ConflictMatrixModel.ClassifyField(["100"]));
        Assert.Equal(FieldConflictStatus.Identical, ConflictMatrixModel.ClassifyField(["100", "100", "100"]));
        Assert.Equal(FieldConflictStatus.Override, ConflictMatrixModel.ClassifyField(["100", "150"]));
        Assert.Equal(FieldConflictStatus.Override, ConflictMatrixModel.ClassifyField(["100", "150", "150"]));
        Assert.Equal(FieldConflictStatus.Conflict, ConflictMatrixModel.ClassifyField(["100", "150", "200"]));
        Assert.Equal(FieldConflictStatus.Conflict, ConflictMatrixModel.ClassifyField(["100", "150", "100"]));
    }

    [Fact]
    public void Build_OrdersPluginsMarksWinnerAndCountsStatuses()
    {
        var versions = new[]
        {
            new RecordPluginVersion("PatchB.esp", LoadOrderIndex: 2, IsWinner: false, new Dictionary<string, string?>
            {
                ["EDID"] = "IronSword",
                ["DATA\\Damage"] = "30",
                ["DATA\\Value"] = "50",
            }),
            new RecordPluginVersion("Fallout4.esm", LoadOrderIndex: 0, IsWinner: false, new Dictionary<string, string?>
            {
                ["EDID"] = "IronSword",
                ["DATA\\Damage"] = "15",
                ["DATA\\Value"] = "40",
            }),
            new RecordPluginVersion("PatchA.esp", LoadOrderIndex: 1, IsWinner: false, new Dictionary<string, string?>
            {
                ["EDID"] = "IronSword",
                ["DATA\\Damage"] = "22",
                ["DATA\\Value"] = "50",
            }),
        };

        var matrix = ConflictMatrixModel.Build(SampleKey, "WEAP", versions);

        Assert.Equal("Fallout4.esm", matrix.Plugins[0].PluginName);
        Assert.Equal("PatchB.esp", matrix.WinningPlugin?.PluginName);
        Assert.True(matrix.Plugins[^1].IsWinner);
        Assert.Equal(2, matrix.OverridingPlugins.Count);

        Assert.Equal(1, matrix.IdenticalCount);
        Assert.Equal(1, matrix.OverrideCount);
        Assert.Equal(1, matrix.ConflictCount);

        Assert.Equal(FieldConflictStatus.Identical, matrix.GetRow("EDID")?.Status);
        Assert.Equal(FieldConflictStatus.Override, matrix.GetRow("DATA\\Value")?.Status);
        Assert.Equal(FieldConflictStatus.Conflict, matrix.GetRow("DATA\\Damage")?.Status);
    }

    [Fact]
    public void CreateCopyPlans_GenerateOverrideAndNewSnapshots()
    {
        var matrix = ConflictMatrixModel.Build(SampleKey, "WEAP", [
            new RecordPluginVersion("Fallout4.esm", 0, false, new Dictionary<string, string?>
            {
                ["EDID"] = "PipeGun",
                ["DATA\\Damage"] = "13",
            }),
            new RecordPluginVersion("BalanceMod.esp", 1, true, new Dictionary<string, string?>
            {
                ["EDID"] = "PipeGun",
                ["DATA\\Damage"] = "19",
            }),
        ]);

        var overridePlan = matrix.CreateCopyAsOverridePlan("MyPatch.esp");
        Assert.False(overridePlan.IsNew);
        Assert.Equal("BalanceMod.esp", overridePlan.SourcePlugin);
        Assert.Equal("MyPatch.esp", overridePlan.TargetPlugin);
        Assert.Equal("19", overridePlan.FieldSnapshot["DATA\\Damage"]);

        var newPlan = matrix.CreateCopyAsNewPlan("MyPatch.esp", "PipeGun_Custom");
        Assert.True(newPlan.IsNew);
        Assert.Equal("PipeGun_Custom", newPlan.SuggestedEditorId);
        Assert.Equal("PipeGun_Custom", newPlan.FieldSnapshot["EDID"]);
    }
}
