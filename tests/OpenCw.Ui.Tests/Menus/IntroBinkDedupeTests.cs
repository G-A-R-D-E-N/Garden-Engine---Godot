using System;
using System.IO;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using Xunit;

namespace OpenCw.Ui.Tests.Menus;

[CollectionDefinition(nameof(IntroBinkHandoffCollection), DisableParallelization = true)]
public sealed class IntroBinkHandoffCollection;

[Collection(nameof(IntroBinkHandoffCollection))]
public sealed class IntroBinkDedupeTests : IDisposable
{
    public IntroBinkDedupeTests() => NewGameIntroBinkHandoff.Clear();

    public void Dispose() => NewGameIntroBinkHandoff.Clear();

    [Theory]
    [InlineData("Intro.bk2")]
    [InlineData("intro.bk2")]
    [InlineData("Video/Intro.bk2")]
    [InlineData("Video\\Intro.bk2")]
    public void DuplicateIntroBinkIsConsumedOnceAcrossSpellingVariants(string requested)
    {
        NewGameIntroBinkHandoff.RecordPlayed(Path.Combine("C:", "Fallout4", "Data", "Video", "Intro.bk2"));
        Assert.True(NewGameIntroBinkHandoff.HasPendingIntroDedupe);

        Assert.True(NewGameIntroBinkHandoff.TryConsumeDuplicate(requested));
        Assert.False(NewGameIntroBinkHandoff.HasPendingIntroDedupe);
        Assert.False(NewGameIntroBinkHandoff.TryConsumeDuplicate(requested));
    }

    [Theory]
    [InlineData("Outro.bk2")]
    [InlineData("Video/Outro.bk2")]
    [InlineData("Endgame_Male_A.bk2")]
    public void UnrelatedBinkDoesNotMatchOrConsumeIntroState(string unrelated)
    {
        NewGameIntroBinkHandoff.RecordPlayed(Path.Combine("C:", "Fallout4", "Data", "Video", "Intro.bk2"));

        Assert.False(NewGameIntroBinkHandoff.TryConsumeDuplicate(unrelated));
        Assert.True(NewGameIntroBinkHandoff.HasPendingIntroDedupe);

        Assert.True(NewGameIntroBinkHandoff.TryConsumeDuplicate("Intro.bk2"));
        Assert.False(NewGameIntroBinkHandoff.HasPendingIntroDedupe);
    }

    [Fact]
    public void MatchesByNormalizedResolvedPathAndIsNewGameFlag()
    {
        var played = Path.Combine("C:", "MO2", "mods", "CustomIntro", "Video", "CustomOpening.bk2");
        NewGameIntroBinkHandoff.RecordPlayed(played);

        Assert.True(NewGameIntroBinkHandoff.TryConsumeDuplicate("CustomOpening.bk2", "C:\\MO2\\mods\\CustomIntro\\Video\\CustomOpening.bk2"));
        Assert.False(NewGameIntroBinkHandoff.HasPendingIntroDedupe);

        NewGameIntroBinkHandoff.RecordPlayed(played);
        Assert.True(NewGameIntroBinkHandoff.TryConsumeDuplicate("Subdir/Intro.bk2", isNewGameBink: true));
        Assert.False(NewGameIntroBinkHandoff.HasPendingIntroDedupe);
    }

    [Fact]
    public void ClearResetsStateForSubsequentNewGameOrSaveLoad()
    {
        NewGameIntroBinkHandoff.RecordPlayed("Data/Video/Intro.bk2");
        Assert.True(NewGameIntroBinkHandoff.HasPendingIntroDedupe);

        NewGameIntroBinkHandoff.Clear();
        Assert.False(NewGameIntroBinkHandoff.HasPendingIntroDedupe);
        Assert.False(NewGameIntroBinkHandoff.TryConsumeDuplicate("Intro.bk2"));

        NewGameIntroBinkHandoff.RecordPlayed("Data/Video/Intro.bk2");
        Assert.True(NewGameIntroBinkHandoff.TryConsumeDuplicate("Intro.bk2"));
    }
}
