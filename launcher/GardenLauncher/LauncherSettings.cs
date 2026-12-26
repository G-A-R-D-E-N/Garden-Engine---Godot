using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Launcher;

internal static class LauncherSettings
{
    public const string MasterDebugModeKey = "MasterDebugMode";
    public const string GameCachePathKey = "GameCachePath";

    public static string DefaultGameCachePath => LauncherPaths.DefaultGameCachePath;

    public static string Path => LauncherPaths.SettingsFile;

    public static string? SetFallout4Path(string dir) => Set("Fallout4Path", dir);

    public static string GetGameCachePath() => GetOrDefault(GameCachePathKey, DefaultGameCachePath);

    public static string? SetGameCachePath(string dir) => Set(GameCachePathKey, dir);

    internal static bool EnsureImported(string? targetPath = null, IEnumerable<string>? legacyPaths = null)
    {
        if (targetPath is null && legacyPaths is null && LauncherPaths.IsDataRootOverridden)
            return false;

        return LauncherPaths.TryImportLegacyFile(
            targetPath ?? Path,
            legacyPaths ?? LauncherPaths.LegacyAppDataFiles("settings.json"));
    }

    public static string? Get(string key)
    {
        EnsureImported();
        try { return JsonNode.Parse(File.ReadAllText(Path))?[key]?.GetValue<string>(); }
        catch { return null; }
    }

    public static string GetOrDefault(string key, string fallback)
    {
        var val = Get(key);
        return string.IsNullOrWhiteSpace(val) ? fallback : val;
    }

    public static bool GetBool(string key, bool fallback)
    {
        var val = Get(key);
        return bool.TryParse(val, out bool parsed) ? parsed : fallback;
    }

    public static string? SetBool(string key, bool value) => Set(key, value ? "true" : "false");

    public static string? Set(string key, string value)
    {
        try
        {
            EnsureImported();
            string file = Path;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);

            JsonObject root;
            if (File.Exists(file))
            {
                try { root = JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject(); }
                catch { root = new JsonObject(); } // corrupt/hand-edited file: start clean rather than throw
            }
            else root = new JsonObject();

            root[key] = value;

            string tmp = file + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, file, overwrite: true);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }
}
