using OpenCommonwealth.Editor.Studio;
using OpenCommonwealth.Editor.Worldbuilding;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Editor.Tests.Worldbuilding;

public sealed class WorldbuildingTests
{
    [Fact]
    public void TerrainBrush_RaiseAndUndo_RestoresOriginalHeights()
    {
        var model = new TerrainBrushModel
        {
            Mode = TerrainBrushMode.Raise,
            Radius = 2f,
            Strength = 0.5f,
            Falloff = 1.0f,
        };
        var journal = new EditJournal();

        Assert.Equal(0f, model.Grid.GetHeight(16, 16));

        var command = model.ApplyStroke(16, 16, journal);
        Assert.True(command.AffectedVertexCount > 0);
        Assert.True(model.Grid.GetHeight(16, 16) > 0f);
        Assert.True(journal.CanUndo);

        Assert.True(journal.Undo());
        Assert.Equal(0f, model.Grid.GetHeight(16, 16));
    }

    [Fact]
    public void TerrainBrush_QuadrantTextureBudget_WarnsWhenExceedingMax()
    {
        var grid = new TerrainCellGrid();
        for (uint i = 1; i <= TerrainCellGrid.MaxTextureLayersPerQuadrant; i++)
        {
            Assert.True(grid.TryAddQuadrantTexture(0, new FormKey("Fallout4.esm", i)));
        }

        var okReport = grid.ValidateQuadrantTextures();
        Assert.True(okReport.IsValid);
        Assert.Empty(okReport.Warnings);

        Assert.True(grid.TryAddQuadrantTexture(0, new FormKey("Fallout4.esm", 99)));
        var warnReport = grid.ValidateQuadrantTextures();
        Assert.False(warnReport.IsValid);
        Assert.Single(warnReport.Warnings);
    }

    [Fact]
    public void NavmeshStudio_AddFlipAndValidate_WorksForQuadAndDetectsIssues()
    {
        var nav = new NavmeshStudioModel();
        var v1 = nav.AddVertex(0, 0, 0);
        var v2 = nav.AddVertex(10, 0, 0);
        var v3 = nav.AddVertex(10, 10, 0);
        var v4 = nav.AddVertex(0, 10, 0);

        var t1 = nav.AddTriangle(v1.Id, v2.Id, v3.Id);
        var t2 = nav.AddTriangle(v1.Id, v3.Id, v4.Id);

        Assert.True(nav.Validate().IsValid);
        Assert.True(nav.TogglePreferredPath(t1.Id));
        Assert.True(nav.Triangles[0].PreferredPath);

        Assert.True(nav.FlipEdge(t1.Id, t2.Id));
        Assert.True(nav.Validate().IsValid);

        nav.AddPortalLink(t1.Id, 0, new FormKey("Fallout4.esm", 0x100), 1);
        Assert.True(nav.Validate().IsValid);

        // Orphaned vertex + degenerate triangle should fail validation.
        nav.AddVertex(50, 50, 50);
        var col1 = nav.AddVertex(0, 0, 1);
        var col2 = nav.AddVertex(1, 0, 1);
        var col3 = nav.AddVertex(2, 0, 1);
        var degen = nav.AddTriangle(col1.Id, col2.Id, col3.Id);

        var report = nav.Validate();
        Assert.False(report.IsValid);
        Assert.Contains(degen.Id, report.DegenerateTriangleIds);
        Assert.Single(report.OrphanedVertexIds);
    }

    [Fact]
    public void WeatherLightingPreview_TimeOfDayWrapsAndComputesSunAngle()
    {
        var model = new WeatherLightingPreviewModel();

        model.TimeOfDayHours = 25.5f;
        Assert.Equal(1.5f, model.TimeOfDayHours, 3);

        model.TimeOfDayHours = -2f;
        Assert.Equal(22f, model.TimeOfDayHours, 3);

        model.TimeOfDayHours = 12f;
        var noon = model.GetPreviewState();
        Assert.Equal("12:00", noon.FormattedTime);
        Assert.True(noon.SunElevationDegrees > 80f);
        Assert.True(noon.SunIntensity > 0.9f);

        model.TimeOfDayHours = 0f;
        var midnight = model.GetPreviewState();
        Assert.Equal("00:00", midnight.FormattedTime);
        Assert.Equal(0f, midnight.SunIntensity, 3);
    }

    [Fact]
    public void PrevisLodStudio_ClassifiesCellsAndValidatesLodPlan()
    {
        Assert.Equal(PrevisStatus.Intact, PrevisLodStudioModel.ClassifyCell(true, true, false, false));
        Assert.Equal(PrevisStatus.Missing, PrevisLodStudioModel.ClassifyCell(false, false, false, false));
        Assert.Equal(PrevisStatus.BrokenPrecombine, PrevisLodStudioModel.ClassifyCell(false, true, true, false));
        Assert.Equal(PrevisStatus.BrokenPrevis, PrevisLodStudioModel.ClassifyCell(true, true, false, true));

        var studio = new PrevisLodStudioModel();
        studio.SetAuditRows(
        [
            new PrevisCellAuditRow(new FormKey("Fallout4.esm", 1), "SanctuaryExt", PrevisStatus.Intact, string.Empty, false),
            new PrevisCellAuditRow(new FormKey("Fallout4.esm", 2), "ConcordExt", PrevisStatus.BrokenPrecombine, "ScrapMod.esp", true),
            new PrevisCellAuditRow(new FormKey("Fallout4.esm", 3), "RedRocketExt", PrevisStatus.Missing, string.Empty, false),
        ]);

        var summary = studio.GetSummary();
        Assert.Equal(3, summary.Total);
        Assert.Equal(1, summary.Intact);
        Assert.Equal(1, summary.BrokenPrecombine);
        Assert.Equal(1, summary.Missing);

        Assert.False(studio.LodPlan.IsValid(out _));
        studio.LodPlan.WorldspaceFormKey = new FormKey("Fallout4.esm", 0x3C);
        Assert.True(studio.LodPlan.IsValid(out _));
    }
}
