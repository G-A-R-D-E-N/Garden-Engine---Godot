namespace OpenCommonwealth.Services.Terrain.Horizon;

public sealed class HorizonRing
{
    public const int Level = 4;
    public const int Stride = 1 << Level;
    public const int Channels = 4;

    private const int Q = TerrainLodConstants.PatchQuads;
    public const int PointsPerCell = Q / Stride;

    public int MinCellX { get; }
    public int MinCellY { get; }
    public int WidthCells { get; }
    public int HeightCells { get; }
    public int PointsX => WidthCells * PointsPerCell + 1;
    public int PointsY => HeightCells * PointsPerCell + 1;

    public float[] Heights { get; }
    public float[] Colours { get; }

    public HorizonRing(int minCellX, int minCellY, int widthCells, int heightCells, float[] heights, float[] colours)
    {
        if (widthCells <= 0 || heightCells <= 0) throw new ArgumentException("a ring needs at least one cell");
        MinCellX = minCellX;
        MinCellY = minCellY;
        WidthCells = widthCells;
        HeightCells = heightCells;
        if (heights.Length != PointsX * PointsY)
            throw new ArgumentException($"expected {PointsX * PointsY} heights, got {heights.Length}", nameof(heights));
        if (colours.Length != PointsX * PointsY * Channels)
            throw new ArgumentException($"expected {PointsX * PointsY * Channels} colour values, got {colours.Length}", nameof(colours));
        Heights = heights;
        Colours = colours;
    }

    public long I0 => (long)MinCellX * Q;
    public long J0 => (long)MinCellY * Q;

    public bool Covers(long i, long j) =>
        i >= I0 && j >= J0 && i <= I0 + (long)WidthCells * Q && j <= J0 + (long)HeightCells * Q;

    public bool CoversCells(int x0, int y0, int size) =>
        x0 < MinCellX + WidthCells && x0 + size > MinCellX && y0 < MinCellY + HeightCells && y0 + size > MinCellY;

    public float Sample(long i, long j) => Bilinear(Heights, 1, 0, i, j);

    public void SampleColour(long i, long j, Span<float> rgba)
    {
        for (int c = 0; c < Channels; c++) rgba[c] = Bilinear(Colours, Channels, c, i, j);
    }

    public float Bilinear(float[] values, int channels, int channel, long i, long j)
    {
        if (values.Length != PointsX * PointsY * channels) throw new ArgumentException("the values do not fit the ring", nameof(values));
        double u = Math.Clamp((i - I0) / (double)Stride, 0, PointsX - 1);
        double v = Math.Clamp((j - J0) / (double)Stride, 0, PointsY - 1);
        int x0 = Math.Min((int)u, PointsX - 2), y0 = Math.Min((int)v, PointsY - 2);
        double fx = u - x0, fy = v - y0;
        int a = y0 * PointsX + x0;
        double At(int p) => values[p * channels + channel];
        double south = At(a) * (1 - fx) + At(a + 1) * fx;
        double north = At(a + PointsX) * (1 - fx) + At(a + PointsX + 1) * fx;
        return (float)(south * (1 - fy) + north * fy);
    }
}
