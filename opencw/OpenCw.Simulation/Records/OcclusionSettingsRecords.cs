using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Audio;

public static class OcclusionRecordSettings
{
    private static readonly Dictionary<string, string[]> Tunables = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cutoff"] = ["fOcclusionCutoffHz", "fSoundOcclusionCutoffHz", "fOccludedCutoffHz", "fOcclusionFilterCutoffHz"],
        ["filter"] = ["fOcclusionFilterDb", "fOccludedFilterAttenuationDb", "fSoundOcclusionFilterDb", "fOcclusionAttenuationDb"],
        ["volume"] = ["fOcclusionVolumeDb", "fOccludedVolumeAttenuationDb", "fSoundOcclusionVolumeDb"],
        ["perBlocker"] = ["fOcclusionAmountPerBlocker", "fOcclusionPerBlockerAmount", "fPartialOcclusionAmount"],
        ["fade"] = ["fOcclusionFadeSeconds", "fSoundOcclusionFadeSeconds", "fOcclusionTransitionSeconds"],
    };

    public static OcclusionSettings Read(OpenCommonwealth.Services.Ui.Records.IRecordReader reader)
    {
        if (reader is null) return OcclusionSettings.Default;
        var fallback = OcclusionSettings.Default;
        return new OcclusionSettings(
            Value(reader, "cutoff", fallback.CutoffHz, false),
            Value(reader, "filter", fallback.FilterExtraDb, true),
            Value(reader, "volume", fallback.VolumeDb, true),
            Value(reader, "perBlocker", fallback.PerBlocker, false),
            Value(reader, "fade", fallback.FadeSeconds, false));
    }

    private static float Value(OpenCommonwealth.Services.Ui.Records.IRecordReader reader, string key, float fallback, bool scaleHundredths)
    {
        foreach (var candidate in Tunables[key])
            if (Number(reader, candidate) is { } value)
                return Normalize(value, scaleHundredths);
        return fallback;
    }

    private static float Normalize(float value, bool scaleHundredths) =>
        scaleHundredths && Math.Abs(value) > 60f ? value / 100f : value;

    private static float? Number(OpenCommonwealth.Services.Ui.Records.IRecordReader reader, string candidate)
    {
        float parsed = OpenCommonwealth.Services.Ui.Records.GmstSettings.Float(reader, candidate, float.NaN);
        if (float.IsFinite(parsed)) return parsed;
        return OpenCommonwealth.Services.Ui.Records.GmstSettings.Int(reader, candidate) is { } whole ? whole : null;
    }
}
