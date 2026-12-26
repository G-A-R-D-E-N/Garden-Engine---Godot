using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Looks;

public static class FaceMorphWeights
{
    public const float MaxSculptScaleRatio = 0.25f;
    public const float MaxSculptAngleRadians = 0.26f;

    private readonly record struct MorphChannels(float Weight, float Skew, float Scale, float Angle)
    {
        public static MorphChannels operator +(MorphChannels left, MorphChannels right) =>
            new(left.Weight + right.Weight, left.Skew + right.Skew, left.Scale + right.Scale, left.Angle + right.Angle);
    }

    public static IReadOnlyList<FaceMorphWeight> Resolve(
        CharGenAppearanceState state,
        CharGenCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(catalog);
        var totals = new Dictionary<string, MorphChannels>(StringComparer.Ordinal);
        var order = new List<string>();
        AddPresetWeights(state, catalog, totals, order);
        AddSculptWeights(state, catalog, totals, order);
        return ToWeights(totals, order, catalog.FaceMorphTriFor(state.Sex));
    }

    public static IReadOnlyList<FaceMorphWeight> Resolve(
        IReadOnlyDictionary<FaceMorphRegion, FaceMorphRegionState> morphs,
        IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> regionMorphs)
    {
        ArgumentNullException.ThrowIfNull(morphs);
        ArgumentNullException.ThrowIfNull(regionMorphs);
        var totals = new Dictionary<string, MorphChannels>(StringComparer.Ordinal);
        var order = new List<string>();
        AddSculptWeights(morphs, regionMorphs, totals, order);
        return ToWeights(totals, order);
    }

    public static (float X, float Y, float Z) TransformRegionVertex(
        (float X, float Y, float Z) offset,
        float scaleWeight,
        float angleWeight,
        float influence,
        float seamLock,
        (float X, float Y, float Z) lateralAxis)
    {
        float weight = Math.Clamp(influence, 0f, 1f) * Math.Clamp(seamLock, 0f, 1f);
        if (weight <= 0f) return offset;
        float x = offset.X, y = offset.Y, z = offset.Z;
        if (scaleWeight != 0f && float.IsFinite(scaleWeight))
        {
            float scale = 1f + scaleWeight * MaxSculptScaleRatio * weight;
            x *= scale;
            y *= scale;
            z *= scale;
        }
        if (angleWeight != 0f && float.IsFinite(angleWeight))
        {
            float angle = angleWeight * MaxSculptAngleRadians * weight;
            float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
            float dot = lateralAxis.X * x + lateralAxis.Y * y + lateralAxis.Z * z;
            float cx = lateralAxis.Y * z - lateralAxis.Z * y;
            float cy = lateralAxis.Z * x - lateralAxis.X * z;
            float cz = lateralAxis.X * y - lateralAxis.Y * x;
            float oneMinusCos = 1f - cos;
            x = x * cos + cx * sin + lateralAxis.X * dot * oneMinusCos;
            y = y * cos + cy * sin + lateralAxis.Y * dot * oneMinusCos;
            z = z * cos + cz * sin + lateralAxis.Z * dot * oneMinusCos;
        }
        return (x, y, z);
    }

    public static IReadOnlyDictionary<FaceMorphRegion, FaceMorphRegionState> FromPresetWeights(
        IReadOnlyList<FaceMorphWeight> weights,
        IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> regionMorphs,
        IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> regionTypes)
    {
        ArgumentNullException.ThrowIfNull(weights);
        ArgumentNullException.ThrowIfNull(regionMorphs);
        ArgumentNullException.ThrowIfNull(regionTypes);
        var result = new Dictionary<FaceMorphRegion, FaceMorphRegionState>();
        foreach (var weight in weights)
        {
            if (string.IsNullOrWhiteSpace(weight.Name) || !float.IsFinite(weight.Weight) || weight.Weight == 0f)
                continue;
            if (TryFindRegionMorph(weight.Name.Trim(), regionMorphs, out var region, out int typeIndex))
                result[region] = new FaceMorphRegionState(region, typeIndex, weight.Weight, 0f, 0f) { Shape = weight.Name.Trim() }.Clamped(RegionTypeCount(regionTypes, region));
        }
        return result;
    }

    private static int RegionTypeCount(
        IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> regionTypes,
        FaceMorphRegion region) =>
        regionTypes.TryGetValue(region, out var types) ? types.Count : 0;

    private static bool TryFindRegionMorph(
        string name,
        IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> regionMorphs,
        out FaceMorphRegion region,
        out int typeIndex)
    {
        foreach (var pair in regionMorphs)
        {
            for (int i = 0; i < pair.Value.Count; i++)
            {
                if (string.Equals(pair.Value[i]?.Trim(), name, StringComparison.Ordinal))
                {
                    region = pair.Key;
                    typeIndex = i;
                    return true;
                }
            }
        }
        region = default;
        typeIndex = 0;
        return false;
    }

    private static void AddPresetWeights(
        CharGenAppearanceState state,
        CharGenCatalog catalog,
        Dictionary<string, MorphChannels> totals,
        List<string> order)
    {
        CharGenPreset? preset = null;
        foreach (var candidate in catalog.PresetsFor(state.Sex))
        {
            if (string.Equals(candidate.Id, state.PresetId, StringComparison.OrdinalIgnoreCase))
            {
                preset = candidate;
                break;
            }
        }
        if (preset?.Appearance?.FaceMorphs is { Count: > 0 })
            return;
        if (preset?.Appearance?.MorphWeights is not { Count: > 0 } weights)
            return;
        foreach (var weight in weights)
            Add(totals, order, weight.Name, new MorphChannels(weight.Weight, 0f, weight.Scale, weight.Angle));
    }

    private static void AddSculptWeights(
        CharGenAppearanceState state,
        CharGenCatalog catalog,
        Dictionary<string, MorphChannels> totals,
        List<string> order) =>
        AddSculptWeights(state.FaceMorphs, catalog.RegionMorphsFor(state.Sex), totals, order);

    private static void AddSculptWeights(
        IReadOnlyDictionary<FaceMorphRegion, FaceMorphRegionState> morphs,
        IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> regionMorphs,
        Dictionary<string, MorphChannels> totals,
        List<string> order)
    {
        foreach (var (region, saved) in morphs)
        {
            var morph = saved.Clamped(limit: FaceMorphLimits.ExtendedAxis) with { Region = region };
            if (!morph.HasSculpt || MorphName(morph, regionMorphs) is not { } name)
                continue;
            var (weight, skew) = FaceMorphAsymmetry.Split(morph.Position, morph.Asymmetry);
            Add(totals, order, name, new MorphChannels(weight, skew, morph.Scale, morph.Angle));
        }
    }

    internal static string? MorphName(
        FaceMorphRegionState morph,
        IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> regionMorphs)
    {
        string? name = morph.Shape;
        if (string.IsNullOrWhiteSpace(name) && regionMorphs.TryGetValue(morph.Region, out var names) && names.Count > 0)
            name = names[Math.Clamp(morph.TypeIndex, 0, names.Count - 1)];
        return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }

    private static IReadOnlyList<FaceMorphWeight> ToWeights(
        Dictionary<string, MorphChannels> totals,
        List<string> order,
        string? triPath = null)
    {
        var result = new List<FaceMorphWeight>(order.Count);
        foreach (var name in order)
        {
            var channels = totals[name];
            var (total, skew) = FaceMorphAsymmetry.Held(channels.Weight, channels.Skew);
            var weight = new FaceMorphWeight(name, total, triPath)
            {
                Skew = skew,
                Scale = FaceMorphLimits.ClampAxis(channels.Scale, FaceMorphLimits.ExtendedAxis),
                Angle = FaceMorphLimits.ClampAxis(channels.Angle, FaceMorphLimits.ExtendedAxis),
            };
            if (weight.IsActive)
                result.Add(weight);
        }
        return result;
    }

    private static void Add(
        Dictionary<string, MorphChannels> totals,
        List<string> order,
        string name,
        MorphChannels added)
    {
        if (string.IsNullOrWhiteSpace(name) || !float.IsFinite(added.Weight) || !float.IsFinite(added.Skew)
            || !float.IsFinite(added.Scale) || !float.IsFinite(added.Angle) || added == default)
            return;
        string key = name.Trim();
        if (!totals.ContainsKey(key))
            order.Add(key);
        totals[key] = totals.GetValueOrDefault(key) + added;
    }
}
