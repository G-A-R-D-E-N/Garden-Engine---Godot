using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Terrain;
using FormKey = Radicle.Interop.FormKey;
using RadicleRecord = Radicle.Interop.Record;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record WorldspaceTerrainLodSources(
    ITerrainRecordDoorway Records,
    IGardenBakerWorldClient Client,
    string? EditorId,
    IReadOnlyList<WorldExteriorCell> Cells);

public static class WorldspaceTerrainLodBuilder
{
    public static string Bake(WorldHeightfield world, string wsDirAbs, bool force, Action<string>? log = null,
        WorldspaceTerrainLodSources? sources = null, bool replacePartial = false)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentException.ThrowIfNullOrWhiteSpace(wsDirAbs);
        var say = log ?? Console.WriteLine;
        try
        {
            if (!replacePartial && WouldWriteFallbackStore(world, wsDirAbs))
                return $"{world.RepairSkipped ?? $"{world.Unread.Count} LAND cells could not be read"}; there is no previous terrain LOD to keep, " +
                       $"so none was written. Pass {TerrainLodPartial.ReplaceFlag} to bake it anyway";
            var (complete, colourProblem) = sources == null || world.CellCount == 0
                ? (TerrainLodStoreBake.BakeLodStore(null, new(world, wsDirAbs, say) { Force = force, ReplacePartial = replacePartial }), "")
                : BakeWithSources(world, wsDirAbs, (force, replacePartial), say, sources);
            if (complete)
            {
                string gap = world.RepairSkipped is { } skipped ? $"{skipped}; the terrain LOD was baked with unrepaired heights" : colourProblem;
                if (gap.Length == 0 || !replacePartial) return gap;
                say($"  terrain LOD: {gap}; kept because {TerrainLodPartial.ReplaceFlag} was passed.");
                world.PartialAccepted = gap;
                return "";
            }
            return world.CellCount == 0
                ? $"none of the {world.Unread.Count} LAND cells could be read; nothing baked, the previous terrain LOD is kept"
                : $"{world.Unread.Count} LAND cells could not be read and are flat in the terrain LOD";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or Radicle.Interop.RadicleException)
        {
            return ex.Message;
        }
    }

    public static string EnsureStoreDir(string storeDir)
    {
        Directory.CreateDirectory(storeDir);
        string gdignore = Path.Combine(storeDir, ".gdignore");
        if (!File.Exists(gdignore))
            File.WriteAllText(gdignore, "");
        return storeDir;
    }

    private static bool WouldWriteFallbackStore(WorldHeightfield world, string wsDirAbs)
    {
        if (world.CellCount == 0 || (world.Unread.Count == 0 && world.RepairSkipped == null)) return false;
        string dir = Path.Combine(wsDirAbs, TerrainLodConstants.DirName);
        return TerrainLodStore.TryReadIndex(dir, out _) is not { } stored
            || TerrainLodStore.Problem(dir, stored.Header, stored.Nodes.Count) != null;
    }

    private static (bool Complete, string ColourProblem) BakeWithSources(WorldHeightfield world, string wsDirAbs, (bool Force, bool ReplacePartial) options,
        Action<string> log, WorldspaceTerrainLodSources sources)
    {
        var records = sources.Records;
        var lands = Lands(records, sources.Cells).ToList();
        var native = new TerrainLodClientNative(sources.Client);
        var colours = TerrainLandColours.ReadColours(records, lands, native, wsDirAbs, options.Force, log);
        var loadOrder = records.LoadOrder;
        var lodTextures = TerrainLodStoreBake.FindLodTextures(sources.EditorId,
            sourced => TerrainLodStoreBake.FindStaleLodCells(records, lands, loadOrder, sourced, log), log);
        bool complete = TerrainLodStoreBake.BakeLodStore(native, new(world, wsDirAbs, log)
        {
            Force = options.Force, ReplacePartial = options.ReplacePartial, Colours = colours, LodTextures = lodTextures,
        });
        return (complete, colours is not { CellCount: > 0 } ? "the LAND colours could not be read; the terrain LOD has no colour pages"
            : colours.Unread > 0 ? $"the LAND colours of {colours.Unread} cells could not be read; the terrain LOD colour pages are incomplete"
            : "");
    }

    private static IEnumerable<(int X, int Y, FormKey Cell, RadicleRecord Land)> Lands(ITerrainRecordDoorway records,
        IReadOnlyList<WorldExteriorCell> cells)
    {
        foreach (var cell in cells)
            if (records.CellLandscape(cell.FormKey) is { } land)
                yield return (cell.Grid.X, cell.Grid.Y, cell.FormKey, land);
    }
}
