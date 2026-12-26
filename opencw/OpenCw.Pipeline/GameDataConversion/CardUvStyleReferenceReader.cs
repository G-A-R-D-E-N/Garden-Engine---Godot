namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct CardUvMeshVolume(string Name, double Volume, int Triangles);

public readonly record struct CardUvReferenceBytes(string VirtualPath, byte[] Bytes, string? SourcePack);

public sealed record HairStylePartSet(
    string Style,
    string Gender,
    IReadOnlyList<string> Parts,
    IReadOnlyList<string> Hairlines);

public static class CardUvStyleReferenceReader
{
    public const string CharacterAssetDir = "meshes/actors/character/characterassets/";
    public const double SkinVolumeShare = 0.25;

    private static readonly (string SubDir, string Gender)[] HairGenderDirs =
    [
        ("hair/female", "f"),
        ("hair/male", "m"),
    ];

    public static string[] RelativeReferenceFiles(bool female, bool child = false)
    {
        string[] names = child
            ? [female ? "childfemalehead.scn" : "childmalehead.scn", "faceparts/childheadrear.scn"]
            : [female ? "basefemalehead.scn" : "basemalehead.scn", female ? "faceparts/femaleheadrear.scn" : "faceparts/maleheadrear.scn"];
        var files = new string[names.Length];
        for (int i = 0; i < names.Length; i++)
            files[i] = CharacterAssetDir + names[i];
        return files;
    }

    public static string[] ReferenceFiles(string assetRoot, bool female, bool child = false)
    {
        string prefix = string.IsNullOrEmpty(assetRoot)
            ? string.Empty
            : assetRoot.Replace('\\', '/').TrimEnd('/') + "/";
        string[] relative = RelativeReferenceFiles(female, child);
        var files = new string[relative.Length];
        for (int i = 0; i < relative.Length; i++)
            files[i] = prefix + relative[i].Substring(CharacterAssetDir.Length);
        return files;
    }

    public static double[] StyleFrameOrigin(double headLift) => [0.0, headLift, 0.0];

    public static IReadOnlyList<int> KeepSkinCandidateIndices(
        IReadOnlyList<CardUvMeshVolume> candidates,
        double minShare = SkinVolumeShare)
    {
        if (candidates.Count == 0)
            return Array.Empty<int>();
        double maxVolume = double.NegativeInfinity;
        for (int i = 0; i < candidates.Count; i++)
            if (candidates[i].Volume > maxVolume)
                maxVolume = candidates[i].Volume;
        double threshold = maxVolume * minShare;
        var kept = new List<int>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            CardUvMeshVolume item = candidates[i];
            if (item.Triangles > 0 && item.Volume >= threshold)
                kept.Add(i);
        }
        return kept;
    }

    public static IReadOnlyList<string> KeepSkinCandidates(
        IReadOnlyList<CardUvMeshVolume> candidates,
        double minShare = SkinVolumeShare)
    {
        var indices = KeepSkinCandidateIndices(candidates, minShare);
        if (indices.Count == 0)
            return Array.Empty<string>();
        var kept = new string[indices.Count];
        for (int i = 0; i < indices.Count; i++)
            kept[i] = candidates[indices[i]].Name;
        return kept;
    }

    public static CardUvReferenceBytes? ReadCacheEntry(
        string cacheRootAbs,
        string virtualPath,
        Func<byte[], int, byte[]>? decompressZstd = null)
    {
        if (string.IsNullOrWhiteSpace(cacheRootAbs) || string.IsNullOrWhiteSpace(virtualPath))
            return null;
        string normalized = NormalizeVirtualPath(virtualPath);
        if (normalized.Length == 0 || !RigHairRecordResolver.IsSafeEntry(normalized))
            return null;

        string loosePath = Path.Combine(cacheRootAbs, normalized.Replace('/', Path.DirectorySeparatorChar));
        if (PathContainment.IsInside(cacheRootAbs, loosePath) && File.Exists(loosePath))
            return new CardUvReferenceBytes(normalized, File.ReadAllBytes(loosePath), null);

        var packs = DiscoverCandidatePacks(cacheRootAbs);
        for (int i = packs.Count - 1; i >= 0; i--)
        {
            byte[]? bytes = GpakArchiveInspector.TryReadEntry(packs[i], normalized, decompressZstd);
            if (bytes != null)
                return new CardUvReferenceBytes(normalized, bytes, packs[i]);
        }
        return null;
    }

    public static IReadOnlyList<CardUvReferenceBytes>? ReadReferenceEntriesFromCache(
        string cacheRootAbs,
        bool female,
        bool child = false,
        Func<byte[], int, byte[]>? decompressZstd = null)
    {
        string[] files = RelativeReferenceFiles(female, child);
        var loaded = new List<CardUvReferenceBytes>(files.Length);
        for (int i = 0; i < files.Length; i++)
        {
            CardUvReferenceBytes? entry = ReadCacheEntry(cacheRootAbs, files[i], decompressZstd);
            if (entry == null)
                return null;
            loaded.Add(entry.Value);
        }
        return loaded;
    }

    public static IReadOnlyList<HairStylePartSet> DiscoverHairStyleGroups(string cacheRootAbs)
    {
        if (string.IsNullOrWhiteSpace(cacheRootAbs))
            return Array.Empty<HairStylePartSet>();
        var packs = DiscoverCandidatePacks(cacheRootAbs);
        var result = new List<HairStylePartSet>();
        foreach (var (subDir, gender) in HairGenderDirs)
            CollectGenderGroups(new HairScanContext(cacheRootAbs, packs, subDir, gender), result);
        result.Sort((a, b) => string.CompareOrdinal($"{a.Style}_{a.Gender}", $"{b.Style}_{b.Gender}"));
        return result;
    }

    private readonly record struct HairScanContext(
        string CacheRootAbs,
        IReadOnlyList<string> Packs,
        string SubDir,
        string Gender);

    public static IReadOnlyList<HairStylePartSet> GroupHairStyleFiles(
        IEnumerable<string> fileNames,
        string virtualDir,
        string gender)
    {
        var unique = fileNames
            .Where(n => n.EndsWith(".scn", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.Ordinal);
        var dest = new List<HairStylePartSet>();
        foreach (var group in unique.GroupBy(HairBakeLayout.StyleKey))
        {
            var parts = new List<string>();
            var hairlines = new List<string>();
            foreach (string fileName in group)
            {
                string fullVirtual = virtualDir + fileName;
                if (HairBakeLayout.IsHairline(fileName))
                    hairlines.Add(fullVirtual);
                else
                    parts.Add(fullVirtual);
            }
            dest.Add(new HairStylePartSet(group.Key, gender, parts, hairlines));
        }
        return dest;
    }

    private static void CollectGenderGroups(in HairScanContext context, List<HairStylePartSet> dest)
    {
        string virtualDir = CharacterAssetDir + context.SubDir + "/";
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectLooseScnNames(context.CacheRootAbs, virtualDir, names);
        CollectPackedScnNames(context.Packs, virtualDir, names);
        dest.AddRange(GroupHairStyleFiles(names, virtualDir, context.Gender));
    }

    private static void CollectLooseScnNames(string cacheRootAbs, string virtualDir, HashSet<string> names)
    {
        string diskDir = Path.Combine(cacheRootAbs, virtualDir.Replace('/', Path.DirectorySeparatorChar));
        if (!PathContainment.IsInside(cacheRootAbs, diskDir) || !Directory.Exists(diskDir))
            return;
        foreach (string file in Directory.EnumerateFiles(diskDir, "*.scn", SearchOption.TopDirectoryOnly))
            names.Add(Path.GetFileName(file));
    }

    private static void CollectPackedScnNames(IReadOnlyList<string> packs, string virtualDir, HashSet<string> names)
    {
        for (int i = 0; i < packs.Count; i++)
        {
            foreach (string entry in GpakArchiveInspector.ListEntries(packs[i]))
            {
                if (!entry.StartsWith(virtualDir, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (entry.IndexOf('/', virtualDir.Length) >= 0)
                    continue;
                if (entry.EndsWith(".scn", StringComparison.OrdinalIgnoreCase))
                    names.Add(entry.Substring(virtualDir.Length));
            }
        }
    }

    private static IReadOnlyList<string> DiscoverCandidatePacks(string cacheRootAbs) =>
        GpakCacheDiscovery.DiscoverPacks(cacheRootAbs);

    private static string NormalizeVirtualPath(string virtualPath) =>
        virtualPath.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
}
