using OpenCommonwealth.Editor.Forms;
using OpenCommonwealth.Editor.Studio;
using Radicle.Interop;
using FieldKind = Radicle.Interop.Native.FieldKind;
using Xunit;

namespace OpenCw.Editor.Tests.Forms;

public sealed class SchemaFormModelTests
{
    private static SchemaFormModel CreateSampleForm()
    {
        var schema = new[]
        {
            new FieldSchemaExEntry("EDID", FieldKind.String, false, false, "EDID", null, 0, 0, 0, false, 0, 0, 0, 0, 0, 0, 0, []),
            new FieldSchemaExEntry("DATA\\Damage", FieldKind.Scalar, false, false, "DATA", null, 0, 0, 0, false, 0, 0, 0, 0, 1000, 0, 0, []),
            new FieldSchemaExEntry("DNAM\\Skill", FieldKind.Scalar, false, false, "DNAM", null, 0, 0, 0, false, 0, 0, 0, 0, 0, 0, 0, ["Guns", "Energy"]),
        };

        var values = new Dictionary<string, string?>
        {
            ["EDID"] = "TestWeapon",
            ["DATA\\Damage"] = "25",
            ["DNAM\\Skill"] = "Guns",
        };

        return SchemaFormModel.FromSchemaEntries(
            new FormKey("MyMod.esp", 0x000900),
            "WEAP",
            "MyMod.esp",
            schema,
            values);
    }

    [Fact]
    public void FromSchemaEntries_GroupsSectionsAndInitializesValues()
    {
        var form = CreateSampleForm();
        Assert.Equal(3, form.Fields.Count);
        Assert.NotNull(form.GetSection("Identity"));
        Assert.NotNull(form.GetSection("Values"));
        Assert.NotNull(form.GetSection("Flags & Enums"));
        Assert.False(form.IsDirty);
    }

    [Fact]
    public void StageEditRevertResetAndCommit_WorkDeterministically()
    {
        var form = CreateSampleForm();

        Assert.True(form.StageEdit("DATA\\Damage", "40", out var edit));
        Assert.NotNull(edit);
        Assert.Equal("25", edit!.PreviousValue);
        Assert.Equal("40", edit.NewValue);
        Assert.True(form.IsDirty);
        Assert.Equal(1, form.DirtyFieldCount);

        // Staging identical value is a no-op
        Assert.False(form.StageEdit("DATA\\Damage", "40", out _));

        Assert.True(form.RevertField("DATA\\Damage"));
        Assert.False(form.IsDirty);
        Assert.Equal("25", form.GetField("DATA\\Damage")!.CurrentValue);

        Assert.True(form.StageEdit("EDID", "RenamedWeapon", out _));
        Assert.True(form.StageEdit("DATA\\Damage", "55", out _));
        Assert.Equal(2, form.DirtyFieldCount);

        form.ResetAll();
        Assert.False(form.IsDirty);
        Assert.Equal("TestWeapon", form.GetField("EDID")!.CurrentValue);

        form.StageEdit("DATA\\Damage", "60", out _);
        form.MarkCommitted();
        Assert.False(form.IsDirty);
        Assert.Equal("60", form.GetField("DATA\\Damage")!.OriginalValue);
    }

    [Fact]
    public void EditJournal_ExecutesUndoesAndRedoesSchemaFieldCommands()
    {
        var form = CreateSampleForm();
        var journal = new EditJournal();

        journal.Execute(form.CreateEditCommand("DATA\\Damage", "30"));
        journal.Execute(form.CreateEditCommand("DATA\\Damage", "45"));

        Assert.Equal("45", form.GetField("DATA\\Damage")!.CurrentValue);
        Assert.Equal(1, journal.UndoDepth); // Coalesced same field

        Assert.True(journal.Undo());
        Assert.Equal("25", form.GetField("DATA\\Damage")!.CurrentValue);

        Assert.True(journal.Redo());
        Assert.Equal("45", form.GetField("DATA\\Damage")!.CurrentValue);
    }
}
