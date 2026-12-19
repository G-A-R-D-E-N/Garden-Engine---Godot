namespace OpenCw.Ui.Tests
{
using System.Collections.Concurrent;
using System.Collections.Generic;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

public sealed class SpeechCheckTests
{
    private static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        void Gmst(string editorId, string path, string value)
        {
            var id = "gmst:" + editorId;
            var record = reader.Add(id, "GMST", editorId);
            record.Scalars[path] = value;
        }
        Gmst("fAVDCharismaBaseEasy", GmstSettings.FloatPath, "50");
        Gmst("fAVDCharismaMultEasy", GmstSettings.FloatPath, "5");
        Gmst("fAVDCharismaBaseMedium", GmstSettings.FloatPath, "25");
        Gmst("fAVDCharismaMultMedium", GmstSettings.FloatPath, "4");
        Gmst("fAVDCharismaBaseHard", GmstSettings.FloatPath, "0");
        Gmst("fAVDCharismaMultHard", GmstSettings.FloatPath, "3");
        Gmst("fAVDCharismaMin", GmstSettings.FloatPath, "5");
        Gmst("fAVDCharismaMax", GmstSettings.FloatPath, "95");
        Gmst("fAVDCharismaXPEasy", GmstSettings.FloatPath, "10");
        Gmst("fAVDCharismaXPMedium", GmstSettings.FloatPath, "20");
        Gmst("fAVDCharismaXPHard", GmstSettings.FloatPath, "30");
        return reader;
    }

    [Fact]
    public void Settings_read_the_charisma_gmsts_and_xp_awards()
    {
        var settings = SpeechSettings.Read(Reader());
        Assert.Equal(75, settings.Chance(DialogueChallenge.Easy, 5));
        Assert.Equal(45, settings.Chance(DialogueChallenge.Medium, 5));
        Assert.Equal(15, settings.Chance(DialogueChallenge.Hard, 5));
        Assert.Equal(10, settings.XpFor(DialogueChallenge.Easy));
        Assert.Equal(20, settings.XpFor(DialogueChallenge.Medium));
        Assert.Equal(30, settings.XpFor(DialogueChallenge.Hard));
        Assert.Equal(30, settings.XpFor(DialogueChallenge.VeryHard));
        Assert.Null(settings.XpFor(DialogueChallenge.None));
    }

    [Fact]
    public void Difficulty_flags_map_to_challenges()
    {
        Assert.Equal(DialogueChallenge.Easy, SpeechSettings.ChallengeOf(1));
        Assert.Equal(DialogueChallenge.Medium, SpeechSettings.ChallengeOf(2));
        Assert.Equal(DialogueChallenge.Hard, SpeechSettings.ChallengeOf(3));
        Assert.Equal(DialogueChallenge.None, SpeechSettings.ChallengeOf(4));
        Assert.Equal(DialogueChallenge.Easy, SpeechSettings.ChallengeOf(5));
        Assert.Equal(DialogueChallenge.Medium, SpeechSettings.ChallengeOf(6));
        Assert.Equal(DialogueChallenge.Hard, SpeechSettings.ChallengeOf(7));
        Assert.Equal(DialogueChallenge.None, SpeechSettings.ChallengeOf(0));
    }

    [Fact]
    public void Tint_thresholds_are_yellow_orange_red()
    {
        Assert.Equal(SpeechTint.Yellow, SpeechSettings.TintFor(90));
        Assert.Equal(SpeechTint.Yellow, SpeechSettings.TintFor(66));
        Assert.Equal(SpeechTint.Orange, SpeechSettings.TintFor(65));
        Assert.Equal(SpeechTint.Orange, SpeechSettings.TintFor(33));
        Assert.Equal(SpeechTint.Red, SpeechSettings.TintFor(32));
        Assert.Equal(SpeechTint.Red, SpeechSettings.TintFor(0));
        var settings = SpeechSettings.Read(Reader());
        Assert.Equal(SpeechTint.Yellow, settings.Tint(DialogueChallenge.Easy, 5));
        Assert.Equal(SpeechTint.Orange, settings.Tint(DialogueChallenge.Medium, 5));
        Assert.Equal(SpeechTint.Red, settings.Tint(DialogueChallenge.Hard, 5));
        Assert.Equal(SpeechTint.None, settings.Tint(DialogueChallenge.None, 5));
    }

    [Fact]
    public void Passed_speech_check_awards_xp_once_without_rerolling()
    {
        var ledger = new ConcurrentDictionary<string, byte>();
        var awarded = new List<int>();
        var reader = Reader();

        Assert.True(DialogueSpeechPort.TryAwardXpOnce(ledger, "info:1", reader, DialogueChallenge.Easy, awarded.Add));
        Assert.False(DialogueSpeechPort.TryAwardXpOnce(ledger, "info:1", reader, DialogueChallenge.Easy, awarded.Add));
        Assert.False(DialogueSpeechPort.TryAwardXpOnce(ledger, "info:2", reader, DialogueChallenge.None, awarded.Add));
        Assert.Equal(new[] { 10 }, awarded);
    }

    [Fact]
    public void Missing_gmsts_return_zero_chance_and_award_no_xp()
    {
        var reader = new FakeRecordReader();
        var settings = SpeechSettings.Read(reader);
        Assert.Equal(0, settings.Chance(DialogueChallenge.Easy, 5));
        Assert.Equal(SpeechTint.None, settings.Tint(DialogueChallenge.Easy, 5));

        var ledger = new ConcurrentDictionary<string, byte>();
        var awarded = new List<int>();
        Assert.False(DialogueSpeechPort.TryAwardXpOnce(ledger, "info:1", reader, DialogueChallenge.Easy, awarded.Add));
        Assert.Empty(awarded);
    }

    [Fact]
    public void Info_challenge_scalar_reads_the_difficulty_flag()
    {
        var reader = new FakeRecordReader();
        var info = reader.Add("info:1", "INFO");
        info.Scalars[SpeechSettings.ChallengeScalarPath] = "2";
        Assert.Equal(2, SpeechSettings.DifficultyOf(reader, "info:1"));
        Assert.Equal(0, SpeechSettings.DifficultyOf(reader, "info:missing"));
    }

    [Fact]
    public void Wheel_bindings_carry_the_speech_tints()
    {
        var choices = new[]
        {
            new DialogueChoice("Easy", Challenge: DialogueChallenge.Easy) { SpeechTint = SpeechTint.Yellow },
            new DialogueChoice("Medium", Challenge: DialogueChallenge.Medium) { SpeechTint = SpeechTint.Orange },
            new DialogueChoice("Hard", Challenge: DialogueChallenge.Hard) { SpeechTint = SpeechTint.Red },
            new DialogueChoice("Plain"),
        };
        var node = new DialogueNode("n", "Speaker", "", choices);
        var session = new DialogueSession(node);
        var bindings = DialogueArt.Build(session, false);
        Assert.Equal((uint?)DialogueArt.YellowRgb, bindings.SpeechTint.GetValueOrDefault(DialogueArt.ButtonPath(0) + "/textField_tf"));
        Assert.Equal((uint?)DialogueArt.OrangeRgb, bindings.SpeechTint.GetValueOrDefault(DialogueArt.ButtonPath(1) + "/textField_tf"));
        Assert.Equal((uint?)DialogueArt.RedRgb, bindings.SpeechTint.GetValueOrDefault(DialogueArt.ButtonPath(2) + "/textField_tf"));
        Assert.False(bindings.SpeechTint.ContainsKey(DialogueArt.ButtonPath(3) + "/textField_tf"));
        Assert.Equal(4, bindings.Hints.Count);
    }
}
}
