using OpenCommonwealth.Services.Materials;

namespace OpenCommonwealth.Services.GameDataConversion.Cells;

public sealed class CellNifDumpRequest
{
    public required IReadOnlyList<string> CellIds { get; init; } public required Func<string, PlacedCell> ReadCell { get; init; }
    public required string MeshesDirRes { get; init; } public required string MeshesDirAbs { get; init; }
    public required string OutputPath { get; init; } public required Func<string, bool> SceneExists { get; init; }
    public required Func<string, bool> FileExists { get; init; } public IEnumerable<PlacedRef>? PersistentRefs { get; init; }
    public bool DumpLod { get; init; } public bool DumpMissing { get; init; }
}

public sealed record CellNifDumpResult(int ExitCode, int Count, string OutputPath, IReadOnlyList<string> Warnings);

public static class CellNifListCollector
{
    public static void CollectRefNifs(IEnumerable<PlacedRef> refs, bool includeLod, ISet<string> target)
    {
        ArgumentNullException.ThrowIfNull(refs);
        ArgumentNullException.ThrowIfNull(target);
        foreach (var r in refs)
            AddRefNifs(r, includeLod, target);
    }

    public static SortedSet<string> CollectMissingModels(IEnumerable<PlacedRef> refs, string meshesDirRes, Func<string, bool> sceneExists, Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(refs);
        var models = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in refs) CollectMissingForRef(r, meshesDirRes, (sceneExists, fileExists), models);
        return models;
    }

    public static CellNifDumpResult Dump(CellNifDumpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.SceneExists);
        ArgumentNullException.ThrowIfNull(request.FileExists);
        var nifs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var sceneExists = request.SceneExists;
        var fileExists = request.FileExists;
        int unreadable = 0;

        for (int i = 0; i < request.CellIds.Count; i++)
        {
            string cellId = request.CellIds[i];
            var cell = request.ReadCell(cellId);
            if (cell.Error != null)
            {
                if (!request.DumpMissing)
                {
                    warnings.Add($"Could not read cell {cellId}: {cell.Error}");
                    return new CellNifDumpResult(1, 0, request.OutputPath, warnings);
                }
                warnings.Add($"Could not read cell {cellId}, so its missing models are not listed: {cell.Error}");
                unreadable++;
                continue;
            }
            if (request.DumpMissing)
                nifs.UnionWith(CollectMissingModels(cell.References, request.MeshesDirRes, sceneExists, fileExists));
            else
                CollectRefNifs(cell.References, request.DumpLod, nifs);
        }

        if (request.PersistentRefs != null)
            CollectRefNifs(request.PersistentRefs, request.DumpLod, nifs);

        if (unreadable > 0 && unreadable == request.CellIds.Count && nifs.Count == 0)
            return new CellNifDumpResult(1, 0, request.OutputPath, warnings);

        DeleteStaleListProgress(request);
        WriteListAtomic(request.OutputPath, nifs);
        return new CellNifDumpResult(0, nifs.Count, request.OutputPath, warnings);
    }

    private static void AddRefNifs(PlacedRef r, bool includeLod, ISet<string> target)
    {
        if (!string.IsNullOrWhiteSpace(r.ModelPath)) target.Add(r.ModelPath);
        if (includeLod) AddLod(r.LodMeshes, target);
        if (r.ScolParts == null) return;
        for (int i = 0; i < r.ScolParts.Count; i++)
        {
            var part = r.ScolParts[i];
            if (!string.IsNullOrWhiteSpace(part.ModelPath)) target.Add(part.ModelPath);
            if (includeLod) AddLod(part.LodMeshes, target);
        }
    }

    private static void AddLod(string[]? lodMeshes, ISet<string> target)
    {
        if (lodMeshes == null) return;
        for (int i = 0; i < lodMeshes.Length; i++) if (!string.IsNullOrEmpty(lodMeshes[i])) target.Add(lodMeshes[i]);
    }

    private static void CollectMissingForRef(PlacedRef r, string meshesDirRes, (Func<string, bool> Scene, Func<string, bool> File) probes, SortedSet<string> models)
    {
        if (!string.IsNullOrWhiteSpace(r.ModelPath) && IsMissing(PlacedModels.BakedTscnPath(r.ModelPath, meshesDirRes), PlacedRefSwap.ForReference(r), probes))
            models.Add(r.ModelPath);
        if (r.ScolParts == null) return;
        for (int i = 0; i < r.ScolParts.Count; i++)
        {
            var part = r.ScolParts[i];
            if (!string.IsNullOrWhiteSpace(part.ModelPath) && IsMissing(PlacedModels.BakedTscnPath(part.ModelPath, meshesDirRes), PlacedRefSwap.ForScolPart(r, part), probes))
                models.Add(part.ModelPath);
        }
    }

    private static bool IsMissing(
        string scenePath,
        MaterialSwapVariant? swap,
        (Func<string, bool> Scene, Func<string, bool> File) probes)
    {
        if (swap == null) return !probes.Scene(scenePath);
        string variant = swap.ScenePath(scenePath);
        if (probes.Scene(variant)) return false;
        if (probes.File(Path.ChangeExtension(variant, ".none"))) return !probes.Scene(scenePath);
        return true;
    }

    private static void DeleteStaleListProgress(CellNifDumpRequest request)
    {
        if (!request.DumpMissing || string.IsNullOrWhiteSpace(request.MeshesDirAbs)) return;
        string progressPath = Path.Combine(request.MeshesDirAbs, ConvertCacheProbe.ListProgressFile);
        if (File.Exists(progressPath)) File.Delete(progressPath);
    }

    private static void WriteListAtomic(string outputPath, SortedSet<string> nifs)
    {
        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        ProcessTemp.WriteThenMove(outputPath, tmp => File.WriteAllLines(tmp, nifs));
    }
}
