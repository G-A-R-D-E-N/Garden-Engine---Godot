using System;

namespace OpenCommonwealth.Services.Ui.Records;

public static class SceneRecordReads
{
    public static bool Exists(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return reader.Signature(id) is not null;
    }

    public static bool IsSignature(IRecordReader reader, string id, string signature)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return reader.Signature(id) == signature;
    }

    public static string? VoiceTypeEditorId(IRecordReader reader, string voiceTypeId)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return reader.EditorId(voiceTypeId);
    }

    public static string? MessageTitle(IRecordReader reader, string mesgId)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (!IsSignature(reader, mesgId, "MESG"))
            return null;
        var title = reader.Name(mesgId);
        return string.IsNullOrWhiteSpace(title) ? null : title.Trim();
    }
}
