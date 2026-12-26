namespace OpenCw.Papyrus.Tests
{
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class ScriptObjectAdoptionPortTests : HostFixture
{
    private const string Seed = "seed";

    private sealed class Stores
    {
        public ScriptTimers Timers { get; } = new();
        public ScriptTimers GameTimers { get; } = new(ScriptTimers.GameTimeHandlerName);
        public EventRegistrations Registrations { get; } = new();

        public (int Id, double Remaining)[] Real(ScriptInstance owner) => Of(Timers, owner);
        public (int Id, double Remaining)[] Game(ScriptInstance owner) => Of(GameTimers, owner);
        public (string Kind, string Filter)[] Kept(ScriptInstance owner) =>
            Registrations.All.Where(entry => ReferenceEquals(entry.Receiver, owner)).Select(entry => (entry.Kind, entry.Filter)).ToArray();

        private static (int Id, double Remaining)[] Of(ScriptTimers timers, ScriptInstance owner) =>
            timers.Scheduled.Where(timer => ReferenceEquals(timer.Instance, owner)).Select(timer => (timer.Id, timer.Remaining)).ToArray();
    }

    private sealed class Rig(RadicleScriptHost host, EvidenceGate gate)
    {
        public RadicleScriptHost Host { get; } = host;
        public Stores Legacy { get; } = new();
        public Stores Service { get; } = new();

        public EngineServicesContainer Services()
        {
            var world = new WorldQueryService();
            return new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
                new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
                new AudioVisualService(), new UiMenuService())
            {
                ScriptHostState = new LiveScriptHostState(Service.Timers, Service.GameTimers, Service.Registrations, new CustomEventRegistry(),
                    () => null, () => null, () => null, () => null, () => null),
            };
        }

        public void BindLegacy(bool gameTime = true)
        {
            new ReferenceTimerNativeAdapters(Host, gate, Legacy.Timers, gameTime ? Legacy.GameTimers : null).Bind();
            new EventRegistrationNativeAdapters(Host, gate, Legacy.Registrations).Bind();
            new ScriptEventNativeAdapters(Host, gate, Legacy.Registrations).Bind();
            new LooksMenuNativeAdapters(Host, gate, Legacy.Registrations, (_, _) => false).Bind();
        }

        public ScriptInstance Attach()
        {
            var instance = Host.Attach("ScriptAdoptionUser");
            Assert.True(Host.Initialize(instance).Completed, instance.Failure);
            Legacy.Registrations.Add(instance, ScriptEventNativeAdapters.InventoryFilterKind, Seed);
            Service.Registrations.Add(instance, ScriptEventNativeAdapters.InventoryFilterKind, Seed);
            return instance;
        }

        public void Run(ScriptInstance instance, string function)
        {
            var result = Host.RunEvent(instance, function);
            Assert.True(result.Completed, TestHosts.Describe(Host, result));
        }
    }

    private static readonly (string Kind, string Filter)[] SeedOnly = { (ScriptEventNativeAdapters.InventoryFilterKind, Seed) };

    private static readonly (string Kind, string Filter)[] AfterRun =
    {
        (ScriptEventNativeAdapters.InventoryFilterKind, Seed),
        ("PlayerSleep", ""),
        ("PlayerWait", ""),
        ("PlayerTeleport", ""),
        (ScriptEventNativeAdapters.TrackedStatsKind, "Kills|5"),
        (ScriptEventNativeAdapters.TrackedStatsKind, "Locks|2"),
        (ScriptEventNativeAdapters.TutorialKind, "First"),
        (ScriptEventNativeAdapters.TutorialKind, "Second"),
        (LooksMenuNativeAdapters.EventKind, LooksMenuNativeAdapters.MenuName),
        (LooksMenuNativeAdapters.EventKind, "PipboyMenu"),
        (LooksMenuNativeAdapters.LooksMenuEventKind, LooksMenuNativeAdapters.MenuName),
    };

    private static readonly (string Kind, string Filter)[] AfterUndo =
    {
        (ScriptEventNativeAdapters.TrackedStatsKind, "Locks|2"),
        (ScriptEventNativeAdapters.TutorialKind, "Second"),
        (LooksMenuNativeAdapters.EventKind, "PipboyMenu"),
    };

    private Rig NewRig()
    {
        var gate = TestHosts.Gate((EventRegistrationNativeAdapters.SystemKey, "APPROXIMATED"), (LooksMenuNativeAdapters.SystemKey, "APPROXIMATED"));
        var scriptObject = TestHosts.Stub("ScriptObject", null,
            "Function StartTimer(float afInterval, int aiTimerID = 0) native",
            "Function CancelTimer(int aiTimerID = 0) native",
            "Function StartTimerGameTime(float afInterval, int aiTimerID = 0) native",
            "Function CancelTimerGameTime(int aiTimerID = 0) native",
            "Function RegisterForPlayerSleep() native",
            "Function UnregisterForPlayerSleep() native",
            "Function RegisterForPlayerWait() native",
            "Function UnregisterForPlayerWait() native",
            "Function RegisterForPlayerTeleport() native",
            "Function UnregisterForPlayerTeleport() native",
            "Function RegisterForTrackedStatsEvent(String asStat, Int aiThreshold) native",
            "Function UnregisterForTrackedStatsEvent(String asStat) native",
            "Function RegisterForTutorialEvent(String asEventName) native",
            "Function UnregisterForTutorialEvent(String asEventName) native",
            "Function RemoveAllInventoryEventFilters() native",
            "Function RegisterForMenuOpenCloseEvent(String asMenuName) native",
            "Function UnregisterForMenuOpenCloseEvent(String asMenuName) native",
            "Function RegisterForLooksMenuEvent() native",
            "Function UnregisterForLooksMenuEvent() native");
        var quest = TestHosts.Stub("Quest", "ScriptObject");
        var user = new ScriptSpec("ScriptAdoptionUser", "Scriptname ScriptAdoptionUser extends Quest\n" +
            "Function Run()\n" +
            "  StartTimer(1.5, 7)\n" +
            "  StartTimer(2.0)\n" +
            "  StartTimerGameTime(0.01, 3)\n" +
            "  StartTimerGameTime(4.0)\n" +
            "  RegisterForPlayerSleep()\n" +
            "  RegisterForPlayerWait()\n" +
            "  RegisterForPlayerTeleport()\n" +
            "  RegisterForTrackedStatsEvent(\"Kills\", 5)\n" +
            "  RegisterForTrackedStatsEvent(\"Locks\", 2)\n" +
            "  RegisterForTutorialEvent(\"First\")\n" +
            "  RegisterForTutorialEvent(\"Second\")\n" +
            "  RegisterForMenuOpenCloseEvent(\"looksmenu\")\n" +
            "  RegisterForMenuOpenCloseEvent(\"PipboyMenu\")\n" +
            "  RegisterForLooksMenuEvent()\n" +
            "EndFunction\n" +
            "Function Undo()\n" +
            "  CancelTimer(7)\n" +
            "  CancelTimerGameTime()\n" +
            "  UnregisterForPlayerSleep()\n" +
            "  UnregisterForPlayerWait()\n" +
            "  UnregisterForPlayerTeleport()\n" +
            "  UnregisterForTrackedStatsEvent(\"Kills\")\n" +
            "  UnregisterForTutorialEvent(\"First\")\n" +
            "  UnregisterForMenuOpenCloseEvent(\"looksmenu\")\n" +
            "  UnregisterForLooksMenuEvent()\n" +
            "  RemoveAllInventoryEventFilters()\n" +
            "EndFunction\n" +
            "Function Once()\n" +
            "  StartTimer(1.0, 5)\n" +
            "EndFunction\n");
        return new Rig((RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, scriptObject, quest, user)), gate);
    }

    private static void AssertRunAndUndo(Rig rig, Stores used, Stores untouched)
    {
        var bystander = rig.Attach();
        var caller = rig.Attach();

        rig.Run(caller, "Run");

        Assert.Equal(new[] { (7, 1.5), (0, 2.0) }, used.Real(caller));
        Assert.Equal(new[] { (3, OpenCommonwealth.Services.Papyrus.Events.ScriptTimers.MinGameTimeHours), (0, 4.0) }, used.Game(caller));
        Assert.Equal(AfterRun, used.Kept(caller));
        Assert.Equal(2, used.Timers.Count);
        Assert.Equal(2, used.GameTimers.Count);
        Assert.Equal(SeedOnly, used.Kept(bystander));

        rig.Run(caller, "Undo");

        Assert.Equal(new[] { (0, 2.0) }, used.Real(caller));
        Assert.Equal(new[] { (3, OpenCommonwealth.Services.Papyrus.Events.ScriptTimers.MinGameTimeHours) }, used.Game(caller));
        Assert.Equal(AfterUndo, used.Kept(caller));
        Assert.Equal(SeedOnly, used.Kept(bystander));

        Assert.Equal(0, untouched.Timers.Count);
        Assert.Equal(0, untouched.GameTimers.Count);
        Assert.Equal(SeedOnly, untouched.Kept(caller));
        Assert.Equal(SeedOnly, untouched.Kept(bystander));
    }

    [Fact]
    public void AdoptedNativesWriteTheCallingScriptIntoTheServiceTables()
    {
        var rig = NewRig();
        rig.BindLegacy();
        Assert.Equal(ScriptObjectServiceNativeAdapters.Adopted.Count, ScriptObjectServiceAdoption.Enable(rig.Host, rig.Services()));

        AssertRunAndUndo(rig, rig.Service, rig.Legacy);
    }

    [Fact]
    public void TheLegacyBodiesGiveTheSameTablesWithoutAdoption()
    {
        var rig = NewRig();
        rig.BindLegacy();

        AssertRunAndUndo(rig, rig.Legacy, rig.Service);
    }

    [Fact]
    public void TheAdapterReceivesTheScriptThatMadeTheCall()
    {
        var rig = NewRig();
        rig.BindLegacy();
        ScriptObjectServiceAdoption.Enable(rig.Host, rig.Services());
        var bystander = rig.Attach();
        var caller = rig.Attach();

        rig.Run(caller, "Once");

        var timer = Assert.Single(rig.Service.Timers.Scheduled);
        Assert.Same(caller, timer.Instance);
        Assert.NotSame(bystander, timer.Instance);
        Assert.Equal(5, timer.Id);
        Assert.Equal(1.0, timer.Remaining);
        Assert.Equal(0, rig.Legacy.Timers.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFullTimerTableFailsTheCallWithTheSameMessageOnBothPaths(bool adopted)
    {
        var rig = NewRig();
        rig.BindLegacy();
        if (adopted) ScriptObjectServiceAdoption.Enable(rig.Host, rig.Services());
        var caller = rig.Attach();
        var table = adopted ? rig.Service.Timers : rig.Legacy.Timers;
        for (var id = 0; id < ScriptTimers.Capacity; id++) Assert.True(table.Start(caller, 1.0, 1000 + id));

        var result = rig.Host.RunEvent(caller, "Once");

        Assert.False(result.Completed);
        Assert.Equal("the timer interval is not finite or the timer table is full", rig.Host.LastNativeFailure);
        Assert.Equal(ScriptTimers.Capacity, table.Count);
    }

    [Fact]
    public void EnableRegistersAllAdoptedNativesDirectlyWithoutLegacyBinders()
    {
        var rig = NewRig();
        Assert.Equal(ScriptObjectServiceNativeAdapters.Adopted.Count, ScriptObjectServiceAdoption.Enable(rig.Host, rig.Services()));
        Assert.True(rig.Host.IsNativeRegistered(new NativeId("ScriptObject", "StartTimerGameTime")));

        AssertRunAndUndo(rig, rig.Service, rig.Legacy);
    }
}
}
