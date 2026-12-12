using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Looks;

internal sealed record CharGenCatalogData(
    IReadOnlyList<CharGenPreset> MalePresets,
    IReadOnlyList<CharGenPreset> FemalePresets,
    IReadOnlyList<CharGenHeadPartOption> Hairstyles,
    IReadOnlyList<CharGenHeadPartOption> Eyebrows,
    IReadOnlyList<CharGenHeadPartOption> FacialHair,
    IReadOnlyList<CharGenColorSwatch> HairColors,
    IReadOnlyList<CharGenColorSwatch> TintColors,
    IReadOnlyList<CharGenExtraOption> Extras,
    IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> FaceRegionTypes,
    IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> FaceRegionMorphs,
    IReadOnlyDictionary<FaceMorphRegion, string> RegionNames,
    IReadOnlyList<CharGenColorSwatch> SkinTones);

internal static class CharGenRadicleReader
{
    private const uint HeadPartMaleFlag = 0x02;
    private const uint HeadPartFemaleFlag = 0x04;
    private const uint HeadPartExtraFlag = 0x08;
    private const uint HeadPartHairType = 3;
    private const uint HeadPartFacialHairType = 4;
    private const uint HeadPartEyebrowsType = 6;
    private const ushort SlotSkinTone = CharGenRadicleCodec.SlotSkinTone;
    private const ushort SlotBrows = CharGenRadicleCodec.SlotBrows;

    private sealed class CatalogState
    {
        public List<CharGenPreset> MalePresets { get; } = new();
        public List<CharGenPreset> FemalePresets { get; } = new();
        public List<CharGenExtraOption> Extras { get; } = new();
        public HashSet<(CharGenExtraCategory Category, int TintIndex)> SeenExtras { get; } = new();
        public Dictionary<FaceMorphRegion, List<string>> RegionTypes { get; } = InitRegions();
        public Dictionary<FaceMorphRegion, List<string>> RegionMorphs { get; } = InitRegions();
        public Dictionary<FaceMorphRegion, string> RegionNames { get; } = new();
        public List<CharGenHeadPartOption> Hairstyles { get; } = new();
        public List<CharGenHeadPartOption> Eyebrows { get; } = new();
        public List<CharGenHeadPartOption> FacialHair { get; } = new();
        public HashSet<string> SeenHeadParts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<CharGenColorSwatch> HairColors { get; } = new();
        public List<CharGenColorSwatch> TintColors { get; } = new();
        public List<CharGenColorSwatch> SkinTones { get; } = new();
        public HashSet<string> SeenHairColors { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenTintColors { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenSkinTones { get; } = new(StringComparer.OrdinalIgnoreCase);

        private static Dictionary<FaceMorphRegion, List<string>> InitRegions()
        {
            var map = new Dictionary<FaceMorphRegion, List<string>>();
            foreach (var region in Enum.GetValues<FaceMorphRegion>())
                map[region] = new List<string>();
            return map;
        }
    }

    private static readonly Dictionary<uint, Func<CatalogState, List<CharGenHeadPartOption>>> HeadPartTargets = new()
    {
        [HeadPartHairType] = static state => state.Hairstyles,
        [HeadPartEyebrowsType] = static state => state.Eyebrows,
        [HeadPartFacialHairType] = static state => state.FacialHair,
    };

    internal static CharGenCatalogData Read(ICharGenRecordDoorway doorway)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        var state = new CatalogState();

        var raceKey = doorway.PlayableRaceKey();
        if (!string.IsNullOrEmpty(raceKey) && doorway.ReadRaceFaceGen(raceKey) is { } raceRow)
        {
            if (raceRow.Male is { } maleFg)
                MergeRaceFaceGen(doorway, raceRow.PluginIndex, maleFg, female: false, state);
            if (raceRow.Female is { } femaleFg)
                MergeRaceFaceGen(doorway, raceRow.PluginIndex, femaleFg, female: true, state);
        }

        ReadHeadParts(doorway, state);
        ReadColorForms(doorway, state);

        if (state.HairColors.Count == 0 && state.TintColors.Count > 0)
            state.HairColors.AddRange(state.TintColors);

        if (!string.IsNullOrEmpty(raceKey))
        {
            ExtractPresets(doorway, raceKey, "RPRM", state.MalePresets, state);
            ExtractPresets(doorway, raceKey, "RPRF", state.FemalePresets, state);
        }

        state.Hairstyles.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        state.Eyebrows.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        state.FacialHair.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        state.HairColors.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        state.TintColors.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        state.Extras.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));

        var readonlyRegions = state.RegionTypes.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        var readonlyMorphs = state.RegionMorphs.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value.Distinct(StringComparer.OrdinalIgnoreCase).ToList());

        return new CharGenCatalogData(
            state.MalePresets, state.FemalePresets, state.Hairstyles, state.Eyebrows, state.FacialHair,
            state.HairColors, state.TintColors, state.Extras, readonlyRegions, readonlyMorphs, state.RegionNames, state.SkinTones);
    }

    private static void ReadHeadParts(ICharGenRecordDoorway doorway, CatalogState state)
    {
        foreach (var row in doorway.ReadHeadParts())
        {
            if (!state.SeenHeadParts.Add(row.FormKey)) continue;
            var male = (row.Flags & HeadPartMaleFlag) != 0;
            var female = (row.Flags & HeadPartFemaleFlag) != 0;
            if (!male && !female) { male = true; female = true; }
            AddHeadPartOption(new CharGenHeadPartOption(row.FormKey, row.DisplayName, row.Type, male, female, row.Mesh), state);
        }
    }

    private static void ReadColorForms(ICharGenRecordDoorway doorway, CatalogState state)
    {
        foreach (var row in doorway.ReadColorForms())
        {
            var (r, g, b) = DecodeColor(row.Flags, row.ColorIndex);
            var swatch = new CharGenColorSwatch(row.FormKey, row.DisplayName, r, g, b);
            if (state.SeenTintColors.Add(row.FormKey)) state.TintColors.Add(swatch);
            if ((row.Flags & CharGenRadicleCodec.ColorFormRemappingIndexFlag) != 0
                && state.SeenHairColors.Add(row.FormKey))
                state.HairColors.Add(swatch);
        }
    }

    private static (float R, float G, float B) DecodeColor(uint flags, uint colorIndex)
    {
        if ((flags & CharGenRadicleCodec.ColorFormRemappingIndexFlag) != 0)
            return CharGenRadicleCodec.RemappingColor(BitConverter.Int32BitsToSingle(unchecked((int)colorIndex)));
        return ((colorIndex & 0xff) / 255f, ((colorIndex >> 8) & 0xff) / 255f, ((colorIndex >> 16) & 0xff) / 255f);
    }

    private static void MergeRaceFaceGen(
        ICharGenRecordDoorway doorway,
        int racePluginIndex,
        RaceFaceGen raceFg,
        bool female,
        CatalogState state)
    {
        if (raceFg.DefaultHairColor is { } defaultHair)
        {
            var swatch = CharGenRadicleCodec.SwatchFromColorForm(defaultHair);
            if (state.SeenTintColors.Add(swatch.FormKey)) state.TintColors.Add(swatch);
            if (state.SeenHairColors.Add(swatch.FormKey)) state.HairColors.Add(swatch);
        }

        MergeMorphGroups(doorway, racePluginIndex, raceFg, state);
        MergeTintLayers(doorway, racePluginIndex, raceFg, female, state);
        MergeDefaultHeadParts(doorway, raceFg, state);
    }

    private static void MergeMorphGroups(
        ICharGenRecordDoorway doorway,
        int racePluginIndex,
        RaceFaceGen raceFg,
        CatalogState state)
    {
        foreach (var group in raceFg.MorphGroups)
        {
            if (CharGenRadicleCodec.TryMapMorphRegion(group.Name) is not { } region) continue;
            var list = state.RegionTypes[region];
            if (!string.IsNullOrWhiteSpace(group.Name))
                state.RegionNames.TryAdd(region, group.Name.Trim());
            var morphs = state.RegionMorphs[region];
            foreach (var preset in group.Presets)
            {
                var label = doorway.ResolveLocalizedLabel(racePluginIndex, "RACE", "MPPN", preset.Name, preset.NameStringId);
                if (string.IsNullOrWhiteSpace(label)) label = preset.MorphName;
                if (!string.IsNullOrWhiteSpace(label)) list.Add(label.Trim());
                if (!string.IsNullOrWhiteSpace(preset.MorphName)) morphs.Add(preset.MorphName.Trim());
            }
        }
    }

    private static void MergeTintLayers(
        ICharGenRecordDoorway doorway,
        int racePluginIndex,
        RaceFaceGen raceFg,
        bool female,
        CatalogState state)
    {
        foreach (var layer in raceFg.TintLayers)
        {
            var label = doorway.ResolveLocalizedLabel(racePluginIndex, "RACE", "TTGP", layer.GroupName, layer.GroupNameStringId);
            if (string.IsNullOrWhiteSpace(label))
                label = string.Create(CultureInfo.InvariantCulture, $"Tint {layer.Index}");
            bool isSkinTone = layer.Slot == SlotSkinTone || label.Equals("Skin Tone", StringComparison.OrdinalIgnoreCase);
            if (layer.Slot == SlotBrows)
            {
                AddOrMergeTintBrow(state.Eyebrows, layer, label, female);
            }
            else if (!isSkinTone)
            {
                var category = CharGenRadicleCodec.ClassifyExtraCategory(label, layer.CategoryIndex);
                var maskTexture = layer.MaskTextures.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) ?? string.Empty;
                if (state.SeenExtras.Add((category, layer.Index)))
                    state.Extras.Add(new CharGenExtraOption(
                        string.Create(CultureInfo.InvariantCulture, $"tint_{layer.Index}"),
                        label.Trim(), category, layer.Index, maskTexture, layer.BlendOp, layer.Slot));
            }
            MergeTemplateColors(doorway, layer, isSkinTone, state);
        }
    }

    private static void MergeTemplateColors(
        ICharGenRecordDoorway doorway,
        RaceTintLayer layer,
        bool isSkinTone,
        CatalogState state)
    {
        foreach (var tc in layer.TemplateColors)
        {
            if (tc.ColorForm is not { } cfKey) continue;
            var keyText = CharGenRadicleCodec.FormatFormKey(cfKey);
            var (r, g, b) = CharGenRadicleCodec.ColorFromTemplate(tc);
            var name = doorway.ResolveDisplayName(cfKey, keyText);
            var swatch = new CharGenColorSwatch(keyText, name, r, g, b, Math.Clamp(tc.Alpha, 0f, 1f));
            if (isSkinTone)
            {
                if (state.SeenSkinTones.Add(keyText)) state.SkinTones.Add(swatch);
            }
            else if (state.SeenTintColors.Add(keyText))
            {
                state.TintColors.Add(swatch);
            }
        }
    }

    private static void MergeDefaultHeadParts(ICharGenRecordDoorway doorway, RaceFaceGen raceFg, CatalogState state)
    {
        foreach (var part in raceFg.DefaultHeadParts)
        {
            if (part.PartType is not (HeadPartHairType or HeadPartFacialHairType or HeadPartEyebrowsType)) continue;
            if ((part.Flags & HeadPartExtraFlag) != 0) continue;
            var key = CharGenRadicleCodec.FormatFormKey(part.FormKey);
            if (!state.SeenHeadParts.Add(key)) continue;
            var maleFlag = (part.Flags & HeadPartMaleFlag) != 0;
            var femaleFlag = (part.Flags & HeadPartFemaleFlag) != 0;
            if (!maleFlag && !femaleFlag) { maleFlag = true; femaleFlag = true; }
            var fallback = !string.IsNullOrWhiteSpace(part.EditorId) ? part.EditorId : key;
            var name = doorway.ResolveDisplayName(part.FormKey, fallback);
            AddHeadPartOption(new CharGenHeadPartOption(key, name, part.PartType, maleFlag, femaleFlag, part.ModelEntry), state);
        }
    }

    internal static void AddOrMergeTintBrow(
        List<CharGenHeadPartOption> eyebrows,
        RaceTintLayer layer,
        string label,
        bool female)
    {
        var maskTexture = layer.MaskTextures.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(maskTexture)) return;
        var browKey = CharGenRadicleCodec.FormatTintBrowKey(layer.Index);
        for (int i = 0; i < eyebrows.Count; i++)
        {
            if (!string.Equals(eyebrows[i].FormKey, browKey, StringComparison.OrdinalIgnoreCase)) continue;
            var existing = eyebrows[i];
            eyebrows[i] = existing with
            {
                Male = existing.Male || !female,
                Female = existing.Female || female,
                MaskTexture = string.IsNullOrWhiteSpace(existing.MaskTexture) ? maskTexture : existing.MaskTexture,
            };
            return;
        }
        eyebrows.Add(new CharGenHeadPartOption(
            browKey, label.Trim(), HeadPartEyebrowsType,
            Male: !female, Female: female, MeshEntry: string.Empty,
            TintIndex: layer.Index, MaskTexture: maskTexture, BlendOp: layer.BlendOp));
    }

    private static void AddHeadPartOption(CharGenHeadPartOption option, CatalogState state)
    {
        if (HeadPartTargets.TryGetValue(option.PartType, out var target))
            target(state).Add(option);
    }

    private static void ExtractPresets(
        ICharGenRecordDoorway doorway,
        string raceKey,
        string subrecord,
        List<CharGenPreset> target,
        CatalogState state)
    {
        var index = 0;
        foreach (var row in doorway.ReadPresetRecords(raceKey, subrecord))
        {
            index++;
            var label = !string.IsNullOrWhiteSpace(row.DisplayName)
                ? row.DisplayName
                : string.Create(CultureInfo.InvariantCulture, $"Preset {index}");
            var appearance = row.FaceGen is { } fg ? BuildPresetAppearance(fg, row.RawBodyWeights, state) : null;
            target.Add(new CharGenPreset(row.FormKey, label, row.EditorId) { Appearance = appearance });
        }
    }

    private static CharGenPresetAppearance BuildPresetAppearance(
        NpcFaceGen fg,
        CharGenRawBodyWeights? rawWeights,
        CatalogState state)
    {
        var (hairKey, browKey, beardKey) = ReadPresetHeadParts(fg);
        string? hairColorKey = fg.HairColor is { } hc ? CharGenRadicleCodec.FormatFormKey(hc.FormKey) : null;
        string? skinToneKey = fg.SkinTint is { Length: >= 3 } st ? ClosestSwatchKey(state.SkinTones, st[0], st[1], st[2]) : null;
        BodyWeights? weights = rawWeights is { } w ? BodyTriangleMath.Normalize(w.Thin, w.Muscular, w.Large) : null;
        var extraLayers = ReadPresetTintLayers(fg, state, ref browKey);

        return new CharGenPresetAppearance(
            SkinToneFormKey: skinToneKey,
            SkinTintRgba: fg.SkinTint,
            HairFormKey: hairKey,
            EyebrowFormKey: browKey,
            FacialHairFormKey: beardKey,
            HairColorFormKey: hairColorKey,
            BodyWeights: weights,
            Extras: extraLayers,
            MorphWeights: ReadPresetMorphWeights(fg));
    }

    private static IReadOnlyList<FaceMorphWeight>? ReadPresetMorphWeights(NpcFaceGen fg)
    {
        if (fg.MorphSliders is not { Count: > 0 } sliders)
            return null;
        var intensity = fg.FacialMorphIntensity is { } rawIntensity && float.IsFinite(rawIntensity) && rawIntensity > 0f
            ? rawIntensity
            : 1f;
        var weights = new List<FaceMorphWeight>(sliders.Count);
        foreach (var slider in sliders)
        {
            if (string.IsNullOrWhiteSpace(slider.TriMorphName) || !float.IsFinite(slider.TriWeight) || slider.TriWeight == 0f)
                continue;
            weights.Add(new FaceMorphWeight(slider.TriMorphName, slider.TriWeight * intensity));
        }
        return weights.Count > 0 ? weights : null;
    }

    private static (string? Hair, string? Brow, string? Beard) ReadPresetHeadParts(NpcFaceGen fg)
    {
        string? hairKey = null;
        string? browKey = null;
        string? beardKey = null;
        foreach (var part in fg.HeadParts)
        {
            if ((part.Flags & HeadPartExtraFlag) != 0) continue;
            if (part.PartType == HeadPartHairType && hairKey is null)
                hairKey = CharGenRadicleCodec.FormatFormKey(part.FormKey);
            else if (part.PartType == HeadPartEyebrowsType && browKey is null)
                browKey = CharGenRadicleCodec.FormatFormKey(part.FormKey);
            else if (part.PartType == HeadPartFacialHairType && beardKey is null && !fg.Female)
                beardKey = CharGenRadicleCodec.FormatFormKey(part.FormKey);
        }
        return (hairKey, browKey, beardKey);
    }

    private static List<CharGenExtraLayer> ReadPresetTintLayers(
        NpcFaceGen fg,
        CatalogState state,
        ref string? browKey)
    {
        var extraLayers = new List<CharGenExtraLayer>();
        var seenCategories = new HashSet<CharGenExtraCategory>();
        foreach (var layer in fg.TintLayers)
        {
            if (layer.Slot == SlotBrows)
            {
                if (layer.Value > 0 && browKey is null)
                {
                    var browOpt = state.Eyebrows.FirstOrDefault(e => e.TintIndex == layer.Index);
                    if (browOpt is not null) browKey = browOpt.FormKey;
                    else GardenLog.Warn($"[CharGenRadicleReader] Unmatched brow tint index {layer.Index} on preset.");
                }
                continue;
            }
            if (layer.Value == 0 || layer.Slot == SlotSkinTone) continue;
            var option = state.Extras.FirstOrDefault(e => e.TintIndex == layer.Index);
            if (option is null || !seenCategories.Add(option.Category)) continue;
            float opacity = layer.Value <= 100 ? layer.Value / 100f : Math.Clamp(layer.Value / 255f, 0f, 1f);
            string colorKey = layer.Color is { Length: >= 3 } c
                ? ClosestSwatchKey(state.TintColors, c[0] / 255f, c[1] / 255f, c[2] / 255f) ?? string.Empty
                : string.Empty;
            if (opacity > 0f)
                extraLayers.Add(new CharGenExtraLayer(option.Id, option.Category, colorKey, Math.Clamp(opacity, 0f, 1f)));
        }
        return extraLayers;
    }

    private static string? ClosestSwatchKey(IReadOnlyList<CharGenColorSwatch> swatches, float r, float g, float b)
    {
        if (swatches.Count == 0) return null;
        CharGenColorSwatch? best = null;
        float bestDist = float.MaxValue;
        foreach (var swatch in swatches)
        {
            float dr = swatch.R - r;
            float dg = swatch.G - g;
            float db = swatch.B - b;
            float d = dr * dr + dg * dg + db * db;
            if (d < bestDist)
            {
                bestDist = d;
                best = swatch;
            }
        }
        return best?.FormKey;
    }
}
