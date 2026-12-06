using System.Globalization;
using System.Text;

namespace OpenCommonwealth.Services.WaterBuild;

public sealed record OpticsPresetRow(string Id, string Name, double Chlorophyll, double SuspendedSolids, double Cdom440,
    double SecchiM, double KdPar, double[] Absorption, double[] Scattering, double[] Backscattering, double[] Attenuation,
    double[] DeepColour, double PhaseG, double Caustics = -1.0, bool SourceCoefficients = false);

public static class OpticsPresetTable
{
    public static readonly OpticsPresetRow[] Rows =
    [
        new("boston_harbor", "Boston Inner Harbor, typical summer day", 4.2, 4.2, 0.45, 2.81505, 0.511686,
            new[] { 0.319723, 0.225279, 0.62313 }, new[] { 2.22296, 2.3375, 2.55613 }, new[] { 0.0231633, 0.0247165, 0.0284243 }, new[] { 0.461018, 0.373126, 0.832592 }, new[] { 0.0115322, 0.018795, 0.00609172 }, 0.957177),
        new("boston_harbor_spring", "Inner Harbor, spring run-off", 6.5, 3.6, 0.57, 2.75951, 0.526907,
            new[] { 0.336375, 0.247826, 0.722371 }, new[] { 1.90566, 2.00396, 2.1918 }, new[] { 0.0199903, 0.0213811, 0.0247811 }, new[] { 0.463349, 0.386223, 0.920258 }, new[] { 0.00979502, 0.0147958, 0.00447236 }, 0.957177),
        new("boston_harbor_dorchester", "Dorchester Bay / Neponset", 4.9, 5.6, 0.51, 2.34352, 0.588896,
            new[] { 0.340186, 0.258011, 0.732832 }, new[] { 2.96331, 3.11576, 3.40622 }, new[] { 0.0305668, 0.0324991, 0.0369253 }, new[] { 0.516291, 0.445505, 0.995367 }, new[] { 0.0151, 0.0217764, 0.00660904 }, 0.957177),
        new("boston_harbor_mouth", "Outer harbor / Nantasket Roads", 3.5, 2.4, 0.2, 4.25738, 0.3581,
            new[] { 0.271097, 0.144572, 0.332427 }, new[] { 1.27108, 1.33689, 1.46315 }, new[] { 0.0161828, 0.0173787, 0.0204091 }, new[] { 0.371347, 0.242613, 0.473787 }, new[] { 0.00729741, 0.0202712, 0.00878479 }, 0.950207),
        new("boston_harbor_bloom", "Inner Harbor, summer bloom (assumed chl 20)", 20, 4.5, 0.45, 2.65934, 0.55618,
            new[] { 0.348745, 0.241451, 0.707676 }, new[] { 2.3816, 2.50427, 2.73829 }, new[] { 0.0247497, 0.0263842, 0.030246 }, new[] { 0.497182, 0.398742, 0.938936 }, new[] { 0.0114664, 0.0189227, 0.00551254 }, 0.957177),
        new("boston_after_rain", "Harbor after heavy rain (assumed TSS 12, fresher)", 4.2, 12, 0.77, 1.33443, 0.899447,
            new[] { 0.421802, 0.398047, 1.19073 }, new[] { 6.34777, 6.67349, 7.29237 }, new[] { 0.0644114, 0.0680764, 0.0757868 }, new[] { 0.749014, 0.766506, 1.68937 }, new[] { 0.0293533, 0.0301615, 0.00797052 }, 0.957177),
        new("massachusetts_bay", "Massachusetts Bay offshore (assumed)", 1.2, 0.8, 0.035, 8.25116, 0.173649,
            new[] { 0.228443, 0.0797976, 0.102149 }, new[] { 0.424993, 0.447497, 0.491703 }, new[] { 0.00773657, 0.00850572, 0.0107394 }, new[] { 0.260606, 0.12416, 0.161148 }, new[] { 0.000644837, 0.0179076, 0.0165416 }, 0.936971),
        new("charles_mystic_estuary", "Charles / Mystic estuary (assumed)", 12.0, 7.0, 1.2, 1.20508, 0.984011,
            new[] { 0.469237, 0.463061, 1.43196 }, new[] { 3.70339, 3.89363, 4.2555 }, new[] { 0.0674503, 0.0712193, 0.0790192 }, new[] { 0.810014, 0.856865, 1.97399 }, new[] { 0.0285945, 0.0272873, 0.00668327 }, 0.930639),
        new("new_england_river", "Upland / non-tidal New England river (assumed)", 3.0, 3.0, 0.7, 1.35, 0.88,
            new[] { 0.45, 0.44, 1.38 }, new[] { 2.8, 2.95, 3.22 }, new[] { 0.05, 0.053, 0.059 }, new[] { 0.74, 0.78, 1.82 }, new[] { 0.0245, 0.0235, 0.0058 }, 0.932),
        new("new_england_pond", "Inland kettle pond, tea-stained (assumed)", 6.0, 1.5, 1.0, 2.42492, 0.574211,
            new[] { 0.387046, 0.337137, 1.02105 }, new[] { 0.650497, 0.684375, 0.749778 }, new[] { 0.0104795, 0.011303, 0.0134606 }, new[] { 0.475084, 0.449836, 1.18708 }, new[] { 0.00477129, 0.00567036, 0.00166654 }, 0.940203),
        new("clear_coastal", "Clear coastal water", 0.7, 0.8, 0.03, 9.14934, 0.156745,
            new[] { 0.225321, 0.0767221, 0.0889348 }, new[] { 0.386533, 0.407069, 0.447542 }, new[] { 0.00635202, 0.00705029, 0.00914963 }, new[] { 0.248115, 0.115033, 0.138689 }, new[] { 0.000130323, 0.0153612, 0.0163299 }, 0.943484),
        new("tropical_lagoon", "Tropical lagoon", 0.08, 0.15, 0.004, 24.6322, 0.0655447,
            new[] { 0.212447, 0.058756, 0.0246243 }, new[] { 0.0668362, 0.0710041, 0.0804555 }, new[] { 0.00174646, 0.00220893, 0.00386138 }, new[] { 0.183342, 0.0735775, 0.0396332 }, new[] { 0, 0.00549131, 0.0262818 }, 0.950207),
        new("tannin_river", "Tannin-stained river", 2.0, 2.5, 4.0, 0.819853, 1.12321,
            new[] { 0.811836, 1.07789, 3.65248 }, new[] { 1.20336, 1.26554, 1.38459 }, new[] { 0.0187724, 0.0200204, 0.0229828 }, new[] { 0.888783, 1.33428, 4.00577 }, new[] { 0.00545136, 0.00319341, 0.000689306 }, 0.940203),
        new("mountain_lake", "Mountain lake", 1.0, 0.5, 0.1, 8.36287, 0.183913,
            new[] { 0.23326, 0.0888857, 0.14422 }, new[] { 0.217825, 0.229551, 0.252969 }, new[] { 0.00398939, 0.00448061, 0.00600847 }, new[] { 0.254112, 0.123177, 0.193315 }, new[] { 0.000701275, 0.00826908, 0.00640049 }, 0.940203),
        new("muddy_flood", "Muddy flood water", 8.0, 150.0, 1.5, 0.054565, 13.5446,
            new[] { 1.60636, 2.38345, 6.96638 }, new[] { 103.34, 105.443, 109.237 }, new[] { 2.58422, 2.63708, 2.7331 }, new[] { 12.8569, 14.1637, 20.1445 }, new[] { 0.283156, 0.168444, 0.0500751 }, 0.908412),
        new("fo4_original", "Original Fallout 4 look", 0, 0, 0, 0, 0,
            new double[3], new double[3], new double[3], new double[3], new double[3], 0.35, Caustics: 0.35, SourceCoefficients: true),
        ..HarbourColourRows.Rows,
    ];
}

public static class OpticsPresetWriter
{
    public const string ScriptPath = "res://Services/Worldspace/Water/optics/water_optics_preset.gd";
    public const string FolderResPath = "res://Services/Worldspace/Water/optics";

    public static string SubfolderFor(string id)
    {
        if (id.StartsWith("boston_harbor_season_", StringComparison.Ordinal)) return "harbor_seasonal";
        if (id.StartsWith("boston_", StringComparison.Ordinal) || string.Equals(id, "massachusetts_bay", StringComparison.Ordinal)) return "harbor";
        return "biomes";
    }

    public static string ResourcePath(string id) => $"{FolderResPath}/{SubfolderFor(id)}/{id}.tres";

    public static string Render(OpticsPresetRow row)
    {
        var text = new StringBuilder();
        text.Append("[gd_resource type=\"Resource\" script_class=\"GardenWaterOptics\" load_steps=2 format=3]\n");
        text.Append($"[ext_resource type=\"Script\" path=\"{ScriptPath}\" id=\"1\"]\n");
        text.Append("[resource]\n");
        text.Append("script = ExtResource(\"1\")\n");
        text.Append($"preset_id = \"{row.Id}\"\n");
        text.Append($"display_name = \"{row.Name}\"\n");
        if (row.SourceCoefficients) text.Append("source_coefficients = true\n");
        text.Append($"a_rgb = {Vector(row.Absorption)}\n");
        text.Append($"b_rgb = {Vector(row.Scattering)}\n");
        text.Append($"bb_rgb = {Vector(row.Backscattering)}\n");
        text.Append($"kd_rgb = {Vector(row.Attenuation)}\n");
        text.Append($"deep_colour = {Vector(row.DeepColour)}\n");
        text.Append($"g = {Number(row.PhaseG)}\n");
        if (row.Caustics >= 0.0) text.Append($"caustics = {Number(row.Caustics)}\n");
        text.Append($"secchi_m = {Number(row.SecchiM)}\n");
        text.Append($"kd_par = {Number(row.KdPar)}\n");
        return text.ToString();
    }

    public static IReadOnlyList<string> Sync(string folder, bool checkOnly)
    {
        var differences = new List<string>();
        Directory.CreateDirectory(folder);
        foreach (var row in OpticsPresetTable.Rows)
        {
            var sub = Path.Combine(folder, SubfolderFor(row.Id));
            Directory.CreateDirectory(sub);
            var path = Path.Combine(sub, row.Id + ".tres");
            var wanted = Render(row);
            if (File.Exists(path) && File.ReadAllText(path) == wanted) continue;
            differences.Add(row.Id);
            if (!checkOnly) File.WriteAllText(path, wanted, new UTF8Encoding(false));
        }
        return differences;
    }

    private static string Vector(double[] value) => $"Vector3({Number(value[0])}, {Number(value[1])}, {Number(value[2])})";

    private static string Number(double value) => value.ToString("0.############", CultureInfo.InvariantCulture);
}

internal static class HarbourColourRows
{
    public static readonly OpticsPresetRow[] Rows =
    {
        new("boston_harbor_season_winter", "Inner Harbor, winter mean (Dec-Mar, derived from Taylor 2006 chl and TSS, estuarine CDOM)", 2.8, 3.2, 0.45, 3.19185, 0.463297,
            new[] { 0.307943, 0.209579, 0.573147 }, new[] { 1.69414, 1.78161, 1.94892 }, new[] { 0.0178751, 0.0191575, 0.0223522 }, new[] { 0.424017, 0.331151, 0.745789 }, new[] { 0.00894438, 0.0155284, 0.0052677 }, 0.957177),
        new("boston_harbor_season_winter_rain25", "Inner Harbor, winter mean + 25% rain node (Taylor 2006 chl and TSS, rain end member assumed)", 2.8, 5.15, 0.53, 2.43858, 0.56854,
            new[] { 0.333463, 0.252771, 0.715047 }, new[] { 2.72534, 2.8656, 3.13298 }, new[] { 0.0281871, 0.0299975, 0.0341928 }, new[] { 0.498333, 0.428803, 0.960109 }, new[] { 0.0141408, 0.0204491, 0.00630897 }, 0.957177),
        new("boston_harbor_season_winter_rain50", "Inner Harbor, winter mean + 50% rain node (Taylor 2006 chl and TSS, rain end member assumed)", 2.8, 7.1, 0.61, 1.96793, 0.667416,
            new[] { 0.358983, 0.295963, 0.856947 }, new[] { 3.75654, 3.9496, 4.31704 }, new[] { 0.0384991, 0.0408375, 0.0460334 }, new[] { 0.570826, 0.527001, 1.1744 }, new[] { 0.0189676, 0.0240009, 0.00695642 }, 0.957177),
        new("boston_harbor_season_winter_rain100", "Inner Harbor, winter mean + 100% rain node (Taylor 2006 chl and TSS, rain end member assumed)", 2.8, 11, 0.77, 1.41683, 0.852809,
            new[] { 0.410022, 0.382346, 1.14075 }, new[] { 5.81895, 6.1176, 6.68516 }, new[] { 0.0591232, 0.0625174, 0.0697146 }, new[] { 0.713251, 0.723814, 1.60279 }, new[] { 0.0274995, 0.0287734, 0.00768965 }, 0.957177),
        new("boston_harbor_season_spring", "Inner Harbor, spring mean (Apr-May, derived from Taylor 2006 chl and TSS, estuarine CDOM)", 3, 4, 0.45, 2.89558, 0.498395,
            new[] { 0.314736, 0.220373, 0.604788 }, new[] { 2.11719, 2.22632, 2.43469 }, new[] { 0.0221056, 0.0236047, 0.0272099 }, new[] { 0.450942, 0.362646, 0.805468 }, new[] { 0.0110922, 0.0183042, 0.00604423 }, 0.957177),
        new("boston_harbor_season_spring_rain25", "Inner Harbor, spring mean + 25% rain node (Taylor 2006 chl and TSS, rain end member assumed)", 3, 5.95, 0.53, 2.25835, 0.601197,
            new[] { 0.340255, 0.263565, 0.746688 }, new[] { 3.1484, 3.31032, 3.61875 }, new[] { 0.0324177, 0.0344447, 0.0390505 }, new[] { 0.524633, 0.460631, 1.01974 }, new[] { 0.01618, 0.0226008, 0.00687503 }, 0.957177),
        new("boston_harbor_season_spring_rain50", "Inner Harbor, spring mean + 50% rain node (Taylor 2006 chl and TSS, rain end member assumed)", 3, 7.9, 0.61, 1.84753, 0.699874,
            new[] { 0.365775, 0.306757, 0.888588 }, new[] { 4.1796, 4.39432, 4.80281 }, new[] { 0.0427297, 0.0452847, 0.0508911 }, new[] { 0.596822, 0.559002, 1.23398 }, new[] { 0.0208796, 0.0257399, 0.00739699 }, 0.957177),
        new("boston_harbor_season_spring_rain100", "Inner Harbor, spring mean + 100% rain node (Taylor 2006 chl and TSS, rain end member assumed)", 3, 11.8, 0.77, 1.3527, 0.88561,
            new[] { 0.416814, 0.39314, 1.17239 }, new[] { 6.242, 6.56231, 7.17093 }, new[] { 0.0633537, 0.0669646, 0.0745723 }, new[] { 0.738981, 0.755934, 1.66226 }, new[] { 0.0291686, 0.0300094, 0.00799077 }, 0.957177),
        new("boston_harbor_season_fall", "Inner Harbor, fall mean (Oct-Nov, derived from Taylor 2006 chl and TSS, estuarine CDOM)", 2.5, 4, 0.45, 2.90359, 0.496247,
            new[] { 0.31312, 0.219227, 0.599538 }, new[] { 2.11719, 2.22632, 2.43469 }, new[] { 0.0221056, 0.0236047, 0.0272099 }, new[] { 0.449273, 0.361304, 0.799303 }, new[] { 0.0111342, 0.0183889, 0.006112 }, 0.957177),
        new("boston_harbor_season_fall_rain25", "Inner Harbor, fall mean + 25% rain node (Taylor 2006 chl and TSS, rain end member assumed)", 2.5, 5.95, 0.53, 2.26319, 0.599632,
            new[] { 0.33864, 0.262419, 0.741438 }, new[] { 3.1484, 3.31032, 3.61875 }, new[] { 0.0324177, 0.0344447, 0.0390505 }, new[] { 0.522928, 0.459292, 1.01357 }, new[] { 0.0162442, 0.0226879, 0.00693816 }, 0.957177),
        new("boston_harbor_season_fall_rain50", "Inner Harbor, fall mean + 50% rain node (Taylor 2006 chl and TSS, rain end member assumed)", 2.5, 7.9, 0.61, 1.85073, 0.697753,
            new[] { 0.36416, 0.305611, 0.883338 }, new[] { 4.1796, 4.39432, 4.80281 }, new[] { 0.0427297, 0.0452847, 0.0508911 }, new[] { 0.595089, 0.557669, 1.22781 }, new[] { 0.0209621, 0.0258249, 0.00745442 }, 0.957177),
        new("boston_harbor_season_fall_rain100", "Inner Harbor, fall mean + 100% rain node (Taylor 2006 chl and TSS, rain end member assumed)", 2.5, 11.8, 0.77, 1.35438, 0.882217,
            new[] { 0.415199, 0.391995, 1.16714 }, new[] { 6.242, 6.56231, 7.17093 }, new[] { 0.0633537, 0.0669646, 0.0745723 }, new[] { 0.737212, 0.754614, 1.65609 }, new[] { 0.0292783, 0.0300862, 0.00803806 }, 0.957177),
        new("boston_harbor_rain25", "Boston Inner Harbor, summer + 25% rain node (rain end member assumed)", 4.2, 6.15, 0.53, 2.20837, 0.614023,
            new[] { 0.345243, 0.268471, 0.76503 }, new[] { 3.25416, 3.4215, 3.74019 }, new[] { 0.0334753, 0.0355565, 0.0402649 }, new[] { 0.534655, 0.471178, 1.04686 }, new[] { 0.0165471, 0.0229454, 0.00688486 }, 0.957177),
        new("boston_harbor_rain50", "Boston Inner Harbor, summer + 50% rain node (rain end member assumed)", 4.2, 8.1, 0.61, 1.81372, 0.712875,
            new[] { 0.370763, 0.311663, 0.906931 }, new[] { 4.28536, 4.5055, 4.92425 }, new[] { 0.0437873, 0.0463965, 0.0521055 }, new[] { 0.606837, 0.569575, 1.26109 }, new[] { 0.0211783, 0.0259936, 0.00738935 }, 0.957177),
    };
}
