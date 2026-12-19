using System.IO;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace OpenCommonwealth.Services;

public static class ToolPaths
{
    private static readonly bool Win = OperatingSystem.IsWindows();

    private static AppSettings? _settings;

    private static AppSettings Settings
    {
        get
        {
            if (_settings != null) return _settings;
            try
            {
                var file = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "OpenCommonwealth", "settings.json");
                _settings = File.Exists(file)
                    ? JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(file)) ?? new AppSettings()
                    : new AppSettings();
            }
            catch { _settings = new AppSettings(); }
            return _settings;
        }
    }

    public static string? Fallout4Root()
    {
        if (Fallout4RootFromDataDir() is { } fromEnv) return fromEnv;
        var s = Settings.Fallout4Path;
        if (!string.IsNullOrWhiteSpace(s) && HostPath.ResolveDir(WinePath.ToNative(s)) is { } saved) return saved;

        return Win ? Fallout4RootWindows() : Fallout4RootLinux();
    }

    // Constraint: FO4_DATA_DIR names the Data folder; it counts only as an existing folder called Data holding Fallout4.esm, and its parent is the root.
    private static string? Fallout4RootFromDataDir()
    {
        var value = Environment.GetEnvironmentVariable("FO4_DATA_DIR");
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (HostPath.ResolveDir(WinePath.ToNative(value.Trim().TrimEnd('/', '\\'))) is not { } data) return null;
        if (!string.Equals(Path.GetFileName(data), "Data", StringComparison.OrdinalIgnoreCase)) return null;
        if (!HostPath.FileExists(Path.Combine(data, "Fallout4.esm"))) return null;
        return Path.GetDirectoryName(Path.GetFullPath(data));
    }

    private static string? Fallout4RootWindows()
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var key in new[]
                 {
                     @"SOFTWARE\WOW6432Node\Bethesda Softworks\Fallout4",
                     @"SOFTWARE\Bethesda Softworks\Fallout4",
                 })
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(key);
                var path = k?.GetValue("installed path") as string;
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path)) return path;
            }
            catch { }
        }

        foreach (var root in DriveInfo.GetDrives())
        {
            string? name = null;
            try { name = root.Name; } catch { }
            if (string.IsNullOrWhiteSpace(name)) continue;
            foreach (var rel in new[]
                     {
                         Path.Combine("SteamLibrary", "steamapps", "common", "Fallout 4"),
                         Path.Combine("Program Files (x86)", "Steam", "steamapps", "common", "Fallout 4"),
                     })
            {
                try
                {
                    var probe = Path.Combine(name, rel);
                    if (Directory.Exists(probe)) return probe;
                }
                catch { }
            }
        }
        return null;
    }

    private static string? Fallout4RootLinux()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var steamRoots = new[]
        {
            Path.Combine(home, ".steam", "steam"),
            Path.Combine(home, ".steam", "root"),
            Path.Combine(home, ".local", "share", "Steam"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
        };

        foreach (var root in steamRoots)
        {
            foreach (var lib in SteamLibraries(root))
            {
                if (HostPath.ResolveDir(Path.Combine(lib, "steamapps", "common", "Fallout 4")) is not { } probe) continue;
                if (HostPath.FileExists(Path.Combine(probe, "Fallout4.exe")) ||
                    HostPath.FileExists(Path.Combine(probe, "Data", "Fallout4.esm")))
                    return probe;
            }
        }
        return null;
    }

    private static IEnumerable<string> SteamLibraries(string steamRoot)
    {
        if (!Directory.Exists(steamRoot)) yield break;
        yield return steamRoot;

        string vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) yield break;
        string text;
        try { text = File.ReadAllText(vdf); } catch { yield break; }
        foreach (var line in text.Split('\n'))
        {
            int i = line.IndexOf("\"path\"", StringComparison.OrdinalIgnoreCase);
            if (i < 0) continue;
            int q1 = line.IndexOf('"', i + 6);
            int q2 = q1 >= 0 ? line.IndexOf('"', q1 + 1) : -1;
            if (q1 >= 0 && q2 > q1)
                yield return line[(q1 + 1)..q2].Replace("\\\\", "/");
        }
    }
}
