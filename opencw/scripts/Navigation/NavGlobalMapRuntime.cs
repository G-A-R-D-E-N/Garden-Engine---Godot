using Godot;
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
