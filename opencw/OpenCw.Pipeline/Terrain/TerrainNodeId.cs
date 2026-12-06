namespace OpenCommonwealth.Services.Terrain;

public readonly record struct TerrainNodeId(int Level, int X, int Y)
{
    public int SizeCells => 1 << Level;
    public int MinCellX => X << Level;
    public int MinCellY => Y << Level;

    public int SampleStride => 1 << Level;

    public double Stride => Level >= 0 ? 1 << Level : 1.0 / (1 << -Level);

    public int SizeSamples => Level >= 0 ? TerrainLodConstants.PatchQuads << Level : TerrainLodConstants.PatchQuads >> -Level;

    public long OriginSampleX => (long)X * SizeSamples;
    public long OriginSampleY => (long)Y * SizeSamples;

    public TerrainNodeId Cell => Level >= 0 ? this : new(0, X >> -Level, Y >> -Level);

    public TerrainNodeId Parent => new(Level + 1, X >> 1, Y >> 1);

    public TerrainNodeId Child(int quadrant) =>
        new(Level - 1, (X << 1) | (quadrant & 1), (Y << 1) | ((quadrant >> 1) & 1));

    public TerrainNodeId Offset(int dx, int dy) => new(Level, X + dx, Y + dy);

    public bool Contains(TerrainNodeId other)
    {
        if (other.Level > Level) return false;
        int shift = Level - other.Level;
        return (other.X >> shift) == X && (other.Y >> shift) == Y;
    }

    public override string ToString() => $"L{Level}_{X}_{Y}";
}
