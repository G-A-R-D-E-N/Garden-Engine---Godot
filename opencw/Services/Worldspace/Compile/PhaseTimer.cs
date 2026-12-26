using System;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services.Worldspace;

internal static class PhaseTimer
{
    public const string Prefix = "[worldspace-timing]";

    public static IDisposable Start(string phase) => new PhaseTiming(phase);

    private sealed class PhaseTiming : IDisposable
    {
        private readonly string _phase;
        private readonly TimeSpan? _cpu;
        private readonly System.Diagnostics.Stopwatch _elapsed;

        private static (TimeSpan Cpu, long WorkingSet)? Sample()
        {
            try
            {
                using var process = System.Diagnostics.Process.GetCurrentProcess();
                return (process.TotalProcessorTime, process.WorkingSet64);
            }
            catch (Exception ex) { TimingError(ex); return null; }
        }

        private static void TimingError(Exception error)
        {
            try { Console.Error.WriteLine($"{Prefix} instrumentation failed: {error.Message}"); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private static bool Report(string message)
        {
            try { GardenLog.Info(message); return true; }
            catch (Exception ex) { TimingError(ex); return false; }
        }

        public PhaseTiming(string phase)
        {
            _phase = phase;
            _elapsed = System.Diagnostics.Stopwatch.StartNew();
            _cpu = Sample()?.Cpu;
            if (_cpu.HasValue && !Report($"{Prefix} {phase} start")) _cpu = null;
        }

        public void Dispose()
        {
            _elapsed.Stop();
            if (_cpu is not TimeSpan cpu || Sample() is not { } sample) return;
            Report($"{Prefix} {_phase} elapsed={_elapsed.Elapsed.TotalSeconds:F2}s cpu={(sample.Cpu - cpu).TotalSeconds:F2}s working_set={sample.WorkingSet / (1024 * 1024)}MB");
        }
    }
}
