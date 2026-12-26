using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Character;

public static class IntelligenceXp
{
    public const string BaseSetting = "fXPModBase";
    public const string PerPointSetting = "fXPModMult";

    public static double Apply(IRecordReader reader, double intelligence, double amount)
    {
        if (GmstSettings.FloatValue(reader, BaseSetting) is not { } start
            || GmstSettings.FloatValue(reader, PerPointSetting) is not { } perPoint) return amount;
        return amount * (start + intelligence * perPoint);
    }
}
