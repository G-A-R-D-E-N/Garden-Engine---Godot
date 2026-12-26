using System.IO;
using System.Text.Json;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class MeshesResumeMarker
{
    public const string FileName = ".convert_meshes_resume.json";

    public string Stamp { get; set; } = "";
    public int Format { get; set; }
    public string Options { get; set; } = "";
    public string[] MeshPacks { get; set; } = [];
    public string[] TexturePacks { get; set; } = [];
    public string[] Done { get; set; } = [];
    public Dictionary<string, string> Manifest { get; set; } = new();
    public string[] Failures { get; set; } = [];
    public string[] ReportedMissing { get; set; } = [];
    public string[] BakedTextures { get; set; } = [];
    public string? TextureSources { get; set; }
    public string[] MissingTextureVpaths { get; set; } = [];
    public string[] BakedSlots { get; set; } = [];
    public string[] CheckedHex { get; set; } = [];
    public Dictionary<string, GardenBakerOpenPbrSlotResult> SlotResults { get; set; } = new();
    public Dictionary<string, GardenBakerHexLatticeResult> HexLattices { get; set; } = new();
    public int Converted { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public int MissingSources { get; set; }
    public int MissingTextures { get; set; }
    public int Markers { get; set; }

    public void Save(string outDir) =>
        AnimationPackPublish.WriteAtomicBytes(Path.Combine(outDir, FileName), JsonSerializer.SerializeToUtf8Bytes(this));

    public const string PublishingFileName = ".convert_meshes_publishing.json";

    public static void RecordPublishing(string outDir, IEnumerable<string> stagedPacks) =>
        AnimationPackPublish.WriteAtomicBytes(
            Path.Combine(outDir, PublishingFileName),
            JsonSerializer.SerializeToUtf8Bytes(stagedPacks.ToDictionary(p => Path.GetFileName(p), p => new FileInfo(p).Length)));

    public static HashSet<string> PendingPacks(string outDir)
    {
        T? Read<T>(string file) where T : class
        {
            string path = Path.Combine(outDir, file);
            if (!File.Exists(path)) return null;
            try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }
        var marker = Read<MeshesResumeMarker>(FileName);
        IEnumerable<string> recorded = marker?.MeshPacks.Concat(marker.TexturePacks) ?? [];
        return recorded.Concat(Read<Dictionary<string, long>>(PublishingFileName)?.Keys ?? Enumerable.Empty<string>())
            .Select(name => Path.GetFullPath(Path.Combine(outDir, name)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public static bool RemoveUncommittedPacks(string outDir, IEnumerable<string> committed, Action<string> warn)
    {
        string path = Path.Combine(outDir, PublishingFileName);
        if (!File.Exists(path)) return true;
        try
        {
            var publishing = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(path)) ?? new();
            var keep = committed.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, length) in publishing)
            {
                var pack = new FileInfo(Path.Combine(outDir, name));
                if (!keep.Contains(name) && pack.Exists && pack.Length == length) pack.Delete();
            }
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            warn($"could not remove packs from an interrupted publish: {ex.Message}");
            return ex is JsonException && MeshesStageSupport.TryDeleteFile(path, warn);
        }
        return true;
    }

    public static MeshesResumeMarker? Load(string outDir, string stamp, int format, string options, Action<string> warn)
    {
        string path = Path.Combine(outDir, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            var marker = JsonSerializer.Deserialize<MeshesResumeMarker>(File.ReadAllText(path));
            if (marker != null && marker.Stamp == stamp && marker.Format == format && marker.Options == options
                && marker.MeshPacks.Concat(marker.TexturePacks).All(name => GpakArchiveInspector.Verify(Path.Combine(outDir, name))))
                return marker;
            warn("resume marker does not match this run or its packs; starting over");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            warn($"could not read the resume marker; starting over: {ex.Message}");
        }
        return null;
    }
}
