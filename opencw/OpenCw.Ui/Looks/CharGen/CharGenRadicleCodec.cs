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

    private static readonly (float R, float G, float B)[] HairRemappingPalette =
    [
        (0.76f, 0.34f, 0.56f), (0.56f, 0.16f, 0.34f), (0.68f, 0.16f, 0.14f), (0.78f, 0.40f, 0.14f),
        (0.84f, 0.58f, 0.68f), (0.62f, 0.72f, 0.24f), (0.24f, 0.56f, 0.28f), (0.18f, 0.52f, 0.50f),
        (0.22f, 0.36f, 0.68f), (0.42f, 0.24f, 0.58f), (0.44f, 0.20f, 0.12f), (0.36f, 0.24f, 0.15f),
        (0.32f, 0.19f, 0.12f), (0.58f, 0.49f, 0.32f), (0.19f, 0.13f, 0.09f), (0.82f, 0.78f, 0.66f),
        (0.76f, 0.65f, 0.42f), (0.46f, 0.14f, 0.10f), (0.22f, 0.15f, 0.10f), (0.09f, 0.09f, 0.10f),
        (0.26f, 0.19f, 0.14f), (0.14f, 0.11f, 0.09f), (0.44f, 0.46f, 0.49f), (0.54f, 0.54f, 0.53f),
        (0.84f, 0.79f, 0.62f), (0.86f, 0.85f, 0.82f), (0.58f, 0.20f, 0.12f), (0.38f, 0.36f, 0.34f),
        (0.72f, 0.73f, 0.75f), (0.74f, 0.58f, 0.30f), (0.48f, 0.34f, 0.21f), (0.68f, 0.32f, 0.18f),
    ];

    private static readonly Dictionary<uint, CharGenExtraCategory> ExtraCategories = new()
    {
        [1] = CharGenExtraCategory.Blemishes,
        [3] = CharGenExtraCategory.Scars,
        [4] = CharGenExtraCategory.FacePaint,
    };

    internal static CharGenColorSwatch SwatchFromColorForm(ColorForm color)
    {
        var (r, g, b) = color.IsRemappingIndex
            ? RemappingColor(color.RemappingIndex)
            : (color.Rgba[0] / 255f, color.Rgba[1] / 255f, color.Rgba[2] / 255f);
        var key = FormatFormKey(color.FormKey);
        var name = !string.IsNullOrWhiteSpace(color.EditorId) ? color.EditorId : key;
        return new CharGenColorSwatch(key, name, r, g, b);
    }

    internal static (float R, float G, float B) ColorFromTemplate(RaceTintTemplateColor tc) =>
        (tc.ColorFlags & ColorFormRemappingIndexFlag) != 0
            ? RemappingColor(tc.RemappingIndex)
            : (tc.Rgba[0] / 255f, tc.Rgba[1] / 255f, tc.Rgba[2] / 255f);

    internal static (float R, float G, float B) RemappingColor(float idx)
    {
        var bucket = float.IsFinite(idx)
            ? Math.Clamp((int)(idx * HairRemappingPalette.Length), 0, HairRemappingPalette.Length - 1)
            : 0;
        return HairRemappingPalette[bucket];
    }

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

    internal static string? BaseDataOwnerKey(IRecordSource source, string key)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!RecordKey.TryParse(key, out var plugin, out var local)) return null;
        FormKey owner;
        try
        {
            var env = source.Environment;
            if (env.Winner(new FormKey(plugin, local)) is not { } record) return null;
            var template = env.NpcTemplateSource(record, Radicle.Interop.Native.NpcTemplateSlot.BaseData);
            if (template.Reason is not (Radicle.Interop.Native.NpcTemplateReason.Own or Radicle.Interop.Native.NpcTemplateReason.TemplateNpc)) return null;
            owner = template.Source;
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException) { return null; }
        return RecordKey.Format(owner);
    }

    internal static bool? FemaleOf(IRecordSource source, string key)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!RecordKey.TryParse(key, out var plugin, out var local)) return null;
        try
        {
            var env = source.Environment;
            if (env.Winner(new FormKey(plugin, local)) is not { } record) return null;
            return env.NpcVisual(record, 1, 0).Female;
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException) { return null; }
    }

    internal static string FormatFormKey(RecordInfo info) => RecordKey.Format(info.FormKey);

    internal static string FormatFormKey(FormKey key) => RecordKey.Format(key);
}
