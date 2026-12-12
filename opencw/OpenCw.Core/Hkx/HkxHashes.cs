using System;
using System.Security.Cryptography;
using System.Text;

namespace OpenCommonwealth.Core.Hkx;

internal static class HkxHashes
{
    public static string Of(ReadOnlySpan<byte> bytes, int hexBytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes)[..hexBytes]);

    public static string OfText(string text, int hexBytes) => Of(Encoding.UTF8.GetBytes(text), hexBytes);
}
