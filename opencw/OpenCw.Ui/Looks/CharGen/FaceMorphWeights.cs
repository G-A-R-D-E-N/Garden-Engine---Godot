using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Looks;

public static class FaceMorphWeights
{
    public static IReadOnlyList<FaceMorphWeight> Resolve(
        CharGenAppearanceState state,
        CharGenCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(catalog);
        var totals = new Dictionary<string, float>(StringComparer.Ordinal);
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
        var totals = new Dictionary<string, float>(StringComparer.Ordinal);
        var order = new List<string>();
        AddSculptWeights(morphs, regionMorphs, totals, order);
        return ToWeights(totals, order);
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
                result[region] = new FaceMorphRegionState(region, typeIndex, weight.Weight, 0f, 0f).Clamped(RegionTypeCount(regionTypes, region));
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
        Dictionary<string, float> totals,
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
            Add(totals, order, weight.Name, weight.Weight);
    }

    private static void AddSculptWeights(
        CharGenAppearanceState state,
        CharGenCatalog catalog,
        Dictionary<string, float> totals,
        List<string> order) =>
        AddSculptWeights(state.FaceMorphs, catalog.FaceRegionMorphs, totals, order);

    private static void AddSculptWeights(
        IReadOnlyDictionary<FaceMorphRegion, FaceMorphRegionState> morphs,
        IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> regionMorphs,
        Dictionary<string, float> totals,
        List<string> order)
    {
        foreach (var pair in morphs)
        {
            if (!regionMorphs.TryGetValue(pair.Key, out var names) || names.Count == 0)
                continue;
            var morph = pair.Value.Clamped(names.Count);
            if (!HasSculpt(morph))
                continue;
            string name = names[morph.TypeIndex];
            if (string.IsNullOrWhiteSpace(name))
                continue;
            Add(totals, order, name.Trim(), SculptTotal(morph));
        }
    }

    private static bool HasSculpt(FaceMorphRegionState morph) =>
        morph.Position != 0f || morph.Scale != 0f || morph.Angle != 0f;

    private static float SculptTotal(FaceMorphRegionState morph)
    {
        var clamped = morph.Clamped();
        return clamped.Position + clamped.Scale + clamped.Angle;
    }

    private static IReadOnlyList<FaceMorphWeight> ToWeights(
        Dictionary<string, float> totals,
        List<string> order,
        string? triPath = null)
    {
        var result = new List<FaceMorphWeight>(order.Count);
        foreach (var name in order)
        {
            float weight = totals[name];
            if (float.IsFinite(weight) && weight != 0f)
                result.Add(new FaceMorphWeight(name, weight, triPath));
        }
        return result;
    }

    private static void Add(
        Dictionary<string, float> totals,
        List<string> order,
        string name,
        float weight)
    {
        if (string.IsNullOrWhiteSpace(name) || !float.IsFinite(weight) || weight == 0f)
            return;
        string key = name.Trim();
        if (!totals.ContainsKey(key))
            order.Add(key);
        totals[key] = totals.GetValueOrDefault(key) + weight;
    }
}
