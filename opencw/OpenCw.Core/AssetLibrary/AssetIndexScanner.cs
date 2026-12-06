using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OpenCommonwealth.Services.AssetLibrary;

public sealed record AssetIndexResult(List<(string Path, string Category)> Items, string? Error);

public static class AssetIndexScanner
{
    public static AssetIndexResult Scan(string absRoot, Func<string, string> localize)
    {
        var items = new List<(string Path, string Category)>();
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
            foreach (string abs in Directory.EnumerateFiles(absRoot, "*", options))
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
        string[] segments = Path.GetRelativePath(absRoot, abs).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Take(segments.Length - 1).Any(s => s.StartsWith(AssetImportCopy.StagingPrefix, StringComparison.Ordinal));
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
                string line = File.ReadLines(absPath).FirstOrDefault() ?? "";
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
            using var fs = File.OpenRead(absPath);
            if (fs.Length < 32)
            {
                return fallback;
            }
            using var br = new BinaryReader(fs);
            byte[] magic = br.ReadBytes(4);
            if (magic.Length < 4 || magic[0] != 'R' || magic[1] != 'S' || magic[2] != 'R' || magic[3] != 'C')
            {
                return fallback;
            }
            if (br.ReadUInt32() != 0)
            {
                return fallback;
            }
            br.ReadUInt32();
            br.ReadUInt32();
            br.ReadUInt32();
            br.ReadUInt32();
            uint len = br.ReadUInt32();
            if (len == 0 || len > 256)
            {
                return fallback;
            }
            string type = Encoding.UTF8.GetString(br.ReadBytes((int)len)).TrimEnd('\0');
            return string.IsNullOrEmpty(type) ? fallback : type;
        }
        catch
        {
            return fallback;
        }
    }
}
