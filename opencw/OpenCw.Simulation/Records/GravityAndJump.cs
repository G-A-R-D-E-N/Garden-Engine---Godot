using System;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Ui.Records;

public sealed record GravityAndJumpSettings(
    bool FromRecords,
    double JumpHeightMeters)
{
    public const string JumpHeightMinSetting = "fJumpHeightMin";

    public static GravityAndJumpSettings Read(IRecordReader reader, double fallbackJumpHeightMeters)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var fallback = fallbackJumpHeightMeters > 0 && double.IsFinite(fallbackJumpHeightMeters) ? fallbackJumpHeightMeters : 1.0;
        var raw = PickpocketSettings.Value(reader, JumpHeightMinSetting, float.NaN);
        return float.IsFinite(raw) && raw > 0
            ? new GravityAndJumpSettings(true, raw / WorldScale.UnitsPerMeter)
            : new GravityAndJumpSettings(false, fallback);
    }
}
