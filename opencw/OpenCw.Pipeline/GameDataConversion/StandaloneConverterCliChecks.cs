using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace OpenCommonwealth.Services.GameDataConversion;

internal static class StandaloneConverterCliChecks
{
    public static HashSet<string>? RunStagesProbe(string exe, string expectedStamp, TimeSpan timeout, string? projectPath,
        CancellationToken cancel, out string failure)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        psi.ArgumentList.Add(StandaloneConverter.SupportsStagesArg);
        if (!string.IsNullOrWhiteSpace(projectPath))
        {
            psi.ArgumentList.Add("--project-path");
            psi.ArgumentList.Add(projectPath);
        }
        failure = "";
        try
        {
            var result = ProcessRunner.Run(psi, timeout, cancel);
            if (!result.Started) failure = "it could not be started";
            else if (result.TimedOut) failure = $"it did not answer within {timeout.TotalSeconds:0} s";
            else if (result.ExitCode != 0) failure = $"its start check exited with code {result.ExitCode} ({FirstLine(result.StdErr)})";
            else if (StandaloneConverter.ParseNativeStages(result.StdOut, expectedStamp) is { } stages) return stages;
            else failure = $"it is another version (need '{expectedStamp}', it answered '{FirstLine(result.StdOut)}')";
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            failure = $"it could not be started: {ex.Message.TrimEnd('.')}";
        }
        return null;
    }

    private static string FirstLine(string text) =>
        string.IsNullOrWhiteSpace(text) ? "no output" : text.Trim().Split('\n')[0].TrimEnd('\r', '.');

    public static bool RunVersionProbe(string exe, string expectedStamp, TimeSpan timeout, CancellationToken cancel)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        psi.ArgumentList.Add(StandaloneConverter.VersionArg);
        try
        {
            var result = ProcessRunner.Run(psi, timeout, cancel);
            return result.Started && !result.TimedOut && result.ExitCode == 0
                && StandaloneConverter.MatchesVersionStamp(result.StdOut, expectedStamp);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static string ResolveWorldspaceSceneKey(IReadOnlyList<string> args)
    {
        for (int i = 0; i + 1 < args.Count; i++)
        {
            if (string.Equals(args[i], "--progress-key", StringComparison.Ordinal)
                && string.Equals(args[i + 1], GardenConvertCli.StartWorldStageKey, StringComparison.OrdinalIgnoreCase))
                return GardenConvertCli.StartWorldStageKey;
        }
        return GardenConvertCli.WorldspaceStageKey;
    }
}
