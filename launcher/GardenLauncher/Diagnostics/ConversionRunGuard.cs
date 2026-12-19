using System.Diagnostics;
using System.Text.Json;

namespace OpenCommonwealth.Launcher;

internal static class ConversionRunGuard
{
    internal const string StateFileName = ".launcher_conversion";
    private const string Running = "running";
    private const string Finished = "done";
    private const double BytesPerGb = 1L << 30;
    internal const long RequiredBytes = 40L << 30;

    private static string RecordsDir(string cacheDir) => Path.Combine(cacheDir, "garden", "cache");

    internal static void MarkStarted(string cacheDir) => Mark(cacheDir, Running);

    internal static void MarkFinished(string cacheDir) => Mark(cacheDir, Finished);

    private static void Mark(string cacheDir, string state)
    {
        Directory.CreateDirectory(cacheDir);
        File.WriteAllText(Path.Combine(cacheDir, StateFileName), state);
    }

    internal static bool RanAllStages(string line) => line.StartsWith("[convert_all] Completed:", StringComparison.Ordinal);

    internal static string? Unfinished(string cacheDir)
    {
        var state = new FileInfo(Path.Combine(cacheDir, StateFileName));
        DateTime finishedAt = DateTime.MinValue;
        if (state.Exists)
        {
            if (File.ReadAllText(state.FullName) != Finished) return "The last conversion did not finish";
            finishedAt = state.LastWriteTimeUtc;
        }
        string records = RecordsDir(cacheDir);
        if (!Directory.Exists(records)) return null;
        foreach (string file in Directory.EnumerateFiles(records, ".convert_*.json"))
        {
            if (File.GetLastWriteTimeUtc(file) > finishedAt && SaysRunning(file))
                return $"A conversion stopped part way ({Path.GetFileName(file)})";
        }
        return null;
    }

    private static bool SaysRunning(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.EnumerateObject()
                .Any(p => p.Name.Equals("running", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.True);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.WriteLine($"GardenLauncher: couldn't read {file}: {ex.Message}");
            return false;
        }
    }

    internal const string FormatMarkerFile = ".convert_format";
    internal const string RecordsStampFile = ".convert_records_fingerprint";

    internal static string? CheckDiskSpace(
        string cacheDir,
        bool replacingMeshAndTexturePacks = false,
        string? expectedRecordsStamp = null,
        string? expectedRadicleCommit = null,
        string? expectedFormat = null)
    {
        try
        {
            bool willReplace = replacingMeshAndTexturePacks
                || WillReplaceMeshAndTexturePacks(cacheDir, expectedRecordsStamp, expectedRadicleCommit, expectedFormat);
            long reusable = MeasureReusableBytes(cacheDir, willReplace);
            return LowSpaceWarning(new DriveInfo(ExistingAncestor(cacheDir)).AvailableFreeSpace, reusable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Trace.WriteLine($"GardenLauncher: couldn't check free space for {cacheDir}: {ex.Message}");
            return null;
        }
    }

    internal static bool WillReplaceMeshAndTexturePacks(
        string cacheDir,
        string? expectedRecordsStamp = null,
        string? expectedRadicleCommit = null,
        string? expectedFormat = null)
    {
        if (string.IsNullOrEmpty(expectedFormat)
            && string.IsNullOrEmpty(expectedRecordsStamp)
            && string.IsNullOrEmpty(expectedRadicleCommit))
            return true;
        string recordsDir = RecordsDir(cacheDir);
        string? format = ReadTrimmedText(Path.Combine(recordsDir, FormatMarkerFile));
        if (string.IsNullOrEmpty(format)) return true;
        if (!string.IsNullOrEmpty(expectedFormat) && !string.Equals(format, expectedFormat.Trim(), StringComparison.Ordinal))
            return true;
        string? stamp = ReadTrimmedText(Path.Combine(recordsDir, RecordsStampFile));
        if (string.IsNullOrEmpty(stamp)) return true;
        if (!string.IsNullOrEmpty(expectedRecordsStamp)
            && !string.Equals(NormalizeNewlines(stamp), NormalizeNewlines(expectedRecordsStamp.Trim()), StringComparison.Ordinal))
            return true;
        if (!string.IsNullOrEmpty(expectedRadicleCommit) && !StampMatchesRadicleCommit(stamp, expectedRadicleCommit))
            return true;
        return false;
    }

    private static string? ReadTrimmedText(string path)
    {
        if (!File.Exists(path)) return null;
        try { return File.ReadAllText(path).Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"GardenLauncher: couldn't read {path}: {ex.Message}");
            return null;
        }
    }

    private static string NormalizeNewlines(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static bool StampMatchesRadicleCommit(string stamp, string expectedCommit)
    {
        string expected = expectedCommit.Trim();
        foreach (string rawLine in NormalizeNewlines(stamp).Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith("radicle ", StringComparison.OrdinalIgnoreCase)) continue;
            string actual = line["radicle ".Length..].Trim();
            return actual.Length > 0 && (expected.StartsWith(actual, StringComparison.OrdinalIgnoreCase)
                || actual.StartsWith(expected, StringComparison.OrdinalIgnoreCase));
        }
        return false;
    }

    private static string ExistingAncestor(string path)
    {
        string dir = Path.GetFullPath(path);
        while (!Directory.Exists(dir) && Path.GetDirectoryName(dir) is { } parent)
            dir = parent;
        return dir;
    }

    internal static (long Converted, long Unfinished) MeasureCache(string cacheDir)
    {
        long converted = 0, unfinished = 0;
        foreach (FileInfo file in CacheFiles(cacheDir))
        {
            if (IsUnfinishedPack(file)) unfinished += file.Length;
            else converted += file.Length;
        }
        return (converted, unfinished);
    }

    internal static long MeasureReusableBytes(string cacheDir, bool replacingMeshAndTexturePacks)
    {
        long reusable = 0;
        foreach (FileInfo file in CacheFiles(cacheDir))
        {
            if (IsUnfinishedPack(file)) continue;
            if (replacingMeshAndTexturePacks && IsMeshOrTexturePack(file)) continue;
            reusable += file.Length;
        }
        return reusable;
    }

    internal static void SweepTempPacks(string cacheDir)
    {
        try
        {
            foreach (FileInfo file in CacheFiles(cacheDir).Where(IsUnfinishedPack))
            {
                try { file.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Trace.WriteLine($"GardenLauncher: couldn't remove unfinished pack {file.FullName}: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Trace.WriteLine($"GardenLauncher: couldn't look for unfinished packs in {cacheDir}: {ex.Message}");
        }
    }

    private static IEnumerable<FileInfo> CacheFiles(string cacheDir)
    {
        var records = new DirectoryInfo(RecordsDir(cacheDir));
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return records.Exists ? records.EnumerateFiles("*", options) : [];
    }

    private static bool IsUnfinishedPack(FileInfo file) =>
        file.Name.Contains(".gpak.", StringComparison.Ordinal) && file.Name.EndsWith(".tmp", StringComparison.Ordinal);

    private static bool IsMeshOrTexturePack(FileInfo file) =>
        file.Name.EndsWith(".gpak", StringComparison.OrdinalIgnoreCase)
        && (file.Name.StartsWith("Fallout4 - Meshes", StringComparison.OrdinalIgnoreCase)
            || file.Name.StartsWith("Fallout4 - Textures", StringComparison.OrdinalIgnoreCase)
            || file.Name.StartsWith("meshes", StringComparison.OrdinalIgnoreCase)
            || file.Name.StartsWith("textures", StringComparison.OrdinalIgnoreCase));

    internal static string? LowSpaceWarning(long freeBytes, long cachedBytes) =>
        freeBytes + cachedBytes >= RequiredBytes
            ? null
            : $"Only {freeBytes / BytesPerGb:F1} GB free on the GameCache drive ({cachedBytes / BytesPerGb:F1} GB already converted). A full conversion needs about {RequiredBytes / BytesPerGb:F0} GB.";
}
