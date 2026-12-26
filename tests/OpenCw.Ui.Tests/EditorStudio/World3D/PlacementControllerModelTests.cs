using System;
using OpenCommonwealth.Editor.Studio;
using OpenCommonwealth.Editor.World3D;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Editor.Tests.World3D;

public sealed class PlacementControllerModelTests
{
    [Fact]
    public void SnapPosition_RoundsToGridWhenEnabled()
    {
        var raw = new Vec3D(17f, -49f, 95f);
        var snapped = PlacementControllerModel.SnapPosition(raw, gridStep: 32f, enabled: true);
        Assert.Equal(new Vec3D(32f, -64f, 96f), snapped);

        var unsnapped = PlacementControllerModel.SnapPosition(raw, gridStep: 32f, enabled: false);
        Assert.Equal(raw, unsnapped);
    }

    [Fact]
    public void SnapAngleDegrees_RoundsToStepWhenEnabled()
    {
        Assert.Equal(45f, PlacementControllerModel.SnapAngleDegrees(38f, 15f, true));
        Assert.Equal(38f, PlacementControllerModel.SnapAngleDegrees(38f, 15f, false));
        Assert.Equal(90f, PlacementControllerModel.SnapAngleDegrees(70f, 45f, true));
    }

    [Fact]
    public void DropToSurface_ShiftsYBySurfaceMinusBoundsMin()
    {
        var pos = new Vec3D(10f, 5f, -4f);
        var dropped = PlacementControllerModel.DropToSurface(pos, surfaceY: 12f, boundsMinY: 2f);
        Assert.Equal(new Vec3D(10f, 15f, -4f), dropped);
    }

    [Fact]
    public void Place_Duplicate_Delete_SupportUndoAndRedo()
    {
        var journal = new EditJournal();
        var model = new PlacementControllerModel(journal);
        var baseKey = new FormKey("Fallout4.esm", 0x100);

        var placed = model.Place(baseKey, "STAT", "Crate01", new Vec3D(18f, 0f, 14f));
        Assert.Equal(new Vec3D(32f, 0f, 0f), placed.Position);
        Assert.Single(model.GetActiveReferences());

        var dup = model.Duplicate(placed.RefKey);
        Assert.NotNull(dup);
        Assert.Equal(2, model.GetActiveReferences().Count);
        Assert.Equal("Crate01_Copy", dup!.EditorId);

        Assert.True(model.Delete(dup.RefKey));
        Assert.Single(model.GetActiveReferences());

        Assert.True(journal.Undo()); // undo delete
        Assert.Equal(2, model.GetActiveReferences().Count);

        Assert.True(journal.Undo()); // undo duplicate
        Assert.Single(model.GetActiveReferences());

        Assert.True(journal.Undo()); // undo place
        Assert.Empty(model.GetActiveReferences());

        Assert.True(journal.Redo()); // redo place
        Assert.Single(model.GetActiveReferences());
    }

    [Fact]
    public void TransformCommand_CoalescesRapidGizmoDrags()
    {
        var journal = new EditJournal();
        var model = new PlacementControllerModel(journal);
        var placed = model.Place(new FormKey("Fallout4.esm", 0x200), "STAT", "Chair01", Vec3D.Zero);

        int depthAfterPlace = journal.UndoDepth;
        Assert.True(model.Transform(placed.RefKey, new Vec3D(10f, 0f, 0f), Vec3D.Zero, 1f, "drag:1"));
        Assert.True(model.Transform(placed.RefKey, new Vec3D(20f, 5f, 0f), Vec3D.Zero, 1.2f, "drag:1"));
        Assert.True(model.Transform(placed.RefKey, new Vec3D(30f, 10f, 0f), Vec3D.Zero, 1.5f, "drag:1"));

        Assert.Equal(depthAfterPlace + 1, journal.UndoDepth);
        Assert.Equal(new Vec3D(30f, 10f, 0f), model.Get(placed.RefKey)!.Position);
        Assert.Equal(1.5f, model.Get(placed.RefKey)!.Scale, 3);

        Assert.True(journal.Undo());
        Assert.Equal(Vec3D.Zero, model.Get(placed.RefKey)!.Position);
        Assert.Equal(1f, model.Get(placed.RefKey)!.Scale, 3);
    }

    [Fact]
    public void BatchTransformCommand_AppliesAndUndoesAll()
    {
        var journal = new EditJournal();
        var model = new PlacementControllerModel(journal);
        var a = model.Place(new FormKey("Fallout4.esm", 1), "STAT", "A", new Vec3D(0f, 0f, 0f));
        var b = model.Place(new FormKey("Fallout4.esm", 2), "STAT", "B", new Vec3D(64f, 0f, 0f));

        var items = new[]
        {
            (new RefTransformSnapshot(a.RefKey, a.Position, a.RotationRad, a.Scale),
             new RefTransformSnapshot(a.RefKey, new Vec3D(0f, 10f, 0f), a.RotationRad, 1f)),
            (new RefTransformSnapshot(b.RefKey, b.Position, b.RotationRad, b.Scale),
             new RefTransformSnapshot(b.RefKey, new Vec3D(64f, 10f, 0f), b.RotationRad, 1f)),
        };

        journal.Execute(new BatchTransformCommand(model, items));
        Assert.Equal(10f, model.Get(a.RefKey)!.Position.Y);
        Assert.Equal(10f, model.Get(b.RefKey)!.Position.Y);

        journal.Undo();
        Assert.Equal(0f, model.Get(a.RefKey)!.Position.Y);
        Assert.Equal(0f, model.Get(b.RefKey)!.Position.Y);
    }
}
