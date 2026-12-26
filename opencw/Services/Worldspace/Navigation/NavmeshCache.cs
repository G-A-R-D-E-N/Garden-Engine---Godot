using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Services;

namespace OpenCommonwealth.Services.Navigation;

public static class NavmeshCache
{
    public static readonly string Extension = $".nav{NavmeshBuilder.Version}.scn";
    public static readonly string TextExtension = $".nav{NavmeshBuilder.Version}.tscn";

    public static void RemoveLegacy(string absPath)
    {
        if (!absPath.EndsWith(Extension, StringComparison.Ordinal))
        {
            return;
        }
        var dir = Path.GetDirectoryName(absPath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            return;
        }
        var stem = Path.GetFileName(absPath[..^Extension.Length]);
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, stem + ".nav*.scn"))
            {
                var version = Path.GetFileName(file)[(stem.Length + 4)..^4];
                if (version.Length == 0 || (int.TryParse(version, out var v) && v < NavmeshBuilder.Version))
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[Nav] could not clean legacy sidecars in {dir}: {ex.Message}");
        }
    }

    public static string SidecarPath(string cellScenePath) =>
        cellScenePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) ? cellScenePath[..^5] + Extension : cellScenePath + Extension;

    public static string TextSidecarPath(string cellScenePath) =>
        cellScenePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) ? cellScenePath[..^5] + TextExtension : cellScenePath + TextExtension;

    public static string ResolveSidecarPath(string cellScenePath, Func<string, bool> exists)
    {
        var text = TextSidecarPath(cellScenePath);
        return exists(text) ? text : SidecarPath(cellScenePath);
    }

    public static bool SidecarCurrent(bool readable, string? recorded, string? current) => readable && !PluginStamp.Mismatch(recorded, current);

    public static bool TryReadPlugins(string resPath, out string? plugins)
    {
        plugins = null;
        try
        {
            using var packed = ResourceLoader.Load<PackedScene>(resPath, null, ResourceLoader.CacheMode.Ignore);
            if (packed?.Instantiate<Node3D>() is not { } root)
            {
                return false;
            }
            try
            {
                plugins = NavmeshBuilder.PluginsOf(root);
            }
            finally
            {
                root.Free();
            }
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[Nav] could not read sidecar plugins from {resPath}: {ex.Message}");
            return false;
        }
    }

    public static bool Bake(RecordSource records, string cellFormKey, Vector2 origin, string resPath, string absPath, Action<string>? log = null, string? pluginsFingerprint = null)
    {
        if (!GameLoader.TryParseKey(cellFormKey, out var key)) return false;
        RemoveLegacy(absPath);
        if (!LoadSession.TryRead(records, () => (Walk: RadicleNavWalk.Read(records.Environment, key), Large: RadicleNavWalk.LargeForbiddenClass(records.Environment)), out var got)) return false;
        var (read, largeForbidden) = got;

        foreach (var skipped in read.Skipped) log?.Invoke($"  navmesh skipped {skipped}");
        if (HasFatalSkips(read.Skipped)) return false;
        if (read.Meshes.Count == 0)
        {
            if (File.Exists(absPath)) File.Delete(absPath);
            return false;
        }
        var stamps = NavmeshPluginStamps.Resolve(RecordFingerprint.PluginsHashOrNull(records.Environment), pluginsFingerprint);
        return SaveWithStamps(read.Meshes, new NavmeshTarget((float)origin.X, (float)origin.Y, resPath, absPath), largeForbidden, stamps, log);
    }

    public static bool HasFatalSkips(IReadOnlyList<string> skipped)
    {
        for (var i = 0; i < skipped.Count; i++)
        {
            if (!IsCoverOnlySkip(skipped[i])) return true;
        }
        return false;
    }

    private static bool IsCoverOnlySkip(string entry) =>
        entry.Contains(" covers:", StringComparison.Ordinal);

    private readonly record struct NavmeshTarget(float OriginX, float OriginY, string ResPath, string AbsPath);

    private readonly record struct NavmeshPluginStamps(string? WholeSet, string? CellPlugins)
    {
        public static NavmeshPluginStamps Resolve(string? wholeSet, string? requested) =>
            CellPluginStamp.IsValidPerCell(requested)
                ? new(wholeSet, requested)
                : new(CellPluginStamp.IsPerCell(requested) ? wholeSet : requested ?? wholeSet, null);
    }

    public static bool Save(IReadOnlyList<NavmeshData> meshes, float originX, float originY, string resPath, string absPath, Action<string>? log = null, uint largeForbiddenClass = 0, string? pluginsFingerprint = null) =>
        SaveWithStamps(meshes, new NavmeshTarget(originX, originY, resPath, absPath), largeForbiddenClass, NavmeshPluginStamps.Resolve(null, pluginsFingerprint), log);

    private static bool SaveWithStamps(IReadOnlyList<NavmeshData> meshes, NavmeshTarget target, uint largeForbiddenClass, NavmeshPluginStamps stamps, Action<string>? log)
    {
        if (NavmeshNativeBridge.TryBuild(meshes, target.OriginX, target.OriginY, largeForbiddenClass, stamps.WholeSet, out var nativeScene, out var nativeStats))
        {
            using (nativeScene)
                return WriteNative(nativeScene!, nativeStats, target, stamps.CellPlugins, log);
        }
        var root = NavmeshBuilder.Build(meshes, target.OriginX, target.OriginY, out var stats, largeForbiddenClass);
        if (stamps.WholeSet != null) root.SetMeta(NavmeshBuilder.PluginsMeta, stamps.WholeSet);
        if (stamps.CellPlugins != null) root.SetMeta(NavmeshBuilder.CellPluginsMeta, stamps.CellPlugins);
        try
        {
            using var scene = NavmeshBuilder.Pack(root);
            if (scene is null) { log?.Invoke("  navmesh: pack failed"); return false; }
            return Write(scene, stats, target.ResPath, target.AbsPath, log);
        }
        finally
        {
            root.Free();
        }
    }

    private static bool WriteNative(PackedScene nativeScene, NavmeshBuilder.Stats stats, NavmeshTarget target, string? cellPlugins, Action<string>? log)
    {
        if (cellPlugins != null)
        {
            using var stamped = WithCellPlugins(nativeScene, cellPlugins);
            if (stamped != null) return Write(stamped, stats, target.ResPath, target.AbsPath, log);
            var warning = $"could not apply per-cell plugin stamp to {target.ResPath}; fell back to whole-set metadata";
            log?.Invoke($"  navmesh: {warning}");
            Console.Error.WriteLine($"[Nav] {warning}");
        }
        return Write(nativeScene, stats, target.ResPath, target.AbsPath, log);
    }

    private static PackedScene? WithCellPlugins(PackedScene scene, string cellPlugins)
    {
        if (scene.Instantiate<Node3D>() is not { } root) return null;
        root.SetMeta(NavmeshBuilder.CellPluginsMeta, cellPlugins);
        try { return NavmeshBuilder.Pack(root); }
        finally { root.Free(); }
    }

    private static bool Write(PackedScene scene, NavmeshBuilder.Stats stats, string resPath, string absPath, Action<string>? log)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(absPath)!);
        TerrainService.SaveAtomic(scene, resPath, absPath);
        log?.Invoke($"  navmesh: {stats.Regions} regions, {stats.DoorRegions} door regions, {stats.Links} edge links, {stats.SkippedTriangles} bad triangles skipped");
        return true;
    }
}
