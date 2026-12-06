using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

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
        Math.Min(MaxWordLength, hackLevel * 2 + 4 + (refIdBit & 1));

    public static int WordCount(float intelligence, int minWords = MinWords, int maxWords = MaxWords)
    {
        int max = Math.Min(maxWords, MaxWords);
        int min = Math.Min(minWords, max);
        float x = Math.Clamp(intelligence, 1f, 10f);
        float f = (1f - (x - 1f) * 0.1111111f) * (max - min);
        int whole = (int)f;
        return min + whole + (f - whole >= 0.5f ? 1 : 0);
    }

    public static int Guesses(float adjustedBase = BaseGuesses) => Math.Clamp((int)adjustedBase, 1, 5);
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

public interface IHackingSession
{
    HackingGeometry Geometry { get; }

    int MaxAttempts { get; }

    int AttemptsRemaining { get; }

    bool StillValid { get; }

    char CellAt(int index);

    HackingHit? HitAt(int index);

    HackingGuess Select(HackingHit hit);
}

public sealed record HackingStrings
{
    public string Header { get; init; } = string.Empty;
    public string Welcome { get; init; } = string.Empty;
    public string Login { get; init; } = "PASSWORD REQUIRED";
    public string Attempts { get; init; } = "ATTEMPTS LEFT";
    public string Denied { get; init; } = "Entry denied.";
    public string Likeness { get; init; } = "Likeness={0}";
    public string Granted { get; init; } = "Access granted.";
    public string LockedOut { get; init; } = "Terminal locked.";
    public string DudRemoved { get; init; } = "Dud removed.";
    public string Restored { get; init; } = "Attempts restored.";
}

public sealed record HackingOptions
{
    public double CharsPerSecond { get; init; } = 60;
    public double AcceptedHold { get; init; } = 5.0;
    public double LockedOutHold { get; init; } = 3.0;
    public int LogLines { get; init; } = 15;
    public int LogColumns { get; init; } = 34;
    public string LogPrefix { get; init; } = string.Empty;
    public HackingStrings Strings { get; init; } = new();
}
