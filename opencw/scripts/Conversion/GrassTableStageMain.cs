using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Flora;
using OpenCommonwealth.Services.GameDataConversion;

namespace OpenCommonwealth;

public partial class GrassTableStageMain : Node
{
    private sealed class Options
    {
        public string Out = "";
        public string? Mo2;
        public string? Profile;
        public string? Data;
    }

    private static readonly CliOptionSet<Options> OptionSet = new CliOptionSet<Options>()
        .String("--out", (o, v) => o.Out = v)
        .String("--mo2", (o, v) => o.Mo2 = v)
        .String("--profile", (o, v) => o.Profile = v)
        .String("--data-folder", (o, v) => o.Data = v);

    public override void _Ready() => CallDeferred(MethodName.Run);

    private void Run()
    {
        int code;
        try { code = Execute(OS.GetCmdlineUserArgs()); }
        catch (Exception ex)
        {
            GD.PrintErr($"[grass] {ex.Message}");
            GD.PrintErr(ex.StackTrace ?? "");
            code = 1;
        }
        GetTree().Quit(code);
    }

    private static int Execute(string[] raw)
    {
        var options = new Options();
        if (OptionSet.Parse(raw, options) is { } error)
        {
            GD.PrintErr($"[grass] {error}");
            return 1;
        }
        ChildGuard.Start(raw);
        var outDir = ProjectSettings.GlobalizePath(string.IsNullOrWhiteSpace(options.Out) ? AssetCachePaths.Root : options.Out);
        ProjectSettings.SetSetting("garden/assets/cache_root", outDir);
        var source = GameDataSource.Require(options.Mo2, options.Profile, options.Data, ToolPaths.Fallout4Root);
        var fingerprint = ConvertFingerprint.Records(source) ?? "";
        var progress = new Progress<(string message, double? percent)>(p => GD.Print($"[grass] {p.message}"));
        if (source.IsMo2) Mo2ProfileLoader.Load(source.Mo2Path!, source.Profile!, source.DataFolder, progress);
        else GameLoader.BuildEnvironment(progress, source.DataFolder);
        return Write(Path.Combine(outDir, "flora"), outDir, fingerprint);
    }

    private static int Write(string floraDir, string outDir, string fingerprint)
    {
        var worlds = WorldspaceService.ListWorldspaces();
        long done = 0, failed = 0;
        string note = "";
        void Report(bool running) => StageProgress.Write(outDir, "grass",
            new StageProgressData(done, worlds.Count, failed, running) { Note = note, Fingerprint = fingerprint });

        Directory.CreateDirectory(outDir);
        using var stageLock = AcquireStageLock(outDir);
        if (stageLock is null)
        {
            GD.PrintErr($"[grass] another grass build is already writing to '{outDir}'.");
            return 1;
        }
        Report(true);
        var table = GrassTableBuilder.BuildLoadedTable();
        var stagingDir = Path.Combine(floraDir, $".staging.{System.Environment.ProcessId}.{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);
        table.Save(Path.Combine(stagingDir, "grass_table.json"));
        var writtenMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (worldKey, editorId) in worlds)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(editorId)
                    && GrassTableBuilder.BuildLoadedWorld(worldKey, table) is { Count: > 0 } map)
                {
                    var fileName = $"grass_map_{editorId}.bin";
                    GrassMap.Save(Path.Combine(stagingDir, fileName), map);
                    writtenMaps.Add(fileName);
                    GD.Print($"[grass] {editorId}: {map.Count} cells with grass");
                }
            }
            catch (Exception ex)
            {
                failed++;
                if (note.Length == 0) note = $"{editorId}: {ex.Message}";
                GD.PrintErr($"[grass] {editorId}: {ex.Message}");
            }
            done++;
            Report(true);
        }
        if (failed == 0) PublishStagedFlora(stagingDir, floraDir, writtenMaps);
        else TryDeleteStaging(stagingDir);
        Report(false);
        GD.Print($"[grass] {table.Grass.Count} grasses on {table.LtexToGrass.Count} landscape textures, {done} worldspaces, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    private static void PublishStagedFlora(string stagingDir, string floraDir, HashSet<string> writtenMaps)
    {
        Directory.CreateDirectory(floraDir);
        File.Move(Path.Combine(stagingDir, "grass_table.json"), Path.Combine(floraDir, "grass_table.json"), true);
        foreach (var fileName in writtenMaps)
            File.Move(Path.Combine(stagingDir, fileName), Path.Combine(floraDir, fileName), true);
        foreach (var existing in Directory.GetFiles(floraDir, "grass_map_*.bin"))
        {
            if (!writtenMaps.Contains(Path.GetFileName(existing))) File.Delete(existing);
        }
        TryDeleteStaging(stagingDir);
    }

    private static FileStream? AcquireStageLock(string outDir)
    {
        try
        {
            return new FileStream(Path.Combine(outDir, ".convert_grass.lock"), FileMode.OpenOrCreate,
                System.IO.FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) { return null; }
    }

    private static void TryDeleteStaging(string stagingDir)
    {
        try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"[grass] could not remove staging folder '{stagingDir}': {ex.Message}"); }
    }
}
