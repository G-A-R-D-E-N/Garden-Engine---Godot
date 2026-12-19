using System;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Character;

public static class IntelligenceXp
{
    public const string BaseSetting = "fXPModBase";
    public const string PerPointSetting = "fXPModMult";

    public static long Apply(IRecordReader reader, double intelligence, long amount)
    {
        if (amount <= 0
            || GmstSettings.FloatValue(reader, BaseSetting) is not { } start
            || GmstSettings.FloatValue(reader, PerPointSetting) is not { } perPoint) return amount;
        return (long)Math.Max(1.0, Math.Round((start + intelligence * perPoint) * amount));
    }
}
