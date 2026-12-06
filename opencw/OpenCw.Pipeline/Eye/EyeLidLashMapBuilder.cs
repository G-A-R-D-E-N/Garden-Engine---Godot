namespace OpenCommonwealth.Services.Eye;

public static class EyeLidLashMapBuilder
{
    public const int DefaultSize = 128;
    private const float IrisCenterU = 0.50f;
    private const float IrisCenterV = 0.75f;
    private const float IrisRadiusUv = 0.148f;

    public static byte[] BuildRgba8(int size = DefaultSize)
    {
        int dim = Math.Clamp(size, 32, 512);
        var pixels = new byte[dim * dim * 4];

        for (int y = 0; y < dim; y++)
        {
            float v = (y + 0.5f) / dim;
            float dv = v - IrisCenterV;
            float upperCoord = -dv / IrisRadiusUv;

            for (int x = 0; x < dim; x++)
            {
                float u = (x + 0.5f) / dim;
                float du = u - IrisCenterU;
                float xNorm = du / (IrisRadiusUv * 1.95f);

                float lidArch = 0.68f - 0.34f * xNorm * xNorm;
                float cornerFade = 1f - Smoothstep(0.68f, 1.05f, MathF.Abs(xNorm));

                float lashPhase = xNorm * 21f + 0.35f * MathF.Sin(xNorm * 7.3f);
                float primaryFringe = 0.5f + 0.5f * MathF.Cos(lashPhase * MathF.PI);
                float secondaryFringe = 0.5f + 0.5f * MathF.Cos((lashPhase * 2.13f + 0.9f) * MathF.PI);
                float strandProfile = MathF.Pow(primaryFringe, 2.2f) * 0.72f + MathF.Pow(secondaryFringe, 3.0f) * 0.28f;

                float lashLength = (0.34f + 0.14f * MathF.Max(xNorm, 0f)) * (0.65f + 0.35f * strandProfile);
                float distBelowLid = lidArch - upperCoord;
                float inUpperBand = Smoothstep(lidArch - lashLength, lidArch + 0.08f, upperCoord);
                float softPenumbra = 1f - Smoothstep(0.0f, lashLength, MathF.Max(distBelowLid, 0f));

                float lashShadow = inUpperBand * (0.35f + 0.65f * strandProfile * softPenumbra) * cornerFade;
                float upperCrease = Smoothstep(lidArch - 0.06f, lidArch + 0.45f, upperCoord) * cornerFade;
                float lowerRim = Smoothstep(0.72f, 1.15f, -upperCoord) * cornerFade;

                float g = Math.Clamp(lashShadow * 0.85f + upperCrease * 0.25f, 0f, 1f);
                float r = Math.Clamp(upperCrease, 0f, 1f);
                float b = Math.Clamp(lowerRim * 0.5f, 0f, 1f);

                int idx = (y * dim + x) * 4;
                pixels[idx] = ToByte(r);
                pixels[idx + 1] = ToByte(g);
                pixels[idx + 2] = ToByte(b);
                pixels[idx + 3] = 255;
            }
        }

        return pixels;
    }

    private static float Smoothstep(float edge0, float edge1, float x)
    {
        if (MathF.Abs(edge1 - edge0) < 1e-6f) return x >= edge1 ? 1f : 0f;
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
}
