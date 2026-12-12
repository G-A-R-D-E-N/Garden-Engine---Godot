using System.Diagnostics;
using System.Text;

namespace OpenCommonwealth.Launcher;

internal static class LauncherDiagnostics
{
    static readonly object GodotLock = new();
    static readonly List<(int Id, DateTime Started)> LaunchedGodotPids = new();

    public static void TrackGodotProcess(Process? process)
    {
        if (process is null) return;
        try
        {
            if (process.HasExited) return;
            DateTime started = process.StartTime;
            lock (GodotLock) LaunchedGodotPids.Add((process.Id, started));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    static string GodotUserDataRoot()
    {
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Godot");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
            return Path.Combine(home, "Library", "Application Support", "Godot");
        string? data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return Path.Combine(string.IsNullOrWhiteSpace(data) ? Path.Combine(home, ".local", "share") : data, "godot");
    }

    public static string? FindLatestGodotLog()
    {
        try
        {
            string godotUser = Path.Combine(GodotUserDataRoot(), "app_userdata");
            if (!Directory.Exists(godotUser)) return null;
            return new DirectoryInfo(godotUser)
                .GetFiles("*.log", SearchOption.AllDirectories)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault()?.FullName;
        }
        catch { return null; }
    }

    public static bool TryTailFile(string path, int maxLines, out string text)
    {
        try
        {
            var lines = File.ReadAllLines(path);
            text = string.Join(Environment.NewLine, lines.TakeLast(maxLines));
            return true;
        }
        catch (Exception ex)
        {
            text = "Could not read log: " + ex.Message;
            return false;
        }
    }

    public static (bool Ok, string Summary) CheckFallout4Data(string? fo4Dir)
    {
        if (string.IsNullOrWhiteSpace(fo4Dir) || !Directory.Exists(fo4Dir))
            return (false, "Fallout 4 folder not found");
        string esm = Path.Combine(fo4Dir, "Data", "Fallout4.esm");
        if (!File.Exists(esm))
            return (false, "Missing Data\\Fallout4.esm");
        try
        {
            int ba2Count = Directory.EnumerateFiles(Path.Combine(fo4Dir, "Data"), "*.ba2").Count();
            return (true, $"Fallout4.esm present ({ba2Count} .ba2 archives)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return (true, "Fallout4.esm present (couldn't count .ba2 archives: " + ex.Message + ")"); }
    }

    internal static bool IsSameProcess(DateTime tracked, DateTime actual) => (actual - tracked).Duration() <= TimeSpan.FromSeconds(2);

    internal static bool SameProcess(Process p, DateTime started) => !p.HasExited && IsSameProcess(started, p.StartTime);

    internal static void TrackProcess(int pid, DateTime started)
    {
        lock (GodotLock) LaunchedGodotPids.Add((pid, started));
    }

    public static (int Killed, int Failed) KillLaunchedGodotProcesses()
    {
        int killed = 0, failed = 0;
        (int Id, DateTime Started)[] tracked;
        lock (GodotLock) tracked = LaunchedGodotPids.ToArray();
        var handled = new HashSet<(int Id, DateTime Started)>();
        foreach (var (id, started) in tracked)
        {
            try
            {
                using var p = Process.GetProcessById(id);
                if (!SameProcess(p, started))
                {
                    handled.Add((id, started));
                    continue;
                }
                p.Kill(entireProcessTree: true);
                killed++;
                handled.Add((id, started));
            }
            catch (ArgumentException)
            {
                handled.Add((id, started));
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                failed++;
            }
        }
        lock (GodotLock) LaunchedGodotPids.RemoveAll(t => handled.Contains(t));
        return (killed, failed);
    }

    public static string BuildDiagnosticBundle(string? workspaceRoot, string recentOutput)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Garden Engine Diagnostic Bundle ===");
        sb.AppendLine($"Time: {DateTimeOffset.Now:O}");
        sb.AppendLine($"OS: {Environment.OSVersion}");
        sb.AppendLine($"Dotnet: {LauncherProcess.Capture("dotnet", "--version")?.Trim() ?? "missing"}");
        sb.AppendLine($"Workspace: {workspaceRoot ?? "(none)"}");
        sb.AppendLine($"Engine: {EngineLocator.FindEngine(workspaceRoot, out var src) ?? "not found"} ({src})");
        string? fo4 = Fallout4Locator.FindFallout4();
        var (_, fo4Msg) = CheckFallout4Data(fo4);
        sb.AppendLine($"Fallout 4: {fo4 ?? "not found"} ({fo4Msg})");
        var (cacheCount, cacheBytes) = GraphCache.GetStats();
        sb.AppendLine($"Graph Cache: {cacheCount} snapshots ({cacheBytes / (1024.0 * 1024.0):F1} MB)");
        if (!string.IsNullOrWhiteSpace(recentOutput))
        {
            sb.AppendLine("--- Recent Output ---");
            var tail = recentOutput.Split('\n').TakeLast(30);
            foreach (var line in tail) sb.AppendLine(line.TrimEnd('\r'));
        }
        return sb.ToString();
    }
}
