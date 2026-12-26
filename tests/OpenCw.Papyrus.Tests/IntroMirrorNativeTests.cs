namespace OpenCw.Papyrus.Tests;

using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class IntroMirrorNativeTests : HostFixture
{
    private const string Npc = "000100:Test.esm";
    private const string Prompt = "000101:Test.esm";
    private const string PlayerRef = "000014:Test.esm";
    private const string PlayerBase = "000007:Test.esm";

    [Fact]
    public void AMirrorPickReachesTheScriptWhichCanAskWhoIsTalkingAndSetsAndClearsThePromptOverride()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", null, "Function SetActivateTextOverride(Message akText) native"),
            TestHosts.Stub("Actor", "ObjectReference", "bool Function IsTalking() native"),
            TestHosts.Stub("Message", null),
            TestHosts.Stub("Probe", null, "Actor Function Spouse() global native", "Message Function Prompt() global native"),
            new ScriptSpec("IntroMirror", "Scriptname IntroMirror\nInt Property Flavor Auto\nBool Property Talking Auto\nBool Property Finished Auto\n" +
                "Event OnLooksMenuEvent(int aiFlavor)\n  Flavor = aiFlavor\n  Actor spouse = Probe.Spouse()\n  Talking = spouse.IsTalking()\n" +
                "  If aiFlavor == 4\n    spouse.SetActivateTextOverride(Probe.Prompt())\n  Else\n    spouse.SetActivateTextOverride(None)\n  EndIf\n" +
                "  Finished = true\nEndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Spouse"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Npc) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Prompt"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Prompt) { ScriptType = "Message" }));
        var prompts = new Prompts();
        var world = new WorldQueryService(liveValues: prompts);
        var actors = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(),
            (string actor, string value, out string source) => { source = ""; return null; },
            new LiveActorHosts(Runtime: new LiveActorRuntime(new ActorRuntimeOverlay(), IsTalking: key => key == Npc)));
        var services = new EngineServicesContainer(world, new WorldMutationService(world), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService());
        foreach (var native in new NativeId[] { new("Actor", "IsTalking"), new("ObjectReference", "SetActivateTextOverride") })
            Assert.True(host.TryRegisterGeneratedNative(native, services, NativeTargetKind.EngineObject));
        ActorFactsServiceAdoption.Enable(host, services);
        WorldInteractionServiceAdoption.Enable(host, services);
        var registrations = new EventRegistrations();
        var looks = new LooksMenuNativeAdapters(host, gate, registrations, (_, _) => false);
        var instance = host.Attach("IntroMirror");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        registrations.Add(instance, LooksMenuNativeAdapters.LooksMenuEventKind, LooksMenuNativeAdapters.MenuName);

        looks.EnqueueLooksEvent(4);
        Assert.Equal(1, looks.Drain());

        Assert.True(host.TryReadScalarProperty(instance, "Finished", out var finished) && (bool)finished, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Talking", out var talking) && (bool)talking);
        Assert.True(host.TryReadScalarProperty(instance, "Flavor", out var flavor));
        Assert.Equal(4L, Convert.ToInt64(flavor));
        Assert.Equal(Prompt, prompts.Blocks.TextOverride(Npc));

        looks.EnqueueLooksEvent(0);
        Assert.True(looks.Drain() == 1, instance.Failure);
        Assert.Null(prompts.Blocks.TextOverride(Npc));
    }

    [Fact]
    public void AScriptReadsThePlayersSexThroughAnActorBaseThatNoPlacedRecordGives()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form", "Form Function GetBaseObject() native"),
            TestHosts.Stub("ActorBase", "Form", "int Function GetSex() native"),
            TestHosts.Stub("Actor", "ObjectReference", "ActorBase Function GetActorBase()\n  return GetBaseObject() as ActorBase\nEndFunction"),
            TestHosts.Stub("Probe", null, "Actor Function Player() global native"),
            new ScriptSpec("PlayerSex", "Scriptname PlayerSex\nActor Property PlayerREF Auto\nInt Property Called Auto\nInt Property Held Auto\n" +
                "Function Run()\n  Called = Probe.Player().GetActorBase().GetSex()\n  Held = (PlayerREF.GetBaseObject() as ActorBase).GetSex()\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Player"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PlayerRef) { ScriptType = "Actor" }));
        var actors = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(),
            (string actor, string value, out string source) => { source = ""; return null; },
            new LiveActorHosts(Facts: new LiveActorFacts(null!, null!, null!, () => (PlayerBase, 1))));
        var chargen = new ChargenHostContext
        {
            MoveTo = (_, _, _) => false,
            Log = _ => { },
            PlayerRefKey = () => PlayerRef,
            PlayerBaseObject = PlayerBase,
            BaseObject = _ => null,
            FormType = _ => "ActorBase",
        };
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), new EventRegistrations(), new CustomEventRegistry(),
                () => null, () => null, () => null, () => null, () => chargen),
        };
        Assert.True(host.TryRegisterGeneratedNative(new NativeId("ObjectReference", "GetBaseObject"), services, NativeTargetKind.EngineObject));
        Assert.True(host.TryRegisterGeneratedNative(new NativeId("ActorBase", "GetSex"), services, NativeTargetKind.EngineObject));
        var instance = host.Attach("PlayerSex",
            new Dictionary<string, PapyrusValue> { ["PlayerREF"] = PapyrusValue.FromObject(new EngineObjectReference(PlayerRef)) });
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(host.TryReadScalarProperty(instance, "Called", out var called));
        Assert.Equal(1L, Convert.ToInt64(called));
        Assert.True(host.TryReadScalarProperty(instance, "Held", out var held));
        Assert.Equal(1L, Convert.ToInt64(held));
    }

    private sealed class Prompts : IWorldValueOwner
    {
        public OpenCommonwealth.Services.Interaction.ActivationBlocks Blocks { get; } = new();
        public bool? SetActivateTextOverride(string key, string? messageKey)
        {
            Blocks.SetTextOverride(key, messageKey);
            return true;
        }
        public bool IsDoorLocked(string key) => false;
        public int GetLockLevel(string key) => 0;
        public bool SetDoorLocked(string key, bool locked, bool isLockOperation) => false;
        public double GetGlobalValue(string key) => 0;
        public bool SetGlobalValue(string key, double value) => false;
    }
}
