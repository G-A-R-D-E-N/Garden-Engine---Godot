using System;
using System.Buffers.Binary;
using System.Text;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Protocol;

public sealed class PacketWriter
{
    private const double TwoPi = Math.PI * 2.0;
    private const double HalfPi = Math.PI * 0.5;
    private const double DefaultCellScale = 1000.0;

    private byte[] _buffer;
    private int _position;

    public PacketWriter(int initialCapacity = 256)
    {
        if (initialCapacity < 16)
        {
            initialCapacity = 16;
        }
        _buffer = new byte[initialCapacity];
        _position = 0;
    }

    public int Length => _position;

    public int Capacity => _buffer.Length;

    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _position);

    public ReadOnlyMemory<byte> WrittenMemory => _buffer.AsMemory(0, _position);

    public void Reset() => _position = 0;

    public void Clear()
    {
        Array.Clear(_buffer, 0, _position);
        _position = 0;
    }

    public byte[] ToArray()
    {
        var result = new byte[_position];
        Buffer.BlockCopy(_buffer, 0, result, 0, _position);
        return result;
    }

    public void CopyTo(Span<byte> destination) => WrittenSpan.CopyTo(destination);

    public void WriteByte(byte value)
    {
        EnsureCapacity(1);
        _buffer[_position++] = value;
    }

    public void WriteBool(bool value) => WriteByte(value ? (byte)1 : (byte)0);

    public void WriteInt16(short value)
    {
        EnsureCapacity(2);
        BinaryPrimitives.WriteInt16LittleEndian(_buffer.AsSpan(_position, 2), value);
        _position += 2;
    }

    public void WriteUInt16(ushort value)
    {
        EnsureCapacity(2);
        BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(_position, 2), value);
        _position += 2;
    }

    public void WriteInt32(int value)
    {
        EnsureCapacity(4);
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_position, 4), value);
        _position += 4;
    }

    public void WriteUInt32(uint value)
    {
        EnsureCapacity(4);
        BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(_position, 4), value);
        _position += 4;
    }

    public void WriteInt64(long value)
    {
        EnsureCapacity(8);
        BinaryPrimitives.WriteInt64LittleEndian(_buffer.AsSpan(_position, 8), value);
        _position += 8;
    }

    public void WriteUInt64(ulong value)
    {
        EnsureCapacity(8);
        BinaryPrimitives.WriteUInt64LittleEndian(_buffer.AsSpan(_position, 8), value);
        _position += 8;
    }

    public void WriteSingle(float value)
    {
        EnsureCapacity(4);
        BinaryPrimitives.WriteSingleLittleEndian(_buffer.AsSpan(_position, 4), value);
        _position += 4;
    }

    public void WriteDouble(double value)
    {
        EnsureCapacity(8);
        BinaryPrimitives.WriteDoubleLittleEndian(_buffer.AsSpan(_position, 8), value);
        _position += 8;
    }

    public void WriteVarUInt32(uint value)
    {
        EnsureCapacity(5);
        while (value >= 0x80u)
        {
            _buffer[_position++] = (byte)((value & 0x7Fu) | 0x80u);
            value >>= 7;
        }
        _buffer[_position++] = (byte)value;
    }

    public void WriteVarInt32(int value)
    {
        var zigzag = unchecked((uint)((value << 1) ^ (value >> 31)));
        WriteVarUInt32(zigzag);
    }

    public void WriteVarUInt64(ulong value)
    {
        EnsureCapacity(10);
        while (value >= 0x80UL)
        {
            _buffer[_position++] = (byte)((value & 0x7FUL) | 0x80UL);
            value >>= 7;
        }
        _buffer[_position++] = (byte)value;
    }

    public void WriteVarInt64(long value)
    {
        var zigzag = unchecked((ulong)((value << 1) ^ (value >> 63)));
        WriteVarUInt64(zigzag);
    }

    public void WriteString(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            WriteVarUInt32(0u);
            return;
        }
        var byteCount = Encoding.UTF8.GetByteCount(value);
        WriteVarUInt32(checked((uint)byteCount));
        EnsureCapacity(byteCount);
        Encoding.UTF8.GetBytes(value.AsSpan(), _buffer.AsSpan(_position, byteCount));
        _position += byteCount;
    }

    public void WriteOptionalString(string? value)
    {
        if (value is null)
        {
            WriteBool(false);
            return;
        }
        WriteBool(true);
        WriteString(value);
    }

    public void WriteBytes(ReadOnlySpan<byte> data)
    {
        WriteVarUInt32(checked((uint)data.Length));
        if (data.Length == 0)
        {
            return;
        }
        EnsureCapacity(data.Length);
        data.CopyTo(_buffer.AsSpan(_position, data.Length));
        _position += data.Length;
    }

    public void WriteRawBytes(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
        {
            return;
        }
        EnsureCapacity(data.Length);
        data.CopyTo(_buffer.AsSpan(_position, data.Length));
        _position += data.Length;
    }

    public void WriteVector3(EngineVector3 value)
    {
        WriteDouble(value.X);
        WriteDouble(value.Y);
        WriteDouble(value.Z);
    }

    public void WriteCellRelativeVector3(EngineVector3 position, EngineVector3 cellOrigin, double scale = DefaultCellScale)
    {
        var effectiveScale = scale > 0.0 && double.IsFinite(scale) ? scale : DefaultCellScale;
        var qx = ClampToInt32(Math.Round((position.X - cellOrigin.X) * effectiveScale));
        var qy = ClampToInt32(Math.Round((position.Y - cellOrigin.Y) * effectiveScale));
        var qz = ClampToInt32(Math.Round((position.Z - cellOrigin.Z) * effectiveScale));
        WriteVarInt32(qx);
        WriteVarInt32(qy);
        WriteVarInt32(qz);
    }

    public void WriteTransform(EngineTransform transform)
    {
        WriteVector3(transform.Origin);
        WriteVector3(transform.BasisX);
        WriteVector3(transform.BasisY);
        WriteVector3(transform.BasisZ);
    }

    public void WriteQuantizedYaw(double radians)
    {
        if (!double.IsFinite(radians))
        {
            radians = 0.0;
        }
        var wrapped = radians % TwoPi;
        if (wrapped < 0.0)
        {
            wrapped += TwoPi;
        }
        var scaled = Math.Round((wrapped / TwoPi) * 65535.0);
        var quantized = (ushort)Math.Clamp(scaled, 0.0, 65535.0);
        WriteUInt16(quantized);
    }

    public void WriteQuantizedPitch(double radians)
    {
        if (!double.IsFinite(radians))
        {
            radians = 0.0;
        }
        var clamped = Math.Clamp(radians, -HalfPi, HalfPi);
        var normalized = (clamped + HalfPi) / Math.PI;
        var quantized = (ushort)Math.Clamp(Math.Round(normalized * 65535.0), 0.0, 65535.0);
        WriteUInt16(quantized);
    }

    public void WriteQuantizedUnitFloat(float value)
    {
        if (!float.IsFinite(value))
        {
            value = 0.0f;
        }
        var clamped = Math.Clamp(value, 0.0f, 1.0f);
        var quantized = (ushort)Math.Clamp(Math.Round(clamped * 65535.0f), 0.0, 65535.0);
        WriteUInt16(quantized);
    }

    private static int ClampToInt32(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0;
        }
        if (value <= int.MinValue)
        {
            return int.MinValue;
        }
        if (value >= int.MaxValue)
        {
            return int.MaxValue;
        }
        return (int)value;
    }

    private void EnsureCapacity(int additionalBytes)
    {
        var required = checked(_position + additionalBytes);
        if (required <= _buffer.Length)
        {
            return;
        }
        var newLength = _buffer.Length * 2;
        while (newLength < required)
        {
            newLength = checked(newLength * 2);
        }
        var resized = new byte[newLength];
        Buffer.BlockCopy(_buffer, 0, resized, 0, _position);
        _buffer = resized;
    }
}
