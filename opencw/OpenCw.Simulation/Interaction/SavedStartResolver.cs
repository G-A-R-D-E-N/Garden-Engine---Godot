using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Interaction;

public sealed record SavedStart(string? World, PlacementLocation? Door, string? Failure);

public static class SavedStartResolver
{
    public static SavedStart Resolve(string? savedCell, string? savedWorld,
        Func<string, IReadOnlyList<string>> linkedDoors, Func<string, PlacementLocation?> placementOf)
    {
        if (savedCell is null)
            return string.IsNullOrWhiteSpace(savedWorld)
                ? new SavedStart(null, null, "the save records no worldspace for the player")
                : new SavedStart(savedWorld, null, null);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { savedCell };
        var cells = new Queue<string>();
        cells.Enqueue(savedCell);
        while (cells.TryDequeue(out var cell))
            foreach (var door in linkedDoors(cell))
            {
                if (placementOf(door) is not { } at) continue;
                if (at.IsInterior == false && at.WorldspaceKey is { } world) return new SavedStart(world, at, null);
                if (at.CellKey is { } next && seen.Add(next)) cells.Enqueue(next);
            }

        return new SavedStart(null, null, $"the save is in interior cell {savedCell}, which no load door connects to a worldspace");
    }
}
