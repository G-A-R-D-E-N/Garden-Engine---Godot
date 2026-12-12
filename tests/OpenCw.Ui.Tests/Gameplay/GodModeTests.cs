using OpenCommonwealth.Services.Combat;
using Xunit;

namespace OpenCw.Ui.Tests;

[CollectionDefinition(nameof(GodModeTests), DisableParallelization = true)]
[Collection(nameof(GodModeTests))]
public sealed class GodModeTests
{
    [Fact]
    public void GodModeBlocksDamageUntilALoadOrNewGame()
    {
        var vitals = PlayerHealth.Attach(100, 100, 50, 50)!;
        PlayerHealth.GodMode = true;
        vitals.AddHealth(-30);
        Assert.Equal(100, vitals.Health);
        PlayerHealth.ApplySnapshot(vitals.Capture());
        Assert.False(PlayerHealth.GodMode);
        PlayerHealth.GodMode = true;
        PlayerHealth.Detach();
        Assert.False(PlayerHealth.GodMode);
        vitals.AddHealth(-30);
        Assert.Equal(70, vitals.Health);
    }
}
