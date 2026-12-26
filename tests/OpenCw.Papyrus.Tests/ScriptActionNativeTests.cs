namespace OpenCw.Papyrus.Tests;

using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class ScriptActionNativeTests : HostFixture
{
    private const string Chair = "000500:Test.esm";
    private const string Glow = "000800:Test.esm";
    private const string Far = "000900:Test.esm";
    private const string Burn = "000A00:Test.esm";

    [Fact]
    public void ScriptsPlayAndStopVisualEffects()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("VisualEffect", "Form",
                "Function Play(ObjectReference akObject, float afTime = -1.0, ObjectReference akFacingObject = None) native",
                "Function Stop(ObjectReference akObject) native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Function SetSubGraphFloatVariable(String asName, Float afValue) native",
                "Function PlaySubGraphAnimation(String asEvent) native"),
            TestHosts.Stub("Probe", null, "VisualEffect Function Glow() global native", "ObjectReference Function Chair() global native",
                "Actor Function Person() global native"),
            new ScriptSpec("FxUser", "Scriptname FxUser\nFunction Run()\n  VisualEffect glow = Probe.Glow()\n" +
                "  glow.Play(Probe.Chair())\n  glow.Play(Probe.Chair(), 2.5, Probe.Chair())\n  glow.Play(None)\n" +
                "  glow.Stop(Probe.Chair())\n  Actor person = Probe.Person()\n  person.PlaySubGraphAnimation(\"stage1\")\n" +
                "  person.PlaySubGraphAnimation(\"stage2\")\n  person.SetSubGraphFloatVariable(\"fDampRate\", 1.0)\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Glow"), _ => Handle(Glow, "VisualEffect"));
        host.RegisterNative(new NativeId("Probe", "Chair"), _ => Handle(Chair, "ObjectReference"));
        host.RegisterNative(new NativeId("Probe", "Person"), _ => Handle(Chair, "Actor"));
        var effects = new Effects();
        new VisualEffectNativeAdapters(host, effects).Bind();

        var instance = host.Attach("FxUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[]
        {
            $"play {Glow} {Chair} -1 -",
            $"play {Glow} {Chair} 2.5 {Chair}",
            $"stop {Glow} {Chair}",
        }, effects.Calls);
        Assert.Equal(3, effects.Warnings.Count);
    }

    [Fact]
    public void ScriptsDispelTheirEffectAndCastAtOnce()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ScriptObject"),
            TestHosts.Stub("ObjectReference", "Form", "Function InterruptCast() native",
                "Bool Function HasEffectKeyword(Form akKeyword) native"),
            TestHosts.Stub("Actor", "ObjectReference", "Function DoCombatSpellApply(Spell akSpell, ObjectReference akTarget) native",
                "Bool Function HasMagicEffectWithKeyword(Form akKeyword) native"),
            TestHosts.Stub("Spell", "Form", "Function RemoteCast(ObjectReference akSource, Actor akBlame, ObjectReference akTarget = None) native"),
            TestHosts.Stub("MagicEffect", "Form"),
            TestHosts.Stub("ActiveMagicEffect", "ScriptObject", "Function Dispel() native", "MagicEffect Function GetBaseObject() native"),
            TestHosts.Stub("Probe", null, "Actor Function Person() global native", "Spell Function Bolt() global native",
                "Form Function Word() global native", "Function Mark(int value) global native"),
            new ScriptSpec("MagicUser", "Scriptname MagicUser extends ActiveMagicEffect\nFunction Run()\n" +
                "  Actor person = Probe.Person()\n  Spell bolt = Probe.Bolt()\n" +
                "  If person.HasMagicEffectWithKeyword(Probe.Word()) && person.HasEffectKeyword(Probe.Word())\n    Probe.Mark(1)\n  EndIf\n" +
                "  If GetBaseObject() != None\n    Probe.Mark(2)\n  EndIf\n" +
                "  person.DoCombatSpellApply(bolt, person)\n  bolt.RemoteCast(person, None)\n  person.InterruptCast()\n" +
                "  Dispel()\n  Dispel()\n" +
                "  If !person.HasEffectKeyword(Probe.Word())\n    Probe.Mark(3)\n  EndIf\nEndFunction\n")));
        var marks = new List<long>();
        host.RegisterNative(new NativeId("Probe", "Mark"), args =>
        {
            marks.Add(args[0].Integer);
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Person"), _ => Handle(Glow, "Actor"));
        host.RegisterNative(new NativeId("Probe", "Bolt"), _ => Handle(Chair, "Spell"));
        host.RegisterNative(new NativeId("Probe", "Word"), _ => Handle(Chair, "Form"));
        var magic = new Magic();
        var active = new ActiveMagicEffects();
        var bindings = new ActiveEffectBindings();
        new MagicScriptNativeAdapters(host, magic, active, bindings).Bind();
        active.Apply(Glow, Chair, Burn, "", 0, 60);
        var script = host.Attach("MagicUser", new Dictionary<string, PapyrusValue>(), PapyrusOwnerId.ForRuntimeInstance(Burn, 1));
        bindings.Bind(script, Glow, Glow);

        Assert.True(host.Initialize(script).Completed, script.Failure);
        var result = host.RunEvent(script, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new long[] { 1, 2, 3 }, marks);
        Assert.Equal(new[] { $"{Chair} {Glow} {Glow}", $"{Chair} {Glow} " }, magic.Casts);
        Assert.Equal(0, active.Count);
    }

    [Fact]
    public void ScriptsFindLinkedAndNearbyReferences()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "Actor[] Function GetActorsLinkedToMe(Form akKeyword = None, Form akExclude = None) native",
                "Int Function CountActorsLinkedToMe(Form akKeyword = None, Form akExclude = None) native",
                "ObjectReference[] Function FindAllReferencesWithKeyword(Form akKeyword, float afRadius) native",
                "ObjectReference[] Function FindAllReferencesOfType(Form akBase, float afRadius) native"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Game", null,
                "ObjectReference Function FindClosestReferenceOfType(Form akBase, float afX, float afY, float afZ, float afRadius) global native",
                "Actor Function FindClosestActor(float afX, float afY, float afZ, float afRadius) global native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Chair() global native", "Form Function Ball() global native",
                "Function Mark(int value) global native"),
            new ScriptSpec("FindUser", "Scriptname FindUser\nFunction Run()\n  ObjectReference chair = Probe.Chair()\n" +
                "  Probe.Mark(chair.GetActorsLinkedToMe().Length)\n  Probe.Mark(chair.CountActorsLinkedToMe())\n" +
                "  Probe.Mark(chair.FindAllReferencesWithKeyword(Probe.Ball(), 500.0).Length)\n" +
                "  Probe.Mark(chair.FindAllReferencesOfType(Probe.Ball(), 10000.0).Length)\n" +
                "  If Game.FindClosestReferenceOfType(Probe.Ball(), 0.0, 0.0, 0.0, 500.0) != None\n    Probe.Mark(7)\n  EndIf\n" +
                "  If Game.FindClosestActor(0.0, 0.0, 0.0, 200.0) == None\n    Probe.Mark(8)\n  EndIf\nEndFunction\n")));
        var marks = new List<long>();
        host.RegisterNative(new NativeId("Probe", "Mark"), args =>
        {
            marks.Add(args[0].Integer);
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Chair"), _ => Handle(Chair, "ObjectReference"));
        host.RegisterNative(new NativeId("Probe", "Ball"), _ => Handle(Glow, "Form"));
        new FindNativeAdapters(host, new Finder()).Bind();

        var script = host.Attach("FindUser");
        Assert.True(host.Initialize(script).Completed, script.Failure);
        var result = host.RunEvent(script, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new long[] { 2, 2, 1, 1, 7, 8 }, marks);
    }

    [Fact]
    public void ScriptsRumbleTheControllerAndMakeNoise()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form", "Function CreateDetectionEvent(Actor akOwner, int aiSoundLevel = 0) native"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Game", null, "Function ShakeController(float afSmall, float afBig, float afDuration) global native"),
            TestHosts.Stub("Probe", null, "Actor Function Person() global native", "ObjectReference Function Chair() global native"),
            new ScriptSpec("SenseUser", "Scriptname SenseUser\nFunction Run()\n  Game.ShakeController(0.5, 1.0, 2.0)\n" +
                "  Probe.Chair().CreateDetectionEvent(Probe.Person(), 50)\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Person"), _ => Handle(Glow, "Actor"));
        host.RegisterNative(new NativeId("Probe", "Chair"), _ => Handle(Chair, "ObjectReference"));
        var senses = new Senses();
        new SenseNativeAdapters(host, senses).Bind();

        var script = host.Attach("SenseUser");
        Assert.True(host.Initialize(script).Completed, script.Failure);
        var result = host.RunEvent(script, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "rumble 0.5 1 2", $"noise {Chair} {Glow} 50" }, senses.Calls);
    }

    [Fact]
    public void ScriptsPlaceDropAndMarkTaken()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "ObjectReference Function PlaceAtNode(string asNodeName, Form akFormToPlace, int aiCount = 1, bool abForcePersist = false, bool abInitiallyDisabled = false, bool abDeleteWhenAble = true, bool abAttach = false) native",
                "ObjectReference Function DropObject(Form akObject, int aiCount = 1) native",
                "ObjectReference Function DropFirstObject(bool abInitiallyDisabled = false) native",
                "Function SetPlayerHasTaken(bool abHasTaken = true) native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Chair() global native", "Form Function Ball() global native"),
            new ScriptSpec("PlaceUser", "Scriptname PlaceUser\nFunction Run()\n  ObjectReference chair = Probe.Chair()\n" +
                "  chair.PlaceAtNode(\"Seat\", Probe.Ball(), 2)\n  chair.PlaceAtNode(\"Seat\", Probe.Ball(), 0)\n" +
                "  chair.DropObject(Probe.Ball(), 3)\n  chair.DropFirstObject(true)\n  chair.SetPlayerHasTaken()\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Chair"), _ => Handle(Chair, "ObjectReference"));
        host.RegisterNative(new NativeId("Probe", "Ball"), _ => Handle(Glow, "Form"));
        var placements = new Placements();
        var world = new NativeWorldState();
        new PlacementNativeAdapters(host, placements, world).Bind();

        var instance = host.Attach("PlaceUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { $"node {Chair} Seat {Glow} 2", $"drop {Chair} {Glow} 3 False", $"drop {Chair} - 1 True" }, placements.Calls);
        var saved = new NativeWorldState();
        saved.Apply(world.Sections());
        Assert.True(saved.PlayerHasTaken(Chair));
    }

    [Fact]
    public void ScriptsDismemberAndKeepTheResult()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Function Dismember(string asBodyPart, bool abForceExplode = false, bool abForceDismember = false, bool abForceBloodyMess = false) native",
                "bool Function IsDismembered(string asBodyPart = \"\") native",
                "Function SetCriticalStage(int aiStage) native",
                "Function SetAlpha(float afTargetAlpha, bool abFade = false) native",
                "Function SwitchToPowerArmor(ObjectReference akArmorObject) native"),
            TestHosts.Stub("Probe", null, "Actor Function Guard() global native"),
            new ScriptSpec("CutUser", "Scriptname CutUser\nBool Property Cut Auto\nBool Property Any Auto\nFunction Run()\n" +
                "  Actor guard = Probe.Guard()\n  guard.Dismember(\"Head\")\n  Cut = guard.IsDismembered(\"head\")\n" +
                "  Any = guard.IsDismembered()\n  guard.IsDismembered(\"Tail\")\n  guard.SetCriticalStage(2)\n" +
                "  guard.SetCriticalStage(7)\n  guard.SetAlpha(3.0)\n  guard.SwitchToPowerArmor(None)\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Guard"), _ => Handle(Chair, "Actor"));
        var body = new Body();
        var world = new NativeWorldState();
        new ActorBodyNativeAdapters(host, body, world).Bind();

        var instance = host.Attach("CutUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        foreach (var name in new[] { "Cut", "Any" })
            Assert.True(host.TryReadScalarProperty(instance, name, out var value) && (bool)value, name);
        Assert.Equal(1, body.Alpha);
        Assert.Equal($"{Chair} -", body.Armor);
        Assert.Equal(2, body.Warnings);
        var saved = new NativeWorldState();
        saved.Apply(world.Sections());
        Assert.True(saved.IsDismembered(Chair, "Head"));
        Assert.Equal(2, saved.CriticalStageOf(Chair));
    }

    [Fact]
    public void ScriptsSwitchFastTravelAndCellOwners()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("InputEnableLayer", null, "Function EnableFastTravel(bool abEnable = true) native"),
            TestHosts.Stub("Cell", "Form", "Function EnableFastTravel(bool abEnable = true) native", "Function SetFactionOwner(Form akFaction) native"),
            TestHosts.Stub("Probe", null, "InputEnableLayer Function Layer() global native", "Cell Function Room() global native",
                "Form Function Gang() global native"),
            new ScriptSpec("SwitchUser", "Scriptname SwitchUser\nFunction Run()\n  Probe.Layer().EnableFastTravel(false)\n" +
                "  Probe.Room().EnableFastTravel(false)\n  Probe.Room().SetFactionOwner(Probe.Gang())\nEndFunction\n")));
        var input = new InputLayerService();
        var layer = input.CreateLayer(InputLayerFlags.None, "test");
        host.RegisterNative(new NativeId("Probe", "Layer"), _ => Handle($"InputEnableLayer:{layer}", "InputEnableLayer"));
        host.RegisterNative(new NativeId("Probe", "Room"), _ => Handle(Chair, "Cell"));
        host.RegisterNative(new NativeId("Probe", "Gang"), _ => Handle(Glow, "Form"));
        var world = new NativeWorldState();
        var overrides = new ReferenceOverrides();
        new WorldSwitchNativeAdapters(host, new Effects(), input, world, overrides).Bind();

        var instance = host.Attach("SwitchUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.False(input.IsFastTravelEnabled());
        var saved = new NativeWorldState();
        saved.Apply(world.Sections());
        Assert.True(saved.FastTravelDisabledIn(Chair));
        Assert.True(overrides.TryGetOwner(Chair, out var owner));
        Assert.Equal(Glow, owner.Owner);
    }

    private static PapyrusValue Handle(string key, string type) =>
        PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = type });

    internal sealed class Placements : IScriptPlacementHost
    {
        public List<string> Calls { get; } = [];
        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) { }
        public ScriptPlacement? PlaceActor(string anchorKey, string actorBaseKey) => null;

        public ScriptPlacement? PlaceAtNode(string anchorKey, string node, string formKey, int count, bool disabled)
        {
            Calls.Add($"node {anchorKey} {node} {formKey} {count}");
            return null;
        }

        public ScriptPlacement? Drop(string holderKey, string? itemKey, int count, bool disabled)
        {
            Calls.Add($"drop {holderKey} {itemKey ?? "-"} {count} {disabled}");
            return null;
        }
    }

    internal sealed class Body : IScriptActorBodyHost
    {
        public int Warnings { get; private set; }
        public double Alpha { get; private set; }
        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) => Warnings++;
        public bool HasBodyPart(string actorKey, string part) => part.Equals("Head", System.StringComparison.OrdinalIgnoreCase);
        public bool Dismember(string actorKey, string part, bool explode) => true;
        public void SetAlpha(string actorKey, double alpha) => Alpha = alpha;
        public string? Armor { get; private set; }
        public void SwitchToPowerArmor(string actorKey, string? furnitureKey) => Armor = $"{actorKey} {furnitureKey ?? "-"}";
    }

    internal sealed class Senses : IScriptSenseHost
    {
        public List<string> Calls { get; } = [];
        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) => Calls.Add(message);
        public void Rumble(double smallMotor, double bigMotor, double seconds) =>
            Calls.Add(string.Create(CultureInfo.InvariantCulture, $"rumble {smallMotor} {bigMotor} {seconds}"));
        public void MakeNoise(string atRefKey, string ownerRefKey, double level) =>
            Calls.Add(string.Create(CultureInfo.InvariantCulture, $"noise {atRefKey} {ownerRefKey} {level}"));
    }

    internal sealed class Finder : IScriptFindHost
    {
        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) { }
        public IReadOnlyList<LoadedReference> LoadedReferences() =>
            [new(Glow, 300, 0, 0, true), new(Chair, 100, 0, 0, false), new(Far, 9000, 0, 0, true)];
        public (double X, double Y, double Z)? PositionOf(string refKey) => (0, 0, 0);
        public string? BaseObjectOf(string refKey) => refKey;
        public bool HasKeyword(string refKey, string keywordKey) => refKey == Chair;
        public string? LinkedRefOf(string refKey, string? keywordKey) => refKey == Chair ? null : Chair;
        public IReadOnlyList<string> FormsOf(string formOrListKey) => [formOrListKey];
    }

    internal sealed class Magic : IScriptMagicHost
    {
        public List<string> Casts { get; } = [];
        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) => Casts.Add(message);
        public void Cast(string spellKey, string casterKey, string targetKey) => Casts.Add($"{spellKey} {casterKey} {targetKey}");
        public IReadOnlyList<string> KeywordsOf(string effectKey) => effectKey == Burn ? [Chair] : [];
        public IReadOnlyList<string> CarriedEffectsOf(string refKey) => [];
    }

    internal sealed class Effects : IScriptVisualEffectHost
    {
        public List<string> Calls { get; } = [];
        public List<string> Warnings { get; } = [];
        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) => Warnings.Add(message);
        public void Play(string effectKey, string targetKey, double seconds, string? facingKey) =>
            Calls.Add($"play {effectKey} {targetKey} {seconds.ToString(CultureInfo.InvariantCulture)} {facingKey ?? "-"}");
        public void Stop(string effectKey, string targetKey) => Calls.Add($"stop {effectKey} {targetKey}");
    }
}
