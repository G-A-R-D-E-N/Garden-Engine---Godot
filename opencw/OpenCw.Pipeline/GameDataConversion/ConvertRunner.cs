using System.Diagnostics;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class ConvertRunner
{
    public const string WorldspaceTimingPrefix = "[worldspace-timing]";
    public const string RigsTimingPrefix = "[rigs-timing]";

    // Both --stages all front ends must print these regardless of their progress rate limit.
    public static bool IsNotice(string line) =>
        line.StartsWith("WARNING:", StringComparison.Ordinal)
        || line.Contains(WorldspaceTimingPrefix, StringComparison.Ordinal) || line.Contains(RigsTimingPrefix, StringComparison.Ordinal);

    public const int MemoryCeilingExitCode = ChildExit.CeilingHit;
    public const int MaxChunks = 2000;
    public const int DefaultMaxParallelStages = 3;
    public static readonly TimeSpan DefaultStageInactivityTimeout = TimeSpan.FromMinutes(30);
    private const double DefaultRamBudgetFraction = 0.80;
    private const long MinDefaultMemoryBudgetMb = 4096;

    private readonly Func<ConvertCommand, CancellationToken, ProcessStartInfo> _start;
    private readonly Func<ProcessStartInfo, Process?> _startProcess;
    private readonly ConvertRunnerOptions _options;
    private readonly Func<Process, long> _memoryMb;
    private readonly int _maxParallelStages;
    private readonly long _totalMemoryBudgetMb;
    private readonly TimeSpan _stageInactivityTimeout;
    private readonly object _activeLock = new();
    private readonly HashSet<Process> _activeProcesses = new();
    private volatile bool _killedNow;
    private volatile CancellationTokenSource _stop = new();

    public ConvertRunner(Func<ConvertCommand, ProcessStartInfo> start, Func<ProcessStartInfo, Process?> startProcess,
        Func<PlannedStage, double?>? stageFraction = null,
        Func<Process, long>? memoryMb = null, int pollMs = 500)
        : this(start, startProcess, new ConvertRunnerOptions
        {
            StageFraction = stageFraction,
            MemoryMb = memoryMb,
            PollMs = pollMs,
        })
    {
    }

    public ConvertRunner(Func<ConvertCommand, ProcessStartInfo> start, Func<ProcessStartInfo, Process?> startProcess,
        ConvertRunnerOptions options)
        : this((cmd, _) => start(cmd), startProcess, options)
    {
    }

    public ConvertRunner(Func<ConvertCommand, CancellationToken, ProcessStartInfo> start,
        Func<ProcessStartInfo, Process?> startProcess, ConvertRunnerOptions options)
    {
        _start = start;
        _startProcess = startProcess;
        _options = options ?? new ConvertRunnerOptions();
        _memoryMb = _options.MemoryMb ?? ProcessTree.WorkingSetMb;
        _maxParallelStages = Math.Max(1, _options.MaxParallelStages);
        _totalMemoryBudgetMb = _options.TotalMemoryBudgetMb is { } budget && budget > 0 ? budget : DefaultTotalMemoryBudgetMb();
        _stageInactivityTimeout = ProcessMonitorState.EffectiveInactivityTimeout(_options.StageInactivityTimeout);
    }

    public static long TotalMemoryBudgetMb(int? commitCapMb, long requestedMb)
    {
        long total = Math.Min(DefaultTotalMemoryBudgetMb(), commitCapMb ?? long.MaxValue);
        return requestedMb > 0 ? Math.Min(total, requestedMb) : total;
    }

    public static long DefaultTotalMemoryBudgetMb()
    {
        long availableMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024L * 1024L);
        long baseBudgetMb = availableMb <= 0
            ? Math.Max(MinDefaultMemoryBudgetMb, ConvertSettings.DefaultMemoryCeilingMb * 2L)
            : Math.Max(MinDefaultMemoryBudgetMb, (long)(availableMb * DefaultRamBudgetFraction));
        int clampedBase = (int)Math.Min(baseBudgetMb, int.MaxValue);
        var decision = VirtualCommitBudget.Resolve(clampedBase, DefaultMaxParallelStages, VirtualCommitBudget.QueryAvailableCommitMb());
        return decision.EffectiveCeilingMb;
    }

    public static long WorkingSetMb(Process p)
    {
        p.Refresh();
        return p.WorkingSet64 / (1024 * 1024);
    }

    public ConvertResult Run(ConvertPlan plan, Action<ConvertProgress> report, CancellationToken cancel)
    {
        var stages = plan.ToRun.ToList();
        if (stages.Count == 0)
            return new ConvertResult(ConvertOutcome.Completed, FinishedMessage([]), null, 0);

        if (cancel.IsCancellationRequested)
        {
            string firstLabel = stages[0].Commands.Count > 0 ? stages[0].Commands[0].Label : stages[0].Spec.Title;
            return new ConvertResult(ConvertOutcome.Cancelled, "cancelled before " + firstLabel, null, 0);
        }

        _killedNow = false;
        _stop = new CancellationTokenSource();
        var deps = BuildDependencyGraph(stages);
        var state = new RunState(stages, deps, new RunConfig(_maxParallelStages, _totalMemoryBudgetMb, report, _options.OnStageCompleted));

        using var externalCancelReg = cancel.Register(() =>
        {
            KillNow();
            lock (state.Gate) Monitor.PulseAll(state.Gate);
        });

        RunSchedulerLoop(state, cancel);

        if (cancel.IsCancellationRequested)
            return new ConvertResult(ConvertOutcome.Cancelled, state.CancelMessage(), state.CancelledStage, state.CompletedCount);
        if (state.Failure is { } failed)
            return new ConvertResult(ConvertOutcome.Failed, failed.Message, failed.Stage, state.CompletedCount);
        return new ConvertResult(ConvertOutcome.Completed, FinishedMessage(state.CarriedOn.Snapshot(), state.WarningsSnapshot()), null, stages.Count);
    }

    private void RunSchedulerLoop(RunState state, CancellationToken externalCancel)
    {
        var activeTasks = new List<Task>();
        while (true)
        {
            List<int> toLaunch;
            bool shouldWait;
            lock (state.Gate)
            {
                if (state.StopRequested || externalCancel.IsCancellationRequested)
                    break;
                if (state.SettledCount == state.Stages.Count)
                    break;

                toLaunch = state.PickReadyStagesLocked();
                if (toLaunch.Count == 0 && state.RunningCount == 0)
                {
                    state.SetFailureLocked(null, "dependency cycle prevented remaining stages from running");
                    break;
                }
                shouldWait = toLaunch.Count == 0;
            }

            foreach (int stageIndex in toLaunch)
            {
                int idx = stageIndex;
                var task = Task.Run(() => ExecuteStage(state, idx, externalCancel));
                activeTasks.Add(task);
            }

            if (shouldWait)
            {
                lock (state.Gate)
                {
                    if (!state.StopRequested && !externalCancel.IsCancellationRequested
                        && state.SettledCount < state.Stages.Count && !state.HasLaunchableStageLocked())
                    {
                        Monitor.Wait(state.Gate, _options.PollMs);
                    }
                }
            }
        }

        if (activeTasks.Count > 0)
            Task.WhenAll(activeTasks).GetAwaiter().GetResult();
    }

    private void ExecuteStage(RunState state, int stageIndex, CancellationToken externalCancel)
    {
        var stage = state.Stages[stageIndex];
        bool succeeded = true;
        bool runAgainAlone = false;
        try
        {
            for (int c = 0; c < stage.Commands.Count; c++)
            {
                var cmd = stage.Commands[c];
                if (externalCancel.IsCancellationRequested)
                {
                    state.RecordCancel(stage.Spec.Stage, "cancelled before " + cmd.Label);
                    succeeded = false;
                    return;
                }

                var exec = new CommandExecution(stage, cmd, stageIndex, c, stage.Commands.Count);
                string? fail = RunCommandChunks(state, exec, externalCancel, out bool cancelled);
                bool overBudget = state.WasBudgetKilled(stageIndex);
                if (cancelled)
                {
                    if (externalCancel.IsCancellationRequested)
                        state.RecordCancel(stage.Spec.Stage, $"cancelled during {cmd.Label}");
                    else
                        state.RecordFailure(stage.Spec.Stage, $"{cmd.Label}: stopped before it finished");
                    succeeded = false;
                    return;
                }
                if (fail == null) continue;

                if (overBudget && state.MayRunAgainAlone(stageIndex))
                {
                    runAgainAlone = true;
                    return;
                }
                // A best-effort command whose child survived the kill still fails the stage.
                if (!cmd.BestEffort || overBudget || state.IsStillRunning(stageIndex))
                {
                    state.RecordFailure(stage.Spec.Stage, $"{cmd.Label}: {fail}");
                    succeeded = false;
                    return;
                }

                state.RecordBestEffortFailure(exec, fail);
            }
        }
        catch (Exception ex)
        {
            state.RecordFailure(stage.Spec.Stage, $"{stage.Spec.Title}: {ex.Message}");
            succeeded = false;
        }
        finally
        {
            if (runAgainAlone) state.RequeueAlone(stageIndex);
            else state.FinishStage(stageIndex, succeeded);
        }
    }

    public static string FinishedMessage(IReadOnlyCollection<string> carriedOn) =>
        FinishedMessage(carriedOn, null);

    public static string FinishedMessage(IReadOnlyCollection<string> carriedOn, IReadOnlyCollection<string>? warnings)
    {
        string msg = carriedOn.Count == 0 ? "all stages finished" : "all stages finished, but " + string.Join("; ", carriedOn);
        return warnings is { Count: > 0 } ? $"{msg} ({string.Join("; ", warnings)})" : msg;
    }

    public static double EffectiveStageWeight(double weight) =>
        double.IsFinite(weight) && weight > 0.0 ? weight : 1.0;

    public static double ComputeWeightedOverall(IReadOnlyList<PlannedStage> stages, IReadOnlyList<double> stageProgress)
    {
        if (stages.Count == 0) return 1.0;
        double weightedSum = 0.0;
        double totalWeight = 0.0;
        for (int i = 0; i < stages.Count; i++)
        {
            double w = EffectiveStageWeight(stages[i].Spec.ProgressWeight);
            totalWeight += w;
            double p = i < stageProgress.Count && double.IsFinite(stageProgress[i]) ? Math.Clamp(stageProgress[i], 0.0, 1.0) : 0.0;
            weightedSum += p * w;
        }
        return totalWeight > 0.0 ? Math.Clamp(weightedSum / totalWeight, 0.0, 1.0) : 0.0;
    }

    public void KillNow()
    {
        _killedNow = true;
        _stop.Cancel();
        Process[] snapshot;
        lock (_activeLock)
            snapshot = _activeProcesses.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
            Kill(snapshot[i]);
    }

    internal static HashSet<int>[] BuildDependencyGraph(IReadOnlyList<PlannedStage> stages)
    {
        var deps = new HashSet<int>[stages.Count];
        for (int i = 0; i < stages.Count; i++)
            deps[i] = new HashSet<int>();

        for (int i = 0; i < stages.Count; i++)
        {
            var spec = stages[i].Spec;
            foreach (var depStage in spec.DependsOn)
            {
                for (int j = 0; j < stages.Count; j++)
                {
                    if (j != i && stages[j].Spec.Stage == depStage)
                        deps[i].Add(j);
                }
            }

            // Never run two entries for the same stage concurrently (they share output/progress paths).
            for (int j = 0; j < i; j++)
            {
                if (stages[j].Spec.Stage == spec.Stage)
                    deps[i].Add(j);
            }

            if (spec.Stage == ConvertStage.StartWorld)
            {
                for (int j = 0; j < stages.Count; j++)
                {
                    if (stages[j].Spec.Stage is ConvertStage.Cells or ConvertStage.Worldspace)
                        deps[i].Add(j);
                }
            }

            // Meshes and LodNifs both write to the mesh/texture cache via convert_main.tscn.
            if (spec.Stage == ConvertStage.LodNifs)
            {
                for (int j = 0; j < stages.Count; j++)
                {
                    if (j != i && stages[j].Spec.Stage == ConvertStage.Meshes)
                        deps[i].Add(j);
                }
            }
        }
        return deps;
    }

    private string? RunCommandChunks(RunState state, CommandExecution exec, CancellationToken cancel, out bool cancelled)
    {
        for (var chunk = 0; chunk < MaxChunks; chunk++)
        {
            var resume = chunk > 0 && (exec.Stage.Spec.Stage is ConvertStage.Hair or ConvertStage.Hkx or ConvertStage.Ba2 || (exec.Stage.Spec.Stage is ConvertStage.Meshes or ConvertStage.Audio && exec.Command.Args.Contains("--force")));
            var next = resume
                ? exec with { Command = exec.Command with { Args = exec.Command.Args.Append("--resume-forced").ToArray() } }
                : exec;
            var fail = RunCommand(state, next, cancel, out cancelled, out var code);
            if (cancelled || fail != null || code != ChildExit.ChunkDone) return fail;
        }
        cancelled = false;
        return $"stopped after {MaxChunks} restarts without finishing";
    }

    private string? RunCommand(RunState state, CommandExecution exec, CancellationToken cancel, out bool cancelled, out int exitCode)
    {
        cancelled = false;
        exitCode = 0;
        if (cancel.IsCancellationRequested || _killedNow)
        {
            cancelled = true;
            return null;
        }

        var commandStartUtc = DateTime.UtcNow;
        var runToken = Guid.NewGuid().ToString("N");
        var (startError, p, startCancelled) = TryStartAndTrackProcess(exec.Command, runToken, cancel);
        if (startCancelled)
        {
            cancelled = true;
            return null;
        }
        if (startError != null || p == null)
            return startError;

        var monitor = new ProcessMonitorState();
        void ReportNotices(Process proc)
        {
            long? memory = null;
            while (monitor.TryDequeueNotice(out var line))
                state.ReportProgress(new ProgressSample
                {
                    StageIndex = exec.StageIndex, Stage = exec.Stage.Spec.Stage, CommandLabel = exec.Command.Label,
                    CommandIndex = exec.CommandIndex, CommandCount = exec.CommandCount,
                    Fraction = Fraction(exec.Stage, exec.CommandIndex, exec.CommandCount), MemoryMb = memory ??= SafeMemory(proc), Line = line,
                });
        }

        using (p)
        {
            p.OutputDataReceived += (_, e) => monitor.OnStdoutData(e.Data);
            p.ErrorDataReceived += (_, e) => monitor.OnStderrData(e.Data);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            var (monitorError, monitorCancelled) = MonitorRunningProcess(p, state, exec, monitor, cancel);
            ReportNotices(p);
            if (monitorCancelled)
            {
                cancelled = true;
                return null;
            }
            if (monitorError != null)
                return monitorError;

            exitCode = p.ExitCode;
            if (StageProgress.AcceptTeardownCrash(_options.OutputDir, exec.Stage.Spec, exitCode, commandStartUtc, runToken, out var progress))
            {
                string warning = $"WARNING: {exec.Stage.Spec.Title} exited with native crash {exitCode} during teardown after completing cleanly ({progress!.Done}/{progress.Total}, 0 failed); continuing.";
                Trace.TraceWarning(warning);
                state.RecordWarning(warning);
                state.ReportProgress(new ProgressSample
                {
                    StageIndex = exec.StageIndex, Stage = exec.Stage.Spec.Stage, CommandLabel = exec.Command.Label,
                    CommandIndex = exec.CommandIndex, CommandCount = exec.CommandCount,
                    Fraction = Fraction(exec.Stage, exec.CommandIndex, exec.CommandCount), MemoryMb = 0, Line = warning,
                });
                exitCode = 0;
            }
            if (exitCode == ChildExit.PartialFailure)
            {
                state.CarriedOn.Add($"{exec.Command.Label}: some items failed, see the log");
                exitCode = 0;
            }
            return ClassifyProcessExit(exec.Stage, exec.Command, exitCode, monitor);
        }
    }

    private (string? Error, Process? Process, bool Cancelled) TryStartAndTrackProcess(ConvertCommand cmd, string runToken, CancellationToken cancel)
    {
        Process? started;
        var stop = _stop.Token;
        try
        {
            var psi = _start(cmd, stop);
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = psi.StandardErrorEncoding = System.Text.Encoding.UTF8;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.Environment[StageProgress.RunTokenEnvVar] = runToken;
            started = _startProcess(psi);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return (null, null, true); }
        catch (Exception ex) { return ($"could not start: {ex.Message}", null, false); }
        if (started == null) return ("could not start the child process", null, false);

        bool tracked = false;
        lock (_activeLock)
        {
            if (!_killedNow && !cancel.IsCancellationRequested)
            {
                _activeProcesses.Add(started);
                tracked = true;
            }
        }
        if (!tracked)
        {
            using (started) Kill(started);
            return (null, null, true);
        }
        return (null, started, false);
    }

    private (string? Error, bool Cancelled) MonitorRunningProcess(Process p, RunState state, CommandExecution exec, ProcessMonitorState monitor, CancellationToken cancel)
    {
        var stage = exec.Stage;
        var cmd = exec.Command;
        try
        {
            while (!p.WaitForExit(_options.PollMs))
            {
                if (cancel.IsCancellationRequested) { Kill(p); return (null, true); }
                var mem = SafeMemory(p);
                if (mem > cmd.HardKillMb)
                {
                    Kill(p);
                    return ($"killed at {mem:N0} MB, over the {cmd.HardKillMb:N0} MB memory ceiling; raise the ceiling or lower the worker threads and run again" + Resume(stage), false);
                }
                if (!monitor.IsPublishing() && state.PushesPastTotalBudget(exec.StageIndex, cmd.ReservationMb > 0 ? cmd.ReservationMb : cmd.SoftCeilingMb, mem))
                {
                    Kill(p);
                    return ($"killed at {mem:N0} MB: the stages running together passed the total memory budget and this one was over its share; raise the ceiling or lower the worker threads and run again" + Resume(stage), false);
                }
                var frac = Fraction(stage, exec.CommandIndex, exec.CommandCount);
                monitor.RecordFraction(frac);
                if (monitor.CheckInactivityTimeout(_stageInactivityTimeout, out var idle))
                {
                    Kill(p);
                    return ($"killed after {ProcessMonitorState.FormatDuration(idle)} without output or progress (inactivity timeout {ProcessMonitorState.FormatDuration(_stageInactivityTimeout)}); raise --stage-timeout-seconds or pass 0 to disable" + Resume(stage), false);
                }
                while (monitor.TryDequeueNotice(out var notice))
                    state.ReportProgress(new ProgressSample
                    {
                        StageIndex = exec.StageIndex, Stage = stage.Spec.Stage, CommandLabel = cmd.Label,
                        CommandIndex = exec.CommandIndex, CommandCount = exec.CommandCount,
                        Fraction = frac, MemoryMb = mem, Line = notice,
                    });
                state.ReportProgress(new ProgressSample
                {
                    StageIndex = exec.StageIndex,
                    Stage = stage.Spec.Stage,
                    CommandLabel = cmd.Label,
                    CommandIndex = exec.CommandIndex,
                    CommandCount = exec.CommandCount,
                    Fraction = frac,
                    MemoryMb = mem,
                    Line = monitor.ReadLastLine(),
                });
            }
            state.ClearLiveSample(exec.StageIndex);
            p.WaitForExit();
            monitor.WaitForOutputEof(TimeSpan.FromSeconds(5));
        }
        finally
        {
            lock (_activeLock) _activeProcesses.Remove(p);
            if (!p.HasExited) Kill(p);
            if (!p.HasExited) state.MarkStillRunning(exec.StageIndex);
            state.ClearLiveSample(exec.StageIndex);
        }

        return (null, cancel.IsCancellationRequested);
    }

    private static string? ClassifyProcessExit(PlannedStage stage, ConvertCommand cmd, int exitCode, ProcessMonitorState monitor)
    {
        if (exitCode is 0 or ChildExit.ChunkDone) return null;
        string text = monitor.TailSummary(6);
        if (exitCode == ChildExit.ParentGone) return "the converter stopped because the editor process it watches was gone";
        if (exitCode == MemoryCeilingExitCode && stage.Spec.ChildMemoryGuard)
            return $"stopped itself at the {cmd.SoftCeilingMb:N0} MB memory ceiling" + Resume(stage);
        return $"exit code {exitCode}" + (text.Length > 0 ? $": {text}" : "");
    }

    private double? Fraction(PlannedStage stage, int ci, int cCount)
    {
        var raw = _options.StageFraction?.Invoke(stage);
        double? f = raw is { } v && double.IsFinite(v) ? Math.Clamp(v, 0.0, 1.0) : null;
        if (cCount > 1) return (ci + (f ?? 0.0)) / cCount;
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

    private readonly record struct RunConfig(int MaxParallelStages, long TotalMemoryBudgetMb, Action<ConvertProgress> Report, Action<PlannedStage>? OnStageCompleted);

    private sealed class RunState
    {
        private readonly HashSet<int>[] _deps;
        private readonly bool[] _started;
        private readonly bool[] _completed;
        private readonly long[] _stageBudgetMb;
        private readonly long[] _stageLiveMb;
        private readonly HashSet<int> _budgetKills = [];
        private readonly HashSet<int> _runsAlone = [];
        private readonly HashSet<int> _stillRunning = [];
        private readonly List<(ConvertStage? Stage, string Message)> _failures = [];
        private readonly double[] _stageProgress;
        private readonly double[] _stageWeights;
        private readonly int[] _launchOrder;
        private readonly double _totalWeight;
        private readonly int _maxParallelStages;
        private readonly long _totalMemoryBudgetMb;
        private readonly Action<ConvertProgress> _report;
        private readonly Action<PlannedStage>? _onStageCompleted;
        private readonly object _reportGate = new();
        private readonly List<string> _warnings = new();
        private double _maxOverall;
        private double _lastEmittedOverall;
        private string? _cancelMessage;

        public object Gate { get; } = new();
        public CarriedOnNotes CarriedOn { get; } = new();
        public IReadOnlyList<PlannedStage> Stages { get; }
        public int RunningCount { get; private set; }
        public int CompletedCount { get; private set; }
        public int SettledCount { get; private set; }
        public (ConvertStage? Stage, string Message)? Failure =>
            _failures.Count == 0 ? null : (_failures[0].Stage, string.Join("; ", _failures.Select(f => f.Message)));
        public ConvertStage? CancelledStage { get; private set; }
        public bool StopRequested => _cancelMessage != null;

        public RunState(IReadOnlyList<PlannedStage> stages, HashSet<int>[] deps, RunConfig config)
        {
            Stages = stages;
            _deps = deps;
            _maxParallelStages = config.MaxParallelStages;
            _totalMemoryBudgetMb = config.TotalMemoryBudgetMb;
            _report = config.Report;
            _onStageCompleted = config.OnStageCompleted;
            _started = new bool[stages.Count];
            _completed = new bool[stages.Count];
            _stageBudgetMb = new long[stages.Count];
            _stageLiveMb = new long[stages.Count];
            _stageProgress = new double[stages.Count];
            _stageWeights = new double[stages.Count];
            double totalWeight = 0.0;
            for (int i = 0; i < stages.Count; i++)
            {
                _stageBudgetMb[i] = StageBudgetMb(stages[i]);
                double w = EffectiveStageWeight(stages[i].Spec.ProgressWeight);
                _stageWeights[i] = w;
                totalWeight += w;
            }
            _totalWeight = totalWeight > 0.0 ? totalWeight : stages.Count;
            _launchOrder = Enumerable.Range(0, stages.Count).OrderByDescending(i => _stageWeights[i]).ToArray();
        }

        private static long StageBudgetMb(PlannedStage stage)
        {
            long max = 0;
            for (int i = 0; i < stage.Commands.Count; i++)
            {
                var cmd = stage.Commands[i];
                long budget = cmd.ReservationMb > 0 ? cmd.ReservationMb : cmd.SoftCeilingMb;
                if (budget > max) max = budget;
            }
            return max;
        }

        private long ReservedMemoryMbLocked()
        {
            long sum = 0;
            for (int i = 0; i < Stages.Count; i++)
            {
                if (_started[i] && !_completed[i])
                    sum += Math.Max(_stageBudgetMb[i], _stageLiveMb[i]);
            }
            return sum;
        }

        private bool IsReadyLocked(int index)
        {
            if (_started[index]) return false;
            foreach (int dep in _deps[index])
                if (!_completed[dep]) return false;
            return true;
        }

        private bool FitsLocked(int index, long reservedMb)
        {
            if (RunningCount == 0) return true;
            if (_runsAlone.Contains(index) || _runsAlone.Any(i => _started[i] && !_completed[i])) return false;
            return reservedMb + _stageBudgetMb[index] <= _totalMemoryBudgetMb;
        }

        public bool HasLaunchableStageLocked()
        {
            if (RunningCount >= _maxParallelStages) return false;
            long reserved = ReservedMemoryMbLocked();
            for (int i = 0; i < Stages.Count; i++)
            {
                if (IsReadyLocked(i) && FitsLocked(i, reserved))
                    return true;
            }
            return false;
        }

        public List<int> PickReadyStagesLocked()
        {
            var picked = new List<int>();
            while (RunningCount < _maxParallelStages)
            {
                long reserved = ReservedMemoryMbLocked();
                int candidate = -1;
                foreach (int i in _launchOrder)
                {
                    if (IsReadyLocked(i) && FitsLocked(i, reserved))
                    {
                        candidate = i;
                        break;
                    }
                }
                if (candidate < 0) break;
                _started[candidate] = true;
                RunningCount++;
                picked.Add(candidate);
            }
            return picked;
        }

        public void SetFailureLocked(ConvertStage? stage, string message)
        {
            _failures.Add((stage, message));
            Monitor.PulseAll(Gate);
        }

        public bool MayRunAgainAlone(int stageIndex)
        {
            lock (Gate) return !_runsAlone.Contains(stageIndex) && !_stillRunning.Contains(stageIndex);
        }

        public bool IsStillRunning(int stageIndex)
        {
            lock (Gate) return _stillRunning.Contains(stageIndex);
        }

        // A child that survived the kill still writes to the cache: no retry, and nothing waiting on its output starts.
        public void MarkStillRunning(int stageIndex)
        {
            lock (Gate) _stillRunning.Add(stageIndex);
        }

        public void RequeueAlone(int stageIndex)
        {
            lock (Gate)
            {
                _runsAlone.Add(stageIndex);
                _budgetKills.Remove(stageIndex);
                _started[stageIndex] = false;
                RunningCount = Math.Max(0, RunningCount - 1);
                _stageLiveMb[stageIndex] = 0;
                _warnings.Add($"{Stages[stageIndex].Spec.Title} went over the total memory budget beside other stages and was run again on its own");
                Monitor.PulseAll(Gate);
            }
        }

        // A stage that needs a failed one is skipped; stages that only wait for it (shared output paths) still run.
        private void SettleFailedLocked(int stageIndex)
        {
            SettledCount++;
            var needed = Stages[stageIndex].Spec.Stage;
            for (int i = 0; i < Stages.Count; i++)
            {
                if (_started[i] || !_deps[i].Contains(stageIndex)) continue;
                if (!_stillRunning.Contains(stageIndex) && !Stages[i].Spec.DependsOn.Contains(needed)) continue;
                _started[i] = true;
                _failures.Add((Stages[i].Spec.Stage, $"{Stages[i].Spec.Title}: skipped because {Stages[stageIndex].Spec.Title} failed"));
                SettleFailedLocked(i);
            }
            _completed[stageIndex] = true;
        }

        public void RecordFailure(ConvertStage stage, string message)
        {
            lock (Gate)
                SetFailureLocked(stage, message);
        }

        public void RecordCancel(ConvertStage stage, string message)
        {
            lock (Gate)
            {
                if (_cancelMessage == null)
                {
                    _cancelMessage = message;
                    CancelledStage = stage;
                }
                Monitor.PulseAll(Gate);
            }
        }

        public string CancelMessage()
        {
            lock (Gate)
                return _cancelMessage ?? "cancelled";
        }

        public void RecordWarning(string warning)
        {
            lock (Gate) _warnings.Add(warning);
        }

        public IReadOnlyCollection<string> WarningsSnapshot()
        {
            lock (Gate) return _warnings.ToArray();
        }

        public void ReportProgress(ProgressSample sample)
        {
            ConvertProgress progress;
            lock (Gate)
            {
                _stageLiveMb[sample.StageIndex] = sample.MemoryMb;
                double fallback = sample.CommandCount > 1 ? (double)sample.CommandIndex / sample.CommandCount : 0.0;
                double candidate = sample.Fraction is { } fv && double.IsFinite(fv) ? fv : fallback;
                double stageValue = Math.Clamp(candidate, _stageProgress[sample.StageIndex], 1.0);
                _stageProgress[sample.StageIndex] = stageValue;
                double overall = ComputeOverallLocked();
                long reportedMem = RunningCount > 1 ? TotalLiveMemoryMbLocked() : sample.MemoryMb;
                progress = new ConvertProgress(sample.StageIndex, Stages.Count, sample.Stage, sample.CommandLabel, sample.Fraction, overall, reportedMem, sample.Line);
            }
            EmitProgress(progress);
        }

        public void RecordBestEffortFailure(CommandExecution exec, string fail)
        {
            ConvertProgress progress;
            lock (Gate)
            {
                CarriedOn.Add($"{exec.Command.Label} failed: {fail}");
                _stageLiveMb[exec.StageIndex] = 0;
                double stageValue = Math.Clamp((exec.CommandIndex + 1.0) / exec.CommandCount, _stageProgress[exec.StageIndex], 1.0);
                _stageProgress[exec.StageIndex] = stageValue;
                double overall = ComputeOverallLocked();
                long reportedMem = RunningCount > 1 ? TotalLiveMemoryMbLocked() : 0;
                progress = new ConvertProgress(exec.StageIndex, Stages.Count, exec.Stage.Spec.Stage, exec.Command.Label, null, overall, reportedMem, $"{exec.Command.Label}: {fail}; carrying on without it");
            }
            EmitProgress(progress);
        }

        public void FinishStage(int stageIndex, bool succeeded)
        {
            if (succeeded && _onStageCompleted != null)
            {
                try
                {
                    lock (_reportGate)
                        _onStageCompleted(Stages[stageIndex]);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"Stage completion callback failed for {Stages[stageIndex].Spec.Key}: {ex.Message}");
                }
            }
            lock (Gate)
            {
                RunningCount = Math.Max(0, RunningCount - 1);
                _stageLiveMb[stageIndex] = 0;
                if (succeeded)
                {
                    _completed[stageIndex] = true;
                    CompletedCount++;
                    SettledCount++;
                    _stageProgress[stageIndex] = 1.0;
                    _maxOverall = ComputeOverallLocked();
                }
                else SettleFailedLocked(stageIndex);
                Monitor.PulseAll(Gate);
            }
        }

        public void ClearLiveSample(int stageIndex)
        {
            lock (Gate) _stageLiveMb[stageIndex] = 0;
        }

        public bool PushesPastTotalBudget(int stageIndex, long reservationMb, long memoryMb)
        {
            lock (Gate)
            {
                bool over = RunningCount > 1 && reservationMb > 0 && memoryMb > reservationMb
                    && TotalLiveMemoryMbLocked() - _stageLiveMb[stageIndex] + memoryMb > _totalMemoryBudgetMb;
                if (over) { _stageLiveMb[stageIndex] = 0; _budgetKills.Add(stageIndex); }
                return over;
            }
        }

        public bool WasBudgetKilled(int stageIndex)
        {
            lock (Gate) return _budgetKills.Contains(stageIndex);
        }

        private long TotalLiveMemoryMbLocked()
        {
            long sum = 0;
            for (int i = 0; i < _stageLiveMb.Length; i++) sum += _stageLiveMb[i];
            return sum;
        }

        private double ComputeOverallLocked()
        {
            double weightedSum = 0.0;
            for (int i = 0; i < _stageProgress.Length; i++)
                weightedSum += _stageProgress[i] * _stageWeights[i];
            double overall = Math.Clamp(weightedSum / _totalWeight, _maxOverall, 1.0);
            _maxOverall = overall;
            return overall;
        }

        private void EmitProgress(ConvertProgress progress)
        {
            lock (_reportGate)
            {
                if (progress.Overall < _lastEmittedOverall)
                    progress = progress with { Overall = _lastEmittedOverall };
                else
                    _lastEmittedOverall = progress.Overall;
                _report(progress);
            }
        }
    }
}
