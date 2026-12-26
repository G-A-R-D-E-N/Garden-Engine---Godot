using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Looks;

internal static class LooksHintBuilder
{
    internal static int PresetIndex(CharacterCreatorController creator) =>
        Math.Max(0, creator.Catalog.PresetsFor(creator.SelectedSex).ToList()
            .FindIndex(p => string.Equals(p.Id, creator.SelectedPresetId, StringComparison.OrdinalIgnoreCase)));

    internal static string? PartName(CharGenCatalog catalog, int part) => part switch
    {
        LooksModeConstants.NoPart => null,
        LooksModeConstants.BeardPart => LooksModeConstants.FaceLabelKeyFacialHair,
        LooksModeConstants.HairPart => LooksModeConstants.FaceLabelKeyHair,
        _ => catalog.RegionNames.TryGetValue((FaceMorphRegion)part, out var name) && name.Length > 0 ? name : null,
    };

    internal static string? FaceLabel(CharGenCatalog catalog, LooksEdit edit, LooksMode mode, LooksFeature feature, int part)
    {
        if (edit == LooksEdit.Haircut && mode != LooksMode.Hair)
            return null;
        return mode switch
        {
            LooksMode.Face => PartName(catalog, part),
            LooksMode.Hair => edit == LooksEdit.BodyMod ? null : LooksModeConstants.FaceLabelKeyHair,
            LooksMode.Sculpt => PartName(catalog, part),
            LooksMode.Feature => feature switch
            {
                LooksFeature.Beard => LooksModeConstants.FaceLabelKeyFacialHair,
                LooksFeature.Hair or LooksFeature.HairColor => LooksModeConstants.FaceLabelKeyHair,
                LooksFeature.Eyes => PartName(catalog, (int)FaceMorphRegion.Eyes),
                LooksFeature.Morphs => PartName(catalog, part),
                _ => null,
            },
            _ => null,
        };
    }

    internal static IReadOnlyList<LooksHint> Build(
        CharacterCreatorController creator,
        LooksExtrasEditor extras,
        IReadOnlyList<LooksFeatureRow> rows,
        LooksEdit edit,
        LooksMode mode,
        LooksFeature feature,
        int part)
    {
        var list = new List<LooksHint>();
        var cg = edit == LooksEdit.CharGen;
        var cgb = edit != LooksEdit.Haircut;
        var start = mode == LooksMode.Start;
        var face = mode == LooksMode.Face;
        var hair = mode == LooksMode.Hair && edit != LooksEdit.BodyMod;
        var sculpt = mode == LooksMode.Sculpt;
        var featureMode = mode == LooksMode.Feature;
        var body = mode == LooksMode.Body;
        var category = mode == LooksMode.FeatureCategory;
        var onRegion = part is >= 0 and < LooksModeConstants.RegionCount;

        if (start && cg)
            list.Add(new LooksHint("$$FACE " + (PresetIndex(creator) + 1).ToString("00", CultureInfo.InvariantCulture), "A", 'I', "D", 'N'));
        if (start && cgb)
        {
            list.Add(new LooksHint("$FACE", "F", 'A'));
            list.Add(new LooksHint("$EXTRAS", "E", 'C'));
        }
        if (start && cg && creator.AllowSexSwap)
            list.Add(new LooksHint("$SEX", "X", 'D'));
        if (start && cgb)
            list.Add(new LooksHint("$BODY", "B", 'B'));
        if (face && cgb)
            list.Add(new LooksHint("$SCULPT", "S", 'A', Enabled: onRegion));
        if (hair)
            list.Add(new LooksHint("$STYLE", "S", 'A', Enabled: LooksFeatureRows.HairRows(creator).Count > 1));
        if (face && cgb)
            list.Add(TypeHint(creator, part, onRegion));
        else if (hair && edit == LooksEdit.Haircut && !creator.IsFemale)
            list.Add(new LooksHint("$FACIAL HAIR", "T", 'C', Enabled: creator.Catalog.FacialHairFor(creator.SelectedSex).Count > 0));
        if (face && cgb)
            list.Add(new LooksHint("$COLOR", "C", 'D', Enabled: part == (int)FaceMorphRegion.Eyes && creator.Catalog.EyesFor(creator.SelectedSex).Count > 0));
        else if (hair)
            list.Add(new LooksHint("$COLOR", "C", 'D', Enabled: creator.Catalog.HairColors.Count > 0));
        if ((face || hair) && cgb)
            list.Add(new LooksHint("$BACK", "Esc", 'B'));
        if (sculpt)
        {
            list.Add(new LooksHint("$SLIDE", "MOUSEWHEEL", 'r'));
            list.Add(new LooksHint("$ROTATE", "A", 'G', "D", 'L'));
            list.Add(new LooksHint("$SCALE", "S", 'q', "W"));
        }
        if (featureMode && feature == LooksFeature.Extras && extras.ModifierHint() is { } modifier)
            list.Add(modifier);
        if (sculpt || featureMode || body)
            list.Add(new LooksHint("$ACCEPT", "E", 'A'));
        if (featureMode && feature == LooksFeature.Extras)
            list.Add(new LooksHint(extras.IsApplied(rows, extras.SelectedIndex) ? "$REMOVE" : "$APPLY", "SPACE", 'C'));
        if (sculpt || featureMode || body)
            list.Add(new LooksHint("$CANCEL", "Esc", 'B'));
        if (start || hair && edit == LooksEdit.Haircut)
            list.Add(new LooksHint("$DONE", "Enter", 'O'));
        if (category)
        {
            list.Add(new LooksHint("$SELECT", "E", 'A'));
            list.Add(new LooksHint("$REMOVE ALL", "R", 'D', Enabled: extras.HasExtras()));
            list.Add(new LooksHint("$BACK", "Esc", 'B'));
        }
        return list;
    }

    private static LooksHint TypeHint(CharacterCreatorController creator, int part, bool onRegion) => part == LooksModeConstants.BeardPart
        ? new LooksHint("$FACIAL HAIR", "T", 'C', Enabled: creator.Catalog.FacialHairFor(creator.SelectedSex).Count > 0)
        : new LooksHint("$TYPE", "T", 'C', Enabled: onRegion && LooksFeatureRows.MorphRows(creator, part).Count > 0);
}
