using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Combat;

public static class SurvivalDamageRecords
{
    public static SurvivalDamageScales Read(IRecordReader reader, GameDifficultyLevel level, Func<string, double?> engineDefault)
    {
        var suffix = level switch
        {
            GameDifficultyLevel.VeryEasy => "VE",
            GameDifficultyLevel.Easy => "E",
            GameDifficultyLevel.Normal => "N",
            GameDifficultyLevel.Hard => "H",
            GameDifficultyLevel.VeryHard => "VH",
            _ => "SV",
        };
        var survival = GameDifficulty.IsSurvivalLevel(level);
        return new(
            Difficulty(reader, "fDiffMultHPByPC" + suffix, engineDefault)
                * (survival ? Factor(reader, "HC_OutgoingDamageMult", "AVIF", PlayerVitalsSettings.FloatPath) : 1),
            Difficulty(reader, "fDiffMultHPToPC" + suffix, engineDefault)
                * (survival ? Factor(reader, "HC_IncomingDamageMult", "AVIF", PlayerVitalsSettings.FloatPath) : 1));
    }

    private static double Difficulty(IRecordReader reader, string editorId, Func<string, double?> engineDefault) =>
        reader.FindEditorId(editorId, GmstSettings.Signature) is not null
            ? Factor(reader, editorId, GmstSettings.Signature, GmstSettings.FloatPath)
            : engineDefault(editorId) is { } value && double.IsFinite(value) && value > 0 ? value : 1;

    private static double Factor(IRecordReader reader, string editorId, string signature, string path) =>
        reader.FindEditorId(editorId, signature) is { } id
        && double.TryParse(reader.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
        && double.IsFinite(value) && value > 0 ? value : 1;
}
