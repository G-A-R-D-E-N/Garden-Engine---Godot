using System;

namespace OpenCommonwealth.Services.Ui.Menus;

public readonly record struct ListRowColumns(float NameWidth, float DetailWidth, float DetailX);

public static class ListRowsLayout
{
    public const float RowPadding = 6f;
    public const float StarColumn = 30f;
    public const float MinDetailWidth = 96f;
    public const float ScrollbarWidth = 4f;
    public const float MinScrollbarThumb = 16f;
    public const int StarVertexCount = 10;

    public static float ComputeRowHeight(float fontHeight) => fontHeight + 2f * RowPadding;

    public static int ComputeVisibleRowCount(double viewportHeight, float rowHeight) =>
        Math.Max(1, (int)Math.Floor(viewportHeight / rowHeight));

    public static ListRowColumns ComputeRowColumns(float totalWidth, float nameWidth, float detailTextWidth, bool hasDetail)
    {
        float fullWidth = Math.Max(0f, totalWidth - StarColumn - ScrollbarWidth - 8f);
        float detailWidth = hasDetail
            ? Math.Clamp(detailTextWidth, MinDetailWidth, Math.Max(MinDetailWidth, fullWidth - nameWidth - 8f))
            : 0f;
        float clampedNameWidth = Math.Max(0f, fullWidth - detailWidth);
        float detailX = totalWidth - detailWidth - ScrollbarWidth - 4f;
        return new ListRowColumns(clampedNameWidth, detailWidth, detailX);
    }

    public static int HitTestRow(double pointY, float rowHeight, int visibleRows, int scrollTop, int rowCount)
    {
        if (!double.IsFinite(pointY) || pointY < 0.0 || !float.IsFinite(rowHeight) || rowHeight <= 0f || visibleRows <= 0 || rowCount <= 0)
        {
            return -1;
        }
        double rawSlot = Math.Floor(pointY / rowHeight);
        if (rawSlot >= visibleRows)
        {
            return -1;
        }
        long index = (long)scrollTop + (long)rawSlot;
        return index < 0 || index >= rowCount ? -1 : (int)index;
    }

    public static bool TryComputeScrollbarThumb(
        float viewportHeight,
        int visibleRows,
        int scrollTop,
        int rowCount,
        out float top,
        out float height)
    {
        if (!float.IsFinite(viewportHeight) || viewportHeight <= 0f || visibleRows <= 0 || rowCount <= visibleRows)
        {
            top = 0f;
            height = 0f;
            return false;
        }
        float minThumb = Math.Min(MinScrollbarThumb, viewportHeight);
        height = Math.Clamp(viewportHeight * visibleRows / rowCount, minThumb, viewportHeight);
        int span = rowCount - visibleRows;
        int clampedTop = Math.Clamp(scrollTop, 0, span);
        top = (viewportHeight - height) * clampedTop / span;
        return true;
    }

    public static string EllipsisFit(string text, float maxWidth, Func<string, float> measureWidth)
    {
        if (measureWidth(text) <= maxWidth)
        {
            return text;
        }
        int end = text.Length;
        while (end > 1 && measureWidth(text[..end] + "...") > maxWidth)
        {
            end--;
        }
        return text[..end] + "...";
    }

    public static void BuildStarPolygon(float centerX, float centerY, float outerRadius, Span<(float X, float Y)> points)
    {
        float innerRadius = outerRadius * 0.45f;
        for (int i = 0; i < StarVertexCount; i++)
        {
            float radius = i % 2 == 0 ? outerRadius : innerRadius;
            double angle = -Math.PI / 2.0 + i * Math.PI / 5.0;
            points[i] = (
                centerX + (float)(Math.Cos(angle) * radius),
                centerY + (float)(Math.Sin(angle) * radius));
        }
    }
}
