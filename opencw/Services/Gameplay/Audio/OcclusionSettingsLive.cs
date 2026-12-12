using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Audio;

public static class OcclusionSettingsLive
{
    private static readonly SessionRecordCache<string, OcclusionSettings> Cache = new("occlusion settings");

    public static OcclusionSettings Current => Cache.Get("gmst", Read) ?? OcclusionSettings.Default;

    private static OcclusionSettings? Read(RecordSource records) =>
        OcclusionRecordSettings.Read(new RadicleRecordReader(records));
}
