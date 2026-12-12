using System.Diagnostics;

namespace OpenCommonwealth.Services.GameDataConversion;

public enum ConvertOutcome { Completed, Cancelled, Failed }

public sealed record ConvertResult(ConvertOutcome Outcome, string Message, ConvertStage? FailedStage, int StagesRun);

public sealed record ConvertProgress(int StageIndex, int StageCount, ConvertStage Stage, string Command, double? StageFraction, double Overall, long MemoryMb, string Line);

public sealed class ConvertRunner
{
    public const int MemoryCeilingExitCode = ChildExit.CeilingHit;
    public const int MaxChunks = 2000;
    private const int TailLines = 30;

    private readonly Func<ConvertCommand, ProcessStartInfo> _start;
    private readonly Func<ProcessStartInfo, Process?> _startProcess;
    private readonly Func<PlannedStage, double?>? _stageFraction;
    private readonly Func<Process, long> _memoryMb;
    private readonly int _pollMs;
    private volatile Process? _live;

    public ConvertRunner(Func<ConvertCommand, ProcessStartInfo> start, Func<ProcessStartInfo, Process?> startProcess,
        Func<PlannedStage, double?>? stageFraction = null,
        Func<Process, long>? memoryMb = null, int pollMs = 500)
    {
        _start = start;
        _startProcess = startProcess;
        _stageFraction = stageFraction;
        _memoryMb = memoryMb ?? ProcessTree.WorkingSetMb;
        _pollMs = pollMs;
    }

    public static long WorkingSetMb(Process p)
    {
        p.Refresh();
        return p.WorkingSet64 / (1024 * 1024);
    }

    public ConvertResult Run(ConvertPlan plan, Action<ConvertProgress> report, CancellationToken cancel)
    {
        var stages = plan.ToRun.ToList();
        var carriedOn = new List<string>();
        for (var i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            for (var c = 0; c < stage.Commands.Count; c++)
            {
                if (cancel.IsCancellationRequested) return new ConvertResult(ConvertOutcome.Cancelled, "cancelled before " + stage.Commands[c].Label, null, i);
                var fail = RunCommandChunks(stage, stage.Commands[c], i, stages.Count, c, stage.Commands.Count, report, cancel, out var cancelled);
                if (cancelled) return new ConvertResult(ConvertOutcome.Cancelled, $"cancelled during {stage.Commands[c].Label}", stage.Spec.Stage, i);
                if (fail == null) continue;
                if (!stage.Commands[c].BestEffort) return new ConvertResult(ConvertOutcome.Failed, $"{stage.Commands[c].Label}: {fail}", stage.Spec.Stage, i);
                carriedOn.Add($"{stage.Commands[c].Label} failed: {fail}");
                report(new ConvertProgress(i, stages.Count, stage.Spec.Stage, stage.Commands[c].Label, null,
                    (i + (c + 1.0) / stage.Commands.Count) / stages.Count, 0, $"{stage.Commands[c].Label}: {fail}; carrying on without it"));
            }
        }
        return new ConvertResult(ConvertOutcome.Completed, FinishedMessage(carriedOn), null, stages.Count);
    }

    public static string FinishedMessage(IReadOnlyCollection<string> carriedOn) =>
        carriedOn.Count == 0 ? "all stages finished" : "all stages finished, but " + string.Join("; ", carriedOn);

    public void KillNow()
    {
        var p = _live;
        if (p != null) Kill(p);
    }

    private string? RunCommandChunks(PlannedStage stage, ConvertCommand cmd, int si, int sCount, int ci, int cCount,
        Action<ConvertProgress> report, CancellationToken cancel, out bool cancelled)
    {
        for (var chunk = 0; chunk < MaxChunks; chunk++)
        {
            var resume = chunk > 0 && (stage.Spec.Stage == ConvertStage.Hair || (stage.Spec.Stage is ConvertStage.Hkx or ConvertStage.Ba2 && cmd.Args.Contains("--force")));
            var next = resume
                ? cmd with { Args = cmd.Args.Append("--resume-forced").ToArray() } : cmd;
            var fail = RunCommand(stage, next, si, sCount, ci, cCount, report, cancel, out cancelled, out var code);
            if (cancelled || fail != null || code != ChildExit.ChunkDone) return fail;
        }
        cancelled = false;
        return $"stopped after {MaxChunks} restarts without finishing";
    }

    private string? RunCommand(PlannedStage stage, ConvertCommand cmd, int si, int sCount, int ci, int cCount,
        Action<ConvertProgress> report, CancellationToken cancel, out bool cancelled, out int exitCode)
    {
        cancelled = false;
        exitCode = 0;
        var tail = new Queue<string>();
        var lastLine = "";
        void OnLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (tail) { tail.Enqueue(line); while (tail.Count > TailLines) tail.Dequeue(); lastLine = line; }
        }

        var psi = _start(cmd);
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        Process? p;
        try { p = _startProcess(psi); }
        catch (Exception ex) { return $"could not start: {ex.Message}"; }
        if (p == null) return "could not start the child process";

        _live = p;
        using (p)
        {
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            try
            {
                while (!p.WaitForExit(_pollMs))
                {
                    if (cancel.IsCancellationRequested) { Kill(p); cancelled = true; return null; }
                    var mem = SafeMemory(p);
                    if (mem > cmd.HardKillMb)
                    {
                        Kill(p);
                        return $"killed at {mem:N0} MB, over the {cmd.HardKillMb:N0} MB memory ceiling; raise the ceiling or lower the worker threads and run again" + Resume(stage);
                    }
                    string line;
                    lock (tail) line = lastLine;
                    var frac = Fraction(stage, ci, cCount);
                    report(new ConvertProgress(si, sCount, stage.Spec.Stage, cmd.Label, frac, (si + (frac ?? 0)) / sCount, mem, line));
                }
                p.WaitForExit();
            }
            finally
            {
                if (!p.HasExited) Kill(p);
            }

            _live = null;
            exitCode = p.ExitCode;
            if (p.ExitCode is 0 or ChildExit.ChunkDone) return null;
            string text;
            lock (tail) text = string.Join(" | ", tail.TakeLast(6));
            if (p.ExitCode == ChildExit.ParentGone) return "the converter stopped because the editor process it watches was gone";
            if (p.ExitCode == MemoryCeilingExitCode && stage.Spec.ChildMemoryGuard)
                return $"stopped itself at the {cmd.SoftCeilingMb:N0} MB memory ceiling" + Resume(stage);
            return $"exit code {p.ExitCode}" + (text.Length > 0 ? $": {text}" : "");
        }
    }

    private double? Fraction(PlannedStage stage, int ci, int cCount)
    {
        var f = _stageFraction?.Invoke(stage);
        if (cCount > 1) return (ci + (f ?? 0)) / cCount;
        return f;
    }

    private static string Resume(PlannedStage stage) => stage.Spec.Resumable ? " (progress is kept; run again to resume)" : "";

    private long SafeMemory(Process p)
    {
        try { return _memoryMb(p); }
        catch (Exception ex)
        {
            Trace.TraceInformation($"Child memory sample ignored: {ex.Message}");
            return 0;
        }
    }

    private static void Kill(Process p)
    {
        try { p.Kill(true); p.WaitForExit(5000); }
        catch (Exception ex)
        {
            Trace.TraceInformation($"Child process kill ignored after exit: {ex.Message}");
        }
    }
}
