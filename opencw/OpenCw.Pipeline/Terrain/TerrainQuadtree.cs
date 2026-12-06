namespace OpenCommonwealth.Services.Terrain;

public sealed class TerrainQuadtree
{
    public int OriginCellX { get; }
    public int OriginCellY { get; }
    public int WidthCells { get; }
    public int HeightCells { get; }
    public int RootLevel { get; }
    public IReadOnlyList<TerrainNodeId> Roots { get; }

    public bool Sparse { get; }

    private readonly Dictionary<TerrainNodeId, TerrainNodeRecord> _records;
    private readonly HashSet<TerrainNodeId> _detailCells = new();
    private readonly HashSet<TerrainNodeId> _baked;
    public IReadOnlyDictionary<TerrainNodeId, TerrainNodeRecord> Records => _records;

    public TerrainQuadtree(int originCellX, int originCellY, int widthCells, int heightCells, int rootLevel,
                           Dictionary<TerrainNodeId, TerrainNodeRecord> records, bool sparse = false)
    {
        if (widthCells <= 0 || heightCells <= 0) throw new ArgumentException("world must be at least one cell");
        OriginCellX = originCellX;
        OriginCellY = originCellY;
        WidthCells = widthCells;
        HeightCells = heightCells;
        RootLevel = rootLevel;
        Sparse = sparse;
        _records = records;
        _baked = sparse ? new HashSet<TerrainNodeId>(records.Keys) : new HashSet<TerrainNodeId>();

        var roots = new List<TerrainNodeId>();
        for (int y = 0; y < NodesAcross(heightCells, rootLevel); y++)
            for (int x = 0; x < NodesAcross(widthCells, rootLevel); x++)
            {
                var root = new TerrainNodeId(rootLevel, x, y);
                if (!sparse || records.ContainsKey(root)) roots.Add(root);
            }
        Roots = roots;
        CellBox = sparse ? FindCellBox(records) : (0, 0, widthCells - 1, heightCells - 1);
    }

    private static (int, int, int, int) FindCellBox(Dictionary<TerrainNodeId, TerrainNodeRecord> records)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        foreach (var id in records.Keys)
        {
            if (id.Level != 0) continue;
            minX = Math.Min(minX, id.X);
            minY = Math.Min(minY, id.Y);
            maxX = Math.Max(maxX, id.X);
            maxY = Math.Max(maxY, id.Y);
        }
        if (minX > maxX) throw new ArgumentException("a sparse tree needs at least one cell", nameof(records));
        return (minX, minY, maxX, maxY);
    }

    public static int NodesAcross(int cells, int level) => (cells + (1 << level) - 1) >> level;

    public bool Exists(TerrainNodeId id)
    {
        if (id.Level < 0)
            return _detailCells.Contains(id.Cell) && id.Level >= TerrainLodConstants.MinDetailLevel;
        return Covers(id) && (!Sparse || _baked.Contains(id));
    }

    public bool HasChildren(TerrainNodeId id)
    {
        if (id.Level <= 0) return Exists(id.Child(0));
        for (int q = 0; q < 4; q++)
            if (Exists(id.Child(q))) return true;
        return false;
    }

    public bool Covers(TerrainNodeId id)
    {
        var n = id.Level < 0 ? id.Cell : id;
        return n.Level <= RootLevel && n.X >= 0 && n.Y >= 0 && n.MinCellX < WidthCells && n.MinCellY < HeightCells;
    }

    public (int MinX, int MinY, int MaxX, int MaxY) CellBox { get; }

    public bool IsDetailCell(TerrainNodeId cell) => _detailCells.Contains(cell);

    public void AddDetailCell(TerrainNodeId cell, Func<TerrainNodeId, (float Min, float Max)> bounds)
    {
        if (cell.Level != 0 || !Exists(cell)) throw new ArgumentException($"{cell} is not a cell of this tree", nameof(cell));
        RemoveDetailCell(cell);
        _detailCells.Add(cell);
        foreach (var id in DetailNodes(cell))
        {
            var (min, max) = bounds(id);
            _records[id] = new TerrainNodeRecord(id, min, max, 0f, "");
        }
    }

    public void RemoveDetailCell(TerrainNodeId cell)
    {
        if (!_detailCells.Remove(cell)) return;
        foreach (var id in DetailNodes(cell)) _records.Remove(id);
    }

    private static IEnumerable<TerrainNodeId> DetailNodes(TerrainNodeId cell)
    {
        for (int level = -1; level >= TerrainLodConstants.MinDetailLevel; level--)
        {
            int n = 1 << -level;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    yield return new TerrainNodeId(level, (cell.X << -level) + x, (cell.Y << -level) + y);
        }
    }

    public (double X, double Y) NodeOriginFo4(TerrainNodeId id)
    {
        var (i, j) = NodeOriginSample(id);
        return (i * TerrainLodConstants.SampleSpacingFo4, j * TerrainLodConstants.SampleSpacingFo4);
    }

    public static double NodeSizeFo4(TerrainNodeId id) => id.SizeSamples * TerrainLodConstants.SampleSpacingFo4;

    public static double VertexSpacingFo4(TerrainNodeId id) => id.Stride * TerrainLodConstants.SampleSpacingFo4;

    public (long I, long J) NodeOriginSample(TerrainNodeId id) =>
        ((long)OriginCellX * TerrainLodConstants.PatchQuads + id.OriginSampleX,
         (long)OriginCellY * TerrainLodConstants.PatchQuads + id.OriginSampleY);

    public Aabb NodeBounds(TerrainNodeId id)
    {
        var (x, y) = NodeOriginFo4(id);
        double s = NodeSizeFo4(id);
        var r = _records[id];
        return new Aabb(new Vec3d(x, y, r.MinHeight), new Vec3d(x + s, y + s, r.MaxHeight));
    }
}
