using System.Diagnostics;
using Avalonia;

namespace OpenCommonwealth.Launcher;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--graph-mcp", StringComparison.OrdinalIgnoreCase))
        {
            string? root = GraphCommand.ResolveRoot(args, Console.Error);
            if (root is null)
            {
                Environment.ExitCode = GraphCommand.UsageExitCode;
                return;
            }
            try { GraphMcp.RunAsync(root).GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("--graph-mcp stopped: " + ex.Message);
                Environment.ExitCode = GraphCommand.FailureExitCode;
            }
            return;
        }

        if (args.Length > 0 && string.Equals(args[0], "--run-game", StringComparison.OrdinalIgnoreCase))
        {
            Environment.ExitCode = RunGame(args[1..]);
            return;
        }

        if (args.Length > 0 && string.Equals(args[0], "/selftest", StringComparison.OrdinalIgnoreCase))
        {
            SelfTest(args);
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

    internal const int RunGameRefusedExitCode = 43;

    static int RunGame(string[] args)
    {
        int split = Array.IndexOf(args, "--");
        string[] own = split < 0 ? args : args[..split];
        string[] godotArgs = split < 0 ? [] : args[(split + 1)..];
        string? godot = OptionValue(own, "--godot");
        string? project = OptionValue(own, "--path");
        string? gameCache = OptionValue(own, "--game-cache");
        if (godot is null || project is null || !File.Exists(godot) || !Directory.Exists(project)
            || (own.Contains("--game-cache", StringComparer.OrdinalIgnoreCase) && !Directory.Exists(gameCache)))
        {
            Console.Error.WriteLine("usage: dev --run-game --godot <godot exe> --path <project dir> [--game-cache <dir>] [-- <godot args>]");
            return GraphCommand.UsageExitCode;
        }
        var sync = RepoSyncGate.Inspect(project, fetchRemote: true);
        var decision = RepoSyncGate.Evaluate(sync);
        if (!decision.CanPlay)
        {
            Console.Error.WriteLine($"[run-game] refused: {decision.Headline}. {decision.Detail}");
            return RunGameRefusedExitCode;
        }
        if (RadicleRuntimeCheck.Check(Path.GetFullPath(project)) is { Status: not RadicleAbiStatus.Ok } radicle)
        {
            Console.Error.WriteLine($"[run-game] refused: Radicle runtime is not ready. {radicle.Message} Press Play or Set up in the launcher first.");
            return RunGameRefusedExitCode;
        }
        Console.WriteLine($"[run-game] {decision.Headline}");
        var psi = LauncherChecks.BuildGameStartInfo(godot, project, captureOutput: true, gameCacheDir: gameCache, sync: sync);
        foreach (string arg in godotArgs) psi.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) Console.Out.WriteLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) Console.Error.WriteLine(e.Data); };
        try
        {
            if (!process.Start()) return GraphCommand.FailureExitCode;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Console.Error.WriteLine("[run-game] could not start Godot: " + ex.Message);
            return GraphCommand.FailureExitCode;
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        return process.ExitCode;
    }

    static string? OptionValue(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1] : null;
    }

    static void SelfTest(string[] args)
    {
        string root = args.Length > 1 ? args[1] : AppContext.BaseDirectory;
        string url = args.Length > 2 ? args[2] : "https://github.com/G-A-R-D-E-N/Garden-Engine.git";
        var lines = new List<string>();
        try
        {
            var git = new GitService(root, url);
            lines.Add($"OS={Environment.OSVersion.Platform} IsWindows={OperatingSystem.IsWindows()}");
            lines.Add($"IsRepo={git.IsRepo}");
            lines.Add($"HasStoredCredential={GitService.HasStoredCredential()}");
            var s = git.CheckSource();
            lines.Add($"Reach={s.Reach} Branch={s.Branch} Behind={s.Behind} Ahead={s.Ahead}");
            lines.Add($"Local={s.LocalSha} Remote={s.RemoteSha}");
            if (s.Error is not null) lines.Add($"Error={s.Error}");
            var release = EngineReleases.Resolve(
                EngineReleases.Project,
                EngineReleases.PinnedReleaseTag(root),
                EngineReleases.PinnedSdkVersion(root),
                out string? releaseError);
            lines.Add(release is null
                ? $"EngineRelease=none ({releaseError})"
                : $"EngineRelease={release.Tag} assets=[{string.Join(", ", release.Assets.Keys)}]");
        }
        catch (Exception ex) { lines.Add("EXCEPTION: " + ex); }

        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "selftest.txt"), lines);
    }
}
