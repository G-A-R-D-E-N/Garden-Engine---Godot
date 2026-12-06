using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Terminals;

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

public enum TerminalPhase
{
    Typing,
    Ready,
    Busy,
    Closed,
}

public enum TerminalEntryKind
{
    Submenu,
    ReturnToTop,
    Redraw,
    Text,
    Image,
    Unsupported,
}

public sealed record TerminalEntry(
    string Id,
    string Text,
    TerminalEntryKind Kind,
    string? Response = null,
    string? TargetNode = null,
    string? PageText = null,
    string? Unavailable = null);

public sealed record TerminalNode(
    string Id,
    string Header,
    string Welcome,
    string Body,
    IReadOnlyList<TerminalEntry> Entries);

public enum TerminalOpenStatus
{
    Open,
    Unavailable,
    Locked,
    LockedOut,
}

public sealed record TerminalOpening(
    TerminalOpenStatus Status,
    string RootNode = "",
    string Reason = "",
    IHackingSession? Hack = null);

public interface ITerminalSource
{
    TerminalOpening Open(string terminalId);

    TerminalNode? Node(string terminalId, string nodeId);

    bool IsValid(string terminalId);

    void EntryRun(string terminalId, string nodeId, string entryId);

    void HackFinished(string terminalId, HackingOutcome outcome);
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
