using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.MainMenuFlow;

public enum BinkConversionState
{
    Succeeded,
    Cancelled,
    TimedOut,
    Failed,
}

public sealed record BinkConversionResult(
    BinkConversionState State,
    string SourceSha256,
    string? OutputPath,
    int? ExitCode,
    string? Diagnostic = null)
{
    public bool IsUsable => State == BinkConversionState.Succeeded && !string.IsNullOrWhiteSpace(OutputPath);
}

public static class BinkConversionValidator
{
    public static BinkConversionResult Evaluate(
        string? sourceSha256,
        string? outputPath,
        bool outputExists,
        bool cancelled,
        bool timedOut,
        int? exitCode)
    {
        var sha = (sourceSha256 ?? string.Empty).Trim();
        if (sha.Length == 0)
            return new BinkConversionResult(BinkConversionState.Failed, sha, null, exitCode, "Missing source SHA-256 identity.");
        if (cancelled)
            return new BinkConversionResult(BinkConversionState.Cancelled, sha, null, exitCode, "Conversion was cancelled.");
        if (timedOut)
            return new BinkConversionResult(BinkConversionState.TimedOut, sha, null, exitCode, "Conversion timed out; partial output file is not accepted.");
        if (exitCode != 0)
            return new BinkConversionResult(BinkConversionState.Failed, sha, null, exitCode, $"Conversion exited with non-zero code {exitCode?.ToString() ?? "null"}.");
        if (!outputExists || string.IsNullOrWhiteSpace(outputPath))
            return new BinkConversionResult(BinkConversionState.Failed, sha, null, exitCode, "Conversion reported exit code 0 but produced no output file.");

        return new BinkConversionResult(BinkConversionState.Succeeded, sha, outputPath, exitCode);
    }
}

public enum BinkTriggerKind
{
    Startup,
    Intro,
    Quest,
    Ending,
}

public sealed record BinkTriggerRequest(
    BinkTriggerKind Kind,
    string FileName,
    bool Interruptible,
    bool MuteAudio,
    bool MuteMusic,
    bool Letterbox,
    bool IsNewGameBink = false);

public sealed record BinkTriggerOutcome(
    bool Started,
    bool Deduplicated,
    IReadOnlyList<string> MutedBuses,
    string? RejectionReason = null);

public sealed class BinkTriggerController
{
    private BinkTriggerRequest? _active;
    private bool _pausedBefore;
    private bool _menuOpenBefore;

    public BinkTriggerRequest? Active => _active;

    public bool IsPlaying => _active is not null;

    public BinkTriggerOutcome TryBegin(BinkTriggerRequest request, bool pausedBefore, bool menuOpenBefore, string? resolvedVideoPath = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.FileName))
            return new BinkTriggerOutcome(false, false, [], "Movie filename is empty.");
        if (_active is not null)
            return new BinkTriggerOutcome(false, false, [], $"Movie '{_active.FileName}' is already active.");

        if (NewGameIntroBinkHandoff.TryConsumeDuplicate(request.FileName, resolvedVideoPath, request.IsNewGameBink))
            return new BinkTriggerOutcome(false, true, []);

        _active = request;
        _pausedBefore = pausedBefore;
        _menuOpenBefore = menuOpenBefore;
        var muted = ScriptMovieHold.MutedBuses(request.MuteAudio, request.MuteMusic).ToArray();
        return new BinkTriggerOutcome(true, false, muted);
    }

    public bool TrySkip(IntroSkipInput input, out bool pausedAfter, bool menuOpenNow = false)
    {
        pausedAfter = ScriptMovieHold.PausedAfter(_pausedBefore, _menuOpenBefore, menuOpenNow);
        if (_active is null || !_active.Interruptible || input == IntroSkipInput.None)
            return false;
        return Complete(out pausedAfter, menuOpenNow);
    }

    public bool TrySkip(IntroSkipInput input) => TrySkip(input, out _);

    public bool Complete(out bool pausedAfter, bool menuOpenNow = false)
    {
        pausedAfter = ScriptMovieHold.PausedAfter(_pausedBefore, _menuOpenBefore, menuOpenNow);
        if (_active is null)
            return false;
        _active = null;
        return true;
    }

    public bool Abort(out bool pausedAfter, bool menuOpenNow = false) =>
        Complete(out pausedAfter, menuOpenNow);
}
