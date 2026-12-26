using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using OpenCommonwealth.Services;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record OrchestratorHost(
    string OutputDirAbs,
    string? GodotExe = null,
    string? ProjectPath = null,
    string? SelfExe = null,
    string? SelfAssemblyPath = null,
    bool GardenBakerAvailable = false,
    string? GardenBakerNativePath = null,
    bool GardenBakerMeshesAvailable = false,
    bool GardenBakerCellsAvailable = false,
    bool GardenBakerWorldspaceAvailable = false);

public sealed record ConverterLaunchOptions(
    string? ExpectedVersionStamp = null,
    string? ProjectPath = null,
    Action<string, string>? OnRejected = null,
    Func<string, bool>? IsExecutable = null,
    CancellationToken Cancel = default);

public static class StandaloneConverter
{
    public const string ExeEnvVar = "GARDEN_CONVERT_EXE";
    public const string StageArg = "--stage";
    public const string StagesArg = "--stages";
    public const string SupportsStagesArg = "--supports-stages";
    public const string VersionArg = "--version";
    public const int CliRevision = 2;
    private static readonly TimeSpan VersionProbeTimeout = TimeSpan.FromSeconds(15);
    private static readonly ConcurrentDictionary<string, (long Length, long LastWriteTicks, string ExpectedStamp, bool Ok)> VersionProbeCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (long Length, long LastWriteTicks, string ExpectedStamp, HashSet<string> NativeStages)> StageProbeCache = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static string ExeName => OperatingSystem.IsWindows() ? "GardenConvert.exe" : "GardenConvert";

    private static readonly Dictionary<string, string> SceneToStageKey = BuildSceneToStageKey();

    public static string FormatVersionStamp(int converterFormat, string radicleCommit, int abiVersion) =>
        $"converter={converterFormat} radicle={radicleCommit} abi={abiVersion} cli={CliRevision}";

    public static string FormatStagesCapability(int converterFormat, string radicleCommit, int abiVersion, IEnumerable<string> nativeStages) =>
        $"{FormatVersionStamp(converterFormat, radicleCommit, abiVersion)} stages=orchestrator native={string.Join(",", nativeStages)}";

    public static bool MatchesVersionStamp(string? output, int expectedConverterFormat, string expectedRadicleCommit, int expectedAbiVersion) =>
        MatchesVersionStamp(output, FormatVersionStamp(expectedConverterFormat, expectedRadicleCommit, expectedAbiVersion));

    public static bool MatchesVersionStamp(string? output, string expectedStamp) =>
        !string.IsNullOrWhiteSpace(output)
        && string.Equals(output.Trim(), expectedStamp, StringComparison.Ordinal);

    public static HashSet<string>? ParseNativeStages(string? output, string expectedStamp)
    {
        if (string.IsNullOrWhiteSpace(output) || string.IsNullOrWhiteSpace(expectedStamp)) return null;
        string trimmed = output.Trim();
        if (!trimmed.StartsWith(expectedStamp + " ", StringComparison.Ordinal)) return null;
        var rest = trimmed[(expectedStamp.Length + 1)..];
        foreach (var token in rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!token.StartsWith("native=", StringComparison.Ordinal)) continue;
            var stages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in token["native=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                stages.Add(part);
            return stages;
        }
        return null;
    }

    public static bool MatchesStagesCapability(string? output, string expectedStamp, string stageKey) =>
        !string.IsNullOrWhiteSpace(stageKey)
        && ParseNativeStages(output, expectedStamp) is { } stages
        && stages.Contains(stageKey);

    public static bool ProbeStageCompatible(string exe, string expectedStamp, string stageKey, string? projectPath = null,
        Action<string>? onRejected = null, CancellationToken cancel = default)
    {
        const string NotOffered = "it does not offer this stage, usually because garden_baker is missing or too old "
            + "(GARDEN_BAKER_NATIVE_PATH selects another copy)";
        bool Offers(HashSet<string> offered)
        {
            if (offered.Contains(stageKey)) return true;
            onRejected?.Invoke(NotOffered);
            return false;
        }

        if (string.IsNullOrWhiteSpace(exe) || string.IsNullOrWhiteSpace(expectedStamp) || string.IsNullOrWhiteSpace(stageKey))
            return false;
        if (!IsExecutable(exe)) return false;
        string fullPath;
        long length;
        long ticks;
        try
        {
            fullPath = Path.GetFullPath(exe);
            var info = new FileInfo(fullPath);
            if (!info.Exists) return false;
            length = info.Length;
            ticks = info.LastWriteTimeUtc.Ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            onRejected?.Invoke($"it could not be read: {ex.Message.TrimEnd('.')}");
            return false;
        }

        bool bypassCache = RequiresNativeBaker(stageKey);
        if (!bypassCache
            && StageProbeCache.TryGetValue(fullPath, out var cached)
            && cached.Length == length
            && cached.LastWriteTicks == ticks
            && string.Equals(cached.ExpectedStamp, expectedStamp, StringComparison.Ordinal))
            return Offers(cached.NativeStages);

        var stages = StandaloneConverterCliChecks.RunStagesProbe(fullPath, expectedStamp, VersionProbeTimeout, projectPath, cancel, out var failure);
        if (stages is not null)
        {
            if (!bypassCache)
                StageProbeCache[fullPath] = (length, ticks, expectedStamp, stages);
            return Offers(stages);
        }

        bool versionOnly = string.Equals(stageKey, GrassStageWriter.StageKey, StringComparison.OrdinalIgnoreCase)
            && ProbeCompatible(fullPath, expectedStamp, cancel);
        if (!versionOnly) onRejected?.Invoke(failure);
        return versionOnly;
    }

    public static bool IsExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return true;
        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    public static bool ProbeCompatible(string exe, string expectedStamp, CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(exe) || string.IsNullOrWhiteSpace(expectedStamp)) return false;
        if (!IsExecutable(exe)) return false;
        string fullPath;
        long length;
        long ticks;
        try
        {
            fullPath = Path.GetFullPath(exe);
            var info = new FileInfo(fullPath);
            if (!info.Exists) return false;
            length = info.Length;
            ticks = info.LastWriteTimeUtc.Ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }

        if (VersionProbeCache.TryGetValue(fullPath, out var cached)
            && cached.Length == length
            && cached.LastWriteTicks == ticks
            && string.Equals(cached.ExpectedStamp, expectedStamp, StringComparison.Ordinal))
            return cached.Ok;

        bool ok = StandaloneConverterCliChecks.RunVersionProbe(fullPath, expectedStamp, VersionProbeTimeout, cancel);
        VersionProbeCache[fullPath] = (length, ticks, expectedStamp, ok);
        return ok;
    }

    private static readonly Dictionary<string, string> KeyToSupportedKey = BuildKeyToSupportedKey();

    private static Dictionary<string, string> BuildSceneToStageKey()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < ConvertPlanner.Specs.Count; i++)
        {
            var scene = ConvertPlanner.Specs[i].Scene;
            if (!string.IsNullOrWhiteSpace(scene))
                counts[scene] = counts.TryGetValue(scene, out var n) ? n + 1 : 1;
        }
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < ConvertPlanner.Specs.Count; i++)
        {
            var spec = ConvertPlanner.Specs[i];
            if (SupportsStage(spec.Stage)
                && !string.IsNullOrWhiteSpace(spec.Scene)
                && counts.TryGetValue(spec.Scene, out var count)
                && count == 1)
                map[spec.Scene] = spec.Key;
        }
        return map;
    }

    private static Dictionary<string, string> BuildKeyToSupportedKey()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < ConvertPlanner.Specs.Count; i++)
        {
            var spec = ConvertPlanner.Specs[i];
            if (SupportsStage(spec.Stage))
                map[spec.Key] = spec.Key;
        }
        return map;
    }

    private const string ConvertScenePath = "res://scenes/pipeline/convert_main.tscn";
    private const string WorldspaceScenePath = "res://scenes/pipeline/worldspace_compiler_main.tscn";

    public static bool SupportsStage(ConvertStage stage) =>
        stage is ConvertStage.Grass or ConvertStage.Quests or ConvertStage.Seamless or ConvertStage.Scripts
            or ConvertStage.Audio or ConvertStage.Meshes or ConvertStage.LodNifs or ConvertStage.Hkx or ConvertStage.Ba2
            or ConvertStage.Worldspace or ConvertStage.StartWorld or ConvertStage.Cells or ConvertStage.Rigs or ConvertStage.Hair;

    public static bool RequiresNativeBaker(ConvertStage stage) =>
        stage is ConvertStage.Audio or ConvertStage.Meshes or ConvertStage.LodNifs or ConvertStage.Hkx or ConvertStage.Ba2
            or ConvertStage.Worldspace or ConvertStage.StartWorld or ConvertStage.Cells or ConvertStage.Rigs or ConvertStage.Hair;

    public static bool RequiresNativeBaker(string stageKey) =>
        string.Equals(stageKey, GardenConvertCli.AudioStageKey, StringComparison.OrdinalIgnoreCase)
        || string.Equals(stageKey, GardenConvertCli.HkxStageKey, StringComparison.OrdinalIgnoreCase)
        || string.Equals(stageKey, GardenConvertCli.Ba2StageKey, StringComparison.OrdinalIgnoreCase)
        || RequiresNativeMeshesBaker(stageKey)
        || RequiresNativeWorldspaceBaker(stageKey)
        || RequiresNativeCellsBaker(stageKey)
        || RequiresRigsHairBaker(stageKey);

    public static bool RequiresNativeMeshesBaker(ConvertStage stage) =>
        stage is ConvertStage.Meshes or ConvertStage.LodNifs;

    public static bool RequiresNativeMeshesBaker(string stageKey) =>
        string.Equals(stageKey, GardenConvertCli.MeshesStageKey, StringComparison.OrdinalIgnoreCase)
        || string.Equals(stageKey, GardenConvertCli.LodNifsStageKey, StringComparison.OrdinalIgnoreCase);

    public static bool RequiresNativeWorldspaceBaker(ConvertStage stage) =>
        stage is ConvertStage.Worldspace or ConvertStage.StartWorld;

    public static bool RequiresNativeWorldspaceBaker(string stageKey) =>
        string.Equals(stageKey, GardenConvertCli.WorldspaceStageKey, StringComparison.OrdinalIgnoreCase)
        || string.Equals(stageKey, GardenConvertCli.StartWorldStageKey, StringComparison.OrdinalIgnoreCase);

    public static bool RequiresNativeCellsBaker(ConvertStage stage) => stage is ConvertStage.Cells;
    public static bool RequiresNativeCellsBaker(string stageKey) => string.Equals(stageKey, GardenConvertCli.CellsStageKey, StringComparison.OrdinalIgnoreCase);
    public static bool CanRunCellsNatively(IReadOnlyList<string> args) =>
        !args.Any(a => a is "--worldspace" or "--center-x" or "--center-y" or "--radius");

    public static bool RequiresRigsHairBaker(ConvertStage stage) =>
        stage is ConvertStage.Rigs or ConvertStage.Hair;

    public static bool RequiresRigsHairBaker(string stageKey) =>
        string.Equals(stageKey, GardenConvertCli.RigsStageKey, StringComparison.OrdinalIgnoreCase)
        || string.Equals(stageKey, GardenConvertCli.HairStageKey, StringComparison.OrdinalIgnoreCase);

    public static bool IsGodotVirtualPath(string path) =>
        path.StartsWith("user://", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("res://", StringComparison.OrdinalIgnoreCase);

    public static bool TryGetStageKey(ConvertCommand cmd, out string stageKey)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        for (int i = 0; i < cmd.Args.Count; i++)
        {
            var arg = cmd.Args[i];
            if (string.Equals(arg, StageArg, StringComparison.Ordinal) && i + 1 < cmd.Args.Count)
            {
                bool ok = KeyToSupportedKey.TryGetValue(cmd.Args[i + 1], out var explicitKey);
                stageKey = explicitKey ?? "";
                return ok;
            }
            if (TryFlagStageKey(arg, out stageKey)) return true;
        }
        if (HasFlagValue(cmd.Args, "--dump-nifs") && HasFlagValue(cmd.Args, "--worldspace") && SupportsStage(ConvertStage.StartWorld))
            { stageKey = GardenConvertCli.StartWorldStageKey; return true; }
        if (!string.IsNullOrWhiteSpace(cmd.Scene) && SceneToStageKey.TryGetValue(cmd.Scene, out var found))
            { stageKey = found; return true; }
        if (string.Equals(cmd.Scene, ConvertScenePath, StringComparison.OrdinalIgnoreCase) && SupportsStage(ConvertStage.Meshes))
            { stageKey = GardenConvertCli.MeshesStageKey; return true; }
        if (string.Equals(cmd.Scene, WorldspaceScenePath, StringComparison.OrdinalIgnoreCase) && SupportsStage(ConvertStage.Worldspace))
            { stageKey = StandaloneConverterCliChecks.ResolveWorldspaceSceneKey(cmd.Args); return true; }
        stageKey = "";
        return false;
    }

    private static bool HasFlagValue(IReadOnlyList<string> args, string flag)
    {
        for (int i = 0; i + 1 < args.Count; i++)
            if (string.Equals(args[i], flag, StringComparison.Ordinal)) return true;
        return false;
    }

    private static bool TryFlagStageKey(string arg, out string stageKey)
    {
        if (arg == "--quests-only" && SupportsStage(ConvertStage.Quests)) { stageKey = GardenConvertCli.QuestsStageKey; return true; }
        if (arg == "--scripts-only" && SupportsStage(ConvertStage.Scripts)) { stageKey = GardenConvertCli.ScriptsStageKey; return true; }
        if (arg == "--nif-list" && SupportsStage(ConvertStage.LodNifs)) { stageKey = GardenConvertCli.LodNifsStageKey; return true; }
        if ((arg is "--all-npcs" or "--all-player-rigs") && SupportsStage(ConvertStage.Rigs)) { stageKey = GardenConvertCli.RigsStageKey; return true; }
        stageKey = "";
        return false;
    }

    public static IEnumerable<string> CheckoutBuildDirs(string root)
    {
        string project = Path.Combine(root, "tools", "GardenConvert");
        if (!File.Exists(Path.Combine(project, "GardenConvert.csproj"))) return [];
        return new[] { "Release", "Debug" }
            .Select(config => new DirectoryInfo(Path.Combine(project, "bin", config, "net10.0")))
            .OrderByDescending(NewestOwnBinary)
            .Select(dir => dir.FullName);
    }

    private static DateTime? NewestOwnBinary(DirectoryInfo dir)
    {
        try
        {
            if (!dir.Exists) return null;
            return dir.EnumerateFiles("*.dll")
                .Where(dll => dll.Name == "GardenConvert.dll" || dll.Name.StartsWith("OpenCw.", StringComparison.Ordinal))
                .Max(dll => (DateTime?)dll.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Trace.TraceWarning($"Could not inspect the converter build in {dir.FullName}: {ex.Message}");
            return null;
        }
    }

    public static IEnumerable<string> DefaultSearchDirs()
    {
        if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
            yield return AppContext.BaseDirectory;
        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVar)) yield break;
        foreach (var entry in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            yield return entry;
    }

    public static string? ResolveExe(
        string? exeOverride = null,
        Func<string, bool>? fileExists = null,
        IEnumerable<string>? searchDirs = null,
        Func<string, bool>? isExecutable = null,
        Func<string, bool>? isCompatible = null)
    {
        var exists = fileExists ?? File.Exists;
        var executable = isExecutable ?? (fileExists == null ? IsExecutable : _ => true);
        bool Accept(string path) => exists(path) && executable(path) && (isCompatible?.Invoke(path) ?? true);

        if (!string.IsNullOrWhiteSpace(exeOverride) && Accept(exeOverride))
            return exeOverride;

        var envExe = Environment.GetEnvironmentVariable(ExeEnvVar);
        if (!string.IsNullOrWhiteSpace(envExe) && Accept(envExe))
            return envExe;

        var exeName = ExeName;
        var dirs = searchDirs ?? DefaultSearchDirs();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir) || !seen.Add(dir)) continue;
            var candidate = Path.Combine(dir, exeName);
            if (Accept(candidate)) return candidate;
        }
        return null;
    }

    public static IReadOnlyList<string> BuildArgs(
        IReadOnlyList<string> commandArgs,
        string stageKey,
        string? outputDirAbs = null)
    {
        ArgumentNullException.ThrowIfNull(commandArgs);
        var result = new List<string>(commandArgs.Count + 2) { StageArg, stageKey };
        bool replaceOut = !string.IsNullOrWhiteSpace(outputDirAbs);
        for (int i = 0; i < commandArgs.Count; i++)
        {
            var arg = commandArgs[i];
            if (string.Equals(arg, StageArg, StringComparison.Ordinal))
            {
                if (i + 1 < commandArgs.Count) i++;
                continue;
            }
            if (string.Equals(arg, "--quests-only", StringComparison.Ordinal) || string.Equals(arg, "--scripts-only", StringComparison.Ordinal))
                continue;
            result.Add(arg);
            if (!replaceOut || i + 1 >= commandArgs.Count) continue;
            if (arg is "--out" or "--nif-list" or "--meshes" or "--dump-nifs" or "--topped-up")
            {
                var next = commandArgs[++i];
                var trimmed = next.Trim();
                if (!IsGodotVirtualPath(trimmed)) result.Add(next);
                // The planner only ever passes the output folder itself as --meshes.
                else result.Add(arg == "--meshes" ? outputDirAbs! : MeshesStageSupport.ResolveVirtualPath(arg, trimmed, outputDirAbs!));
            }
            else if (arg == "--cache-root") result.Add(IsGodotVirtualPath(commandArgs[++i].Trim()) ? outputDirAbs! : commandArgs[i]);
            else if (arg == "--out-dir") result.Add(IsGodotVirtualPath(commandArgs[++i].Trim()) ? Path.Combine(outputDirAbs!, "player") : commandArgs[i]);
        }
        return result;
    }

    public static ProcessStartInfo BuildGodotStartInfo(string godotExe, string projectPath, ConvertCommand cmd)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(godotExe);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentNullException.ThrowIfNull(cmd);
        var psi = new ProcessStartInfo(godotExe);
        psi.ArgumentList.Add("--headless");
        psi.ArgumentList.Add("--path");
        psi.ArgumentList.Add(projectPath);
        psi.ArgumentList.Add(cmd.Scene);
        psi.ArgumentList.Add("--");
        for (int i = 0; i < cmd.Args.Count; i++) psi.ArgumentList.Add(cmd.Args[i]);
        if (cmd.Env != null)
        {
            foreach (var (k, v) in cmd.Env) psi.Environment[k] = v;
        }
        return psi;
    }

    public static bool RequiresGodot(
        ConvertPlan plan,
        bool gardenBakerAvailable = false,
        bool gardenBakerMeshesAvailable = false,
        bool gardenBakerCellsAvailable = false,
        bool gardenBakerWorldspaceAvailable = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        foreach (var stage in plan.ToRun)
        {
            var kind = stage.Spec.Stage;
            if (!SupportsStage(kind)) return true;
            if (RequiresNativeWorldspaceBaker(kind) && (!gardenBakerWorldspaceAvailable)) return true;
            if (RequiresNativeMeshesBaker(kind) || RequiresRigsHairBaker(kind)) continue;
            if (RequiresNativeCellsBaker(kind) && (!gardenBakerAvailable || !gardenBakerCellsAvailable || !stage.Commands.All(c => CanRunCellsNatively(c.Args)))) return true;
            if (RequiresNativeBaker(kind) && !gardenBakerAvailable) return true;
        }
        return false;
    }

    public static ProcessStartInfo BuildSelfStartInfo(
        string processPath,
        string? entryAssemblyPath,
        ConvertCommand cmd,
        string stageKey,
        string? outputDirAbs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processPath);
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentException.ThrowIfNullOrWhiteSpace(stageKey);
        var psi = new ProcessStartInfo(processPath);
        if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(entryAssemblyPath))
                throw new InvalidOperationException("Cannot self-invoke GardenConvert via dotnet host without an assembly path.");
            psi.ArgumentList.Add(entryAssemblyPath);
        }
        var args = BuildArgs(cmd.Args, stageKey, outputDirAbs);
        for (int i = 0; i < args.Count; i++) psi.ArgumentList.Add(args[i]);
        if (cmd.Env != null)
        {
            foreach (var (k, v) in cmd.Env) psi.Environment[k] = v;
        }
        return psi;
    }

    private static bool CanRunNativeStage(string stageKey, IReadOnlyList<string> args, OrchestratorHost host)
    {
        if (RequiresNativeWorldspaceBaker(stageKey))
            return host.GardenBakerAvailable && host.GardenBakerWorldspaceAvailable;
        if (RequiresNativeCellsBaker(stageKey))
            return host.GardenBakerAvailable && host.GardenBakerCellsAvailable && CanRunCellsNatively(args);
        return RequiresNativeMeshesBaker(stageKey)
            || RequiresRigsHairBaker(stageKey)
            || !RequiresNativeBaker(stageKey)
            || host.GardenBakerAvailable;
    }

    public static bool TryBuildOrchestratorStartInfo(ConvertCommand cmd, OrchestratorHost host, out ProcessStartInfo? startInfo, out string? error)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(host);
        startInfo = null;
        error = null;
        if (TryGetStageKey(cmd, out var stageKey) && CanRunNativeStage(stageKey, cmd.Args, host))
        {
            if (string.IsNullOrWhiteSpace(host.SelfExe)) { error = $"Cannot run native stage '{stageKey}' because the current GardenConvert executable path is unavailable."; return false; }
            if (string.Equals(Path.GetFileNameWithoutExtension(host.SelfExe), "dotnet", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(host.SelfAssemblyPath))
            { error = $"Cannot run native stage '{stageKey}' via dotnet host without an entry assembly path."; return false; }
            startInfo = BuildSelfStartInfo(host.SelfExe, host.SelfAssemblyPath, cmd, stageKey, host.OutputDirAbs);
            if (!string.IsNullOrWhiteSpace(host.ProjectPath))
            {
                startInfo.ArgumentList.Add("--project-path");
                startInfo.ArgumentList.Add(host.ProjectPath);
            }
            if (RequiresNativeBaker(stageKey) && !string.IsNullOrWhiteSpace(host.GardenBakerNativePath)) startInfo.Environment[GardenBakerInterop.EnvVar] = host.GardenBakerNativePath;
            return true;
        }
        if (string.IsNullOrWhiteSpace(host.GodotExe)) { error = $"Stage '{cmd.Label}' still requires Godot, but no Godot executable was found. Pass --godot-exe <path> or set OC_GODOT, GARDEN_ENGINE_EXE, or GODOT_BIN."; return false; }
        if (string.IsNullOrWhiteSpace(host.ProjectPath)) { error = $"Stage '{cmd.Label}' still requires Godot, but no OpenCommonwealth project directory (containing project.godot) was found. Pass --project-path <dir>."; return false; }
        startInfo = BuildGodotStartInfo(host.GodotExe, host.ProjectPath, cmd);
        return true;
    }

    public static ProcessStartInfo? TryStartInfo(
        ConvertCommand cmd,
        string? outputDirAbs = null,
        string? exeOverride = null,
        Func<string, bool>? fileExists = null,
        IEnumerable<string>? searchDirs = null,
        ConverterLaunchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (!TryGetStageKey(cmd, out var stageKey)) return null;
        if (RequiresNativeCellsBaker(stageKey) && !CanRunCellsNatively(cmd.Args)) return null;
        var launch = options ?? new ConverterLaunchOptions();
        Func<string, bool>? compatible = launch.ExpectedVersionStamp is not { } stamp
            ? null
            : path => ProbeStageCompatible(path, stamp, stageKey, launch.ProjectPath,
                reason => launch.OnRejected?.Invoke(path, reason), launch.Cancel);
        var isExecutable = launch.IsExecutable ?? (fileExists == null ? IsExecutable : _ => true);
        bool Executable(string path)
        {
            if (isExecutable(path)) return true;
            launch.OnRejected?.Invoke(path, "it is not executable (check its permissions)");
            return false;
        }
        var exe = ResolveExe(exeOverride, fileExists, searchDirs, Executable, compatible);
        if (exe == null) return null;

        var psi = new ProcessStartInfo(exe);
        var args = BuildArgs(cmd.Args, stageKey, outputDirAbs);
        for (int i = 0; i < args.Count; i++) psi.ArgumentList.Add(args[i]);
        if (!string.IsNullOrWhiteSpace(launch.ProjectPath))
        {
            psi.ArgumentList.Add("--project-path");
            psi.ArgumentList.Add(launch.ProjectPath);
        }
        if (cmd.Env != null)
        {
            foreach (var (k, v) in cmd.Env) psi.Environment[k] = v;
        }
        return psi;
    }
}
