using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public enum PipBoyProjectionMode
{
    Hidden,
    Projected3D,
    Overlay2D,
}

public static class PipBoyWearableRules
{
    public const string ArmorAddonLinkSubrecord = "MODL";
    public const string ArmorTemplateLinkSubrecord = "TNAM";
    public const int StageWidth = 876;
    public const int StageHeight = 700;
    public const float DefaultRaiseBlendThreshold = 0.05f;

    public const string PipBoyFovSetting = "fPipboy1stPersonFOV";
    public const double FallbackPipBoyHorizontalFov = 47.0;
    public const double MinPipBoyVerticalFov = 20.0;
    public const double MaxPipBoyVerticalFov = 60.0;

    public static readonly IReadOnlyList<string> ForearmBoneCandidates =
    [
        "PipboyBone",
        "LArm_Forearm3",
        "LArm_Forearm2",
        "LArm_Hand",
    ];

    private static readonly string[] ScreenExactNames =
    [
        PipBoyScreen.ShapeName,
        "Screen",
        "PipboyScreen",
        "PipBoyScreen",
        "ScreenMesh",
    ];

    private static readonly string[] ScreenPrefixes =
    [
        "Screen_",
        "Screen:",
        "PipboyScreen_",
        "PipboyScreen:",
        "PipBoyScreen_",
        "PipBoyScreen:",
    ];

    private static readonly string[] MaleFirstPersonArmaFields =
    [
        "ARMA\\FirstPersonMaleModel",
        "ARMA\\FirstPersonFemaleModel",
        "ARMA\\BipedMaleModel",
        "ARMA\\BipedFemaleModel",
    ];

    private static readonly string[] FemaleFirstPersonArmaFields =
    [
        "ARMA\\FirstPersonFemaleModel",
        "ARMA\\FirstPersonMaleModel",
        "ARMA\\BipedFemaleModel",
        "ARMA\\BipedMaleModel",
    ];

    private static readonly string[] MaleThirdPersonArmaFields =
    [
        "ARMA\\BipedMaleModel",
        "ARMA\\BipedFemaleModel",
        "ARMA\\FirstPersonMaleModel",
        "ARMA\\FirstPersonFemaleModel",
    ];

    private static readonly string[] FemaleThirdPersonArmaFields =
    [
        "ARMA\\BipedFemaleModel",
        "ARMA\\BipedMaleModel",
        "ARMA\\FirstPersonFemaleModel",
        "ARMA\\FirstPersonMaleModel",
    ];

    public static string? ResolvePipBoyArmorId(IRecordReader? reader) =>
        PipBoyAccess.ItemId(reader) is { Length: > 0 } dfobItem ? dfobItem : null;

    public static string? ResolveModelPath(IRecordReader? reader, bool female, bool firstPerson)
    {
        if (reader is null || ResolvePipBoyArmorId(reader) is not { } armoId)
            return null;
        var addons = reader.FormLinks(armoId, ArmorAddonLinkSubrecord);
        if (addons.Count == 0 && reader.FormLinks(armoId, ArmorTemplateLinkSubrecord) is [var template, ..])
            addons = reader.FormLinks(template, ArmorAddonLinkSubrecord);
        var fields = ArmaFieldOrder(female, firstPerson);
        for (int f = 0; f < fields.Length; f++)
        {
            for (int a = 0; a < addons.Count; a++)
            {
                if (ReadModelField(reader, addons[a], fields[f]) is { } normalized)
                    return normalized;
            }
        }
        var worldFields = female
            ? new[] { "ARMO\\FemaleWorldModel", "ARMO\\MaleWorldModel" }
            : new[] { "ARMO\\MaleWorldModel", "ARMO\\FemaleWorldModel" };
        for (int i = 0; i < worldFields.Length; i++)
        {
            if (ReadModelField(reader, armoId, worldFields[i]) is { } worldModel)
                return worldModel;
        }
        return null;
    }

    public static string? NormalizeMeshPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var normalized = raw.Trim().Replace('\\', '/').TrimStart('/');
        if (normalized.Length == 0)
            return null;
        return normalized.StartsWith("meshes/", StringComparison.OrdinalIgnoreCase)
            ? normalized
            : "meshes/" + normalized;
    }

    public static (int Index, string Name)? ResolveForearmBone(IReadOnlyList<string>? boneNames)
    {
        if (boneNames is null || boneNames.Count == 0)
            return null;
        for (int c = 0; c < ForearmBoneCandidates.Count; c++)
        {
            var candidate = ForearmBoneCandidates[c];
            for (int b = 0; b < boneNames.Count; b++)
            {
                if (string.Equals(boneNames[b], candidate, StringComparison.OrdinalIgnoreCase))
                    return (b, boneNames[b]);
            }
        }
        return null;
    }

    public static bool IsScreenSurfaceName(string? nodeName)
    {
        if (string.IsNullOrWhiteSpace(nodeName))
            return false;
        var trimmed = nodeName.Trim();
        if (PipBoyScreen.IsGlowShape(trimmed) || trimmed.StartsWith("ScreenStealthBoy", StringComparison.OrdinalIgnoreCase))
            return false;
        for (int i = 0; i < ScreenExactNames.Length; i++)
        {
            if (string.Equals(trimmed, ScreenExactNames[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        for (int i = 0; i < ScreenPrefixes.Length; i++)
        {
            if (trimmed.StartsWith(ScreenPrefixes[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static PipBoyProjectionMode EvaluateProjectionMode(
        bool isOpen,
        float pipBoyBlend,
        bool hasVisibleScreenMesh,
        bool requireFirstPersonRaise = false)
    {
        if (!isOpen)
            return PipBoyProjectionMode.Hidden;
        if (!hasVisibleScreenMesh)
            return PipBoyProjectionMode.Overlay2D;
        return PipBoyProjectionMode.Projected3D;
    }

    public static (int Width, int Height) StageViewportSize(double stageWidth, double stageHeight)
    {
        if (stageWidth >= 1 && stageHeight >= 1 && double.IsFinite(stageWidth) && double.IsFinite(stageHeight))
            return ((int)Math.Ceiling(stageWidth), (int)Math.Ceiling(stageHeight));
        return (StageWidth, StageHeight);
    }

    public static float ResolvePipBoyVerticalFov(double? horizontalFovDegrees, double viewportAspect)
    {
        double hFov = horizontalFovDegrees is { } value && double.IsFinite(value) && value is > 10.0 and < 140.0
            ? value
            : FallbackPipBoyHorizontalFov;
        double aspect = double.IsFinite(viewportAspect) && viewportAspect > 0.25 ? viewportAspect : 16.0 / 9.0;
        double halfRad = hFov * (Math.PI / 360.0);
        double vRad = 2.0 * Math.Atan(Math.Tan(halfRad) / aspect);
        double vDeg = vRad * (180.0 / Math.PI);
        return (float)Math.Clamp(vDeg, MinPipBoyVerticalFov, MaxPipBoyVerticalFov);
    }

    private static string[] ArmaFieldOrder(bool female, bool firstPerson) =>
        firstPerson
            ? (female ? FemaleFirstPersonArmaFields : MaleFirstPersonArmaFields)
            : (female ? FemaleThirdPersonArmaFields : MaleThirdPersonArmaFields);

    private static string? ReadModelField(IRecordReader reader, string id, string path)
    {
        var raw = reader.Text(id, path);
        if (string.IsNullOrWhiteSpace(raw))
            raw = reader.Scalar(id, path);
        return NormalizeMeshPath(raw);
    }
}
