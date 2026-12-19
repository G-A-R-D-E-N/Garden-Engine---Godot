using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Navigation;
using Radicle.Interop;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.Ui.Records;

public static class RadicleNavGlobalMapReader
{
    public static NavGlobalMap Read(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var skipped = new List<string>();
        var infos = new List<NavGlobalNavmeshInfo>();
        var hints = new List<IReadOnlyList<string>>();
        foreach (var navi in SafeWinners(env, skipped))
        {
            ReadInfos(env, navi, infos, skipped);
            ReadPaths(env, navi, hints, skipped);
        }
        var cells = ReadCells(env, infos, skipped);
        return NavGlobalMap.Build(new NavGlobalMapData(infos, hints, cells, skipped));
    }

    private static IReadOnlyList<Record> SafeWinners(RadicleEnvironment env, List<string> skipped)
    {
        try { return env.WinnersOf("NAVI"); }
        catch (RadicleException ex) { skipped.Add($"NAVI winners: {ex.Message}"); return []; }
    }

    private static void ReadInfos(RadicleEnvironment env, Record navi, List<NavGlobalNavmeshInfo> into, List<string> skipped)
    {
        try
        {
            foreach (var info in env.NavmeshInfos(navi))
            {
                if (info.Navmesh is not { } key)
                {
                    skipped.Add("NavmeshInfo without a navmesh key");
                    continue;
                }
                var loc = NormalizeLocation(info.Location.X, info.Location.Y, info.Location.Z, out var isFinite);
                if (!isFinite) skipped.Add($"navmesh {key} non-finite location");
                into.Add(new NavGlobalNavmeshInfo(
                    key.ToString(),
                    null,
                    null,
                    loc.X,
                    loc.Y,
                    loc.Z,
                    Keys(info.Edges),
                    Keys(info.PreferredEdges),
                    info.Doors.Where(d => d.Door != null).Select(d => d.Door!.Value.ToString()).ToArray()));
            }
        }
        catch (RadicleException ex) { skipped.Add($"NavmeshInfos: {ex.Message}"); }
    }

    public static (float X, float Y, float Z) NormalizeLocation(float x, float y, float z, out bool isFinite)
    {
        isFinite = float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z);
        return isFinite ? (x, y, z) : (float.NaN, float.NaN, float.NaN);
    }

    private static void ReadPaths(
        RadicleEnvironment env, Record navi, List<IReadOnlyList<string>> into, List<string> skipped)
    {
        try
        {
            foreach (var path in env.NavmeshPaths(navi).Paths)
                if (Keys(path) is { Length: > 1 } keys) into.Add(keys);
        }
        catch (RadicleException ex) { skipped.Add($"NavmeshPaths: {ex.Message}"); }
    }

    private static string[] Keys(IEnumerable<RadicleKey?> keys) =>
        keys.Where(static k => k != null).Select(static k => k!.Value.ToString()).ToArray();

    private static IReadOnlyList<NavGlobalCellInfo> ReadCells(
        RadicleEnvironment env, List<NavGlobalNavmeshInfo> infos, List<string> skipped)
    {
        var byCell = new Dictionary<string, NavGlobalCellInfo>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < infos.Count; i++)
            infos[i] = AttachContainer(env, infos[i], byCell, skipped);
        return byCell.Values.ToArray();
    }

    private static NavGlobalNavmeshInfo AttachContainer(
        RadicleEnvironment env, NavGlobalNavmeshInfo info, Dictionary<string, NavGlobalCellInfo> into, List<string> skipped)
    {
        if (string.IsNullOrWhiteSpace(info.Navmesh) || !ParseKey(info.Navmesh, out var key)) return info;
        try
        {
            if (env.Winner(key) is not { } rec) return info;
            var container = env.Container(rec);
            var cellKey = container.Cell?.ToString();
            if (string.IsNullOrWhiteSpace(cellKey)) return info;
            var worldspace = container.Worldspace?.ToString();
            var located = info with { Cell = cellKey, Worldspace = worldspace };
            if (into.TryGetValue(cellKey, out var prior))
            {
                if (prior.Worldspace is null && worldspace is not null)
                    into[cellKey] = prior with { Worldspace = worldspace };
                return located;
            }
            var (gridX, gridY) = ReadGrid(env, cellKey, skipped);
            into[cellKey] = new NavGlobalCellInfo(cellKey, worldspace, gridX, gridY, [], []);
            return located;
        }
        catch (RadicleException ex)
        {
            skipped.Add($"navmesh container {info.Navmesh}: {ex.Message}");
            return info;
        }
    }

    private static (int? X, int? Y) ReadGrid(RadicleEnvironment env, string cellKey, List<string> skipped)
    {
        if (!ParseKey(cellKey, out var key)) return (null, null);
        try
        {
            return env.Winner(key) is { } rec && env.Cell(rec).Grid is { } point
                ? (point.X, point.Y)
                : (null, null);
        }
        catch (RadicleException ex)
        {
            skipped.Add($"cell {cellKey} grid: {ex.Message}");
            return (null, null);
        }
    }

    private static bool ParseKey(string? text, out RadicleKey key)
    {
        key = default;
        if (string.IsNullOrWhiteSpace(text) || !RecordKey.TryParse(text.Trim(), out var plugin, out var local)) return false;
        key = new RadicleKey(plugin, local);
        return true;
    }
}
