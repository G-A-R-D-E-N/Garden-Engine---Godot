using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Simulation.Services;
using Xunit;

namespace OpenCw.Papyrus.Tests
{
    [Collection(nameof(SurvivalGateTests))]
    public sealed class DifficultyAndFactionNeutralityTests
    {
        static DifficultyAndFactionNeutralityTests() => GameDifficulty.Configure(
            new[] { "very_easy", "easy", "normal", "hard", "very_hard", "survival" }, "normal", 5);

        [Theory]
        [InlineData("very_easy", 0)]
        [InlineData("easy", 1)]
        [InlineData("normal", 2)]
        [InlineData("hard", 3)]
        [InlineData("very_hard", 4)]
        [InlineData("survival", 5)]
        [InlineData("bogus", 2)]
        public void ChoiceMapsToTheScriptDifficultyIndex(string choice, int expected)
        {
            GameDifficulty.Configure(new[] { "very_easy", "easy", "normal", "hard", "very_hard", "survival" }, "normal", 5);
            Assert.Equal(expected, GameDifficulty.FromChoice(choice));
        }

        [Fact]
        public void OptingOutNeverFallsBackToTheSurvivalIndex()
        {
            GameDifficulty.Configure(new[] { "survival", "normal" }, "survival", 0);
            try
            {
                GameDifficulty.Set("survival");
                GameDifficulty.SetSurvivalOptedOut(true);
                Assert.False(GameDifficulty.IsSurvival);
            }
            finally
            {
                GameDifficulty.SetSurvivalOptedOut(false);
                GameDifficulty.Configure(new[] { "very_easy", "easy", "normal", "hard", "very_hard", "survival" }, "normal", 5);
            }
        }

        [Fact]
        public void SurvivalIsIdentifiedFromTheChoiceNotANumericMagicValue()
        {
            GameDifficulty.Set("survival");
            Assert.True(GameDifficulty.IsSurvival);
            Assert.Equal(GameDifficultyLevel.Survival, GameDifficulty.Level);
            Assert.Equal("survival", GameDifficulty.LevelChoice);
            GameDifficulty.Set("normal");
            Assert.False(GameDifficulty.IsSurvival);
            Assert.False(GameDifficulty.IsSurvivalChoice("hard"));
            Assert.True(GameDifficulty.IsSurvivalChoice("survival"));
        }

        [Fact]
        public void ActorStateServiceFollowsTheLiveDifficultyWhenASourceIsAttached()
        {
            GameDifficulty.Set("normal");
            var actors = new ActorStateService { Difficulty = 2, DifficultySource = () => GameDifficulty.Current };
            Assert.Equal(2, actors.GetDifficulty());
            GameDifficulty.Set("hard");
            Assert.Equal(3, actors.GetDifficulty());
            GameDifficulty.Set("normal");
        }

        [Fact]
        public void ClearingOneDirectionLeavesTheOtherAsAnEnemyRelation()
        {
            var factions = new FactionService();
            Assert.True(factions.SetFactionEnemy("A:Base.esm", "B:Base.esm"));
            Assert.True(factions.ClearFactionRelation("A:Base.esm", "B:Base.esm"));
            Assert.False(factions.AreFactionsEnemies("A:Base.esm", "B:Base.esm"));
            Assert.True(factions.AreFactionsEnemies("B:Base.esm", "A:Base.esm"));
        }

        [Fact]
        public void FactionSetEnemyAndSetAllyRecordTheStanceTheLiveGameReads()
        {
            var a = EngineValue.FromReference(new EngineRefHandle("000a01:Base.esm"));
            var b = EngineValue.FromReference(new EngineRefHandle("000a02:Base.esm"));
            FactionStance? Stance(string from, string to) => FactionStances.Current.Strongest([from], [to]);

            LiveStartupAndRelationNativeAdapters.SetEnemy(new FactionService(), a, b, otherIsNeutralToSelf: true);
            Assert.Equal(FactionStance.Enemy, Stance("000A01:Base.esm", "000A02:Base.esm"));
            Assert.Equal(FactionStance.Neutral, Stance("000A02:Base.esm", "000A01:Base.esm"));

            LiveStartupAndRelationNativeAdapters.SetAlly(new FactionService(), a, b, selfIsFriendToOther: true);
            Assert.Equal(FactionStance.Friend, Stance("000A01:Base.esm", "000A02:Base.esm"));
            Assert.Equal(FactionStance.Ally, Stance("000A02:Base.esm", "000A01:Base.esm"));
        }

        [Fact]
        public void ScriptedStanceSetWithUnpaddedFormKeyIsFoundByCanonicalLookup()
        {
            var stances = new FactionStances();
            stances.Set("A01:Base.esm", "A02:Base.esm", FactionStance.Enemy);
            Assert.Equal(FactionStance.Enemy, stances.Strongest(["000A01:Base.esm"], ["000a02:base.esm"]));
        }

        [Fact]
        public void ScriptedStanceRemoveClearsOnlyTheRequestedDirection()
        {
            var stances = new FactionStances();
            stances.Set("000A01:Base.esm", "000A02:Base.esm", FactionStance.Ally);
            stances.Set("000A02:Base.esm", "000A01:Base.esm", FactionStance.Enemy);
            var version = stances.Version;

            Assert.True(stances.Remove("a01:base.esm", "000a02:base.esm"));
            Assert.True(stances.Version > version);
            Assert.Null(stances.Strongest(["000A01:Base.esm"], ["000A02:Base.esm"]));
            Assert.Equal(FactionStance.Enemy, stances.Strongest(["000A02:Base.esm"], ["000A01:Base.esm"]));
            Assert.False(stances.Remove("000A01:Base.esm", "000A02:Base.esm"));
        }

        [Fact]
        public void FactionSetEnemyAndSetAllyHonorPerDirectionNeutralAndFriendFlags()
        {
            var factions = new FactionService();
            var a = EngineValue.FromReference(new EngineRefHandle("000504:Base.esm"));
            var b = EngineValue.FromReference(new EngineRefHandle("000505:Base.esm"));

            LiveStartupAndRelationNativeAdapters.SetEnemy(factions, a, b);
            Assert.True(factions.AreFactionsEnemies("000504:Base.esm", "000505:Base.esm"));
            Assert.True(factions.AreFactionsEnemies("000505:Base.esm", "000504:Base.esm"));

            LiveStartupAndRelationNativeAdapters.SetEnemy(factions, a, b, selfIsNeutralToOther: true, otherIsNeutralToSelf: false);
            Assert.False(factions.AreFactionsEnemies("000504:Base.esm", "000505:Base.esm"));
            Assert.True(factions.AreFactionsEnemies("000505:Base.esm", "000504:Base.esm"));

            LiveStartupAndRelationNativeAdapters.SetEnemy(factions, a, b, selfIsNeutralToOther: true, otherIsNeutralToSelf: true);
            Assert.False(factions.AreFactionsEnemies("000504:Base.esm", "000505:Base.esm"));
            Assert.False(factions.AreFactionsEnemies("000505:Base.esm", "000504:Base.esm"));

            LiveStartupAndRelationNativeAdapters.SetEnemy(factions, a, b);
            LiveStartupAndRelationNativeAdapters.SetAlly(factions, a, b, selfIsFriendToOther: true, otherIsFriendToSelf: false);
            Assert.False(factions.AreFactionsEnemies("000504:Base.esm", "000505:Base.esm"));
            Assert.False(factions.AreFactionsAllies("000504:Base.esm", "000505:Base.esm"));
            Assert.True(factions.AreFactionsAllies("000505:Base.esm", "000504:Base.esm"));
        }
    }
}
