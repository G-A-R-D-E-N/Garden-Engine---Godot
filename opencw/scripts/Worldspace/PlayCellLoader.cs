using Godot;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal sealed class PlayCellLoader(Node3D host)
{
    private Dictionary<string, string>? _compiled;
    private ulong _scannedAt;

    internal Node3D LoadPlayCell(string? travelPath, string configuredPath)
    {
        string path = travelPath ?? configuredPath;
        if (!string.IsNullOrWhiteSpace(path) && !ResourceLoader.Exists(path))
        {
            GD.PushWarning($"[PlayCell] {path} not found; falling back to the latest compiled cell.");
            path = "";
        }
        if (string.IsNullOrWhiteSpace(path)) path = FindLatestCell();
        if (string.IsNullOrWhiteSpace(path))
        {
            GD.PrintErr($"[PlayCell] No compiled cell found under {AssetCachePaths.Resolve("cells")}.");
            return host;
        }
        using var packed = GD.Load<PackedScene>(path);
        if (packed == null) { GD.PrintErr($"[PlayCell] Could not load {path}."); return host; }
        var instance = packed.Instantiate<Node3D>();
        Services.Materials.OpenPbr.SpecularHazeRetroBinder.Bind(instance);
        Services.Materials.ShadowSides.WithGlassTwins(instance);
        if (instance.GetNodeOrNull<Node3D>("Player") is { } player) player.ProcessMode = Node.ProcessModeEnum.Disabled;
        host.GetNodeOrNull<Lighting.EnvironmentController>(PlayCellLifecycle.EnvironmentNodeName)?.AdoptCell(instance);
        host.AddChild(instance);
        PlayerSolids.Apply(instance);
        PromoteClutter(instance);
        Visibility.RoomPortalCuller.AttachToCell(instance);
        Services.Materials.NonskinSubsurfaceBinder.Bind(instance);
        Lighting.RayEmissionAtlas.PublishCell(instance);
        GD.Print($"[PlayCell] Loaded {path}.");
        return instance;
    }

    private static void PromoteClutter(Node3D instance)
    {
        if (!PlayRecordAccess.HasRecords)
        {
            ClutterBodies.Promote(instance);
            return;
        }
        PlayRecordAccess.TryReadRecords(
            records => ClutterBodies.Promote(instance, new RadicleRecordReader(records)),
            ex => GD.PushWarning($"[PlayCell] clutter promotion failed: {ex.Message}"));
    }

    internal string? FindTravelCell(string cellKey)
    {
        if (_compiled is null || Time.GetTicksMsec() - _scannedAt > 30000) { _compiled = ScanCompiledCells(); _scannedAt = Time.GetTicksMsec(); }
        var wanted = GameLoader.TryParseKey(cellKey, out var key) ? (RadicleKey?)key : null;
        foreach (var (text, path) in _compiled)
        {
            var same = wanted is { } w && GameLoader.TryParseKey(text, out var found) ? found.Equals(w) : string.Equals(text, cellKey, System.StringComparison.OrdinalIgnoreCase);
            if (same) return path;
        }
        return null;
    }

    private static Dictionary<string, string> ScanCompiledCells()
    {
        var cells = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);
        var dirAbs = ProjectSettings.GlobalizePath(AssetCachePaths.Resolve("cells"));
        if (!Directory.Exists(dirAbs)) return cells;
        foreach (var file in Directory.GetFiles(dirAbs, "*.tscn"))
        {
            if (CompiledCellFormat.IsWorkFile(file)) continue;
            var cell = CompiledCellFormat.ReadCompiledCell(file);
            if (cell.CellFormKey is { } text && !CompiledCellFormat.IsStale(cell)) cells.TryAdd(text, AssetCachePaths.Localize(file));
        }
        return cells;
    }

    private static string FindLatestCell()
    {
        var dirAbs = ProjectSettings.GlobalizePath(AssetCachePaths.Resolve("cells"));
        if (!Directory.Exists(dirAbs)) return "";

        string latest = "";
        System.DateTime best = System.DateTime.MinValue;
        foreach (var file in Directory.GetFiles(dirAbs, "*.tscn"))
        {
            if (CompiledCellFormat.IsWorkFile(file)) continue;
            var time = File.GetLastWriteTime(file);
            if (time > best) { best = time; latest = file; }
        }
        if (latest == "") return "";

        return AssetCachePaths.Localize(latest);
    }
}
