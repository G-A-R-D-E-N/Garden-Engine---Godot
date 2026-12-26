using System;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Audio;

public static class OcclusionSettingsLive
{
    private static readonly SessionRecordCache<string, OcclusionSettings> Cache = new("occlusion settings");

    private static SpatialAudioMode _mode = SpatialAudioMode.RayTraced;
    private static SpatialAudioQuality _quality = SpatialAudioQuality.Medium;

    public static OcclusionSettings Current => Cache.Get("gmst", Read) ?? OcclusionSettings.Default;

    public static SpatialAudioMode Mode => _mode;

    public static SpatialAudioQuality Quality => _quality;

    public static event Action<SpatialAudioMode, SpatialAudioQuality>? ModeChanged;

    public static void SetMode(SpatialAudioMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        ModeChanged?.Invoke(_mode, _quality);
    }

    public static void SetQuality(SpatialAudioQuality quality)
    {
        if (_quality == quality) return;
        _quality = quality;
        ModeChanged?.Invoke(_mode, _quality);
    }

    private static OcclusionSettings? Read(RecordSource records) =>
        OcclusionRecordSettings.Read(new RadicleRecordReader(records));
}
