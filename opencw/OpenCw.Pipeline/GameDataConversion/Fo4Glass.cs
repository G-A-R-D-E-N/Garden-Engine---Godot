using OpenCommonwealth.Services.Terrain;

namespace OpenCommonwealth.Services.Materials.OpenPbr.Fo4;

public readonly record struct Fo4GlassStats(float MeanCoverage, float TintR, float TintG, float TintB, float ClearFraction = 0f)
{
    public static readonly Fo4GlassStats Covered = new(1f, 1f, 1f, 1f);

    public Fo4GlassStats Tinted(float[] baseColor) => this with
    {
        TintR = TintR * Fo4Glass.Linear(baseColor.Length > 0 ? baseColor[0] : 1f),
        TintG = TintG * Fo4Glass.Linear(baseColor.Length > 1 ? baseColor[1] : 1f),
        TintB = TintB * Fo4Glass.Linear(baseColor.Length > 2 ? baseColor[2] : 1f),
    };
}

public static class Fo4Glass
{
    public const float Ior = 1.5f;
    public const string MetaKey = "fo4_glass";
    public const float FrostedBelow = 0.5f;
    public const float FrostedLayerLuminance = 0.18f;
    public const float ColouredSaturation = 0.35f;
    public const float ColouredLayerLuminance = 0.02f;
    public const float ClearCoverage = 0.02f;
    public const float ColouredMaxClear = 0.05f;
    private static readonly string[] Words = ["glass", "window", "windshield", "bottle", "beaker", "jar", "lens", "visor", "screendust"];

    public static bool Is(Fo4MaterialDef def)
        => IsFalloffGlass(def)
           || (def.AlphaMode == Fo4AlphaMode.Blend && def.BlendOp == Fo4BlendOp.Mix
               && !def.Decal && !def.DepthBias && (NamedGlass(def.AlbedoPath) || NamedGlass(def.MaterialPath))
               && (Palette(def) ? def.IsEffect && !string.IsNullOrWhiteSpace(def.GreyscalePath) && (def.EffectPaletteAlpha || !def.UseVertexAlpha || NamedGlassBgem(def.MaterialPath))
                   : !def.UseVertexAlpha || NamedGlassBgem(def.MaterialPath)));

    private static bool NamedGlassBgem(string? materialPath)
        => !string.IsNullOrWhiteSpace(materialPath)
           && materialPath.EndsWith(".bgem", StringComparison.OrdinalIgnoreCase)
           && NamedGlass(materialPath);

    public static bool Palette(Fo4MaterialDef def) => def.EffectPaletteColor || def.EffectPaletteAlpha;

    public static bool OutranksTableRow(Fo4MaterialDef def) => NamedGlass(def.AlbedoPath);

    public static bool NamedGlass(string? texturePath)
    {
        if (string.IsNullOrWhiteSpace(texturePath)) return false;
        var path = texturePath.Replace('\\', '/').ToLowerInvariant();
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.Contains("decal") || name.EndsWith("lod") || name.EndsWith("lod_d") || path.Contains("/lod/")) return false;
        foreach (var word in Words)
            for (int at = name.IndexOf(word, StringComparison.Ordinal); at >= 0; at = name.IndexOf(word, at + 1, StringComparison.Ordinal))
                if (!NotGlassAfter(word, name[(at + word.Length)..])) return true;
        return false;
    }

    private static readonly Dictionary<string, string[]> NotGlassNext = new()
    {
        ["window"] = ["sill", "frame", "trim", "brokentrim", "plywood", "metal", "shutter", "board", "box", "ledge"],
        ["bottle"] = ["cap", "label"],
        ["lens"] = ["flare", "glow"],
    };

    private static bool NotGlassAfter(string word, string rest)
    {
        if (!NotGlassNext.TryGetValue(word, out var next)) return false;
        string plural = rest.StartsWith("es", StringComparison.Ordinal) ? rest[2..] : rest.StartsWith('s') ? rest[1..] : rest;
        return next.Any(n => rest.StartsWith(n, StringComparison.Ordinal) || plural.StartsWith(n, StringComparison.Ordinal));
    }

    public static float Alpha(Fo4MaterialDef def)
        => Palette(def) ? 1f : Math.Clamp(def.IsEffect ? def.BaseColor.Length > 3 ? def.BaseColor[3] : 1f : def.Alpha, 0f, 1f);

    public static float EffectiveFalloffOpacity(Fo4MaterialDef def)
        => Math.Min(Math.Clamp(def.FalloffStartOpacity, 0f, 1f), Math.Clamp(def.FalloffStopOpacity, 0f, 1f));

    public static bool IsFalloffGlass(Fo4MaterialDef def)
        => def.IsEffect
           && def.AlphaMode == Fo4AlphaMode.Blend
           && def.BlendOp == Fo4BlendOp.Mix
           && !def.Decal
           && !def.DepthBias
           && !Palette(def)
           && def.UseFalloff
           && def.EnvMapEnabled
           && !string.IsNullOrWhiteSpace(def.CubePath)
           && EffectiveFalloffOpacity(def) < 1f;

    public static float GlassAlpha(Fo4MaterialDef def)
        => IsFalloffGlass(def) ? EffectiveFalloffOpacity(def) : Alpha(def);

    public static (float Clear, float Covered) TransmissionRange(float alpha) => (1f, 1f - Math.Clamp(alpha, 0f, 1f));

    public static (float Clear, float Covered) TransmissionRange(float alpha, double stopped)
    {
        var (clear, covered) = TransmissionRange(alpha);
        return (Filmed(clear, stopped), Filmed(covered, stopped));
    }

    public static float Filmed(float weight, double stopped) => (float)(1.0 - (1.0 - weight) * stopped);

    public static bool Transmits(Fo4MaterialDef def, bool coverageTexture)
        => coverageTexture || TransmissionRange(Alpha(def)).Covered > 0f;

    public static float Transmittance(float alpha, Fo4GlassStats stats, double stopped = 1.0)
        => (float)(1.0 - Math.Clamp(alpha, 0f, 1f) * stats.MeanCoverage * stopped);

    public static bool Frosted(float transmittance, Fo4GlassStats layer)
        => transmittance < FrostedBelow && Rec709.Luma(layer.TintR, layer.TintG, layer.TintB) >= FrostedLayerLuminance;

    public static bool Coloured(Fo4GlassStats layer)
    {
        float max = MathF.Max(layer.TintR, MathF.Max(layer.TintG, layer.TintB));
        float min = MathF.Min(layer.TintR, MathF.Min(layer.TintG, layer.TintB));
        float luminance = Rec709.Luma(layer.TintR, layer.TintG, layer.TintB);
        return luminance >= ColouredLayerLuminance && max > 0f && (max - min) / max >= ColouredSaturation
               && layer.ClearFraction < ColouredMaxClear;
    }

    public static bool Coloured(Fo4MaterialDef def, Fo4GlassStats layer) => !Palette(def) && Coloured(layer);

    public static (float R, float G, float B) TransmissionTint(Fo4GlassStats layer)
    {
        if (!Coloured(layer)) return (1f, 1f, 1f);
        float max = MathF.Max(layer.TintR, MathF.Max(layer.TintG, layer.TintB));
        return (layer.TintR / max, layer.TintG / max, layer.TintB / max);
    }

    public static Fo4GlassStats Measure(ReadOnlySpan<byte> rgba8, bool alphaIsCoverage)
    {
        int n = rgba8.Length / 4;
        if (n == 0) return Fo4GlassStats.Covered;
        double a = 0, r = 0, g = 0, b = 0;
        int clear = 0;
        for (int i = 0; i < n; i++)
        {
            double w = alphaIsCoverage ? rgba8[i * 4 + 3] / 255.0 : 1.0;
            if (w < ClearCoverage) clear++;
            a += w;
            r += w * Linear(rgba8[i * 4] / 255f);
            g += w * Linear(rgba8[i * 4 + 1] / 255f);
            b += w * Linear(rgba8[i * 4 + 2] / 255f);
        }
        if (a <= 0) return new Fo4GlassStats(0f, 1f, 1f, 1f, 1f);
        return new Fo4GlassStats((float)(a / n), (float)(r / a), (float)(g / a), (float)(b / a), (float)clear / n);
    }

    public static float Linear(float srgb)
    {
        float c = Math.Clamp(srgb, 0f, 1f);
        return Srgb.ToLinear(c);
    }
}

public enum SolidGlassClass { Hollow, Filled, Solid }

public sealed record SolidGlassType(string Name, float PerMmR, float PerMmG, float PerMmB, float DepthMm, float Ior, string Source);

public sealed record SolidGlassDiffuser(string Name, float Reflectance, float Transmittance, string Source)
{
    public float Albedo => Reflectance + Transmittance;
    public float Anisotropy => (Transmittance - Reflectance) / (Transmittance + Reflectance);
}

public sealed record SolidGlassDrink(string Name, float PerMmR, float PerMmG, float PerMmB, string Source);

public sealed record SolidGlassRow(string Nif, string Shape, string Part, SolidGlassClass Class, string GlassType, string Drink);

public readonly record struct SolidGlassLook(float R, float G, float B, float DepthM, bool ThinWalled, float Ior);

public static class SolidGlassTable
{
    public const string ResourceName = "solid_glass.tsv";
    public const float GlassIor = 1.5f;
    public const float FilledDepthMm = 10f;
    public const float SolidDepthMm = 3f;
    public const float BeerInnerDiameterMm = 55f;
    public const float BottleInnerDiameterMm = 60f;
    public const string ArtDrink = "art";
    public const string OpalType = "opal-lamp";
    public const string BulbType = "bulb-soft-white";
    public const string XrayType = "xray-acrylic";
    public const string LitBulbType = "bulb-lit";
    public const string LampGlassMeta = "lamp_glass_surfaces";
    public const string ShadowTwinMeta = "glass_shadow_twin";
    public const string ShadowTwinName = "GlassShadowTwin";
    public const string ShadowTwinShaderPath = "res://shaders/glass_shadow_twin.gdshader";
    public const string ShadowTwinSetting = "garden/pbr/glass_shadow_twin";
    public const int MeanChordSteps = 256;

    private const string Oeno = "OENO One 7172, supplement S1 'Glass transmission'";

    public static readonly IReadOnlyList<SolidGlassType> Types =
    [
        new("clear-flint", 0.98933f, 0.98798f, 0.97664f, 3f, GlassIor, Oeno + ", clear (flint) Bordeaux, 3 mm basis"),
        new("lead-crystal", 0.98933f, 0.98798f, 0.97664f, 3f, 1.56f, "flint per-mm values (no lead-crystal tint data); nD 1.555-1.565 (US5376597A), EU 69/493/EEC nD >= 1.545"),
        new("bulb", 0.98933f, 0.98798f, 0.97664f, 0.6f, GlassIor, "flint per-mm values at a 0.6 mm bulb wall"),
        new("amber-beer", 0.73834f, 0.64505f, 0.25942f, 3f, GlassIor, "Gabriel et al. 2022, Kvasny prumysl 68:679-685 (doi 10.18832/kp2022.68.679), Fig. 1 brown beer bottle, total transmittance traced 380-700 nm, wall taken as the 3 mm basis; luminous 29 %, US3627548A 'normal amber about 33 % at 2 mm'"),
        new("light-amber", 0.72325f, 0.69896f, 0.33948f, 3f, GlassIor, Oeno + ", light amber Burgundy, 3 mm basis"),
        new("green-bottle-pale", 0.73985f, 0.85327f, 0.68723f, 3f, GlassIor, Oeno + ", green (Hartley), 3 mm basis"),
        new("green-bottle-dark", 0.49962f, 0.61476f, 0.59475f, 3f, GlassIor, Oeno + ", bluish green Alsace, 3 mm basis"),
        new("green-bottle", 0.79929f, 0.73165f, 0.22644f, 3f, GlassIor, "US4312953 olive-green beer-bottle glass at 1/8 inch: DW 575 nm, purity 84.2 %, brightness 33.7 %; gamut-clipped, blue floored at T400"),
        new("georgia-green", 0.82139f, 0.97165f, 0.88428f, 3f, GlassIor, "US3024120 Georgia green DW 515-545 nm, brightness 75 %; purity 6 % from US7094716 (low confidence)"),
        new("red-signal", 0.94603f, 0.01719f, 0.01719f, 1f, GlassIor, "red long-pass glass at 1.7 mm: T450 0, T550 0, T650 0.91"),
        new("frosted-textured", 0.98933f, 0.98798f, 0.97664f, 3f, GlassIor, "flint colour; acid-etched or textured soda-lime total 0.86-0.93, haze 0.44-0.68 (the material keeps its own roughness)"),
    ];

    public static readonly IReadOnlyList<SolidGlassDiffuser> Diffusers =
    [
        new(BulbType, 0.25f, 0.735f, "soft-white silica coat: coat reflectance 25 (US3909649A), light loss about 2 % (lamptech GE 120-100A21QC: 'about 2% decrease'), " +
            "single-pass absorptance A = L (1 - R) = 0.015, T = 1 - R - A; neutral (no spectral data)"),
        new(OpalType, 0.504f, 0.342f, "2.2 mm opal plate: diffuse T 0.342 at 546 nm (JOSA 44(4):340, 1954, Table I), opal glass R 0.504 at 400-420 nm " +
            "(JOSA 47(2):172, Table I); neutral, red taken equal to green, the 436 nm T 0.278 not kept; loss A / (A + T) 0.31 against '25 or 30%' (US2545896A)"),
    ];

    public static readonly IReadOnlyList<SolidGlassDrink> Drinks =
    [
        new("drink-cola", 0.88869f, 0.81566f, 0.68472f, "US10568347 caramel-colour cola at 1 mm: T450 0.67, T550 0.84, T650 0.95"),
        new("drink-beer-pale", 0.98932f, 0.981f, 0.94568f, "deLange 2008 SRM spectrum model, SRM 4, 1 cm"),
        new("drink-beer-ale", 0.98107f, 0.96502f, 0.90224f, "deLange 2008 SRM spectrum model, SRM 7.5, 1 cm"),
        new("drink-beer-stout", 0.92756f, 0.85667f, 0.6522f, "deLange 2008 SRM spectrum model, SRM 35, 1 cm"),
        new("drink-spirits", 0.98468f, 0.97211f, 0.92128f, "Clyne et al. 1993 Scotch malt A520 0.12-0.19 at an assumed 1 cm, beer-model spectral shape (low confidence)"),
    ];

    private static readonly Lazy<Dictionary<(string Nif, string Shape, string Part), SolidGlassRow>> _rows = new(() => Parse(ReadResource()).ToDictionary(r => (r.Nif, r.Shape, r.Part)));
    private static readonly Lazy<HashSet<string>> _nifs = new(() => _rows.Value.Keys.Select(k => k.Nif).ToHashSet(StringComparer.Ordinal));

    public static IReadOnlyCollection<SolidGlassRow> Rows => _rows.Value.Values;

    public static SolidGlassType? Type(string name) => Types.FirstOrDefault(t => t.Name == name);

    public static SolidGlassDrink? Drink(string name) => Drinks.FirstOrDefault(d => d.Name == name);

    public static SolidGlassDiffuser? Diffuser(string name) => Diffusers.FirstOrDefault(d => d.Name == name);

    public static bool Lists(string? nifPath) => !string.IsNullOrEmpty(nifPath) && _nifs.Value.Contains(NifKey(nifPath));

    public static SolidGlassRow? For(string? nifPath, string? shapeName, string? materialPath, string? albedoPath)
    {
        if (string.IsNullOrEmpty(nifPath) || string.IsNullOrEmpty(shapeName)) return null;
        return _rows.Value.TryGetValue((NifKey(nifPath), shapeName, PartKey(materialPath, albedoPath)), out var row) ? row : null;
    }

    public static string? Kept(SolidGlassRow row, bool effect = false)
        => row.Drink == ArtDrink ? "art drink" : row.GlassType == XrayType ? "x-ray box" : row.GlassType == LitBulbType ? "lamp on"
            : effect && Diffuser(row.GlassType) != null ? "effect glow" : null;

    public static string NifKey(string path)
    {
        string p = path.Replace('/', '\\').ToLowerInvariant();
        int at = p.LastIndexOf("meshes\\", StringComparison.Ordinal);
        return (at >= 0 ? p[(at + 7)..] : p).TrimStart('\\');
    }

    public static string PartKey(string? materialPath, string? albedoPath)
        => !string.IsNullOrWhiteSpace(materialPath) ? FileName(materialPath) : "tex:" + FileName(albedoPath ?? "");

    public static SolidGlassLook Look(SolidGlassRow row)
    {
        var type = Type(row.GlassType) ?? throw new InvalidDataException($"solid glass type '{row.GlassType}' is not in the table");
        if (row.Class == SolidGlassClass.Hollow)
            return new(Pow(type.PerMmR, type.DepthMm), Pow(type.PerMmG, type.DepthMm), Pow(type.PerMmB, type.DepthMm), 0f, true, type.Ior);
        if (row.Class == SolidGlassClass.Solid)
            return new(Pow(type.PerMmR, SolidDepthMm), Pow(type.PerMmG, SolidDepthMm), Pow(type.PerMmB, SolidDepthMm), SolidDepthMm / 1000f, false, type.Ior);
        var drink = Drink(row.Drink) ?? throw new InvalidDataException($"filled solid glass row {row.Nif} {row.Shape} has drink '{row.Drink}', not in the table");
        float wallMm = FilledDepthMm * 2f * type.DepthMm / InnerDiameterMm(drink);
        return new(Pow(drink.PerMmR, FilledDepthMm) * Pow(type.PerMmR, wallMm), Pow(drink.PerMmG, FilledDepthMm) * Pow(type.PerMmG, wallMm),
            Pow(drink.PerMmB, FilledDepthMm) * Pow(type.PerMmB, wallMm), FilledDepthMm / 1000f, false, type.Ior);
    }

    public static float ShadowTransmittance(SolidGlassRow row)
    {
        var type = Type(row.GlassType) ?? throw new InvalidDataException($"solid glass type '{row.GlassType}' is not in the table");
        float surface = 1f - Pow((type.Ior - 1f) / (type.Ior + 1f), 2f);
        if (row.Class == SolidGlassClass.Hollow)
        {
            float walls = 2f * type.DepthMm;
            return Luma(Pow(type.PerMmR, walls), Pow(type.PerMmG, walls), Pow(type.PerMmB, walls)) * Pow(surface, 4f);
        }
        if (row.Class == SolidGlassClass.Solid)
            return Luma(Pow(type.PerMmR, SolidDepthMm), Pow(type.PerMmG, SolidDepthMm), Pow(type.PerMmB, SolidDepthMm)) * Pow(surface, 2f);
        var drink = Drink(row.Drink) ?? throw new InvalidDataException($"filled solid glass row {row.Nif} {row.Shape} has drink '{row.Drink}', not in the table");
        float wall = 2f * type.DepthMm, inner = InnerDiameterMm(drink);
        return Luma(Pow(type.PerMmR, wall) * MeanChord(drink.PerMmR, inner), Pow(type.PerMmG, wall) * MeanChord(drink.PerMmG, inner),
            Pow(type.PerMmB, wall) * MeanChord(drink.PerMmB, inner)) * Pow(surface, 2f);
    }

    public static float ShadowCoverage(SolidGlassRow row) => MathF.Round(Math.Clamp(1f - ShadowTransmittance(row), 0f, 1f), 3);

    public static readonly IReadOnlySet<string> LampGlassTypes = new HashSet<string> { "bulb", "red-signal", OpalType, BulbType, XrayType, LitBulbType };

    public static readonly IReadOnlySet<string> BulbTypes = new HashSet<string> { "bulb", BulbType, LitBulbType };

    public static readonly IReadOnlyList<string> LampWords =
        [@"\lightfixtures\", @"\hospitallights\", "lightfixture", "lamp", "lantern", "chandelier", "lightbulb", "sublight", "lightbox", "diamondinnergate", "diamondlights"];

    public static bool CastsTwinShadow(SolidGlassRow row)
        => !LampGlassTypes.Contains(row.GlassType) && !LampWords.Any(w => row.Nif.Contains(w, StringComparison.OrdinalIgnoreCase)
            || row.Shape.Contains(w, StringComparison.OrdinalIgnoreCase) || row.Part.Contains(w, StringComparison.OrdinalIgnoreCase));

    public static float MeanChord(float perMm, float diameterMm)
    {
        double sum = 0;
        for (int i = 0; i < MeanChordSteps; i++)
        {
            double u = -1.0 + (i + 0.5) * 2.0 / MeanChordSteps;
            sum += Math.Pow(perMm, diameterMm * Math.Sqrt(1.0 - u * u));
        }
        return (float)(sum / MeanChordSteps);
    }

    private static float Luma(float r, float g, float b) => 0.2126f * r + 0.7152f * g + 0.0722f * b;

    public static float InnerDiameterMm(SolidGlassDrink drink)
        => drink.Name.StartsWith("drink-beer", StringComparison.Ordinal) ? BeerInnerDiameterMm : BottleInnerDiameterMm;

    public static List<SolidGlassRow> Parse(string text)
    {
        var rows = new List<SolidGlassRow>();
        foreach (string raw in text.Split('\n').Skip(1))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            var p = line.Split('\t');
            if (p.Length < 6) throw new InvalidDataException($"solid glass row has {p.Length} columns: {line}");
            var cls = p[3] switch
            {
                "hollow" => SolidGlassClass.Hollow,
                "filled" => SolidGlassClass.Filled,
                "solid" => SolidGlassClass.Solid,
                _ => throw new InvalidDataException($"solid glass class '{p[3]}' in: {line}"),
            };
            rows.Add(new SolidGlassRow(NifKey(p[0]), p[1], p[2], cls, p[4], p[5]));
        }
        return rows;
    }

    private static string ReadResource()
    {
        var assembly = typeof(SolidGlassTable).Assembly;
        string? name = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("." + ResourceName, StringComparison.Ordinal));
        if (name == null) return "";
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string FileName(string path)
    {
        string p = path.Replace('/', '\\');
        return p[(p.LastIndexOf('\\') + 1)..].ToLowerInvariant();
    }

    private static float Pow(float b, float e) => (float)Math.Pow(b, e);

    public static string Describe(SolidGlassRow row)
        => $"{row.Nif} {row.Shape} {row.Part} {row.Class} {row.GlassType} {row.Drink}";
}
