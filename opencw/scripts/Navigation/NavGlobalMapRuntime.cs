using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Navigation;

namespace OpenCommonwealth;

internal static class NavGlobalMapGate
{
    public static bool IsCrossCellExit(string? fromNavmesh, string? toNavmesh) =>
        CrossCellExitPolicy.IsCrossCellExit(NavService.CachedGlobalMap(), fromNavmesh, toNavmesh);

    public static bool AllowsCrossCell(string? fromNavmesh, string? toNavmesh) =>
        CrossCellExitPolicy.AllowsCrossCell(NavService.CachedGlobalMap(), fromNavmesh, toNavmesh);

    public static bool HasCrossCellPortal(string? fromNavmesh, string? toNavmesh, string? door) =>
        NavService.CachedGlobalMap() is { IsComplete: true } map && map.HasCrossCellPortal(fromNavmesh, toNavmesh, door);
}

internal static class NavRadicleRuntime
{
    internal static Node3D? TryBuildCellNavmesh(Node3D cellRoot, string cellKey)
    {
        if (!GodotObject.IsInstanceValid(cellRoot) || BuildCellNavmesh(cellKey) is not { } nav) return null;
        cellRoot.AddChild(nav);
        return nav;
    }

    internal static Node3D? BuildCellNavmesh(string cellKey)
    {
        if (!PlayRecordAccess.HasRecords || string.IsNullOrWhiteSpace(cellKey)) return null;
        var ok = PlayRecordAccess.TryReadActiveRecords(
            records => RadicleNavWalk.ReadCellPayload(records, cellKey),
            out var built,
            ex => GD.PushWarning($"[Nav] {cellKey}: runtime NAVM build failed: {ex.Message}"));
        if (!ok || built is not { } data) return null;
        return NavmeshBuilder.Build(data.Meshes, data.OriginX, data.OriginY, out _, data.LargeForbiddenClass);
    }

    internal static string? ResolveDestinationCellKey(string? fromCellKey, Vector3 toPosition) =>
        PackageHostPort.OutdoorCellOverride?.Invoke(toPosition) is { Length: > 0 } outdoor
            ? outdoor
            : fromCellKey;
}
