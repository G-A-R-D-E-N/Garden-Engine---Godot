using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace OpenCommonwealth.Services;

public static class Sha256Hex
{
    private const int StackTextLimit = 256;

    public static string Of(ReadOnlySpan<byte> bytes, int hexBytes = 32)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes, digest);
        return Hex(digest, hexBytes);
    }

    public static string OfText(string text, int hexBytes = 32)
    {
        int maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
        if (maxBytes <= StackTextLimit)
        {
            Span<byte> buf = stackalloc byte[StackTextLimit];
            int written = Encoding.UTF8.GetBytes(text, buf);
            return Of(buf[..written], hexBytes);
        }
        byte[] rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            int written = Encoding.UTF8.GetBytes(text, rented);
            return Of(rented.AsSpan(0, written), hexBytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static string OfStream(Stream stream, int hexBytes = 32)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(stream, digest);
        return Hex(digest, hexBytes);
    }

    public static string Hex(ReadOnlySpan<byte> digest, int hexBytes = 32) => Convert.ToHexStringLower(digest[..hexBytes]);
}
