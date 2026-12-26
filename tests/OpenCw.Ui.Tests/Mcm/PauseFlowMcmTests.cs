using System.Linq;
using OpenCommonwealth.Services.Ui.Flow;
using Xunit;

namespace OpenCw.Ui.Tests.Mcm;

public sealed class PauseFlowMcmTests
{
    [Fact]
    public void Refresh_ExcludesModConfigAndGameEditor_WhenUnavailable()
    {
        var model = new PauseFlowModel(includeGallery: false, includeServices: false, includeCharacter: false);
        model.SaveAvailable = true;
        model.ModConfigAvailable = false;
        model.GameEditorAvailable = false;
        model.Refresh(hasSaves: true);

        Assert.DoesNotContain(model.Entries, e => e.Action == PauseAction.ModConfig);
        Assert.DoesNotContain(model.Entries, e => e.Action == PauseAction.GameEditor);
        Assert.Equal(PauseAction.SaveGame, model.Entries[0].Action);
        Assert.Equal(PauseAction.LoadGame, model.Entries[1].Action);
        Assert.Equal(PauseAction.Settings, model.Entries[2].Action);
    }

    [Fact]
    public void Refresh_PlacesModConfigAtTopAndGameEditorRightBelow_WhenBothAvailable()
    {
        var model = new PauseFlowModel(includeGallery: false, includeServices: false, includeCharacter: false);
        model.SaveAvailable = true;
        model.LoadOrderAvailable = true;
        model.ModConfigAvailable = true;
        model.GameEditorAvailable = true;
        model.Refresh(hasSaves: true);

        Assert.Equal(PauseAction.ModConfig, model.Entries[0].Action);
        Assert.Equal("Mod Configuration", model.Entries[0].Label);
        Assert.True(model.Entries[0].Enabled);

        Assert.Equal(PauseAction.GameEditor, model.Entries[1].Action);
        Assert.Equal("Game Editor", model.Entries[1].Label);
        Assert.True(model.Entries[1].Enabled);

        var actions = model.Entries.Select(e => e.Action).ToList();
        Assert.True(actions.IndexOf(PauseAction.SaveGame) > 1);
        Assert.True(actions.IndexOf(PauseAction.LoadOrder) > actions.IndexOf(PauseAction.Settings));
    }

    [Fact]
    public void Refresh_PlacesGameEditorAtTop_WhenModConfigUnavailable()
    {
        var model = new PauseFlowModel(includeGallery: false, includeServices: false, includeCharacter: false);
        model.SaveAvailable = true;
        model.ModConfigAvailable = false;
        model.GameEditorAvailable = true;
        model.Refresh(hasSaves: true);

        Assert.Equal(PauseAction.GameEditor, model.Entries[0].Action);
        Assert.Equal("Game Editor", model.Entries[0].Label);
        Assert.True(model.Entries[0].Enabled);
        Assert.DoesNotContain(model.Entries, e => e.Action == PauseAction.ModConfig);
    }

    [Fact]
    public void ActivateAndBack_TransitionsModConfigAndGameEditorCleanly()
    {
        var model = new PauseFlowModel(includeGallery: false, includeServices: false, includeCharacter: false);
        model.ModConfigAvailable = true;
        model.GameEditorAvailable = true;
        Assert.True(model.Open(hasSaves: false));
        Assert.Equal(PauseFlowState.Pause, model.State);

        Assert.True(model.Select(PauseAction.ModConfig));
        var modConfig = model.Activate();
        Assert.NotNull(modConfig);
        Assert.Equal(PauseAction.ModConfig, modConfig!.Action);
        Assert.Equal(PauseFlowState.ModConfig, model.State);

        Assert.True(model.Back());
        Assert.Equal(PauseFlowState.Pause, model.State);

        Assert.True(model.Select(PauseAction.GameEditor));
        var gameEditor = model.Activate();
        Assert.NotNull(gameEditor);
        Assert.Equal(PauseAction.GameEditor, gameEditor!.Action);
        Assert.Equal(PauseFlowState.GameEditor, model.State);

        Assert.True(model.Back());
        Assert.Equal(PauseFlowState.Pause, model.State);

        Assert.True(model.Back());
        Assert.Equal(PauseFlowState.Closed, model.State);
    }
}
