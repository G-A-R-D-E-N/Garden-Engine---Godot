using System;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class AliasSnapshotTests
{
    private const string Quest = "000100:Fallout4.esm";
    private const string Placed = "000200:Fallout4.esm";
    private const string Base = "000300:Fallout4.esm";
    private const string Living = "000301:Fallout4.esm";
    private const string Forced = "000400:Fallout4.esm";

    [Fact]
    public void ASnapshotAnswersFromWhatWasThereWhenItWasTakenAndNeverReadsTheLiveWorld()
    {
        AliasFillDef[] fills =
        [
            new(Quest, 1, true, Placed),
            new(Quest, 2, false, Base),
            new(Quest, 3, false, "000999:Fallout4.esm"),
            new(Quest, 5, true, "000998:Fallout4.esm"),
        ];
        var game = new QuestAliasResolver(_ => fills, _ => throw new InvalidOperationException("the snapshot read the live world"));
        game.ForceRefTo(Quest, 4, Forced);

        var snapshot = game.Snapshot(_ => fills, [(Base, Base, Living)], target => target == Placed);
        game.ForceRefTo(Quest, 4, Placed);

        Assert.Equal(Placed, snapshot.Inspect(Quest, 1));
        Assert.Equal(Living, snapshot.Inspect(Quest, 2));
        Assert.Null(snapshot.Inspect(Quest, 3));
        Assert.Equal(Forced, snapshot.Inspect(Quest, 4));
        Assert.Null(snapshot.Inspect(Quest, 5));
    }
}
