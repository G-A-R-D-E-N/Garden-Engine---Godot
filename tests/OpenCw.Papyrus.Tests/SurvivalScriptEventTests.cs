using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class SurvivalScriptEventTests : HostFixture
{
    private const string PlayerRef = "000014:Fallout4.esm";

    [Fact]
    public void ReplacingASurvivalSessionWithAnotherDifficultyClearsTheSurvivalRules()
    {
        var gate = TestHosts.DefaultGate();
        var first = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        var second = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        var third = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        var player = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", PlayerRef);
        var difficulty = GameDifficulty.ScriptSurvival;
        var rules = new List<bool>();
        var events = new PlayerRemoteEvents(() => difficulty, () => false, rules.Add);

        events.Deliver(first, player);
        difficulty = 2;
        events.Deliver(second, player);
        events.Deliver(third, player);

        Assert.Equal(new[] { true, false }, rules);
    }

    [Fact]
    public void RetiringASurvivalSessionStillClearsTheRulesForTheNextNormalSession()
    {
        var gate = TestHosts.DefaultGate();
        var first = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        var second = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        var player = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", PlayerRef);
        var difficulty = GameDifficulty.ScriptSurvival;
        var rules = new List<bool>();
        var events = new PlayerRemoteEvents(() => difficulty, () => false, rules.Add);

        events.Deliver(first, player);
        events.Retire();
        difficulty = 2;
        events.Deliver(second, player);

        Assert.Equal(new[] { true, false }, rules);
    }

    [Fact]
    public void ASurvivalSessionRetiredAndThenFollowedByAnotherSurvivalSessionSetsTheRulesAgain()
    {
        var gate = TestHosts.DefaultGate();
        var first = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        var second = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        var player = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", PlayerRef);
        var rules = new List<bool>();
        var events = new PlayerRemoteEvents(() => GameDifficulty.ScriptSurvival, () => false, rules.Add);

        events.Deliver(first, player);
        events.Retire();
        events.Deliver(second, player);

        Assert.Equal(new[] { true, true }, rules);
    }

    [Fact]
    public void AScriptStartsItsOwnCallWaitsInMenuModeAndEditsSpells()
    {
        var done = new List<string>();
        var gate = TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"), (NativeWait.Key, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null, "Function CallFunctionNoWait(string asFuncName, var[] aParams) native"),
            TestHosts.Stub("Form", "ScriptObject", "int Function GetGoldValue() native"),
            TestHosts.Stub("Spell", "Form"),
            TestHosts.Stub("Actor", "Form",
                "bool Function AddSpell(Spell akSpell, bool abVerbose = true) native",
                "bool Function HasSpell(Form akSpell) native",
                "bool Function RemoveSpell(Spell akSpell) native"),
            TestHosts.Stub("Utility", null, "Function WaitMenuMode(float afSeconds) global native"),
            TestHosts.Stub("Probe", null, "Actor Function Who() global native", "Spell Function Added() global native",
                "Spell Function Listed() global native", "Function Record(string asTag) global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller extends ScriptObject\n" +
                "Function Run()\n" +
                "  var[] args = new var[1]\n" +
                "  args[0] = 7\n" +
                "  CallFunctionNoWait(\"Later\", args)\n" +
                "  Probe.Record(\"caller done\")\n" +
                "  Actor who = Probe.Who()\n" +
                "  Spell added = Probe.Added()\n" +
                "  Probe.Record(\"\" + who.HasSpell(added) + who.AddSpell(added) + who.HasSpell(added) + who.RemoveSpell(added) + who.HasSpell(added))\n" +
                "  Probe.Record(\"listed \" + who.HasSpell(Probe.Listed()))\n" +
                "  Probe.Record(\"gold \" + added.GetGoldValue())\n" +
                "EndFunction\n" +
                "Function Later(int aiCount)\n" +
                "  Utility.WaitMenuMode(0.5)\n" +
                "  Probe.Record(\"later \" + aiCount)\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Who"), _ => Form(PlayerRef, "Actor"));
        host.RegisterNative(new NativeId("Probe", "Added"), _ => Form("000B20:Fallout4.esm", "Spell"));
        host.RegisterNative(new NativeId("Probe", "Listed"), _ => Form("000C30:Fallout4.esm", "Spell"));
        host.RegisterNative(new NativeId("Probe", "Record"), args => { done.Add(args[0].Text ?? ""); return PapyrusValue.None; });

        var chargen = new ChargenNativeAdapters(host, gate, new ChargenHostContext { MoveTo = (_, _, _) => false, Log = _ => { } });
        var calls = new CustomEventRegistry();
        var actors = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), null!,
            new LiveActorHosts(
                Facts: new LiveActorFacts(null!, null!, null!, RecordSpell: (actor, spell) => actor == PlayerRef && spell == "000C30:Fallout4.esm"),
                Runtime: new LiveActorRuntime(new ActorRuntimeOverlay())));
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), new EventRegistrations(), calls,
                () => null, () => null, () => null, () => null, () => null)
            {
                ChargenAdaptersSource = () => chargen,
                WorldHostSource = () => new WorldNativeHost(null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!,
                    GoldValue: _ => 12),
            },
        };
        Assert.True(host.TryRegisterGeneratedNative(new NativeId("ScriptObject", "CallFunctionNoWait"), services, NativeTargetKind.ScriptInstance));
        Assert.True(host.TryRegisterGeneratedNative(new NativeId("Utility", "WaitMenuMode"), services, NativeTargetKind.Static));
        foreach (var (script, function) in new[] { ("Actor", "AddSpell"), ("Actor", "HasSpell"), ("Actor", "RemoveSpell"), ("Form", "GetGoldValue") })
            Assert.True(host.TryRegisterGeneratedNative(new NativeId(script, function), services, NativeTargetKind.EngineObject));

        var caller = host.Attach("Caller");
        Assert.True(host.Initialize(caller).Completed, caller.Failure);
        var run = host.RunEvent(caller, "Run");

        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.Equal(new[] { "caller done", "FalseTrueTrueTrueFalse", "listed True", "gold 12" }, done);
        Assert.Equal(1, calls.Drain(host));
        Assert.Equal(1, chargen.Tick(0.6));
        host.RunStep(32);
        Assert.Equal("later 7", done[^1]);
    }

    [Fact]
    public void PlayerEventsReachAScriptThatRegisteredOnThePlayer()
    {
        var done = new List<string>();
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null, "bool Function RegisterForRemoteEvent(ScriptObject akSender, string asEventName) native"),
            TestHosts.Stub("Form", "ScriptObject"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Event OnDifficultyChanged(int aiOld, int aiNew)\nEndEvent",
                "Event OnPlayerSwimming()\nEndEvent",
                "Event OnPlayerLoadGame()\nEndEvent",
                "Event OnKill(Actor akVictim)\nEndEvent",
                "Event OnPlayerFallLongDistance(float afDamage)\nEndEvent",
                "Event OnItemEquipped(Form akBaseObject, ObjectReference akReference)\nEndEvent"),
            TestHosts.Stub("Probe", null, "Actor Function Player() global native", "Function Record(string asTag) global native"),
            new ScriptSpec("Listener",
                "Scriptname Listener extends ScriptObject\n" +
                "Function Listen()\n" +
                "  Actor who = Probe.Player()\n" +
                "  RegisterForRemoteEvent(who, \"OnDifficultyChanged\")\n" +
                "  RegisterForRemoteEvent(who, \"OnPlayerSwimming\")\n" +
                "  RegisterForRemoteEvent(who, \"OnPlayerLoadGame\")\n" +
                "  RegisterForRemoteEvent(who, \"OnKill\")\n" +
                "  RegisterForRemoteEvent(who, \"OnPlayerFallLongDistance\")\n" +
                "  RegisterForRemoteEvent(who, \"OnItemEquipped\")\n" +
                "EndFunction\n" +
                "Event Actor.OnDifficultyChanged(Actor akSender, int aiOld, int aiNew)\n" +
                "  Probe.Record(\"difficulty \" + aiOld + \" \" + aiNew)\n" +
                "EndEvent\n" +
                "Event Actor.OnPlayerSwimming(Actor akSender)\n" +
                "  Probe.Record(\"swimming\")\n" +
                "EndEvent\n" +
                "Event Actor.OnPlayerLoadGame(Actor akSender)\n" +
                "  Probe.Record(\"loaded\")\n" +
                "EndEvent\n" +
                "Event Actor.OnKill(Actor akSender, Actor akVictim)\n" +
                "  if akSender == Probe.Player() && akVictim != Probe.Player()\n" +
                "    Probe.Record(\"kill\")\n" +
                "  endif\n" +
                "EndEvent\n" +
                "Event Actor.OnPlayerFallLongDistance(Actor akSender, float afDamage)\n" +
                "  if akSender == Probe.Player() && afDamage > 40.0\n" +
                "    Probe.Record(\"fall\")\n" +
                "  endif\n" +
                "EndEvent\n" +
                "Event Actor.OnItemEquipped(Actor akSender, Form akBaseObject, ObjectReference akReference)\n" +
                "  if akSender == Probe.Player() && akReference == none\n" +
                "    Probe.Record(\"equipped\")\n" +
                "  endif\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Player"), _ => Form(PlayerRef, "Actor"));
        host.RegisterNative(new NativeId("Probe", "Record"), args => { done.Add(args[0].Text ?? ""); return PapyrusValue.None; });
        var registrations = new EventRegistrations();
        var custom = new CustomEventRegistry();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), registrations, custom,
                () => null, () => null, () => null, () => null, () => null),
        };
        Assert.True(host.TryRegisterGeneratedNative(new NativeId("ScriptObject", "RegisterForRemoteEvent"), services, NativeTargetKind.ScriptInstance));
        var session = new GameSession(host, gate) { RemoteEventRegistrations = registrations };
        var listener = host.Attach("Listener");
        Assert.True(host.Initialize(listener).Completed, listener.Failure);
        var listen = host.RunEvent(listener, "Listen");
        Assert.True(listen.Completed, TestHosts.Describe(host, listen));
        var player = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", PlayerRef);
        var victim = PapyrusOwnerId.ForPlacedReference("000001:Test.esm", "000002:Test.esm");
        var difficulty = 2;
        var swimming = false;
        var rules = new List<bool>();
        var events = new PlayerRemoteEvents(() => difficulty, () => swimming, rules.Add);

        events.Deliver(session, player);
        Assert.Empty(done);
        difficulty = 6;
        swimming = true;
        events.Deliver(session, player);
        events.Deliver(session, player);
        events.GameLoaded();
        events.Deliver(session, player);
        PlayerRemoteEvents.Killed(session, player, victim);
        PlayerRemoteEvents.FellLongDistance(session, player, 42.5f);
        var items = new ReferenceItemEvents(registrations);
        items.ItemEquipped(PlayerRef, "000D40:Fallout4.esm");
        var relayed = items.Drain(host, queued => session.SendToReferenceAndAliases(queued.Name, player, [.. queued.Arguments]));
        Assert.Equal(1, relayed);
        Assert.Equal(1, items.Delivered);
        Assert.Equal(0, items.Unheard);
        Assert.Equal(0, items.Failed);

        events.DifficultyChanged(3);
        events.DifficultyChanged(6);
        events.Deliver(session, player);

        Assert.Equal(new[] { "difficulty 2 6", "swimming", "loaded", "kill", "fall", "equipped", "difficulty 6 3", "difficulty 3 6" }, done);
        Assert.Equal(new[] { true, true, false, true }, rules);

        difficulty = 3;
        swimming = false;
        events.DifficultyChanged(3);
        events.Retire();
        events.Deliver(session, player);
        Assert.Equal(8, done.Count);

        difficulty = 5;
        events.DifficultyChanged(5);
        events.GameLoaded();
        events.Deliver(session, player);
        Assert.Equal(new[] { "loaded" }, done.GetRange(8, done.Count - 8));
        Assert.Equal(new[] { true, true, false, true, false, false }, rules);

        custom.QueueCall(listener, "Missing", []);
        custom.QueueCall(listener, "AlsoMissing", []);
        custom.Drain(host);
        Assert.Equal(2, custom.Failures.Count);
    }

    private static PapyrusValue Form(string key, string type) => PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = type });
}
