namespace OpenCommonwealth.Launcher;

internal static class EngineLocator
{
    public static readonly string EngineExe = OperatingSystem.IsWindows()
        ? "godot.windows.editor.double.x86_64.mono.exe"
        : "godot.linuxbsd.editor.double.x86_64.mono";

    public static string? FindEngine(string? workspaceRoot, out string source)
    {
        source = "Auto-detected";

        string? ocGodot = Environment.GetEnvironmentVariable("OC_GODOT")?.Trim().Trim('"');
        if (!string.IsNullOrEmpty(ocGodot) && File.Exists(ocGodot)) { source = "Env (OC_GODOT)"; return ocGodot; }

        if (!string.IsNullOrWhiteSpace(workspaceRoot))
        {
            string cfg = Path.Combine(workspaceRoot, ".engine-path");
            if (File.Exists(cfg))
            {
                try
                {
                    string val = File.ReadAllText(cfg).Trim();
                    if (File.Exists(val)) { source = "Configured"; return val; }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException) { System.Diagnostics.Trace.WriteLine("GardenLauncher: couldn't read " + cfg + ": " + ex.Message); }
            }

            string direct = Path.Combine(workspaceRoot, "engine", EngineExe);
            if (File.Exists(direct)) return direct;
        }

        foreach (string envName in new[] { "OC_GODOT", "GARDEN_ENGINE_EXE", "GODOT_BIN", "GODOT4_BIN", "GODOT_PATH" })
        {
            string? envVal = Environment.GetEnvironmentVariable(envName);
            if (!string.IsNullOrWhiteSpace(envVal))
            {
                if (File.Exists(envVal)) { source = $"Env ({envName})"; return envVal; }
                string inDir = Path.Combine(envVal, EngineExe);
                if (File.Exists(inDir)) { source = $"Env ({envName})"; return inDir; }
            }
        }

        var candidates = new List<string>();
        string? cur = !string.IsNullOrWhiteSpace(workspaceRoot) ? workspaceRoot : AppContext.BaseDirectory;
        for (int depth = 0; depth < 6 && !string.IsNullOrWhiteSpace(cur); depth++)
        {
            candidates.Add(Path.Combine(cur, "engine", EngineExe));
            candidates.Add(Path.Combine(cur, "opencw", "engine", EngineExe));
            candidates.Add(Path.Combine(cur, "Godot", "bin", EngineExe));
            candidates.Add(Path.Combine(cur, "GodotEngine", EngineExe));
            candidates.Add(Path.Combine(cur, "GardenEngine", "engine", EngineExe));
            candidates.Add(Path.Combine(cur, "GardenEngine", "opencw", "engine", EngineExe));
            cur = Path.GetDirectoryName(cur);
        }

        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(localApp))
        {
            candidates.Add(Path.Combine(localApp, "OpenCommonwealth", "engine", EngineExe));
            candidates.Add(Path.Combine(localApp, "GardenEngine", "engine", EngineExe));
            candidates.Add(Path.Combine(localApp, "Godot", EngineExe));
        }
        if (!string.IsNullOrWhiteSpace(userHome))
        {
            candidates.Add(Path.Combine(userHome, "Godot", EngineExe));
            candidates.Add(Path.Combine(userHome, ".local", "bin", EngineExe));
        }
        if (OperatingSystem.IsWindows())
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(pf))
                candidates.Add(Path.Combine(pf, "Godot", EngineExe));
        }
        else if (OperatingSystem.IsLinux())
        {
            candidates.Add(Path.Combine("/usr/local/bin", EngineExe));
            candidates.Add(Path.Combine("/usr/bin", EngineExe));
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates.Add("/Applications/Godot_mono.app/Contents/MacOS/Godot");
            candidates.Add("/Applications/Godot.app/Contents/MacOS/Godot");
        }

        foreach (string c in candidates)
        {
            if (File.Exists(c)) return c;
        }

        string? gardenRoot = FindGardenRoot(workspaceRoot);
        if (gardenRoot is not null)
        {
            foreach (string sub in new[] { Path.Combine(gardenRoot, "GardenEngine", "git"), Path.Combine(gardenRoot, "worktrees") })
            {
                if (!Directory.Exists(sub)) continue;
                try
                {
                    foreach (string dir in Directory.EnumerateDirectories(sub))
                    {
                        string a = Path.Combine(dir, ".audit", "engine", EngineExe);
                        if (File.Exists(a)) return a;
                        string b = Path.Combine(dir, "engine", EngineExe);
                        if (File.Exists(b)) return b;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { System.Diagnostics.Trace.WriteLine("GardenLauncher: couldn't search " + sub + " for an engine: " + ex.Message); }
            }
        }

        string? pathVar = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathVar))
        {
            string[] names = { EngineExe };
            foreach (string dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (string name in names)
                {
                    try
                    {
                        string p = Path.Combine(dir.Trim(), name);
                        if (File.Exists(p)) return p;
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { System.Diagnostics.Trace.WriteLine("GardenLauncher: skipped an unusable PATH entry: " + ex.Message); }
                }
            }
        }

        return null;
    }

    static string? FindGardenRoot(string? start)
    {
        string? cur = !string.IsNullOrWhiteSpace(start) ? start : AppContext.BaseDirectory;
        for (int i = 0; i < 6 && !string.IsNullOrWhiteSpace(cur); i++)
        {
            if (Directory.Exists(Path.Combine(cur, "GardenEngine")) || Directory.Exists(Path.Combine(cur, "worktrees")))
                return cur;
            cur = Path.GetDirectoryName(cur);
        }
        return null;
    }
}
