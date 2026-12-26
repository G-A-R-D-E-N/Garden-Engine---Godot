using System;
using System.Buffers.Binary;

namespace OpenCommonwealth.Services.Compression;

public enum PlanarBcnFormat : byte
{
    Bc4 = 4,
    Bc5 = 5,
    Bc7 = 7,
}

public static class PlanarBcnCodec
{
    private const byte Bc7LayoutRawU64 = 0;
    private const byte Bc7LayoutMode6Delta = 1;

    public static byte[] Split(ReadOnlySpan<byte> interleaved, PlanarBcnFormat format)
    {
        return format switch
        {
            PlanarBcnFormat.Bc4 => SplitBc4(interleaved),
            PlanarBcnFormat.Bc5 => SplitBc5(interleaved),
            PlanarBcnFormat.Bc7 => SplitBc7(interleaved),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported planar BCn format."),
        };
    }

    public static byte[] Join(ReadOnlySpan<byte> planar, PlanarBcnFormat format)
    {
        return format switch
        {
            PlanarBcnFormat.Bc4 => JoinBc4(planar),
            PlanarBcnFormat.Bc5 => JoinBc5(planar),
            PlanarBcnFormat.Bc7 => JoinBc7(planar),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported planar BCn format."),
        };
    }

    public static byte[] SplitBc4(ReadOnlySpan<byte> bcn)
    {
        if ((bcn.Length & 7) != 0)
            throw new ArgumentException("BC4 payload length must be a multiple of 8 bytes.", nameof(bcn));

        int blockCount = bcn.Length >> 3;
        byte[] dst = new byte[bcn.Length];
        if (blockCount == 0)
            return dst;

        byte prev0 = 0;
        byte prev1 = 0;
        int selBase = blockCount * 2;
        for (int i = 0; i < blockCount; i++)
        {
            int srcOff = i << 3;
            byte e0 = bcn[srcOff];
            byte e1 = bcn[srcOff + 1];
            dst[i] = unchecked((byte)(e0 - prev0));
            dst[blockCount + i] = unchecked((byte)(e1 - prev1));
            prev0 = e0;
            prev1 = e1;
            bcn.Slice(srcOff + 2, 6).CopyTo(dst.AsSpan(selBase + i * 6, 6));
        }

        return dst;
    }

    public static byte[] JoinBc4(ReadOnlySpan<byte> planar)
    {
        if ((planar.Length & 7) != 0)
            throw new ArgumentException("Planar BC4 payload length must be a multiple of 8 bytes.", nameof(planar));

        int blockCount = planar.Length >> 3;
        byte[] dst = new byte[planar.Length];
        if (blockCount == 0)
            return dst;

        byte prev0 = 0;
        byte prev1 = 0;
        int selBase = blockCount * 2;
        for (int i = 0; i < blockCount; i++)
        {
            prev0 = unchecked((byte)(prev0 + planar[i]));
            prev1 = unchecked((byte)(prev1 + planar[blockCount + i]));
            int dstOff = i << 3;
            dst[dstOff] = prev0;
            dst[dstOff + 1] = prev1;
            planar.Slice(selBase + i * 6, 6).CopyTo(dst.AsSpan(dstOff + 2, 6));
        }

        return dst;
    }

    public static byte[] SplitBc5(ReadOnlySpan<byte> bcn)
    {
        if ((bcn.Length & 15) != 0)
            throw new ArgumentException("BC5 payload length must be a multiple of 16 bytes.", nameof(bcn));

        int blockCount = bcn.Length >> 4;
        byte[] dst = new byte[bcn.Length];
        if (blockCount == 0)
            return dst;

        byte pr0 = 0;
        byte pr1 = 0;
        byte pg0 = 0;
        byte pg1 = 0;
        int rSelBase = blockCount * 4;
        int gSelBase = blockCount * 10;
        for (int i = 0; i < blockCount; i++)
        {
            int srcOff = i << 4;
            byte r0 = bcn[srcOff];
            byte r1 = bcn[srcOff + 1];
            byte g0 = bcn[srcOff + 8];
            byte g1 = bcn[srcOff + 9];

            dst[i] = unchecked((byte)(r0 - pr0));
            dst[blockCount + i] = unchecked((byte)(r1 - pr1));
            dst[blockCount * 2 + i] = unchecked((byte)(g0 - pg0));
            dst[blockCount * 3 + i] = unchecked((byte)(g1 - pg1));
            pr0 = r0;
            pr1 = r1;
            pg0 = g0;
            pg1 = g1;

            bcn.Slice(srcOff + 2, 6).CopyTo(dst.AsSpan(rSelBase + i * 6, 6));
            bcn.Slice(srcOff + 10, 6).CopyTo(dst.AsSpan(gSelBase + i * 6, 6));
        }

        return dst;
    }

    public static byte[] JoinBc5(ReadOnlySpan<byte> planar)
    {
        if ((planar.Length & 15) != 0)
            throw new ArgumentException("Planar BC5 payload length must be a multiple of 16 bytes.", nameof(planar));

        int blockCount = planar.Length >> 4;
        byte[] dst = new byte[planar.Length];
        if (blockCount == 0)
            return dst;

        byte pr0 = 0;
        byte pr1 = 0;
        byte pg0 = 0;
        byte pg1 = 0;
        int rSelBase = blockCount * 4;
        int gSelBase = blockCount * 10;
        for (int i = 0; i < blockCount; i++)
        {
            pr0 = unchecked((byte)(pr0 + planar[i]));
            pr1 = unchecked((byte)(pr1 + planar[blockCount + i]));
            pg0 = unchecked((byte)(pg0 + planar[blockCount * 2 + i]));
            pg1 = unchecked((byte)(pg1 + planar[blockCount * 3 + i]));

            int dstOff = i << 4;
            dst[dstOff] = pr0;
            dst[dstOff + 1] = pr1;
            dst[dstOff + 8] = pg0;
            dst[dstOff + 9] = pg1;
            planar.Slice(rSelBase + i * 6, 6).CopyTo(dst.AsSpan(dstOff + 2, 6));
            planar.Slice(gSelBase + i * 6, 6).CopyTo(dst.AsSpan(dstOff + 10, 6));
        }

        return dst;
    }

    public static byte[] SplitBc7(ReadOnlySpan<byte> bcn)
    {
        if ((bcn.Length & 15) != 0)
            throw new ArgumentException("BC7 payload length must be a multiple of 16 bytes.", nameof(bcn));

        int blockCount = bcn.Length >> 4;
        bool allMode6 = blockCount > 0;
        for (int i = 0; i < blockCount; i++)
        {
            if ((bcn[i << 4] & 0x7F) != 0x40)
            {
                allMode6 = false;
                break;
            }
        }

        byte[] dst = new byte[bcn.Length + 1];
        dst[0] = allMode6 ? Bc7LayoutMode6Delta : Bc7LayoutRawU64;
        if (blockCount == 0)
            return dst;

        int selBase = 1 + (blockCount << 3);
        if (!allMode6)
        {
            for (int i = 0; i < blockCount; i++)
            {
                int srcOff = i << 4;
                bcn.Slice(srcOff, 8).CopyTo(dst.AsSpan(1 + (i << 3), 8));
                bcn.Slice(srcOff + 8, 8).CopyTo(dst.AsSpan(selBase + (i << 3), 8));
            }

            return dst;
        }

        Span<byte> prev = stackalloc byte[8];
        for (int i = 0; i < blockCount; i++)
        {
            int srcOff = i << 4;
            ulong lo = BinaryPrimitives.ReadUInt64LittleEndian(bcn.Slice(srcOff, 8));
            byte p0 = (byte)((lo >> 63) & 1UL);
            byte c0 = (byte)(((lo >> 7) & 0x7FUL) | ((ulong)p0 << 7));
            byte c1 = (byte)((lo >> 14) & 0x7FUL);
            byte c2 = (byte)((lo >> 21) & 0x7FUL);
            byte c3 = (byte)((lo >> 28) & 0x7FUL);
            byte c4 = (byte)((lo >> 35) & 0x7FUL);
            byte c5 = (byte)((lo >> 42) & 0x7FUL);
            byte c6 = (byte)((lo >> 49) & 0x7FUL);
            byte c7 = (byte)((lo >> 56) & 0x7FUL);

            dst[1 + i] = unchecked((byte)(c0 - prev[0]));
            prev[0] = c0;
            dst[1 + blockCount + i] = unchecked((byte)(c1 - prev[1]));
            prev[1] = c1;
            dst[1 + blockCount * 2 + i] = unchecked((byte)(c2 - prev[2]));
            prev[2] = c2;
            dst[1 + blockCount * 3 + i] = unchecked((byte)(c3 - prev[3]));
            prev[3] = c3;
            dst[1 + blockCount * 4 + i] = unchecked((byte)(c4 - prev[4]));
            prev[4] = c4;
            dst[1 + blockCount * 5 + i] = unchecked((byte)(c5 - prev[5]));
            prev[5] = c5;
            dst[1 + blockCount * 6 + i] = unchecked((byte)(c6 - prev[6]));
            prev[6] = c6;
            dst[1 + blockCount * 7 + i] = unchecked((byte)(c7 - prev[7]));
            prev[7] = c7;

            bcn.Slice(srcOff + 8, 8).CopyTo(dst.AsSpan(selBase + (i << 3), 8));
        }

        return dst;
    }

    public static byte[] JoinBc7(ReadOnlySpan<byte> planar)
    {
        if (planar.Length == 0 || ((planar.Length - 1) & 15) != 0)
            throw new ArgumentException("Planar BC7 payload must have a 1-byte layout tag followed by 16-byte blocks.", nameof(planar));

        byte layout = planar[0];
        if (layout != Bc7LayoutRawU64 && layout != Bc7LayoutMode6Delta)
            throw new ArgumentException($"Unsupported planar BC7 layout tag {layout}.", nameof(planar));

        int blockCount = (planar.Length - 1) >> 4;
        byte[] dst = new byte[blockCount << 4];
        if (blockCount == 0)
            return dst;

        int selBase = 1 + (blockCount << 3);
        if (layout == Bc7LayoutRawU64)
        {
            for (int i = 0; i < blockCount; i++)
            {
                int dstOff = i << 4;
                planar.Slice(1 + (i << 3), 8).CopyTo(dst.AsSpan(dstOff, 8));
                planar.Slice(selBase + (i << 3), 8).CopyTo(dst.AsSpan(dstOff + 8, 8));
            }

            return dst;
        }

        Span<byte> prev = stackalloc byte[8];
        for (int i = 0; i < blockCount; i++)
        {
            byte c0 = prev[0] = unchecked((byte)(prev[0] + planar[1 + i]));
            byte c1 = prev[1] = unchecked((byte)(prev[1] + planar[1 + blockCount + i]));
            byte c2 = prev[2] = unchecked((byte)(prev[2] + planar[1 + blockCount * 2 + i]));
            byte c3 = prev[3] = unchecked((byte)(prev[3] + planar[1 + blockCount * 3 + i]));
            byte c4 = prev[4] = unchecked((byte)(prev[4] + planar[1 + blockCount * 4 + i]));
            byte c5 = prev[5] = unchecked((byte)(prev[5] + planar[1 + blockCount * 5 + i]));
            byte c6 = prev[6] = unchecked((byte)(prev[6] + planar[1 + blockCount * 6 + i]));
            byte c7 = prev[7] = unchecked((byte)(prev[7] + planar[1 + blockCount * 7 + i]));

            ulong lo = 0x40UL
                | ((ulong)(c0 & 0x7F) << 7)
                | ((ulong)(c1 & 0x7F) << 14)
                | ((ulong)(c2 & 0x7F) << 21)
                | ((ulong)(c3 & 0x7F) << 28)
                | ((ulong)(c4 & 0x7F) << 35)
                | ((ulong)(c5 & 0x7F) << 42)
                | ((ulong)(c6 & 0x7F) << 49)
                | ((ulong)(c7 & 0x7F) << 56)
                | ((ulong)((c0 >> 7) & 1) << 63);

            int dstOff = i << 4;
            BinaryPrimitives.WriteUInt64LittleEndian(dst.AsSpan(dstOff, 8), lo);
            planar.Slice(selBase + (i << 3), 8).CopyTo(dst.AsSpan(dstOff + 8, 8));
        }

        return dst;
    }
}
