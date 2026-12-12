using OpenCommonwealth.Services.Dialogue;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class DialogueRecordReadsTests
{
    private static readonly FormKey Info = FakeRecordReader.Key("000800:Test.esp");
    private static readonly FormKey Voice = FakeRecordReader.Key("000900:Test.esp");

    private static FakeRecordReader Feed()
    {
        var records = new FakeRecordReader();
        var info = records.Add("000800:Test.esp", "INFO");
        info.Scalars[DialogueRecordReads.ChallengePath] = "3";
        info.Scalars["INFO\\FragmentScript"] = "OnDialogueRun";
        info.Scalars["INFO\\ResponseText"] = "ignored";
        records.Add("000900:Test.esp", "VTYP", "PlayerVoiceFemale01");
        records.Add("000901:Test.esp", "VTYP", "PlayerVoiceMale01");
        var gmst = records.Add("000A00:Test.esp", "GMST", "fAVDCharismaBaseEasy");
        gmst.Scalars["GMST\\FloatValue"] = "42.5";
        return records;
    }

    [Fact]
    public void Difficulty_reads_the_info_challenge_scalar()
    {
        Assert.Equal(3, DialogueRecordReads.Difficulty(Feed(), Info));
    }

    [Fact]
    public void Difficulty_is_zero_for_missing_or_unparsable_values()
    {
        var records = Feed();
        Assert.Equal(0, DialogueRecordReads.Difficulty(records, Voice));
        records.Records["000800:Test.esp"].Scalars[DialogueRecordReads.ChallengePath] = "hard";
        Assert.Equal(0, DialogueRecordReads.Difficulty(records, Info));
        Assert.Equal(0, DialogueRecordReads.Difficulty(null, Info));
    }

    [Fact]
    public void Player_voice_key_picks_the_editor_id_for_the_sex()
    {
        var records = Feed();
        Assert.Equal(Voice, DialogueRecordReads.PlayerVoiceKey(records, true, "PlayerVoiceMale01", "PlayerVoiceFemale01"));
        Assert.Equal(FakeRecordReader.Key("000901:Test.esp"), DialogueRecordReads.PlayerVoiceKey(records, false, "PlayerVoiceMale01", "PlayerVoiceFemale01"));
        Assert.Null(DialogueRecordReads.PlayerVoiceKey(null, true, "PlayerVoiceMale01", "PlayerVoiceFemale01"));
    }

    [Fact]
    public void Gmst_float_resolves_by_editor_id()
    {
        Assert.Equal(42.5, DialogueRecordReads.GmstFloat(Feed(), "fAVDCharismaBaseEasy"));
        Assert.Null(DialogueRecordReads.GmstFloat(Feed(), "missing"));
        Assert.Null(DialogueRecordReads.GmstFloat(null, "fAVDCharismaBaseEasy"));
    }

    [Fact]
    public void Result_actions_join_only_present_fields()
    {
        var paths = new[] { "INFO\\FragmentScript", "INFO\\ScriptName", "INFO\\ResponseText" };
        Assert.Equal("INFO\\FragmentScript=OnDialogueRun", DialogueRecordReads.ResultActions(Feed(), Info, paths));
    }

    [Fact]
    public void Result_actions_report_missing_winner_and_empty_fields()
    {
        Assert.Equal("INFO winner not found", DialogueRecordReads.ResultActions(Feed(), Voice, ["INFO\\FragmentScript"]));
        Assert.Equal("no VMAD/script/fragment field has a value for this INFO", DialogueRecordReads.ResultActions(Feed(), Info, ["INFO\\ScriptName"]));
        Assert.Equal("INFO winner not found", DialogueRecordReads.ResultActions(null, Info, ["INFO\\FragmentScript"]));
    }

    [Fact]
    public void Result_field_paths_keep_vmad_script_and_fragment_rows()
    {
        var paths = new[] { "INFO\\VmadScript", "INFO\\ResponseText", "INFO\\Fragment" };
        Assert.Equal(["INFO\\VmadScript", "INFO\\Fragment"], DialogueRecordReads.ResultFieldPaths(paths));
    }
}
