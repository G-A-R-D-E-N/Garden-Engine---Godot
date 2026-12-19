namespace OpenCw.Papyrus.Tests;

using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class SpellCastNativeTests : HostFixture
{
    private readonly List<string> _log = [];

    [Fact]
    public void AScriptCastAppliesTheSpellEffectsToItsTarget()
    {
        var (host, effects) = BuildHost("  Probe.Buff().Cast(Probe.Hero(), Probe.Hero())\n  Probe.Buff().Cast(Probe.Hero(), Probe.Hero())\n");
        var instance = host.Attach("Caster");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        var applied = Assert.Single(effects.Capture());
        Assert.Equal(("000014:Fallout4.esm", "000101:Test.esm", "000102:Test.esm", 30.0),
            (applied.Target, applied.Source, applied.Effect, applied.RemainingSeconds));
    }

    [Theory]
    [InlineData("  Probe.Buff().Cast(Probe.Hero())\n")]
    [InlineData("  Probe.Buff().Cast(Probe.Hero(), None)\n")]
    public void AScriptCastWithoutATargetLandsOnTheCasterWhenTheSpellDeliversToSelf(string body)
    {
        var (host, effects) = BuildHost(body, selfDelivered: true);
        var instance = host.Attach("Caster");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        var applied = Assert.Single(effects.Capture());
        Assert.Equal(("000014:Fallout4.esm", "000101:Test.esm"), (applied.Target, applied.Source));
    }

    [Theory]
    [InlineData("  Probe.Buff().Cast(Probe.Hero())\n")]
    [InlineData("  Probe.Buff().Cast(Probe.Hero(), None)\n")]
    public void AScriptCastWithoutATargetCompletesAndAppliesNothingForAnAimedSpell(string body)
    {
        var (host, effects) = BuildHost(body, selfDelivered: false);
        var instance = host.Attach("Caster");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(effects.Capture());
        Assert.Contains(_log, line => line.EndsWith("applied=false", StringComparison.Ordinal));
    }

    private (RadicleScriptHost Host, ActiveMagicEffects Effects) BuildHost(string body, bool selfDelivered = false)
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("Spell", null, "Function Cast(ObjectReference akSource, ObjectReference akTarget = None) native"),
            TestHosts.Stub("Probe", null, "Spell Function Buff() global native", "ObjectReference Function Hero() global native"),
            new ScriptSpec("Caster", "Scriptname Caster extends ScriptObject\nFunction Run()\n" + body + "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Buff"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("000101:Test.esm") { ScriptType = "Spell" }));
        host.RegisterNative(new NativeId("Probe", "Hero"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("000014:Fallout4.esm") { ScriptType = "ObjectReference" }));
        new ChargenNativeAdapters(host, gate, new ChargenHostContext { MoveTo = (_, _, _) => false, Log = _ => { } }).Bind();
        host.RegisterNative(new NativeId("Spell", "Cast"), (_, _) => PapyrusValue.None, NativeTargetKind.EngineObject);
        var effects = new ActiveMagicEffects();
        var spells = new MagicEffectApplication(effects, (_, _, _) => [new ResolvedMagicModifier("000102:Test.esm", "", 1, 30)], _ => selfDelivered);
        var actors = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), effects,
            (string _, string _, out string source) => { source = ""; return null; },
            new LiveActorHosts(Runtime: new LiveActorRuntime(new ActorRuntimeOverlay(), Spells: spells, Log: _log.Add)));
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService());
        ActorFactsServiceAdoption.Enable(host, services);
        return (host, effects);
    }
}
