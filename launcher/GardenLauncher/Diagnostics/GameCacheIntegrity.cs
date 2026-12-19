using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.GameDataConversion;

namespace OpenCommonwealth.Launcher;

internal sealed record GameCacheCheckResult(bool IsReady, bool Writable, string CacheDir, IReadOnlyList<string> Issues);

internal static class GameCacheIntegrity
{
    public const string GameCacheEnvVar = "GARDEN_GAME_CACHE_DIR";
    public const string ConvertScene = "res://scenes/pipeline/convert_all.tscn";
    public const string DataEnv = "GE_FO4_DATA";
    private const string ScriptPackName = "garden_scripts.gpak";
    private const string ScriptManifestEntry = "scripts/manifest.json";

    internal static string NormalizeCacheDir(string? cacheDir)
    {
        string raw = string.IsNullOrWhiteSpace(cacheDir) ? LauncherSettings.DefaultGameCachePath : cacheDir.Trim();
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
    }

    internal static void ApplyGameCacheEnvironment(ProcessStartInfo psi, string cacheDir)
    {
        string normalized = NormalizeCacheDir(cacheDir);
        psi.Environment[GameCacheEnvVar] = normalized;
    }

    internal static ProcessStartInfo BuildConvertStartInfo(
        string godot,
        string projectDir,
        string fallout4Dir,
        string cacheDir,
        RepoSyncSnapshot? sync = null,
        string? sessionDir = null)
    {
        string normalizedCache = NormalizeCacheDir(cacheDir);
        string dataDir = Path.Combine(fallout4Dir, "Data");
        string outDir = Path.Combine(normalizedCache, "garden", "cache");
        var psi = new ProcessStartInfo(godot)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        psi.ArgumentList.Add("--headless");
        ApplyGameCacheEnvironment(psi, normalizedCache);
        LauncherPaths.ApplyGodotUserEnvironment(psi);
        LauncherSession.CreateAndApply(psi, sync, sessionDir);
        psi.ArgumentList.Add("--path");
        psi.ArgumentList.Add(LauncherChecks.NormalizeProjectPath(projectDir));
        psi.ArgumentList.Add("--scene");
        psi.ArgumentList.Add(ConvertScene);
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add("--stages");
        psi.ArgumentList.Add("all");
        psi.ArgumentList.Add("--data-folder");
        psi.ArgumentList.Add(dataDir);
        psi.ArgumentList.Add("--out");
        psi.ArgumentList.Add(outDir);
        psi.Environment[DataEnv] = dataDir;
        return psi;
    }

    internal static GameCacheCheckResult Check(string? cacheDir, string? fallout4Dir = null)
    {
        string normalized = NormalizeCacheDir(cacheDir);
        var issues = new List<string>();
        if (!TryEnsureWritable(normalized, out string? writeError))
        {
            issues.Add($"GameCache directory is not writable: {writeError}");
            return new GameCacheCheckResult(false, false, normalized, issues);
        }
        CheckGpakArchives(normalized, issues);
        if (!(GpakCacheDiscovery.MeshFormatOnDisk(Path.Combine(normalized, "garden", "cache")) >= GpakCacheDiscovery.MeshFormatVersion))
            issues.Add("Converted meshes are from an older converter or an unfinished run");
        CheckWorldspaceCache(normalized, issues);
        CheckScriptCache(normalized, fallout4Dir, issues);
        return new GameCacheCheckResult(issues.Count == 0, true, normalized, issues);
    }

    internal static bool ConverterIsOutOfDate(string projectDir)
    {
        string source = Path.Combine(projectDir, "OpenCw.Pipeline", "GameDataConversion", "GpakCacheDiscovery.cs");
        if (!File.Exists(source)) return false;
        var declared = Regex.Match(File.ReadAllText(source), @"MeshFormatVersion = (\d+);");
        return !declared.Success || int.Parse(declared.Groups[1].Value) < GpakCacheDiscovery.MeshFormatVersion;
    }

    private static bool TryEnsureWritable(string dir, out string? error)
    {
        error = null;
        string probe = Path.Combine(dir, $".garden-write-probe-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(probe, [1]);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void CheckWorldspaceCache(string cacheDir, List<string> issues)
    {
        string start = NewGameWorldspace();
        if (!IsNonEmptyFile(Path.Combine(cacheDir, "garden", "cache", "worldspaces", start, "worldspace.json"))
            && !HasValidStageGpak(cacheDir, "world_" + start))
            issues.Add($"Missing converted new game worldspace ({start})");
        if (HasValidStageGpak(cacheDir, "world"))
            return;
        string worldspacesDir = Path.Combine(cacheDir, "garden", "cache", "worldspaces");
        if (!Directory.Exists(worldspacesDir))
        {
            issues.Add("Missing converted worldspace cache (garden/cache/worldspaces)");
            return;
        }
        bool anyManifest = false;
        bool anyReadyWorldspace = false;
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(worldspacesDir))
            {
                if (!IsNonEmptyFile(Path.Combine(dir, "worldspace.json"))) continue;
                anyManifest = true;
                if (HasCompiledCell(dir)) { anyReadyWorldspace = true; break; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Add($"Could not inspect worldspace cache: {ex.Message}");
            return;
        }
        if (!anyManifest) issues.Add("Missing worldspace.json in converted worldspace cache");
        else if (!anyReadyWorldspace) issues.Add("Missing compiled cell scenes in converted worldspace cache");
    }

    internal static string NewGameWorldspace()
    {
        using var stream = typeof(GameCacheIntegrity).Assembly.GetManifestResourceStream("GardenLauncher.NewGame")
            ?? throw new InvalidOperationException("the new game settings are missing from the build");
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.GetProperty("worldspace").GetString()!;
    }

    private static bool HasCompiledCell(string worldspaceDir)
    {
        try
        {
            return Directory.EnumerateFiles(worldspaceDir, "cell_*.tscn", SearchOption.AllDirectories).Any()
                || Directory.EnumerateFiles(worldspaceDir, "cell_*.scn", SearchOption.AllDirectories).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void CheckScriptCache(string cacheDir, string? fallout4Dir, List<string> issues)
    {
        string packPath = Path.Combine(cacheDir, "garden", "cache", ScriptPackName);
        if (!File.Exists(packPath))
        {
            issues.Add($"Missing garden/cache/{ScriptPackName}");
            return;
        }
        if (GpakArchiveInspector.Inspect(packPath) is not { EntryCount: > 0 })
        {
            issues.Add($"Corrupt or empty garden/cache/{ScriptPackName}");
            return;
        }
        byte[]? manifest = GpakArchiveInspector.TryReadRawEntry(packPath, ScriptManifestEntry);
        if (manifest is not { Length: > 0 })
            issues.Add($"Missing {ScriptManifestEntry} in {ScriptPackName}");
        else if (!string.IsNullOrWhiteSpace(fallout4Dir) && !ManifestMatchesFallout4(manifest, fallout4Dir))
            issues.Add("Script cache manifest DataFolder does not match configured Fallout 4 install");
    }

    private static bool ManifestMatchesFallout4(byte[] manifest, string fallout4Dir)
    {
        try
        {
            using var doc = JsonDocument.Parse(manifest);
            if (!doc.RootElement.TryGetProperty("DataFolder", out var prop) || prop.ValueKind != JsonValueKind.String)
                return false;
            string expected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(fallout4Dir, "Data")));
            string actual = Path.TrimEndingDirectorySeparator(Path.GetFullPath(prop.GetString() ?? ""));
            return string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static void CheckGpakArchives(string cacheDir, List<string> issues)
    {
        string gardenCache = Path.Combine(cacheDir, "garden", "cache");
        var packs = GpakCacheDiscovery.DiscoverPacks(gardenCache, warn: msg => issues.Add(msg));
        for (int i = 0; i < packs.Count; i++)
        {
            if (!GpakArchiveInspector.Verify(packs[i]))
                issues.Add($"Corrupt or unfinalized .gpak archive: {Path.GetFileName(packs[i])}");
        }
    }

    private static bool HasValidStageGpak(string cacheDir, string stagePrefix)
    {
        string gardenCache = Path.Combine(cacheDir, "garden", "cache");
        var packs = GpakCacheDiscovery.DiscoverStagePacks(gardenCache, stagePrefix);
        for (int i = 0; i < packs.Count; i++)
        {
            if (GpakArchiveInspector.Inspect(packs[i]) is { EntryCount: > 0 })
                return true;
        }
        return false;
    }

    private static bool IsNonEmptyFile(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length > 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
