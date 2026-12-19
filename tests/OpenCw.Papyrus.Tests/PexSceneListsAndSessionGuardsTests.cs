using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.Services.Papyrus.Vm;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class PexSceneListsAndSessionGuardsTests
{
    private sealed class StubLeveledSource : ILeveledListSource
    {
        public LeveledListInfo? List(string listKey) => listKey is "000001:Test.esm" or "000002:Test.esm" or "000003:Test.esm"
            ? new(LeveledListKind.Item, LeveledListFlags.UseAll, 0, Array.Empty<int>())
            : null;
        public LeveledPickCountOutcome Pick(string listKey, uint level, ulong seed, LeveledFlagsOverride flags) => default;
        public EncounterZoneInfo? Zone(string zoneKey) => new(zoneKey, 1, 50, EncounterZoneFlags.None);
        public int? HoursToRespawnCell => 24;
        public int? HoursToRespawnCellCleared => 24;
    }

    private sealed class StubSceneWorld : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.NoLine, 0, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "");
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => false;
    }

    [Fact]
    public void UiBoxScheduler_and_EncounterZone_guard_cancel_and_reset()
    {
        var scheduler = new UiBoxScheduler(_ => true, () => { });
        using var cts = new CancellationTokenSource();
        for (int i = 0; i < UiBoxScheduler.MaxQueued; i++)
            Assert.True(scheduler.Enqueue(new UiBoxRequest("Title", _ => { }, cts.Token)));
        cts.Cancel();
        Assert.True(scheduler.Enqueue(new UiBoxRequest("Live", _ => { }, CancellationToken.None)));
        Assert.Equal(0, scheduler.Dropped);

        var ez = new EncounterZoneRuntime(new StubLeveledSource());
        const string cell = "000010:Test.esm";
        const string zone = "000020:Test.esm";
        Assert.True(ez.CellDetached(cell, 0.0, zone));
        Assert.True(ez.Reset(zone));
        Assert.True(ez.CellAttached(cell, 1000.0));
        Assert.False(ez.IsResetPending(zone));
        Assert.Equal(10, ez.LevelFor(zone, 10));
        Assert.Equal(10, ez.LevelFor(zone, 30));

        var lists = new LeveledListRuntime(new StubLeveledSource(), ez);
        Assert.True(lists.AddForm("000001:Test.esm", LeveledListKind.Item, "000002:Test.esm", 1, short.MaxValue));
        Assert.True(lists.AddForm("000002:Test.esm", LeveledListKind.Item, "000003:Test.esm", 1, short.MaxValue));
        Assert.True(lists.AddForm("000003:Test.esm", LeveledListKind.Item, "000004:Test.esm", 1, short.MaxValue));
        Assert.Equal(int.MaxValue, Assert.Single(lists.Resolve("000001:Test.esm", 1, 1UL).Entries).Count);

        var sceneDef = new SceneDef("000001:Test.esm", "000002:Test.esm",
            new[] { new ScenePhaseDef(0, "Wait", null, null) },
            new[] { new SceneActionDef("Timer#0", SceneActionKind.Timer, 1, 0, 0, false, null, double.NaN) }, null, null);
        var scenes = new SceneRuntime(k => k == sceneDef.Key ? sceneDef : null, new StubSceneWorld());
        Assert.Equal(SceneStartOutcome.Started, scenes.Start(sceneDef.Key).Outcome);
        scenes.Tick(0.1);
        Assert.False(scenes.IsPlaying(sceneDef.Key));
    }

    [Fact]
    public void CliOptionSet_RadicleValueAdapter_and_SessionSave_guard_edge_cases()
    {
        var unknown = new List<string>();
        var opts = new CliOptionSet<int>().OptionalInt("--skirt", _ => { }, (_, _) => { }, "bad skirt", min: 1, max: 10);
        Assert.Equal("bad skirt", opts.Parse(new[] { "--skirt", "-2" }, 0, onUnknown: unknown.Add));
        Assert.Empty(unknown);

        var adapter = new RadicleValueAdapter(new HostObjectTable());
        var interopStruct = new PapyrusStructValue("MyStruct", new Dictionary<string, object?> { ["Count"] = 42, ["Flag"] = true });
        var converted = adapter.FromRadicle(interopStruct);
        Assert.Equal(PapyrusValueKind.Struct, converted.Kind);
        Assert.Equal(42, converted.Members!["Count"].Integer);
        Assert.True(converted.Members["Flag"].Flag);

        var saved = new Dictionary<string, byte[]> { [QuestDecodedStartupSave.SectionName] = new byte[] { 1 } };
        Assert.NotNull(SessionSave.LoadRefusal(saved, hasSession: false));
    }
}
