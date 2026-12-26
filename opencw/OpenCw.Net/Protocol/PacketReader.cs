using System;
using System.Buffers.Binary;
using System.Text;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Protocol;

public ref struct PacketReader
{
    public const int DefaultMaxStringBytes = 65536;
    public const int DefaultMaxByteArrayLength = 1048576;

    private const double TwoPi = Math.PI * 2.0;
    private const double HalfPi = Math.PI * 0.5;
    private const double DefaultCellScale = 1000.0;

    private readonly ReadOnlySpan<byte> _buffer;
    private int _position;

    public PacketReader(ReadOnlySpan<byte> buffer)
    {
        _buffer = buffer;
        _position = 0;
    }

    public PacketReader(byte[]? buffer)
    {
        _buffer = buffer is null ? ReadOnlySpan<byte>.Empty : buffer.AsSpan();
        _position = 0;
    }

    public int Position => _position;

    public int Length => _buffer.Length;

    public int Remaining => _buffer.Length - _position;

    public bool IsEnd => _position >= _buffer.Length;

    public bool TryReadByte(out byte value)
    {
        if (Remaining < 1)
        {
            value = 0;
            return false;
        }
        value = _buffer[_position++];
        return true;
    }

    public bool TryReadBool(out bool value)
    {
        if (!TryReadByte(out var raw))
        {
            value = false;
            return false;
        }
        if (raw > 1)
        {
            value = false;
            return false;
        }
        value = raw == 1;
        return true;
    }

    public bool TryReadInt16(out short value)
    {
        if (Remaining < 2)
        {
            value = 0;
            return false;
        }
        value = BinaryPrimitives.ReadInt16LittleEndian(_buffer.Slice(_position, 2));
        _position += 2;
        return true;
    }

    public bool TryReadUInt16(out ushort value)
    {
        if (Remaining < 2)
        {
            value = 0;
            return false;
        }
        value = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.Slice(_position, 2));
        _position += 2;
        return true;
    }

    public bool TryReadInt32(out int value)
    {
        if (Remaining < 4)
        {
            value = 0;
            return false;
        }
        value = BinaryPrimitives.ReadInt32LittleEndian(_buffer.Slice(_position, 4));
        _position += 4;
        return true;
    }

    public bool TryReadUInt32(out uint value)
    {
        if (Remaining < 4)
        {
            value = 0;
            return false;
        }
        value = BinaryPrimitives.ReadUInt32LittleEndian(_buffer.Slice(_position, 4));
        _position += 4;
        return true;
    }

    public bool TryReadInt64(out long value)
    {
        if (Remaining < 8)
        {
            value = 0;
            return false;
        }
        value = BinaryPrimitives.ReadInt64LittleEndian(_buffer.Slice(_position, 8));
        _position += 8;
        return true;
    }

    public bool TryReadUInt64(out ulong value)
    {
        if (Remaining < 8)
        {
            value = 0;
            return false;
        }
        value = BinaryPrimitives.ReadUInt64LittleEndian(_buffer.Slice(_position, 8));
        _position += 8;
        return true;
    }

    public bool TryReadSingle(out float value)
    {
        if (Remaining < 4)
        {
            value = 0.0f;
            return false;
        }
        value = BinaryPrimitives.ReadSingleLittleEndian(_buffer.Slice(_position, 4));
        _position += 4;
        return true;
    }

    public bool TryReadDouble(out double value)
    {
        if (Remaining < 8)
        {
            value = 0.0;
            return false;
        }
        value = BinaryPrimitives.ReadDoubleLittleEndian(_buffer.Slice(_position, 8));
        _position += 8;
        return true;
    }

    public bool TryReadVarUInt32(out uint value)
    {
        value = 0u;
        var shift = 0;
        for (var i = 0; i < 5; i++)
        {
            if (Remaining < 1)
            {
                value = 0u;
                return false;
            }
            var b = _buffer[_position++];
            if (i == 4 && (b & 0xF0) != 0)
            {
                value = 0u;
                return false;
            }
            value |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return true;
            }
            shift += 7;
        }
        value = 0u;
        return false;
    }

    public bool TryReadVarInt32(out int value)
    {
        if (!TryReadVarUInt32(out var zigzag))
        {
            value = 0;
            return false;
        }
        value = unchecked((int)((zigzag >> 1) ^ (uint)-(int)(zigzag & 1u)));
        return true;
    }

    public bool TryReadVarUInt64(out ulong value)
    {
        value = 0UL;
        var shift = 0;
        for (var i = 0; i < 10; i++)
        {
            if (Remaining < 1)
            {
                value = 0UL;
                return false;
            }
            var b = _buffer[_position++];
            if (i == 9 && (b & 0xFE) != 0)
            {
                value = 0UL;
                return false;
            }
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return true;
            }
            shift += 7;
        }
        value = 0UL;
        return false;
    }

    public bool TryReadVarInt64(out long value)
    {
        if (!TryReadVarUInt64(out var zigzag))
        {
            value = 0L;
            return false;
        }
        value = unchecked((long)((zigzag >> 1) ^ (ulong)-(long)(zigzag & 1UL)));
        return true;
    }

    public bool TryReadString(out string value, int maxBytes = DefaultMaxStringBytes)
    {
        value = string.Empty;
        if (!TryReadVarUInt32(out var lengthU32))
        {
            return false;
        }
        if (lengthU32 == 0u)
        {
            return true;
        }
        var limit = maxBytes > 0 ? maxBytes : DefaultMaxStringBytes;
        if (lengthU32 > (uint)limit || lengthU32 > (uint)Remaining)
        {
            return false;
        }
        var length = (int)lengthU32;
        value = Encoding.UTF8.GetString(_buffer.Slice(_position, length));
        _position += length;
        return true;
    }

    public bool TryReadOptionalString(out string? value, int maxBytes = DefaultMaxStringBytes)
    {
        value = null;
        if (!TryReadBool(out var hasValue))
        {
            return false;
        }
        if (!hasValue)
        {
            return true;
        }
        if (!TryReadString(out var text, maxBytes))
        {
            return false;
        }
        value = text;
        return true;
    }

    public bool TryReadBytes(out byte[] value, int maxBytes = DefaultMaxByteArrayLength)
    {
        value = Array.Empty<byte>();
        if (!TryReadVarUInt32(out var lengthU32))
        {
            return false;
        }
        if (lengthU32 == 0u)
        {
            return true;
        }
        var limit = maxBytes > 0 ? maxBytes : DefaultMaxByteArrayLength;
        if (lengthU32 > (uint)limit || lengthU32 > (uint)Remaining)
        {
            return false;
        }
        var length = (int)lengthU32;
        value = _buffer.Slice(_position, length).ToArray();
        _position += length;
        return true;
    }

    public bool TryReadSlice(int length, out ReadOnlySpan<byte> slice)
    {
        if (length < 0 || length > Remaining)
        {
            slice = ReadOnlySpan<byte>.Empty;
            return false;
        }
        slice = _buffer.Slice(_position, length);
        _position += length;
        return true;
    }

    public bool TryReadVector3(out EngineVector3 value)
    {
        if (!TryReadDouble(out var x) || !TryReadDouble(out var y) || !TryReadDouble(out var z))
        {
            value = EngineVector3.Zero;
            return false;
        }
        value = new EngineVector3(x, y, z);
        return true;
    }

    public bool TryReadCellRelativeVector3(EngineVector3 cellOrigin, out EngineVector3 value, double scale = DefaultCellScale)
    {
        if (!TryReadVarInt32(out var qx) || !TryReadVarInt32(out var qy) || !TryReadVarInt32(out var qz))
        {
            value = EngineVector3.Zero;
            return false;
        }
        var effectiveScale = scale > 0.0 && double.IsFinite(scale) ? scale : DefaultCellScale;
        var invScale = 1.0 / effectiveScale;
        value = new EngineVector3(
            cellOrigin.X + (qx * invScale),
            cellOrigin.Y + (qy * invScale),
            cellOrigin.Z + (qz * invScale));
        return true;
    }

    public bool TryReadTransform(out EngineTransform value)
    {
        if (!TryReadVector3(out var origin) ||
            !TryReadVector3(out var basisX) ||
            !TryReadVector3(out var basisY) ||
            !TryReadVector3(out var basisZ))
        {
            value = EngineTransform.Identity;
            return false;
        }
        value = new EngineTransform(origin, basisX, basisY, basisZ);
        return true;
    }

    public bool TryReadQuantizedYaw(out double radians)
    {
        if (!TryReadUInt16(out var quantized))
        {
            radians = 0.0;
            return false;
        }
        radians = (quantized / 65535.0) * TwoPi;
        return true;
    }

    public bool TryReadQuantizedPitch(out double radians)
    {
        if (!TryReadUInt16(out var quantized))
        {
            radians = 0.0;
            return false;
        }
        radians = ((quantized / 65535.0) * Math.PI) - HalfPi;
        return true;
    }

    public bool TryReadQuantizedUnitFloat(out float value)
    {
        if (!TryReadUInt16(out var quantized))
        {
            value = 0.0f;
            return false;
        }
        value = quantized / 65535.0f;
        return true;
    }
}
