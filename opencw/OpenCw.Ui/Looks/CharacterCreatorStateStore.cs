using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Looks;

internal sealed class CharacterCreatorStateStore
{
    private readonly Dictionary<FaceMorphRegion, FaceMorphRegionState> _faceMorphs = new();
    private readonly Dictionary<CharGenExtraCategory, CharGenExtraLayer> _extras = new();

    internal CharacterCreatorStateStore(CharGenCatalog catalog, CharGenAppearanceState start)
    {
        Sex = CharGenDefaults.NormalizeSex(start.Sex);
        PresetId = ResolveInitialPreset(catalog, Sex, start.PresetId);
        HairFormKey = start.HairFormKey;
        EyebrowFormKey = start.EyebrowFormKey;
        FacialHairFormKey = IsFemale ? null : start.FacialHairFormKey;
        HairColorFormKey = start.HairColorFormKey;
        EyePresetId = start.EyePresetId;
        SkinToneFormKey = start.SkinToneFormKey;
        HairCleared = start.HairCleared;
        EyebrowsCleared = start.EyebrowsCleared;
        FacialHairCleared = !IsFemale && start.FacialHairCleared;
        BodyWeights = BodyTriangleMath.Normalize(start.BodyWeights.Thin, start.BodyWeights.Muscular, start.BodyWeights.Large);

        foreach (var region in Enum.GetValues<FaceMorphRegion>())
        {
            if (start.FaceMorphs.TryGetValue(region, out var saved))
                _faceMorphs[region] = saved.Clamped(catalog.TypesFor(region).Count);
            else
                _faceMorphs[region] = FaceMorphRegionState.Default(region);
        }

        foreach (var layer in start.Extras)
            _extras[layer.Category] = layer with { Opacity = Math.Clamp(layer.Opacity, 0f, 1f) };
    }

    internal string Sex { get; private set; }
    internal bool IsFemale => string.Equals(Sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase);
    internal string PresetId { get; set; }
    internal string? HairFormKey { get; set; }
    internal string? EyebrowFormKey { get; set; }
    internal string? FacialHairFormKey { get; set; }
    internal string? HairColorFormKey { get; set; }
    internal string? EyePresetId { get; set; }
    internal string? SkinToneFormKey { get; set; }
    internal bool HairCleared { get; set; }
    internal bool EyebrowsCleared { get; set; }
    internal bool FacialHairCleared { get; set; }
    internal BodyWeights BodyWeights { get; set; }

    internal void ApplySexChange(string normalizedSex, CharGenCatalog catalog)
    {
        Sex = normalizedSex;
        if (IsFemale)
        {
            FacialHairFormKey = null;
            FacialHairCleared = false;
        }

        var presets = catalog.PresetsFor(Sex);
        if (presets.Count > 0 && !presets.Any(p => string.Equals(p.Id, PresetId, StringComparison.OrdinalIgnoreCase)))
            PresetId = presets[0].Id;

        var hairs = catalog.HairstylesFor(Sex);
        if (HairFormKey is not null && hairs.Count > 0 && !hairs.Any(h => string.Equals(h.FormKey, HairFormKey, StringComparison.OrdinalIgnoreCase)))
            HairFormKey = hairs[0].FormKey;

        var brows = catalog.EyebrowsFor(Sex);
        if (EyebrowFormKey is not null && brows.Count > 0 && !brows.Any(b => string.Equals(b.FormKey, EyebrowFormKey, StringComparison.OrdinalIgnoreCase)))
            EyebrowFormKey = brows[0].FormKey;
    }

    internal void ApplyPresetAppearance(CharGenPresetAppearance appearance, CharGenCatalog catalog)
    {
        if (!string.IsNullOrWhiteSpace(appearance.SkinToneFormKey))
            SkinToneFormKey = appearance.SkinToneFormKey;
        if (appearance.HairFormKey is not null)
        {
            HairFormKey = appearance.HairFormKey;
            HairCleared = false;
        }
        if (appearance.EyebrowFormKey is not null)
        {
            EyebrowFormKey = appearance.EyebrowFormKey;
            EyebrowsCleared = false;
        }
        if (!IsFemale && appearance.FacialHairFormKey is not null)
        {
            FacialHairFormKey = appearance.FacialHairFormKey;
            FacialHairCleared = false;
        }
        if (!string.IsNullOrWhiteSpace(appearance.HairColorFormKey))
            HairColorFormKey = appearance.HairColorFormKey;
        if (appearance.BodyWeights is { } weights)
            BodyWeights = BodyTriangleMath.Normalize(weights.Thin, weights.Muscular, weights.Large);
        if (appearance.Extras is not null)
        {
            _extras.Clear();
            foreach (var layer in appearance.Extras)
                _extras[layer.Category] = layer with { Opacity = Math.Clamp(layer.Opacity, 0f, 1f) };
        }
        if (appearance.FaceMorphs is not null)
        {
            foreach (var pair in appearance.FaceMorphs)
                _faceMorphs[pair.Key] = (pair.Value with { Region = pair.Key })
                    .Clamped(catalog.TypesFor(pair.Key).Count);
        }
    }

    internal FaceMorphRegionState GetFaceMorph(FaceMorphRegion region) =>
        _faceMorphs.TryGetValue(region, out var state) ? state : FaceMorphRegionState.Default(region);

    internal void SetFaceMorph(CharGenCatalog catalog, FaceMorphRegion region, int typeIndex, float position, float scale, float angle)
    {
        var maxTypes = catalog.TypesFor(region).Count;
        _faceMorphs[region] = new FaceMorphRegionState(region, typeIndex, position, scale, angle).Clamped(maxTypes);
    }

    internal void ResetFaceRegion(FaceMorphRegion region) =>
        _faceMorphs[region] = FaceMorphRegionState.Default(region);

    internal CharGenExtraLayer? GetExtra(CharGenExtraCategory category) =>
        _extras.TryGetValue(category, out var layer) ? layer : null;

    internal void SetExtra(CharGenCatalog catalog, CharGenExtraCategory category, string? extraId, string? colorFormKey, float opacity)
    {
        var clampedOpacity = float.IsFinite(opacity) ? Math.Clamp(opacity, 0f, 1f) : 0f;
        if (string.IsNullOrWhiteSpace(extraId) || clampedOpacity <= 0f)
        {
            _extras.Remove(category);
            return;
        }
        var color = !string.IsNullOrWhiteSpace(colorFormKey)
            ? colorFormKey
            : catalog.TintColors.FirstOrDefault()?.FormKey ?? string.Empty;
        _extras[category] = new CharGenExtraLayer(extraId, category, color, clampedOpacity);
    }

    internal void ClearAllExtras() => _extras.Clear();

    internal void Randomize(CharGenCatalog catalog, Random random)
    {
        var presets = catalog.PresetsFor(Sex);
        if (presets.Count > 0)
            PresetId = presets[random.Next(presets.Count)].Id;

        var hairs = catalog.HairstylesFor(Sex);
        if (hairs.Count > 0)
        {
            HairFormKey = hairs[random.Next(hairs.Count)].FormKey;
            HairCleared = false;
        }

        var brows = catalog.EyebrowsFor(Sex);
        if (brows.Count > 0)
        {
            EyebrowFormKey = brows[random.Next(brows.Count)].FormKey;
            EyebrowsCleared = false;
        }

        if (IsFemale)
        {
            FacialHairFormKey = null;
            FacialHairCleared = false;
        }
        else
        {
            var beards = catalog.FacialHairFor(Sex);
            FacialHairFormKey = beards.Count > 0 && random.Next(2) == 0 ? beards[random.Next(beards.Count)].FormKey : null;
            FacialHairCleared = FacialHairFormKey is null;
        }

        if (catalog.HairColors.Count > 0)
            HairColorFormKey = catalog.HairColors[random.Next(catalog.HairColors.Count)].FormKey;

        if (catalog.SkinTones.Count > 0)
            SkinToneFormKey = catalog.SkinTones[random.Next(catalog.SkinTones.Count)].FormKey;

        var r1 = MathF.Sqrt((float)random.NextDouble());
        var r2 = (float)random.NextDouble();
        BodyWeights = BodyTriangleMath.Normalize(1f - r1, r1 * (1f - r2), r1 * r2);

        foreach (var region in Enum.GetValues<FaceMorphRegion>())
        {
            var types = catalog.TypesFor(region);
            var typeIdx = types.Count > 0 ? random.Next(types.Count) : 0;
            var pos = (float)(random.NextDouble() * 0.8 - 0.4);
            var scale = (float)(random.NextDouble() * 0.8 - 0.4);
            var angle = (float)(random.NextDouble() * 0.8 - 0.4);
            _faceMorphs[region] = new FaceMorphRegionState(region, typeIdx, pos, scale, angle).Clamped(types.Count);
        }
    }

    internal bool ResetTo(CharGenAppearanceState opening)
    {
        var prevSex = Sex;
        Sex = opening.Sex;
        PresetId = opening.PresetId;
        HairFormKey = opening.HairFormKey;
        EyebrowFormKey = opening.EyebrowFormKey;
        FacialHairFormKey = IsFemale ? null : opening.FacialHairFormKey;
        HairColorFormKey = opening.HairColorFormKey;
        EyePresetId = opening.EyePresetId;
        SkinToneFormKey = opening.SkinToneFormKey;
        HairCleared = opening.HairCleared;
        EyebrowsCleared = opening.EyebrowsCleared;
        FacialHairCleared = !IsFemale && opening.FacialHairCleared;
        BodyWeights = opening.BodyWeights;
        _faceMorphs.Clear();
        foreach (var region in Enum.GetValues<FaceMorphRegion>())
            _faceMorphs[region] = opening.FaceMorphs.TryGetValue(region, out var saved) ? saved : FaceMorphRegionState.Default(region);
        _extras.Clear();
        foreach (var layer in opening.Extras)
            _extras[layer.Category] = layer;
        return !string.Equals(prevSex, Sex, StringComparison.OrdinalIgnoreCase);
    }

    internal CharGenAppearanceState CaptureState(string playerName) => new(
        Sex,
        playerName,
        PresetId,
        HairFormKey,
        EyebrowFormKey,
        IsFemale ? null : FacialHairFormKey,
        HairColorFormKey,
        BodyWeights,
        new Dictionary<FaceMorphRegion, FaceMorphRegionState>(_faceMorphs),
        _extras.Values.OrderBy(layer => layer.Category).ToArray(),
        EyePresetId,
        SkinToneFormKey,
        HairCleared,
        EyebrowsCleared,
        !IsFemale && FacialHairCleared);

    private static string ResolveInitialPreset(CharGenCatalog catalog, string sex, string? requested)
    {
        var presets = catalog.PresetsFor(sex);
        if (presets.Count == 0)
            return string.IsNullOrWhiteSpace(requested) ? CharGenDefaults.DefaultPresetId : requested;
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var match = presets.FirstOrDefault(p => string.Equals(p.Id, requested, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match.Id;
        }
        return presets[0].Id;
    }
}
