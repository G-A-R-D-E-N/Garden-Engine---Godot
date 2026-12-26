namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Globalization;
using global::OpenCommonwealth.Services.Ui.Records;

public static class MapTerrainFacts
{
    public const string DefaultLandHeightPath = "WRLD\\DefaultLandHeight";

    public const string DefaultWaterHeightPath = "WRLD\\DefaultWaterHeight";

    public const string CellFlagsPath = "CELL\\Flags";

    public const string CellWaterHeightPath = "CELL\\WaterHeight";

    public const string CellGridXPath = "CELL\\GridX";

    public const string CellGridYPath = "CELL\\GridY";

    public const ushort HasWaterBit = 0x02;
    public const string CantTravelFromHereFlag = "Can't Travel From Here";

    public const float DefaultHeightSentinel = 2147483648.0f;

    public static (float Land, float Water) DefaultHeights(IRecordReader records, string worldspaceId, float fallbackLand, float fallbackWater)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(worldspaceId);
        return (Float(records.Scalar(worldspaceId, DefaultLandHeightPath)) ?? fallbackLand,
            Float(records.Scalar(worldspaceId, DefaultWaterHeightPath)) ?? fallbackWater);
    }

    public static string? WorldspaceEditorId(IRecordReader records, string worldspaceId)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(worldspaceId);
        return records.Signature(worldspaceId) == "WRLD" ? records.EditorId(worldspaceId) : null;
    }

    public static (int X, int Y)? CellGrid(IRecordReader records, string cellId)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(cellId);
        return Int(records.Scalar(cellId, CellGridXPath)) is { } x && Int(records.Scalar(cellId, CellGridYPath)) is { } y ? (x, y) : null;
    }

    public static bool CellForbidsFastTravel(IRecordReader records, string cellId)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(cellId);
        return Radicle.Interop.RecordFieldSchemaEx.ValueOf("CELL", CellFlagsPath, CantTravelFromHereFlag) is { } mask
            && ((long)(Flags(records.Scalar(cellId, CellFlagsPath)) ?? 0) & mask) != 0;
    }

    public static float CellWaterLevel(IRecordReader records, string cellId, ushort? typedFlags, float? typedWaterHeight, float defaultWaterHeight, float dry)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(cellId);
        var flags = Flags(records.Scalar(cellId, CellFlagsPath)) ?? typedFlags ?? 0;
        if ((flags & HasWaterBit) == 0)
            return dry;
        var height = Float(records.Scalar(cellId, CellWaterHeightPath)) ?? typedWaterHeight;
        return height is { } value && float.IsFinite(value) && Math.Abs(value) < DefaultHeightSentinel ? value : defaultWaterHeight;
    }

    public static string? ModelPath(IRecordReader records, string id)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(id);
        return records.Signature(id) is { } signature && records.Scalar(id, signature + "\\Model") is { Length: > 0 } model ? model : null;
    }

    private static float? Float(string? text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : null;

    private static int? Int(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static ushort? Flags(string? text) =>
        Int(text) is { } value && value >= 0 && value <= ushort.MaxValue ? (ushort)value : null;
}
}
