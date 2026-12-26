using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Hud;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class ParityAiNavStealthP0Tests
{
    [Fact]
    public void Sneaking_player_in_sight_reaches_caution_then_danger_and_decays_when_unseen()
    {
        var tracker = new StealthTracker(StealthTunables.Default);
        bool sawCaution = false;
        for (int i = 0; i < 40 && !tracker.IsAlert; i++)
        {
            tracker.ObserveSight(0.25f, "player", 1f);
            if (tracker.State == StealthState.Caution) sawCaution = true;
        }

        Assert.True(sawCaution);
        Assert.Equal(StealthState.Danger, tracker.State);
        Assert.True(tracker.IsAlert);

        for (int i = 0; i < 40 && tracker.Awareness > 0f; i++)
            tracker.Tick(0.25f);

        Assert.Equal(0f, tracker.Awareness);
        Assert.Equal(StealthState.Hidden, tracker.State);
        Assert.Null(tracker.Subject);
    }

    [Fact]
    public void Sneak_hud_evaluation_tracks_hidden_caution_and_danger_levels()
    {
        var hidden = SneakDetection.Evaluate([new SneakObservation(Hostile: true, TargetingPlayer: false, AwareOfPlayer: false, Awareness: 0.1)]);
        Assert.Equal(SneakDetectionState.Hidden, hidden.State);
        Assert.Equal(0d, hidden.Level);

        var caution = SneakDetection.Evaluate([new SneakObservation(Hostile: true, TargetingPlayer: false, AwareOfPlayer: true, Awareness: 0.55)]);
        Assert.Equal(SneakDetectionState.Caution, caution.State);
        Assert.Equal(55d, caution.Level, 4);

        var danger = SneakDetection.Evaluate([new SneakObservation(Hostile: true, TargetingPlayer: true, AwareOfPlayer: true, Awareness: 1.0)]);
        Assert.Equal(SneakDetectionState.Danger, danger.State);
        Assert.Equal(100d, danger.Level, 4);
    }

    [Fact]
    public void Global_nav_map_cross_cell_policy_allows_connected_and_blocks_disconnected_cells()
    {
        var map = NavGlobalMap.Build(new NavGlobalMapData(
            [
                new NavGlobalNavmeshInfo("00000100:Fallout4.esm", "00001000:Fallout4.esm", "00002000:Fallout4.esm", 0f, 0f, 0f, ["00000200:Fallout4.esm"], [], []),
                new NavGlobalNavmeshInfo("00000200:Fallout4.esm", "00001001:Fallout4.esm", "00002000:Fallout4.esm", 15f, 0f, 0f, [], [], []),
                new NavGlobalNavmeshInfo("00000300:Fallout4.esm", "00001002:Fallout4.esm", "00002000:Fallout4.esm", 80f, 0f, 0f, [], [], []),
            ],
            [],
            [
                new NavGlobalCellInfo("00001000:Fallout4.esm", "00002000:Fallout4.esm", 0, 0, [], []),
                new NavGlobalCellInfo("00001001:Fallout4.esm", "00002000:Fallout4.esm", 1, 0, [], []),
                new NavGlobalCellInfo("00001002:Fallout4.esm", "00002000:Fallout4.esm", 2, 0, [], []),
            ],
            []));

        Assert.True(CrossCellExitPolicy.AllowsCrossCell(map, "00000100:Fallout4.esm", "00000200:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.AllowsCrossCell(map, "00000100:Fallout4.esm", "00000300:Fallout4.esm"));
    }
}
