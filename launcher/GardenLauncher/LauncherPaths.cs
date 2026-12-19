using System.Diagnostics;

namespace OpenCommonwealth.Launcher;

internal static class LauncherPaths
{
    public const string DataDirEnvVar = "GARDEN_LAUNCHER_DATA_DIR";

    private static readonly AsyncLocal<string?> DataRootOverride = new();

    public static string ExeDir
    {
        get
        {
            string raw = AppContext.BaseDirectory;
            if (string.IsNullOrWhiteSpace(raw))
                raw = Environment.CurrentDirectory;
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw.Trim()));
        }
    }

    public static string DataRoot
    {
        get
        {
            string? overridePath = DataRootOverride.Value;
            if (!string.IsNullOrWhiteSpace(overridePath))
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(overridePath.Trim()));

            string? envPath = Environment.GetEnvironmentVariable(DataDirEnvVar);
            if (!string.IsNullOrWhiteSpace(envPath))
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(envPath.Trim()));

            return Path.Combine(ExeDir, "LauncherData");
        }
    }

    public static string SettingsFile => Path.Combine(DataRoot, "settings.json");

    public static string OnboardingFile => Path.Combine(DataRoot, "onboarding.json");

    public static string GraphCacheDir => Path.Combine(DataRoot, "graph-cache");

    public static string LogsDir => Path.Combine(DataRoot, "logs");

    public static string GodotUserRoot => Path.Combine(DataRoot, "godot-user");

    public static string GodotDataDir => Path.Combine(GodotUserRoot, OperatingSystem.IsLinux() ? "godot" : "Godot");

    public static string GodotLogsDir => Path.Combine(GodotDataDir, "app_userdata", "OpenCommonwealth", "logs");

    public static string DefaultGameCachePath => Path.Combine(ExeDir, "GameCache");

    public static void EnsureReady()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(GodotLogsDir);
    }

    public static void ApplyGodotUserEnvironment(ProcessStartInfo psi)
    {
        ArgumentNullException.ThrowIfNull(psi);
        EnsureReady();
        if (OperatingSystem.IsWindows())
        {
            psi.Environment["APPDATA"] = GodotUserRoot;
        }
        else
        {
            psi.Environment["XDG_DATA_HOME"] = GodotUserRoot;
            psi.Environment["XDG_CONFIG_HOME"] = GodotUserRoot;
        }
    }

    internal static bool IsDataRootOverridden =>
        !string.IsNullOrWhiteSpace(DataRootOverride.Value) ||
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DataDirEnvVar));

    internal static IReadOnlyList<string> LegacyAppDataFiles(string fileName)
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
            return Array.Empty<string>();

        return
        [
            Path.Combine(appData, "OpenCommonwealth", fileName),
            Path.Combine(appData, "GardenEngine", fileName),
        ];
    }

    internal static bool TryImportLegacyFile(string targetPath, IEnumerable<string> legacyCandidates)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || File.Exists(targetPath))
            return false;

        foreach (string legacyPath in legacyCandidates)
        {
            if (string.IsNullOrWhiteSpace(legacyPath) || !File.Exists(legacyPath))
                continue;

            string? tmp = null;
            try
            {
                string? dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);

                tmp = targetPath + ".import." + Guid.NewGuid().ToString("N") + ".tmp";
                File.Copy(legacyPath, tmp, overwrite: true);
                File.Move(tmp, targetPath, overwrite: false);
                return true;
            }
            catch (IOException) when (File.Exists(targetPath))
            {
                CleanupTempFile(tmp);
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                CleanupTempFile(tmp);
                Trace.WriteLine($"GardenLauncher: couldn't import legacy file {legacyPath} to {targetPath}: {ex.Message}");
                return false;
            }
        }

        return false;
    }

    private static void CleanupTempFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;

        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"GardenLauncher: couldn't remove temp import file {path}: {ex.Message}");
        }
    }

    internal static IDisposable OverrideDataRootForTests(string? path)
    {
        string? previous = DataRootOverride.Value;
        DataRootOverride.Value = path;
        return new OverrideScope(previous);
    }

    private sealed class OverrideScope(string? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DataRootOverride.Value = previous;
        }
    }
}
