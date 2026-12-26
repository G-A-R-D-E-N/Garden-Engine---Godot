using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenCommonwealth;

public partial class CellLightBakerMain : Node
{
    internal sealed class Args
    {
        public string? CellsDir;
        public string? CellId;
        public int Limit = -1;
        public string? Error;
    }

    private static readonly CliOptionSet<Args> OptionSet = new CliOptionSet<Args>()
        .String("--cells", (a, v) => a.CellsDir = v, "--cells is missing its value.")
        .String("--cell", (a, v) => a.CellId = v, "--cell is missing its value.")
        .Int("--limit", (a, v) => a.Limit = v, "--limit expects an integer.");

    public override async void _Ready()
    {
        base._Ready();
        for (int i = 0; i < 5; i++)
        {
            if (!IsInstanceValid(this) || !IsInsideTree() || GetTree() is not { } tree)
            {
                ExitDetached(1);
                return;
            }
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        if (!IsInstanceValid(this) || !IsInsideTree())
        {
            ExitDetached(1);
            return;
        }

        int exitCode;
        try
        {
            var args = ParseArgs(OS.GetCmdlineUserArgs());
            exitCode = Run(args);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"Unhandled exception: {ex}");
            exitCode = 1;
        }
        if (GetTree() is { } quitTree) quitTree.Quit(exitCode);
        else ExitDetached(exitCode);
    }

    private static void ExitDetached(int exitCode)
    {
        GD.PrintErr($"[CellLightBaker] baker node is no longer in the scene tree; exiting the process with code {exitCode}.");
        System.Environment.Exit(exitCode);
    }

    internal static Args ParseArgs(string[] raw)
    {
        var a = new Args();
        a.Error = OptionSet.Parse(raw, a);
        return a;
    }

    private int Run(Args args)
    {
        if (args.Error != null)
        {
            GD.PrintErr(args.Error);
            return 1;
        }

        var cellsDir = args.CellsDir ?? AssetCachePaths.Resolve(CellPackLayout.Folder);
        var rootAbs = ProjectSettings.GlobalizePath(AssetCachePaths.Root);
        var packed = args.CellsDir == null;
        if (packed && !CellPack.Unpack(AssetCachePaths.Root, rootAbs)) return 1;
        List<string> cellPaths;
        if (!string.IsNullOrWhiteSpace(args.CellId))
        {
            cellPaths = new List<string> { $"{cellsDir}/{args.CellId}.tscn" };
        }
        else
        {
            var cellsDirAbs = ProjectSettings.GlobalizePath(cellsDir);
            if (!Directory.Exists(cellsDirAbs))
            {
                GD.PrintErr($"Cells directory not found: {cellsDirAbs}");
                return 1;
            }
            cellPaths = Directory.GetFiles(cellsDirAbs, "*.tscn", SearchOption.TopDirectoryOnly)
                .Where(p => !CompiledCellFormat.IsWorkFile(p))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .Select(p => $"{cellsDir}/{Path.GetFileName(p)}")
                .ToList();
            if (args.Limit >= 0 && cellPaths.Count > args.Limit)
                cellPaths = cellPaths.Take(args.Limit).ToList();
        }

        Directory.CreateDirectory(ProjectSettings.GlobalizePath($"{cellsDir}/_shared/lightmaps"));

        int baked = 0, skipped = 0, failed = 0;
        for (int i = 0; i < cellPaths.Count; i++)
        {
            var path = cellPaths[i];
            GD.Print($"[{i + 1}/{cellPaths.Count}] {path}");
            try
            {
                if (BakeOne(path, cellsDir))
                    baked++;
                else
                    skipped++;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"FAILED {path}: {ex}");
                failed++;
            }
        }

        GD.Print($"Done. Baked {baked}, skipped {skipped}, failed {failed}.");
        if (packed && !CellPack.Pack(AssetCachePaths.Root, rootAbs)) return 1;
        return failed > 0 ? 1 : 0;
    }

    private bool BakeOne(string cellResPath, string cellsDirRes)
    {
        if (!ResourceLoader.Exists(cellResPath))
        {
            throw new FileNotFoundException($"Cell scene not found: {cellResPath}");
        }

        var packedIn = ResourceLoader.Load<PackedScene>(cellResPath, cacheMode: ResourceLoader.CacheMode.Replace)
            ?? throw new InvalidDataException($"Failed to load cell scene: {cellResPath}");
        var cellRoot = packedIn.Instantiate(PackedScene.GenEditState.Instance);
        try
        {
            if (GetTree()?.Root is not { } root)
                throw new InvalidOperationException("Scene tree root unavailable.");
            root.AddChild(cellRoot);

            var gi = cellRoot.GetNodeOrNull<LightmapGI>("LightmapGI");
            if (gi == null)
            {
                GD.Print("  no LightmapGI node -- skipping.");
                return false;
            }

            var cellName = Path.GetFileNameWithoutExtension(cellResPath);
            var lightDataResPath = $"{cellsDirRes}/_shared/lightmaps/{cellName}.tres";

            GD.Print("  baking (this needs a real GPU/display -- do not run with --headless)...");
            using var bakeResult = gi.Call("bake", cellRoot, lightDataResPath);
            var bakeError = (LightmapGI.BakeError)(int)bakeResult;
            if (bakeError != LightmapGI.BakeError.Ok)
            {
                throw new InvalidOperationException($"Lightmap bake failed: {bakeError}");
            }

            var packedOut = new PackedScene();
            var packErr = packedOut.Pack(cellRoot);
            if (packErr != Error.Ok)
            {
                throw new InvalidOperationException($"Scene pack failed: {packErr}");
            }

            var tmpStemRes = $"{cellsDirRes}/{cellName}";
            ProcessTemp.SweepDeadInOnce(ProjectSettings.GlobalizePath(cellsDirRes), ".tmp.tscn", unparsedIsLegacy: true);
            var tmpResPath = ProcessTemp.PathFor(tmpStemRes, ".tmp.tscn");
            var saveErr = ResourceSaver.Save(packedOut, tmpResPath);
            var tmpAbsPath = ProjectSettings.GlobalizePath(tmpResPath);
            if (saveErr != Error.Ok)
            {
                if (File.Exists(tmpAbsPath)) File.Delete(tmpAbsPath);
                throw new IOException($"Scene save failed: {saveErr}");
            }
            var outAbsPath = ProjectSettings.GlobalizePath(cellResPath);
            ProcessTemp.MoveWithRetry(tmpAbsPath, outAbsPath);
            GD.Print($"  -> {outAbsPath}");
            return true;
        }
        finally
        {
            if (GodotObject.IsInstanceValid(cellRoot)) cellRoot.Free();
        }
    }
}
