using System;
using OpenCommonwealth.Services.Ui.Menus;
using Xunit;

namespace OpenCw.Ui.Tests.Menus;

public sealed class ListRowsLayoutTests
{
    [Fact]
    public void Row_metrics_columns_hit_testing_and_scrollbar_thumb_work_deterministically()
    {
        float rowHeight = ListRowsLayout.ComputeRowHeight(20f);
        Assert.Equal(32f, rowHeight, 3);
        Assert.Equal(1, ListRowsLayout.ComputeVisibleRowCount(10.0, rowHeight));
        Assert.Equal(5, ListRowsLayout.ComputeVisibleRowCount(160.0, rowHeight));

        var noDetail = ListRowsLayout.ComputeRowColumns(300f, 100f, 0f, hasDetail: false);
        Assert.Equal(258f, noDetail.NameWidth, 3);
        Assert.Equal(0f, noDetail.DetailWidth, 3);

        var withDetail = ListRowsLayout.ComputeRowColumns(300f, 100f, 120f, hasDetail: true);
        Assert.Equal(120f, withDetail.DetailWidth, 3);
        Assert.Equal(138f, withDetail.NameWidth, 3);
        Assert.Equal(172f, withDetail.DetailX, 3);

        Assert.Equal(-1, ListRowsLayout.HitTestRow(-1.0, 32f, 5, 2, 10));
        Assert.Equal(4, ListRowsLayout.HitTestRow(65.0, 32f, 5, 2, 10));
        Assert.Equal(-1, ListRowsLayout.HitTestRow(160.0, 32f, 5, 2, 10));
        Assert.Equal(-1, ListRowsLayout.HitTestRow(96.0, 32f, 5, 8, 10));

        Assert.False(ListRowsLayout.TryComputeScrollbarThumb(160f, 5, 0, 5, out _, out _));
        Assert.True(ListRowsLayout.TryComputeScrollbarThumb(160f, 5, 5, 15, out float top, out float thumb));
        Assert.Equal(160f * 5f / 15f, thumb, 3);
        Assert.Equal((160f - thumb) * 0.5f, top, 3);

        Assert.True(ListRowsLayout.TryComputeScrollbarThumb(100f, 1, 0, 100, out float minTop, out float minThumb));
        Assert.Equal(ListRowsLayout.MinScrollbarThumb, minThumb, 3);
        Assert.Equal(0f, minTop, 3);
    }

    [Fact]
    public void EllipsisFit_and_BuildStarPolygon_match_expected_geometry()
    {
        Assert.Equal("Short", ListRowsLayout.EllipsisFit("Short", 100f, s => s.Length * 10f));
        Assert.Equal("Long...", ListRowsLayout.EllipsisFit("LongString", 70f, s => s.Length * 10f));
        Assert.Equal("X...", ListRowsLayout.EllipsisFit("XYZ", 5f, s => s.Length * 10f));

        Span<(float X, float Y)> pts = stackalloc (float X, float Y)[ListRowsLayout.StarVertexCount];
        ListRowsLayout.BuildStarPolygon(15f, 20f, 8f, pts);
        Assert.Equal(15f, pts[0].X, 3);
        Assert.Equal(12f, pts[0].Y, 3);
        float innerDist = MathF.Sqrt(MathF.Pow(pts[1].X - 15f, 2f) + MathF.Pow(pts[1].Y - 20f, 2f));
        Assert.Equal(8f * 0.45f, innerDist, 3);
    }
}
