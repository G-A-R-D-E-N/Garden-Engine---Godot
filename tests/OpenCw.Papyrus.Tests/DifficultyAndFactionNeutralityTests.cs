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
