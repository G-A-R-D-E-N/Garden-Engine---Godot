using System;

namespace OpenCommonwealth.Services.Ui.Terminals;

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

public enum HackingPhase
{
    Typing,
    Playing,
    Accepted,
    LockedOut,
    Closed,
}

public sealed record HackingStrings
{
    public string Header { get; init; } = string.Empty;
    public string Welcome { get; init; } = string.Empty;
    public string Login { get; init; } = GameText.Of("sTerminalPasswordRequired", "PASSWORD REQUIRED");
    public string Attempts { get; init; } = "ATTEMPTS LEFT";
    public string Denied { get; init; } = GameText.Of("sHackingRejected", "Entry denied.");
    public string Likeness { get; init; } = GameText.Of("sHackingLikeness", "Likeness={0}").Replace("%d", "{0}");
    public string Granted { get; init; } = GameText.Of("sHackingAccepted", "Access granted.");
    public string LockedOut { get; init; } = GameText.Of("sTerminalLockout", "Terminal locked.");
    public string DudRemoved { get; init; } = GameText.Of("sHackingDudRemoved", "Dud removed.");
    public string Restored { get; init; } = GameText.Of("sHackingTriesReset", "Attempts restored.");
    public string Error { get; init; } = GameText.Of("sHackingError", "Error");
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

public enum TerminalPhase
{
    Typing,
    Ready,
    Busy,
    Closed,
}

public sealed record TerminalOptions
{
    public double CharsPerSecond { get; init; } = 60;
    public int Columns { get; init; } = 72;
    public int PageLines { get; init; } = 14;
    public int VisibleRows { get; init; } = 12;
    public double BusyMinimum { get; init; } = 0.5;
    public double BusyMaximum { get; init; } = 5.0;
    public string DefaultHeader { get; init; } = "TERMINAL";
    public string ImageText { get; init; } = "This entry shows an image that cannot be shown here.";
    public string UnavailableText { get; init; } = "Unavailable";
    public string UnsupportedText { get; init; } = "Unsupported action";
}

public sealed class TypeWriter
{
    private double _carry;

    public TypeWriter(double charsPerSecond = 60)
    {
        if (!double.IsFinite(charsPerSecond) || charsPerSecond <= 0)
            throw new ArgumentOutOfRangeException(nameof(charsPerSecond));
        CharsPerSecond = charsPerSecond;
    }

    public double CharsPerSecond { get; }

    public int Advance(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0)
            return 0;
        _carry += seconds * CharsPerSecond;
        int whole = (int)Math.Floor(_carry + 1e-9);
        _carry -= whole;
        return Math.Max(whole, 0);
    }

    public void Reset() => _carry = 0;
}
