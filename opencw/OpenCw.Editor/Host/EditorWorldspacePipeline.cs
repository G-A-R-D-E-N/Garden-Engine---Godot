#if TOOLS
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.HlodBuild;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;
using FormKey = Radicle.Interop.FormKey;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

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

    public (CompileSession? Session, string? Error) Prepare(RadicleEnvironment env, string worldspaceId, Vector2I center, int radius)
    {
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
        return (new CompileSession(compiler, env, targets, allCells, topCell, info, wsDirAbs, rootAbs, wsDirName), null);
    }

    internal sealed class CompileSession(WorldspaceCellCompiler compiler, RadicleEnvironment env,
        List<WorldspaceService.ExteriorCell> targets, List<WorldspaceService.ExteriorCell> allCells, FormKey? topCell,
        WorldspaceService.WorldspaceInfo info, string wsDirAbs, string rootAbs, string wsDirName)
    {
        private readonly Dictionary<Vector2I, WorldspaceCellCompiler.CellCompileResult> _results = new();
        private IReadOnlyList<PlacedLayer> _layers = [];
        private List<KeyValuePair<Vector2I, List<PlacedRef>>> _buckets = new();
        private int _writtenAt;

        public string DirectoryName => wsDirName;
        public bool IsCurrent => EditorRecordSession.IsCurrent(env);
        public int TargetCount => targets.Count;
        public int BucketCount => _buckets.Count;
        public Vector2I CellGrid(int index) => targets[index].Grid;
        public Vector2I BucketGrid(int index) => _buckets[index].Key;

        public (bool Failed, bool Compiled, string? Error) CompileCell(int index)
        {
            var cell = targets[index];
            var result = compiler.CompileCell(cell, force: true, msg => GD.Print(msg));
            _results[cell.Grid] = result;
            return (result.Failed, result.Compiled, result.Error);
        }

        public void LoadPersistentBuckets()
        {
            if (topCell is not { } cell) return;
            var (layers, buckets) = WorldspaceService.GetPersistentRefsByBucket(env, cell);
            var targetBuckets = new HashSet<Vector2I>(targets.Select(t => WorldGrid.ToBucket(t.Grid)));
            _layers = layers;
            _buckets = buckets.Where(kv => targetBuckets.Contains(kv.Key)).ToList();
        }

        public void CompileBucket(int index)
        {
            var bucket = _buckets[index];
            compiler.CompileBucket(bucket.Key, bucket.Value, _layers, force: true, msg => GD.Print(msg));
        }

        public void PersistManifest()
        {
            if (compiler.CompiledScenes - _writtenAt < WorldspaceCellCompiler.ManifestEvery) return;
            _writtenAt = compiler.CompiledScenes;
            WriteManifest();
        }

        public string? RefreshGroundOcclusionPages() => compiler.RefreshGroundOcclusionPages();

        public void WriteManifest() =>
            EditorWorldspacePipeline.WriteManifest(wsDirAbs, rootAbs, wsDirName, info, allCells, _results, compiler.StampRun);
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
        Dictionary<Vector2I, WorldspaceCellCompiler.CellCompileResult> results, WorldspaceCellCompiler.StandInStampRun standIns)
    {
        var cells = new List<WorldspaceCellCompiler.CellManifestEntry>();
        foreach (var c in allCells)
        {
            var sceneAbs = Path.Combine(wsDirAbs, WorldspaceCellCompiler.CellsFolder, $"{WorldspaceCellCompiler.CellStem(c.Grid.X, c.Grid.Y)}.tscn");
            bool sceneExists = File.Exists(sceneAbs) && new FileInfo(sceneAbs).Length > 0;
            var landAbs = Path.Combine(wsDirAbs, "terrain", $"land_{c.Grid.X}_{c.Grid.Y}.res");
            bool landExists = File.Exists(landAbs);
            results.TryGetValue(c.Grid, out var r);
            cells.Add(new WorldspaceCellCompiler.CellManifestEntry
            {
                Grid = c.Grid,
                FormKey = c.FormKey.ToString(),
                EditorId = c.EditorId,
                Scene = sceneExists ? $"{WorldspaceCellCompiler.CellsFolder}/{WorldspaceCellCompiler.CellStem(c.Grid.X, c.Grid.Y)}.tscn" : null,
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
