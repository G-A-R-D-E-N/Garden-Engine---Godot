using System.IO;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class GardenConvertOptions
{
    public string Stage { get; set; } = "";
    public string Stages { get; set; } = "";
    public string Out { get; set; } = "";
    public string? Mo2 { get; set; }
    public string? Profile { get; set; }
    public string? DataFolder { get; set; }
    public bool Force { get; set; }
    public bool ShowVersion { get; set; }
    public bool ShowSupportsStages { get; set; }
    public int ParentPid { get; set; } = -1;
    public long MaxMemoryMb { get; set; }
    public int StageTimeoutSeconds { get; set; } = -1;
    public int Threads { get; set; }
    public int Limit { get; set; } = -1;
    public string? CellIds { get; set; }
    public string? Worldspace { get; set; }
    public string? MeshesDir { get; set; }
    public string? ToppedUp { get; set; }
    public string? DumpNifs { get; set; }
    public string? InteriorLight { get; set; }
    public int? CenterX { get; set; }
    public int? CenterY { get; set; }
    public int Radius { get; set; } = -1;
    public bool Resume { get; set; }
    public bool DumpLod { get; set; }
    public bool DumpMissing { get; set; }
    public bool NoRoomProbes { get; set; }
    public bool NoWater { get; set; }
    public bool KeepDuplicates { get; set; }
    public string? Ba2Path { get; set; }
    public string? Ba2Filter { get; set; }
    public bool SkipComplete { get; set; } = true;
    public bool EnforceDependencies { get; set; } = true;
    public string? GodotExe { get; set; }
    public string? ProjectPath { get; set; }
    public string? OutDir { get; set; }
    public string? CacheRoot { get; set; }
    public bool AllPlayerRigs { get; set; }
    public bool AllNpcs { get; set; }
    public bool SkipExisting { get; set; }
    public string? NifList { get; set; }
    public string? ProgressKey { get; set; }
    public string? DumpNifsPath { get; set; }
    public bool TerrainLod { get; set; }
    public bool TerrainLodReplacePartial { get; set; }
    public bool Hlod { get; set; }
    public bool Water { get; set; }
    public bool WaterAllowMissingModels { get; set; }
    public int Workers { get; set; }
    public bool Unwrap { get; set; }
    public bool MeshLods { get; set; }
    public bool ClusterTrees { get; set; }
    public bool FailOnError { get; set; }
    public bool NoScripts { get; set; }
    public bool IsOrchestratorMode => !string.IsNullOrWhiteSpace(Stages);
}

public static class GardenConvertCli
{
    public const string GameCacheEnvVar = "GARDEN_GAME_CACHE_DIR";
    public const string QuestsStageKey = "quests";
    public const string SeamlessStageKey = "seamless";
    public const string ScriptsStageKey = "scripts";
    public const string AudioStageKey = "audio";
    public const string MeshesStageKey = "meshes";
    public const string LodNifsStageKey = "lodnifs";
    public const string HkxStageKey = "hkx";
    public const string Ba2StageKey = "ba2";
    public const string WorldspaceStageKey = "worldspace";
    public const string StartWorldStageKey = "startworld";
    public const string CellsStageKey = "cells";
    public const string RigsStageKey = "rigs";
    public const string HairStageKey = "hair";
    public static readonly IReadOnlyList<string> SupportedStages =
    [
        GrassStageWriter.StageKey,
        QuestsStageKey,
        SeamlessStageKey,
        ScriptsStageKey,
        AudioStageKey,
        MeshesStageKey,
        LodNifsStageKey,
        HkxStageKey,
        Ba2StageKey,
        WorldspaceStageKey,
        StartWorldStageKey,
        CellsStageKey,
        RigsStageKey,
        HairStageKey,
    ];

    public static IReadOnlyList<string> AvailableStages(
        bool gardenBakerAvailable,
        bool gardenBakerMeshesAvailable = false,
        bool rigsHairAvailable = false,
        bool gardenBakerCellsAvailable = false,
        bool gardenBakerWorldspaceAvailable = false) =>
        SupportedStages.Where(s => IsStageAvailable(s, gardenBakerAvailable, gardenBakerMeshesAvailable, rigsHairAvailable, gardenBakerCellsAvailable, gardenBakerWorldspaceAvailable)).ToArray();

    private static bool IsStageAvailable(
        string stageKey,
        bool gardenBakerAvailable,
        bool gardenBakerMeshesAvailable,
        bool rigsHairAvailable,
        bool gardenBakerCellsAvailable,
        bool gardenBakerWorldspaceAvailable)
    {
        if (StandaloneConverter.RequiresNativeWorldspaceBaker(stageKey))
            return gardenBakerAvailable && gardenBakerWorldspaceAvailable;
        if (StandaloneConverter.RequiresRigsHairBaker(stageKey))
            return rigsHairAvailable;
        if (StandaloneConverter.RequiresNativeMeshesBaker(stageKey))
            return gardenBakerAvailable && gardenBakerMeshesAvailable;
        if (StandaloneConverter.RequiresNativeCellsBaker(stageKey))
            return gardenBakerAvailable && gardenBakerCellsAvailable;
        return !StandaloneConverter.RequiresNativeBaker(stageKey) || gardenBakerAvailable;
    }

    private static readonly HashSet<string> SupportedStageSet = new(SupportedStages, StringComparer.OrdinalIgnoreCase);

    private static readonly CliOptionSet<GardenConvertOptions> OptionSet = new CliOptionSet<GardenConvertOptions>()
        .NonEmptyString(StandaloneConverter.StageArg, (o, v) => o.Stage = v.Trim(), "--stage requires a stage key.")
        .NonEmptyString(StandaloneConverter.StagesArg, (o, v) => o.Stages = v.Trim(), "--stages requires a comma-separated stage list or 'all'.")
        .Flag(StandaloneConverter.SupportsStagesArg, o => o.ShowSupportsStages = true)
        .Flag("--no-godot", static _ => { })
        .String("--out", (o, v) => o.Out = v)
        .String("--out-dir", (o, v) => o.OutDir = v)
        .String("--cache-root", (o, v) => o.CacheRoot = v)
        .String("--mo2", (o, v) => o.Mo2 = v)
        .String("--profile", (o, v) => o.Profile = v)
        .String("--data-folder", (o, v) => o.DataFolder = v)
        .String("--cell", (o, v) => o.CellIds = v)
        .String("--worldspace", (o, v) => o.Worldspace = v)
        .String("--meshes", (o, v) => o.MeshesDir = v)
        .String("--topped-up", (o, v) => o.ToppedUp = v)
        .String("--dump-nifs", (o, v) => { o.DumpNifs = v; o.DumpNifsPath = v; })
        .String("--interior-light", (o, v) => o.InteriorLight = v)
        .Flag("--resume", o => o.Resume = true)
        .Flag("--resume-forced", o => o.Resume = true)
        .Flag("--dump-lod", o => o.DumpLod = true)
        .Flag("--dump-missing", o => o.DumpMissing = true)
        .Flag("--no-room-probes", o => o.NoRoomProbes = true)
        .Flag("--no-water", o => o.NoWater = true)
        .Flag("--keep-duplicates", o => o.KeepDuplicates = true)
        .String("--ba2", (o, v) => o.Ba2Path = v)
        .String("--filter", (o, v) => o.Ba2Filter = v)
        .String("--godot-exe", (o, v) => o.GodotExe = v)
        .String("--project-path", (o, v) => o.ProjectPath = v)
        .String("--nif-list", (o, v) => o.NifList = v)
        .String("--progress-key", (o, v) => o.ProgressKey = v)
        .Flag("--terrain-lod", o => o.TerrainLod = true)
        .Flag("--terrain-lod-replace-partial", o => o.TerrainLodReplacePartial = true)
        .Flag("--hlod", o => o.Hlod = true)
        .Flag("--water", o => o.Water = true)
        .Flag("--water-allow-missing-models", o => o.WaterAllowMissingModels = true)
        .Int("--workers", (o, v) => { o.Threads = v; o.Workers = v; }, "--workers requires a positive integer.", min: 1)
        .Flag("--unwrap", o => o.Unwrap = true)
        .Flag("--mesh-lods", o => o.MeshLods = true)
        .Flag("--cluster-trees", o => o.ClusterTrees = true)
        .Flag("--no-scripts", o => o.NoScripts = true)
        .Flag("--keep-progress", static _ => { })
        .Flag("--fail-on-error", o => o.FailOnError = true)
        .Flag("--force", o => o.Force = true)
        .Flag("--skip-existing", o => o.SkipExisting = true)
        .Flag("--all-player-rigs", o => o.AllPlayerRigs = true)
        .Flag("--all-npcs", o => o.AllNpcs = true)
        .Flag("--no-skip", o => o.SkipComplete = false)
        .Flag("--no-deps", o => o.EnforceDependencies = false)
        .Flag(StandaloneConverter.VersionArg, o => o.ShowVersion = true)
        .Int("--parent-pid", (o, v) => o.ParentPid = v, "--parent-pid requires a positive integer.", min: 1)
        .Int("--max-memory-mb", (o, v) => o.MaxMemoryMb = v, "--max-memory-mb requires a positive integer.", min: 1)
        .Int("--stage-timeout-seconds", (o, v) => o.StageTimeoutSeconds = v, "--stage-timeout-seconds requires a non-negative integer.", min: 0)
        .Int("--threads", (o, v) => o.Threads = v, "--threads requires a positive integer.", min: 1)
        .Int("--limit", (o, v) => o.Limit = v, "--limit requires a non-negative integer.", min: 0)
        .Int("--radius", (o, v) => o.Radius = v, "--radius requires a non-negative integer.", min: 0)
        .IntPair("--center", (o, x, y) => { o.CenterX = x; o.CenterY = y; }, "--center requires 'x,y' cell coordinates.");

    public static bool TryParse(string[] raw, out GardenConvertOptions options, out string? error)
    {
        ArgumentNullException.ThrowIfNull(raw);
        options = new GardenConvertOptions();
        string? unknown = null;
        error = OptionSet.Parse(raw, options, onUnknown: token => unknown ??= $"unknown argument '{token}'.");
        if (error != null) return false;
        if (unknown != null)
        {
            error = unknown;
            return false;
        }
        if (options.ShowVersion || options.ShowSupportsStages)
            return true;

        string? trimmedOut = options.Out?.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedOut) && StandaloneConverter.IsGodotVirtualPath(trimmedOut))
        {
            error = $"--out must be a filesystem path, not a Godot virtual path ('{options.Out}').";
            return false;
        }
        options.Out = trimmedOut ?? "";

        string? trimmedOutDir = options.OutDir?.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedOutDir) && StandaloneConverter.IsGodotVirtualPath(trimmedOutDir))
        {
            error = $"--out-dir must be a filesystem path, not a Godot virtual path ('{options.OutDir}').";
            return false;
        }
        options.OutDir = trimmedOutDir;

        string? trimmedNifList = options.NifList?.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedNifList) && StandaloneConverter.IsGodotVirtualPath(trimmedNifList))
        {
            error = $"--nif-list must be a filesystem path, not a Godot virtual path ('{options.NifList}').";
            return false;
        }
        options.NifList = string.IsNullOrWhiteSpace(trimmedNifList) ? null : trimmedNifList;

        if (options.IsOrchestratorMode)
        {
            if (!string.IsNullOrWhiteSpace(options.Stage))
            {
                error = "cannot combine --stage and --stages; use one or the other.";
                return false;
            }
            if (!ConvertPlanner.TryParseStages(options.Stages, out _, out var stagesError))
            {
                error = stagesError;
                return false;
            }
            return true;
        }

        if (string.IsNullOrWhiteSpace(options.Stage))
        {
            error = $"--stage or --stages is required; supported standalone stages: {string.Join(", ", SupportedStages)}.";
            return false;
        }
        if (!SupportedStageSet.Contains(options.Stage))
        {
            error = $"unsupported standalone stage '{options.Stage}'; supported stages: {string.Join(", ", SupportedStages)}.";
            return false;
        }
        return true;
    }

    public static bool TryResolveOutDir(string? rawOut, string? envCacheDir, out string outDir, out string? error)
    {
        outDir = "";
        error = null;
        string? trimmedOut = rawOut?.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedOut))
        {
            if (StandaloneConverter.IsGodotVirtualPath(trimmedOut))
            {
                error = $"--out must be a filesystem path, not a Godot virtual path ('{rawOut}').";
                return false;
            }
            outDir = Path.GetFullPath(trimmedOut);
            return true;
        }
        if (!string.IsNullOrWhiteSpace(envCacheDir))
        {
            string baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(envCacheDir.Trim()));
            outDir = Path.Combine(baseDir, "garden", "cache");
            return true;
        }
        error = $"--out is required (or set {GameCacheEnvVar}).";
        return false;
    }
}
