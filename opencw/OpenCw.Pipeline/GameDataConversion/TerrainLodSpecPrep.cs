using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenCommonwealth.Services.Terrain;
using RadicleLandscape = Radicle.Interop.Landscape;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record TerrainLodStoreSnapshot(
    int Format,
    string PagesFile,
    string ColoursFile,
    string SurfaceFile)
{
    public string MaterialStamp { get; init; } = "";
    public string LodTextureFile { get; init; } = "";
    public System.Numerics.Vector3 LodTextureGain { get; init; }
    public IReadOnlyList<(int X, int Y)> LodTextureStaleCells { get; init; } = Array.Empty<(int X, int Y)>();
    public string? LodNoiseFile { get; init; }
}

public static class TerrainLodSpecPrep
{
    public const string MismatchReportFileName = "border_mismatches.csv";
    public const string MismatchCsvHeader = "cellX,cellY,edge,index,height,neighbourHeight,difference\n";

    public static string BuildLodTextureRelativePath(string worldspaceLower, int side, (int X, int Y) cell, bool isNormal) =>
        $"textures\\terrain\\{worldspaceLower}\\{worldspaceLower}.{side}.{cell.X}.{cell.Y}{(isNormal ? "_msn" : "")}.dds";

    public static string TerrainMaterialDirFor(string wsDirAbs)
    {
        string worldspacesRoot = Path.GetDirectoryName(wsDirAbs.TrimEnd('/', '\\'))!;
        return TerrainMaterialPackage.DirFor(worldspacesRoot);
    }

    public static bool IsUnchangedStore(TerrainLodStoreSnapshot current, TerrainLodStoreSnapshot previous, int expectedFormat)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.Format != expectedFormat
            || previous.PagesFile != current.PagesFile
            || previous.ColoursFile != current.ColoursFile
            || previous.SurfaceFile != current.SurfaceFile)
            return false;
        if (current.SurfaceFile.Length > 0 && previous.MaterialStamp != current.MaterialStamp)
            return false;
        if (previous.LodTextureFile != current.LodTextureFile)
            return false;
        if (current.LodTextureFile.Length == 0)
            return true;
        return previous.LodTextureGain == current.LodTextureGain
            && previous.LodTextureStaleCells.SequenceEqual(current.LodTextureStaleCells)
            && previous.LodNoiseFile == current.LodNoiseFile;
    }

    public static int CountChangedPages(
        IReadOnlyDictionary<TerrainNodeId, string> oldHashes,
        IEnumerable<TerrainNodeRecord> currentRecords)
    {
        ArgumentNullException.ThrowIfNull(oldHashes);
        ArgumentNullException.ThrowIfNull(currentRecords);
        int changed = 0;
        foreach (var record in currentRecords)
        {
            if (!oldHashes.TryGetValue(record.Id, out string? oldHash) || oldHash != record.ContentHash)
                changed++;
        }
        return changed;
    }

    public static ulong ComputeLandHash(RadicleLandscape land)
    {
        ArgumentNullException.ThrowIfNull(land);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (land.HeightOffset is { } offset && land.Heights is { } heights)
        {
            hash.AppendData(BitConverter.GetBytes(offset));
            hash.AppendData(heights);
        }
        if (land.Colors is { } colours)
            hash.AppendData(colours);
        foreach (var layer in land.Layers)
        {
            hash.AppendData(Encoding.UTF8.GetBytes($"|{layer.Texture}|{layer.Quadrant}|{layer.Layer}|"));
            hash.AppendData(layer.Alpha);
        }
        return BitConverter.ToUInt64(hash.GetHashAndReset(), 0);
    }

    public static string FormatBorderSummary(IReadOnlyList<WorldHeightfield.BorderMismatch> mismatches)
    {
        ArgumentNullException.ThrowIfNull(mismatches);
        if (mismatches.Count == 0)
            return "  terrain LOD: every LAND border agrees with its neighbour.";
        var cells = new HashSet<(int X, int Y)>();
        int over64 = 0;
        float maxDiff = 0f;
        for (int i = 0; i < mismatches.Count; i++)
        {
            var m = mismatches[i];
            cells.Add((m.CellX, m.CellY));
            if (m.Difference > 64f) over64++;
            if (m.Difference > maxDiff) maxDiff = m.Difference;
        }
        return $"  terrain LOD: {mismatches.Count} LAND border samples in {cells.Count} cells disagree with the neighbouring " +
            $"cell ({over64} by more than 64 units, max {maxDiff:F0}); see {TerrainLodConstants.DirName}/{MismatchReportFileName}.";
    }

    public static string FormatBorderMismatchesCsv(IReadOnlyList<WorldHeightfield.BorderMismatch> mismatches)
    {
        ArgumentNullException.ThrowIfNull(mismatches);
        var sb = new StringBuilder(MismatchCsvHeader);
        foreach (var m in mismatches.OrderByDescending(x => x.Difference))
        {
            sb.Append(string.Create(CultureInfo.InvariantCulture,
                $"{m.CellX},{m.CellY},{m.Edge},{m.Index},{m.Height},{m.NeighbourHeight},{m.Difference}\n"));
        }
        return sb.ToString();
    }
}
