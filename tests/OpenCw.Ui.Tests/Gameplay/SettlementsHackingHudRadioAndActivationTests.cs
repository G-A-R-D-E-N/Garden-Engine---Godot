using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Simulation.Services;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class SettlementsHackingHudRadioAndActivationTests
{
    private sealed class MutableSettlementProvider : ISettlementProvider
    {
        public event Action? Changed;
        public IReadOnlyList<SettlementInfo> Settlements { get; set; } = [];
        public IReadOnlyList<SettlementInfo> Destinations { get; set; } = [];
        public IReadOnlyList<SettlerInfo> Settlers { get; set; } = [];
        public IReadOnlyList<RouteInfo> Routes { get; set; } = [];
        public SettlementSurplus SurplusFor(string settlementId) => new(0, 0);
        public IReadOnlyList<JobTarget> ListJobTargets(string settlerId) => [];
        public ActionResult MoveHome(string settlerId, string settlementId) => new(true);
        public ActionResult AssignCaravan(string settlerId, string settlementId) => new(true);
        public ActionResult AssignJob(string settlerId, string objectId) => new(true);
        public ActionResult Unassign(string settlerId) => new(true);
        public ActionResult UnassignBed(string settlerId) => new(true);
        public ActionResult RemoveRoute(string routeId) => new(true);
        public void RaiseChanged() => Changed?.Invoke();
    }

    private sealed class TestMenu(string id, List<string> log, Action? onOpened = null) : IMenu
    {
        public string Id { get; } = id;
        public bool HandleAction(MenuInputAction action) => false;
        public void OnOpened() { log.Add(Id + ":opened"); onOpened?.Invoke(); }
        public void OnCovered() => log.Add(Id + ":covered");
        public void OnUncovered() => log.Add(Id + ":uncovered");
        public void OnClosed() => log.Add(Id + ":closed");
    }

    [Fact]
    public void SettlementPanelsHackingRulesDeathScreenAndLoadingHudWorkCleanly()
    {
        var provider = new MutableSettlementProvider
        {
            Settlements = [new SettlementInfo("000001:Test.esm", "Sanctuary", [])],
            Destinations = [new SettlementInfo("000001:test.esm", "Sanctuary", []), new SettlementInfo("000002:Test.esm", "Red Rocket", [])],
            Settlers = [new SettlerInfo("a", "Ann", "000001:Test.esm")],
        };
        var panel = new SettlementPanelController(provider, embedded: false, settlementId: "000001:Test.esm");
        DestinationPickerController? picker = null;
        panel.PickerRequested += p => picker = p;
        Assert.True(panel.Handle(MenuInputAction.TabNext));
        Assert.True(panel.Handle(MenuInputAction.Accept));
        Assert.Equal(PanelLevel.Actions, panel.Level);
        Assert.True(panel.Handle(MenuInputAction.Accept));
        Assert.Equal("000002:Test.esm", picker!.Rows.Selected!.Id);
        provider.Settlers = [new SettlerInfo("a", "Ann", "000002:Test.esm")];
        provider.RaiseChanged();
        Assert.Equal(PanelLevel.Pane, panel.Level);

        var tuning = new HackingTuning(MinWords: 12, MaxWords: 6);
        Assert.Equal(12, tuning.MaxWordsOrDefault);
        Assert.Equal(20, HackingRules.WordCount(float.NaN));
        Assert.Equal(4, HackingRules.WordLength(-3, 0));
        Assert.Equal(HackingRules.BaseGuesses, HackingRules.Guesses(float.NaN));

        var chosen = new List<DeathChoice>();
        var death = new DeathScreenModel(new DeathInfo(HasLastSave: true, AutoReloadSeconds: 2.0), c => { chosen.Add(c); return null; });
        death.Tick(2.9);
        Assert.Equal(1.9, death.AutoReloadRemaining, 6);
        death.Tick(1.9);
        death.Tick(DeathScreenModel.LeaveFadeSeconds);
        Assert.Single(chosen, DeathChoice.LoadLast);

        var loading = new LoadingModel(minDisplaySeconds: 0, tipSeconds: 1.0);
        loading.Begin("Loading", ["Tip A", "Tip B", "Tip C"]);
        loading.Tick(1e308);
        Assert.InRange(loading.TipNumber, 1, 3);

        var hud = new HudInstruments();
        hud.SetSneak("CAUTION", detection: 80.0, snap: false);
        hud.Tick(1e9);
        Assert.Equal(80.0 / 100.0 * HudInstruments.MaxSneakGap, hud.SneakGap, 6);
    }

    [Fact]
    public void FurnitureClipsBreathMeterClamperHackingAdoptMenuStackAndListLayoutGuardEdgeCases()
    {
        var paths = new[]
        {
            @"meshes\actors\character\animations\furniture\chair\EnterFromStand.hkx",
            "meshes/actors/character/animations/furniture/chair/PoseA_Idle1.hkx",
            "meshes/actors/character/animations/furniture/chair/sub/Nested.hkx",
        };
        var found = FurnitureClips.DirectFiles(@"meshes\actors\character\animations\furniture\chair\", paths);
        Assert.Equal(2, found.Count);

        var meter = new BreathMeter(new SwimSettings(10, 2, 5, 1, 0.5, 0.75));
        meter.Tick(1.0, headSubmerged: true, endurance: 10);
        Assert.Equal(11.0, meter.Tick(1.0, headSubmerged: true, endurance: 1).Breath, 6);

        var clamper = new TickStepClamper { Config = new TickStepConfig(0.05, 0.1, 0.05, 4) };
        clamper.Seed(0.04);
        var frame = clamper.AdvanceFrame(0.04);
        Assert.Equal(0.03, frame.Discarded, 9);

        var board = new HackingBoard(["PASS", "WORD", "TEST", "HACK"], 4, 4, 7);
        var model = new HackingMenuModel(board, new HackingOptions { CharsPerSecond = 10 });
        Assert.Throws<ArgumentOutOfRangeException>(() => model.Adopt(new HackingOptions { CharsPerSecond = 0 }));
        model.Adopt(new HackingOptions { CharsPerSecond = 200 });
        model.Tick(0.1);
        Assert.Equal(20, model.BoardTyped);

        var log = new List<string>();
        var stack = new MenuStack();
        var baseMenu = new TestMenu("A", log);
        stack.Push(baseMenu);
        stack.Push(new TestMenu("B", log));
        log.Clear();
        Assert.Throws<InvalidOperationException>(() => stack.Replace(new TestMenu("C", log, () => throw new InvalidOperationException("boom"))));
        Assert.Same(baseMenu, stack.Top);
        Assert.Equal(new[] { "B:closed", "C:opened", "A:uncovered" }, log);

        Assert.Equal(-1, ListRowsLayout.HitTestRow(1e18, 20f, 5, 0, 10));
        Assert.False(ListRowsLayout.TryComputeScrollbarThumb(float.NaN, 5, 0, 10, out _, out _));
        Assert.True(ListRowsLayout.TryComputeScrollbarThumb(10f, 2, 3, 10, out float top, out float height));
        Assert.Equal(0f, top, 3);
        Assert.Equal(10f, height, 3);
    }

    [Fact]
    public void ActivationBlocksVisualEffectsRadioImpactsOutfitsAndStoresBehaveCleanly()
    {
        var blocks = new ActivationBlocks();
        blocks.Set("Fallout4.esm:000250FE", blocked: true, hideText: true);
        blocks.SetTextOverride("fallout4.esm:000250fe", "000100:Fallout4.esm");
        Assert.True(blocks.IsBlocked("000250fe:FALLOUT4.ESM"));
        Assert.Equal("000100:Fallout4.esm", blocks.TextOverride("000250FE:Fallout4.esm"));

        var dispatcher = new ActivationDispatcher();
        dispatcher.Register(new DelegateActivationHandler(_ => true, _ => new ActivationResult(ActivationStatus.Handled)));
        dispatcher.Block("Fallout4.esm:000250FE", blocked: true);
        var target = new ActivationTarget("000250fe:FALLOUT4.ESM", "000010:Fallout4.esm", "DOOR", new HashSet<string> { "doors" });
        Assert.Equal(ActivationStatus.Blocked, dispatcher.Dispatch(target).Status);
        dispatcher.Block("000250FE:fallout4.esm", blocked: false);
        Assert.Equal(ActivationStatus.Handled, dispatcher.Dispatch(target).Status);

        var scheduler = new VisualEffectScheduler();
        Assert.False(scheduler.Play(new ParticleEffectEvent("bad.nif", "000003:Test.esm", null, new EngineVector3(float.NaN, 0, 0), new EngineVector3(0, 1, 0), 1.0)));
        Assert.True(scheduler.Play(new ParticleEffectEvent("one.nif", "000001:Test.esm", null, new EngineVector3(1, 2, 3), new EngineVector3(0, 0, 1), 0.0)));
        Assert.Equal(1, scheduler.Advance(0.016));

        Assert.Equal(0.0, RadioPlaybackPlanner.SpatialGain(double.NaN, 0.01));
        Assert.Equal(0.0, RadioPlaybackPlanner.SpatialGain(double.PositiveInfinity, 0.01));
        Assert.Equal(1.0, RadioPlaybackPlanner.SpatialGain(-5.0, 0.01));

        var reader = new FakeRecordReader();
        var ipct = reader.Add("000010:Test.esm", "IPCT", "ImpactSound2Only");
        ipct.Scalars["IPCT\\Sound2"] = "000020:Test.esm";
        Assert.Equal("000020:Test.esm", new SurfaceImpactSounds(reader).FactsOf("000010:Test.esm")!.Sound);

        Assert.False(NpcOutfitSwap.NeedsRedress(true, "0001ED3D:Fallout4.esm", "0001ed3d:fallout4.esm"));
        var visual = new NpcVisual(default, null, null, true, null, null, [new NpcVisualPart(@"Actors\Character\Face.nif", 0, NpcVisualSource.FaceGen)], null, []);
        var skin = new ArmorAddons([new NpcVisualPart(@"actors\character\body.nif", 0x8, NpcVisualSource.Skin)], 0x8, []);
        var outfit = new ArmorAddons([new NpcVisualPart(@"ACTORS\CHARACTER\BODY.NIF", 0x10, NpcVisualSource.Outfit)], 0x10, []);
        Assert.Equal(2, NpcOutfitSwap.Apply(visual, skin, [outfit]).Parts.Count);

        var settlements = new PlayerSettlements();
        settlements.Note("000250FE:Fallout4.esm", "Sanctuary");
        settlements.Note("000250fe:fallout4.esm", "Sanctuary Hills");
        Assert.Equal("Sanctuary Hills", Assert.Single(settlements.All).Name);

        var stats = new PlayerStats();
        stats.Add(PlayerStats.Kills, long.MaxValue - 5);
        stats.Add(PlayerStats.Kills, 100);
        stats.AddScripted("Days Passed", 3);
        stats.AddScripted("Days Passed", -1);
        Assert.Equal(2, stats.Scripted("Days Passed"));
        Assert.False(stats.AddScripted(new string('x', PlayerStats.MaxStatNameLength + 1), 1));
        var full = new PlayerStats();
        for (var i = 0; i < PlayerStats.MaxStats; i++) Assert.True(full.AddScripted($"stat {i}", 1));
        Assert.False(full.AddScripted("one too many", 1));
        Assert.True(full.AddScripted("stat 0", 1));
        var reloaded = new PlayerStats();
        reloaded.Apply(stats.Sections());
        Assert.Equal(("Days Passed", "2"), OpenCommonwealth.Services.Ui.PipBoy.PlayerDataLogs.Statistics(reloaded)!.Categories.Single(c => c.Name == PlayerStats.CategoryGeneral).Entries.Select(e => (e.Label, e.Value)).Last());
        Assert.Equal(long.MaxValue, stats.Count(PlayerStats.Kills));
    }
}
