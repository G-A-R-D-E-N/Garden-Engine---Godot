namespace OpenCommonwealth.Services.Audio;

public static class SurfaceGrid
{
    public const int Vertices = 33;
    public const double CellSize = 4096.0;
    public const double VertexSpacing = CellSize / (Vertices - 1);

    public readonly record struct Spot(int GridX, int GridY, double Col, double Row);

    public static Spot Locate(double fo4X, double fo4Y)
    {
        int gx = (int)Math.Floor(fo4X / CellSize), gy = (int)Math.Floor(fo4Y / CellSize);
        return new Spot(gx, gy, (fo4X - gx * CellSize) / VertexSpacing, (fo4Y - gy * CellSize) / VertexSpacing);
    }

    public static int Nearest(Spot spot) =>
        Math.Clamp((int)Math.Round(spot.Row), 0, Vertices - 1) * Vertices + Math.Clamp((int)Math.Round(spot.Col), 0, Vertices - 1);

    public static double HeightAt(ReadOnlySpan<float> heights, Spot spot)
    {
        double col = Math.Clamp(spot.Col, 0, Vertices - 1), row = Math.Clamp(spot.Row, 0, Vertices - 1);
        int c0 = Math.Min((int)col, Vertices - 2), r0 = Math.Min((int)row, Vertices - 2);
        double tc = col - c0, tr = row - r0;
        double low = heights[r0 * Vertices + c0] * (1 - tc) + heights[r0 * Vertices + c0 + 1] * tc;
        double high = heights[(r0 + 1) * Vertices + c0] * (1 - tc) + heights[(r0 + 1) * Vertices + c0 + 1] * tc;
        return low * (1 - tr) + high * tr;
    }

    public static bool OnGround(double pointY, double groundY, double tolerance) => Math.Abs(pointY - groundY) <= tolerance;
}
