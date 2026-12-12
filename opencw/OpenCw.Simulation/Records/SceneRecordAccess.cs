namespace OpenCommonwealth.Services.Ui.Records
{
using System;
using System.Collections.Generic;
using Radicle.Interop;

public static class SceneRecordAccess
{
    public const string SceneSignature = "SCEN";
    public const string DialogueInfoSignature = "INFO";
    public const string TopicChildLink = "INFO";
    public const string InfoSpeakerPath = "INFO\\Speaker";

    public static bool IsScene(IRecordReader reader, string id) =>
        string.Equals(reader.Signature(id), SceneSignature, StringComparison.Ordinal);

    public static bool IsDialogueInfo(IRecordReader reader, string id) =>
        string.Equals(reader.Signature(id), DialogueInfoSignature, StringComparison.Ordinal);

    public static string? DialogueInfoId(IRecordReader reader, string infoKey) =>
        IsDialogueInfo(reader, infoKey) ? infoKey : null;

    public static string? ResolveFormId(IRecordReader reader, string recordId, uint rawFormId) =>
        reader.ResolveFormId(recordId, rawFormId);

    public static IReadOnlyList<string> TopicChildren(IRecordReader reader, string topicId) =>
        reader.FormLinks(topicId, TopicChildLink);

    public static string? TopicChildSpeakerId(IRecordReader reader, string topicId, int index)
    {
        var children = TopicChildren(reader, topicId);
        if (index < 0 || index >= children.Count) return null;
        return RecordKey.FormatNonZero(reader.Scalar(children[index], InfoSpeakerPath));
    }

    public static FormKey? TopicChildSpeaker(IRecordReader reader, string topicId, int index) =>
        TryParseKey(TopicChildSpeakerId(reader, topicId, index), out var speaker) ? speaker : null;

    public static bool TryParseKey(string? id, out FormKey key)
    {
        key = RecordKey.TryParse(id, out var plugin, out var local) ? new FormKey(plugin, local) : default;
        return key.Plugin != string.Empty && key.LocalId != 0;
    }

    public static string? FormatKey(FormKey key) => key.LocalId == 0 ? null : RecordKey.Format(key);
}
}
