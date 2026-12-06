namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Materials;

public sealed record ActorFaceGenData(
    IReadOnlyList<FaceTintLayer> TintLayers,
    IReadOnlyList<Radicle.Interop.TriMorphWeight> MorphWeights,
    IReadOnlyDictionary<string, string> TriEntriesByMesh)
{
    public float? HairRemap { get; init; }

    public static ActorFaceGenData? FromNpcFaceGen(Radicle.Interop.NpcFaceGen? faceGen)
    {
        if (faceGen == null) return null;
        var hairTint = OpenCommonwealth.NpcHeadParts.HairTintFromColorForm(faceGen.HairColor);
        var facialHairTint = OpenCommonwealth.NpcHeadParts.HairTintFromColorForm(faceGen.FacialHairColor);
        var tintLayers = SkinTintBake.FromNpcFaceGen(
            faceGen.TintLayers,
            skipSkinTone: faceGen.SkinTint is { Length: >= 3 },
            hairTint: hairTint,
            facialHairTint: facialHairTint);
        var morphWeights = NifFaceGenSupport.ExtractTriMorphWeights(faceGen);
        var triByMesh = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in faceGen.HeadParts)
        {
            if (string.IsNullOrWhiteSpace(part.ModelEntry) || part.TriParts.Count == 0) continue;
            var chosen = part.TriParts.FirstOrDefault(t => t.PartType == 2 && !string.IsNullOrWhiteSpace(t.MeshEntry))
                ?? part.TriParts.FirstOrDefault(t => t.PartType == 1 && !string.IsNullOrWhiteSpace(t.MeshEntry))
                ?? part.TriParts.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.MeshEntry));
            if (chosen != null)
                triByMesh[NormalizeMeshKey(part.ModelEntry)] = NormalizeMeshKey(chosen.MeshEntry);
        }
        float? hairRemap = faceGen.HairColor is { IsRemappingIndex: true } hair && float.IsFinite(hair.RemappingIndex)
            ? Math.Clamp(hair.RemappingIndex, 0f, 1f) : null;
        if (tintLayers.Count == 0 && morphWeights.Count == 0 && triByMesh.Count == 0 && hairRemap == null) return null;
        return new ActorFaceGenData(tintLayers, morphWeights, triByMesh) { HairRemap = hairRemap };
    }

    internal static string NormalizeMeshKey(string path)
    {
        var normalized = path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        return normalized.StartsWith("meshes/", StringComparison.Ordinal) || normalized.Length == 0
            ? normalized
            : "meshes/" + normalized;
    }
}

internal static class NifFaceGenSupport
{
    private static readonly string[] FacialHairTokens =
        ["Beard", "Mustache", "Moustache", "FacialHair", "Goatee", "Sideburn", "Stubble", "Lash", "Brow"];

    internal static bool IsPreTintedFace(string? albedoPath) =>
        !string.IsNullOrWhiteSpace(albedoPath)
        && albedoPath.Contains("facecustomization", StringComparison.OrdinalIgnoreCase);

    internal static float[]? PieceSkinTint(Fo4MaterialDef def, float[]? skinTint, float[]? hairTint = null) =>
        def.ShaderType == MaterialResolver.ShaderTypeSkinTint ? ApplySkinTintAlpha(skinTint, def.SkinTintAlpha) ?? def.SkinTintColor
        : def.ShaderType == MaterialResolver.ShaderTypeFace && !IsPreTintedFace(def.AlbedoPath) ? ApplySkinTintAlpha(skinTint, def.SkinTintAlpha)
        : def.ShaderType == MaterialResolver.ShaderTypeHairTint && !IsPaletteHeadHair(def) ? hairTint ?? def.HairTintColor : null;

    internal static bool IsPaletteHeadHair(Fo4MaterialDef def) =>
        def.GrayscaleToPalette && !string.IsNullOrWhiteSpace(def.PalettePath) && IsHeadHairName(def.ShapeName);

    internal static bool IsHeadHairName(string? name) =>
        name is not null && name.Contains("Hair", StringComparison.OrdinalIgnoreCase)
        && !FacialHairTokens.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase));

    internal static void ApplyHairRemap(JArray shapes, float? hairRemap)
    {
        if (hairRemap is not { } remap) return;
        foreach (var shape in shapes.OfType<JObject>())
            if (shape["lighting"] is JObject && IsHeadHairName((string?)shape["name"])) shape["colorRemappingIndex"] = remap;
    }

    internal static float[]? ApplySkinTintAlpha(float[]? tint, float? materialAlpha)
    {
        if (tint == null || tint.Length < 3) return tint;
        if (materialAlpha is not { } alpha || !float.IsFinite(alpha) || alpha <= 0f || alpha >= 1f) return tint;
        float baseAlpha = tint.Length > 3 && float.IsFinite(tint[3]) ? Math.Clamp(tint[3], 0f, 1f) : 1f;
        return new[] { tint[0], tint[1], tint[2], baseAlpha * Math.Clamp(alpha, 0f, 1f) };
    }

    internal static IReadOnlyList<FaceTintLayer>? PieceFaceTintLayers(Fo4MaterialDef def, ActorFaceGenData? faceGen) =>
        def.ShaderType == MaterialResolver.ShaderTypeFace && !IsPreTintedFace(def.AlbedoPath) && faceGen?.TintLayers is { Count: > 0 } layers
            ? layers
            : null;

    internal static IReadOnlyList<Radicle.Interop.TriMorphWeight> ExtractTriMorphWeights(Radicle.Interop.NpcFaceGen faceGen)
    {
        if (faceGen.MorphSliders.Count == 0) return Array.Empty<Radicle.Interop.TriMorphWeight>();
        float intensity = faceGen.FacialMorphIntensity is { } fmin && float.IsFinite(fmin) && fmin > 0f ? fmin : 1f;
        var weights = new List<Radicle.Interop.TriMorphWeight>(faceGen.MorphSliders.Count);
        foreach (var slider in faceGen.MorphSliders)
        {
            if (string.IsNullOrWhiteSpace(slider.TriMorphName) || !float.IsFinite(slider.TriWeight) || slider.TriWeight == 0f)
                continue;
            weights.Add(new Radicle.Interop.TriMorphWeight(slider.TriMorphName, slider.TriWeight * intensity));
        }
        return weights;
    }

    internal static float[]? TryApplyTriMorphs(ReadOnlySpan<byte> triBytes, IReadOnlyList<Radicle.Interop.TriMorphWeight> weights, int expectedPositionFloats)
    {
        if (triBytes.IsEmpty || weights.Count == 0 || expectedPositionFloats <= 0) return null;
        try
        {
            using var tri = Radicle.Interop.TriMorphFile.Read(triBytes);
            var applicable = new List<Radicle.Interop.TriMorphWeight>(weights.Count);
            foreach (var w in weights)
            {
                if (!string.IsNullOrWhiteSpace(w.Name) && float.IsFinite(w.Weight) && w.Weight != 0f && tri.IndexOf(w.Name) >= 0)
                    applicable.Add(w);
            }
            if (applicable.Count == 0) return null;
            var morphed = tri.ApplyMorphs(applicable.ToArray(), WorldScale.Fo4UnitsPerMeter);
            return morphed.Length == expectedPositionFloats ? morphed : null;
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or ArgumentException)
        {
            return null;
        }
    }

    internal static byte[]? ResolveTriBytes(string nifPath, ActorFaceGenData faceGen)
    {
        var key = ActorFaceGenData.NormalizeMeshKey(nifPath);
        string? triEntry = faceGen.TriEntriesByMesh.TryGetValue(key, out var mapped) ? mapped : null;
        if (string.IsNullOrWhiteSpace(triEntry) && key.EndsWith(".nif", StringComparison.OrdinalIgnoreCase))
            triEntry = key[..^4] + ".tri";
        if (string.IsNullOrWhiteSpace(triEntry)) return null;
        return TextureService.FindNifData(triEntry)?.Read();
    }

    internal static (bool Female, string? Race, float[]? SkinTint) ReadFaceGen(string faceGenNif)
    {
        if (!NifService.TryGeo(faceGenNif, out var geo, out var error))
            throw new InvalidDataException($"could not read {faceGenNif}: {error}");
        var shapes = geo!["shapes"] as JArray ?? new JArray();
        string? head = null;
        float[]? tint = null;
        foreach (var shape in shapes.OfType<JObject>())
        {
            var def = MaterialResolver.Resolve(shape, faceGenNif);
            if (def.ShaderType == MaterialResolver.ShaderTypeFace) head ??= (string?)shape["name"];
            tint ??= def.SkinTintColor;
        }
        head ??= shapes.OfType<JObject>().Select(s => (string?)s["name"])
            .FirstOrDefault(n => n != null && n.Contains("Head", StringComparison.OrdinalIgnoreCase));
        if (head == null) throw new InvalidDataException($"{faceGenNif} has no face shape");
        var race = Regex.Replace(head, "Female|Male|Head", "", RegexOptions.IgnoreCase);
        return (head.StartsWith("Female", StringComparison.OrdinalIgnoreCase), race.Length == 0 ? null : race, tint);
    }
}
