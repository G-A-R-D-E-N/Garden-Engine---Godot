using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OpenCommonwealth.Services.AssetLibrary;

public sealed record AssetIndexResult(List<(string Path, string Category)> Items, string? Error);

public static class AssetIndexScanner
{
    private static readonly EnumerationOptions ScanOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
    };

    public static AssetIndexResult Scan(string absRoot, Func<string, string> localize)
    {
        var items = new List<(string Path, string Category)>();
        try
        {
            foreach (string abs in Directory.EnumerateFiles(absRoot, "*", ScanOptions))
            {
                if (InStagingFolder(absRoot, abs))
                {
                    continue;
                }
                string ext = Path.GetExtension(abs).TrimStart('.').ToLowerInvariant();
                if (!AssetKinds.IsBrowsable(ext))
                {
                    continue;
                }
                string type = AssetKinds.ProbesType(ext) ? ReadType(abs, ext) : "";
                items.Add((localize(abs), AssetKinds.CategoryFor(type, ext)));
            }
        }
        catch (Exception ex)
        {
            return new AssetIndexResult(items, ex.Message);
        }
        return new AssetIndexResult(items, null);
    }

    private static bool InStagingFolder(string absRoot, string abs)
    {
        ReadOnlySpan<char> rel = Path.GetRelativePath(absRoot, abs).AsSpan();
        int segStart = 0;
        for (int i = 0; i < rel.Length; i++)
        {
            char c = rel[i];
            if (c != Path.DirectorySeparatorChar && c != Path.AltDirectorySeparatorChar) continue;
            if (rel.Slice(segStart, i - segStart).StartsWith(AssetImportCopy.StagingPrefix, StringComparison.Ordinal))
            {
                return true;
            }
            segStart = i + 1;
        }
        return false;
    }

    public static string ReadType(string absPath, string ext)
    {
        string fallback = ext == "scn" ? "PackedScene" : "Resource";
        try
        {
            if (ext == "tscn")
            {
                return "PackedScene";
            }
            if (ext == "tres")
            {
                return ReadTresType(absPath);
            }
            return ReadBinaryResourceType(absPath, fallback);
        }
        catch
        {
            return fallback;
        }
    }

    private static string ReadTresType(string absPath)
    {
        using var reader = new StreamReader(absPath);
        string line = reader.ReadLine() ?? "";
        int idx = line.IndexOf("type=\"", StringComparison.Ordinal);
        if (idx >= 0)
        {
            int start = idx + 6;
            int end = line.IndexOf('"', start);
            if (end > start)
            {
                return line.Substring(start, end - start);
            }
        }
        return "Resource";
    }

    private static string ReadBinaryResourceType(string absPath, string fallback)
    {
        using var fs = File.OpenRead(absPath);
        if (fs.Length < 32)
        {
            return fallback;
        }
        Span<byte> header = stackalloc byte[28];
        fs.ReadExactly(header);
        if (header[0] != 'R' || header[1] != 'S' || header[2] != 'R' || header[3] != 'C')
        {
            return fallback;
        }
        if (BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4)) != 0)
        {
            return fallback;
        }
        uint len = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(24, 4));
        if (len == 0 || len > 256)
        {
            return fallback;
        }
        int toRead = (int)Math.Min(len, fs.Length - 28);
        Span<byte> typeBuf = stackalloc byte[toRead];
        fs.ReadExactly(typeBuf);
        string type = Encoding.UTF8.GetString(typeBuf).TrimEnd('\0');
        return string.IsNullOrEmpty(type) ? fallback : type;
    }
}
