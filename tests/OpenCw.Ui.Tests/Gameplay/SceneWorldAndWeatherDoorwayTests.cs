using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class SceneWorldAndWeatherDoorwayTests
{
    private const string TopicId = "000100:Test.esm";
    private const string QuestId = "000200:Test.esm";
    private const string OtherQuestId = "000201:Test.esm";

    [Fact]
    public void TopicQuest_prefers_link_then_scalar_then_typed_and_normalizes_keys()
    {
        var reader = new FakeRecordReader();
        var topic = reader.Add(TopicId, "DIAL");
        topic.Links["QNAM"] = ["garbage", "000000:Test.esm", "200:Test.esm"];
        topic.Scalars["DIAL\\Quest"] = "201:Test.esm";
        topic.TypedQuest = "000202:Test.esm";

        Assert.Equal(QuestId, RecordDoorwayLookups.TopicQuest(reader, TopicId));

        topic.Links["QNAM"] = ["000000:Test.esm"];
        Assert.Equal(OtherQuestId, RecordDoorwayLookups.TopicQuest(reader, TopicId));

        topic.Scalars.Clear();
        Assert.Equal("000202:Test.esm", RecordDoorwayLookups.TopicQuest(reader, TopicId));

        topic.TypedQuest = null;
        Assert.Null(RecordDoorwayLookups.TopicQuest(reader, TopicId));
    }

    [Fact]
    public void TopicQuest_returns_null_for_missing_non_dial_and_malformed_keys()
    {
        var reader = new FakeRecordReader();
        var info = reader.Add("000700:Test.esm", "INFO");
        info.TypedQuest = QuestId;

        Assert.Null(RecordDoorwayLookups.TopicQuest(reader, "000700:Test.esm"));
        Assert.Null(RecordDoorwayLookups.TopicQuest(reader, "000999:Test.esm"));
        Assert.Null(RecordDoorwayLookups.TopicQuest(reader, "garbage"));
        Assert.Null(RecordDoorwayLookups.TopicQuest(reader, "000000:Test.esm"));
    }

    [Fact]
    public void TopicId_returns_topic_only_for_dial_record_and_rejects_null_reader()
    {
        var reader = new FakeRecordReader();
        reader.Add(TopicId, "DIAL");
        reader.Add("000700:Test.esm", "INFO");

        Assert.Equal(TopicId, RecordDoorwayLookups.TopicId(reader, TopicId));
        Assert.Null(RecordDoorwayLookups.TopicId(reader, "000700:Test.esm"));
        Assert.Null(RecordDoorwayLookups.TopicId(reader, "000999:Test.esm"));
        Assert.Equal(3, reader.SignatureCalls);
        Assert.Throws<ArgumentNullException>(() => RecordDoorwayLookups.TopicId(null!, TopicId));
        Assert.Throws<ArgumentNullException>(() => RecordDoorwayLookups.TopicQuest(null!, TopicId));
    }

    [Fact]
    public void TopicLookups_surface_reader_failures_without_caching_errors()
    {
        var reader = new FakeRecordReader();
        reader.Add(TopicId, "DIAL");
        reader.Failing.Add(TopicId);

        Assert.Null(RecordDoorwayLookups.TopicId(reader, TopicId));
        Assert.Null(RecordDoorwayLookups.TopicQuest(reader, TopicId));
        Assert.True(reader.FailureCount >= 2);
    }
}
