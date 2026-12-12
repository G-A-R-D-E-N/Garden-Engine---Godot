using System;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Ui.Records;

public sealed class PlayerLightProfile
{
    public const uint SpotShadowFlag = 0x00000400u;
    public const uint SpotFlag = 0x00004000u;

    public PlayerLightProfile(LightRow row, bool present, string? editorId)
    {
        Row = row;
        Present = present;
        EditorId = editorId;
    }

    public LightRow Row { get; }

    public bool Present { get; }

    public string? EditorId { get; }

    public float RangeMeters => Present ? Row.Radius / WorldScale.Fo4UnitsPerMeter : 0f;

    public bool IsSpot => Present && (Row.Flags & (SpotShadowFlag | SpotFlag)) != 0;

    public float SpotAngleDegrees
    {
        get
        {
            float fov = Row.Fov;
            if (!float.IsFinite(fov) || fov <= 0f) return 45f;
            return Math.Clamp(fov * 0.5f, 1f, 89f);
        }
    }

    public float SpotAttenuation => Row.FalloffExponent > 0.05f && Row.FalloffExponent < 20f ? Row.FalloffExponent : 1f;

    public float EnergyScale => Present ? Math.Abs(Row.Fade) * Row.Scalar : 0f;

    public float AttenuationAt(float distanceMeters)
    {
        if (!Present || RangeMeters <= 0f || !float.IsFinite(distanceMeters) || distanceMeters < 0f) return 0f;
        float x = Math.Clamp(distanceMeters / RangeMeters, 0f, 1f);
        float exponent = Row.Exponent ?? 2f;
        float level = Math.Clamp(Row.Scalar * MathF.Pow(x, exponent) + Row.Constant, 0f, 1f);
        return MathF.Pow(1f - level, 2.2f);
    }
}

public sealed class PlayerLightSettings
{
    public PlayerLightSettings(float? colorR, float? colorG, float? colorB, float detectionSneakLight)
    {
        ColorR = colorR;
        ColorG = colorG;
        ColorB = colorB;
        DetectionSneakLight = detectionSneakLight;
    }

    public float? ColorR { get; }

    public float? ColorG { get; }

    public float? ColorB { get; }

    public float DetectionSneakLight { get; }

    public bool HasPipBoyColor => ColorR.HasValue && ColorG.HasValue && ColorB.HasValue;

    public static readonly PlayerLightSettings Missing = new(null, null, null, 1f);

    public static PlayerLightSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        float? r = Gmst(reader, "fPipboyEffectColorR");
        float? g = Gmst(reader, "fPipboyEffectColorG");
        float? b = Gmst(reader, "fPipboyEffectColorB");
        float? light = Gmst(reader, "fDetectionSneakLightRun")
            ?? Gmst(reader, "fDetectionSneakLightWalk")
            ?? Gmst(reader, "fDetectionSneakLight");
        float multiplier = light.HasValue && float.IsFinite(light.Value) && light.Value >= 0f ? light.Value : 1f;
        return new PlayerLightSettings(r, g, b, multiplier);
    }

    private static float? Gmst(IRecordReader reader, string editorId)
    {
        float value = PickpocketSettings.Value(reader, editorId, float.NaN);
        return float.IsFinite(value) ? value : null;
    }
}

public enum PlayerLightKind { Off, Omni, Spot }

public sealed class PlayerLightSelection
{
    public PlayerLightSelection(PlayerLightKind kind, PlayerLightProfile? profile)
    {
        Kind = kind;
        Profile = profile;
    }

    public PlayerLightKind Kind { get; }

    public PlayerLightProfile? Profile { get; }

    public bool Active => Kind != PlayerLightKind.Off && Profile is { Present: true };
}

public static class PlayerLightProfiles
{
    private const string PipBoyLightDefaultObject = "PipBoyLight_DO";
    private const string PowerArmorLightDefaultObject = "PowerArmorLight_DO";
    private const string DefaultObjectPath = "DFOB\\Object";
    private const string PowerArmorFrameArmorDefaultObject = "PowerArmorDefaultFrameArmor_DO";

    private static readonly string[] LightLinkPaths = { "ARMO\\EmbeddedLight" };


    public static (PlayerLightProfile PipBoy, PlayerLightProfile Headlamp, PlayerLightSettings Settings) ReadAll(IRecordReader? reader)
    {
        if (reader is null) return (Missing(), Missing(), PlayerLightSettings.Missing);
        PlayerLightProfile pipBoy = ReadLinked(reader, PipBoyLightId(reader));
        PlayerLightProfile headlamp = ReadLinked(reader, HeadlampLightId(reader));
        return (pipBoy, headlamp, PlayerLightSettings.Read(reader));
    }

    public static PlayerLightSelection Select(PlayerLightProfile? pipBoy, PlayerLightProfile? headlamp, bool on, bool inPowerArmor)
    {
        if (!on) return new PlayerLightSelection(PlayerLightKind.Off, null);
        if (inPowerArmor)
            return headlamp is { Present: true } ? new PlayerLightSelection(PlayerLightKind.Spot, headlamp) : new PlayerLightSelection(PlayerLightKind.Off, null);
        return pipBoy is { Present: true } ? new PlayerLightSelection(PlayerLightKind.Omni, pipBoy) : new PlayerLightSelection(PlayerLightKind.Off, null);
    }

    public static (float R, float G, float B) EffectiveColor(PlayerLightProfile profile, PlayerLightSettings settings, PlayerLightKind kind)
    {
        if (kind == PlayerLightKind.Omni && settings.HasPipBoyColor)
            return (Channel(settings.ColorR!.Value), Channel(settings.ColorG!.Value), Channel(settings.ColorB!.Value));
        return (profile.Row.Red / 255f, profile.Row.Green / 255f, profile.Row.Blue / 255f);
    }

    public static float StealthLevel(PlayerLightProfile? pipBoy, PlayerLightProfile? headlamp, PlayerLightSettings settings, bool on, bool inPowerArmor, float distanceMeters)
    {
        var selection = Select(pipBoy, headlamp, on, inPowerArmor);
        if (!selection.Active) return 0f;
        float level = selection.Profile!.AttenuationAt(distanceMeters) * selection.Profile.EnergyScale * settings.DetectionSneakLight;
        return float.IsFinite(level) ? Math.Clamp(level, 0f, 1f) : 0f;
    }

    private static float Channel(float value)
    {
        float unit = value > 1f ? value / 255f : value;
        return Math.Clamp(unit, 0f, 1f);
    }

    private static PlayerLightProfile Missing() => new(LightRows.Read(_ => null, _ => false), false, null);

    private static PlayerLightProfile ReadLinked(IRecordReader reader, string? id)
    {
        if (id is null) return Missing();
        try
        {
            return ReadId(reader, id);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            return Missing();
        }
    }

    private static PlayerLightProfile ReadId(IRecordReader reader, string id)
    {
        Func<string, string?> row = path => reader.Scalar(id, path);
        if (!LightRows.HasData(row)) return Missing();
        return new PlayerLightProfile(LightRows.Read(row, _ => false), true, reader.EditorId(id));
    }

    private static string? PipBoyLightId(IRecordReader reader)
        => DefaultObjectLink(reader, PipBoyLightDefaultObject);

    private static string? HeadlampLightId(IRecordReader reader)
    {
        if (DefaultObjectLink(reader, PowerArmorLightDefaultObject) is { } light) return light;
        if (DefaultObjectLink(reader, PowerArmorFrameArmorDefaultObject) is { } frameArmor
            && LightLinkOf(reader, frameArmor, LightLinkPaths) is { } frameLight) return frameLight;
        return null;
    }

    private static string? LightLinkOf(IRecordReader reader, string id, string[] paths)
    {
        foreach (string path in paths)
            if (RecordRows.Link(reader, id, path) is { } light) return light;
        return null;
    }

    private static string? DefaultObjectLink(IRecordReader reader, string defaultObject) =>
        reader.FindEditorId(defaultObject, "DFOB") is { } dfob ? RecordRows.Link(reader, dfob, DefaultObjectPath) : null;
}
