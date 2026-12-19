using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Cloth;

public sealed record ClothClassification(
    bool IsCloth,
    ClothMaterialClass MaterialClass,
    ClothPinMode PinMode,
    string RuleId)
{
    public static readonly ClothClassification Rigid = new(false, ClothMaterialClass.Rigid, ClothPinMode.None, "rigid");
}

public static class ClothMaterialClassifier
{
    private static readonly string[] WorldHardExclusions =
    [
        "actors/", "armor/", "clothes/", "weapons/", "pipboy", "markers/",
        "effects/", "precombined/", "landscape/", "signnav", "placard", "flagstone", "curtainwall",
        "redrextawning", "hitextcanopy", "decoaddawning", "trifoldflag",
        "clotheslinepoleonly", "venetianblind", "clothpiles",
    ];

    private static readonly string[] MaterialHardExclusions = ["landscape/", "clothpiles"];

    private static readonly string[] RigidMaterialTokens =
    [
        "metal", "steel", "iron", "aluminum", "chrome", "brass", "copper", "titanium",
        "plate", "pauldron", "helmet", "powerarmor", "combatarmor", "metalarmor",
        "syntharmor", "robot", "concrete", "brick", "wood", "glass", "plastic",
        "stone", "plaster", "tile", "asphalt", "pipe", "cable", "chain", "pole",
        "rod", "frame", "brace", "bracket", "post", "buckle", "rivet", "bolt",
    ];

    private static readonly string[] CurtainTokens =
    [
        "curtain", "curtains", "drape", "drapes", "drapery",
        "showercurtain", "windowcurtain", "bldcurtain",
    ];

    private static readonly string[] FlagPoleTokens =
    [
        "flagwaving", "flagpole", "flag", "flags", "minflag", "bosflag", "dmndflag",
    ];

    private static readonly string[] BannerTokens =
    [
        "banner", "banners", "flagwall", "pennant", "bunting",
        "bannerflagswag", "streetlampbanner",
    ];

    private static readonly string[] TarpTentTokens =
    [
        "tarp", "tarps", "diamondredtarp", "diamondclothtarp", "tent", "tents",
        "beachtent", "raidercamptent", "awning", "shadesail", "sailcloth", "canopy",
    ];

    private static readonly string[] HangingRagTokens =
    [
        "rag", "rags", "dishrag", "hangingcloth", "tablecloth",
        "bedsheet", "clothesline", "tapestry", "hammock",
    ];

    private static readonly string[] SkinTokens =
    [
        "skin", "femalebody", "malebody", "basefemale", "basemale",
        "headhuman", "ghoulbody", "hands", "face",
    ];

    private static readonly string[] LeatherHarnessTokens =
    [
        "leather", "harness", "belt", "strap", "holster", "boot", "boots", "shoe",
        "glove", "gloves", "vaultsuit", "jumpsuit", "rubber", "vinyl", "neoprene", "underarmor",
    ];

    private static readonly string[] HeavyCoatTokens =
    [
        "coat", "trench", "trenchcoat", "duster", "battlecoat", "maxsoncoat", "maxoncoat",
        "prestongarvey", "silvershroud", "courser", "valentine", "hancock",
        "canvas", "denim", "wool", "felt", "burlap",
    ];

    private static readonly string[] LightClothingTokens =
    [
        "skirt", "dress", "robe", "cloak", "cape", "poncho", "cloth", "clothes",
        "fabric", "linen", "cotton", "shirt", "blouse", "scarf", "bandana",
        "apron", "hood", "suit", "outfit", "uniform", "fatigues", "piper",
    ];

    public const float MinFlagSpanMeters = 0.50f;

    public static bool MeetsMinimumWorldSpan(ClothClassification classification, float maxExtentMeters) =>
        classification.PinMode != ClothPinMode.PoleEdge || maxExtentMeters >= MinFlagSpanMeters;

    public static string NormalizePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        string p = value.Trim().Replace('\\', '/').ToLowerInvariant();
        if (p.StartsWith("res://", StringComparison.Ordinal))
            p = p[6..];
        if (p.StartsWith("converted/", StringComparison.Ordinal))
            p = p[10..];
        if (p.StartsWith("data/", StringComparison.Ordinal))
            p = p[5..];
        return p;
    }

    public static ClothClassification ClassifyWorldSurface(
        string? meshPath,
        string? shapeName,
        string? materialPath,
        string? albedoPath,
        bool twoSided)
    {
        string mesh = NormalizePath(meshPath);
        string shape = NormalizePath(shapeName);
        string mat = NormalizePath(materialPath);
        string alb = NormalizePath(albedoPath);

        if (ContainsAnySubstring(mesh, WorldHardExclusions) || ContainsAnySubstring(mat, MaterialHardExclusions)
            || ContainsAnySubstring(alb, MaterialHardExclusions))
            return ClothClassification.Rigid;

        bool rigidMat = HasAnyToken(mat, RigidMaterialTokens) || HasAnyToken(alb, RigidMaterialTokens);
        bool rigidShape = HasAnyToken(shape, RigidMaterialTokens);
        bool fabricMat = HasFabricToken(mat) || HasFabricToken(alb);

        if ((rigidMat || rigidShape) && !fabricMat)
            return ClothClassification.Rigid;

        if (HasTokenInAny(CurtainTokens, mesh, shape, mat))
            return ClassifyWorldCurtain(mesh, shape, fabricMat, twoSided);

        return ClassifyWorldNonCurtain(mesh, shape, mat, twoSided, fabricMat, rigidMat);
    }

    private static bool HasFabricToken(string text) =>
        HasAnyToken(text, LightClothingTokens) || HasAnyToken(text, HeavyCoatTokens)
        || HasAnyToken(text, CurtainTokens) || HasAnyToken(text, TarpTentTokens) || HasAnyToken(text, BannerTokens);

    private static bool HasTokenInAny(IReadOnlyList<string> needles, string a, string b, string c) =>
        HasAnyToken(a, needles) || HasAnyToken(b, needles) || HasAnyToken(c, needles);

    private static ClothClassification ClassifyWorldCurtain(string mesh, string shape, bool fabricMat, bool twoSided)
    {
        bool bareRod = mesh.Contains("curtainrod", StringComparison.Ordinal) && !fabricMat
            && !HasAnyToken(shape, CurtainTokens) && !twoSided;
        return bareRod
            ? ClothClassification.Rigid
            : new ClothClassification(true, ClothMaterialClass.LightCurtainLinen, ClothPinMode.TopEdge, "world-curtain");
    }

    private static ClothClassification ClassifyWorldNonCurtain(
        string mesh, string shape, string mat, bool twoSided, bool fabricMat, bool rigidMat)
    {
        if (HasTokenInAny(BannerTokens, mesh, shape, mat))
            return new ClothClassification(true, ClothMaterialClass.FlagRipstopCotton, ClothPinMode.TopEdge, "world-banner");

        if (HasAnyToken(mesh, FlagPoleTokens) || HasAnyToken(shape, FlagPoleTokens))
            return new ClothClassification(true, ClothMaterialClass.FlagRipstopCotton, ClothPinMode.PoleEdge, "world-flag");

        if (HasTokenInAny(TarpTentTokens, mesh, shape, mat))
            return new ClothClassification(true, ClothMaterialClass.HeavyTarpCanvas, ClothPinMode.CornerRidge, "world-tarp-tent");

        if (HasAnyToken(mesh, HangingRagTokens) || HasAnyToken(shape, HangingRagTokens))
            return new ClothClassification(true, ClothMaterialClass.HangingRagBurlap, ClothPinMode.TwoCornerHang, "world-hanging-rag");

        if (twoSided && fabricMat && !rigidMat)
            return new ClothClassification(true, ClothMaterialClass.LightCurtainLinen, ClothPinMode.TopEdge, "world-twosided-fabric");

        return ClothClassification.Rigid;
    }

    public static ClothClassification ClassifyOutfitSurface(
        string? meshPath,
        string? materialPath,
        string? albedoPath)
    {
        string mesh = NormalizePath(meshPath);
        string mat = NormalizePath(materialPath);
        string alb = NormalizePath(albedoPath);

        if (HasAnyToken(mat, SkinTokens) || HasAnyToken(alb, SkinTokens) || HasAnyToken(mesh, SkinTokens))
            return new ClothClassification(false, ClothMaterialClass.BareSkin, ClothPinMode.None, "outfit-skin");

        if (HasAnyToken(mat, RigidMaterialTokens) || HasAnyToken(alb, RigidMaterialTokens))
            return ClothClassification.Rigid;

        if (HasAnyToken(mat, LeatherHarnessTokens) || HasAnyToken(alb, LeatherHarnessTokens))
            return new ClothClassification(false, ClothMaterialClass.StructuredLeather, ClothPinMode.BoneZoneTagged, "outfit-leather-harness");

        if (HasAnyToken(mesh, HeavyCoatTokens) || HasAnyToken(mat, HeavyCoatTokens) || HasAnyToken(alb, HeavyCoatTokens))
            return new ClothClassification(true, ClothMaterialClass.HeavyCoatWool, ClothPinMode.BoneZoneTagged, "outfit-heavy-coat");

        if (HasAnyToken(mesh, LightClothingTokens) || HasAnyToken(mat, LightClothingTokens) || HasAnyToken(alb, LightClothingTokens))
            return new ClothClassification(true, ClothMaterialClass.LightCurtainLinen, ClothPinMode.BoneZoneTagged, "outfit-light-fabric");

        if (HasAnyToken(mesh, RigidMaterialTokens))
            return ClothClassification.Rigid;

        return new ClothClassification(false, ClothMaterialClass.StructuredLeather, ClothPinMode.BoneZoneTagged, "outfit-default-fitted");
    }

    public static bool HasAnyToken(string normalizedText, IReadOnlyList<string> needles)
    {
        if (string.IsNullOrEmpty(normalizedText))
            return false;

        int len = normalizedText.Length;
        int start = 0;
        while (start < len)
        {
            while (start < len && !IsAlpha(normalizedText[start]))
                start++;
            if (start >= len)
                break;
            int end = start;
            while (end < len && IsAlpha(normalizedText[end]))
                end++;

            ReadOnlySpan<char> word = normalizedText.AsSpan(start, end - start);
            for (int i = 0; i < needles.Count; i++)
            {
                string needle = needles[i];
                if (word.Equals(needle.AsSpan(), StringComparison.Ordinal))
                    return true;
                if (needle.Length >= 4 && (word.StartsWith(needle.AsSpan(), StringComparison.Ordinal)
                    || word.EndsWith(needle.AsSpan(), StringComparison.Ordinal)))
                    return true;
            }
            start = end;
        }
        return false;
    }

    private static bool ContainsAnySubstring(string text, string[] patterns)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        for (int i = 0; i < patterns.Length; i++)
        {
            if (text.Contains(patterns[i], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool IsAlpha(char c) => (c >= 'a' && c <= 'z');
}
