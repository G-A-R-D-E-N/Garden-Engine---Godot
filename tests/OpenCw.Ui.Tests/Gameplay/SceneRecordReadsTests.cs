using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class SceneRecordReadsTests
{
    [Fact]
    public void VoiceTypeEditorIdComesFromTheRecord()
    {
        var reader = new FakeRecordReader();
        reader.Add("000100:Test.esm", "VTYP", "Male01");

        Assert.Equal("Male01", SceneRecordReads.VoiceTypeEditorId(reader, "000100:Test.esm"));
        Assert.Null(SceneRecordReads.VoiceTypeEditorId(reader, "000101:Test.esm"));
    }

    [Fact]
    public void MessageTitleRequiresAMessageRecordAndTrimsTheName()
    {
        var reader = new FakeRecordReader();
        reader.Add("000200:Test.esm", "MESG", name: "  Guard  ");
        reader.Add("000201:Test.esm", "QUST", name: "Not a message");
        reader.Add("000202:Test.esm", "MESG", name: "   ");

        Assert.Equal("Guard", SceneRecordReads.MessageTitle(reader, "000200:Test.esm"));
        Assert.Null(SceneRecordReads.MessageTitle(reader, "000201:Test.esm"));
        Assert.Null(SceneRecordReads.MessageTitle(reader, "000202:Test.esm"));
        Assert.Null(SceneRecordReads.MessageTitle(reader, "000203:Test.esm"));
    }

    [Fact]
    public void ExistsAndIsSignatureReadTheSignature()
    {
        var reader = new FakeRecordReader();
        reader.Add("000300:Test.esm", "NPC_");

        Assert.True(SceneRecordReads.Exists(reader, "000300:Test.esm"));
        Assert.False(SceneRecordReads.Exists(reader, "000301:Test.esm"));
        Assert.True(SceneRecordReads.IsSignature(reader, "000300:Test.esm", "NPC_"));
        Assert.False(SceneRecordReads.IsSignature(reader, "000300:Test.esm", "MESG"));
    }
}
