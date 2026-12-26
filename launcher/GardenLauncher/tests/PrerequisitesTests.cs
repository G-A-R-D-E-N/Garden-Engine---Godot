using Xunit;

namespace OpenCommonwealth.Launcher.Tests;

public sealed class PrerequisitesTests
{
    [Theory]
    [InlineData(false, true, true, "Get Git")]
    [InlineData(true, true, false, "Get VC++")]
    [InlineData(true, true, true, null)]
    [InlineData(true, false, false, null)]
    public void FirstMissingNamesTheToolToInstall(bool gitRuns, bool isWindows, bool dllsPresent, string? button)
    {
        Assert.Equal(button, Prerequisites.FirstMissing(gitRuns, isWindows, _ => dllsPresent)?.Button);
    }
}
