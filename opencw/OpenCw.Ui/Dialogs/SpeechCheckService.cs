namespace OpenCommonwealth.Services.Ui.Dialogs
{
using global::System;
using global::System.Collections.Concurrent;
using global::System.Globalization;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Ui.Records;

public sealed record SpeechSettings(SpeechOdds? Odds, int? XpEasy, int? XpMedium, int? XpHard)
{
    public const string XpEasySetting = "fAVDCharismaXPEasy";
    public const string XpMediumSetting = "fAVDCharismaXPMedium";
    public const string XpHardSetting = "fAVDCharismaXPHard";
    public const string ChallengeScalarPath = "INFO\\Challenge";

    public static SpeechSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var odds = SpeechOdds.Read(name => GmstSettings.FloatValue(reader, name));
        return new SpeechSettings(odds, Xp(reader, XpEasySetting), Xp(reader, XpMediumSetting), Xp(reader, XpHardSetting));
    }

    private static int? Xp(IRecordReader reader, string editorId) =>
        GmstSettings.FloatValue(reader, editorId) is { } value ? (int)Math.Round(value) : null;

    public double Chance(DialogueChallenge challenge, double charisma) =>
        Odds is null ? 0 : Odds.Chance(DifficultyOf(challenge), charisma);

    public SpeechTint Tint(DialogueChallenge challenge, double charisma = 0, bool attempted = false) =>
        TintFor(challenge, attempted);

    public static SpeechTint TintFor(DialogueChallenge challenge, bool attempted = false) =>
        attempted ? SpeechTint.None : challenge switch
        {
            DialogueChallenge.VeryEasy or DialogueChallenge.Easy => SpeechTint.Yellow,
            DialogueChallenge.Medium => SpeechTint.Orange,
            DialogueChallenge.Hard or DialogueChallenge.VeryHard => SpeechTint.Red,
            _ => SpeechTint.None,
        };

    public static SpeechTint TintForDifficulty(int difficulty, bool attempted = false) =>
        TintFor(ChallengeOf(difficulty), attempted);

    public int? XpFor(DialogueChallenge challenge) => challenge switch
    {
        DialogueChallenge.Easy or DialogueChallenge.VeryEasy => XpEasy,
        DialogueChallenge.Medium => XpMedium,
        DialogueChallenge.Hard or DialogueChallenge.VeryHard => XpHard,
        _ => null,
    };

    public static DialogueChallenge ChallengeOf(int difficulty) =>
        difficulty == 4 ? DialogueChallenge.None : SpeechBands.ChallengeOf(difficulty);

    public static int DifficultyOf(DialogueChallenge challenge) => challenge switch
    {
        DialogueChallenge.Easy => 1,
        DialogueChallenge.Medium => 2,
        DialogueChallenge.Hard => 3,
        DialogueChallenge.VeryHard => 3,
        _ => 0,
    };

    public static int DifficultyOf(IRecordReader reader, string infoId) =>
        int.TryParse(reader.Scalar(infoId, ChallengeScalarPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
}

public static class SpeechTintPalette
{
    public const uint YellowRgb = (255u << 16) | (239u << 8) | 0u;
    public const uint OrangeRgb = (255u << 16) | (122u << 8) | 0u;
    public const uint RedRgb = (255u << 16) | (42u << 8) | 26u;

    public static uint? RgbFor(SpeechTint tint)
    {
        if (tint == SpeechTint.Yellow) return YellowRgb;
        if (tint == SpeechTint.Orange) return OrangeRgb;
        if (tint == SpeechTint.Red) return RedRgb;
        return null;
    }
}

public static class DialogueSpeechPort
{
    public static Action<long>? XpOverride { get; set; }

    public static bool TryAwardXpOnce<TKey>(
        ConcurrentDictionary<TKey, byte> awarded,
        TKey infoKey,
        IRecordReader reader,
        DialogueChallenge challenge,
        Action<int> awardXp) where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(awarded);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(awardXp);
        if (challenge == DialogueChallenge.None)
            return false;
        if (!awarded.TryAdd(infoKey, 0))
            return false;
        if (SpeechSettings.Read(reader).XpFor(challenge) is not { } xp || xp <= 0)
            return false;
        awardXp(xp);
        return true;
    }
}
}
