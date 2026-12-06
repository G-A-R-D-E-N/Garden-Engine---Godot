using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Looks;

public sealed record CharGenCatalog(
    IReadOnlyList<CharGenPreset> MalePresets,
    IReadOnlyList<CharGenPreset> FemalePresets,
    IReadOnlyList<CharGenHeadPartOption> Hairstyles,
    IReadOnlyList<CharGenHeadPartOption> Eyebrows,
    IReadOnlyList<CharGenHeadPartOption> FacialHair,
    IReadOnlyList<CharGenColorSwatch> HairColors,
    IReadOnlyList<CharGenColorSwatch> TintColors,
    IReadOnlyList<CharGenExtraOption> Extras,
    IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> FaceRegionTypes)
{
    public IReadOnlyDictionary<FaceMorphRegion, string> RegionNames { get; init; } = new Dictionary<FaceMorphRegion, string>();

    public static CharGenCatalog Empty { get; } = new(
        Array.Empty<CharGenPreset>(),
        Array.Empty<CharGenPreset>(),
        Array.Empty<CharGenHeadPartOption>(),
        Array.Empty<CharGenHeadPartOption>(),
        Array.Empty<CharGenHeadPartOption>(),
        Array.Empty<CharGenColorSwatch>(),
        Array.Empty<CharGenColorSwatch>(),
        Array.Empty<CharGenExtraOption>(),
        new Dictionary<FaceMorphRegion, IReadOnlyList<string>>());

    public IReadOnlyList<CharGenPreset> PresetsFor(string sex) =>
        string.Equals(sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase) ? FemalePresets : MalePresets;

    public IReadOnlyList<CharGenHeadPartOption> HairstylesFor(string sex) => FilterBySex(Hairstyles, sex);

    public IReadOnlyList<CharGenHeadPartOption> EyebrowsFor(string sex) => FilterBySex(Eyebrows, sex);

    public IReadOnlyList<CharGenHeadPartOption> FacialHairFor(string sex) =>
        string.Equals(sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase)
            ? Array.Empty<CharGenHeadPartOption>()
            : FilterBySex(FacialHair, sex);

    public IReadOnlyList<CharGenExtraOption> ExtrasFor(CharGenExtraCategory category) =>
        Extras.Where(extra => extra.Category == category).ToList();

    public IReadOnlyList<string> TypesFor(FaceMorphRegion region) =>
        FaceRegionTypes.TryGetValue(region, out var types) ? types : Array.Empty<string>();

    public static Func<RadicleEnvironment, StringTables?, CharGenCatalog?>? TypedFaceGenProvider { get; set; }

    public static CharGenCatalog FromRadicle(RadicleEnvironment env, StringTables? strings)
    {
        ArgumentNullException.ThrowIfNull(env);

        if (TypedFaceGenProvider?.Invoke(env, strings) is { } externalCatalog)
            return externalCatalog;

        return FromTypedFaceGen(env, strings);
    }

    public static CharGenCatalog FromTypedFaceGen(RadicleEnvironment env, StringTables? strings)
    {
        var data = CharGenRadicleReader.Read(env, strings);
        return new CharGenCatalog(
            data.MalePresets,
            data.FemalePresets,
            data.Hairstyles,
            data.Eyebrows,
            data.FacialHair,
            data.HairColors,
            data.TintColors,
            data.Extras,
            data.FaceRegionTypes)
        {
            RegionNames = data.RegionNames,
        };
    }

    private static IReadOnlyList<CharGenHeadPartOption> FilterBySex(IReadOnlyList<CharGenHeadPartOption> list, string sex)
    {
        var wantFemale = string.Equals(sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase);
        return list.Where(item => wantFemale ? item.Female : item.Male).ToList();
    }
}
