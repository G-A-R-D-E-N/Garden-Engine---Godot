using OpenCommonwealth;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class NavDoorAndObstacleWiringTests
{
    private sealed class Reader : IRadicleDoorVerdictReader
    {
        public DoorVerdict Read(string doorFormKey, string? npcKey) => DoorVerdict.NeedsOpening;
    }

    private sealed class VerdictSource(DoorVerdict verdict) : IDoorVerdictSource
    {
        public DoorVerdict DoorVerdictFor(string doorFormKey, string? npcKey) => verdict;
    }

    [Fact]
    public void InitialRestoreOpenAndLockRefreshKeepRegionAndObstacleInSync()
    {
        const string key = "0001:Fallout4.esm";
        var ledger = new ContainerLedger { OpenByDefault = _ => true, LockedByDefault = _ => true };
        var verdicts = new RadicleDoorVerdicts(new Reader(), ledger);
        NavDoorState Resolve(bool? open = null) => NavDoorObstaclePolicy.Resolve(key, ledger, verdicts, open);

        var blocked = new NavDoorState(RegionEnabled: false, CutObstacle: true);
        var passable = new NavDoorState(RegionEnabled: true, CutObstacle: false);
        Assert.Equal(DoorVerdict.Passable, verdicts.DoorVerdictFor(key, null));
        Assert.Equal(blocked, Resolve());
        ledger.MarkUnlocked(key);
        Assert.Equal(passable, Resolve());
        ledger.MarkLocked(key);
        Assert.Equal(blocked, Resolve());
        ledger.SetOpened(key, false);
        Assert.Equal(blocked, Resolve(false));
        ledger.MarkUnlocked(key);
        Assert.Equal(passable, Resolve());
        Assert.Equal(passable, Resolve(true));
        ledger.SetOpened(key, true);
        Assert.Equal(passable, Resolve());
    }

    [Fact]
    public void TeleportDoorKeepsVerdictBasedRegionWithoutPhysicalCut()
    {
        var ledger = new ContainerLedger();
        var state = NavDoorObstaclePolicy.Resolve("door", ledger, new RadicleDoorVerdicts(new Reader(), ledger), teleport: true);
        Assert.True(state.RegionEnabled);
        Assert.False(state.CutObstacle);
    }

    [Theory]
    [InlineData(false, DoorVerdict.Blocked, true)]
    [InlineData(false, DoorVerdict.Passable, false)]
    [InlineData(false, DoorVerdict.NeedsOpening, false)]
    [InlineData(true, DoorVerdict.Blocked, true)]
    [InlineData(true, DoorVerdict.Passable, false)]
    [InlineData(true, DoorVerdict.NeedsOpening, false)]
    [InlineData(true, DoorVerdict.Unknown, false)]
    public void DoorObstaclePolicyHonorsRadicleDoorVerdict(bool isOpen, DoorVerdict verdict, bool expectedCut)
    {
        var state = NavDoorObstaclePolicy.Resolve("door", new ContainerLedger(), new VerdictSource(verdict), isOpen);
        Assert.Equal(expectedCut, state.CutObstacle);
        Assert.Equal(!expectedCut, state.RegionEnabled);
    }

    [Fact]
    public void DoorObstacleTokenFormatsCleanlyAndRejectsBlankKeys()
    {
        Assert.Equal("door:0001A2B3:Fallout4.esm", NavDoorObstaclePolicy.DoorObstacleToken(" 0001A2B3:Fallout4.esm "));
        Assert.Equal(string.Empty, NavDoorObstaclePolicy.DoorObstacleToken("   "));
    }

    [Fact]
    public void ClassifierRoutesMovedObstaclesCorrectly()
    {
        var small = new NavAabb(0f, 0f, 0f, 0.5f, 0.5f, 0.5f);
        var large = new NavAabb(0f, 0f, 0f, 4.0f, 2.5f, 4.0f);
        var nanBounds = new NavAabb(float.NaN, 0f, 0f, 4.0f, 2.5f, 4.0f);

        Assert.Equal(NavUpdateMode.ObstacleCut, NavEditClassifier.Classify(NavEditKind.ObstacleMoved, small));
        Assert.Equal(NavUpdateMode.TileRebake, NavEditClassifier.Classify(NavEditKind.ObstacleMoved, large));
        Assert.Equal(NavUpdateMode.ObstacleCut, NavEditClassifier.Classify(NavEditKind.ObstacleMoved, nanBounds));
    }

    [Fact]
    public void TransitionClearsCellsAndAllBakeQueuesButPreservesOtherObstacles()
    {
        var registry = new NavObstacleRegistry();
        var state = new NavBakeState<object>(registry);
        var cell = new object();
        state.RegisterCell("old", cell);
        var bounds = NavTileGrid.TileBounds(new(0, 0), 0, 2);
        registry.Register(new("old-door", "OLD", bounds, 0, true));
        registry.Register(new("destination-door", "new", bounds, 0, true));
        for (int x = 0; x < 3; ++x)
            state.Scheduler.MarkDirty(new(x, 0), "old", bounds, 0, NavBakePriority.BackgroundFallback);
        var jobs = state.Scheduler.DequeueReady(1, 0, 0);
        long generation = state.TransitionGeneration;
        Assert.True(state.TryCompleteBake(generation, jobs[0], 2, out _));
        Assert.Same(cell, state.FindCell("old"));
        Assert.Equal(1, state.Scheduler.PendingCount);
        Assert.Equal(1, state.Scheduler.InFlightCount);
        Assert.Equal(1, state.Scheduler.CachedCount);

        state.ResetForTransition();

        Assert.Null(state.FindCell("old"));
        Assert.True(state.TransitionGeneration > generation);
        Assert.Equal(0, state.Scheduler.PendingCount);
        Assert.Equal(0, state.Scheduler.InFlightCount);
        Assert.Equal(0, state.Scheduler.CachedCount);
        Assert.False(registry.TryGet("old-door", out _));
        Assert.True(registry.TryGet("destination-door", out _));
        GC.KeepAlive(cell);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LateBakeCannotCompleteOrDisplaceReplacementAtSameTile(bool transition)
    {
        var state = new NavBakeState<object>(new NavObstacleRegistry());
        var tile = new NavTileCoord(1, 2);
        NavTileBakeJob Start(string cell)
        {
            state.Scheduler.MarkDirty(tile, cell, NavTileGrid.TileBounds(tile, 0, 2), 0, NavBakePriority.BackgroundFallback);
            return Assert.Single(state.Scheduler.DequeueReady(1, 0, 0));
        }
        var old = Start("old");
        long generation = state.TransitionGeneration;
        if (transition) state.ResetForTransition();
        else state.EvictCell("old");
        var replacement = Start("new");
        if (transition) Assert.Equal(old.Revision, replacement.Revision);
        else Assert.NotEqual(old.Revision, replacement.Revision);

        Assert.False(state.TryCompleteBake(generation, old, 2, out var evicted));
        Assert.Empty(evicted);
        Assert.Equal(1, state.Scheduler.InFlightCount);
        Assert.Equal(0, state.Scheduler.CachedCount);
        Assert.True(state.TryCompleteBake(state.TransitionGeneration, replacement, 3, out _));
        Assert.Equal(0, state.Scheduler.InFlightCount);
        Assert.Equal(1, state.Scheduler.CachedCount);
        Assert.Equal([tile], state.EvictCell("new"));
    }

    [Fact]
    public void NonFiniteBoundsNeverScheduleTilesAndCellEvictionLeavesZeroLeaks()
    {
        var scheduler = new NavDirtyScheduler(debounceSeconds: 0.1, maxConcurrentBakes: 2);
        var registry = new NavObstacleRegistry();

        var bad = new NavAabb(float.PositiveInfinity, 0f, 0f, 2f, 2f, 2f);
        Assert.False(bad.IsFinite);
        Assert.Empty(NavTileGrid.TilesOverlapping(bad));
        Assert.Equal(0, scheduler.MarkBoundsDirty("cellA", bad, 1.0, NavBakePriority.ImmediateNearPlayer));
        Assert.Equal(0, scheduler.PendingCount);

        var valid = new NavAabb(1f, 0f, 1f, 5f, 2f, 5f);
        Assert.True(valid.IsFinite);
        registry.Register(new NavObstacleFootprint(NavDoorObstaclePolicy.DoorObstacleToken("0001:Fallout4.esm"), "cellA", valid, 0f, true));
        Assert.Equal(1, registry.Count);
        Assert.True(scheduler.MarkBoundsDirty("cellA", valid, 1.0, NavBakePriority.ImmediateNearPlayer) >= 1);

        var ready = scheduler.DequeueReady(1.2, 2f, 2f);
        Assert.NotEmpty(ready);
        foreach (var job in ready)
            scheduler.CompleteBake(job.Tile, job.Revision, 1.3, out _);

        var evicted = scheduler.EvictCell("cellA");
        var removedObstacles = registry.RemoveCell("cellA");
        Assert.NotEmpty(evicted);
        Assert.Single(removedObstacles);
        Assert.Equal(0, registry.Count);
        Assert.Equal(0, scheduler.PendingCount);
    }
}
