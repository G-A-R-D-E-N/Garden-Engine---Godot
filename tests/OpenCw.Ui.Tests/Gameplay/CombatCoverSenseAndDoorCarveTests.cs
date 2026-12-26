using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class CombatCoverSenseAndDoorCarveTests
{
    [Fact]
    public void NeedsCoverSenseIsFalseWhenIdlePeacefulUnseenOrWithoutCoverWindow()
    {
        var brain = new NpcCombatBrain(CombatTunables.Default);

        Assert.False(brain.WantsCover);
        Assert.False(brain.NeedsCoverSense(hostile: false, visible: false));
        Assert.False(brain.NeedsCoverSense(hostile: true, visible: false));
        Assert.False(brain.NeedsCoverSense(hostile: true, visible: true));

        brain.SeekCover(2.0f);
        Assert.True(brain.WantsCover);
        Assert.False(brain.NeedsCoverSense(hostile: false, visible: true));
        Assert.False(brain.NeedsCoverSense(hostile: true, visible: false));
        Assert.True(brain.NeedsCoverSense(hostile: true, visible: true));
    }

    [Fact]
    public void GatingCoverAvailableByNeedsCoverSensePreservesExactBrainDecisions()
    {
        var baseline = new NpcCombatBrain(CombatTunables.Default);
        var gated = new NpcCombatBrain(CombatTunables.Default);

        CombatSense[] sequence =
        [
            new(null, false, false, false, float.PositiveInfinity, 1f, CoverAvailable: true),
            new("player", false, true, false, 8f, 1f, CoverAvailable: true),
            new("player", true, false, true, 12f, 1f, CoverAvailable: true),
            new("player", true, true, true, 12f, 1f, CoverAvailable: true),
        ];

        foreach (var raw in sequence)
        {
            var expected = baseline.Step(0.1f, raw, null, null, null);
            var actual = gated.Step(0.1f, raw with { CoverAvailable = gated.NeedsCoverSense(raw.Hostile, raw.Visible) && raw.CoverAvailable }, null, null, null);
            Assert.Equal(expected, actual);
        }

        baseline.SeekCover(1.5f);
        gated.SeekCover(1.5f);
        var seeking = new CombatSense("player", true, true, true, 12f, 1f, CoverAvailable: true);
        var expectedSeek = baseline.Step(0.1f, seeking, null, null, null);
        var actualSeek = gated.Step(0.1f, seeking with { CoverAvailable = gated.NeedsCoverSense(seeking.Hostile, seeking.Visible) && seeking.CoverAvailable }, null, null, null);

        Assert.True(expectedSeek.SeekCover);
        Assert.Equal(expectedSeek, actualSeek);
    }
}
