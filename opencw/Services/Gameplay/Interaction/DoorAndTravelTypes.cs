namespace OpenCommonwealth.Services.Interaction;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Placement;

public enum DoorAction { Teleport, Open, Close, Unlock, Lockpick, Refuse }

public sealed record DoorDestination(string DoorKey, string? CellKey);

public readonly record struct DoorOutcome(DoorAction Action, DoorDestination? Destination = null, float? LandingDistance = null, RandomLanding? Landing = null, bool? OpenStateChanged = null);

public enum TravelKind { Refuse, EnterInterior, ReturnToExterior }

public readonly record struct TravelStep(TravelKind Kind, string? CellKey = null, string? ScenePath = null, string? ManifestPath = null);

public sealed class InteriorSceneMap
{
    private readonly Dictionary<string, string> _scenes = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _scenes.Count;

    public static InteriorSceneMap Scan(string dir, Func<string, string>? localize = null)
    {
        if (!Directory.Exists(dir)) return new InteriorSceneMap();
        return FromCells(Directory.GetFiles(dir, "*.tscn")
            .Where(file => !CompiledCellFormat.IsWorkFile(file))
            .Select(file => CompiledCellFormat.ReadCompiledCell(file) with { Path = localize?.Invoke(file) ?? file }));
    }

    public static InteriorSceneMap FromCells(IEnumerable<CompiledCellFormat.CompiledCell> cells)
    {
        var map = new InteriorSceneMap();
        foreach (var cell in cells)
        {
            if (string.IsNullOrEmpty(cell.WorldspaceFormKey) && cell.CellFormKey is { Length: > 0 } key && !CompiledCellFormat.IsStale(cell) && !map._scenes.ContainsKey(Normalize(key)))
                map.Add(key, cell.Path);
        }
        return map;
    }

    public void Add(string cellKey, string scenePath) => _scenes[Normalize(cellKey)] = scenePath;

    private static string Normalize(string key)
    {
        var colon = key.IndexOf(':');
        return colon > 0 && uint.TryParse(key.AsSpan(0, colon), System.Globalization.NumberStyles.HexNumber, null, out var id) ? $"{id:X8}{key[colon..]}" : key;
    }

    public bool TryGet(string? cellKey, out string scenePath)
    {
        scenePath = "";
        return cellKey != null && _scenes.TryGetValue(Normalize(cellKey), out scenePath!);
    }
}

public sealed record RandomDoorCandidate(string RefKey, string? CellKey, string? BaseKey, IReadOnlyList<string> BaseRandomList, byte BaseFlags, uint FormFlags, bool HasTeleport,
    Vec3? Position = null, Vec3? Rotation = null);

public readonly record struct RandomTeleportTarget(int Index, RandomDoorCandidate Door);

public readonly record struct RandomLanding(Vec3 Position, Vec3 Rotation);

public readonly record struct RandomLink(string DoorKey, string? CellKey, float Distance, RandomLanding? Landing = null);

public static class RandomTeleportRule
{
    public const byte AutomaticFlag = 0x02;
    public const uint ExcludedFormFlags = (1u << 5) | (1u << 11) | (1u << 23);
    public const float DefaultDistance = 150f;
    public const float AutomaticDistance = 450f;

    public static float Distance(byte baseFlags) => (baseFlags & AutomaticFlag) != 0 ? AutomaticDistance : DefaultDistance;

    public static RandomLanding? LandingAt(RandomDoorCandidate door) =>
        door.Position is { } position && door.Rotation is { } rotation ? Landing(position, rotation, Distance(door.BaseFlags)) : null;

    public static RandomLanding Landing(Vec3 position, Vec3 rotation, float distance)
    {
        var rows = PlacementTransform.Rows(rotation.X, rotation.Y, rotation.Z, 1f);
        double forwardX = -rows[2], forwardY = rows[8];
        var length = Math.Sqrt(forwardX * forwardX + forwardY * forwardY);
        if (length < 1e-6) (forwardX, forwardY, length) = (0, 1, 1);
        var scale = distance / length;
        return new(new Vec3(position.X - (float)(forwardX * scale), position.Y - (float)(forwardY * scale), position.Z),
            new Vec3(rotation.X, rotation.Y, rotation.Z + MathF.PI));
    }

    public static bool Eligible(RandomDoorCandidate door, string space) =>
        (door.FormFlags & ExcludedFormFlags) == 0 && !door.HasTeleport && door.BaseRandomList.Contains(space, StringComparer.OrdinalIgnoreCase);

    public static RandomTeleportTarget? Pick(IReadOnlyList<string> list, string? space, int? lastIndex,
        Func<string, IReadOnlyList<RandomDoorCandidate>> candidates, Func<int, int> next)
    {
        if (space is null || list.Count == 0) return null;
        var visited = new bool[list.Count];
        for (var tried = 0; tried < list.Count; tried++)
        {
            var index = Math.Clamp(next(list.Count), 0, list.Count - 1);
            for (var draws = 1; visited[index]; draws++)
                index = draws < list.Count * 4 ? Math.Clamp(next(list.Count), 0, list.Count - 1) : Array.IndexOf(visited, false);
            visited[index] = true;
            var eligible = new List<RandomDoorCandidate>();
            foreach (var door in candidates(list[index]))
                if (Eligible(door, space)) eligible.Add(door);
            if (eligible.Count == 0 || index == lastIndex) continue;
            return new RandomTeleportTarget(index, eligible[Math.Clamp(next(eligible.Count), 0, eligible.Count - 1)]);
        }
        return null;
    }
}
