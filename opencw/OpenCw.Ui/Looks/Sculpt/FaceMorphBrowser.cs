using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Looks;

public sealed record FaceShapeOption(FaceMorphRegion Region, string Name, string Morph);

public sealed record FaceMorphEntry(FaceMorphRegion Region, string Title, string Morph, int TypeIndex);

public sealed record FaceMorphCategory(FaceMorphRegion Region, string Title, IReadOnlyList<FaceMorphEntry> Entries);

public static class FaceMorphBrowser
{
    private static readonly char[] VariantSuffix = " 0123456789".ToCharArray();

    public static IReadOnlyList<FaceMorphEntry> Shapes(CharGenCatalog catalog, string sex)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var shapes = catalog.FaceShapesFor(sex);
        var shared = shapes.GroupBy(shape => shape.Morph, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(shape => shape.Region).Distinct().Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return shapes.Where(shape => !shared.Contains(shape.Morph))
            .GroupBy(shape => (shape.Region, Morph: shape.Morph.ToUpperInvariant()))
            .Select(group => new FaceMorphEntry(
                group.Key.Region,
                Title(group.Last().Name),
                group.First().Morph,
                Math.Max(0, IndexOfType(catalog, sex, group.Key.Region, group.First().Name))))
            .ToList();
    }

    public static IReadOnlyList<FaceMorphCategory> Search(CharGenCatalog catalog, string sex, string? query)
    {
        var words = (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return Shapes(catalog, sex)
            .Where(entry => words.All(word => Matches(entry, RegionTitle(catalog, entry.Region), word)))
            .GroupBy(entry => entry.Region)
            .OrderBy(group => group.Key)
            .Select(group => new FaceMorphCategory(group.Key, RegionTitle(catalog, group.Key), group.ToList()))
            .ToList();
    }

    public static string RegionTitle(CharGenCatalog catalog, FaceMorphRegion region) =>
        catalog.RegionNames.TryGetValue(region, out var name) && !string.IsNullOrWhiteSpace(name) ? name : region.ToString();

    internal static string? MorphAt(CharGenCatalog catalog, string sex, FaceMorphRegion region, int typeIndex)
    {
        var types = catalog.TypesFor(region, sex);
        if (typeIndex < 0 || typeIndex >= types.Count) return null;
        return catalog.FaceShapesFor(sex).Concat(catalog.MaleFaceShapes).Concat(catalog.FemaleFaceShapes)
            .FirstOrDefault(shape => shape.Region == region && Same(shape.Name, types[typeIndex]))?.Morph;
    }

    internal static FaceMorphRegionState Adopt(FaceMorphRegionState morph, CharGenCatalog catalog, string sex)
    {
        if (!morph.HasSculpt || FaceMorphWeights.MorphName(morph, catalog.RegionMorphsFor(sex)) is not { } name)
            return morph;
        var named = morph with { Shape = name };
        if (Same(MorphAt(catalog, sex, morph.Region, morph.TypeIndex), name))
            return named;
        var label = catalog.FaceShapesFor(sex).FirstOrDefault(shape => shape.Region == morph.Region && Same(shape.Morph, name))?.Name;
        int index = label is null ? -1 : IndexOfType(catalog, sex, morph.Region, label);
        return index < 0 ? named : named with { TypeIndex = index };
    }

    private static int IndexOfType(CharGenCatalog catalog, string sex, FaceMorphRegion region, string label)
    {
        var types = catalog.TypesFor(region, sex);
        for (int i = 0; i < types.Count; i++)
            if (Same(types[i], label)) return i;
        return -1;
    }

    private static bool Matches(FaceMorphEntry entry, string regionTitle, string word) =>
        entry.Title.Contains(word, StringComparison.OrdinalIgnoreCase)
        || regionTitle.Contains(word, StringComparison.OrdinalIgnoreCase)
        || entry.Morph.Contains(word, StringComparison.OrdinalIgnoreCase);

    private static string Title(string label)
    {
        var trimmed = label.TrimEnd(VariantSuffix);
        return trimmed.Length == 0 ? label : trimmed;
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
