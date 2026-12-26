using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

[Collection("PlayerHealth")]
public sealed class SurvivalModeTests
{
    private static void Difficulty(string choice)
    {
        GameDifficulty.Configure(["very_easy", "easy", "normal", "hard", "very_hard", "survival"], "normal", 5);
        GameDifficulty.Set(choice);
    }

    private static FakeRecordReader DamageRecords()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "GMST", "fDiffMultHPByPCSV").Scalars[GmstSettings.FloatPath] = "0.5";
        reader.Add("000002:Test.esm", "GMST", "fDiffMultHPToPCSV").Scalars[GmstSettings.FloatPath] = "3";
        reader.Add("000003:Test.esm", "AVIF", "HC_OutgoingDamageMult").Scalars[PlayerVitalsSettings.FloatPath] = "1.5";
        reader.Add("000004:Test.esm", "AVIF", "HC_IncomingDamageMult").Scalars[PlayerVitalsSettings.FloatPath] = "2";
        return reader;
    }

    [Fact]
    public void DamageScalesComeFromRecordsAndDefaultToOneWhenAbsent()
    {
        Assert.Equal(new SurvivalDamageScales(0.75, 6), SurvivalDamageRecords.Read(DamageRecords(), GameDifficultyLevel.Survival, static _ => null));
        Assert.Equal(new SurvivalDamageScales(1, 1), SurvivalDamageRecords.Read(new FakeRecordReader(), GameDifficultyLevel.Survival, static _ => null));
    }

    [Fact]
    public void OptingOutLeavesSurvivalWhenTheDefaultAndFirstChoiceIsSurvival()
    {
        try
        {
            GameDifficulty.Configure(["survival", "normal"], "survival", 0);
            GameDifficulty.Set("survival");

            GameDifficulty.SetSurvivalOptedOut(true);

            Assert.Equal("normal", GameDifficulty.LevelChoice);
        }
        finally
        {
            GameDifficulty.SetSurvivalOptedOut(false);
            Difficulty("normal");
        }
    }

    [Theory]
    [InlineData(GameDifficultyLevel.VeryEasy, "VE")]
    [InlineData(GameDifficultyLevel.Easy, "E")]
    [InlineData(GameDifficultyLevel.Normal, "N")]
    [InlineData(GameDifficultyLevel.Hard, "H")]
    [InlineData(GameDifficultyLevel.VeryHard, "VH")]
    public void EachDifficultyReadsItsOwnPairWithoutSurvivalFactors(GameDifficultyLevel level, string suffix)
    {
        var values = new Dictionary<string, double> { ["fDiffMultHPByPC" + suffix] = 1.25, ["fDiffMultHPToPC" + suffix] = 4 };

        var scales = SurvivalDamageRecords.Read(DamageRecords(), level, name => values.TryGetValue(name, out var value) ? value : null);

        Assert.Equal(new SurvivalDamageScales(1.25, 4), scales);
    }

    [Fact]
    public void DifficultyRecordOverridesTheExecutableDefaultAndAnUnreadableRecordStaysUnscaled()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "GMST", "fDiffMultHPByPCH").Scalars[GmstSettings.FloatPath] = "0.6";
        reader.Add("000002:Test.esm", "GMST", "fDiffMultHPToPCH");

        Assert.Equal(new SurvivalDamageScales(0.6, 1), SurvivalDamageRecords.Read(reader, GameDifficultyLevel.Hard, static _ => 9));
    }

    [Theory]
    [InlineData("normal", DamageSource.Ranged, 90)]
    [InlineData("very_hard", DamageSource.Ranged, 80)]
    [InlineData("very_hard", DamageSource.Other, 90)]
    [InlineData("survival", DamageSource.Ranged, 40)]
    [InlineData("survival", DamageSource.Explosion, 40)]
    [InlineData("survival", DamageSource.Other, 90)]
    public void SurvivalScalesCombatDamageReachingThePlayer(string difficulty, DamageSource source, double health)
    {
        Difficulty(difficulty);
        SurvivalDamage.Scales = SurvivalDamageRecords.Read(DamageRecords(), GameDifficulty.Level, static name => name == "fDiffMultHPToPCVH" ? 2 : null);
        try
        {
            var vitals = new PlayerVitals(100, 100, 50, 50);
            vitals.AddHealth(-10, source);
            Assert.Equal(health, vitals.Health, 3);
            Assert.Equal(difficulty == "survival" ? 7.5 : 10, SurvivalDamage.Dealt(10), 3);
        }
        finally
        {
            SurvivalDamage.Scales = new(1, 1);
            GameDifficulty.Set("normal");
        }
    }

    [Fact]
    public void PairedKillsDeliverUnderTheScalesTheyWereAdmittedAt()
    {
        var idle = new PairedIdleFacts("IDLE_A", null, "KillMove", true, "IDLE_V", 1.0, true);
        var seen = new List<double>();
        try
        {
            SurvivalDamage.Scales = new(2, 2);
            var paired = new PairedSession(new PairedChoice(null!, null, PairedTriggerKind.LethalMelee, 10), "a", "v", 1);
            var move = new PairedKillMoveSession();
            Assert.True(move.TryBegin(KillMovePlan.Create("a", "v", idle, idle, 10)));
            SurvivalDamage.Scales = new(0.5, 0.5);
            paired.CompletedNow += _ => seen.Add(SurvivalDamage.Dealt(10));
            move.DamageDue += _ => seen.Add(SurvivalDamage.Dealt(10));
            paired.Tick(1);
            move.Advance(0, true);
            Assert.Equal(new[] { 20d, 20d }, seen);
            Assert.Equal(new SurvivalDamageScales(0.5, 0.5), SurvivalDamage.Scales);
        }
        finally { SurvivalDamage.Scales = new(1, 1); }
    }

    [Fact]
    public void AmmoWeighsOnlyInSurvivalEvenWhenCached()
    {
        var reader = new FakeRecordReader();
        reader.Add("000010:Test.esm", "AMMO").Scalars["AMMO\\Weight"] = "0.03";
        reader.Add("000011:Test.esm", "ALCH").Scalars["ALCH\\Weight"] = "0.5";
        var items = new RecordItems(reader);
        try
        {
            Difficulty("normal");
            Assert.Equal(0, items.Find("000010:Test.esm")!.CarryWeight);
            Assert.Equal(0.5, items.Find("000011:Test.esm")!.CarryWeight);
            Difficulty("survival");
            Assert.Equal(0.03, items.Find("000010:Test.esm")!.CarryWeight);
        }
        finally { GameDifficulty.Set("normal"); }
    }

    [Fact]
    public void PapyrusSeesSurvivalAsSix()
    {
        try
        {
            Difficulty("very_hard");
            Assert.Equal(4, GameDifficulty.ScriptValue);
            Difficulty("survival");
            Assert.Equal(6, GameDifficulty.ScriptValue);
        }
        finally { GameDifficulty.Set("normal"); }
    }
}
