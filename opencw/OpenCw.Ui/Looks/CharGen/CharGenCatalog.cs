using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;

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
    public IReadOnlyDictionary<FaceMorphRegion, IReadOnlyList<string>> FaceRegionMorphs { get; init; } =
        new Dictionary<FaceMorphRegion, IReadOnlyList<string>>();
    public IReadOnlyList<CharGenColorSwatch> SkinTones { get; init; } = Array.Empty<CharGenColorSwatch>();
    public string MaleName { get; init; } = CharGenDefaults.FallbackName;
    public string FemaleName { get; init; } = CharGenDefaults.FallbackName;
    public string? MaleFaceMorphTri { get; init; }
    public string? FemaleFaceMorphTri { get; init; }

    public string? FaceMorphTriFor(string sex) =>
        string.Equals(sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase) ? FemaleFaceMorphTri : MaleFaceMorphTri;

    public string DefaultNameFor(string sex) =>
        string.Equals(sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase) ? FemaleName : MaleName;

    public bool IsDefaultName(string name) =>
        string.Equals(name, MaleName, StringComparison.OrdinalIgnoreCase) || string.Equals(name, FemaleName, StringComparison.OrdinalIgnoreCase);

    public static string ReadDefaultName(ICharGenRecordDoorway doorway, string sex) =>
        CharGenCatalogSupport.ReadDefaultName(doorway, sex);

    public static (string? Male, string? Female) ReadDefaultNames(ICharGenRecordDoorway doorway) =>
        CharGenCatalogSupport.ReadDefaultNames(doorway);

    internal static string ReadDefaultName(IRecordReader reader, string sex, Func<string, string?> baseDataOwnerOf, Func<string, bool?> sexOf) =>
        CharGenCatalogSupport.ReadDefaultName(reader, sex, baseDataOwnerOf, sexOf);

    internal static (string? Male, string? Female) ReadDefaultNames(IRecordReader reader, Func<string, string?> baseDataOwnerOf, Func<string, bool?> femaleOf) =>
        CharGenCatalogSupport.ReadDefaultNames(reader, baseDataOwnerOf, femaleOf);

    public static CharGenCatalog Empty { get; } = CharGenCatalogSupport.CreateEmpty();

    public IReadOnlyList<CharGenPreset> PresetsFor(string sex) =>
        string.Equals(sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase) ? FemalePresets : MalePresets;

    public IReadOnlyList<CharGenHeadPartOption> HairstylesFor(string sex) => CharGenCatalogSupport.FilterBySex(Hairstyles, sex);

    public IReadOnlyList<CharGenHeadPartOption> EyebrowsFor(string sex) => CharGenCatalogSupport.FilterBySex(Eyebrows, sex);

    public IReadOnlyList<CharGenHeadPartOption> FacialHairFor(string sex) =>
        string.Equals(sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase)
            ? Array.Empty<CharGenHeadPartOption>()
            : CharGenCatalogSupport.FilterBySex(FacialHair, sex);

    public IReadOnlyList<CharGenExtraOption> ExtrasFor(CharGenExtraCategory category) =>
        Extras.Where(extra => extra.Category == category).ToList();

    public IReadOnlyList<CharGenExtraOption> ExtrasFor(CharGenExtraCategory category, string? sex)
    {
        bool female = string.Equals(sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase);
        var all = ExtrasFor(category);
        var bySex = all.Where(extra => extra.Female == female).ToList();
        return Extras.Any(extra => extra.Female) ? bySex : all;
    }

    public IReadOnlyList<string> TypesFor(FaceMorphRegion region) =>
        FaceRegionTypes.TryGetValue(region, out var types) ? types : Array.Empty<string>();

    public static Func<ICharGenRecordDoorway, CharGenCatalog?>? TypedFaceGenProvider { get; set; }

    public static CharGenCatalog FromDoorway(ICharGenRecordDoorway doorway) =>
        CharGenCatalogSupport.FromDoorway(doorway, TypedFaceGenProvider);

    public static CharGenCatalog FromTypedFaceGen(ICharGenRecordDoorway doorway) =>
        CharGenCatalogSupport.FromTypedFaceGen(doorway);
}

internal static class CharGenCatalogSupport
{
    internal static CharGenCatalog CreateEmpty() => new(
        Array.Empty<CharGenPreset>(),
        Array.Empty<CharGenPreset>(),
        Array.Empty<CharGenHeadPartOption>(),
        Array.Empty<CharGenHeadPartOption>(),
        Array.Empty<CharGenHeadPartOption>(),
        Array.Empty<CharGenColorSwatch>(),
        Array.Empty<CharGenColorSwatch>(),
        Array.Empty<CharGenExtraOption>(),
        new Dictionary<FaceMorphRegion, IReadOnlyList<string>>());

    internal static string ReadDefaultName(ICharGenRecordDoorway doorway, string sex)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        return ReadDefaultName(doorway.Reader, sex, doorway.ReadBaseDataOwnerKey, doorway.ReadIsFemale);
    }

    internal static (string? Male, string? Female) ReadDefaultNames(ICharGenRecordDoorway doorway)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        return ReadDefaultNames(doorway.Reader, doorway.ReadBaseDataOwnerKey, doorway.ReadIsFemale);
    }

    internal static string ReadDefaultName(IRecordReader reader, string sex, Func<string, string?> baseDataOwnerOf, Func<string, bool?> sexOf)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(baseDataOwnerOf);
        ArgumentNullException.ThrowIfNull(sexOf);
        var pair = ReadDefaultNames(reader, baseDataOwnerOf, sexOf);
        return (string.Equals(sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase) ? pair.Female : pair.Male) ?? CharGenDefaults.FallbackName;
    }

    internal static (string? Male, string? Female) ReadDefaultNames(IRecordReader reader, Func<string, string?> baseDataOwnerOf, Func<string, bool?> femaleOf)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(baseDataOwnerOf);
        ArgumentNullException.ThrowIfNull(femaleOf);
        var playerKey = reader.FindEditorId(PlayerIdentity.BaseEditorId, "NPC_");
        if (playerKey is null) return (null, null);
        string? male = null;
        string? female = null;
        foreach (var key in reader.Winners("NPC_"))
        {
            if (!string.Equals(baseDataOwnerOf(key), playerKey, StringComparison.OrdinalIgnoreCase)) continue;
            var name = CleanName(reader.Name(key));
            if (name is null) continue;
            var isFemale = femaleOf(key);
            if (isFemale is true && female is null) female = name;
            else if (isFemale is false && male is null) male = name;
            if (male is not null && female is not null) break;
        }
        return (male, female);
    }

    internal static CharGenCatalog FromDoorway(
        ICharGenRecordDoorway doorway,
        Func<ICharGenRecordDoorway, CharGenCatalog?>? provider)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        var catalog = provider?.Invoke(doorway) ?? FromTypedFaceGen(doorway);
        return !doorway.HasStrings
            ? catalog
            : catalog with
            {
                MaleName = ReadDefaultName(doorway, CharGenDefaults.Male),
                FemaleName = ReadDefaultName(doorway, CharGenDefaults.Female),
            };
    }

    internal static CharGenCatalog FromTypedFaceGen(ICharGenRecordDoorway doorway)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        var data = CharGenRadicleReader.Read(doorway);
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
            FaceRegionMorphs = data.FaceRegionMorphs,
            SkinTones = data.SkinTones,
            MaleFaceMorphTri = data.MaleFaceMorphTri,
            FemaleFaceMorphTri = data.FemaleFaceMorphTri,
        };
    }

    internal static IReadOnlyList<CharGenHeadPartOption> FilterBySex(IReadOnlyList<CharGenHeadPartOption> list, string sex)
    {
        var wantFemale = string.Equals(sex, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase);
        return list.Where(item => wantFemale ? item.Female : item.Male).ToList();
    }

    private static string? CleanName(string? name)
    {
        var cleaned = name?.TrimEnd('\0').Trim();
        return string.IsNullOrEmpty(cleaned) ? null : cleaned;
    }
}
