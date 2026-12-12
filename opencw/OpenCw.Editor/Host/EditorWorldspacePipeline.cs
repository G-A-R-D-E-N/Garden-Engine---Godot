#if TOOLS
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.HlodBuild;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Editor;

internal sealed class EditorWorldspacePipeline
{
    public static string Root => AssetCachePaths.Resolve("worldspaces");
    public const string MissingModelsFile = HlodBuilder.MissingModelsFile;
    public static double DefaultStandInRadius => StandInRule.DefaultMinRadiusMetres;

    private (FormKey Worldspace, Lazy<WorldHeightfield> Heights)? _landHeights;

    public void ResetHeightCache() => _landHeights = null;

    public static IEnumerable<(string FormKey, string? EditorId)> ListWorldspaces() => WorldspaceService.ListWorldspaces();

    public static string? DirectoryName(string worldspaceId) =>
        WorldspaceService.ResolveWorldspace(worldspaceId) is { } key
            ? WorldspaceCellCompiler.WorldspaceDirName(WorldspaceService.GetWorldspaceInfo(key))
            : null;

    public static string CellsDirectory(string directory) =>
        Path.Combine(ProjectSettings.GlobalizePath(Root), directory, WorldspaceCellCompiler.CellsFolder);

    public static string MissingModelsPath(string directory) =>
        $"{Root}/{directory}/{HlodStore.DirName}/{MissingModelsFile}";

    public static string? PreparePreview(string directory)
    {
        var manifestRel = $"{Root}/{directory}/worldspace.json";
        if (!Godot.FileAccess.FileExists(manifestRel)) return null;

        var previewRel = $"{Root}/{directory}/preview.tscn";
        var previewAbs = ProjectSettings.GlobalizePath(previewRel);
        var scene = BuildPreviewScene(manifestRel);
        if (!File.Exists(previewAbs) || File.ReadAllText(previewAbs) != scene)
            File.WriteAllText(previewAbs, scene);
        return previewRel;
    }

    public (CompileSession? Session, string? Error) Prepare(EditorRecordHandle records, string worldspaceId, Vector2I center, int radius)
    {
        var env = records.Records.Environment;
        if (WorldspaceService.ResolveWorldspace(worldspaceId) is not { } wsFk)
            return (null, $"Could not resolve worldspace '{worldspaceId}'.");

        var info = WorldspaceService.GetWorldspaceInfo(wsFk);
        var wsDirName = WorldspaceCellCompiler.WorldspaceDirName(info);
        var rootRes = Root;
        var rootAbs = ProjectSettings.GlobalizePath(rootRes);
        var wsDirRes = $"{rootRes}/{wsDirName}";
        var wsDirAbs = Path.Combine(rootAbs, wsDirName);
        Directory.CreateDirectory(wsDirAbs);

        var (allCells, topCell) = WorldspaceService.ListExteriorCells(wsFk, msg => GD.Print(msg));
        var targets = allCells.Where(c => WorldGrid.Chebyshev(c.Grid, center) <= radius).ToList();
        if (targets.Count == 0)
            return (null, $"No exterior cells within radius {radius} of ({center.X},{center.Y}).");

        if (_landHeights is not { } lh || !lh.Worldspace.Equals(wsFk))
        {
            _landHeights = (wsFk, new Lazy<WorldHeightfield>(
                () => WorldspaceService.ReadLandHeights(wsFk, info.DefaultLandHeight, msg => GD.Print(msg))));
        }

        var compiler = new WorldspaceCellCompiler(env, wsFk, AssetCachePaths.Root, wsDirRes, wsDirAbs,
            rootRes, rootAbs, _landHeights.Value.Heights, allCells) { ParentHeights = WorldspaceCellCompiler.ParentHeightsFor(info) };
        var options = new CompileSessionOptions
        {
            Compiler = compiler,
            Records = records,
            Targets = targets,
            AllCells = allCells,
            TopCell = topCell,
            Info = info,
            WsDirAbs = wsDirAbs,
            RootAbs = rootAbs,
            WsDirName = wsDirName,
        };
        return (new CompileSession(options), null);
    }

    internal sealed class CompileSessionOptions
    {
        public required WorldspaceCellCompiler Compiler { get; init; }
        public required EditorRecordHandle Records { get; init; }
        public required List<WorldspaceService.ExteriorCell> Targets { get; init; }
        public required List<WorldspaceService.ExteriorCell> AllCells { get; init; }
        public required FormKey? TopCell { get; init; }
        public required WorldspaceService.WorldspaceInfo Info { get; init; }
        public required string WsDirAbs { get; init; }
        public required string RootAbs { get; init; }
        public required string WsDirName { get; init; }
    }

    internal sealed class CompileSession
    {
        private readonly CompileSessionOptions _options;
        private readonly Dictionary<Vector2I, CellCompileResult> _results = new();
        private IReadOnlyList<PlacedLayer> _layers = [];
        private List<KeyValuePair<Vector2I, List<PlacedRef>>> _buckets = new();
        private int _writtenAt;

        internal CompileSession(CompileSessionOptions options) => _options = options;

        public string DirectoryName => _options.WsDirName;
        public bool IsCurrent => EditorRecordSession.IsCurrent(_options.Records);
        public int TargetCount => _options.Targets.Count;
        public int BucketCount => _buckets.Count;
        public Vector2I CellGrid(int index) => _options.Targets[index].Grid;
        public Vector2I BucketGrid(int index) => _buckets[index].Key;

        public (bool Failed, bool Compiled, string? Error) CompileCell(int index)
        {
            var cell = _options.Targets[index];
            var result = _options.Compiler.CompileCell(cell, force: true, msg => GD.Print(msg));
            _results[cell.Grid] = result;
            return (result.Failed, result.Compiled, result.Error);
        }

        public void LoadPersistentBuckets()
        {
            if (_options.TopCell is not { } cell) return;
            var (layers, buckets) = WorldspaceService.GetPersistentRefsByBucket(_options.Records.Records.Environment, cell);
            var targetBuckets = new HashSet<Vector2I>(_options.Targets.Select(t => WorldGrid.ToBucket(t.Grid)));
            _layers = layers;
            _buckets = buckets.Where(kv => targetBuckets.Contains(kv.Key)).ToList();
        }

        public void CompileBucket(int index)
        {
            var bucket = _buckets[index];
            _options.Compiler.CompileBucket(bucket.Key, bucket.Value, _layers, force: true, msg => GD.Print(msg));
        }

        public void PersistManifest()
        {
            if (_options.Compiler.CompiledScenes - _writtenAt < WorldspaceCellCompiler.ManifestEvery) return;
            _writtenAt = _options.Compiler.CompiledScenes;
            WriteManifest();
        }

        public string? RefreshGroundOcclusionPages() => _options.Compiler.RefreshGroundOcclusionPages();

        public void WriteManifest() =>
            EditorWorldspacePipeline.WriteManifest(_options.WsDirAbs, _options.RootAbs, _options.WsDirName, _options.Info, _options.AllCells, _results, _options.Compiler.StampRun);
    }

    public static int StartHeadless(List<string> userArgs)
    {
        var projectPath = ProjectSettings.GlobalizePath("res://").TrimEnd('/', '\\');
        var editorExe = OS.GetExecutablePath();
        var exeDir = editorExe.GetBaseDir();
        var fileName = editorExe.GetFile();
        var consolePath = "";
        if (fileName.Contains("console"))
        {
            consolePath = editorExe;
        }
        else
        {
            foreach (var suffix in new[] { ".console.exe", "_console.exe" })
            {
                var candidate = exeDir.PathJoin(fileName.Replace(".exe", suffix));
                if (File.Exists(candidate)) { consolePath = candidate; break; }
            }
        }
        var exeToRun = File.Exists(consolePath) ? consolePath : editorExe;

        var args = new List<string>
        {
            "--headless", "--path", projectPath,
            "res://scenes/pipeline/worldspace_compiler_main.tscn", "--",
        };
        args.AddRange(userArgs);

        int pid = OS.CreateProcess(exeToRun, args.ToArray(), false);
        GD.Print($"Worldspace Panel: {(pid > 0 ? $"started PID {pid}" : "FAILED to start")} -- \"{exeToRun}\" {string.Join(" ", args)}");

        return pid;
    }

    private static void WriteManifest(string wsDirAbs, string rootAbs, string wsDirName,
        WorldspaceService.WorldspaceInfo info, List<WorldspaceService.ExteriorCell> allCells,
        Dictionary<Vector2I, CellCompileResult> results, WorldspaceCellCompiler.StandInStampRun standIns)
    {
        var cells = new List<CellManifestEntry>();
        foreach (var c in allCells)
        {
            var sceneAbs = Path.Combine(wsDirAbs, WorldspaceCellCompiler.CellsFolder, $"{WorldspaceCellRetry.CellStem(c.Grid.X, c.Grid.Y)}.tscn");
            bool sceneExists = File.Exists(sceneAbs) && new FileInfo(sceneAbs).Length > 0;
            var landAbs = Path.Combine(wsDirAbs, "terrain", $"land_{c.Grid.X}_{c.Grid.Y}.res");
            bool landExists = File.Exists(landAbs);
            results.TryGetValue(c.Grid, out var r);
            cells.Add(new CellManifestEntry
            {
                Grid = c.Grid,
                FormKey = c.FormKey.ToString(),
                EditorId = c.EditorId,
                Scene = sceneExists ? $"{WorldspaceCellCompiler.CellsFolder}/{WorldspaceCellRetry.CellStem(c.Grid.X, c.Grid.Y)}.tscn" : null,
                HasLand = r?.HasLand ?? landExists,
                RefCount = r?.RefCount ?? 0,
                MissingMeshes = r?.MissingMeshes,
                PreservePrevious = r is null || r.SourceReadFailed,
                SourceReadFailed = r?.SourceReadFailed == true,
                InvalidateStamp = r?.RetryMarkerFailed == true,
            });
        }

        var persistent = WorldspaceCellCompiler.CollectPersistentManifestEntries(wsDirAbs, message => GD.PrintErr(message));

        WorldspaceCellCompiler.WriteManifest(wsDirAbs, info, cells, persistent, standIns);
        WorldspaceCellCompiler.UpdateIndex(rootAbs, wsDirName, info);
    }

    private static string BuildPreviewScene(string manifestRel) =>
        "[gd_scene format=3]\n\n" +
        "[ext_resource type=\"Script\" path=\"res://scripts/Worldspace/Streaming/WorldspaceStreamer.cs\" id=\"1\"]\n" +
        "[ext_resource type=\"PackedScene\" path=\"res://scenes/play/world_lighting.tscn\" id=\"2\"]\n\n" +
        "[node name=\"WorldspacePreview\" type=\"Node3D\"]\n\n" +
        "[node name=\"WorldLighting\" parent=\".\" instance=ExtResource(\"2\")]\n\n" +
        "[node name=\"WorldspaceStreamer\" type=\"Node3D\" parent=\".\"]\n" +
        "script = ExtResource(\"1\")\n" +
        $"ManifestPath = \"{manifestRel}\"\n" +
        "StreamInEditor = true\n" +
        "FullRadius = 3\n";
}
#endif
