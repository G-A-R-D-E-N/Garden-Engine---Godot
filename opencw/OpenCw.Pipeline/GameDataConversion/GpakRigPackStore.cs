using System.Text;
using OpenCommonwealth.Services.Compression;

namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct RigPackLocation(string PackAbs, string Entry, string MountPrefix);

public sealed record RigPackWriteRequest(
    RigPackLocation Location,
    byte[] SceneBytes,
    string? Stamp,
    Func<ReadOnlyMemory<byte>, byte[]?>? CompressZstd = null);

public static class GpakRigPackStore
{
    public static string NormalizeMountPrefix(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            return string.Empty;
        return root.Replace('\\', '/').TrimEnd('/') + "/";
    }

    public static RigPackLocation? TryLocate(
        string rootAbs,
        string outputAbs,
        string mountPrefix,
        out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(rootAbs) || string.IsNullOrWhiteSpace(outputAbs))
        {
            error = "asset cache root and output path are required";
            return null;
        }
        string fullRoot = Path.GetFullPath(rootAbs);
        string fullOutput = Path.GetFullPath(outputAbs);
        if (!PathContainment.IsInside(fullRoot, fullOutput))
        {
            error = $"'{outputAbs}' is not under the asset cache '{rootAbs}'.";
            return null;
        }
        string entry = Path.GetRelativePath(fullRoot, fullOutput).Replace('\\', '/');
        if (!string.Equals(entry, entry.ToLowerInvariant(), StringComparison.Ordinal))
        {
            error = $"'{entry}' must be lowercase to be stored in a pack.";
            return null;
        }
        string packAbs = Path.Combine(fullRoot, ConvertCacheProbe.RigPackFileName(entry));
        return new RigPackLocation(packAbs, entry, NormalizeMountPrefix(mountPrefix));
    }

    public static string StampEntryName(string entry) => entry + ConvertCacheProbe.RigStampSuffix;

    public static GardenBakerPackRigGpakRequest ConverterPlayerPack(RigPackLocation location, GardenBakerRigGpakEntry entry) =>
        new() { OutputGpakPath = location.PackAbs, MountPrefix = location.MountPrefix, Entries = [entry] };

    public static bool RigStampIsCurrent(string? stampText) =>
        stampText != null && ConvertCacheProbe.EyeRigStamp(string.Empty) is { } version
        && stampText.EndsWith(version, StringComparison.Ordinal);

    public static string? ReadStamp(RigPackLocation location)
    {
        if (string.IsNullOrWhiteSpace(location.PackAbs) || string.IsNullOrWhiteSpace(location.Entry))
            return null;
        string entry = NormalizeEntry(location.Entry);
        if (!GpakArchiveInspector.LegacyChunkCleared(location.PackAbs, entry))
            return null;
        byte[]? bytes = GpakArchiveInspector.TryReadRawEntry(location.PackAbs, StampEntryName(entry));
        return bytes == null ? null : Encoding.UTF8.GetString(bytes);
    }

    public static bool? HasStamp(RigPackLocation location)
    {
        if (string.IsNullOrWhiteSpace(location.PackAbs) || string.IsNullOrWhiteSpace(location.Entry))
            return null;
        return GpakArchiveInspector.ProbeEntry(location.PackAbs, StampEntryName(NormalizeEntry(location.Entry)));
    }

    public static bool RemoveUnstamped(RigPackLocation location)
    {
        if (string.IsNullOrWhiteSpace(location.PackAbs) || !File.Exists(location.PackAbs))
            return false;
        if (HasStamp(location) != false)
            return false;
        File.Delete(location.PackAbs);
        return true;
    }

    public static void LeaveForGame(RigPackLocation location, string? eyeStamp)
    {
        File.Delete(location.PackAbs);
        if (eyeStamp != null)
            File.WriteAllText(location.PackAbs + ConvertCacheProbe.RigLeftForGameSuffix, eyeStamp);
    }

    public static void WritePack(RigPackWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.SceneBytes);
        RigPackLocation at = request.Location;
        if (string.IsNullOrWhiteSpace(at.PackAbs) || string.IsNullOrWhiteSpace(at.Entry))
            throw new ArgumentException("Rig pack location requires both PackAbs and Entry.", nameof(request));
        string normalized = at.Entry.Replace('\\', '/');
        if (!string.Equals(normalized, normalized.ToLowerInvariant(), StringComparison.Ordinal))
            throw new ArgumentException($"Rig pack entry '{at.Entry}' must be lowercase.", nameof(request));

        bool compress = request.CompressZstd != null;
        var entries = new List<GpakWriteEntry>(request.Stamp == null ? 1 : 2)
        {
            new(normalized, request.SceneBytes, Compress: compress),
        };
        if (request.Stamp != null)
            entries.Add(new GpakWriteEntry(StampEntryName(normalized), Encoding.UTF8.GetBytes(request.Stamp), Compress: false));

        string? parentDir = Path.GetDirectoryName(Path.GetFullPath(at.PackAbs));
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        GpakArchiveWriter.Write(at.PackAbs, entries, at.MountPrefix, chunkIndex: 0, isDelta: false, compressZstd: request.CompressZstd);
    }

    public static IReadOnlyList<string> ListPackEntries(RigPackLocation location) =>
        string.IsNullOrWhiteSpace(location.PackAbs) ? Array.Empty<string>() : GpakArchiveInspector.ListEntries(location.PackAbs);

    public const string NpcLoadOrderStampSuffix = ".records_stamp";

    public static string NpcSceneStampPath(string scenePath) => scenePath + ConvertCacheProbe.NpcSceneStampSuffix;

    public static string NpcLoadOrderStampPath(string scenePath) => scenePath + NpcLoadOrderStampSuffix;

    public static bool NpcSceneIsCurrent(string scenePath, string expectedStamp)
    {
        if (string.IsNullOrWhiteSpace(scenePath) || !File.Exists(scenePath))
            return false;
        string stampPath = NpcSceneStampPath(scenePath);
        if (!File.Exists(stampPath))
            return false;
        try { return string.Equals(File.ReadAllText(stampPath), expectedStamp, StringComparison.Ordinal); }
        catch (IOException) { return false; }
    }

    public static bool NpcLoadOrderIsCurrent(string scenePath, string? expectedRecordsStamp)
    {
        if (string.IsNullOrWhiteSpace(scenePath) || string.IsNullOrEmpty(expectedRecordsStamp) || !File.Exists(scenePath))
            return false;
        string stampPath = NpcLoadOrderStampPath(scenePath);
        if (!File.Exists(stampPath))
            return false;
        try { return string.Equals(File.ReadAllText(stampPath), expectedRecordsStamp, StringComparison.Ordinal); }
        catch (IOException) { return false; }
    }

    public static bool EveryPartHasMaterial(IEnumerable<string?> materialPaths) =>
        materialPaths.All(path => !string.IsNullOrWhiteSpace(path));

    public static void WriteNpcSceneStamp(string scenePath, string stamp)
    {
        string stampPath = NpcSceneStampPath(scenePath);
        string? dir = Path.GetDirectoryName(stampPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(stampPath, stamp);
    }

    public static void WriteNpcLoadOrderStamp(string scenePath, string recordsStamp)
    {
        string stampPath = NpcLoadOrderStampPath(scenePath);
        string? dir = Path.GetDirectoryName(stampPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(stampPath, recordsStamp);
    }

    public static void DeleteNpcSceneStamps(string scenePath)
    {
        string eyePath = NpcSceneStampPath(scenePath);
        if (File.Exists(eyePath)) File.Delete(eyePath);
        string recordsPath = NpcLoadOrderStampPath(scenePath);
        if (File.Exists(recordsPath)) File.Delete(recordsPath);
        string leftPath = scenePath + ConvertCacheProbe.RigLeftForGameSuffix;
        if (File.Exists(leftPath)) File.Delete(leftPath);
    }

    public static bool AllNpcsLoadOrderChanged(string stampAbs, string? recordsStamp)
    {
        if (string.IsNullOrEmpty(recordsStamp))
            return false;
        if (!File.Exists(stampAbs))
            return true;
        try { return !File.ReadAllText(stampAbs).StartsWith(recordsStamp + "\n", StringComparison.Ordinal); }
        catch (IOException) { return true; }
    }

    public static bool ShouldWriteAllNpcsStamp(int limit, int errors, string? expectedStamp) =>
        limit <= 0 && errors == 0 && expectedStamp != null;

    private static string NormalizeEntry(string entry) => entry.Replace('\\', '/');
}
