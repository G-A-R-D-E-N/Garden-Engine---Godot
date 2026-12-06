namespace OpenCommonwealth.Services.Terrain;

public readonly record struct TerrainFarSurface(float Roughness, float F0, float Ao, float DiffuseRoughness)
{
    public const int Channels = 4;
    public const int F0Channel = 1;
    public const float CoatF0 = 0.02f;
    public const float CoatRoughness = 0.05f;

    public static readonly TerrainFarSurface Default = new(0.9f, 0.04f, 1f, 0.6f);

    public static TerrainFarSurface Of(float roughness, float f0, float ao, float diffuseRoughness, float coat)
    {
        coat = Math.Clamp(coat, 0f, 1f);
        roughness += (CoatRoughness - roughness) * coat;
        f0 = 1f - (1f - f0) * (1f - coat * CoatF0);
        return new TerrainFarSurface(roughness, f0, ao, diffuseRoughness);
    }

    public static byte Pack(int channel, float value)
    {
        float unit = Math.Clamp(value, 0f, 1f);
        return (byte)MathF.Round((channel == F0Channel ? MathF.Sqrt(unit) : unit) * 255f);
    }

    public static float Unpack(int channel, byte value)
    {
        float unit = value / 255f;
        return channel == F0Channel ? unit * unit : unit;
    }

    public void Write(Span<byte> rgba)
    {
        rgba[0] = Pack(0, Roughness);
        rgba[1] = Pack(F0Channel, F0);
        rgba[2] = Pack(2, Ao);
        rgba[3] = Pack(3, DiffuseRoughness);
    }
}
