using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Looks;

internal static class CharGenRadicleCodec
{
    internal const uint ColorFormRemappingIndexFlag = 0x02;
    internal const ushort SlotSkinTone = 12;
    internal const ushort SlotBrows = 23;
    internal const string TintBrowKeyPrefix = "brow_tint:";

    internal static string FormatTintBrowKey(int tintIndex) =>
        string.Create(CultureInfo.InvariantCulture, $"{TintBrowKeyPrefix}{tintIndex}");

    private static readonly Dictionary<uint, CharGenExtraCategory> ExtraCategories = new()
    {
        [1] = CharGenExtraCategory.Blemishes,
        [3] = CharGenExtraCategory.Scars,
        [4] = CharGenExtraCategory.FacePaint,
    };

    internal static CharGenColorSwatch SwatchFromColorForm(ColorForm color, Func<float, float[]?> hairRamp)
    {
        var (r, g, b) = color.IsRemappingIndex
            ? RemappingColor(color.RemappingIndex, hairRamp)
            : (color.Rgba[0] / 255f, color.Rgba[1] / 255f, color.Rgba[2] / 255f);
        var key = FormatFormKey(color.FormKey);
        var name = !string.IsNullOrWhiteSpace(color.EditorId) ? color.EditorId : key;
        float? row = color.IsRemappingIndex && float.IsFinite(color.RemappingIndex) ? Math.Clamp(color.RemappingIndex, 0f, 1f) : null;
        return new CharGenColorSwatch(key, name, r, g, b, PaletteRow: row);
    }

    internal static (float R, float G, float B) ColorFromTemplate(RaceTintTemplateColor tc, Func<float, float[]?> hairRamp) =>
        (tc.ColorFlags & ColorFormRemappingIndexFlag) != 0
            ? RemappingColor(tc.RemappingIndex, hairRamp)
            : (tc.Rgba[0] / 255f, tc.Rgba[1] / 255f, tc.Rgba[2] / 255f);

    internal static float? PaletteRowFromTemplate(RaceTintTemplateColor tc) =>
        (tc.ColorFlags & ColorFormRemappingIndexFlag) != 0 && float.IsFinite(tc.RemappingIndex)
            ? Math.Clamp(tc.RemappingIndex, 0f, 1f)
            : null;

    /* Constraint: an unreadable ramp leaves the colour white (untinted); no stand-in colour values. */
    internal static (float R, float G, float B) RemappingColor(float idx, Func<float, float[]?> hairRamp) =>
        hairRamp(float.IsFinite(idx) ? idx : 0f) is { Length: >= 3 } rgb ? (rgb[0], rgb[1], rgb[2]) : (1f, 1f, 1f);

    internal static FaceMorphRegion? TryMapMorphRegion(string groupName)
    {
        if (string.IsNullOrWhiteSpace(groupName)) return null;
        if (groupName.Contains("Forehead", StringComparison.OrdinalIgnoreCase)) return FaceMorphRegion.Forehead;
        if (groupName.Contains("Brow", StringComparison.OrdinalIgnoreCase)) return FaceMorphRegion.Brows;
        if (groupName.Contains("Eye", StringComparison.OrdinalIgnoreCase)) return FaceMorphRegion.Eyes;
        if (groupName.Contains("Nose", StringComparison.OrdinalIgnoreCase)) return FaceMorphRegion.Nose;
        if (groupName.Contains("Cheek", StringComparison.OrdinalIgnoreCase)) return FaceMorphRegion.Cheeks;
        if (groupName.Contains("Mouth", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Lip", StringComparison.OrdinalIgnoreCase)) return FaceMorphRegion.Mouth;
        if (groupName.Contains("Chin", StringComparison.OrdinalIgnoreCase)) return FaceMorphRegion.Chin;
        if (groupName.Contains("Jaw", StringComparison.OrdinalIgnoreCase)) return FaceMorphRegion.Jaw;
        if (groupName.Contains("Neck", StringComparison.OrdinalIgnoreCase)) return FaceMorphRegion.Neck;
        if (groupName.Contains("Ear", StringComparison.OrdinalIgnoreCase)) return FaceMorphRegion.Ears;
        return null;
    }

    internal static CharGenExtraCategory ClassifyExtraCategory(string groupName, uint categoryIndex)
    {
        if (groupName.Contains("Scar", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Damage", StringComparison.OrdinalIgnoreCase))
            return CharGenExtraCategory.Scars;
        if (groupName.Contains("Paint", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Tattoo", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Marking", StringComparison.OrdinalIgnoreCase))
            return CharGenExtraCategory.FacePaint;
        if (groupName.Contains("Blemish", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Freckle", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Mole", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Complexion", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Grime", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Age", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Stubble", StringComparison.OrdinalIgnoreCase))
            return CharGenExtraCategory.Blemishes;
        if (groupName.Contains("Makeup", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Lip", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Eye", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Blush", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Cheek", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Liner", StringComparison.OrdinalIgnoreCase)
            || groupName.Contains("Shadow", StringComparison.OrdinalIgnoreCase))
            return CharGenExtraCategory.Makeup;
        return ExtraCategories.GetValueOrDefault(categoryIndex, CharGenExtraCategory.Makeup);
    }

    internal static string FormatFormKey(RecordInfo info) => RecordKey.Format(info.FormKey);

    internal static string FormatFormKey(FormKey key) => RecordKey.Format(key);
}
