namespace OpenCommonwealth.Services.Ui.Records
{
using System;
using System.Globalization;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services;

public static class AcousticRecords
{
    public const string AcousticSignature = "ASPC";
    public const string ReverbSignature = "REVB";
    public const string AcousticSpaceIsInteriorPath = "ASPC\\IsInterior";
    public const string AcousticSpaceWeatherAttenuationPath = "ASPC\\WeatherAttenuation";
    public const string AcousticSpaceLoopingSoundPath = "ASPC\\LoopingSound";
    public const string AcousticSpaceRegionSoundPath = "ASPC\\RegionSound";
    public const string AcousticSpaceEnvironmentTypePath = "ASPC\\EnvironmentType";
    public const string DecayTimePath = "REVB\\DecayTime";
    public const string HfDecayRatioPath = "REVB\\DecayHFRatio";
    public const string ReflectionsPath = "REVB\\Reflections";
    public const string ReverbLevelPath = "REVB\\ReverbAmp";
    public const string DiffusionPath = "REVB\\Diffusion";
    public const string DensityPath = "REVB\\Density";
    public const string EarlyDelayPath = "REVB\\ReflectDelay";
    public const string LateDelayPath = "REVB\\ReverbDelay";
    public const string FadeOutStartPath = "SOPM\\FadeOutDistanceStart";
    public const string FadeOutEndPath = "SOPM\\FadeOutDistanceEnd";
    public const string StaticAttenuationPath = "SOPM\\StaticAttenuation";
    public const string OutputModelPath = "SNDR\\OutputModel";

    public static AcousticSpaceFacts? Of(IRecordReader records, string spaceId)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (string.IsNullOrWhiteSpace(spaceId) || records.Signature(spaceId) != "ASPC") return null;
        bool interior = ReadBool(records, spaceId, AcousticSpaceIsInteriorPath);
        double weatherDb = (Number(records.Scalar(spaceId, AcousticSpaceWeatherAttenuationPath)) ?? 0) / 100.0;
        string? looping = FirstLink(records, spaceId, AcousticSpaceLoopingSoundPath);
        string? reverbId = FirstLink(records, spaceId, AcousticSpaceEnvironmentTypePath);
        string? region = RecordRows.Format(records.Scalar(spaceId, AcousticSpaceRegionSoundPath));
        return new AcousticSpaceFacts(spaceId, interior, weatherDb, looping, reverbId is not null ? ReverbOf(records, reverbId) : null, region);
    }

    public static ReverbFacts? ReverbOf(IRecordReader records, string revbId)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (string.IsNullOrWhiteSpace(revbId) || records.Signature(revbId) != "REVB") return null;
        if (Whole(records, revbId, DecayTimePath) is not { } decay) return null;
        int hfRatio = Whole(records, revbId, HfDecayRatioPath) ?? 100;
        float ratio = Math.Clamp(hfRatio / 100f, 0.1f, 2f);
        int hfRef = Whole(records, revbId, "REVB\\HFReference") ?? 0;
        int reflections = Whole(records, revbId, ReflectionsPath) ?? 0;
        int level = Whole(records, revbId, ReverbLevelPath) ?? 0;
        int diffusion = Whole(records, revbId, DiffusionPath) ?? (int)Math.Round(ratio * 100);
        int density = Whole(records, revbId, DensityPath) ?? 100;
        int early = Whole(records, revbId, EarlyDelayPath) ?? 0;
        int late = Whole(records, revbId, LateDelayPath) ?? 0;
        int roomFilter = Whole(records, revbId, "REVB\\RoomFilter") ?? 0;
        int roomHf = Whole(records, revbId, "REVB\\RoomHFFilter") ?? 0;
        return new ReverbFacts(decay, hfRef, roomFilter, roomHf, reflections, level, hfRatio, early, late, diffusion, density, early, late, level);
    }

    public static string? DescriptorIdOf(IRecordReader records, string id)
    {
        ArgumentNullException.ThrowIfNull(records);
        var signature = records.Signature(id);
        if (signature == AudioRecordRows.DescriptorSignature) return id;
        if (signature != AudioRecordRows.SoundSignature) return null;
        return RecordRows.Format(records.Scalar(id, AudioRecordRows.SoundDescriptorPath));
    }

    public static AcousticSpaceFacts? FromCell(IRecordReader records, string cellId)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (string.IsNullOrWhiteSpace(cellId)) return null;
        string? spaceId = FirstLink(records, cellId, "CELL\\AcousticSpace");
        return spaceId is not null ? Of(records, spaceId) : null;
    }

    public static OcclusionProfile? OcclusionOf(IRecordReader records, string sndrId)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (string.IsNullOrWhiteSpace(sndrId)) return null;
        string? modelId = FirstLink(records, sndrId, OutputModelPath);
        return modelId is not null ? ProfileOf(records, modelId) : null;
    }

    public static OcclusionProfile? ProfileOf(IRecordReader records, string sopmId)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (string.IsNullOrWhiteSpace(sopmId) || records.Signature(sopmId) != "SOPM") return null;
        float? staticDb = Number(records.Scalar(sopmId, StaticAttenuationPath)) is { } raw
            ? (float)(raw / 100.0)
            : null;
        if (staticDb is not { } attenuation) return null;
        return OcclusionProfile.FromStaticAttenuation(attenuation);
    }

    public static HearRangeMeters? RangeOf(IRecordReader records, string sndrId) => OcclusionRangeOf(records, sndrId);

    public static HearRangeMeters? OcclusionRangeOf(IRecordReader records, string modelIdOrSndrId)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (string.IsNullOrWhiteSpace(modelIdOrSndrId)) return null;
        string? modelId = records.Signature(modelIdOrSndrId) == "SOPM"
            ? modelIdOrSndrId
            : FirstLink(records, modelIdOrSndrId, OutputModelPath);
        if (modelId is null) return null;
        float full = Meters(records, modelId, FadeOutStartPath) ?? 0f;
        float? max = Meters(records, modelId, FadeOutEndPath);
        return max is { } end && end > 0f ? new HearRangeMeters(full, end) : null;
    }

    private static float? Meters(IRecordReader records, string id, string path) =>
        Number(records.Scalar(id, path)) is { } value ? (float)(value / WorldScale.Fo4UnitsPerMeter) : null;

    private static string? FirstLink(IRecordReader records, string id, string path) =>
        RecordRows.Format(records.Scalar(id, path)) ?? (records.FormLinks(id, path) is { Count: > 0 } links ? RecordRows.Format(links[0]) : null);

    private static bool ReadBool(IRecordReader records, string id, params string[] paths)
    {
        foreach (var path in paths)
        {
            string? text = records.Scalar(id, path);
            if (text is null) continue;
            if (text == "1" || text.Equals("True", StringComparison.OrdinalIgnoreCase)) return true;
            if (text == "0" || text.Equals("False", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return false;
    }

    private static int? Whole(IRecordReader records, string id, params string[] paths)
    {
        foreach (var path in paths)
            if (Number(records.Scalar(id, path)) is { } value) return (int)Math.Round(value);
        return null;
    }

    public static bool IsInterior(string? text) =>
        text is not null && (text == "1" || text.Equals("True", StringComparison.OrdinalIgnoreCase));

    public static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}

public readonly record struct HearRangeMeters(float FullMeters, float MaxMeters);
}
