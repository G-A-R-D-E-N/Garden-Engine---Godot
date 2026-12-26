using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace OpenCommonwealth.Services;

public static class CellCompileMonitor
{
    public const string CeilingEnv = "OC_CELLCOMPILE_MAX_MB";
    public const string IntervalEnv = "OC_CELLCOMPILE_STATUS_SECONDS";
    public const long DefaultCeilingMb = 6144;
    public const int DefaultIntervalSeconds = 30;
    public const int DefaultGraceSeconds = 20;

    private static readonly object Gate = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static Timer? _timer;
    private static string _phase = "start";
    private static int _done;
    private static int _total;
    private static long _ceilingBytes = DefaultCeilingMb << 20;
    private static int _intervalMs = DefaultIntervalSeconds * 1000;
    private static long _lastStatusMs;
    private static long _phaseStartMs;
    private static int _graceMs = DefaultGraceSeconds * 1000;
    private static int _runId;
    private static volatile bool _tripped;
    private static volatile bool _started;
    internal static Action<int> ExitAction = Environment.Exit;

    public static void Start(long defaultCeilingMb = DefaultCeilingMb, int graceSeconds = DefaultGraceSeconds)
    {
        lock (Gate)
        {
            _runId++;
            _tripped = false;
            _graceMs = graceSeconds * 1000;
            _ceilingBytes = EnvLong(CeilingEnv, defaultCeilingMb) << 20;
            _intervalMs = (int)Math.Max(1, EnvLong(IntervalEnv, DefaultIntervalSeconds)) * 1000;
            _lastStatusMs = Clock.ElapsedMilliseconds;
            _started = true;
            _timer ??= new Timer(_ => Tick(), null, 1000, 1000);
        }
    }

    public static void Stop()
    {
        Timer? timer;
        lock (Gate)
        {
            _started = false;
            timer = _timer;
            _timer = null;
        }
        timer?.Dispose();
    }

    public static void Phase(string phase, int done = 0, int total = 0)
    {
        string? finished = null;
        lock (Gate)
        {
            long now = Clock.ElapsedMilliseconds;
            if (_started && now - _phaseStartMs >= 1000) finished = string.Create(CultureInfo.InvariantCulture, $"phase {_phase} took {(now - _phaseStartMs) / 1000.0:F1}s, workingset={WorkingSetBytes() >> 20} MB");
            _phase = phase; _done = done; _total = total; _phaseStartMs = now;
        }
        if (finished != null && _started) Emit(finished);
        ThrowIfTripped();
    }

    public static void Progress(int done, int total)
    {
        lock (Gate) { _done = done; _total = total; }
    }

    public static long WorkingSetBytes() => Environment.WorkingSet;

    public static void ThrowIfTripped()
    {
        if (_tripped) throw new CellCompileAbortedException(Describe("memory ceiling exceeded"));
    }

    private static void Tick()
    {
        if (!_started) return;
        long ws = WorkingSetBytes();
        bool shouldTrip = false;
        bool shouldEmitStatus = false;
        long ceilingBytes;
        int graceMs;
        int runId;
        lock (Gate)
        {
            if (!_started) return;
            ceilingBytes = _ceilingBytes;
            graceMs = _graceMs;
            runId = _runId;
            if (ws > ceilingBytes && !_tripped)
            {
                _tripped = true;
                shouldTrip = true;
            }
            long now = Clock.ElapsedMilliseconds;
            if (now - _lastStatusMs >= _intervalMs)
            {
                _lastStatusMs = now;
                shouldEmitStatus = true;
            }
        }
        if (shouldTrip)
        {
            Emit(Describe($"memory ceiling exceeded ({ws >> 20} MB > {ceilingBytes >> 20} MB, raise with {CeilingEnv}), stopping"));
            new Thread(() => Watchdog(runId, graceMs, ceilingBytes)) { IsBackground = true }.Start();
        }
        if (shouldEmitStatus)
        {
            Emit(Describe("status"));
        }
    }

    private static void Watchdog(int runId, int graceMs, long ceilingBytes)
    {
        Thread.Sleep(graceMs);
        lock (Gate)
        {
            if (!_started || _runId != runId) return;
            long ws = WorkingSetBytes();
            if (ws <= ceilingBytes) return;
            Emit(Describe($"did not stop within {graceMs / 1000} s of the memory ceiling and still at {ws >> 20} MB, exiting"));
            ExitAction(3);
        }
    }

    private static string Describe(string what)
    {
        string phase; int done, total;
        lock (Gate) { phase = _phase; done = _done; total = _total; }
        return string.Create(CultureInfo.InvariantCulture, $"[cellcompile {Clock.Elapsed.TotalSeconds:F0}s] {what}: phase={phase} refs={done}/{total} workingset={WorkingSetBytes() >> 20} MB managed={GC.GetTotalMemory(false) >> 20} MB");
    }

    public static void Emit(string line)
    {
        Console.Error.WriteLine(line);
        Console.Error.Flush();
    }

    private static long EnvLong(string name, long fallback) =>
        long.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : fallback;
}

public sealed class CellCompileAbortedException(string message) : Exception(message);
