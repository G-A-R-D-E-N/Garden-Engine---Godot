using System;
using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Character;

public static class KillExperience
{
    public const string ThresholdSetting = "fXPDeathRewardHealthThreshold";
    public const string FallbackSetting = "iXPRewardKillOpponent";
    public const string RaceValuePath = "RACE\\XPValue";
    public const string ActorOffsetPath = "NPC_\\XPValueOffset";

    public static bool Earned(IRecordReader reader, double playerDamage, double maxHealth) =>
        playerDamage > 0 && GmstSettings.FloatOrNull(reader, ThresholdSetting) is { } threshold
        && playerDamage >= Math.Round((double)threshold, 6) * maxHealth;

    public static double? Reward(IRecordReader reader, string race, string statsActor, GameDifficultyLevel level)
    {
        if (Whole(reader, race, RaceValuePath) is not { } value) return null;
        var total = value + (Whole(reader, statsActor, ActorOffsetPath) ?? 0);
        if (total < 0) total = GmstSettings.Int(reader, FallbackSetting) ?? 0;
        var suffix = level switch
        {
            GameDifficultyLevel.VeryEasy => "VE",
            GameDifficultyLevel.Easy => "E",
            GameDifficultyLevel.Hard => "H",
            GameDifficultyLevel.VeryHard => "VH",
            GameDifficultyLevel.Survival => "TSV",
            _ => "N",
        };
        var multiplier = GmstSettings.FloatOrNull(reader, "fDiffMultXP" + suffix) is { } read ? Math.Round((double)read, 6) : 1;
        return Math.Max(0, total * multiplier);
    }

    private static int? Whole(IRecordReader reader, string id, string path) =>
        int.TryParse(reader.Scalar(id, path), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}
