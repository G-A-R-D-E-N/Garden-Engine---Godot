using OpenCommonwealth.Editor.Studio;
using OpenCommonwealth.Editor.World3D;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Editor.Tests.World3D;

public sealed class CellWorldPropertiesModelTests
{
    [Fact]
    public void DirtyTracking_Reset_And_Commit_WorkAsExpected()
    {
        var seed = new CellWorldPropertiesSnapshot(
            EditorId: "TestInterior01",
            Name: "Test Interior",
            LightingTemplate: "LT_Default",
            WaterHeight: -10f,
            AcousticSpace: "AS_Room",
            MusicType: "MU_Calm",
            EncounterZone: "EZ_None",
            ImageSpace: "IS_Default",
            Climate: "CL_Default",
            Weather: "WT_Clear");

        var model = new CellWorldPropertiesModel(new FormKey("TestMod.esp", 5), CellWorldRecordKind.Cell, seed);
        Assert.False(model.IsDirty);
        Assert.Equal(0, model.DirtyFieldCount);

        Assert.True(model.SetFieldString(CellWorldPropertiesModel.FieldName, "Updated Interior"));
        Assert.True(model.SetWaterHeight(24.5f));
        Assert.True(model.IsDirty);
        Assert.Equal(2, model.DirtyFieldCount);
        Assert.True(model.IsFieldDirty(CellWorldPropertiesModel.FieldName));
        Assert.True(model.IsFieldDirty(CellWorldPropertiesModel.FieldWaterHeight));
        Assert.False(model.IsFieldDirty(CellWorldPropertiesModel.FieldClimate));

        model.Reset();
        Assert.False(model.IsDirty);
        Assert.Equal("Test Interior", model.Name);
        Assert.Equal(-10f, model.WaterHeight);

        Assert.True(model.SetFieldString(CellWorldPropertiesModel.FieldWeather, "WT_Rain"));
        Assert.True(model.DirtyFieldPaths().ContainsKey("WNAM"));
        model.MarkCommitted();
        Assert.False(model.IsDirty);
        Assert.Equal("WT_Rain", model.Weather);
    }

    [Fact]
    public void SetFieldString_RejectsInvalidWaterHeight()
    {
        var model = new CellWorldPropertiesModel();
        Assert.False(model.SetFieldString(CellWorldPropertiesModel.FieldWaterHeight, "not-a-number"));
        Assert.False(model.IsDirty);
    }

    [Fact]
    public void PropertyEditCommand_CoalescesAndUndoes()
    {
        var journal = new EditJournal();
        var model = new CellWorldPropertiesModel(new FormKey("TestMod.esp", 9), CellWorldRecordKind.Worldspace);

        journal.Execute(model.CreateEditCommand(CellWorldPropertiesModel.FieldEditorId, "W"));
        journal.Execute(model.CreateEditCommand(CellWorldPropertiesModel.FieldEditorId, "World"));
        journal.Execute(model.CreateEditCommand(CellWorldPropertiesModel.FieldEditorId, "World01"));

        Assert.Equal(1, journal.UndoDepth);
        Assert.Equal("World01", model.EditorId);

        journal.Undo();
        Assert.Equal(string.Empty, model.EditorId);
        Assert.False(model.IsDirty);
    }
}
