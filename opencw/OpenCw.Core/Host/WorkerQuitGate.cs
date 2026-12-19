using System;
using System.Diagnostics;
using System.Threading;

namespace OpenCommonwealth.Services;

public static class WorkerQuitGate
{
    private static readonly object Lock = new();
    private static bool _closed;
    private static int _inside;
    private static int _refused;
    private static int _insideAtClose;
    private static long _worstTicks;
    private static long _deadline;

    public readonly struct Pass : IDisposable
    {
        private readonly long _started;

        internal Pass(long started) => _started = started;

        public void Dispose()
        {
            if (_started != 0) Leave(_started);
        }
    }

    public static bool IsClosed { get { lock (Lock) return _closed; } }
    public static int Inside { get { lock (Lock) return _inside; } }
    public static int Refused { get { lock (Lock) return _refused; } }
    public static int InsideAtClose { get { lock (Lock) return _insideAtClose; } }
    public static double WorstHeldMs { get { lock (Lock) return _worstTicks * 1000.0 / Stopwatch.Frequency; } }

    public static bool TryEnter(out Pass pass)
    {
        lock (Lock)
        {
            if (_closed)
            {
                _refused++;
                pass = default;
                return false;
            }
            _inside++;
        }
        pass = new Pass(Stopwatch.GetTimestamp());
        return true;
    }

    public static Pass Enter() =>
        TryEnter(out var pass) ? pass : throw new OperationCanceledException("worker quit gate is closed");

    private static void Leave(long started)
    {
        long held = Stopwatch.GetTimestamp() - started;
        lock (Lock)
        {
            if (held > _worstTicks) _worstTicks = held;
            if (--_inside == 0 && _closed) Monitor.PulseAll(Lock);
        }
    }

    public static bool Close(int waitMs)
    {
        lock (Lock)
        {
            long own = Stopwatch.GetTimestamp() + Math.Max(0, waitMs) * Stopwatch.Frequency / 1000;
            if (!_closed)
            {
                _closed = true;
                _insideAtClose = _inside;
                _deadline = own;
            }
            long deadline = Math.Min(own, _deadline);
            while (_inside > 0)
            {
                long left = deadline - Stopwatch.GetTimestamp();
                if (left <= 0) return false;
                Monitor.Wait(Lock, (int)Math.Min(int.MaxValue, Math.Ceiling(left * 1000.0 / Stopwatch.Frequency)));
            }
            return true;
        }
    }

    public static void ResetForTests()
    {
        lock (Lock)
        {
            _closed = false;
            _inside = 0;
            _refused = 0;
            _insideAtClose = 0;
            _worstTicks = 0;
            _deadline = 0;
        }
    }
}
