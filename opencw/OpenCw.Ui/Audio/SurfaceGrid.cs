namespace OpenCommonwealth.Services.Audio;

public static class SurfaceGrid
{
    public const int Vertices = 33;
    public const double CellSize = 4096.0;
    public const double VertexSpacing = CellSize / (Vertices - 1);

    public readonly record struct Spot(int GridX, int GridY, double Col, double Row);

    public static Spot Locate(double fo4X, double fo4Y)
    {
        if (!double.IsFinite(fo4X) || !double.IsFinite(fo4Y))
            return new Spot(int.MinValue, int.MinValue, 0.0, 0.0);
        double rawGx = Math.Floor(fo4X / CellSize), rawGy = Math.Floor(fo4Y / CellSize);
        if (rawGx < int.MinValue || rawGx > int.MaxValue || rawGy < int.MinValue || rawGy > int.MaxValue)
            return new Spot(int.MinValue, int.MinValue, 0.0, 0.0);
        int gx = (int)rawGx, gy = (int)rawGy;
        return new Spot(gx, gy, (fo4X - gx * CellSize) / VertexSpacing, (fo4Y - gy * CellSize) / VertexSpacing);
    }

    public static int Nearest(Spot spot)
    {
        double row = double.IsFinite(spot.Row) ? Math.Clamp(spot.Row, 0, Vertices - 1) : 0;
        double col = double.IsFinite(spot.Col) ? Math.Clamp(spot.Col, 0, Vertices - 1) : 0;
        return (int)Math.Round(row) * Vertices + (int)Math.Round(col);
    }

    public static double HeightAt(ReadOnlySpan<float> heights, Spot spot)
    {
        double col = double.IsFinite(spot.Col) ? Math.Clamp(spot.Col, 0, Vertices - 1) : 0;
        double row = double.IsFinite(spot.Row) ? Math.Clamp(spot.Row, 0, Vertices - 1) : 0;
        int c0 = Math.Clamp((int)col, 0, Vertices - 2), r0 = Math.Clamp((int)row, 0, Vertices - 2);
        double tc = col - c0, tr = row - r0;
        double low = heights[r0 * Vertices + c0] * (1 - tc) + heights[r0 * Vertices + c0 + 1] * tc;
        double high = heights[(r0 + 1) * Vertices + c0] * (1 - tc) + heights[(r0 + 1) * Vertices + c0 + 1] * tc;
        return low * (1 - tr) + high * tr;
    }

    public static bool OnGround(double pointY, double groundY, double tolerance) => Math.Abs(pointY - groundY) <= tolerance;
}
