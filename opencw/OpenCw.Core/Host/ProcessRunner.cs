using System.Diagnostics;

namespace OpenCommonwealth.Services;

public readonly record struct ProcessResult(bool Started, bool TimedOut, int ExitCode, string StdOut, string StdErr)
{
    public string Combined => (StdOut + "\n" + StdErr).Replace("\r", "").Trim();
}

public static class ProcessRunner
{
    private static readonly object SpawnGate = new();

    public static Process? Start(ProcessStartInfo psi)
    {
        lock (SpawnGate) return Process.Start(psi);
    }

    public static T WhileNoProcessStarts<T>(Func<T> write)
    {
        lock (SpawnGate) return write();
    }

    public static ProcessResult Run(ProcessStartInfo psi, TimeSpan timeout)
    {
        PrepareForCapture(psi);

        using var p = Start(psi);
        if (p == null) return new ProcessResult(false, false, -1, "", "");

        var so = p.StandardOutput.ReadToEndAsync();
        var se = p.StandardError.ReadToEndAsync();

        if (!p.WaitForExit(timeout.TotalMilliseconds >= int.MaxValue ? -1 : (int)timeout.TotalMilliseconds))
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception e) { DebugLog.Warn("ProcessRunner", $"could not kill {psi.FileName} after timeout", e.Message); }
            DrainRemaining(so, se);
            return new ProcessResult(true, true, -1, TextOf(so), TextOf(se));
        }

        DrainRemaining(so, se);
        return new ProcessResult(true, false, p.ExitCode, TextOf(so), TextOf(se));
    }

    private static void PrepareForCapture(ProcessStartInfo psi)
    {
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
    }

    private static void DrainRemaining(Task<string> so, Task<string> se)
    {
        try { Task.WaitAll(new Task[] { so, se }, 10_000); } catch { }
    }

    private static string TextOf(Task<string> t) => t.IsCompletedSuccessfully ? t.Result : "";
}
