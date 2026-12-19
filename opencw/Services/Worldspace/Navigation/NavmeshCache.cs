using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Services;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth.Services.Navigation;

public static class NavmeshCache
{
    public static readonly string Extension = $".nav{NavmeshBuilder.Version}.scn";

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

    public static bool Bake(RadicleEnvironment radicle, string cellFormKey, float originX, float originY, string resPath, string absPath, Action<string>? log = null)
    {
        if (!GameLoader.TryParseKey(cellFormKey, out var key)) return false;
        RemoveLegacy(absPath);
        if (!LoadSession.TryRead(radicle, () => (Walk: RadicleNavWalk.Read(radicle, key), Large: RadicleNavWalk.LargeForbiddenClass(radicle)), out var got)) return false;
        var (read, largeForbidden) = got;

        foreach (var skipped in read.Skipped) log?.Invoke($"  navmesh skipped {skipped}");
        if (HasFatalSkips(read.Skipped)) return false;
        if (read.Meshes.Count == 0)
        {
            if (File.Exists(absPath)) File.Delete(absPath);
            return false;
        }
        return Save(read.Meshes, originX, originY, resPath, absPath, log, largeForbidden, RecordFingerprint.PluginsHashOrNull(radicle));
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

    public static bool Save(IReadOnlyList<NavmeshData> meshes, float originX, float originY, string resPath, string absPath, Action<string>? log = null, uint largeForbiddenClass = 0, string? pluginsFingerprint = null)
    {
        var root = NavmeshBuilder.Build(meshes, originX, originY, out var stats, largeForbiddenClass);
        if (pluginsFingerprint != null) root.SetMeta(NavmeshBuilder.PluginsMeta, pluginsFingerprint);
        try
        {
            using var scene = NavmeshBuilder.Pack(root);
            if (scene is null) { log?.Invoke("  navmesh: pack failed"); return false; }
            Directory.CreateDirectory(Path.GetDirectoryName(absPath)!);
            TerrainService.SaveAtomic(scene, resPath, absPath);
            log?.Invoke($"  navmesh: {stats.Regions} regions, {stats.DoorRegions} door regions, {stats.Links} edge links, {stats.SkippedTriangles} bad triangles skipped");
            return true;
        }
        finally
        {
            root.Free();
        }
    }
}
