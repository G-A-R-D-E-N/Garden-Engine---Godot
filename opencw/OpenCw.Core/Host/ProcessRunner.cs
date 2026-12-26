using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OpenCommonwealth.Services;

public readonly record struct ProcessResult(bool Started, bool TimedOut, int ExitCode, string StdOut, string StdErr)
{
    public string Combined => (StdOut + "\n" + StdErr).Replace("\r", "").Trim();
}

public static class ProcessRunner
{
    private static readonly object SpawnGate = new();

    public static Process? Start(Func<ProcessStartInfo> startInfo)
    {
        lock (SpawnGate) return Process.Start(startInfo());
    }

    public static Process? Start(ProcessStartInfo psi)
    {
        lock (SpawnGate) return Process.Start(psi);
    }

    public static T WhileNoProcessStarts<T>(Func<T> write)
    {
        lock (SpawnGate) return write();
    }

    public static ProcessResult Run(ProcessStartInfo psi, TimeSpan timeout) => Run(psi, timeout, CancellationToken.None);

    public static ProcessResult Run(ProcessStartInfo psi, TimeSpan timeout, CancellationToken cancel)
    {
        PrepareForCapture(psi);

        cancel.ThrowIfCancellationRequested();
        using var p = Start(psi);
        if (p == null) return new ProcessResult(false, false, -1, "", "");
        using var killOnCancel = cancel.Register(() => KillProcess(p));

        var so = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var se = p.StandardError.ReadToEndAsync(CancellationToken.None);

        if (!p.WaitForExit(timeout.TotalMilliseconds >= int.MaxValue ? -1 : (int)timeout.TotalMilliseconds))
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception e) { DebugLog.Warn("ProcessRunner", $"could not kill {psi.FileName} after timeout", e.Message); }
            DrainRemaining(so, se);
            cancel.ThrowIfCancellationRequested();
            return new ProcessResult(true, true, -1, TextOf(so), TextOf(se));
        }

        DrainRemaining(so, se);
        cancel.ThrowIfCancellationRequested();
        return new ProcessResult(true, false, p.ExitCode, TextOf(so), TextOf(se));
    }

    public static async Task<int> RunStreamingAsync(string fileName, IReadOnlyList<string> args, Action<string> onStdout, Action<string> onStderr, CancellationToken cancel)
    {
        var info = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) onStdout(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) onStderr(e.Data); };
        lock (SpawnGate) process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var kill = cancel.Register(() => KillProcess(process));
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            KillProcess(process);
        }
        cancel.ThrowIfCancellationRequested();
        return process.ExitCode;
    }

    public static string DefaultShell() => OperatingSystem.IsWindows() ? "powershell" : "pwsh";

    public static void EnsureStartable(string shell, string script, Func<string, bool> exists, Func<string, string, string> missingMessage)
    {
        if (!exists(script))
            throw new InvalidOperationException(missingMessage(shell, script));
    }

    public static bool IsStartFailure(Exception ex) => ex is Win32Exception;

    private static void KillProcess(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            Trace.TraceInformation("ProcessRunner kill ignored: " + ex.Message);
        }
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
