using System.Globalization;
using System.Text;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Lighting;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class HlodIndexSpec
{
    public required HlodLayout Layout { get; init; }
    public required double Tau { get; init; }
    public required double TauCull { get; init; }
    public required string SourceHash { get; init; }
    public required string SourceOptions { get; init; }
    public required string MeshesDir { get; init; }
    public required string Foliage { get; init; }
    public required HlodBuildInfo Build { get; init; }
    public int ObjectCount { get; init; }
    public int ModelCount { get; init; }
    public List<HlodMaterial> Materials { get; init; } = new();
    public int TextureLayers { get; init; }
    public int TextureSize { get; init; }
    public int FullTextureLayers { get; init; }
    public int FullTextureSize { get; init; }
    public HlodStandInInfo StandIns { get; init; } = new();
    public HlodSimplifiedInfo Simplified { get; init; } = new();
    public string ObjectsFile { get; init; } = "";
    public string ModelsFile { get; init; } = "";
    public string TexturesFile { get; init; } = "";
    public string FullTexturesFile { get; init; } = "";
}

public sealed class HlodBuildOptionsSpec
{
    public required string SourceOptions { get; init; }
    public bool MeasureErrors { get; init; } = true;
    public bool MatchTones { get; init; } = true;
    public bool BakeAo { get; init; } = true;
    public bool HasGround { get; init; }
    public int TextureSize { get; init; } = HlodConstants.TextureLayerSize;
    public int FullTextureSize { get; init; } = HlodConstants.FullTextureLayerSize;
    public required string OctahedralList { get; init; }
    public int OctahedralMaxLayers { get; init; }
    public StandInFarMode StandInFar { get; init; } = StandInFarMode.Hull;
    public HlodSimplifier Simplifier { get; init; } = HlodSimplifier.Engine;
    public int SimplifiedMaxTriangles { get; init; } = 65536;
    public bool Proxy { get; init; }
    public int ProxyMaxLayers { get; init; } = 896;
    public int ProxyCell { get; init; } = 64;
    public bool AllowDefaultLayers { get; init; }
    public bool OwnFar { get; init; } = true;
    public bool OwnPlants { get; init; } = true;
    public bool Shells { get; init; } = true;
    public int ShellMaxLayers { get; init; } = 128;
    public string TexelAoOptions { get; init; } = "";
    public HlodHoleRule HoleRule { get; init; } = HlodHoleRule.Length;
    public double CoverError { get; init; }
    public double AoRadius { get; init; }
    public double DefaultAoRadius { get; init; }
    public int RefineSteps { get; init; }
    public HlodSimplifier ProxyLadder { get; init; } = HlodSimplifier.Both;
    public bool ProxyFarView { get; init; } = true;
    public bool HasFarLight { get; init; }
    public string? FarLightId { get; init; }
}

public struct HlodAoTotals
{
    public double Sum;
    public long Count;
    public long Zero;
    public long Full;
}

public static class HlodSpecPrep
{
    public const string MissingModelsFile = WorldBuild.MissingModelsFile;

    public const string ReportCsvHeader =
        "base,full_model,status,refs,objects,model,kind,slots,error_m,surface_m,roofline_m,tone_ratio,tone_flags," +
        "lod_albedo,default_white,painted,uv_outside,ao_mean,ao_zero_share,ao_full_share,texels_per_px\n";

    public static void AccumulateAoBytes(ref HlodAoTotals totals, ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            totals.Sum += b / 255.0;
            if (b == 0) totals.Zero++;
            if (b == 255) totals.Full++;
        }
        totals.Count += bytes.Length;
    }

    public static string FormatAoField(long count, double value, string format) =>
        count > 0 ? (value / count).ToString(format, CultureInfo.InvariantCulture) : "";

    public static string FormatReportLine(IEnumerable<string> fields, Func<string, string> escapeCsv)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(escapeCsv);
        return string.Join(',', fields.Select(escapeCsv)) + "\n";
    }

    public static byte OccluderFlags(bool alphaTest, bool cullBack) =>
        (byte)((alphaTest ? OcclusionBvh.AlphaTested : 0) | (cullBack ? 0 : OcclusionBvh.TwoSided));

    public static HlodIndex BuildIndexHeader(HlodIndexSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(spec.Layout);
        return new HlodIndex
        {
            OriginCellX = spec.Layout.OriginCellX,
            OriginCellY = spec.Layout.OriginCellY,
            WidthCells = spec.Layout.WidthCells,
            HeightCells = spec.Layout.HeightCells,
            RootLevel = spec.Layout.RootLevel,
            R0Fo4 = spec.Layout.R0Fo4,
            Band = spec.Layout.Band,
            Tau = spec.Tau,
            TauCull = spec.TauCull,
            ReferenceK = ScreenError.ReferenceProjectionScale,
            SourceHash = spec.SourceHash,
            SourceOptions = spec.SourceOptions,
            MeshesDir = spec.MeshesDir,
            Foliage = spec.Foliage,
            Build = spec.Build,
            ObjectCount = spec.ObjectCount,
            ModelCount = spec.ModelCount,
            Materials = spec.Materials,
            TextureLayers = spec.TextureLayers,
            TextureSize = spec.TextureSize,
            FullTextureLayers = spec.FullTextureLayers,
            FullTextureSize = spec.FullTextureSize,
            StandIns = spec.StandIns,
            Simplified = spec.Simplified,
            ObjectsFile = spec.ObjectsFile,
            ModelsFile = spec.ModelsFile,
            TexturesFile = spec.TexturesFile,
            FullTexturesFile = spec.FullTexturesFile,
        };
    }

    public static string FormatMissingModels(IEnumerable<string> missingModels)
    {
        ArgumentNullException.ThrowIfNull(missingModels);
        var sorted = missingModels.OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        foreach (string path in sorted)
            sb.Append(path).Append('\n');
        return sb.ToString();
    }

    public static string FormatBuildOptions(HlodBuildOptionsSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        static string On(bool value) => value ? "1" : "0";
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(spec.SourceOptions);
        sb.Append(string.Create(inv,
            $" errors {On(spec.MeasureErrors)} tone {On(spec.MatchTones)} ao {On(spec.BakeAo)} ground {On(spec.HasGround)} " +
            $"texture-size {spec.TextureSize} full-texture-size {spec.FullTextureSize} octa-models {spec.OctahedralList} " +
            $"octa-max-layers {spec.OctahedralMaxLayers} standin-far {spec.StandInFar} simplifier {spec.Simplifier} " +
            $"simplified-max-triangles {spec.SimplifiedMaxTriangles} proxy {On(spec.Proxy)} " +
            $"proxy-max-layers {spec.ProxyMaxLayers} proxy-cell {spec.ProxyCell} " +
            $"allow-default-layers {On(spec.AllowDefaultLayers)}"));
        if (spec.OwnFar) sb.Append(" own-far 1");
        sb.Append(string.Create(inv, $" own-plants {On(spec.OwnPlants)} shells {On(spec.Shells)} shell-max-layers {spec.ShellMaxLayers}"));
        sb.Append(spec.TexelAoOptions);
        if (spec.HoleRule == HlodHoleRule.Length) sb.Append(" hole-rule length");
        if (spec.CoverError > 0) sb.Append(" cover-error ").Append(spec.CoverError.ToString("R", inv));
        if (spec.AoRadius != spec.DefaultAoRadius) sb.Append(" ao-radius ").Append(spec.AoRadius.ToString("R", inv));
        if (spec.RefineSteps > 0) sb.Append(" refine ").Append(spec.RefineSteps.ToString(inv));
        if (spec.ProxyLadder != HlodSimplifier.Engine) sb.Append($" proxy-ladder {spec.ProxyLadder}");
        if (!spec.ProxyFarView) sb.Append(" proxy-normal-view");
        if (spec.HasFarLight)
            sb.Append(spec.FarLightId != null ? $" far-light 1 far-light-source {spec.FarLightId}" : " far-light 1");
        return sb.ToString();
    }
}
