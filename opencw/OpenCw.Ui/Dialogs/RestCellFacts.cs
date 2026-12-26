namespace OpenCommonwealth.Services.Ui.Dialogs
{
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;

public static class RestCellFacts
{
    public const string CellSignature = "CELL";
    public const string CantWaitHeaderFlag = "Can't Wait";
    public const string DataFlagsPath = "CELL\\Flags";
    public const string WarnToLeaveDataFlag = "Unknown 9";

    public static bool CantWait(IRecordReader? reader, string? cellKey)
    {
        if (reader is null || string.IsNullOrWhiteSpace(cellKey) || reader.RecordFlags(cellKey) is not { } flags) return false;
        return reader.RecordFlagBit(CellSignature, CantWaitHeaderFlag) is { } bit && (flags & (1u << bit)) != 0;
    }

    public static bool WarnsToLeave(IRecordReader? reader, string? cellKey) =>
        reader is not null && !string.IsNullOrWhiteSpace(cellKey)
        && reader.SchemaValue(CellSignature, DataFlagsPath, WarnToLeaveDataFlag) is { } mask
        && long.TryParse(reader.Scalar(cellKey, DataFlagsPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags)
        && (flags & mask) != 0;
}
}
