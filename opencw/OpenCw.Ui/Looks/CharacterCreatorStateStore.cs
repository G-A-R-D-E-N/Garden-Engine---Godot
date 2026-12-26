using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Looks;

internal sealed class CharacterCreatorStateStore
{
    private sealed class ExtraKeyComparer : IEqualityComparer<(CharGenExtraCategory Category, string Id)>
    {
        public static ExtraKeyComparer Instance { get; } = new();
        public bool Equals((CharGenExtraCategory Category, string Id) x, (CharGenExtraCategory Category, string Id) y) =>
            x.Category == y.Category && string.Equals(x.Id, y.Id, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((CharGenExtraCategory Category, string Id) obj) =>
            HashCode.Combine(obj.Category, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Id ?? string.Empty));
    }

    private Dictionary<FaceMorphRegion, FaceMorphRegionState> _faceMorphs = new();
    private Dictionary<(CharGenExtraCategory Category, string Id), CharGenExtraLayer> _extras = new(ExtraKeyComparer.Instance);
    private List<(CharGenExtraCategory Category, string Id)> _extraOrder = new();
    private List<(CharGenExtraCategory Category, CharGenExtraLayer? Detail)> _presetOrder = new();
    private Dictionary<CharGenExtraCategory, CharGenExtraLayer> _presetHeads = new();
    private HashSet<CharGenExtraCategory> _detailsDropped = new();
    private CharacterCreatorStateStore? _otherSex;

    internal CharacterCreatorStateStore(CharGenCatalog catalog, CharGenAppearanceState start)
    {
        Sex = CharGenDefaults.NormalizeSex(start.Sex);
        PresetId = ResolveInitialPreset(catalog, Sex, start.PresetId);
        HairFormKey = start.HairFormKey;
        EyebrowFormKey = start.EyebrowFormKey;
        FacialHairFormKey = IsFemale ? null : start.FacialHairFormKey;
        EyeFormKey = start.EyeFormKey;
        HairColorFormKey = start.HairColorFormKey;
        FacialHairColorFormKey = IsFemale ? null : start.FacialHairColorFormKey;
        EyePresetId = start.EyePresetId;
        EyeFormKey = start.EyeFormKey;
        SkinToneFormKey = start.SkinToneFormKey;
        HairCleared = start.HairCleared;
        EyebrowsCleared = start.EyebrowsCleared;
        FacialHairCleared = !IsFemale && start.FacialHairCleared;
        EyesCleared = start.EyesCleared;
        BodyWeights = BodyTriangleMath.Normalize(start.BodyWeights.Thin, start.BodyWeights.Muscular, start.BodyWeights.Large);

        foreach (var region in Enum.GetValues<FaceMorphRegion>())
        {
            if (start.FaceMorphs.TryGetValue(region, out var saved))
                _faceMorphs[region] = FaceMorphBrowser.Adopt(
                    saved.Clamped(catalog.TypesFor(region, Sex).Count, FaceMorphLimits.ExtendedAxis) with { Region = region }, catalog, Sex);
            else
                _faceMorphs[region] = FaceMorphRegionState.Default(region);
        }

        LoadExtras(start.Extras);
    }

    internal CharacterCreatorStateStore Clone()
    {
        var copy = (CharacterCreatorStateStore)MemberwiseClone();
        copy._faceMorphs = new(_faceMorphs);
        copy._extras = new(_extras, ExtraKeyComparer.Instance);
        copy._extraOrder = new(_extraOrder);
        copy._presetOrder = new(_presetOrder);
        copy._presetHeads = new(_presetHeads);
        copy._detailsDropped = new(_detailsDropped);
        copy._otherSex = _otherSex?.Clone();
        return copy;
    }

    internal string Sex { get; private set; }
    internal bool IsFemale => string.Equals(Sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase);
    internal string PresetId { get; set; }
    internal string? HairFormKey { get; set; }
    internal string? EyebrowFormKey { get; set; }
    internal string? FacialHairFormKey { get; set; }
    internal string? EyeFormKey { get; set; }
    internal string? HairColorFormKey { get; set; }
    internal string? FacialHairColorFormKey { get; set; }
    internal string? EyePresetId { get; set; }
    internal string? SkinToneFormKey { get; set; }
    internal bool HairCleared { get; set; }
    internal bool EyebrowsCleared { get; set; }
    internal bool FacialHairCleared { get; set; }
    internal bool EyesCleared { get; set; }
    internal BodyWeights BodyWeights { get; set; }

    internal CharGenAppearanceState? CaptureOtherSexState(CharGenCatalog catalog) =>
        _otherSex?.CaptureState(catalog.DefaultNameFor(_otherSex.Sex));

    internal CharGenAppearanceState ApplySexChange(string normalizedSex, CharGenCatalog catalog)
    {
        var leaving = Clone();
        leaving._otherSex = null;
        var leavingState = leaving.CaptureState(catalog.DefaultNameFor(leaving.Sex));

        if (_otherSex?.Clone() is { } back)
        {
            Sex = normalizedSex;
            PresetId = back.PresetId;
            HairFormKey = back.HairFormKey;
            EyebrowFormKey = back.EyebrowFormKey;
            FacialHairFormKey = IsFemale ? null : back.FacialHairFormKey;
            FacialHairColorFormKey = IsFemale ? null : back.FacialHairColorFormKey;
            EyeFormKey = back.EyeFormKey;
            HairColorFormKey = back.HairColorFormKey;
            EyePresetId = back.EyePresetId;
            SkinToneFormKey = back.SkinToneFormKey;
            HairCleared = back.HairCleared;
            EyebrowsCleared = back.EyebrowsCleared;
            FacialHairCleared = !IsFemale && back.FacialHairCleared;
            EyesCleared = back.EyesCleared;
            BodyWeights = back.BodyWeights;
            _faceMorphs = new(back._faceMorphs);
            (_extras, _extraOrder, _presetOrder, _presetHeads, _detailsDropped) = (back._extras, back._extraOrder, back._presetOrder, back._presetHeads, back._detailsDropped);
        }
        else
        {
            var opening = catalog.OpeningLook(normalizedSex);
            var presets = catalog.PresetsFor(normalizedSex);
            Sex = normalizedSex;
            PresetId = presets.Count > 0 ? presets[0].Id : opening.PresetId;
            HairFormKey = null;
            EyebrowFormKey = null;
            FacialHairFormKey = null;
            EyeFormKey = null;
            HairColorFormKey = null;
            FacialHairColorFormKey = null;
            EyePresetId = null;
            SkinToneFormKey = null;
            HairCleared = false;
            EyebrowsCleared = false;
            FacialHairCleared = false;
            EyesCleared = false;
            BodyWeights = BodyWeights.Balanced;
            foreach (var region in Enum.GetValues<FaceMorphRegion>())
                _faceMorphs[region] = FaceMorphRegionState.Default(region);
            LoadExtras(opening.Extras);
        }

        _otherSex = leaving;
        return leavingState;
    }

    internal void ApplyPresetAppearance(CharGenPresetAppearance appearance, CharGenCatalog catalog)
    {
        SkinToneFormKey = !string.IsNullOrWhiteSpace(appearance.SkinToneFormKey) ? appearance.SkinToneFormKey : null;
        HairFormKey = !string.IsNullOrWhiteSpace(appearance.HairFormKey) ? appearance.HairFormKey : null;
        HairCleared = false;
        EyebrowFormKey = !string.IsNullOrWhiteSpace(appearance.EyebrowFormKey) ? appearance.EyebrowFormKey : null;
        EyebrowsCleared = false;
        if (IsFemale)
        {
            FacialHairFormKey = null;
            FacialHairColorFormKey = null;
            FacialHairCleared = false;
        }
        else
        {
            FacialHairFormKey = !string.IsNullOrWhiteSpace(appearance.FacialHairFormKey) ? appearance.FacialHairFormKey : null;
            FacialHairCleared = FacialHairFormKey is null;
            FacialHairColorFormKey = !string.IsNullOrWhiteSpace(appearance.FacialHairColorFormKey) ? appearance.FacialHairColorFormKey : null;
        }
        EyeFormKey = !string.IsNullOrWhiteSpace(appearance.EyeFormKey) ? appearance.EyeFormKey : null;
        EyesCleared = false;
        HairColorFormKey = !string.IsNullOrWhiteSpace(appearance.HairColorFormKey) ? appearance.HairColorFormKey : null;
        BodyWeights = appearance.BodyWeights is { } weights
            ? BodyTriangleMath.Normalize(weights.Thin, weights.Muscular, weights.Large)
            : BodyWeights.Balanced;
        LoadExtras(appearance.Extras ?? []);
        foreach (var region in Enum.GetValues<FaceMorphRegion>())
        {
            _faceMorphs[region] = appearance.FaceMorphs is not null && appearance.FaceMorphs.TryGetValue(region, out var presetMorph)
                ? FaceMorphBrowser.Adopt((presetMorph with { Region = region }).Clamped(catalog.TypesFor(region, Sex).Count), catalog, Sex)
                : FaceMorphRegionState.Default(region);
        }
    }

    internal FaceMorphRegionState GetFaceMorph(FaceMorphRegion region) =>
        _faceMorphs.TryGetValue(region, out var state) ? state : FaceMorphRegionState.Default(region);

    internal bool WithinVanilla => _faceMorphs.Values.All(morph => morph == morph.Clamped());

    internal void ClampFaceMorphs()
    {
        foreach (var (region, morph) in _faceMorphs.ToArray())
            _faceMorphs[region] = morph.Clamped();
    }

    internal void SetFaceMorph(CharGenCatalog catalog, FaceMorphRegionState morph, float limit)
    {
        var before = GetFaceMorph(morph.Region);
        var next = morph.Clamped(catalog.TypesFor(morph.Region, Sex).Count, limit);
        if (next.TypeIndex != before.TypeIndex && next.Shape == before.Shape)
            next = next with { Shape = FaceMorphBrowser.MorphAt(catalog, Sex, next.Region, next.TypeIndex) };
        _faceMorphs[morph.Region] = next;
    }

    internal void ResetFaceRegion(FaceMorphRegion region) =>
        _faceMorphs[region] = FaceMorphRegionState.Default(region);

    internal CharGenExtraLayer? GetExtra(CharGenExtraCategory category)
    {
        foreach (var key in _extraOrder)
            if (key.Category == category && _extras.TryGetValue(key, out var layer))
                return layer;
        return null;
    }

    internal IReadOnlyList<CharGenExtraLayer> GetExtras(CharGenExtraCategory category) =>
        CapturedExtras().Where(layer => layer.Category == category).ToList();

    internal CharGenExtraLayer? GetExtraLayer(CharGenExtraCategory category, string extraId)
    {
        if (string.IsNullOrWhiteSpace(extraId)) return null;
        var key = (category, extraId);
        if (_extras.TryGetValue(key, out var layer)) return layer;
        if (!_detailsDropped.Contains(category))
            return _presetOrder.FirstOrDefault(e => e.Category == category && e.Detail is not null && string.Equals(e.Detail.Id, extraId, StringComparison.OrdinalIgnoreCase)).Detail;
        return null;
    }

    internal void SetExtra(CharGenCatalog catalog, CharGenExtraCategory category, string? extraId, string? colorFormKey, float opacity)
    {
        var clampedOpacity = ClampOpacity(opacity);
        RemoveCategoryKeys(category);
        if (!string.IsNullOrWhiteSpace(extraId) && clampedOpacity > 0f)
        {
            var color = colorFormKey ?? DefaultColor(catalog, category, extraId);
            UpsertExtra(new CharGenExtraLayer(extraId, category, color, clampedOpacity));
        }
        MarkPresetDetails(category);
    }

    internal void SetExtraLayer(CharGenCatalog catalog, CharGenExtraCategory category, string extraId, string? colorFormKey, float opacity)
    {
        if (string.IsNullOrWhiteSpace(extraId)) return;
        MaterializePresetDetails(category);
        var key = (category, extraId);
        var clampedOpacity = ClampOpacity(opacity);
        if (clampedOpacity <= 0f)
        {
            _extras.Remove(key);
            _extraOrder.RemoveAll(k => ExtraKeyComparer.Instance.Equals(k, key));
        }
        else
        {
            var color = colorFormKey ?? DefaultColor(catalog, category, extraId);
            UpsertExtra(new CharGenExtraLayer(extraId, category, color, clampedOpacity));
        }
    }

    internal void ClearExtraCategory(CharGenExtraCategory category)
    {
        RemoveCategoryKeys(category);
        _detailsDropped.Add(category);
    }

    private void UpsertExtra(CharGenExtraLayer layer)
    {
        var key = (layer.Category, layer.Id);
        if (!_extras.ContainsKey(key))
            _extraOrder.Add(key);
        _extras[key] = layer;
    }

    private void RemoveCategoryKeys(CharGenExtraCategory category)
    {
        _extraOrder.RemoveAll(k =>
        {
            if (k.Category != category) return false;
            _extras.Remove(k);
            return true;
        });
    }

    private void MaterializePresetDetails(CharGenExtraCategory category)
    {
        if (_detailsDropped.Contains(category)) return;
        foreach (var (cat, detail) in _presetOrder)
            if (cat == category && detail is not null && !_extras.ContainsKey((cat, detail.Id)))
                UpsertExtra(detail);
        _detailsDropped.Add(category);
    }

    private void MarkPresetDetails(CharGenExtraCategory category)
    {
        if (_presetHeads.TryGetValue(category, out var head) && GetExtra(category) is { } now && SamePresetLayer(head, now))
            _detailsDropped.Remove(category);
        else
            _detailsDropped.Add(category);
    }

    internal void ClearAllExtras() => LoadExtras([]);

    private static bool SamePresetLayer(CharGenExtraLayer head, CharGenExtraLayer now) =>
        string.Equals(head.Id, now.Id, StringComparison.OrdinalIgnoreCase)
        && Math.Abs(head.Opacity - now.Opacity) < 1e-4f
        && string.Equals(head.ColorFormKey ?? string.Empty, now.ColorFormKey ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    private string DefaultColor(CharGenCatalog catalog, CharGenExtraCategory category, string extraId) =>
        catalog.ExtrasFor(category, Sex).Concat(catalog.ExtrasFor(category)).FirstOrDefault(o => string.Equals(o.Id, extraId, StringComparison.OrdinalIgnoreCase))?.DefaultColorFormKey ?? string.Empty;

    private CharGenExtraLayer[] CapturedExtras()
    {
        var layers = new List<CharGenExtraLayer>();
        var placed = new HashSet<(CharGenExtraCategory Category, string Id)>(ExtraKeyComparer.Instance);
        foreach (var (category, detail) in _presetOrder)
        {
            if (detail is null)
            {
                var head = _presetHeads.TryGetValue(category, out var h) && _extras.TryGetValue((category, h.Id), out var current)
                    ? current
                    : _detailsDropped.Contains(category) ? GetExtra(category) : null;
                if (head is not null && placed.Add((category, head.Id)))
                    layers.Add(head);
            }
            else if (!_detailsDropped.Contains(category))
            {
                layers.Add(detail);
                placed.Add((category, detail.Id));
            }
        }
        foreach (var key in _extraOrder)
        {
            if (!placed.Contains(key) && _extras.TryGetValue(key, out var layer))
            {
                layers.Add(layer);
                placed.Add(key);
            }
        }
        return layers.ToArray();
    }

    private void LoadExtras(IEnumerable<CharGenExtraLayer> layers)
    {
        _extras.Clear();
        _extraOrder.Clear();
        _presetOrder.Clear();
        _presetHeads.Clear();
        _detailsDropped.Clear();
        foreach (var layer in layers)
        {
            var clamped = layer with { ColorFormKey = layer.ColorFormKey ?? string.Empty, Opacity = ClampOpacity(layer.Opacity) };
            if (_presetHeads.TryAdd(clamped.Category, clamped))
            {
                UpsertExtra(clamped);
                _presetOrder.Add((clamped.Category, null));
            }
            else
            {
                _presetOrder.Add((clamped.Category, clamped));
            }
        }
    }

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
            FacialHairColorFormKey = null;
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
            var types = catalog.TypesFor(region, Sex);
            var typeIdx = types.Count > 0 ? random.Next(types.Count) : 0;
            var pos = (float)(random.NextDouble() * 0.8 - 0.4);
            var scale = (float)(random.NextDouble() * 0.8 - 0.4);
            var angle = (float)(random.NextDouble() * 0.8 - 0.4);
            _faceMorphs[region] = new FaceMorphRegionState(region, typeIdx, pos, scale, angle)
            {
                Shape = FaceMorphBrowser.MorphAt(catalog, Sex, region, typeIdx),
            }.Clamped(types.Count);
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
        EyeFormKey = opening.EyeFormKey;
        HairColorFormKey = opening.HairColorFormKey;
        FacialHairColorFormKey = IsFemale ? null : opening.FacialHairColorFormKey;
        EyePresetId = opening.EyePresetId;
        EyeFormKey = opening.EyeFormKey;
        SkinToneFormKey = opening.SkinToneFormKey;
        HairCleared = opening.HairCleared;
        EyebrowsCleared = opening.EyebrowsCleared;
        FacialHairCleared = !IsFemale && opening.FacialHairCleared;
        EyesCleared = opening.EyesCleared;
        BodyWeights = opening.BodyWeights;
        _faceMorphs.Clear();
        foreach (var region in Enum.GetValues<FaceMorphRegion>())
            _faceMorphs[region] = opening.FaceMorphs.TryGetValue(region, out var saved) ? saved : FaceMorphRegionState.Default(region);
        LoadExtras(opening.Extras);
        _otherSex = null;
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
        CapturedExtras(),
        EyePresetId,
        SkinToneFormKey,
        HairCleared,
        EyebrowsCleared,
        !IsFemale && FacialHairCleared,
        EyeFormKey,
        EyesCleared,
        IsFemale ? null : FacialHairColorFormKey);

    private static float ClampOpacity(float opacity) =>
        float.IsFinite(opacity) ? Math.Clamp(opacity, 0f, 1f) : 0f;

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

    internal CharGenExtraLayer? GetPresetExtra(CharGenExtraCategory category) =>
        _presetHeads.TryGetValue(category, out var head) ? head : null;
}
