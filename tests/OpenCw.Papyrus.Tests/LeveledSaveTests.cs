namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Lighting;
using Radicle.Interop;
using Xunit;

public sealed class LeveledSaveTests
{
    private const string Loot = "000901:Test.esm";
    private const string Extra = "000810:Test.esm";
    private const string Zone = "000A00:Test.esm";
    private const string Cell = "000B00:Test.esm";

    [Fact]
    public void ASaveCarriesLeveledAdditionsAndZoneStateBackIntoTheSession()
    {
        using var before = Session();
        before.LeveledLists!.AddForm(Loot, LeveledListKind.Item, Extra, 4, 6);
        before.LeveledLists.Zones.Determine(Zone, 15, 3.5);
        before.LeveledLists.Zones.CellDetached(Cell, 44.25, Zone, cleared: true);
        var saved = SaveCarry.QuestSections(SessionSave.Sections(before));

        using var after = Session();
        after.LeveledLists!.Zones.Determine(Zone, 40, 9);
        Run(after, saved);

        Assert.Equal(new[] { new LeveledAddedEntry(Extra, 4, 6) }, after.LeveledLists.AddedEntries(Loot));
        Assert.Equal(new EncounterZoneRuntime.ZoneLock(15, 3.5), after.LeveledLists.Zones.LockOf(Zone));
        Assert.Equal(new EncounterZoneRuntime.CellVisit(44.25, true, Zone), after.LeveledLists.Zones.VisitOf(Cell));
        Assert.NotNull(SessionSave.LoadRefusal(saved, hasSession: false));

        Run(after, new Dictionary<string, byte[]>());
        Assert.Equal(0, after.LeveledLists.ListsWithAdditions);
        Assert.Equal(0, after.LeveledLists.Zones.LockedZones);
        Assert.Equal(0, after.LeveledLists.Zones.TrackedCells);
    }

    [Fact]
    public void AFailedLoadPutsLeveledStateBackAndAMissingRuntimeRefusesTheSave()
    {
        using var source = Session();
        source.LeveledLists!.AddForm(Loot, LeveledListKind.Item, Extra, 4, 6);
        source.LeveledLists.Zones.Determine(Zone, 15, 3.5);
        var saved = SessionSave.Sections(source);

        using var live = Session();
        live.LeveledLists!.Zones.Determine(Zone, 40, 9);
        var transaction = new LoadTransaction();
        SessionSave.RegisterLeveledLists(transaction, live, saved);
        transaction.Add(LoadStage.Actors, "later failure", () => throw new InvalidOperationException("later stage failed"));

        Assert.False(transaction.Run().Succeeded);
        Assert.Equal(0, live.LeveledLists.ListsWithAdditions);
        Assert.Equal(new EncounterZoneRuntime.ZoneLock(40, 9), live.LeveledLists.Zones.LockOf(Zone));
        live.LeveledLists = null;
        Assert.Throws<FormatException>(() => SessionSave.RegisterLeveledLists(new LoadTransaction(), live, saved));
    }

    [Fact]
    public void RespawnTimersHoldWhenTheGameStartDateChanges()
    {
        var earlier = new GameClock(new DateOnly(2287, 1, 1), 10);
        using var before = Session();
        before.LeveledLists!.Zones.CellDetached(Cell, earlier.AbsoluteHours, Zone, cleared: true);
        var saved = SessionSave.Sections(before);

        using var after = Session();
        Run(after, saved);
        var later = new GameClock(GameClock.DefaultEpoch, 10);
        GameClockSave.Restore(later, GameClockSave.Read(GameClockSave.Sections(earlier))!.Value);

        Assert.False(after.LeveledLists!.Zones.CellAttached(Cell, later.AbsoluteHours + 24));
        Assert.True(after.LeveledLists.Zones.CellAttached(Cell, later.AbsoluteHours + 25));
    }

    private static void Run(GameSession session, IReadOnlyDictionary<string, byte[]> saved)
    {
        var transaction = new LoadTransaction();
        SessionSave.RegisterLeveledLists(transaction, session, saved);
        Assert.True(transaction.Run().Succeeded);
    }

    private static GameSession Session()
    {
        var gate = TestHosts.DefaultGate();
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("ScriptObject", null));
        return new GameSession(host, gate) { LeveledLists = new LeveledListRuntime(new Source(), new EncounterZoneRuntime(new Source())) };
    }

    private sealed class Source : ILeveledListSource
    {
        public LeveledListInfo? List(string listKey) => new(LeveledListKind.Item, LeveledListFlags.UseAll, 0, Array.Empty<int>());
        public LeveledPickCountOutcome Pick(string listKey, uint level, ulong seed, LeveledFlagsOverride flags) => default;
        public EncounterZoneInfo? Zone(string zoneKey) => new(zoneKey, 1, 50, EncounterZoneFlags.None);
        public int? HoursToRespawnCell => 24;
        public int? HoursToRespawnCellCleared => 24;
    }
}
}
