namespace OpenCommonwealth.Services.Ui.Records;

public static class AudioRecordRows
{
    public const string DescriptorSignature = "SNDR";
    public const string SoundSignature = "SOUN";
    public const string SoundDescriptorPath = "SOUN\\SoundDescriptor";

    public static string? DescriptorEditorId(IRecordReader reader, string editorId) =>
        reader.FindEditorId(editorId, DescriptorSignature);
}
