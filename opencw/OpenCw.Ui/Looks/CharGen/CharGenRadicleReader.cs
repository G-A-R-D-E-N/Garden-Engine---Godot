using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
    IReadOnlyDictionary<FaceMorphRegion, string> RegionNames);

internal static class CharGenRadicleReader
{
    private const uint HeadPartPlayableFlag = 0x01;
    private const uint HeadPartMaleFlag = 0x02;
    private const uint HeadPartFemaleFlag = 0x04;
    private const uint HeadPartExtraFlag = 0x08;
    private const uint HeadPartHairType = 3;
    private const uint HeadPartFacialHairType = 4;
    private const uint HeadPartEyebrowsType = 6;
    private const uint ColorFormPlayableFlag = 0x01;

    private static readonly Dictionary<uint, Func<(List<CharGenHeadPartOption> Hair, List<CharGenHeadPartOption> Brows, List<CharGenHeadPartOption> FacialHair), List<CharGenHeadPartOption>>> HeadPartTargets = new()
    {
        [HeadPartHairType] = static lists => lists.Hair,
        [HeadPartEyebrowsType] = static lists => lists.Brows,
        [HeadPartFacialHairType] = static lists => lists.FacialHair,
    };

    internal static CharGenCatalogData Read(RadicleEnvironment env, StringTables? strings)
    {
        ArgumentNullException.ThrowIfNull(env);

        var malePresets = new List<CharGenPreset>();
        var femalePresets = new List<CharGenPreset>();
        var extras = new List<CharGenExtraOption>();
        var seenExtras = new HashSet<(CharGenExtraCategory Category, int TintIndex)>();
        var regionTypes = new Dictionary<FaceMorphRegion, List<string>>();
        var regionNames = new Dictionary<FaceMorphRegion, string>();
        foreach (var region in Enum.GetValues<FaceMorphRegion>())
            regionTypes[region] = new List<string>();

        var hairstyles = new List<CharGenHeadPartOption>();
        var eyebrows = new List<CharGenHeadPartOption>();
        var facialHair = new List<CharGenHeadPartOption>();
        var seenHeadParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hairColors = new List<CharGenColorSwatch>();
        var tintColors = new List<CharGenColorSwatch>();
        var seenHairColors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTintColors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (env.FindEditorId("HumanRace", "RACE") is { } humanRace)
        {
            ExtractPresets(env, strings, humanRace, "RPRM", malePresets);
            ExtractPresets(env, strings, humanRace, "RPRF", femalePresets);
            var raceInfo = env.Info(humanRace);
            MergeRaceFaceGen(env, strings, humanRace, raceInfo.PluginIndex, female: false,
                regionTypes, regionNames, extras, seenExtras, hairstyles, eyebrows, facialHair, seenHeadParts,
                hairColors, seenHairColors, tintColors, seenTintColors);
            MergeRaceFaceGen(env, strings, humanRace, raceInfo.PluginIndex, female: true,
                regionTypes, regionNames, extras, seenExtras, hairstyles, eyebrows, facialHair, seenHeadParts,
                hairColors, seenHairColors, tintColors, seenTintColors);
        }

        ReadHeadParts(env, strings, hairstyles, eyebrows, facialHair, seenHeadParts);
        ReadColorForms(env, strings, hairColors, seenHairColors, tintColors, seenTintColors);

        if (hairColors.Count == 0 && tintColors.Count > 0)
            hairColors.AddRange(tintColors);

        hairstyles.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        eyebrows.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        facialHair.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        hairColors.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        tintColors.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        extras.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));

        var readonlyRegions = regionTypes.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value.Distinct(StringComparer.OrdinalIgnoreCase).ToList());

        return new CharGenCatalogData(
            malePresets, femalePresets, hairstyles, eyebrows, facialHair,
            hairColors, tintColors, extras, readonlyRegions, regionNames);
    }

    private static void ReadHeadParts(
        RadicleEnvironment env,
        StringTables? strings,
        List<CharGenHeadPartOption> hairstyles,
        List<CharGenHeadPartOption> eyebrows,
        List<CharGenHeadPartOption> facialHair,
        HashSet<string> seenHeadParts)
    {
        foreach (var hdpt in env.WinnersOf("HDPT"))
        {
            var flags = CharGenRadicleCodec.TryGetUIntField(env, hdpt, "HDPT\\DATA", "HDPT\\Flags") ?? 0u;
            if ((flags & HeadPartPlayableFlag) == 0 || (flags & HeadPartExtraFlag) != 0) continue;
            var type = CharGenRadicleCodec.TryGetUIntField(env, hdpt, "HDPT\\PNAM", "HDPT\\Type");
            if (type is not (HeadPartHairType or HeadPartFacialHairType or HeadPartEyebrowsType)) continue;
            var male = (flags & HeadPartMaleFlag) != 0;
            var female = (flags & HeadPartFemaleFlag) != 0;
            if (!male && !female) { male = true; female = true; }
            var info = env.Info(hdpt);
            var key = CharGenRadicleCodec.FormatFormKey(info);
            if (!seenHeadParts.Add(key)) continue;
            var name = CharGenRadicleCodec.ResolveDisplayName(strings, hdpt, info);
            var mesh = env.GetField(hdpt, "HDPT\\Model\\MODL") ?? env.GetField(hdpt, "HDPT\\MODL") ?? string.Empty;
            AddHeadPartOption(new CharGenHeadPartOption(key, name, type.Value, male, female, mesh), hairstyles, eyebrows, facialHair);
        }
    }

    private static void ReadColorForms(
        RadicleEnvironment env,
        StringTables? strings,
        List<CharGenColorSwatch> hairColors,
        HashSet<string> seenHairColors,
        List<CharGenColorSwatch> tintColors,
        HashSet<string> seenTintColors)
    {
        foreach (var clfm in env.WinnersOf("CLFM"))
        {
            var flags = CharGenRadicleCodec.TryGetUIntField(env, clfm, "CLFM\\Flags") ?? 0u;
            if ((flags & ColorFormPlayableFlag) == 0) continue;
            if (!CharGenRadicleCodec.TryReadColor(env, clfm, flags, out var r, out var g, out var b)) continue;
            var info = env.Info(clfm);
            var key = CharGenRadicleCodec.FormatFormKey(info);
            var name = CharGenRadicleCodec.ResolveDisplayName(strings, clfm, info);
            var swatch = new CharGenColorSwatch(key, name, r, g, b);
            if (seenTintColors.Add(key)) tintColors.Add(swatch);
            var edid = info.EditorId ?? string.Empty;
            if (((flags & CharGenRadicleCodec.ColorFormRemappingIndexFlag) != 0 || edid.Contains("Hair", StringComparison.OrdinalIgnoreCase))
                && seenHairColors.Add(key))
                hairColors.Add(swatch);
        }
    }

    private static void MergeRaceFaceGen(
        RadicleEnvironment env,
        StringTables? strings,
        Record humanRace,
        int racePluginIndex,
        bool female,
        Dictionary<FaceMorphRegion, List<string>> regionTypes,
        Dictionary<FaceMorphRegion, string> regionNames,
        List<CharGenExtraOption> extras,
        HashSet<(CharGenExtraCategory Category, int TintIndex)> seenExtras,
        List<CharGenHeadPartOption> hairstyles,
        List<CharGenHeadPartOption> eyebrows,
        List<CharGenHeadPartOption> facialHair,
        HashSet<string> seenHeadParts,
        List<CharGenColorSwatch> hairColors,
        HashSet<string> seenHairColors,
        List<CharGenColorSwatch> tintColors,
        HashSet<string> seenTintColors)
    {
        RaceFaceGen raceFg;
        try { raceFg = env.RaceFaceGen(humanRace, female); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException) { return; }

        if (raceFg.DefaultHairColor is { } defaultHair)
        {
            var swatch = CharGenRadicleCodec.SwatchFromColorForm(defaultHair);
            if (seenTintColors.Add(swatch.FormKey)) tintColors.Add(swatch);
            if (seenHairColors.Add(swatch.FormKey)) hairColors.Add(swatch);
        }

        foreach (var group in raceFg.MorphGroups)
        {
            if (CharGenRadicleCodec.TryMapMorphRegion(group.Name) is not { } region) continue;
            var list = regionTypes[region];
            if (!string.IsNullOrWhiteSpace(group.Name))
                regionNames.TryAdd(region, group.Name.Trim());
            foreach (var preset in group.Presets)
            {
                var label = CharGenRadicleCodec.ResolveLocalizedLabel(strings, racePluginIndex, "RACE", "MPPN", preset.Name, preset.NameStringId);
                if (string.IsNullOrWhiteSpace(label)) label = preset.MorphName;
                if (!string.IsNullOrWhiteSpace(label)) list.Add(label.Trim());
            }
        }

        foreach (var layer in raceFg.TintLayers)
        {
            var label = CharGenRadicleCodec.ResolveLocalizedLabel(strings, racePluginIndex, "RACE", "TTGP", layer.GroupName, layer.GroupNameStringId);
            if (string.IsNullOrWhiteSpace(label))
                label = string.Create(CultureInfo.InvariantCulture, $"Tint {layer.Index}");
            var category = CharGenRadicleCodec.ClassifyExtraCategory(label, layer.CategoryIndex);
            if (seenExtras.Add((category, layer.Index)))
                extras.Add(new CharGenExtraOption(string.Create(CultureInfo.InvariantCulture, $"tint_{layer.Index}"), label.Trim(), category, layer.Index));

            foreach (var tc in layer.TemplateColors)
            {
                if (tc.ColorForm is not { } cfKey) continue;
                var keyText = CharGenRadicleCodec.FormatFormKey(cfKey);
                if (!seenTintColors.Add(keyText)) continue;
                var (r, g, b) = CharGenRadicleCodec.ColorFromTemplate(tc);
                var name = env.Winner(cfKey) is { } cfRec ? CharGenRadicleCodec.ResolveDisplayName(strings, cfRec, env.Info(cfRec)) : keyText;
                tintColors.Add(new CharGenColorSwatch(keyText, name, r, g, b, Math.Clamp(tc.Alpha, 0f, 1f)));
            }
        }

        foreach (var part in raceFg.DefaultHeadParts)
        {
            if (part.PartType is not (HeadPartHairType or HeadPartFacialHairType or HeadPartEyebrowsType)) continue;
            if ((part.Flags & HeadPartExtraFlag) != 0) continue;
            var key = CharGenRadicleCodec.FormatFormKey(part.FormKey);
            if (!seenHeadParts.Add(key)) continue;
            var maleFlag = (part.Flags & HeadPartMaleFlag) != 0;
            var femaleFlag = (part.Flags & HeadPartFemaleFlag) != 0;
            if (!maleFlag && !femaleFlag) { maleFlag = true; femaleFlag = true; }
            var name = env.Winner(part.FormKey) is { } rec
                ? CharGenRadicleCodec.ResolveDisplayName(strings, rec, env.Info(rec))
                : (!string.IsNullOrWhiteSpace(part.EditorId) ? part.EditorId : key);
            AddHeadPartOption(new CharGenHeadPartOption(key, name, part.PartType, maleFlag, femaleFlag, part.ModelEntry),
                hairstyles, eyebrows, facialHair);
        }
    }

    private static void AddHeadPartOption(
        CharGenHeadPartOption option,
        List<CharGenHeadPartOption> hairstyles,
        List<CharGenHeadPartOption> eyebrows,
        List<CharGenHeadPartOption> facialHair)
    {
        if (HeadPartTargets.TryGetValue(option.PartType, out var target))
            target((hairstyles, eyebrows, facialHair)).Add(option);
    }

    private static void ExtractPresets(
        RadicleEnvironment env,
        StringTables? strings,
        Record race,
        string subrecord,
        List<CharGenPreset> target)
    {
        var index = 0;
        foreach (var presetKey in env.FormLinks(race, subrecord))
        {
            index++;
            var keyText = CharGenRadicleCodec.FormatFormKey(presetKey);
            var label = string.Create(CultureInfo.InvariantCulture, $"Preset {index}");
            var description = string.Empty;
            if (env.Winner(presetKey) is { } npc)
            {
                var info = env.Info(npc);
                var resolved = CharGenRadicleCodec.ResolveDisplayName(strings, npc, info);
                if (!string.IsNullOrWhiteSpace(resolved)) label = resolved;
                description = info.EditorId ?? string.Empty;
            }
            target.Add(new CharGenPreset(keyText, label, description));
        }
    }
}
