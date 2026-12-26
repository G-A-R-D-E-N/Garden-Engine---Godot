using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Looks;

internal static class LooksFeatureRows
{
    private static List<LooksFeatureRow> WithNone(IEnumerable<LooksFeatureRow> rows) =>
        [new LooksFeatureRow(LooksModeConstants.NoneKey, null), .. rows];

    internal static List<LooksFeatureRow> HairRows(CharacterCreatorController creator) =>
        WithNone(creator.Catalog.HairstylesFor(creator.SelectedSex).Select(o => new LooksFeatureRow(o.Name, o.FormKey)));

    internal static List<LooksFeatureRow> HairColorRows(CharacterCreatorController creator) =>
        creator.Catalog.HairColors.Select(c => new LooksFeatureRow(c.Name, c.FormKey)).ToList();

    internal static List<LooksFeatureRow> BeardRows(CharacterCreatorController creator) =>
        WithNone(creator.Catalog.FacialHairFor(creator.SelectedSex).Select(o => new LooksFeatureRow(o.Name, o.FormKey)));

    internal static List<LooksFeatureRow> BrowRows(CharacterCreatorController creator)
    {
        var brows = creator.Catalog.EyebrowsFor(creator.SelectedSex).Select(o => new LooksFeatureRow(o.Name, o.FormKey)).ToList();
        return brows.Count == 0 ? brows : WithNone(brows);
    }

    internal static List<LooksFeatureRow> EyeRows(CharacterCreatorController creator)
    {
        var eyes = creator.Catalog.EyesFor(creator.SelectedSex).Select(o => new LooksFeatureRow(o.Name, o.FormKey)).ToList();
        return eyes.Count == 0 ? eyes : WithNone(eyes);
    }

    internal static List<LooksFeatureRow> MorphRows(CharacterCreatorController creator, int part)
    {
        if (part is < 0 or >= LooksModeConstants.RegionCount)
            return new();
        var region = (FaceMorphRegion)part;
        return region == FaceMorphRegion.Brows
            ? BrowRows(creator)
            : creator.Catalog.TypesFor(region).Select((t, i) => new LooksFeatureRow(t, i.ToString(CultureInfo.InvariantCulture))).ToList();
    }

    internal static List<LooksFeatureRow> ExtraRows(CharacterCreatorController creator, CharGenExtraCategory category) =>
        creator.Catalog.ExtrasFor(category, creator.SelectedSex).Select(e => new LooksFeatureRow(e.Name, e.Id)).ToList();

    internal static List<LooksFeatureRow> CategoryRows(CharacterCreatorController creator) =>
        LooksModeConstants.ExtraCategories
            .Where(c => creator.Catalog.ExtrasFor(c, creator.SelectedSex).Count > 0)
            .Select(c => new LooksFeatureRow(string.Empty, ((int)c).ToString(CultureInfo.InvariantCulture)))
            .ToList();

    internal static string PanelLabelFor(LooksFeature feature) => feature switch
    {
        LooksFeature.Hair => "$STYLE",
        LooksFeature.HairColor or LooksFeature.Eyes => "$COLOR",
        LooksFeature.Extras => string.Empty,
        _ => "$TYPE",
    };

    internal static (List<LooksFeatureRow> Rows, Action Undo) OpenFeature(
        CharacterCreatorController creator,
        LooksFeature feature,
        int part,
        Func<Action> enterExtras,
        CharGenExtraCategory extraCategory)
    {
        if (feature == LooksFeature.Hair)
        {
            var hair = creator.SelectedHairFormKey;
            return (HairRows(creator), () => creator.SelectHair(hair));
        }
        if (feature == LooksFeature.HairColor)
        {
            var color = creator.SelectedHairColorFormKey;
            return (HairColorRows(creator), () => creator.SelectHairColor(color));
        }
        if (feature == LooksFeature.Beard)
        {
            var beard = creator.SelectedFacialHairFormKey;
            return (BeardRows(creator), () => creator.SelectFacialHair(beard));
        }
        if (feature == LooksFeature.Eyes)
        {
            var eyes = creator.SelectedEyeFormKey;
            return (EyeRows(creator), () => creator.SelectEyes(eyes));
        }
        if (feature == LooksFeature.Morphs)
        {
            var region = (FaceMorphRegion)part;
            var morph = creator.GetFaceMorph(region);
            var brows = creator.SelectedEyebrowFormKey;
            return (MorphRows(creator, part), () =>
            {
                creator.SetFaceMorph(region, morph.TypeIndex, morph.Position, morph.Scale, morph.Angle);
                creator.SelectEyebrows(brows);
            });
        }
        return (ExtraRows(creator, extraCategory), enterExtras());
    }

    internal static string? CurrentId(CharacterCreatorController creator, LooksFeature feature, int part, CharGenExtraLayer? applied) => feature switch
    {
        LooksFeature.Hair => creator.SelectedHairFormKey,
        LooksFeature.HairColor => creator.SelectedHairColorFormKey,
        LooksFeature.Beard => creator.SelectedFacialHairFormKey,
        LooksFeature.Eyes => creator.SelectedEyeFormKey,
        LooksFeature.Morphs when part == (int)FaceMorphRegion.Brows => creator.SelectedEyebrowFormKey,
        LooksFeature.Morphs when part is >= 0 and < LooksModeConstants.RegionCount => creator.GetFaceMorph((FaceMorphRegion)part).TypeIndex.ToString(CultureInfo.InvariantCulture),
        LooksFeature.Extras => applied?.Id,
        _ => null,
    };

    internal static void ApplyNonExtraSelection(CharacterCreatorController creator, LooksFeature feature, int part, string? id)
    {
        if (feature == LooksFeature.Hair)
            creator.SelectHair(id);
        else if (feature == LooksFeature.HairColor)
            creator.SelectHairColor(id);
        else if (feature == LooksFeature.Beard)
            creator.SelectFacialHair(id);
        else if (feature == LooksFeature.Eyes)
            creator.SelectEyes(id);
        else if (part == (int)FaceMorphRegion.Brows)
            creator.SelectEyebrows(id);
        else if (part is >= 0 and < LooksModeConstants.RegionCount && int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var type))
        {
            var region = (FaceMorphRegion)part;
            var state = creator.GetFaceMorph(region);
            creator.SetFaceMorph(region, type, state.Position, state.Scale, state.Angle);
        }
    }

    internal static (int Part, LooksMode Mode, LooksFeature Feature) StepPart(CharacterCreatorController creator, LooksEdit edit, int currentPart, int step)
    {
        var parts = Enumerable.Range(0, LooksModeConstants.RegionCount).ToList();
        if (!creator.IsFemale) parts.Add(LooksModeConstants.BeardPart);
        if (edit != LooksEdit.BodyMod) parts.Add(LooksModeConstants.HairPart);
        var at = parts.IndexOf(currentPart);
        var next = at < 0 ? (step > 0 ? 0 : parts.Count - 1) : (at + step + parts.Count) % parts.Count;
        var part = parts[next];
        var mode = part == LooksModeConstants.HairPart ? LooksMode.Hair : LooksMode.Face;
        var feature = mode == LooksMode.Hair ? LooksFeature.Hair : LooksFeature.None;
        return (part, mode, feature);
    }

    internal static void ApplySculptAxis(CharacterCreatorController creator, FaceMorphRegion region, int axis, bool increase, float sliderStep)
    {
        var state = creator.GetFaceMorph(region);
        float Step(float value) => Math.Clamp(MathF.Round(value + (increase ? sliderStep : -sliderStep), 4), -1f, 1f);
        var position = axis == LooksModeConstants.Slide ? Step(state.Position) : state.Position;
        var scale = axis == LooksModeConstants.Scale ? Step(state.Scale) : state.Scale;
        var angle = axis == LooksModeConstants.Rotate ? Step(state.Angle) : state.Angle;
        creator.SetFaceMorph(region, state.TypeIndex, position, scale, angle);
    }
}
