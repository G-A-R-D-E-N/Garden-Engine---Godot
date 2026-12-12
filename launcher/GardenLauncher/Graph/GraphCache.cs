using System.Text.Json;

namespace OpenCommonwealth.Launcher;

internal static class GraphCache
{
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public static string DefaultDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenCommonwealth", "code-graph-cache");

    public static string CacheDirectory =>
        LauncherSettings.GetOrDefault("GraphCacheDir", DefaultDirectory);

    public static bool IsEnabled =>
        LauncherSettings.GetBool("GraphCacheEnabled", true);

    static bool IsOwnedCacheFile(string fileName) =>
        fileName.StartsWith("engine_", StringComparison.Ordinal) || fileName.StartsWith("tools_", StringComparison.Ordinal);

    static string CacheFile(string key)
    {
        string safe = new(key.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());
        if (string.IsNullOrEmpty(safe)) safe = "unknown";
        return Path.Combine(CacheDirectory, safe + ".json");
    }

    public static bool TryLoad(string key, out GraphSnapshot? snapshot)
    {
        snapshot = null;
        if (!IsEnabled || string.IsNullOrWhiteSpace(key)) return false;
        try
        {
            string file = CacheFile(key);
            if (!File.Exists(file)) return false;
            using var stream = File.OpenRead(file);
            snapshot = JsonSerializer.Deserialize<GraphSnapshot>(stream, JsonOptions);
            return snapshot is not null;
        }
        catch
        {
            snapshot = null;
            return false;
        }
    }

    public static void Save(string key, GraphSnapshot snapshot)
    {
        if (!IsEnabled || string.IsNullOrWhiteSpace(key)) return;
        try
        {
            string dir = CacheDirectory;
            Directory.CreateDirectory(dir);
            string file = CacheFile(key);
            string tmp = file + ".tmp";
            using (var stream = File.Create(tmp))
                JsonSerializer.Serialize(stream, snapshot, JsonOptions);
            File.Move(tmp, file, overwrite: true);

            var old = new DirectoryInfo(dir).GetFiles("*.json")
                .Where(f => IsOwnedCacheFile(f.Name))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(6);
            foreach (var f in old)
            {
                try { f.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { System.Diagnostics.Trace.WriteLine("GardenLauncher: couldn't prune graph cache file " + f.Name + ": " + ex.Message); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException or JsonException) { System.Diagnostics.Trace.WriteLine("GardenLauncher: couldn't save graph cache " + key + ": " + ex.Message); }
    }

    public static (int Count, long Bytes) GetStats()
    {
        try
        {
            string dir = CacheDirectory;
            if (!Directory.Exists(dir)) return (0, 0);
            var files = new DirectoryInfo(dir).GetFiles("*.json").Where(f => IsOwnedCacheFile(f.Name)).ToArray();
            return (files.Length, files.Sum(f => f.Length));
        }
        catch { return (0, 0); }
    }

    public static void Clear()
    {
        try
        {
            string dir = CacheDirectory;
            if (!Directory.Exists(dir)) return;
            foreach (var f in new DirectoryInfo(dir).GetFiles("*.json*").Where(f => IsOwnedCacheFile(f.Name)))
            {
                try { f.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { System.Diagnostics.Trace.WriteLine("GardenLauncher: couldn't delete graph cache file " + f.Name + ": " + ex.Message); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException) { System.Diagnostics.Trace.WriteLine("GardenLauncher: couldn't clear the graph cache: " + ex.Message); }
    }
}
