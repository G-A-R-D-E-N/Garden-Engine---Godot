using System.Text;
using OpenCommonwealth.Services.Compression;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class CellPackWriter
{
    public static SortedDictionary<string, string> CollectFiles(string folderAbs, out int caseTwins)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderAbs);
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        caseTwins = 0;
        var ordered = Directory.EnumerateFiles(folderAbs, "*", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.Ordinal);
        foreach (string file in ordered)
        {
            if (CellPackLayout.EntryFor(folderAbs, file) is not { } entry || entry == CellPackLayout.IndexEntry || new FileInfo(file).Length == 0)
                continue;
            if (files.TryAdd(entry, file))
                continue;
            caseTwins++;
            if (File.GetLastWriteTimeUtc(file) > File.GetLastWriteTimeUtc(files[entry]))
                files[entry] = file;
        }
        return files;
    }

    public static byte[] BuildIndexBytes(SortedDictionary<string, string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var scenes = files
            .Where(f => CellPackLayout.IsTopLevelScene(f.Key))
            .Select(f => (f.Key, CompiledCellFormat.ReadCompiledCell(f.Value)));
        return Encoding.UTF8.GetBytes(CellPackLayout.Index(scenes));
    }

    public static void EmitEntries(SortedDictionary<string, string> files, Action<string, byte[], bool> addEntry)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(addEntry);
        foreach (var (entry, file) in files)
            addEntry(entry, File.ReadAllBytes(file), true);
        addEntry(CellPackLayout.IndexEntry, BuildIndexBytes(files), false);
    }

    public static List<GpakWriteEntry>? TryCollectBoundedEntries(SortedDictionary<string, string> files, long maxTotalBytes)
    {
        ArgumentNullException.ThrowIfNull(files);
        var entries = new List<GpakWriteEntry>(files.Count + 1);
        long total = 0;
        foreach (var (entry, file) in files)
        {
            byte[] bytes = File.ReadAllBytes(file);
            if (bytes.Length > maxTotalBytes - total)
                return null;
            total += bytes.Length;
            entries.Add(new GpakWriteEntry(entry, bytes, Compress: true));
        }
        byte[] indexBytes = BuildIndexBytes(files);
        if (indexBytes.Length > maxTotalBytes - total)
            return null;
        entries.Add(new GpakWriteEntry(CellPackLayout.IndexEntry, indexBytes, Compress: false));
        return entries;
    }
}
