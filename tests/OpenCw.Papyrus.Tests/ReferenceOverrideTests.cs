namespace OpenCw.Papyrus.Tests;

using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class ReferenceOverrideTests : HostFixture
{
    private const string Bed = "000500:Test.esm";
    private const string Player = "000014:Test.esm";
    private const string PlayerBase = "000007:Test.esm";
    private const string Family = "000400:Test.esm";
    private const string Stranger = "000300:Test.esm";
    private const string Twin = "000015:Test.esm";
    private const string Ghost = "000600:Test.esm";

    [Fact]
    public void OverridesSurviveASaveAndASaveWithoutThemClearsThem()
    {
        var store = new ReferenceOverrides();
        store.SetLink(Bed, null, Stranger);
        store.SetLink(Bed, Family, null);
        store.SetOwner(Bed, new OwnerOverride(PlayerBase, Player, true));

        var loaded = new ReferenceOverrides();
        loaded.Apply(store.Sections());

        Assert.True(loaded.TryGetLink("500:test.esm", null, out var target));
        Assert.Equal(Stranger, target);
        Assert.True(loaded.TryGetLink(Bed, Family, out var cleared));
        Assert.Null(cleared);
        Assert.True(loaded.TryGetOwner(Bed, out var owner));
        Assert.Equal(new OwnerOverride(PlayerBase, Player, true), owner);

        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);
    }

    [Fact]
    public void ScriptsHandABedToThePlayerAndRelinkIt()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "bool Function IsOwnedBy(Actor akOwner) native", "bool Function HasActorRefOwner() native",
                "Faction Function GetFactionOwner() native",
                "Function SetActorOwner(ActorBase akActorBase, bool abNoCrime = false) native",
                "Function SetActorRefOwner(Actor akActor, bool abNoCrime = false) native",
                "Function SetFactionOwner(Faction akFaction, bool abNoCrime = false) native",
                "Function SetLinkedRef(ObjectReference akLinkedRef, Keyword apKeyword = NONE) native"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("ActorBase", "Form"),
            TestHosts.Stub("Faction", "Form"),
            TestHosts.Stub("Keyword", "Form"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Bed() global native", "Actor Function Player() global native",
                "Faction Function Family() global native", "Actor Function Twin() global native"),
            new ScriptSpec("BedUser", "Scriptname BedUser\nBool Property Before Auto\nBool Property ByFaction Auto\nBool Property GotFaction Auto\n" +
                "Bool Property ByRef Auto\nBool Property HadRef Auto\nBool Property Cleared Auto\nBool Property TwinRefused Auto\n" +
                "Function Run()\n  ObjectReference bed = Probe.Bed()\n  Actor player = Probe.Player()\n" +
                "  Before = bed.IsOwnedBy(player)\n  bed.SetFactionOwner(Probe.Family())\n  ByFaction = bed.IsOwnedBy(player)\n" +
                "  GotFaction = bed.GetFactionOwner() != None\n  bed.SetActorRefOwner(player)\n  ByRef = bed.IsOwnedBy(player)\n" +
                "  TwinRefused = !bed.IsOwnedBy(Probe.Twin())\n  HadRef = bed.HasActorRefOwner()\n  bed.SetActorOwner(None)\n  Cleared = !bed.IsOwnedBy(player)\n" +
                "  bed.SetLinkedRef(bed)\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Bed"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Bed) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Player"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Player) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Family"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Family) { ScriptType = "Faction" }));
        host.RegisterNative(new NativeId("Probe", "Twin"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Twin) { ScriptType = "Actor" }));
        var overrides = new ReferenceOverrides();
        var records = new OwnerRecords();
        new ReferenceOverrideNativeAdapters(host, overrides, records).Bind();

        var instance = host.Attach("BedUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        foreach (var name in new[] { "ByFaction", "GotFaction", "ByRef", "HadRef", "Cleared", "TwinRefused" })
            Assert.True(host.TryReadScalarProperty(instance, name, out var value) && (bool)value, name);
        Assert.True(host.TryReadScalarProperty(instance, "Before", out var before) && !(bool)before);
        Assert.True(overrides.TryGetOwner(Bed, out var owner));
        Assert.Null(owner.Owner);
        Assert.True(overrides.TryGetLink(Bed, null, out var linked));
        Assert.Equal(Bed, linked);
        Assert.Empty(records.Warnings);
    }

    [Fact]
    public void SetActorRefOwnerRefusesAnActorWhoseBaseCannotBeResolved()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "bool Function HasActorRefOwner() native",
                "Function SetActorRefOwner(Actor akActor, bool abNoCrime = false) native"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Bed() global native", "Actor Function Ghost() global native"),
            new ScriptSpec("GhostUser", "Scriptname GhostUser\nBool Property Refused Auto\n" +
                "Function Run()\n  ObjectReference bed = Probe.Bed()\n  bed.SetActorRefOwner(Probe.Ghost())\n" +
                "  Refused = !bed.HasActorRefOwner()\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Bed"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Bed) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Ghost"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Ghost) { ScriptType = "Actor" }));
        var overrides = new ReferenceOverrides();
        var records = new OwnerRecords();
        new ReferenceOverrideNativeAdapters(host, overrides, records).Bind();

        var instance = host.Attach("GhostUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(host.TryReadScalarProperty(instance, "Refused", out var refused) && (bool)refused);
        Assert.False(overrides.TryGetOwner(Bed, out _));
        Assert.Contains("SetActorRefOwner", Assert.Single(records.Warnings));
    }

    [Fact]
    public void ChargenLeavesSpellCastAndSetLinkedRefToTheirRealBindings()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form")));

        new ChargenNativeAdapters(host, gate, new ChargenHostContext { MoveTo = (_, _, _) => false, Log = _ => { } }).Bind();

        Assert.True(host.IsNativeRegistered(new NativeId("Weapon", "Fire")));
        Assert.False(host.IsNativeRegistered(new NativeId("Spell", "Cast")));
        Assert.False(host.IsNativeRegistered(new NativeId("ObjectReference", "SetLinkedRef")));
    }

    [Fact]
    public void ActivateParentDefaultProcessingRunsOnceForTheChildAndNeverForTheParent()
    {
        var gate = TestHosts.DefaultGate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form")));
        var processed = new List<string>();
        var queue = new DeferredActivations(new PapyrusEventBridge(host, gate),
            key => key == "parent" ? [("child", 0f)] : [],
            DeferredActivations.ChildrenOnly((child, _) => processed.Add(child)));

        queue.Enqueue("parent", PapyrusValue.None);
        queue.Drain();
        queue.Drain();
        queue.Drain();

        Assert.Equal(["child"], processed);
    }

    [Fact]
    public void PlayGamebryoAnimationReachesTheAnimationPlayer()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "Bool Function PlayGamebryoAnimation(String asAnimation, Bool abStartOver = false, Float afEaseInTime = 0.0) native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Door() global native"),
            new ScriptSpec("TrapUser", "Scriptname TrapUser\nBool Property Played Auto\n" +
                "Function Run()\n  Played = Probe.Door().PlayGamebryoAnimation(\"Open\", True, 0.25)\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Door"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Bed) { ScriptType = "ObjectReference" }));
        var presentation = new ActorPresentationService();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            presentation, new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService());
        host.TryRegisterGeneratedNative(new NativeId("ObjectReference", "PlayGamebryoAnimation"), services, NativeTargetKind.EngineObject);
        Assert.Equal(1, RefuseServiceAdoption.Enable(host, services));

        var instance = host.Attach("TrapUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(host.TryReadScalarProperty(instance, "Played", out var played) && (bool)played);
        Assert.Equal("Open", presentation.GetState(Bed).GamebryoAnimation?.Name);
    }

    [Fact]
    public void ARunningGamebryoAnimationRestartsOnlyWhenAsked()
    {
        var running = new RunningPresentation();
        var door = EngineValue.FromReference(new EngineRefHandle(Bed));

        Assert.True(RefuseServiceNativeAdapters.PlayGamebryoAnimation(running, door, "Open"));
        Assert.Equal(0, running.Started);
        Assert.True(RefuseServiceNativeAdapters.PlayGamebryoAnimation(running, door, "Open", startOver: true));
        Assert.Equal(1, running.Started);
    }

    private sealed class RunningPresentation : IActorPresentationService
    {
        public int Started { get; private set; }
        public bool PlayIdleAnimation(string actorRefKey, string idleKey) => false;
        public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false) { Started++; return true; }
        public bool IsPlayingGamebryoAnimation(string refKey, string animName) => true;
        public bool SendAnimationEvent(string refKey, string eventName) => false;
        public bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt) => false;
        public bool ClearLookAtTarget(string actorRefKey) => false;
        public bool SetHeadTrackingEnabled(string actorRefKey, bool enabled) => false;
        public bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength) => false;
        public bool ClearExpressionOverride(string actorRefKey) => false;
        public bool AttachHeadPart(string actorRefKey, string headPartKey) => false;
        public bool UpdateBodyPreset(string actorRefKey, string presetJson) => false;
    }

    private sealed class OwnerRecords : IReferenceOwnerRecords
    {
        public List<string> Warnings { get; } = [];
        public RecordedOwner OwnerOf(string refKey) => new(Stranger, false, 0);
        public bool IsFaction(string ownerKey) => ownerKey == Family;
        public string? ActorBaseOf(string actorRefKey) => actorRefKey == Player || actorRefKey == Twin ? PlayerBase : null;
        public bool Owns(string actorRefKey, string ownerKey, int rank) => (actorRefKey == Player || actorRefKey == Twin) && (ownerKey == PlayerBase || ownerKey == Family);
        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) => Warnings.Add(message);
    }
}
