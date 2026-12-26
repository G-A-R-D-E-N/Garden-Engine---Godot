using System;
using System.Numerics;

namespace OpenCommonwealth.Services.Terrain;

public enum LodTextureFormat { Bc1 = 1, Bc3 = 3 }

public static partial class LodTextureDds
{
    public readonly record struct Info(int Width, int Height, int Mips, LodTextureFormat Format, int DataOffset);

    public static int BlockBytes(LodTextureFormat format) => format == LodTextureFormat.Bc1 ? 8 : 16;

    public static int MipBytes(int width, int height, int mip, LodTextureFormat format)
    {
        int w = Math.Max(1, width >> mip), h = Math.Max(1, height >> mip);
        return ((w + 3) / 4) * ((h + 3) / 4) * BlockBytes(format);
    }

    public static int ChainBytes(int width, int height, int mips, LodTextureFormat format)
    {
        int total = 0;
        for (int m = 0; m < mips; m++) total += MipBytes(width, height, m, format);
        return total;
    }

    public static int FullMipCount(int width, int height) => BitOperations.Log2((uint)Math.Max(width, height)) + 1;
}
