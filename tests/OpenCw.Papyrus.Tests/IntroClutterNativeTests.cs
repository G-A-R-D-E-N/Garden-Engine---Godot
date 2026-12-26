namespace OpenCw.Papyrus.Tests;

using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class IntroClutterNativeTests : HostFixture
{
    [Fact]
    public void ClutterScriptsRunToTheEndAndCanDropAllTheirHitRegistrations()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null, "Function RegisterForHitEvent(ScriptObject akTarget) native",
                "Function UnregisterForAllHitEvents(ScriptObject akTarget = None) native"),
            TestHosts.Stub("ObjectReference", "ScriptObject",
                "Function ApplyHavokImpulse(float afX, float afY, float afZ, float afMagnitude) native",
                "Function DamageObject(float afDamage) native",
                "Function SetMotionType(int aeMotionType, bool abAllowActivate = true) native",
                "Function PushActorAway(ObjectReference akActorToPush, float aiKnockbackForce) native",
                "Function MoveToMyEditorLocation() native",
                "Function SetAnimationVariableFloat(string arVariableName, float afNewValue) native",
                "Function SetLinkedRef(ObjectReference akLinkedRef) native",
                "float Function GetAngleX() native", "float Function GetAngleY() native",
                "bool Function IsFurnitureInUse(bool abIgnoreReserved = false) native", "bool Function IsPowered() native"),
            TestHosts.Stub("Game", null, "Function ForceThirdPerson() native global"),
            TestHosts.Stub("Spell", null, "Function Cast(ObjectReference akSource, ObjectReference akTarget = None) native"),
            TestHosts.Stub("Weapon", null, "Function Fire(ObjectReference akSource) native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Tank() global native", "ObjectReference Function Pusher() global native",
                "Spell Function Water() global native",
                "Weapon Function Nozzle() global native"),
            new ScriptSpec("IntroTank", "Scriptname IntroTank extends ScriptObject\nFloat Property Angle Auto\nBool Property Busy Auto\nBool Property Finished Auto\n" +
                "Function Run()\n  ObjectReference tank = Probe.Tank()\n  RegisterForHitEvent(Self)\n" +
                "  tank.SetMotionType(2, true)\n  tank.MoveToMyEditorLocation()\n  tank.SetAnimationVariableFloat(\"fDampRate\", 0.5)\n" +
                "  tank.SetLinkedRef(tank)\n  Angle = tank.GetAngleX() + tank.GetAngleY()\n  Busy = tank.IsPowered() || tank.IsFurnitureInUse()\n" +
                "  tank.ApplyHavokImpulse(Angle, 0.0, 1.0, 10.0)\n  tank.SetMotionType(1)\n  Probe.Pusher().PushActorAway(tank, 3.0)\n  tank.DamageObject(5.0)\n  Probe.Water().Cast(tank)\n  Probe.Nozzle().Fire(tank)\n" +
                "  Game.ForceThirdPerson()\n  UnregisterForAllHitEvents()\n  Finished = true\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Tank"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("000100:Test.esm") { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Pusher"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("000103:Test.esm") { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Water"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("000101:Test.esm") { ScriptType = "Spell" }));
        host.RegisterNative(new NativeId("Probe", "Nozzle"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("000102:Test.esm") { ScriptType = "Weapon" }));
        var physics = new PhysicsCalls();
        new ChargenNativeAdapters(host, gate, new ChargenHostContext
        {
            MoveTo = (_, _, _) => false,
            Log = _ => { },
            Physics = physics,
        }).Bind();
        host.RegisterNative(new NativeId("Spell", "Cast"), (_, _) => PapyrusValue.None, NativeTargetKind.EngineObject);
        host.RegisterNative(new NativeId("ObjectReference", "IsPowered"), (_, _) => PapyrusValue.FromBool(false), NativeTargetKind.EngineObject);
        host.RegisterNative(new NativeId("ObjectReference", "DamageObject"), (_, _) => PapyrusValue.None, NativeTargetKind.EngineObject);
        var overrides = new ReferenceOverrides();
        new ReferenceOverrideNativeAdapters(host, overrides, new NoOwners()).Bind();
        var registrations = new EventRegistrations();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), registrations, new CustomEventRegistry(),
                () => null, () => null, () => null, () => null, () => null),
        };
        foreach (var native in ScriptEventServiceNativeAdapters.Adopted)
            host.TryRegisterGeneratedNative(native, services, NativeTargetKind.ScriptInstance);
        ScriptEventServiceAdoption.Enable(host, services);

        var instance = host.Attach("IntroTank");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(host.TryReadScalarProperty(instance, "Finished", out var finished) && (bool)finished);
        Assert.True(host.TryReadScalarProperty(instance, "Busy", out var busy) && !(bool)busy);
        Assert.Empty(registrations.Of("HitEvent"));
        Assert.True(overrides.TryGetLink("000100:Test.esm", null, out var linked));
        Assert.Equal("000100:Test.esm", linked);
        Assert.Equal(new[] { "motion 000100:Test.esm True", "impulse 000100:Test.esm 0 0 1 10", "motion 000100:Test.esm False",
            "push 000103:Test.esm 000100:Test.esm 3" }, physics.Calls);
    }

    [Fact]
    public void SetMotionTypePreservesKeyframedFixedAndDynamicValues()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null),
            TestHosts.Stub("ObjectReference", "ScriptObject",
                "Function SetMotionType(int aeMotionType, bool abAllowActivate = true) native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Prop() global native"),
            new ScriptSpec("MotionCheck", "Scriptname MotionCheck extends ScriptObject\n" +
                "Function Run()\n  ObjectReference p = Probe.Prop()\n" +
                "  p.SetMotionType(0)\n  p.SetMotionType(2, false)\n  p.SetMotionType(1)\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Prop"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("000200:Test.esm") { ScriptType = "ObjectReference" }));
        var physics = new MotionTypeCalls();
        new ChargenNativeAdapters(host, gate, new ChargenHostContext
        {
            MoveTo = (_, _, _) => false,
            Log = _ => { },
            Physics = physics,
        }).Bind();

        var instance = host.Attach("MotionCheck");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "type 000200:Test.esm 0", "type 000200:Test.esm 2", "type 000200:Test.esm 1" }, physics.Calls);
    }

    [Fact]
    public void ForceRagdollNativesDispatchToPhysicsHost()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null),
            TestHosts.Stub("ObjectReference", "ScriptObject",
                "Function ForceAddRagdollToWorld() native",
                "Function ForceRemoveRagdollFromWorld() native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Target() global native"),
            new ScriptSpec("RagdollCheck", "Scriptname RagdollCheck extends ScriptObject\n" +
                "Function Run()\n  ObjectReference t = Probe.Target()\n" +
                "  t.ForceAddRagdollToWorld()\n  t.ForceRemoveRagdollFromWorld()\n" +
                "  t.ForceAddRagdollToWorld()\n  t.ForceRemoveRagdollFromWorld()\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Target"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("000300:Test.esm") { ScriptType = "ObjectReference" }));
        var physics = new MotionTypeCalls();
        new ChargenNativeAdapters(host, gate, new ChargenHostContext { MoveTo = (_, _, _) => false, Log = _ => { }, Physics = physics }).Bind();
        var instance = host.Attach("RagdollCheck");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.RunEvent(instance, "Run").Completed);
        Assert.Equal(new[] { "add-ragdoll 000300:Test.esm", "remove-ragdoll 000300:Test.esm",
            "add-ragdoll 000300:Test.esm", "remove-ragdoll 000300:Test.esm" }, physics.Calls);
    }
}

internal sealed class MotionTypeCalls : IScriptPhysicsHost
{
    public List<string> Calls { get; } = new();
    public bool ApplyHavokImpulse(string reference, double x, double y, double z, double magnitude) => true;
    public bool SetMotionFixed(string reference, bool fixedInPlace)
    {
        Calls.Add($"fixed {reference} {fixedInPlace}");
        return true;
    }
    public bool SetMotionType(string reference, int motionType)
    {
        Calls.Add($"type {reference} {motionType}");
        return true;
    }
    public bool PushActorAway(string source, string actor, double force) => true;
    public bool ForceAddRagdollToWorld(string reference) { Calls.Add($"add-ragdoll {reference}"); return true; }
    public bool ForceRemoveRagdollFromWorld(string reference) { Calls.Add($"remove-ragdoll {reference}"); return true; }
}

internal sealed class PhysicsCalls : IScriptPhysicsHost
{
    public List<string> Calls { get; } = new();

    public bool ApplyHavokImpulse(string reference, double x, double y, double z, double magnitude)
    {
        Calls.Add($"impulse {reference} {x} {y} {z} {magnitude}");
        return true;
    }

    public bool SetMotionFixed(string reference, bool fixedInPlace)
    {
        Calls.Add($"motion {reference} {fixedInPlace}");
        return true;
    }

    public bool PushActorAway(string source, string actor, double force)
    {
        Calls.Add($"push {source} {actor} {force}");
        return true;
    }
}

internal sealed class NoOwners : IReferenceOwnerRecords
{
    public RecordedOwner OwnerOf(string refKey) => default;
    public bool IsFaction(string ownerKey) => false;
    public string? ActorBaseOf(string actorRefKey) => null;
    public bool Owns(string actorRefKey, string ownerKey, int rank) => false;
    public string? ResolveAlias(string questKey, int aliasId) => null;
    public void Warn(string message) => Assert.Fail(message);
}
