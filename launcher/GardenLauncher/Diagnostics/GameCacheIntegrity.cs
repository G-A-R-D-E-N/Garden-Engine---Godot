using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.GameDataConversion;

namespace OpenCommonwealth.Launcher;

internal sealed record GameCacheCheckResult(bool IsReady, bool Writable, string CacheDir, IReadOnlyList<string> Issues);

internal sealed record ConvertStartRequest
{
    public required string Godot { get; init; }
    public required string ProjectDir { get; init; }
    public required string Fallout4Dir { get; init; }
    public required string CacheDir { get; init; }
    public RepoSyncSnapshot? Sync { get; init; }
    public string? SessionDir { get; init; }
    public string Stages { get; init; } = "all";
    public string? Mo2Path { get; init; }
    public string? Profile { get; init; }
    public Func<string?, string?>? ResolveGardenConvert { get; init; }
    public Func<string, bool>? SupportsStagesMode { get; init; }
    public CancellationToken Cancel { get; init; }
}

internal static class GameCacheIntegrity
{
    public const string GameCacheEnvVar = "GARDEN_GAME_CACHE_DIR";
    public const string GardenConvertExeEnvVar = "GARDEN_CONVERT_EXE";
    public const string GardenConvertStagesProbeArg = "--supports-stages";
    // Constraint: a converter that can still start Godot rejects this argument and is refused.
    public const string GardenConvertNoGodotArg = "--no-godot";
    public const string DataEnv = "GE_FO4_DATA";
    internal static string GardenConvertExeName => OperatingSystem.IsWindows() ? "GardenConvert.exe" : "GardenConvert";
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

    internal static string? TryResolveGardenConvertExe(
        string? projectDir = null,
        string? envOverride = null,
        Func<string, bool>? fileExists = null,
        IEnumerable<string>? searchDirs = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;
        string? envExe = envOverride ?? Environment.GetEnvironmentVariable(GardenConvertExeEnvVar);
        if (!string.IsNullOrWhiteSpace(envExe) && exists(envExe.Trim()))
            return envExe.Trim();

        string exeName = GardenConvertExeName;
        var dirs = searchDirs ?? DefaultGardenConvertSearchDirs(projectDir);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir) || !seen.Add(dir)) continue;
            string candidate = Path.Combine(dir, exeName);
            if (exists(candidate))
                return candidate;
        }
        return null;
    }

    private static IEnumerable<string> DefaultGardenConvertSearchDirs(string? projectDir)
    {
        if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
            yield return AppContext.BaseDirectory;

        if (string.IsNullOrWhiteSpace(projectDir)) yield break;
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDir.Trim()));
        string? repoRoot = Directory.GetParent(normalized)?.FullName;
        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            yield return Path.Combine(repoRoot, "tools", "GardenConvert", "bin", "Release", "net10.0");
            yield return Path.Combine(repoRoot, "tools", "GardenConvert", "bin", "Debug", "net10.0");
        }
        yield return Path.Combine(normalized, "tools", "GardenConvert", "bin", "Release", "net10.0");
        yield return Path.Combine(normalized, "tools", "GardenConvert", "bin", "Debug", "net10.0");
    }

    internal static bool SupportsStagesMode(string exePath, CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        try
        {
            var probe = new ProcessStartInfo(exePath)
            {
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            probe.ArgumentList.Add(GardenConvertStagesProbeArg);
            probe.ArgumentList.Add(GardenConvertNoGodotArg);
            LauncherProcess.GiveGodotDotnet(probe);
            using var proc = Process.Start(probe);
            if (proc is null) return false;
            proc.OutputDataReceived += (_, _) => { };
            proc.ErrorDataReceived += (_, _) => { };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            using var onCancel = cancel.Register(() => KillProbe(proc));
            if (!proc.WaitForExit(30_000))
            {
                KillProbe(proc);
                return false;
            }
            return !cancel.IsCancellationRequested && proc.ExitCode == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    internal static ProcessStartInfo BuildConvertStartInfo(
        string godot,
        string projectDir,
        string fallout4Dir,
        string cacheDir,
        RepoSyncSnapshot? sync = null,
        string? sessionDir = null,
        CancellationToken cancel = default)
        => BuildConvertStartInfo(new ConvertStartRequest
        {
            Godot = godot,
            ProjectDir = projectDir,
            Fallout4Dir = fallout4Dir,
            CacheDir = cacheDir,
            Sync = sync,
            SessionDir = sessionDir,
            Cancel = cancel,
        });

    private static void KillProbe(Process proc)
    {
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            Trace.WriteLine($"[GardenLauncher] GardenConvert capability probe kill incomplete: {ex.Message}");
        }
    }

    internal static ProcessStartInfo BuildConvertStartInfo(ConvertStartRequest request)
    {
        string normalizedCache = NormalizeCacheDir(request.CacheDir);
        string dataDir = Path.Combine(request.Fallout4Dir, "Data");
        string outDir = Path.Combine(normalizedCache, "garden", "cache");
        string? convertExe = request.ResolveGardenConvert is not null
            ? request.ResolveGardenConvert(request.ProjectDir)
            : TryResolveGardenConvertExe(request.ProjectDir);
        request.Cancel.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(convertExe))
            throw new InvalidOperationException($"{GardenConvertExeName} was not found next to the launcher, in {GardenConvertExeEnvVar}, or under tools/GardenConvert/bin. Conversion never falls back to Godot.");
        if (!(request.SupportsStagesMode?.Invoke(convertExe) ?? SupportsStagesMode(convertExe, request.Cancel)))
        {
            request.Cancel.ThrowIfCancellationRequested();
            throw new InvalidOperationException($"The converter failed its start check (too old, could not start, or did not answer), so it was not used: {convertExe}. Conversion never falls back to Godot.");
        }

        var psi = CreateConvertProcessStartInfo(convertExe, normalizedCache, dataDir, request.Sync, request.SessionDir);
        AddConvertArgs(psi, outDir, dataDir, request);
        if (!string.IsNullOrWhiteSpace(request.Godot))
        {
            psi.ArgumentList.Add("--godot-exe");
            psi.ArgumentList.Add(request.Godot.Trim());
        }
        if (!string.IsNullOrWhiteSpace(request.ProjectDir))
        {
            psi.ArgumentList.Add("--project-path");
            psi.ArgumentList.Add(LauncherChecks.NormalizeProjectPath(request.ProjectDir));
        }
        return psi;
    }

    private static ProcessStartInfo CreateConvertProcessStartInfo(
        string exePath,
        string normalizedCache,
        string dataDir,
        RepoSyncSnapshot? sync,
        string? sessionDir)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        LauncherProcess.GiveGodotDotnet(psi);
        ApplyGameCacheEnvironment(psi, normalizedCache);
        LauncherPaths.ApplyGodotUserEnvironment(psi);
        LauncherSession.CreateAndApply(psi, sync, sessionDir);
        psi.Environment[DataEnv] = dataDir;
        return psi;
    }

    private static void AddConvertArgs(ProcessStartInfo psi, string outDir, string dataDir, ConvertStartRequest request)
    {
        psi.ArgumentList.Add("--stages");
        psi.ArgumentList.Add(string.IsNullOrWhiteSpace(request.Stages) ? "all" : request.Stages.Trim());
        psi.ArgumentList.Add("--data-folder");
        psi.ArgumentList.Add(dataDir);
        psi.ArgumentList.Add("--out");
        psi.ArgumentList.Add(outDir);
        if (!string.IsNullOrWhiteSpace(request.Mo2Path))
        {
            psi.ArgumentList.Add("--mo2");
            psi.ArgumentList.Add(request.Mo2Path.Trim());
        }
        if (!string.IsNullOrWhiteSpace(request.Profile))
        {
            psi.ArgumentList.Add("--profile");
            psi.ArgumentList.Add(request.Profile.Trim());
        }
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

    internal static bool ConverterIsOutOfDate(string projectDir) =>
        DeclaredMeshFormat(projectDir) is { } declared && declared < GpakCacheDiscovery.MeshFormatVersion;

    internal static bool CheckoutIsNewerThanLauncher(string projectDir) =>
        DeclaredMeshFormat(projectDir) is { } declared && declared > GpakCacheDiscovery.MeshFormatVersion;

    internal static bool BundledConverterIsBehind(string converterExe, string projectDir, string? launcherDir = null) =>
        string.Equals(
            Path.GetFullPath(converterExe),
            Path.GetFullPath(Path.Combine(launcherDir ?? AppContext.BaseDirectory, GardenConvertExeName)),
            StringComparison.OrdinalIgnoreCase)
        && CheckoutIsNewerThanLauncher(projectDir);

    private static int? DeclaredMeshFormat(string projectDir)
    {
        string source = Path.Combine(projectDir, "OpenCw.Pipeline", "GameDataConversion", "GpakCacheDiscovery.cs");
        if (!File.Exists(source)) return null;
        var declared = Regex.Match(File.ReadAllText(source), @"MeshFormatVersion = (\d+);");
        return declared.Success ? int.Parse(declared.Groups[1].Value) : 0;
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
