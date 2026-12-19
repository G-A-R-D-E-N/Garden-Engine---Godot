using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Session;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class WorldStateSaveTests : HostFixture
{
    private const string List = "000900:Test.esm";
    private const string Form = "000810:Test.esm";
    private const string Zone = "000A00:Test.esm";

    private sealed class Source : ILeveledListSource
    {
        public int? HoursToRespawnCell => 480;
        public int? HoursToRespawnCellCleared => 960;
        public LeveledListInfo? List(string listKey) =>
            listKey == WorldStateSaveTests.List ? new LeveledListInfo(LeveledListKind.Item, LeveledListFlags.None, 0, new[] { 1 }) : null;
        public LeveledPickCountOutcome Pick(string listKey, uint level, ulong seed, LeveledFlagsOverride flags) => throw new NotSupportedException();
        public EncounterZoneInfo? Zone(string zoneKey) => new(zoneKey, 10, 20, EncounterZoneFlags.None);
    }

    private static LeveledListRuntime Runtime()
    {
        var source = new Source();
        return new LeveledListRuntime(source, new EncounterZoneRuntime(source));
    }

    [Fact]
    public void DestroyedReferencesRoundTripAndASaveWithoutTheSectionResetsThem()
    {
        var destroyed = new DestroyedReferences();
        destroyed.Set(Form, true);

        var loaded = new DestroyedReferences();
        loaded.Apply(destroyed.Sections());
        Assert.True(loaded.Contains(Form));

        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);
    }

    [Fact]
    public void LeveledAdditionsAndZoneLocksLoadThroughTheSessionAndASaveWithoutThemResetsBoth()
    {
        var gate = TestHosts.DefaultGate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("ScriptObject", null)));
        var saved = Runtime();
        Assert.True(saved.AddForm(List, LeveledListKind.Item, Form, 1, 2));
        Assert.Equal(15, saved.Zones.LevelFor(Zone, 15, 3));
        var sections = SessionSave.Sections(new GameSession(host, gate) { LeveledLists = saved });
        var carried = SaveCarry.QuestSections(sections);
        Assert.Contains(LeveledListRuntime.SectionName, carried.Keys);
        Assert.Contains(EncounterZoneRuntime.SectionName, carried.Keys);
        Assert.NotNull(SessionSave.LoadRefusal(carried, hasSession: false));

        var loaded = Runtime();
        var session = new GameSession(host, gate) { LeveledLists = loaded };
        var restore = new LoadTransaction();
        SessionSave.RegisterLeveledLists(restore, session, carried);
        Assert.True(restore.Run().Succeeded);
        Assert.Equal(saved.AddedEntries(List), loaded.AddedEntries(List));
        Assert.Equal(saved.Zones.LockOf(Zone), loaded.Zones.LockOf(Zone));

        var absent = new LoadTransaction();
        SessionSave.RegisterLeveledLists(absent, session, new Dictionary<string, byte[]>());
        Assert.True(absent.Run().Succeeded);
        Assert.Equal(0, loaded.ListsWithAdditions);
        Assert.Equal(0, loaded.Zones.LockedZones);
    }
}
