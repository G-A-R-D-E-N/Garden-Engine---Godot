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
    public float Asymmetry { get; init; }

    public string? Shape { get; init; }

    public bool HasSculpt => Position != 0f || Scale != 0f || Angle != 0f || Asymmetry != 0f;

    public static FaceMorphRegionState Default(FaceMorphRegion region) => new(region, 0, 0f, 0f, 0f);

    public FaceMorphRegionState Clamped(int maxTypes = 0, float limit = FaceMorphLimits.VanillaAxis) => this with
    {
        TypeIndex = maxTypes > 0 ? Math.Clamp(TypeIndex, 0, maxTypes - 1) : Math.Max(0, TypeIndex),
        Position = FaceMorphLimits.ClampAxis(Position, limit),
        Scale = FaceMorphLimits.ClampAxis(Scale, limit),
        Angle = FaceMorphLimits.ClampAxis(Angle, limit),
        Asymmetry = FaceMorphLimits.ClampAxis(Asymmetry, limit),
    };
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
    float? PaletteRow = null,
    uint BlendOp = 0);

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

public sealed record FaceMorphWeight(string Name, float Weight, string? TriPath = null)
{
    public float Skew { get; init; }

    public float Scale { get; init; }

    public float Angle { get; init; }

    public bool IsActive =>
        float.IsFinite(Weight) && float.IsFinite(Skew) && float.IsFinite(Scale) && float.IsFinite(Angle)
        && (Weight != 0f || Skew != 0f || Scale != 0f || Angle != 0f);
}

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
    bool FacialHairCleared = false,
    string? EyeFormKey = null,
    bool EyesCleared = false,
    string? FacialHairColorFormKey = null)
{
    public bool VisualEquals(CharGenAppearanceState? other) =>
        CharGenAppearanceEquality.VisualEquals(this, other);

    public bool IsUnmodifiedInitial(string? resolvedInitialPresetId = null) =>
        CharGenAppearanceEquality.IsUnmodifiedInitial(this, resolvedInitialPresetId);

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

    internal static bool IsUnmodifiedInitial(CharGenAppearanceState state, string? resolvedInitialPresetId = null)
    {
        bool isInitialPreset = string.Equals(state.PresetId, CharGenDefaults.DefaultPresetId, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(resolvedInitialPresetId)
                && string.Equals(state.PresetId, resolvedInitialPresetId, StringComparison.OrdinalIgnoreCase));
        if (!isInitialPreset) return false;
        if (state.HairFormKey is not null
            || state.EyebrowFormKey is not null
            || state.FacialHairFormKey is not null
            || state.EyeFormKey is not null
            || state.HairColorFormKey is not null
            || state.FacialHairColorFormKey is not null
            || state.EyeFormKey is not null
            || state.SkinToneFormKey is not null
            || state.HairCleared
            || state.EyebrowsCleared
            || state.FacialHairCleared
            || state.EyesCleared
            || !Equals(state.BodyWeights, BodyWeights.Balanced)
            || state.Extras.Count != 0)
            return false;
        foreach (var (region, morph) in state.FaceMorphs)
            if (!Equals(morph, FaceMorphRegionState.Default(region)))
                return false;
        return true;
    }

    internal static bool CanSkipUnchangedRebake(
        CharGenAppearanceState? appliedState,
        ulong appliedModelId,
        ulong currentModelId,
        CharGenAppearanceState candidate,
        string? resolvedInitialPresetId,
        bool initialRigMatchesDefaultPreset)
    {
        if (currentModelId == 0)
            return false;
        if (appliedState is not null)
            return appliedModelId == currentModelId && appliedState.VisualEquals(candidate);
        return appliedModelId == 0
            && initialRigMatchesDefaultPreset
            && IsUnmodifiedInitial(candidate, resolvedInitialPresetId);
    }

    private static bool CoreFieldsMatch(CharGenAppearanceState a, CharGenAppearanceState b) =>
        string.Equals(a.Sex, b.Sex, StringComparison.Ordinal)
        && string.Equals(a.PresetId, b.PresetId, StringComparison.Ordinal)
        && Equals(a.BodyWeights, b.BodyWeights)
        && string.Equals(a.EyePresetId, b.EyePresetId, StringComparison.Ordinal)
        && string.Equals(a.EyeFormKey, b.EyeFormKey, StringComparison.Ordinal)
        && string.Equals(a.SkinToneFormKey, b.SkinToneFormKey, StringComparison.Ordinal);

    private static bool StyleFieldsMatch(CharGenAppearanceState a, CharGenAppearanceState b) =>
        string.Equals(a.HairFormKey, b.HairFormKey, StringComparison.Ordinal)
        && string.Equals(a.EyebrowFormKey, b.EyebrowFormKey, StringComparison.Ordinal)
        && string.Equals(a.FacialHairFormKey, b.FacialHairFormKey, StringComparison.Ordinal)
        && string.Equals(a.EyeFormKey, b.EyeFormKey, StringComparison.Ordinal)
        && string.Equals(a.HairColorFormKey, b.HairColorFormKey, StringComparison.Ordinal)
        && string.Equals(a.FacialHairColorFormKey, b.FacialHairColorFormKey, StringComparison.Ordinal)
        && a.HairCleared == b.HairCleared
        && a.EyebrowsCleared == b.EyebrowsCleared
        && a.FacialHairCleared == b.FacialHairCleared
        && a.EyesCleared == b.EyesCleared;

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
    IReadOnlyDictionary<FaceMorphRegion, FaceMorphRegionState>? FaceMorphs = null,
    string? FacialHairColorFormKey = null,
    string? EyeFormKey = null);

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
