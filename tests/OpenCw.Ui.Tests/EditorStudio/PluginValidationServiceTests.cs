using OpenCommonwealth.Editor.Studio;
using Radicle.Interop;
using Radicle.Interop.Native;
using Xunit;

namespace OpenCw.Editor.Tests;

public sealed class PluginValidationServiceTests
{
    private readonly PluginValidationService _service = new();

    [Fact]
    public void Validate_InMemoryMissingMasterAndSelfReference_ReportsErrors()
    {
        var info = new PluginInfo(
            Filename: "BrokenPatch.esp",
            Path: "C:\\Data\\BrokenPatch.esp",
            Kind: PluginKind.Full,
            MasterFlag: false,
            Localized: false,
            Masters: ["Fallout4.esm", "MissingMod.esp", "Fallout4.esm", "BrokenPatch.esp"],
            UnresolvedMasters: ["MissingMod.esp"]);

        var summary = _service.Validate(info, availablePlugins: ["Fallout4.esm", "BrokenPatch.esp"]);

        Assert.False(summary.IsValid);
        Assert.Contains(summary.Findings, f => f.Code == "MISSING_MASTER" && f.Severity == ValidationSeverity.Error);
        Assert.Contains(summary.Findings, f => f.Code == "SELF_MASTER" && f.Severity == ValidationSeverity.Error);
        Assert.Contains(summary.Findings, f => f.Code == "DUPLICATE_MASTER" && f.Severity == ValidationSeverity.Warning);
        Assert.True(summary.ErrorCount >= 2);
        Assert.Equal(1, summary.WarningCount);
    }

    [Fact]
    public void Validate_InMemoryEslOutOfRangeFormId_ReportsError()
    {
        var info = new PluginInfo(
            Filename: "LightPatch.esl",
            Path: "C:\\Data\\LightPatch.esl",
            Kind: PluginKind.Light,
            MasterFlag: true,
            Localized: false,
            Masters: ["Fallout4.esm"],
            UnresolvedMasters: []);

        var ownedKeys = new[]
        {
            "000800:LightPatch.esl", // valid ESL range
            "001000:LightPatch.esl", // exceeds 4095
            "000014:Fallout4.esm",   // override of master, not owned by ESL
        };

        var summary = _service.Validate(info, ownedKeys, availablePlugins: ["Fallout4.esm", "LightPatch.esl"]);

        Assert.False(summary.IsValid);
        Assert.Single(summary.Findings, f => f.Code == "ESL_FORMID_OUT_OF_RANGE");
    }

    [Fact]
    public void Validate_RealEmptyPluginFile_IsValid()
    {
        using var plugin = PluginFile.Create("CleanPatch.esp");
        var summary = _service.Validate(plugin, "CleanPatch.esp", availablePlugins: ["Fallout4.esm", "CleanPatch.esp"]);

        Assert.True(summary.IsValid);
        Assert.Equal(0, summary.ErrorCount);
        Assert.Equal(0, summary.WarningCount);
    }

    [Fact]
    public void Validate_RealPluginWithMissingMaster_ReportsError()
    {
        using var plugin = PluginFile.Create("NeedsMaster.esp");
        plugin.AddMaster("Fallout4.esm");

        var summary = _service.Validate(plugin, "NeedsMaster.esp", availablePlugins: ["NeedsMaster.esp"]);

        Assert.False(summary.IsValid);
        Assert.Contains(summary.Findings, f => f.Code == "MISSING_MASTER");
    }
}
