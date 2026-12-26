using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Water;

namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct WaterEffectTemplateSpec(string Kind, string Model, float LengthFo4 = 0f, float WidthFo4 = 0f);

public readonly record struct WaterCensusExtra(int StepCount, int StepSamples, int ChunkCount, long SkirtTriangles);

public static class WaterDataPrep
{
    public const string StepsCsvHeader = "x,y,neighbourX,neighbourY,height,neighbourHeight,exposedSamples\n";

    private static readonly Regex FallModel = new(
        @"^water/fxwaterfall(\d+)x(\d+)\.nif$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ClutterModel = new(
        @"(^|/)(trash[^/]*|decaldebris[^/]*|rubble_flat_trash[^/]*|rubble_pile_debris[^/]*|leafpile[^/]*|officepaperdebris[^/]*|debrispile[^/]*|[^/]*rubbletrash[^/]*)\.nif$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string? MissingPlacedModelsError(int missing, int considered, bool allow) =>
        missing == 0 || allow
            ? null
            : $"{missing} of {considered} placed water references have no converted model, which usually means --meshes points at the wrong folder; pass --water-allow-missing-models to build without them.";

    public static WaterEffectTemplateSpec? ParseEffectTemplate(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return null;
        string path = model.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        if (path.StartsWith("meshes/", StringComparison.Ordinal))
            path = path["meshes/".Length..];
        if (FallModel.Match(path) is { Success: true } fall)
        {
            return new WaterEffectTemplateSpec(
                "fall",
                path,
                float.Parse(fall.Groups[1].Value, CultureInfo.InvariantCulture),
                float.Parse(fall.Groups[2].Value, CultureInfo.InvariantCulture));
        }
        if (path.StartsWith("water/fxwaterfallsplash", StringComparison.Ordinal))
            return new WaterEffectTemplateSpec("plunge", path);
        if (path.StartsWith("water/unique_", StringComparison.Ordinal) && path.EndsWith("fx.nif", StringComparison.Ordinal))
            return new WaterEffectTemplateSpec("cascade", path);
        return null;
    }

    public static bool IsClutterModel(string? model) =>
        !string.IsNullOrWhiteSpace(model)
        && ClutterModel.IsMatch(model.Replace('\\', '/').ToLowerInvariant());

    public static WaterMaterial NeutralWaterMaterial(string formKey, string? editorId = null) => new()
    {
        FormKey = formKey,
        EditorId = editorId,
        ShallowColor = [45, 62, 62],
        DeepColor = [46, 61, 57],
        UnderwaterColor = [80, 88, 78],
        FogDepthAmount = 1500,
        ColorDeepRange = 1,
        DeepAlpha = 1,
        AlphaDeepRange = 1,
        NormalMagnitude = 0.4f,
        Fresnel = 0.05f,
        SunSpecularPower = 2000,
    };

    public static void FillCensus(
        WaterCensus census,
        IReadOnlyList<WaterCell> wet,
        IReadOnlyList<WaterPlaced> placed,
        in WaterCensusExtra extra)
    {
        ArgumentNullException.ThrowIfNull(census);
        ArgumentNullException.ThrowIfNull(wet);
        ArgumentNullException.ThrowIfNull(placed);
        FillCellCensus(census, wet);
        FillPlacedCensus(census, placed);
        var distinctTypes = new HashSet<int>();
        for (int i = 0; i < wet.Count; i++) distinctTypes.Add(wet[i].Type);
        for (int i = 0; i < placed.Count; i++) distinctTypes.Add(placed[i].Type);
        census.Types = distinctTypes.Count;
        census.Steps = extra.StepCount;
        census.StepSamples = extra.StepSamples;
        census.Chunks = extra.ChunkCount;
        census.CellTriangles = 2L * wet.Count;
        census.SkirtTriangles = extra.SkirtTriangles;
    }

    private static void FillCellCensus(WaterCensus census, IReadOnlyList<WaterCell> wet)
    {
        var heights = new HashSet<float>();
        var cellTypes = new HashSet<int>();
        int submerged = 0;
        int noLand = 0;
        int noLodWater = 0;
        int customHeight = 0;
        for (int i = 0; i < wet.Count; i++)
        {
            var w = wet[i];
            if ((w.Flags & WaterCellFlags.Submerged) != 0) submerged++;
            if ((w.Flags & WaterCellFlags.NoLand) != 0) noLand++;
            if ((w.Flags & WaterCellFlags.NoLodWater) != 0) noLodWater++;
            if ((w.Flags & WaterCellFlags.CustomHeight) != 0) customHeight++;
            heights.Add(w.Height);
            cellTypes.Add(w.Type);
        }
        census.WetCells = wet.Count;
        census.SubmergedCells = submerged;
        census.ShoreCells = wet.Count - submerged;
        census.NoLandWetCells = noLand;
        census.NoLodWaterWetCells = noLodWater;
        census.CustomHeightWetCells = customHeight;
        census.DistinctWetHeights = heights.Count;
        census.CellTypes = cellTypes.Count;
    }

    private static void FillPlacedCensus(WaterCensus census, IReadOnlyList<WaterPlaced> placed)
    {
        var placedTypes = new HashSet<int>();
        int changeable = 0;
        int hidden = 0;
        int tilted = 0;
        long triangles = 0;
        for (int i = 0; i < placed.Count; i++)
        {
            var p = placed[i];
            if ((p.Flags & WaterPlacedFlags.Changeable) != 0) changeable++;
            if ((p.Flags & WaterPlacedFlags.InitiallyHidden) != 0) hidden++;
            if ((p.Flags & WaterPlacedFlags.Tilted) != 0) tilted++;
            placedTypes.Add(p.Type);
            triangles += p.TriangleCount;
        }
        census.PlacedTypes = placedTypes.Count;
        census.PlacedRefs = placed.Count;
        census.PlacedChangeable = changeable;
        census.PlacedHidden = hidden;
        census.PlacedTilted = tilted;
        census.PlacedTriangles = triangles;
    }

    public static string FormatStepsCsv(IReadOnlyList<WaterStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var sb = new StringBuilder(StepsCsvHeader);
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            sb.Append(string.Create(CultureInfo.InvariantCulture,
                $"{s.X},{s.Y},{s.NeighbourX},{s.NeighbourY},{s.Height},{s.NeighbourHeight},{s.ExposedSamples}\n"));
        }
        return sb.ToString();
    }
}
