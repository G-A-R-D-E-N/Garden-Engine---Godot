using System.Collections.Concurrent;
using System.Diagnostics;

namespace OpenCommonwealth.Services.GameDataConversion;

public enum ConvertOutcome { Completed, Cancelled, Failed }

public static class PublishSignal
{
    public const string Line = "GARDEN_CONVERT_PUBLISHING";

    public const string DoneLine = "GARDEN_CONVERT_PUBLISHED";

    public static void Announce() => Write(Line);

    public static void AnnounceDone() => Write(DoneLine);

    private static void Write(string line)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();
    }
}

public sealed record ConvertResult(ConvertOutcome Outcome, string Message, ConvertStage? FailedStage, int StagesRun);

public sealed record ConvertProgress(int StageIndex, int StageCount, ConvertStage Stage, string Command, double? StageFraction, double Overall, long MemoryMb, string Line);

public sealed record ConvertRunnerOptions
{
    public Func<PlannedStage, double?>? StageFraction { get; init; }
    public Func<Process, long>? MemoryMb { get; init; }
    public int PollMs { get; init; } = 500;
    public int MaxParallelStages { get; init; } = ConvertRunner.DefaultMaxParallelStages;
    public long? TotalMemoryBudgetMb { get; init; }
    public string? OutputDir { get; init; }
    public Action<PlannedStage>? OnStageCompleted { get; init; }
    public TimeSpan? StageInactivityTimeout { get; init; }
}

internal readonly record struct CommandExecution(PlannedStage Stage, ConvertCommand Command, int StageIndex, int CommandIndex, int CommandCount);

internal sealed class CarriedOnNotes
{
    private readonly List<string> _notes = new();

    public void Add(string note)
    {
        lock (_notes) _notes.Add(note);
    }

    public IReadOnlyCollection<string> Snapshot()
    {
        lock (_notes) return _notes.ToArray();
    }
}

internal readonly record struct ProgressSample
{
    public int StageIndex { get; init; }
    public ConvertStage Stage { get; init; }
    public string CommandLabel { get; init; }
    public int CommandIndex { get; init; }
    public int CommandCount { get; init; }
    public double? Fraction { get; init; }
    public long MemoryMb { get; init; }
    public string Line { get; init; }
}

internal sealed class ProcessMonitorState
{
    private const int TailLines = 30;
    private readonly Queue<string> _tail = new();
    private readonly ConcurrentQueue<string> _notices = new();
    private readonly TaskCompletionSource<bool> _stdoutEof = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _stderrEof = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _lastActivityTicks = Stopwatch.GetTimestamp();
    private double? _lastFraction;
    private string _lastLine = "";
    private bool _publishing;

    public static TimeSpan EffectiveInactivityTimeout(TimeSpan? configured) =>
        configured is { } ts ? (ts > TimeSpan.Zero ? ts : Timeout.InfiniteTimeSpan) : ConvertRunner.DefaultStageInactivityTimeout;

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalSeconds < 60.0)
            return $"{duration.TotalSeconds:F1}s";
        if (duration.TotalMinutes < 60.0)
            return $"{duration.TotalMinutes:F1}m";
        return $"{duration.TotalHours:F1}h";
    }

    public void OnStdoutData(string? line)
    {
        if (line is null) _stdoutEof.TrySetResult(true);
        else OnLine(line);
    }

    public void OnStderrData(string? line)
    {
        if (line is null) _stderrEof.TrySetResult(true);
        else OnLine(line);
    }

    public void WaitForOutputEof(TimeSpan timeout)
    {
        try { Task.WhenAll(_stdoutEof.Task, _stderrEof.Task).Wait(timeout); }
        catch (AggregateException ex) { Trace.TraceInformation($"Child output EOF wait ended: {ex.Message}"); }
    }

    public void RecordFraction(double? fraction)
    {
        if (fraction is not { } fv || !double.IsFinite(fv))
            return;
        if (_lastFraction is { } prev)
        {
            if (fv <= prev) return;
            _lastFraction = fv;
            TouchActivity();
            return;
        }
        _lastFraction = fv;
        if (fv > 0.0)
            TouchActivity();
    }

    public bool CheckInactivityTimeout(TimeSpan timeout, out TimeSpan idle)
    {
        if (timeout == Timeout.InfiniteTimeSpan || timeout <= TimeSpan.Zero)
        {
            idle = TimeSpan.Zero;
            return false;
        }
        idle = Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastActivityTicks));
        return idle >= timeout;
    }

    public bool TryDequeueNotice(out string line) => _notices.TryDequeue(out line!);

    public string ReadLastLine()
    {
        lock (_tail) return _lastLine;
    }

    public bool IsPublishing()
    {
        lock (_tail) return _publishing;
    }

    public string TailSummary(int maxLines = 6)
    {
        lock (_tail) return string.Join(" | ", _tail.TakeLast(maxLines));
    }

    private void OnLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        TouchActivity();
        bool notice = ConvertRunner.IsNotice(line);
        if (notice)
            _notices.Enqueue(line);
        lock (_tail)
        {
            _tail.Enqueue(line);
            while (_tail.Count > TailLines)
                _tail.Dequeue();
            if (!notice)
                _lastLine = line;
            _publishing = line == PublishSignal.Line || (_publishing && line != PublishSignal.DoneLine);
        }
    }

    private void TouchActivity() =>
        Interlocked.Exchange(ref _lastActivityTicks, Stopwatch.GetTimestamp());
}
