namespace OpenCw.Papyrus.Tests;

using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class ActiveEffectScriptTests : HostFixture
{
    private const string Player = "000014:Fallout4.esm";
    private const string Scripted = "000200:Test.esm";
    private const string Plain = "000201:Test.esm";

    private sealed class Rig
    {
        public RadicleScriptHost Host = null!;
        public ActiveMagicEffects Effects = new();
        public ActiveEffectScripts Scripts = null!;
        public ScriptTimers Timers = new();
        public List<long> Marks = [];
        public bool Unreadable;
    }

    private Rig NewRig()
    {
        var gate = TestHosts.DefaultGate();
        var rig = new Rig();
        rig.Host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "Function StartTimer(float afInterval, int aiTimerID = 0) native",
                "Bool Function IsBoundGameObjectAvailable() native"),
            TestHosts.Stub("ObjectReference", "ScriptObject"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("ActiveMagicEffect", "ScriptObject", "Actor Function GetTargetActor() native", "Actor Function GetCasterActor() native"),
            TestHosts.Stub("Probe", null, "Function Mark(int value) global native"),
            new ScriptSpec("FxScript", "Scriptname FxScript extends ActiveMagicEffect\n" +
                "Event OnEffectStart(Actor akTarget, Actor akCaster)\n  Probe.Mark(1)\n  StartTimer(5.0)\n" +
                "  If akCaster != akTarget && GetCasterActor() == akCaster\n    Probe.Mark(5)\n  EndIf\nEndEvent\n" +
                "Event OnTimer(int aiTimerID)\n  If IsBoundGameObjectAvailable() && GetTargetActor() != None\n    Probe.Mark(2)\n  EndIf\nEndEvent\n" +
                "Event OnEffectFinish(Actor akTarget, Actor akCaster)\n  Probe.Mark(3)\nEndEvent\n"),
            new ScriptSpec("PlainScript", "Scriptname PlainScript extends ObjectReference\n" +
                "Event OnLoad()\n  If IsBoundGameObjectAvailable()\n    Probe.Mark(4)\n  EndIf\nEndEvent\n")));
        rig.Host.RegisterNative(new NativeId("Probe", "Mark"), arguments =>
        {
            rig.Marks.Add(arguments[0].Integer);
            return PapyrusValue.None;
        });
        var bindings = new ActiveEffectBindings();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(rig.Timers, new ScriptTimers(ScriptTimers.GameTimeHandlerName), new EventRegistrations(),
                new CustomEventRegistry(), () => null, () => null, () => null, () => null, () => null, null, bindings),
        };
        ScriptObjectServiceAdoption.Enable(rig.Host, services);
        rig.Scripts = new ActiveEffectScripts(rig.Effects, bindings,
            effect => effect != Scripted ? [] : rig.Unreadable ? null : [new ScriptAttachment("FxScript", [])]);
        return rig;
    }

    [Fact]
    public void AScriptedEffectRunsItsScriptWhileTheEffectIsActive()
    {
        var rig = NewRig();
        rig.Effects.Apply(Player, "000300:Test.esm", Plain, "", 1, 60);
        rig.Effects.Apply(Player, "000301:Test.esm", Scripted, "", 0, 60);

        rig.Scripts.Reconcile(rig.Host);
        Assert.Equal(1, rig.Scripts.Count);
        Assert.Equal(new long[] { 1 }, rig.Marks);

        rig.Timers.Deliver(rig.Host, 5);
        Assert.Equal(new long[] { 1, 2 }, rig.Marks);
    }

    [Fact]
    public void ASpellCastByAnotherActorKeepsItsCasterThroughASave()
    {
        const string npc = "000300:Test.esm";
        var rig = NewRig();
        var cast = new MagicEffectApplication(rig.Effects, (_, _, _) => [new ResolvedMagicModifier(Scripted, "", 0, 60)]);
        Assert.True(cast.Apply("000301:Test.esm", npc, Player));

        rig.Scripts.Reconcile(rig.Host);

        Assert.Equal(new long[] { 1, 5 }, rig.Marks);
        Assert.Equal(npc, Assert.Single(ActiveMagicEffectsSave.Read(ActiveMagicEffectsSave.Sections(rig.Effects))).Caster);
    }

    [Fact]
    public void AScriptThatIsNotAnEffectStillSeesItsBoundObject()
    {
        var rig = NewRig();
        var script = rig.Host.Attach("PlainScript");
        rig.Host.Initialize(script);

        rig.Host.RunEvent(script, "OnLoad");

        Assert.Equal(new long[] { 4 }, rig.Marks);
    }

    [Fact]
    public void AFailedScriptReadIsRetriedAtTheNextEffectChange()
    {
        var rig = NewRig();
        rig.Unreadable = true;
        rig.Effects.Apply(Player, "000301:Test.esm", Scripted, "", 0, 60);
        rig.Scripts.Reconcile(rig.Host);
        Assert.Equal(0, rig.Scripts.Count);

        rig.Unreadable = false;
        rig.Effects.Apply(Player, "000300:Test.esm", Plain, "", 1, 60);
        rig.Scripts.Reconcile(rig.Host);

        Assert.Equal(new long[] { 1 }, rig.Marks);
    }

    [Fact]
    public void ADispelledEffectFinishesAndStopsItsScript()
    {
        var rig = NewRig();
        rig.Effects.Apply(Player, "000301:Test.esm", Scripted, "", 0, 60);
        rig.Scripts.Reconcile(rig.Host);

        rig.Effects.Dispel(Player, "000301:Test.esm");
        rig.Scripts.Reconcile(rig.Host);
        rig.Timers.Deliver(rig.Host, 5);

        Assert.Equal(0, rig.Scripts.Count);
        Assert.Equal(new long[] { 1, 3 }, rig.Marks);
    }

    [Fact]
    public void ARecastedEffectFinishesTheOldScriptAndStartsANewOne()
    {
        var rig = NewRig();
        var cast = new MagicEffectApplication(rig.Effects, (_, _, _) => [new ResolvedMagicModifier(Scripted, "", 0, 60)]);
        Assert.True(cast.Apply("000301:Test.esm", Player, Player));
        rig.Scripts.Reconcile(rig.Host);
        Assert.Equal(new long[] { 1 }, rig.Marks);

        Assert.True(cast.Apply("000301:Test.esm", Player, Player));
        rig.Scripts.Reconcile(rig.Host);

        Assert.Equal(1, rig.Scripts.Count);
        Assert.Equal(new long[] { 1, 3, 1 }, rig.Marks);
    }

    [Fact]
    public void AnInstantScriptEffectRunsStartThenFinishAndDiscards()
    {
        var rig = NewRig();
        rig.Effects.DeliveredInstantScript(Player, "000301:Test.esm", Scripted, 0, Player);
        rig.Scripts.Reconcile(rig.Host);

        Assert.Equal(0, rig.Scripts.Count);
        Assert.Equal(new long[] { 1, 3 }, rig.Marks);
    }
}
