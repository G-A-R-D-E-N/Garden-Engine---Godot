using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Looks;

public enum CharGenTab
{
    Identity,
    Presets,
    Face,
    HairBrows,
    Extras,
    Body,
}

public enum FaceMorphRegion
{
    Forehead,
    Eyes,
    Brows,
    Nose,
    Cheeks,
    Mouth,
    Chin,
    Jaw,
    Neck,
    Ears,
}

public enum CharGenExtraCategory
{
    Makeup,
    Blemishes,
    Scars,
    FacePaint,
}

public sealed record FaceMorphRegionState(
    FaceMorphRegion Region,
    int TypeIndex,
    float Position,
    float Scale,
    float Angle)
{
    public static FaceMorphRegionState Default(FaceMorphRegion region) => new(region, 0, 0f, 0f, 0f);

    public FaceMorphRegionState Clamped(int maxTypes = 0)
    {
        var safeType = maxTypes > 0 ? Math.Clamp(TypeIndex, 0, maxTypes - 1) : Math.Max(0, TypeIndex);
        return new FaceMorphRegionState(
            Region,
            safeType,
            float.IsFinite(Position) ? Math.Clamp(Position, -1f, 1f) : 0f,
            float.IsFinite(Scale) ? Math.Clamp(Scale, -1f, 1f) : 0f,
            float.IsFinite(Angle) ? Math.Clamp(Angle, -1f, 1f) : 0f);
    }
}

public sealed record CharGenHeadPartOption(
    string FormKey,
    string Name,
    uint PartType,
    bool Male,
    bool Female,
    string MeshEntry = "",
    int TintIndex = -1,
    string MaskTexture = "",
    uint BlendOp = 0);

public sealed record CharGenColorSwatch(
    string FormKey,
    string Name,
    float R,
    float G,
    float B,
    float A = 1f,
    float? PaletteRow = null);

public sealed record CharGenExtraOption(
    string Id,
    string Name,
    CharGenExtraCategory Category,
    int TintIndex,
    string MaskTexture = "",
    uint BlendOp = 0,
    ushort Slot = 0,
    bool Female = false,
    string DefaultColorFormKey = "");

public sealed record CharGenExtraLayer(
    string Id,
    CharGenExtraCategory Category,
    string ColorFormKey,
    float Opacity);

public sealed record FaceMorphWeight(string Name, float Weight, string? TriPath = null);

public sealed record CharGenAppearanceState(
    string Sex,
    string PlayerName,
    string PresetId,
    string? HairFormKey,
    string? EyebrowFormKey,
    string? FacialHairFormKey,
    string? HairColorFormKey,
    BodyWeights BodyWeights,
    IReadOnlyDictionary<FaceMorphRegion, FaceMorphRegionState> FaceMorphs,
    IReadOnlyList<CharGenExtraLayer> Extras,
    string? EyePresetId = null,
    string? SkinToneFormKey = null,
    bool HairCleared = false,
    bool EyebrowsCleared = false,
    bool FacialHairCleared = false)
{
    public bool VisualEquals(CharGenAppearanceState? other) =>
        CharGenAppearanceEquality.VisualEquals(this, other);

    public static CharGenAppearanceState Default(string? sex = null, string? playerName = null, string? presetId = null)
    {
        var normalizedSex = CharGenDefaults.NormalizeSex(sex);
        var name = playerName?.Trim() ?? string.Empty;
        var preset = string.IsNullOrWhiteSpace(presetId) ? CharGenDefaults.DefaultPresetId : presetId.Trim();
        return new CharGenAppearanceState(
            normalizedSex,
            name,
            preset,
            null,
            null,
            null,
            null,
            BodyWeights.Balanced,
            new Dictionary<FaceMorphRegion, FaceMorphRegionState>(),
            Array.Empty<CharGenExtraLayer>());
    }
}

internal static class CharGenAppearanceEquality
{
    internal static bool VisualEquals(CharGenAppearanceState left, CharGenAppearanceState? right)
    {
        if (right is null) return false;
        if (ReferenceEquals(left, right)) return true;
        return CoreFieldsMatch(left, right)
            && StyleFieldsMatch(left, right)
            && MorphsMatch(left.FaceMorphs, right.FaceMorphs)
            && ExtrasMatch(left.Extras, right.Extras);
    }

    private static bool CoreFieldsMatch(CharGenAppearanceState a, CharGenAppearanceState b) =>
        string.Equals(a.Sex, b.Sex, StringComparison.Ordinal)
        && string.Equals(a.PresetId, b.PresetId, StringComparison.Ordinal)
        && Equals(a.BodyWeights, b.BodyWeights)
        && string.Equals(a.EyePresetId, b.EyePresetId, StringComparison.Ordinal)
        && string.Equals(a.SkinToneFormKey, b.SkinToneFormKey, StringComparison.Ordinal);

    private static bool StyleFieldsMatch(CharGenAppearanceState a, CharGenAppearanceState b) =>
        string.Equals(a.HairFormKey, b.HairFormKey, StringComparison.Ordinal)
        && string.Equals(a.EyebrowFormKey, b.EyebrowFormKey, StringComparison.Ordinal)
        && string.Equals(a.FacialHairFormKey, b.FacialHairFormKey, StringComparison.Ordinal)
        && string.Equals(a.HairColorFormKey, b.HairColorFormKey, StringComparison.Ordinal)
        && a.HairCleared == b.HairCleared
        && a.EyebrowsCleared == b.EyebrowsCleared
        && a.FacialHairCleared == b.FacialHairCleared;

    private static bool MorphsMatch(
        IReadOnlyDictionary<FaceMorphRegion, FaceMorphRegionState> a,
        IReadOnlyDictionary<FaceMorphRegion, FaceMorphRegionState> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (region, morph) in a)
            if (!b.TryGetValue(region, out var other) || !Equals(morph, other))
                return false;
        return true;
    }

    private static bool ExtrasMatch(IReadOnlyList<CharGenExtraLayer> a, IReadOnlyList<CharGenExtraLayer> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (!Equals(a[i], b[i]))
                return false;
        return true;
    }
}

public interface ICharGenInputLock
{
    void Push(string layerId);

    void Pop(string layerId);
}

public sealed record CharGenPresetAppearance(
    string? SkinToneFormKey = null,
    float[]? SkinTintRgba = null,
    string? HairFormKey = null,
    string? EyebrowFormKey = null,
    string? FacialHairFormKey = null,
    string? HairColorFormKey = null,
    BodyWeights? BodyWeights = null,
    IReadOnlyList<CharGenExtraLayer>? Extras = null,
    IReadOnlyList<FaceMorphWeight>? MorphWeights = null,
    IReadOnlyDictionary<FaceMorphRegion, FaceMorphRegionState>? FaceMorphs = null);

public sealed record CharGenPreset(string Id, string Label, string Description)
{
    public CharGenPresetAppearance? Appearance { get; init; }
}

public static class CharGenDefaults
{
    public const string Male = PlayerBodyLooks.Male;
    public const string Female = PlayerBodyLooks.Female;
    public const string FallbackName = "Player";
    public const string DefaultPresetId = "preset_default";

    public static readonly IReadOnlyList<CharGenPreset> Presets = new CharGenPreset[]
    {
        new(DefaultPresetId, "Default", "Standard pre-war appearance."),
        new("preset_rugged", "Rugged", "Weathered features and heavier brow."),
        new("preset_classic", "Classic", "Clean-cut Sanctuary Hills look."),
    };

    public static string NormalizeSex(string? sex) =>
        string.Equals(sex, Female, StringComparison.OrdinalIgnoreCase) ? Female : Male;

    public static string NormalizePreset(string? presetId) =>
        Presets.Any(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase))
            ? Presets.First(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase)).Id
            : DefaultPresetId;
}
