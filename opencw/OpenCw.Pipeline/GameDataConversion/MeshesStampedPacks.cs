using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenCommonwealth.Services.GameDataConversion;

// Texture packs committed under the current mesh stamp; a full mesh run drops the record before it writes.
public static class MeshesStampedPacks
{
    public const string FileName = ".convert_mesh_texture_packs";

    private sealed record Marker(string Stamp, int Format, string Sources, string[] Packs);

    // The mesh stamp covers plugins only, so loose textures and archive files are identified here by size and write time.
    public static string? SourceSignature(IEnumerable<string> dataRoots, IEnumerable<string> archives)
    {
        var sources = new StringBuilder();
        var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
        try
        {
            foreach (string archive in archives)
                Add(archive, new FileInfo(archive));
            foreach (string root in dataRoots)
            {
                sources.Append(root).Append('\n');
                if (!Directory.Exists(root)) continue;
                foreach (var folder in new DirectoryInfo(root).EnumerateDirectories()
                             .Where(d => d.Name.Equals("textures", StringComparison.OrdinalIgnoreCase)))
                    foreach (var file in folder.EnumerateFiles("*", all).OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase))
                        Add(Path.GetRelativePath(root, file.FullName), file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sources.ToString())));

        void Add(string name, FileInfo file) =>
            sources.Append(name).Append('|').Append(file.Length).Append('|').Append(file.LastWriteTimeUtc.Ticks).Append('\n');
    }

    public static void Record(string outDir, string stamp, int format, string sources, IEnumerable<string> packPaths, Action<string>? warn = null)
    {
        var packs = Load(outDir, stamp, format, sources)
            .Concat(packPaths.Select(p => Path.GetFileName(p)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        try { File.WriteAllText(Path.Combine(outDir, FileName), JsonSerializer.Serialize(new Marker(stamp, format, sources, packs))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"could not record the packed textures: {ex.Message}");
        }
    }

    public static bool Delete(string outDir, Action<string>? warn = null) =>
        MeshesStageSupport.TryDeleteFile(Path.Combine(outDir, FileName), warn);

    public static HashSet<string> Textures(string outDir, string stamp, int format, string? sources, bool unwrap, bool meshLods)
    {
        var textures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (sources == null
            || !string.Equals(MeshesStageSupport.ReadMeshStamp(outDir), stamp, StringComparison.Ordinal)
            || !MeshesStageSupport.MeshOptionsMatch(MeshesStageSupport.ReadMeshOptions(outDir), unwrap, meshLods))
            return textures;
        foreach (string pack in Load(outDir, stamp, format, sources))
            textures.UnionWith(GpakArchiveInspector.ListEntries(Path.Combine(outDir, pack)));
        return textures;
    }

    private static string[] Load(string outDir, string stamp, int format, string sources)
    {
        string path = Path.Combine(outDir, FileName);
        try
        {
            return File.Exists(path)
                && JsonSerializer.Deserialize<Marker>(File.ReadAllText(path)) is { Packs: { } packs } marker
                && marker.Stamp == stamp && marker.Format == format && marker.Sources == sources
                    ? packs
                    : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}
