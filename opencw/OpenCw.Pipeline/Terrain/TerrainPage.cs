namespace OpenCommonwealth.Services.Terrain;

public sealed class TerrainPage
{
    private const int PV = TerrainLodConstants.PageVerts;
    private const int A = TerrainLodConstants.Apron;
    private const int Q = TerrainLodConstants.PatchQuads;

    public TerrainNodeId Id { get; }
    public float[] Heights { get; }

    public TerrainPage(TerrainNodeId id, float[] heights)
    {
        if (heights.Length != PV * PV)
            throw new ArgumentException($"expected {PV * PV} heights, got {heights.Length}", nameof(heights));
        Id = id;
        Heights = heights;
    }

    public float HeightAt(int col, int row) => Heights[(row + A) * PV + col + A];

    public float SampleBilinear(double u, double v)
    {
        int c0 = Math.Clamp((int)Math.Floor(u), 0, Q - 1);
        int r0 = Math.Clamp((int)Math.Floor(v), 0, Q - 1);
        float tu = (float)(u - c0), tv = (float)(v - r0);
        float h00 = HeightAt(c0, r0), h10 = HeightAt(c0 + 1, r0);
        float h01 = HeightAt(c0, r0 + 1), h11 = HeightAt(c0 + 1, r0 + 1);
        float south = (1f - tu) * h00 + tu * h10;
        float north = (1f - tu) * h01 + tu * h11;
        return (1f - tv) * south + tv * north;
    }
}

public sealed record TerrainNodeRecord(
    TerrainNodeId Id,
    float MinHeight,
    float MaxHeight,
    float GeometricError,
    string ContentHash);

public static class TerrainSurfaceClass
{
    public const int LayerSlots = 8;

    public const float DefaultAngle = 22f;

    public const float MaxAngle = 45f;

    public const float AngleSteps = 5f;

    public static byte EncodeAngle(float degrees) => (byte)MathF.Round(Math.Clamp(degrees, 0f, MaxAngle) * AngleSteps);

    public static float DecodeAngle(byte encoded) => encoded / AngleSteps;

    private static readonly (float Angle, string[] Words)[] Classes =
    {
        (0f, new[] { "water", "metal", "concrete", "asphalt", "tarmac" }),
        (15f, new[] { "gravel", "pebble", "rubble", "scree", "cobble" }),
        (12f, new[] { "mud", "wet", "damp", "swamp", "marsh", "puddle", "bog" }),
        (0f, new[] { "rock", "stone", "cliff", "slate", "brick" }),
    };

    public static float MacroRoughnessAngle(string? texturePath)
    {
        if (string.IsNullOrWhiteSpace(texturePath)) return DefaultAngle;
        string path = texturePath.Replace('\\', '/').ToLowerInvariant();
        foreach (var (angle, words) in Classes)
            foreach (string word in words)
                if (path.Contains(word, StringComparison.Ordinal)) return angle;
        return DefaultAngle;
    }

    public static float[] LayerAngles(IReadOnlyList<string?> slotTextures)
    {
        var angles = new float[LayerSlots];
        for (int slot = 0; slot < angles.Length && slot < slotTextures.Count; slot++)
            angles[slot] = string.IsNullOrWhiteSpace(slotTextures[slot]) ? 0f : MacroRoughnessAngle(slotTextures[slot]);
        return angles;
    }
}
