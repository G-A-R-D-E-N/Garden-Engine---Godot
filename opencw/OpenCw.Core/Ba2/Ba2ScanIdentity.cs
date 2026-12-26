using System;
using System.IO;
using System.Security.Cryptography;

namespace OpenCommonwealth.Core.Ba2;

public sealed record Ba2ScanIdentity(string ArchivePath, long Length, long LastWriteTicksUtc, string Digest)
{
    private const int SampleBytes = 64 * 1024;

    public static Ba2ScanIdentity? Of(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new Ba2ScanIdentity(info.FullName, info.Length, info.LastWriteTimeUtc.Ticks, Sample(info.FullName)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public bool Matches(string path)
    {
        var now = Of(path);
        if (now == null) return false;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(now.ArchivePath, ArchivePath, comparison) && now.Length == Length && now.LastWriteTicksUtc == LastWriteTicksUtc
            && string.Equals(now.Digest, Digest, StringComparison.Ordinal);
    }

    private static string Sample(string path)
    {
#pragma warning disable GRD004 // cache-key fingerprint of the archive bytes, no parsing
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
#pragma warning restore GRD004
        long length = stream.Length;
        int head = (int)Math.Min(length, SampleBytes);
        int tail = (int)Math.Min(length - head, SampleBytes);
        var buffer = new byte[head + tail];
        stream.ReadExactly(buffer, 0, head);
        if (tail > 0)
        {
            stream.Seek(length - tail, SeekOrigin.Begin);
            stream.ReadExactly(buffer, head, tail);
        }
        return Convert.ToHexString(SHA256.HashData(buffer));
    }
}
