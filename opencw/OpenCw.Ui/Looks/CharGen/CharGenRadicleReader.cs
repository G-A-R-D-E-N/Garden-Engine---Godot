using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Looks;

internal sealed record CharGenCatalogData
{
    public required IReadOnlyList<CharGenPreset> MalePresets { get; init; }
    public required IReadOnlyList<CharGenPreset> FemalePresets { get; init; }
    public required IReadOnlyList<CharGenHeadPartOption> Hairstyles { get; init; }
    public required IReadOnlyList<CharGenHeadPartOption> Eyebrows { get; init; }
    public required IReadOnlyList<CharGenHeadPartOption> FacialHair { get; init; }
    public required IReadOnlyList<CharGenHeadPartOption> Eyes { get; init; }
    public required IReadOnlyList<CharGenColorSwatch> HairColors { get; init; }
    public required IReadOnlyList<CharGenColorSwatch> TintColors { get; init; }
    public required IReadOnlyList<CharGenExtraOption> Extras { get; init; }
    public required IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> FaceRegionTypes { get; init; }
    public required IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> FaceRegionMorphs { get; init; }
    public required IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> MaleFaceRegionTypes { get; init; }
    public required IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> FemaleFaceRegionTypes { get; init; }
    public required IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> MaleFaceRegionMorphs { get; init; }
    public required IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> FemaleFaceRegionMorphs { get; init; }
    public required IReadOnlyDictionary<FaceMorphRegion, string> RegionNames { get; init; }
    public required IReadOnlyList<CharGenColorSwatch> SkinTones { get; init; }
    public string? MaleFaceMorphTri { get; init; }
    public string? FemaleFaceMorphTri { get; init; }
    public required IReadOnlyList<FaceShapeOption> MaleFaceShapes { get; init; }
    public required IReadOnlyList<FaceShapeOption> FemaleFaceShapes { get; init; }
}

internal static class CharGenRadicleReader
{
    private const uint HeadPartMaleFlag = 0x02;
    private const uint HeadPartFemaleFlag = 0x04;
    private const uint HeadPartExtraFlag = 0x08;
    private const uint HeadPartFaceType = 1;
    private const uint HeadPartEyesType = 2;
    private const uint HeadPartHairType = 3;
    private const uint HeadPartFacialHairType = 4;
    private const uint HeadPartEyebrowsType = 6;
    private const uint HeadPartChargenTriType = 2;
    private const ushort SlotSkinTone = CharGenRadicleCodec.SlotSkinTone;
    private const ushort SlotBrows = CharGenRadicleCodec.SlotBrows;

    private sealed class CatalogState
    {
        public List<CharGenPreset> MalePresets { get; } = new();
        public List<CharGenPreset> FemalePresets { get; } = new();
        public List<CharGenExtraOption> Extras { get; } = new();
        public HashSet<(CharGenExtraCategory Category, int TintIndex, bool Female)> SeenExtras { get; } = new();
        public Dictionary<FaceMorphRegion, List<string>> RegionTypes { get; } = InitRegions();
        public Dictionary<FaceMorphRegion, List<string>> RegionMorphs { get; } = InitRegions();
        public Dictionary<FaceMorphRegion, List<string>> MaleRegionTypes { get; } = InitRegions();
        public Dictionary<FaceMorphRegion, List<string>> FemaleRegionTypes { get; } = InitRegions();
        public Dictionary<FaceMorphRegion, List<string>> MaleRegionMorphs { get; } = InitRegions();
        public Dictionary<FaceMorphRegion, List<string>> FemaleRegionMorphs { get; } = InitRegions();
        public Dictionary<FaceMorphRegion, string> RegionNames { get; } = new();
        public List<CharGenHeadPartOption> Hairstyles { get; } = new();
        public List<CharGenHeadPartOption> Eyebrows { get; } = new();
        public List<CharGenHeadPartOption> FacialHair { get; } = new();
        public List<CharGenHeadPartOption> Eyes { get; } = new();
        public HashSet<string> LoggedStubs { get; } = new(StringComparer.Ordinal);
        public HashSet<string> SeenHeadParts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<CharGenColorSwatch> HairColors { get; } = new();
        public List<CharGenColorSwatch> TintColors { get; } = new();
        public List<CharGenColorSwatch> SkinTones { get; } = new();
        public string? MaleFaceMorphTri { get; set; }
        public string? FemaleFaceMorphTri { get; set; }
        public List<FaceShapeOption> MaleFaceShapes { get; } = new();
        public List<FaceShapeOption> FemaleFaceShapes { get; } = new();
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
        [HeadPartEyesType] = static state => state.Eyes,
        [HeadPartHairType] = static state => state.Hairstyles,
        [HeadPartEyebrowsType] = static state => state.Eyebrows,
        [HeadPartFacialHairType] = static state => state.FacialHair,
    };

    internal static CharGenCatalogData Read(ICharGenRecordDoorway doorway)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        var state = new CatalogState();

        ReadColorForms(doorway, state);

        var raceKey = doorway.PlayableRaceKey();
        if (!string.IsNullOrEmpty(raceKey) && doorway.ReadRaceFaceGen(raceKey) is { } raceRow)
        {
            if (raceRow.Male is { } maleFg)
                MergeRaceFaceGen(doorway, raceRow.PluginIndex, maleFg, female: false, state);
            if (raceRow.Female is { } femaleFg)
                MergeRaceFaceGen(doorway, raceRow.PluginIndex, femaleFg, female: true, state);
        }

        ReadHeadParts(doorway, state);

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
        state.Eyes.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        state.HairColors.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        state.TintColors.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        state.Extras.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));

        return new CharGenCatalogData
        {
            MalePresets = state.MalePresets,
            FemalePresets = state.FemalePresets,
            Hairstyles = state.Hairstyles,
            Eyebrows = state.Eyebrows,
            FacialHair = state.FacialHair,
            Eyes = state.Eyes,
            HairColors = state.HairColors,
            TintColors = state.TintColors,
            Extras = state.Extras,
            FaceRegionTypes = ToDistinctReadonly(state.RegionTypes),
            FaceRegionMorphs = ToDistinctReadonly(state.RegionMorphs),
            MaleFaceRegionTypes = ToDistinctReadonly(state.MaleRegionTypes),
            FemaleFaceRegionTypes = ToDistinctReadonly(state.FemaleRegionTypes),
            MaleFaceRegionMorphs = ToDistinctReadonly(state.MaleRegionMorphs),
            FemaleFaceRegionMorphs = ToDistinctReadonly(state.FemaleRegionMorphs),
            RegionNames = state.RegionNames,
            SkinTones = state.SkinTones,
            MaleFaceMorphTri = state.MaleFaceMorphTri,
            FemaleFaceMorphTri = state.FemaleFaceMorphTri,
            MaleFaceShapes = state.MaleFaceShapes,
            FemaleFaceShapes = state.FemaleFaceShapes,
        };
    }

    private static IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> ToDistinctReadonly(
        Dictionary<FaceMorphRegion, List<string>> map) =>
        map.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value.Distinct(StringComparer.OrdinalIgnoreCase).ToList());

    private static void LogStubs(string context, IReadOnlyList<string> stubs, CatalogState state)
    {
        foreach (var stub in stubs)
        {
            if (string.IsNullOrWhiteSpace(stub)) continue;
            if (state.LoggedStubs.Add($"{context}:{stub}"))
                GardenLog.Warn($"[CharGenRadicleReader] {context}: {stub}");
        }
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
            var swatch = CharGenRadicleCodec.SwatchFromColorForm(row.Color, doorway.HairRampColour) with { Name = row.DisplayName };
            if (state.SeenTintColors.Add(swatch.FormKey)) state.TintColors.Add(swatch);
            if (row.Color.IsRemappingIndex && state.SeenHairColors.Add(swatch.FormKey)) state.HairColors.Add(swatch);
        }
    }

    private static void MergeRaceFaceGen(
        ICharGenRecordDoorway doorway,
        int racePluginIndex,
        RaceFaceGen raceFg,
        bool female,
        CatalogState state)
    {
        LogStubs($"RACE({raceFg.RaceEditorId ?? CharGenRadicleCodec.FormatFormKey(raceFg.Race)},{(female ? "F" : "M")})", raceFg.Stubs, state);
        if (raceFg.DefaultHairColor is { } defaultHair)
        {
            var swatch = CharGenRadicleCodec.SwatchFromColorForm(defaultHair, doorway.HairRampColour);
            if (state.SeenTintColors.Add(swatch.FormKey)) state.TintColors.Add(swatch);
            if (state.SeenHairColors.Add(swatch.FormKey)) state.HairColors.Add(swatch);
        }

        MergeMorphGroups(doorway, racePluginIndex, raceFg, female, state);
        MergeTintLayers(doorway, racePluginIndex, raceFg, female, state);
        MergeDefaultHeadParts(doorway, raceFg, state);
        if (female) state.FemaleFaceMorphTri = ChargenTriFor(raceFg.DefaultHeadParts);
        else state.MaleFaceMorphTri = ChargenTriFor(raceFg.DefaultHeadParts);
    }

    private static void MergeMorphGroups(
        ICharGenRecordDoorway doorway,
        int racePluginIndex,
        RaceFaceGen raceFg,
        bool female,
        CatalogState state)
    {
        var shapes = female ? state.FemaleFaceShapes : state.MaleFaceShapes;
        var sexTypes = female ? state.FemaleRegionTypes : state.MaleRegionTypes;
        var sexMorphs = female ? state.FemaleRegionMorphs : state.MaleRegionMorphs;
        foreach (var group in raceFg.MorphGroups)
        {
            if (CharGenRadicleCodec.TryMapMorphRegion(group.Name) is not { } region) continue;
            var list = state.RegionTypes[region];
            if (!string.IsNullOrWhiteSpace(group.Name))
                state.RegionNames.TryAdd(region, group.Name.Trim());
            var morphs = state.RegionMorphs[region];
            foreach (var preset in group.Presets)
            {
                if (string.IsNullOrWhiteSpace(preset.MorphName)) continue;
                var label = doorway.ResolveLocalizedLabel(racePluginIndex, "RACE", "MPPN", preset.Name, preset.NameStringId);
                if (string.IsNullOrWhiteSpace(label)) label = preset.MorphName;
                var trimmedLabel = label.Trim();
                var trimmedMorph = preset.MorphName.Trim();
                list.Add(trimmedLabel);
                morphs.Add(trimmedMorph);
                sexTypes[region].Add(trimmedLabel);
                sexMorphs[region].Add(trimmedMorph);
                shapes.Add(new FaceShapeOption(region, trimmedLabel, trimmedMorph));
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
                if (state.SeenExtras.Add((category, layer.Index, female)))
                    state.Extras.Add(new CharGenExtraOption(
                        female ? string.Create(CultureInfo.InvariantCulture, $"tint_f_{layer.Index}") : string.Create(CultureInfo.InvariantCulture, $"tint_{layer.Index}"),
                        label.Trim(), category, layer.Index, maskTexture, layer.BlendOp, layer.Slot, female, DefaultColor(layer)));
            }
            MergeTemplateColors(doorway, layer, isSkinTone, state);
        }
    }

    private static string DefaultColor(RaceTintLayer layer)
    {
        foreach (var tc in layer.TemplateColors.OrderBy(tc => tc.TemplateIndex))
            if (tc.ColorForm is { } cfKey) return CharGenRadicleCodec.FormatFormKey(cfKey);
        return string.Empty;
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
            var (r, g, b) = CharGenRadicleCodec.ColorFromTemplate(tc, doorway.HairRampColour);
            var name = doorway.ResolveDisplayName(cfKey, keyText);
            var paletteRow = CharGenRadicleCodec.PaletteRowFromTemplate(tc);
            var swatch = new CharGenColorSwatch(keyText, name, r, g, b, Math.Clamp(tc.Alpha, 0f, 1f), PaletteRow: paletteRow, BlendOp: tc.BlendOp);
            if (isSkinTone)
            {
                if (state.SeenSkinTones.Add(keyText)) state.SkinTones.Add(swatch);
            }
            else if (state.SeenTintColors.Add(keyText))
            {
                state.TintColors.Add(swatch);
            }
            else if (tc.BlendOp != 0)
            {
                for (int i = 0; i < state.TintColors.Count; i++)
                {
                    if (!string.Equals(state.TintColors[i].FormKey, keyText, StringComparison.OrdinalIgnoreCase)) continue;
                    if (state.TintColors[i].BlendOp == 0)
                        state.TintColors[i] = state.TintColors[i] with { BlendOp = tc.BlendOp };
                    break;
                }
            }
        }
    }

    internal static string? ChargenTriFor(IEnumerable<HeadPart> parts) =>
        parts.Where(part => part.PartType == HeadPartFaceType)
            .SelectMany(part => part.TriParts)
            .FirstOrDefault(tri => tri.PartType == HeadPartChargenTriType && !string.IsNullOrWhiteSpace(tri.MeshEntry))
            ?.MeshEntry;

    private static void MergeDefaultHeadParts(ICharGenRecordDoorway doorway, RaceFaceGen raceFg, CatalogState state)
    {
        foreach (var part in raceFg.DefaultHeadParts)
        {
            if (part.PartType is not (HeadPartEyesType or HeadPartHairType or HeadPartFacialHairType or HeadPartEyebrowsType)) continue;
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
            var appearance = row.FaceGen is { } fg ? BuildPresetAppearance(fg, row.RawBodyWeights, row.EditorId, state) : null;
            target.Add(new CharGenPreset(row.FormKey, label, row.EditorId) { Appearance = appearance });
        }
    }

    private static CharGenPresetAppearance BuildPresetAppearance(
        NpcFaceGen fg,
        CharGenRawBodyWeights? rawWeights,
        string editorId,
        CatalogState state)
    {
        LogStubs($"NPC({editorId})", fg.Stubs, state);
        var (hairKey, browKey, beardKey, eyeKey) = ReadPresetHeadParts(fg);
        string? hairColorKey = fg.HairColor is { } hc ? CharGenRadicleCodec.FormatFormKey(hc.FormKey) : null;
        string? facialHairColorKey = fg.FacialHairColor is { } bc ? CharGenRadicleCodec.FormatFormKey(bc.FormKey) : null;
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
            MorphWeights: ReadPresetMorphWeights(fg),
            FacialHairColorFormKey: fg.Female ? null : facialHairColorKey,
            EyeFormKey: eyeKey);
    }

    internal static IReadOnlyList<FaceMorphWeight>? ReadPresetMorphWeights(NpcFaceGen fg)
    {
        if (fg.MorphSliders is not { Count: > 0 } sliders)
            return null;
        var weights = new List<FaceMorphWeight>(sliders.Count);
        foreach (var slider in sliders)
        {
            if (string.IsNullOrWhiteSpace(slider.TriMorphName) || !float.IsFinite(slider.TriWeight) || slider.TriWeight == 0f)
                continue;
            weights.Add(new FaceMorphWeight(slider.TriMorphName, slider.TriWeight));
        }
        return weights.Count > 0 ? weights : null;
    }

    private static (string? Hair, string? Brow, string? Beard, string? Eye) ReadPresetHeadParts(NpcFaceGen fg)
    {
        string? hairKey = null;
        string? browKey = null;
        string? beardKey = null;
        string? eyeKey = null;
        foreach (var part in fg.HeadParts)
        {
            if ((part.Flags & HeadPartExtraFlag) != 0) continue;
            if (part.PartType == HeadPartHairType && hairKey is null)
                hairKey = CharGenRadicleCodec.FormatFormKey(part.FormKey);
            else if (part.PartType == HeadPartEyebrowsType && browKey is null)
                browKey = CharGenRadicleCodec.FormatFormKey(part.FormKey);
            else if (part.PartType == HeadPartFacialHairType && beardKey is null && !fg.Female)
                beardKey = CharGenRadicleCodec.FormatFormKey(part.FormKey);
            else if (part.PartType == HeadPartEyesType && eyeKey is null)
                eyeKey = CharGenRadicleCodec.FormatFormKey(part.FormKey);
        }
        return (hairKey, browKey, beardKey, eyeKey);
    }

    private static List<CharGenExtraLayer> ReadPresetTintLayers(
        NpcFaceGen fg,
        CatalogState state,
        ref string? browKey)
    {
        foreach (var layer in fg.TintLayers)
        {
            if (layer.Slot != SlotBrows || layer.Value <= 0 || browKey is not null) continue;
            var browOpt = state.Eyebrows.FirstOrDefault(e => e.TintIndex == layer.Index && (fg.Female ? e.Female : e.Male))
                ?? state.Eyebrows.FirstOrDefault(e => e.TintIndex == layer.Index);
            if (browOpt is not null) browKey = browOpt.FormKey;
            else GardenLog.Warn($"[CharGenRadicleReader] Unmatched brow tint index {layer.Index} on preset.");
        }
        return PresetExtraLayers(fg.TintLayers, fg.Female, state.Extras, state.TintColors);
    }

    internal static List<CharGenExtraLayer> PresetExtraLayers(
        IEnumerable<NpcTintLayer> layers,
        bool female,
        IReadOnlyList<CharGenExtraOption> extras,
        IReadOnlyList<CharGenColorSwatch> tintColors)
    {
        var extraLayers = new List<CharGenExtraLayer>();
        foreach (var layer in layers)
        {
            if (layer.Slot == SlotBrows || layer.Value == 0 || layer.Slot == SlotSkinTone) continue;
            var option = extras.FirstOrDefault(e => e.TintIndex == layer.Index && e.Female == female)
                ?? extras.FirstOrDefault(e => e.TintIndex == layer.Index);
            if (option is null) continue;
            float opacity = layer.Value <= 100 ? layer.Value / 100f : Math.Clamp(layer.Value / 255f, 0f, 1f);
            if (layer.Color is { Length: >= 4 } tend && tend[3] > 0 && tend[3] < 255) opacity *= tend[3] / 255f;
            string colorKey = layer.Color is { Length: >= 3 } c
                ? ClosestSwatchKey(tintColors, c[0] / 255f, c[1] / 255f, c[2] / 255f) ?? string.Empty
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
