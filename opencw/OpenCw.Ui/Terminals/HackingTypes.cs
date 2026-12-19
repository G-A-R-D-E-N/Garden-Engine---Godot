using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Terminals;

public interface IHackingWords
{
    IReadOnlyList<string> OfLength(int length);
}

public sealed class HackingDictionary : IHackingWords
{
    private static readonly char[] Separators = [' ', '\r', '\n'];

    private readonly Dictionary<int, List<string>> _byLength = new();

    private HackingDictionary()
    {
    }

    public static string Decode(byte[] bytes) => Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');

    public static HackingDictionary Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var dictionary = new HackingDictionary();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string token in text.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            string word = token.ToUpperInvariant();
            if (!word.All(char.IsAsciiLetterUpper) || !seen.Add(word))
                continue;
            if (!dictionary._byLength.TryGetValue(word.Length, out List<string>? bucket))
                dictionary._byLength[word.Length] = bucket = new List<string>();
            bucket.Add(word);
        }
        return dictionary;
    }

    public IReadOnlyList<string> OfLength(int length) =>
        _byLength.TryGetValue(length, out List<string>? bucket) ? bucket : Array.Empty<string>();
}

public static class PlayBannerText
{
    public static string ScriptsRebuilding() => "Rebuilding game scripts for this game version; quests start when it finishes.";

    public static string PapyrusLimited() => "LIMITED MODE: Papyrus failed to load; scripts and quests are unavailable.";

    public static string? Compose(string? papyrusLimited, string? notice) =>
        papyrusLimited is null ? notice : notice is null ? papyrusLimited : papyrusLimited + "\n" + notice;
}

public static class HackingRules
{
    public const int MaxWordLength = 12;
    public const int MaxWords = 20;
    public const int MinWords = 6;
    public const int BaseGuesses = 4;

    public static int WordLength(int hackLevel, int refIdBit) =>
        Math.Min(MaxWordLength, Math.Max(0, hackLevel) * 2 + 4 + (refIdBit & 1));

    public static int WordCount(float intelligence, int minWords = MinWords, int maxWords = MaxWords)
    {
        int max = Math.Clamp(maxWords, 1, MaxWords);
        int min = Math.Clamp(minWords, 1, max);
        float x = float.IsNaN(intelligence) ? 1f : Math.Clamp(intelligence, 1f, 10f);
        float f = (1f - (x - 1f) * 0.1111111f) * (max - min);
        int whole = (int)f;
        return min + whole + (f - whole >= 0.5f ? 1 : 0);
    }

    public static int Guesses(float adjustedBase = BaseGuesses) =>
        float.IsNaN(adjustedBase) ? BaseGuesses : (int)Math.Clamp(adjustedBase, 1f, 5f);
}

// Requires: every field is a Fallout 4 GMST read through the real record reader; Fallout 4 ships no iHacking* GMSTs, so a modded row wins when present and the existing HackingRules defaults stand when absent.
public sealed record HackingTuning(int? MinWords = null, int? MaxWords = null, int? MaxAttempts = null, float? LockoutSeconds = null)
{
    public const string MinWordsSetting = "iHackingMinWords";
    public const string MaxWordsSetting = "iHackingMaxWords";
    public const string MaxAttemptsSetting = "iHackingMaxAttempts";
    public const string LockoutSecondsSetting = "fHackingLockoutSeconds";

    public static HackingTuning Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return new(
            GmstSettings.Int(reader, MinWordsSetting),
            GmstSettings.Int(reader, MaxWordsSetting),
            GmstSettings.Int(reader, MaxAttemptsSetting),
            GmstSettings.FloatOrNull(reader, LockoutSecondsSetting) is { } seconds && seconds > 0 ? seconds : null);
    }

    // Invariant: a missing bound keeps the existing default; a present one is clamped to the same envelope HackingRules already enforces (1..20 words, at least the minimum, 1..5 attempts).
    public int MinWordsOrDefault => MinWords is { } v ? Math.Clamp(v, 1, HackingRules.MaxWords) : HackingRules.MinWords;

    public int MaxWordsOrDefault => MaxWords is { } v
        ? Math.Clamp(v, MinWordsOrDefault, HackingRules.MaxWords)
        : Math.Max(MinWordsOrDefault, HackingRules.MaxWords);

    public int MaxAttemptsOrDefault => MaxAttempts is { } v ? Math.Clamp(v, 1, 5) : HackingRules.BaseGuesses;

    public double LockoutSecondsOrDefault(double fallback) => LockoutSeconds is { } v && double.IsFinite(v) && v > 0 ? v : fallback;
}

public enum HackingHitKind
{
    Word,
    Bracket,
}

public readonly record struct HackingHit(int Start, int Length, HackingHitKind Kind)
{
    public bool Contains(int index) => index >= Start && index < Start + Length;
}

public enum HackingGuessKind
{
    Ignored,
    Wrong,
    Correct,
    DudRemoved,
    AttemptsRestored,
    LockedOut,
}

public readonly record struct HackingGuess(HackingGuessKind Kind, int Likeness = 0);

public enum HackingOutcome
{
    Accepted,
    LockedOut,
    Cancelled,
}

public readonly record struct HackingGeometry(int Columns, int RowsPerColumn, int CellsPerRow)
{
    public static HackingGeometry Standard { get; } = new(2, 16, 12);

    public const int AddressChars = 7;
    public const int ColumnSeparator = 1;
    public const int AddressBase = 0xF000;

    public static string Address(int cell) => "0x" + (AddressBase + cell).ToString("X4") + " ";

    public int CellsPerColumn => RowsPerColumn * CellsPerRow;

    public int ColumnChars => AddressChars + CellsPerRow + ColumnSeparator;

    public int LineChars => Columns * ColumnChars - ColumnSeparator;

    public int DisplayChars => RowsPerColumn * (LineChars + 1) - 1;

    public int DisplayIndex(int cell)
    {
        var column = cell / CellsPerColumn;
        var within = cell % CellsPerColumn;
        return within / CellsPerRow * (LineChars + 1) + column * ColumnChars + AddressChars + within % CellsPerRow;
    }

    public int CellAtDisplay(int line, int column)
    {
        if (line < 0 || line >= RowsPerColumn || column < 0 || column >= LineChars)
            return -1;
        var x = column % ColumnChars - AddressChars;
        return x < 0 || x >= CellsPerRow ? -1 : column / ColumnChars * CellsPerColumn + line * CellsPerRow + x;
    }

    public int Cells => Columns * CellsPerColumn;
}
