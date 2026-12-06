using System;
using System.Collections.Generic;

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
    string MeshEntry = "");

public sealed record CharGenColorSwatch(
    string FormKey,
    string Name,
    float R,
    float G,
    float B,
    float A = 1f);

public sealed record CharGenExtraOption(
    string Id,
    string Name,
    CharGenExtraCategory Category,
    int TintIndex);

public sealed record CharGenExtraLayer(
    string Id,
    CharGenExtraCategory Category,
    string ColorFormKey,
    float Opacity);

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
    string? EyePresetId = null)
{
    public static CharGenAppearanceState Default(string? sex = null, string? playerName = null, string? presetId = null)
    {
        var normalizedSex = CharGenDefaults.NormalizeSex(sex);
        var name = string.IsNullOrWhiteSpace(playerName) ? CharGenDefaults.DefaultNameFor(normalizedSex) : playerName.Trim();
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

public interface ICharGenInputLock
{
    void Push(string layerId);

    void Pop(string layerId);
}
