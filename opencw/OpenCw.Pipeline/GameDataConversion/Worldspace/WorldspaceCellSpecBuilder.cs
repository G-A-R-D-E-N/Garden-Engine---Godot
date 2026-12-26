using Godot;
using OpenCommonwealth.Services.GameDataConversion.Cells;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record WorldspaceSpecRequest
{
    public required Func<string, PlacedCell> ReadCell { get; init; }
    public required CellBuildOptions Options { get; init; }
    public required IReadOnlyList<WorldExteriorCell> Cells { get; init; }
    // Every cell of the world; a partial run still draws all of its full-LOD objects.
    public IReadOnlyList<WorldExteriorCell> AllCells { get; init; } = [];
    public bool Partial { get; init; }
    public bool SkipPlacedWater { get; init; }
}

public sealed record WorldspaceSpecs(
    IReadOnlyList<WorldBakerBatchCellSpec> Cells,
    IReadOnlyList<WorldBakerBatchCellSpec> Persistent,
    WorldBakerBatchCellSpec? FullLod,
    CellHoles Holes);

public static class WorldspaceCellSpecBuilder
{
    public const string DefaultMeshesDirRes = "user://garden/cache";
    public const string FullLodStem = "fulllod";

    private const int ProgressEvery = 256;

    public static WorldspaceSpecs Build(IWorldspaceRecordDoorway doorway, WorldspaceHeaderInfo info, WorldspaceSpecRequest request)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(request);
        var run = new Run(info, request);
        var cells = new List<WorldBakerBatchCellSpec>(request.Cells.Count);
        foreach (var exterior in request.Cells)
        {
            var cell = run.Read(exterior.FormKey.ToString());
            var near = run.LeaveOutFullLod(cell);
            var shifted = Shift(near, exterior.Grid.X * WorldGrid.CellSizeFo4, exterior.Grid.Y * WorldGrid.CellSizeFo4);
            cells.Add(run.Emit(cell with { References = shifted }, (exterior.FormKey.ToString(), WorldspaceRecordSelector.CellStem(exterior.Grid), "Cell")));
            if (cells.Count % ProgressEvery == 0) request.Options.OnProgress?.Invoke($"cells read {cells.Count}/{request.Cells.Count}");
        }
        run.GatherUnselectedFullLod(doorway);
        var persistent = run.Persistent(doorway);
        return new WorldspaceSpecs(cells, persistent, run.FullLod(), run.Holes);
    }

    // Teleport targets stay world positions and spline ends are already relative.
    private static List<PlacedRef> Shift(IEnumerable<PlacedRef> refs, float originX, float originY) =>
        refs.Select(r => r with { Position = new Vec3(r.Position.X - originX, r.Position.Y - originY, r.Position.Z) }).ToList();

    private sealed class Run(WorldspaceHeaderInfo info, WorldspaceSpecRequest request)
    {
        private readonly List<PlacedRef> _fullLod = [];
        private readonly Dictionary<string, PlacedLayer> _fullLodLayers = new(StringComparer.OrdinalIgnoreCase);
        private PlacedCell? _fullLodCell;

        public CellHoles Holes { get; } = new();

        public PlacedCell Read(string cellId)
        {
            var cell = request.ReadCell(cellId);
            if (cell.Error != null) throw new InvalidOperationException($"Could not read cell {cellId}: {cell.Error}");
            return cell with
            {
                Interior = false, Lighting = null,
                WorldspaceFormKey = info.FormKey.ToString(), WorldspaceEditorId = info.EditorId,
            };
        }

        public List<PlacedRef> LeaveOutFullLod(PlacedCell cell)
        {
            var near = new List<PlacedRef>(cell.References.Count);
            int before = _fullLod.Count;
            foreach (var r in cell.References)
            {
                if (r.LodProxy || WorldRefRule.IsCard(r.ModelPath, r.LayerEditorId)) continue;
                if (request.SkipPlacedWater && r.WaterType != null) continue;
                (FullLodLayer.Includes(r.Flags, r.BaseType, r.ModelPath) ? _fullLod : near).Add(r);
            }
            if (_fullLod.Count > before)
            {
                _fullLodCell ??= cell;
                foreach (var layer in cell.Layers) _fullLodLayers.TryAdd(layer.FormKey, layer);
            }
            return near;
        }

        public void GatherUnselectedFullLod(IWorldspaceRecordDoorway doorway)
        {
            var selected = request.Cells.Select(c => c.FormKey).ToHashSet();
            foreach (var exterior in request.AllCells)
                if (!selected.Contains(exterior.FormKey)
                    && doorway.ReadCellChildren(exterior.FormKey).Any(row => !row.Deleted && (row.RecordFlags & FullLodLayer.Flag) != 0))
                    LeaveOutFullLod(Read(exterior.FormKey.ToString()));
        }

        // Persistent (top cell) references belong to no grid cell; the streamer loads them as 4x4-cell scenes.
        public IReadOnlyList<WorldBakerBatchCellSpec> Persistent(IWorldspaceRecordDoorway doorway)
        {
            if (doorway.TopCellKey(info.FormKey) is not { } topKey) return [];
            var top = Read(topKey.ToString());
            Holes.Undecodable += top.UndecodableCount;
            var cleanTop = top with { UndecodableCount = 0 };
            var wanted = request.Partial
                ? request.Cells.Select(c => WorldGrid.ToBucket(new Vector2I(c.Grid.X, c.Grid.Y))).ToHashSet()
                : null;
            var buckets = new SortedDictionary<(int X, int Y), List<PlacedRef>>();
            foreach (var r in LeaveOutFullLod(top))
            {
                var bucket = WorldGrid.BucketOfFo4Position(r.Position.X, r.Position.Y);
                if (wanted != null && !wanted.Contains(bucket)) continue;
                if (!buckets.TryGetValue((bucket.X, bucket.Y), out var refs)) buckets[(bucket.X, bucket.Y)] = refs = [];
                refs.Add(r);
            }
            return buckets.Select(entry =>
            {
                var (x, y) = WorldGrid.BucketOriginFo4(new Vector2I(entry.Key.X, entry.Key.Y));
                string stem = WorldspaceRecordSelector.PersistentStem(new WorldCellCoord(entry.Key.X, entry.Key.Y));
                return Emit(cleanTop with { References = Shift(entry.Value, x, y) }, ("", stem, "Persistent"));
            }).ToArray();
        }

        public WorldBakerBatchCellSpec? FullLod() =>
            _fullLodCell == null
                ? null
                : Emit(_fullLodCell with { References = _fullLod, Layers = _fullLodLayers.Values.ToArray(), UndecodableCount = 0 },
                    ("", FullLodStem, "FullLod"));

        public WorldBakerBatchCellSpec Emit(PlacedCell cell, (string FormKey, string Stem, string RootName) scene)
        {
            var holes = new CellHoles { Undecodable = cell.UndecodableCount };
            var emitter = new CellSpecEmitter(cell, scene.FormKey, scene.Stem, request.Options);
            emitter.EmitAll(holes);
            var spec = emitter.BuildSpec(scene.RootName, holes);
            Holes.Add(holes);
            return new WorldBakerBatchCellSpec
            {
                Stem = spec.Stem,
                RootName = spec.RootName,
                RootRawLines = spec.RootRawLines,
                ExtResources = (spec.ExtResources ?? []).Select(e => new WorldBakerExtResourceSpec { Type = e.Type, Path = e.Path, Id = e.Id }).ToArray(),
                SubResources = (spec.SubResources ?? []).Select(s => s.RawBlock ?? "").ToArray(),
                ExtraSections = spec.ExtraSections ?? [],
            };
        }
    }
}
