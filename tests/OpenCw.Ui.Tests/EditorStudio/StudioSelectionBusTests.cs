using System.Collections.Generic;
using OpenCommonwealth.Editor.Studio;
using Xunit;

namespace OpenCw.Editor.Tests;

public sealed class StudioSelectionBusTests
{
    [Fact]
    public void EventsFireOnlyOnActualChangeAndNormalizeWhitespace()
    {
        var bus = new StudioSelectionBus();
        var forms = new List<string?>();
        var cells = new List<string?>();
        var plugins = new List<string?>();
        var workspaces = new List<string?>();

        bus.FormSelected += forms.Add;
        bus.CellSelected += cells.Add;
        bus.ActivePluginChanged += plugins.Add;
        bus.WorkspaceChanged += workspaces.Add;

        bus.SelectForm(" 000014:Fallout4.esm ");
        bus.SelectForm("000014:fallout4.esm"); // same ignoring case
        bus.SelectCell("000123:Fallout4.esm");
        bus.SetActivePlugin("MyPatch.esp");
        bus.SetActivePlugin("mypatch.esp"); // same ignoring case
        bus.SetWorkspace("FormsAndData");
        bus.SetWorkspace("FormsAndData");
        bus.ClearSelection();

        Assert.Equal(new string?[] { "000014:Fallout4.esm", null }, forms);
        Assert.Equal(new string?[] { "000123:Fallout4.esm", null }, cells);
        Assert.Equal(new string?[] { "MyPatch.esp" }, plugins);
        Assert.Equal(new string?[] { "FormsAndData" }, workspaces);
    }
}
