using System.Diagnostics;

namespace OpenCommonwealth.Services.GameDataConversion;

public enum ConvertOutcome { Completed, Cancelled, Failed }

public sealed record ConvertResult(ConvertOutcome Outcome, string Message, ConvertStage? FailedStage, int StagesRun);

public sealed record ConvertProgress(int StageIndex, int StageCount, ConvertStage Stage, string Command, double? StageFraction, double Overall, long MemoryMb, string Line);

public sealed record ConvertRunnerOptions
{
    public Func<PlannedStage, double?>? StageFraction { get; init; }
    public Func<Process, long>? MemoryMb { get; init; }
    public int PollMs { get; init; } = 500;
    public int MaxParallelStages { get; init; } = ConvertRunner.DefaultMaxParallelStages;
    public long? TotalMemoryBudgetMb { get; init; }
    public Action<PlannedStage>? OnStageCompleted { get; init; }
}

public sealed class ConvertRunner
{
    public const int MemoryCeilingExitCode = ChildExit.CeilingHit;
    public const int MaxChunks = 2000;
    public const int DefaultMaxParallelStages = 3;
    private const int TailLines = 30;
    private const double DefaultRamBudgetFraction = 0.80;
    private const long MinDefaultMemoryBudgetMb = 4096;

    private readonly Func<ConvertCommand, ProcessStartInfo> _start;
    private readonly Func<ProcessStartInfo, Process?> _startProcess;
    private readonly ConvertRunnerOptions _options;
    private readonly Func<Process, long> _memoryMb;
    private readonly int _maxParallelStages;
    private readonly long _totalMemoryBudgetMb;
    private readonly object _activeLock = new();
    private readonly HashSet<Process> _activeProcesses = new();
    private volatile bool _killedNow;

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
    {
        _start = start;
        _startProcess = startProcess;
        _options = options ?? new ConvertRunnerOptions();
        _memoryMb = _options.MemoryMb ?? ProcessTree.WorkingSetMb;
        _maxParallelStages = Math.Max(1, _options.MaxParallelStages);
        _totalMemoryBudgetMb = _options.TotalMemoryBudgetMb is { } budget && budget > 0 ? budget : DefaultTotalMemoryBudgetMb();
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
        var deps = BuildDependencyGraph(stages);
        var state = new RunState(stages, deps, new RunConfig(_maxParallelStages, _totalMemoryBudgetMb, report, _options.OnStageCompleted));

        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        using var externalCancelReg = cancel.Register(() =>
        {
            KillNow();
            lock (state.Gate) Monitor.PulseAll(state.Gate);
        });

        RunSchedulerLoop(state, runCts, cancel);

        if (cancel.IsCancellationRequested)
            return new ConvertResult(ConvertOutcome.Cancelled, state.CancelMessage(), state.CancelledStage, state.CompletedCount);
        if (state.Failure is { } failed)
            return new ConvertResult(ConvertOutcome.Failed, failed.Message, failed.Stage, state.CompletedCount);
        return new ConvertResult(ConvertOutcome.Completed, FinishedMessage(state.CarriedOnSnapshot()), null, stages.Count);
    }

    private void RunSchedulerLoop(RunState state, CancellationTokenSource runCts, CancellationToken externalCancel)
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
                if (state.CompletedCount == state.Stages.Count)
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
                var task = Task.Run(() => ExecuteStage(state, idx, runCts, externalCancel));
                activeTasks.Add(task);
            }

            if (shouldWait)
            {
                lock (state.Gate)
                {
                    if (!state.StopRequested && !externalCancel.IsCancellationRequested
                        && state.CompletedCount < state.Stages.Count && !state.HasLaunchableStageLocked())
                    {
                        Monitor.Wait(state.Gate, _options.PollMs);
                    }
                }
            }
        }

        if (activeTasks.Count > 0)
            Task.WhenAll(activeTasks).GetAwaiter().GetResult();
    }

    private readonly record struct CommandExecution(PlannedStage Stage, ConvertCommand Command, int StageIndex, int CommandIndex, int CommandCount);

    private readonly record struct ProgressSample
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

    private void ExecuteStage(RunState state, int stageIndex, CancellationTokenSource runCts, CancellationToken externalCancel)
    {
        var stage = state.Stages[stageIndex];
        bool succeeded = true;
        try
        {
            for (int c = 0; c < stage.Commands.Count; c++)
            {
                var cmd = stage.Commands[c];
                if (runCts.IsCancellationRequested || externalCancel.IsCancellationRequested)
                {
                    if (externalCancel.IsCancellationRequested)
                        state.RecordCancel(stage.Spec.Stage, "cancelled before " + cmd.Label);
                    succeeded = false;
                    return;
                }

                var exec = new CommandExecution(stage, cmd, stageIndex, c, stage.Commands.Count);
                string? fail = RunCommandChunks(state, exec, runCts.Token, out bool cancelled);
                if (cancelled)
                {
                    if (externalCancel.IsCancellationRequested)
                        state.RecordCancel(stage.Spec.Stage, $"cancelled during {cmd.Label}");
                    succeeded = false;
                    return;
                }
                if (fail == null) continue;

                if (!cmd.BestEffort)
                {
                    state.RecordFailure(stage.Spec.Stage, $"{cmd.Label}: {fail}");
                    TriggerAbort(runCts);
                    succeeded = false;
                    return;
                }

                state.RecordBestEffortFailure(exec, fail);
            }
        }
        catch (Exception ex)
        {
            state.RecordFailure(stage.Spec.Stage, $"{stage.Spec.Title}: {ex.Message}");
            TriggerAbort(runCts);
            succeeded = false;
        }
        finally
        {
            state.FinishStage(stageIndex, succeeded);
        }
    }

    private void TriggerAbort(CancellationTokenSource runCts)
    {
        try { runCts.Cancel(); }
        catch (ObjectDisposedException ex)
        {
            Trace.TraceInformation($"Run abort cancellation ignored after disposal: {ex.Message}");
        }
        KillNow();
    }

    public static string FinishedMessage(IReadOnlyCollection<string> carriedOn) =>
        carriedOn.Count == 0 ? "all stages finished" : "all stages finished, but " + string.Join("; ", carriedOn);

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
            var resume = chunk > 0 && (exec.Stage.Spec.Stage == ConvertStage.Hair || (exec.Stage.Spec.Stage is ConvertStage.Hkx or ConvertStage.Ba2 or ConvertStage.Audio && exec.Command.Args.Contains("--force")));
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

        var (startError, p, startCancelled) = TryStartAndTrackProcess(exec.Command, cancel);
        if (startCancelled)
        {
            cancelled = true;
            return null;
        }
        if (startError != null || p == null)
            return startError;

        var tail = new Queue<string>();
        var lastLine = "";
        void OnLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (tail) { tail.Enqueue(line); while (tail.Count > TailLines) tail.Dequeue(); lastLine = line; }
        }

        using (p)
        {
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            var (monitorError, monitorCancelled) = MonitorRunningProcess(p, state, exec, () => { lock (tail) return lastLine; }, cancel);
            if (monitorCancelled)
            {
                cancelled = true;
                return null;
            }
            if (monitorError != null)
                return monitorError;

            exitCode = p.ExitCode;
            return ClassifyProcessExit(exec.Stage, exec.Command, exitCode, tail);
        }
    }

    private (string? Error, Process? Process, bool Cancelled) TryStartAndTrackProcess(ConvertCommand cmd, CancellationToken cancel)
    {
        var psi = _start(cmd);
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        Process? started;
        try { started = _startProcess(psi); }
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

    private (string? Error, bool Cancelled) MonitorRunningProcess(Process p, RunState state, CommandExecution exec, Func<string> readLastLine, CancellationToken cancel)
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
                var frac = Fraction(stage, exec.CommandIndex, exec.CommandCount);
                state.ReportProgress(new ProgressSample
                {
                    StageIndex = exec.StageIndex,
                    Stage = stage.Spec.Stage,
                    CommandLabel = cmd.Label,
                    CommandIndex = exec.CommandIndex,
                    CommandCount = exec.CommandCount,
                    Fraction = frac,
                    MemoryMb = mem,
                    Line = readLastLine(),
                });
            }
            p.WaitForExit();
        }
        finally
        {
            lock (_activeLock) _activeProcesses.Remove(p);
            if (!p.HasExited) Kill(p);
        }

        return (null, cancel.IsCancellationRequested);
    }

    private static string? ClassifyProcessExit(PlannedStage stage, ConvertCommand cmd, int exitCode, Queue<string> tail)
    {
        if (exitCode is 0 or ChildExit.ChunkDone) return null;
        string text;
        lock (tail) text = string.Join(" | ", tail.TakeLast(6));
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
        private readonly double[] _stageProgress;
        private readonly double[] _stageWeights;
        private readonly double _totalWeight;
        private readonly int _maxParallelStages;
        private readonly long _totalMemoryBudgetMb;
        private readonly Action<ConvertProgress> _report;
        private readonly Action<PlannedStage>? _onStageCompleted;
        private readonly object _reportGate = new();
        private readonly List<string> _carriedOn = new();
        private double _maxOverall;
        private double _lastEmittedOverall;
        private string? _cancelMessage;

        public object Gate { get; } = new();
        public IReadOnlyList<PlannedStage> Stages { get; }
        public int RunningCount { get; private set; }
        public int CompletedCount { get; private set; }
        public (ConvertStage? Stage, string Message)? Failure { get; private set; }
        public ConvertStage? CancelledStage { get; private set; }
        public bool StopRequested => Failure != null || _cancelMessage != null;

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
        }

        private static long StageBudgetMb(PlannedStage stage)
        {
            long max = 0;
            for (int i = 0; i < stage.Commands.Count; i++)
                if (stage.Commands[i].SoftCeilingMb > max) max = stage.Commands[i].SoftCeilingMb;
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

        public bool HasLaunchableStageLocked()
        {
            if (RunningCount >= _maxParallelStages) return false;
            long reserved = ReservedMemoryMbLocked();
            for (int i = 0; i < Stages.Count; i++)
            {
                if (!IsReadyLocked(i)) continue;
                if (RunningCount == 0 || reserved + _stageBudgetMb[i] <= _totalMemoryBudgetMb)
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
                for (int i = 0; i < Stages.Count; i++)
                {
                    if (!IsReadyLocked(i)) continue;
                    if (RunningCount == 0 || reserved + _stageBudgetMb[i] <= _totalMemoryBudgetMb)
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
            Failure ??= (stage, message);
            Monitor.PulseAll(Gate);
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

        public IReadOnlyCollection<string> CarriedOnSnapshot()
        {
            lock (Gate)
                return _carriedOn.ToArray();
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
                _carriedOn.Add($"{exec.Command.Label} failed: {fail}");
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
                    _stageProgress[stageIndex] = 1.0;
                    _maxOverall = ComputeOverallLocked();
                }
                Monitor.PulseAll(Gate);
            }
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
