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
                "Function MoveToMyEditorLocation() native",
                "Function SetAnimationVariableFloat(string arVariableName, float afNewValue) native",
                "Function SetLinkedRef(ObjectReference akLinkedRef) native",
                "float Function GetAngleX() native", "float Function GetAngleY() native",
                "bool Function IsFurnitureInUse(bool abIgnoreReserved = false) native", "bool Function IsPowered() native"),
            TestHosts.Stub("Game", null, "Function ForceThirdPerson() native global"),
            TestHosts.Stub("Spell", null, "Function Cast(ObjectReference akSource, ObjectReference akTarget = None) native"),
            TestHosts.Stub("Weapon", null, "Function Fire(ObjectReference akSource) native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Tank() global native", "Spell Function Water() global native",
                "Weapon Function Nozzle() global native"),
            new ScriptSpec("IntroTank", "Scriptname IntroTank extends ScriptObject\nFloat Property Angle Auto\nBool Property Busy Auto\nBool Property Finished Auto\n" +
                "Function Run()\n  ObjectReference tank = Probe.Tank()\n  RegisterForHitEvent(Self)\n" +
                "  tank.SetMotionType(2, true)\n  tank.MoveToMyEditorLocation()\n  tank.SetAnimationVariableFloat(\"fDampRate\", 0.5)\n" +
                "  tank.SetLinkedRef(tank)\n  Angle = tank.GetAngleX() + tank.GetAngleY()\n  Busy = tank.IsPowered() || tank.IsFurnitureInUse()\n" +
                "  tank.ApplyHavokImpulse(Angle, 0.0, 1.0, 10.0)\n  tank.DamageObject(5.0)\n  Probe.Water().Cast(tank)\n  Probe.Nozzle().Fire(tank)\n" +
                "  Game.ForceThirdPerson()\n  UnregisterForAllHitEvents()\n  Finished = true\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Tank"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("000100:Test.esm") { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Water"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("000101:Test.esm") { ScriptType = "Spell" }));
        host.RegisterNative(new NativeId("Probe", "Nozzle"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("000102:Test.esm") { ScriptType = "Weapon" }));
        new ChargenNativeAdapters(host, gate, new ChargenHostContext { MoveTo = (_, _, _) => false, Log = _ => { } }).Bind();
        host.RegisterNative(new NativeId("Spell", "Cast"), (_, _) => PapyrusValue.None, NativeTargetKind.EngineObject);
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
