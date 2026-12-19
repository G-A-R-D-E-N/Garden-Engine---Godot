using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Terminals;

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

public enum TerminalLockState
{
    Unlocked,
    Password,
    Refused,
}

public sealed record TerminalPlacement(string BaseKey, TerminalLockState Lock, int HackLevel = 0, string RefusedReason = "", bool HasKey = false);

public sealed record TerminalOpening(
    TerminalOpenStatus Status,
    string RootNode = "",
    string Reason = "",
    IHackingSession? Hack = null)
{
    internal const string DefaultFailure = "This terminal cannot be opened.";
}
