namespace OpenCommonwealth.Services.Ui.Dialogs
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using OpenCommonwealth.Services.Dialogue;

public enum DialogueState
{
    Speaking,
    Choosing,
    Resolving,
    Waiting,
    ChallengeResult,
    Closing,
    Ended,
}

public enum DialogueChallenge
{
    None,
    VeryEasy,
    Easy,
    Medium,
    Hard,
    VeryHard,
}

public enum SpeechBand
{
    None,
    Yellow,
    Orange,
    Red,
    Purple,
}

public static class SpeechBands
{
    public static SpeechBand Of(int difficulty) => difficulty switch
    {
        1 or 5 => SpeechBand.Yellow,
        2 or 6 => SpeechBand.Orange,
        3 or 7 => SpeechBand.Red,
        4 => SpeechBand.Purple,
        _ => SpeechBand.None,
    };

    public static DialogueChallenge ChallengeOf(int difficulty) => difficulty switch
    {
        1 or 5 => DialogueChallenge.Easy,
        2 or 6 => DialogueChallenge.Medium,
        3 or 7 => DialogueChallenge.Hard,
        4 => DialogueChallenge.VeryHard,
        _ => DialogueChallenge.None,
    };

    public static uint Rgb(SpeechBand band) => SpeechBandColours.Rgb(band);
}

public static class SpeechBandColours
{
    public const uint Yellow = 0xFFFF00;
    public const uint Orange = 0xFF8000;
    public const uint Red = 0xFF0000;
    public const uint Purple = 0xFF00FF;
    public const uint Neutral = 0xFFFFFF;

    public static uint Rgb(SpeechBand band) => band switch
    {
        SpeechBand.Yellow => Yellow,
        SpeechBand.Orange => Orange,
        SpeechBand.Red => Red,
        SpeechBand.Purple => Purple,
        _ => Neutral,
    };
}

public enum DialogueChoiceKind
{
    Normal,
    Trade,
    Command,
    Exit,
}

public sealed record DialogueChoice(
    string Text,
    string Tag = "",
    DialogueChallenge Challenge = DialogueChallenge.None,
    bool Used = false,
    bool Enabled = true,
    DialogueChoiceKind Kind = DialogueChoiceKind.Normal,
    int? Slot = null,
    string FullText = "")
{
    private static readonly Dictionary<DialogueChallenge, int> ChallengeDifficulty = new()
    {
        [DialogueChallenge.None] = 0,
        [DialogueChallenge.VeryEasy] = 1,
        [DialogueChallenge.Easy] = 1,
        [DialogueChallenge.Medium] = 2,
        [DialogueChallenge.Hard] = 3,
        [DialogueChallenge.VeryHard] = 4,
    };

    public SpeechBand Band => SpeechBands.Of(ChallengeDifficulty.GetValueOrDefault(Challenge, 0));

    public string Label(bool full) => full && FullText.Length > 0 ? FullText : Text;

    public SpeechTint SpeechTint { get; init; } = SpeechTint.None;

    public static string FullLine(IEnumerable<string?> texts) => string.Join(" ", texts.Where(t => !string.IsNullOrWhiteSpace(t)));
}

public sealed record DialogueNode(
    string Id,
    string SpeakerName,
    string Line,
    IReadOnlyList<DialogueChoice> Choices,
    int LineDurationMs = 0,
    bool CanExit = false,
    bool ForceLine = false)
{
    public const int MaxChoices = 4;
    public const int ExtendedMaxChoices = 12;

    public VoiceRef? Voice { get; init; }

    public bool IsPlayerSpeaker { get; init; }

    public bool AutoAdvance { get; init; }

    public Func<IReadOnlyList<DialogueChoice>>? ChoicesAfterFinish { get; init; }

    public int SpeakingMs => string.IsNullOrEmpty(Line)
        ? 0
        : LineDurationMs > 0 ? LineDurationMs : Math.Max(1500, 60 * Line.Length);
}

public readonly record struct DialogueSlotView(DialogueChoice? Choice, bool Visible, bool Enabled, double Alpha, bool Focused);
}
