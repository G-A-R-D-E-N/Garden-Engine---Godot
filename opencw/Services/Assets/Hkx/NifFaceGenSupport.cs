namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Godot;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Materials;

public sealed record ActorFaceGenData(
    IReadOnlyList<FaceTintLayer> TintLayers,
    IReadOnlyList<Radicle.Interop.TriMorphWeight> MorphWeights,
    IReadOnlyDictionary<string, string> TriEntriesByMesh)
{
    public float? HairRemap { get; init; }
    public IReadOnlyDictionary<string, HeadPartTextures> TextureSets { get; init; } = new Dictionary<string, HeadPartTextures>();

    public HeadPartTextures? TextureSetFor(string meshEntry) => TextureSets.GetValueOrDefault(NormalizeMeshKey(meshEntry));

    public static ActorFaceGenData? FromNpcFaceGen(Radicle.Interop.NpcFaceGen? faceGen,
        Func<Radicle.Interop.FormKey, Radicle.Interop.TextureSetInfo?>? readTextureSet = null)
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
        var textureSets = new Dictionary<string, HeadPartTextures>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in faceGen.HeadParts)
        {
            if (!string.IsNullOrWhiteSpace(part.ModelEntry) && part.TextureSet is { } setKey
                && readTextureSet?.Invoke(setKey) is { } set && HeadPartTextures.From(set) is { } textures)
                textureSets.TryAdd(NormalizeMeshKey(part.ModelEntry), textures);
            if (string.IsNullOrWhiteSpace(part.ModelEntry) || part.TriParts.Count == 0) continue;
            var chosen = part.TriParts.FirstOrDefault(t => t.PartType == 2 && !string.IsNullOrWhiteSpace(t.MeshEntry))
                ?? part.TriParts.FirstOrDefault(t => t.PartType == 1 && !string.IsNullOrWhiteSpace(t.MeshEntry))
                ?? part.TriParts.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.MeshEntry));
            if (chosen != null)
                triByMesh[NormalizeMeshKey(part.ModelEntry)] = NormalizeMeshKey(chosen.MeshEntry);
        }
        float? hairRemap = faceGen.HairColor is { IsRemappingIndex: true } hair && float.IsFinite(hair.RemappingIndex)
            ? Math.Clamp(hair.RemappingIndex, 0f, 1f) : null;
        if (tintLayers.Count == 0 && morphWeights.Count == 0 && triByMesh.Count == 0 && hairRemap == null && textureSets.Count == 0) return null;
        return new ActorFaceGenData(tintLayers, morphWeights, triByMesh) { HairRemap = hairRemap, TextureSets = textureSets };
    }

    internal static string NormalizeMeshKey(string path)
    {
        var normalized = path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        return normalized.StartsWith("meshes/", StringComparison.Ordinal) || normalized.Length == 0
            ? normalized
            : "meshes/" + normalized;
    }
}

public sealed record HeadPartTextures(string? Diffuse, string? Normal)
{
    /* Constraint: TXST TX00 diffuse, TX01 normal; TX07 is not carried (baked FaceGen eyes omit it). */
    public static HeadPartTextures? From(Radicle.Interop.TextureSetInfo set)
    {
        var textures = new HeadPartTextures(Slot(set, 0), Slot(set, 1));
        return textures is { Diffuse: null, Normal: null } ? null : textures;
    }

    public void ApplyTo(Fo4MaterialDef def)
    {
        if (def.IsEffect || def.GrayscaleToPalette) return;
        def.AlbedoPath = Pick(Diffuse, def.AlbedoPath);
        def.NormalPath = Pick(Normal, def.NormalPath);
    }

    private static string? Pick(string? set, string? own) =>
        set == null || own != null && NifSkinTextureCache.NormalizeTexturePath(set) == NifSkinTextureCache.NormalizeTexturePath(own) ? own : set;

    private static string? Slot(Radicle.Interop.TextureSetInfo set, int index) => BgsmMerge.Clean(set.Textures.ElementAtOrDefault(index));
}

internal static class NifFaceGenSupport
{
    private const uint F4SF2DoubleSided = 1u << 4;
    internal const float MaxHeadHairAlphaThreshold = 0.18f;
    private const float MaxTriFitResidual = 0.015f;
    private const float MaxTriDuplicateGap = 0.002f;
    internal const float MaxFaceMorphDeltaMeters = 0.025f;

    private static readonly string[] FacialHairTokens =
        ["Beard", "Mustache", "Moustache", "FacialHair", "Goatee", "Sideburn", "Stubble", "Lash", "Brow"];

    private static readonly (int[] Axis, int[] Sign)[] RightHandedFrames = BuildRightHandedFrames();
    internal sealed record TriVertexMap(int[] SourceVertex, int[] Axis, int[] Sign);

    internal static bool IsPreTintedFace(string? albedoPath) =>
        !string.IsNullOrWhiteSpace(albedoPath)
        && albedoPath.Contains("facecustomization", StringComparison.OrdinalIgnoreCase);

    internal static float[]? PieceSkinTint(Fo4MaterialDef def, float[]? skinTint, float[]? hairTint = null)
    {
        if (IsHeadHairName(def.ShapeName))
        {
            def.TwoSided = true;
            if (def.AlphaMode == Fo4AlphaMode.Test && def.AlphaThreshold > MaxHeadHairAlphaThreshold)
                def.AlphaThreshold = MaxHeadHairAlphaThreshold;
        }
        return def.ShaderType == MaterialResolver.ShaderTypeSkinTint ? ApplySkinTintAlpha(skinTint, def.SkinTintAlpha) ?? def.SkinTintColor
            : def.ShaderType == MaterialResolver.ShaderTypeFace && !IsPreTintedFace(def.AlbedoPath) ? ApplySkinTintAlpha(skinTint, def.SkinTintAlpha)
            : def.ShaderType == MaterialResolver.ShaderTypeHairTint && !IsPaletteHeadHair(def) ? hairTint ?? def.HairTintColor : null;
    }

    internal static bool IsPaletteHeadHair(Fo4MaterialDef def) =>
        def.GrayscaleToPalette && !string.IsNullOrWhiteSpace(def.PalettePath) && IsHeadHairName(def.ShapeName);

    internal static bool IsHeadHairName(string? name) =>
        name is not null && name.Contains("Hair", StringComparison.OrdinalIgnoreCase)
        && !FacialHairTokens.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase));

    internal static void ApplyHairRemap(JArray shapes, float? hairRemap)
    {
        int maxThresholdByte = (int)MathF.Round(MaxHeadHairAlphaThreshold * 255f);
        foreach (var shape in shapes.OfType<JObject>())
        {
            if (shape["lighting"] is not JObject lighting || !IsHeadHairName((string?)shape["name"])) continue;
            if (hairRemap is { } remap) shape["colorRemappingIndex"] = remap;
            uint f2 = (uint?)lighting["shaderFlags2"] ?? 0u;
            lighting["shaderFlags2"] = f2 | F4SF2DoubleSided;
            if (shape["alpha"] is JObject alpha && ((bool?)alpha["test"] ?? false)
                && (int?)alpha["threshold"] is { } threshold && threshold > maxThresholdByte)
                alpha["threshold"] = maxThresholdByte;
        }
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

    internal static float[]? TryApplyTriMorphs(ReadOnlySpan<byte> triBytes, IReadOnlyList<Radicle.Interop.TriMorphWeight> weights, float[] baseNifPositions)
    {
        if (triBytes.IsEmpty || weights.Count == 0 || baseNifPositions.Length == 0) return null;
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
            var baseTri = tri.ApplyMorphs(ReadOnlySpan<Radicle.Interop.TriMorphWeight>.Empty, WorldScale.Fo4UnitsPerMeter);
            var morphed = tri.ApplyMorphs(applicable.ToArray(), WorldScale.Fo4UnitsPerMeter);
            return ApplyTriDeltas(baseNifPositions, baseTri, morphed);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or ArgumentException)
        {
            return null;
        }
    }

    internal static float[]? ApplyTriDeltas(float[] baseNifPositions, float[] baseTriPositions, float[] morphedTriPositions)
    {
        if (baseNifPositions.Length == 0
            || baseNifPositions.Length % 3 != 0
            || baseTriPositions.Length == 0
            || baseTriPositions.Length % 3 != 0
            || morphedTriPositions.Length != baseTriPositions.Length)
            return null;

        int nifVertCount = baseNifPositions.Length / 3;
        var nifVerts = new Vector3[nifVertCount];
        for (int v = 0; v < nifVertCount; v++)
            nifVerts[v] = new Vector3(baseNifPositions[v * 3], baseNifPositions[v * 3 + 1], baseNifPositions[v * 3 + 2]);

        var map = TryBuildTriVertexMap(nifVerts, baseTriPositions);
        if (map is null) return null;

        int ax = map.Axis[0], ay = map.Axis[1], az = map.Axis[2];
        int sx = map.Sign[0], sy = map.Sign[1], sz = map.Sign[2];
        float maxSq = MaxFaceMorphDeltaMeters * MaxFaceMorphDeltaMeters;
        var result = new float[baseNifPositions.Length];
        for (int v = 0; v < nifVertCount; v++)
        {
            int src = map.SourceVertex[v] * 3;
            float dx = sx * (morphedTriPositions[src + ax] - baseTriPositions[src + ax]);
            float dy = sy * (morphedTriPositions[src + ay] - baseTriPositions[src + ay]);
            float dz = sz * (morphedTriPositions[src + az] - baseTriPositions[src + az]);
            if (!float.IsFinite(dx) || !float.IsFinite(dy) || !float.IsFinite(dz)) return null;
            float lenSq = dx * dx + dy * dy + dz * dz;
            if (lenSq > maxSq)
            {
                float scale = MaxFaceMorphDeltaMeters / MathF.Sqrt(lenSq);
                dx *= scale;
                dy *= scale;
                dz *= scale;
            }
            int o = v * 3;
            result[o] = baseNifPositions[o] + dx;
            result[o + 1] = baseNifPositions[o + 1] + dy;
            result[o + 2] = baseNifPositions[o + 2] + dz;
        }
        return result;
    }

    internal static FaceTriSource? OpenTri(ReadOnlySpan<byte> triBytes)
    {
        if (triBytes.IsEmpty)
            return null;
        try
        {
            var tri = Radicle.Interop.TriMorphFile.Read(triBytes);
            return new FaceTriSource(tri);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    internal sealed class FaceTriSource : IDisposable
    {
        private readonly Radicle.Interop.TriMorphFile _tri;

        internal FaceTriSource(Radicle.Interop.TriMorphFile tri)
        {
            _tri = tri;
            BasePositions = tri.Positions(WorldScale.Fo4UnitsPerMeter);
            MorphNames = tri.MorphNames;
        }

        internal float[] BasePositions { get; }

        internal IReadOnlyList<string> MorphNames { get; }

        internal int IndexOf(string name) => _tri.IndexOf(name);

        internal float[] Deltas(int triIndex) => _tri.Deltas(triIndex, WorldScale.Fo4UnitsPerMeter);

        public void Dispose()
        {
            _tri.Dispose();
        }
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

    internal static TriVertexMap? TryBuildTriVertexMap(Vector3[] meshVerts, float[] triBasePositions)
    {
        int partCount = meshVerts.Length;
        int triCount = triBasePositions.Length / 3;
        if (triCount <= 0 || triBasePositions.Length % 3 != 0 || partCount < triCount || partCount > triCount * 4) return null;

        int[]? bestAxis = null;
        int[]? bestSign = null;
        float bestResidual = float.PositiveInfinity;

        foreach (var (axis, sign) in RightHandedFrames)
        {
            float residual = MeanTriResidual(meshVerts, triBasePositions, triCount, axis, sign);
            if (residual < bestResidual)
            {
                bestResidual = residual;
                bestAxis = axis;
                bestSign = sign;
            }
        }

        if (bestAxis is null || bestSign is null || !(bestResidual <= MaxTriFitResidual))
            return null;

        var source = new int[partCount];
        for (int v = 0; v < triCount; v++) source[v] = v;
        double maxGapSq = (double)MaxTriDuplicateGap * MaxTriDuplicateGap;
        for (int v = triCount; v < partCount; v++)
        {
            var pv = meshVerts[v];
            int nearest = -1;
            double gapSq = double.MaxValue;
            for (int i = 0; i < triCount; i++)
            {
                double d = pv.DistanceSquaredTo(meshVerts[i]);
                if (d < gapSq) { gapSq = d; nearest = i; }
            }
            if (nearest < 0 || gapSq > maxGapSq) return null;
            source[v] = nearest;
        }

        return new TriVertexMap(source, bestAxis, bestSign);
    }

    private static float MeanTriResidual(Vector3[] part, float[] tri, int count, int[] axis, int[] sign)
    {
        double shiftX = 0, shiftY = 0, shiftZ = 0;
        int ax = axis[0], ay = axis[1], az = axis[2];
        int sx = sign[0], sy = sign[1], sz = sign[2];
        for (int v = 0; v < count; v++)
        {
            int o = v * 3;
            shiftX += part[v].X - sx * tri[o + ax];
            shiftY += part[v].Y - sy * tri[o + ay];
            shiftZ += part[v].Z - sz * tri[o + az];
        }
        shiftX /= count;
        shiftY /= count;
        shiftZ /= count;
        double sum = 0;
        for (int v = 0; v < count; v++)
        {
            int o = v * 3;
            double dx = part[v].X - sx * tri[o + ax] - shiftX;
            double dy = part[v].Y - sy * tri[o + ay] - shiftY;
            double dz = part[v].Z - sz * tri[o + az] - shiftZ;
            sum += Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        return (float)(sum / count);
    }

    private static (int[] Axis, int[] Sign)[] BuildRightHandedFrames()
    {
        var frames = new List<(int[], int[])>(24);
        int[][] perms = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        int[] parity = [1, -1, -1, 1, 1, -1];
        for (int p = 0; p < perms.Length; p++)
            for (int bits = 0; bits < 8; bits++)
            {
                int[] sign = [(bits & 1) != 0 ? -1 : 1, (bits & 2) != 0 ? -1 : 1, (bits & 4) != 0 ? -1 : 1];
                if (parity[p] * sign[0] * sign[1] * sign[2] == 1) frames.Add((perms[p], sign));
            }
        return frames.ToArray();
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
