using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{
public class SceneRecordAccessTests
{
    private const string SceneId = "000100:Test.esm";
    private const string QuestId = "000101:Test.esm";
    private const string TopicId = "000102:Test.esm";
    private const string InfoId = "000103:Test.esm";
    private const string OtherInfoId = "000104:Test.esm";
    private const string SpeakerId = "000105:Test.esm";
    private const string MissingId = "000999:Test.esm";

    [Fact]
    public void IsScene_MatchesSceneSignature()
    {
        var reader = new FakeRecordReader();
        reader.Add(SceneId, "SCEN", "Scene_Main");

        Assert.True(SceneRecordAccess.IsScene(reader, SceneId));
        Assert.False(SceneRecordAccess.IsScene(reader, MissingId));
    }

    [Fact]
    public void IsDialogueInfo_MatchesInfoSignature()
    {
        var reader = new FakeRecordReader();
        reader.Add(InfoId, "INFO");
        reader.Add(SceneId, "SCEN");

        Assert.True(SceneRecordAccess.IsDialogueInfo(reader, InfoId));
        Assert.False(SceneRecordAccess.IsDialogueInfo(reader, SceneId));
        Assert.Equal(InfoId, SceneRecordAccess.DialogueInfoId(reader, InfoId));
        Assert.Null(SceneRecordAccess.DialogueInfoId(reader, SceneId));
    }

    [Fact]
    public void ResolveFormId_UsesRecordReader()
    {
        var reader = new FakeRecordReader();
        var info = reader.Add(InfoId, "INFO");
        info.RawForms[0x105u] = SpeakerId;

        Assert.Equal(SpeakerId, SceneRecordAccess.ResolveFormId(reader, InfoId, 0x105u));
        Assert.Null(SceneRecordAccess.ResolveFormId(reader, InfoId, 0x999u));
    }

    [Fact]
    public void TopicChildrenAndSpeakers_ReadThroughDoorway()
    {
        var reader = new FakeRecordReader();
        var topic = reader.Add(TopicId, "DIAL");
        topic.Links["INFO"] = [InfoId, OtherInfoId];
        var first = reader.Add(InfoId, "INFO");
        first.Scalars[SceneRecordAccess.InfoSpeakerPath] = SpeakerId;
        reader.Add(OtherInfoId, "INFO");

        Assert.Equal([InfoId, OtherInfoId], SceneRecordAccess.TopicChildren(reader, TopicId));
        Assert.Equal(FakeRecordReader.Key(SpeakerId), SceneRecordAccess.TopicChildSpeaker(reader, TopicId, 0));
        Assert.Null(SceneRecordAccess.TopicChildSpeaker(reader, TopicId, 1));
        Assert.Null(SceneRecordAccess.TopicChildSpeaker(reader, TopicId, 99));
    }

    [Fact]
    public void TryParseKey_ParsesSixHexKeysAndRejectsZero()
    {
        Assert.True(SceneRecordAccess.TryParseKey(SceneId, out var parsed));
        Assert.Equal(FakeRecordReader.Key(SceneId), parsed);
        Assert.False(SceneRecordAccess.TryParseKey("000000:Test.esm", out _));
        Assert.False(SceneRecordAccess.TryParseKey(null, out _));
        Assert.False(SceneRecordAccess.TryParseKey("garbage", out _));
    }

    [Fact]
    public void EditorIdLookup_ViaDoorway()
    {
        var reader = new FakeRecordReader();
        reader.Add(QuestId, "QUST", "Quest_Main");

        Assert.Equal(QuestId, reader.FindEditorId("Quest_Main", "QUST"));
        Assert.Equal("Quest_Main", reader.EditorId(QuestId));
    }
}
}
