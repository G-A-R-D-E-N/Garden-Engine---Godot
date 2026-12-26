using OpenCommonwealth.Services.Simulation;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class AutosaveTriggerTests
{
    [Theory]
    [InlineData(AutosaveTrigger.LevelUp, 0, true)]
    [InlineData(AutosaveTrigger.Workshop, 0, false)]
    [InlineData(AutosaveTrigger.Workshop, 1, true)]
    public void WorkshopExitSavesOnlyWhenItsIniSettingAllows(AutosaveTrigger trigger, int onExit, bool saves)
    {
        var service = new AutosaveCellResetService(null, setting: name => name == "bWorkshopAutoSaveOnExit:Workshop" ? onExit : null);

        var decision = service.EvaluateAutosave(trigger, AutosavePreferences.Default, inCombat: true, playerDead: false);

        Assert.Equal(saves, decision.ShouldSave);
    }
}
