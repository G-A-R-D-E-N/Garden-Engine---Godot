namespace OpenCw.Papyrus.Tests
{

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class HostEventAdoptionPortTests : HostFixture
{
    private const string QuestKey = "000800:Events.esp";
    private const string BaseActor = "000900:Events.esp";
    private const string RefOne = "000A01:Events.esp";
    private const string DynamicToken = "dyn-77";
    private const string KeywordKey = "000K01:Events.esp";
    private const string LocationKey = "000L01:Events.esp";

    private sealed class NoClips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => null;
    }

    private sealed class CustomEventSide
    {
        public CustomEventRegistry Registry { get; } = new();
    }

    private sealed record CustomEventRun(
        bool Completed,
        int Adopted,
        int Drained,
        (long Who, string Payload)[] Heard,
        int RanReceivers,
        int IdleReceivers,
        int RanDelivered,
        int IdleDelivered);

    private static EngineServicesContainer Services(
        CustomEventRegistry customEvents,
        ReferenceAnimations? animations = null,
        QuestSceneService? quests = null,
        Action<string, IReadOnlyList<PapyrusValue>>? dispatchStoryEvent = null)
    {
        var worldQuery = new WorldQueryService();
        var state = new LiveScriptHostState(
            new ScriptTimers(),
            new ScriptTimers(ScriptTimers.GameTimeHandlerName),
            new EventRegistrations(),
            customEvents,
            () => animations,
            () => null,
            () => null,
            () => null,
            () => null);
        if (dispatchStoryEvent is not null)
        {
            var worldHost = new WorldNativeHost(
                _ => { },
                () => null,
                _ => { },
                _ => null,
                (_, _) => { },
                null!,
                null!,
                new KeywordOverlay(),
                _ => null,
                new LocationRefTypeOverlay(),
                (_, _) => false,
                DispatchStoryEvent: dispatchStoryEvent);
            state.WorldHostSource = () => worldHost;
        }
        return new EngineServicesContainer(
            worldQuery,
            new WorldMutationService(worldQuery),
            new ActorStateService(),
            new ActorPresentationService(),
            new FactionService(),
            new InputLayerService(),
            new InventoryService(),
            quests ?? new QuestSceneService(),
            new AudioVisualService(),
            new UiMenuService())
        {
            ScriptHostState = state,
        };
    }

    private static PapyrusOwnerId OwnerFor(int ownerKind) => ownerKind switch
    {
        0 => PapyrusOwnerId.ForForm(QuestKey),
        1 => PapyrusOwnerId.ForPlacedReference(BaseActor, RefOne),
        2 => PapyrusOwnerId.ForDynamicReference(BaseActor, DynamicToken),
        3 => PapyrusOwnerId.ForQuestAlias(QuestKey, 4),
        _ => PapyrusOwnerId.ForRuntimeInstance(BaseActor, 12),
    };

    private CustomEventRun RunCustomEventRoundTrip(bool adopt, int ownerKind, bool sendArgs, bool unregisterFirst, bool enableBeforeBind = false)
    {
        var heard = new List<(long Who, string Payload)>();
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "Function RegisterForCustomEvent(ScriptObject akSender, String asEventName) native",
                "Function UnregisterForCustomEvent(ScriptObject akSender, String asEventName) native",
                "Function SendCustomEvent(String asEvent, Var[] akArgs = None) native"),
            TestHosts.Stub("Form", "ScriptObject"),
            TestHosts.Stub("ObjectReference", "Form"),
            new ScriptSpec("Emitter",
                "Scriptname Emitter extends ScriptObject\n" +
                "CustomEvent Tick\n" +
                "Function Fire(Int aiValue, ObjectReference akPayload)\n" +
                "  Var[] args = new Var[2]\n" +
                "  args[0] = aiValue\n" +
                "  args[1] = akPayload\n" +
                "  SendCustomEvent(\"emitter_Tick\", args)\n" +
                "EndFunction\n" +
                "Function FireBare()\n" +
                "  SendCustomEvent(\"emitter_Tick\")\n" +
                "EndFunction\n"),
            new ScriptSpec("Listener",
                "Scriptname Listener extends ScriptObject\n" +
                "ScriptObject Property Sender Auto\n" +
                "Int Property Id Auto\n" +
                "Function Record(Int aiWho, Var[] akArgs) global native\n" +
                "Event OnInit()\n" +
                "  RegisterForCustomEvent(Sender, \"emitter_Tick\")\n" +
                "EndEvent\n" +
                "Event Emitter.Tick(Emitter akSender, Var[] akArgs)\n" +
                "  Record(Id, akArgs)\n" +
                "EndEvent\n" +
                "Function Quit()\n" +
                "  UnregisterForCustomEvent(Sender, \"emitter_Tick\")\n" +
                "EndFunction\n")));

        host.RegisterNative(new NativeId("Listener", "Record"), arguments =>
        {
            var payload = arguments[1].Kind == PapyrusValueKind.Array
                ? string.Join(",", arguments[1].Elements!.Select(DescribeValue))
                : "none";
            heard.Add((arguments[0].Integer, payload));
            return PapyrusValue.None;
        });

        var legacy = new CustomEventSide();
        var service = new CustomEventSide();
        var services = Services(service.Registry);
        var adopted = enableBeforeBind ? HostEventServiceAdoption.Enable(host, services) : 0;
        Assert.Equal(3, new CustomEventNativeAdapters(host, gate, legacy.Registry).Bind().Bound);
        if (adopt) adopted = HostEventServiceAdoption.Enable(host, services);

        var owner = OwnerFor(ownerKind);
        var emitter = host.Attach("Emitter", owner: owner);
        var listener = host.Attach("Listener", new Dictionary<string, PapyrusValue>
        {
            ["Sender"] = PapyrusValue.FromObject(emitter),
            ["Id"] = PapyrusValue.FromInt(7),
        });
        Assert.True(host.Initialize(emitter).Completed, emitter.Failure);
        Assert.True(host.Initialize(listener).Completed, listener.Failure);

        if (unregisterFirst) Assert.True(host.RunEvent(listener, "Quit").Completed, listener.Failure);

        var payloadRef = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, 9)) { ScriptType = "ObjectReference" });
        var result = sendArgs
            ? host.RunEvent(emitter, "Fire", PapyrusValue.FromInt(42), payloadRef)
            : host.RunEvent(emitter, "FireBare");

        var ran = adopt ? service.Registry : legacy.Registry;
        var idle = adopt ? legacy.Registry : service.Registry;
        var drained = ran.Drain(host);
        return new CustomEventRun(
            result.Completed,
            adopted,
            drained,
            heard.ToArray(),
            ran.Receivers.Count,
            idle.Receivers.Count,
            ran.Delivered,
            idle.Delivered);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void CustomEventRoundTripMatchesLegacyAcrossAllOwnerKinds(int ownerKind)
    {
        var generated = RunCustomEventRoundTrip(adopt: true, ownerKind, sendArgs: true, unregisterFirst: false);
        var legacy = RunCustomEventRoundTrip(adopt: false, ownerKind, sendArgs: true, unregisterFirst: false);

        Assert.Equal(3, generated.Adopted);
        Assert.True(generated.Completed);
        Assert.Equal(1, generated.Drained);
        Assert.Equal(0, generated.IdleReceivers);
        Assert.Equal(0, generated.IdleDelivered);
        Assert.Equal((legacy.Completed, legacy.Drained, legacy.RanReceivers, legacy.RanDelivered),
            (generated.Completed, generated.Drained, generated.RanReceivers, generated.RanDelivered));
        Assert.Equal(legacy.Heard, generated.Heard);
    }

    [Fact]
    public void CustomEventBareSendAndUnregisterMatchLegacy()
    {
        var generatedBare = RunCustomEventRoundTrip(adopt: true, ownerKind: 2, sendArgs: false, unregisterFirst: false);
        var legacyBare = RunCustomEventRoundTrip(adopt: false, ownerKind: 2, sendArgs: false, unregisterFirst: false);

        Assert.Equal(legacyBare.Heard, generatedBare.Heard);
        Assert.Equal(new[] { (7L, "none") }, generatedBare.Heard);

        var generatedQuit = RunCustomEventRoundTrip(adopt: true, ownerKind: 3, sendArgs: true, unregisterFirst: true);
        var legacyQuit = RunCustomEventRoundTrip(adopt: false, ownerKind: 3, sendArgs: true, unregisterFirst: true);

        Assert.Empty(generatedQuit.Heard);
        Assert.Equal(0, generatedQuit.RanReceivers);
        Assert.Equal((legacyQuit.Drained, legacyQuit.RanReceivers, legacyQuit.RanDelivered),
            (generatedQuit.Drained, generatedQuit.RanReceivers, generatedQuit.RanDelivered));
    }

    private (bool Completed, string Failure, int Adopted) RunCustomEventError(bool adopt, int mode)
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "Function RegisterForCustomEvent(ScriptObject akSender, String asEventName) native",
                "Function UnregisterForCustomEvent(ScriptObject akSender, String asEventName) native",
                "Function SendCustomEvent(String asEvent, Var[] akArgs = None) native"),
            new ScriptSpec("Bad",
                "Scriptname Bad extends ScriptObject\n" +
                "Function EmptyEvent(ScriptObject akSender)\n" +
                "  RegisterForCustomEvent(akSender, \"\")\n" +
                "EndFunction\n" +
                "Function BadSender(ScriptObject akSender)\n" +
                "  RegisterForCustomEvent(akSender, \"evt\")\n" +
                "EndFunction\n" +
                "Function EmptySend()\n" +
                "  SendCustomEvent(\"\")\n" +
                "EndFunction\n" +
                "Function GoodSend()\n" +
                "  SendCustomEvent(\"evt\")\n" +
                "EndFunction\n")));

        var legacy = new CustomEventRegistry();
        var service = new CustomEventRegistry();
        var services = Services(service);
        Assert.Equal(3, new CustomEventNativeAdapters(host, gate, legacy).Bind().Bound);
        var adopted = adopt ? HostEventServiceAdoption.Enable(host, services) : 0;

        var instance = host.Attach("Bad", owner: mode == 3 ? null : PapyrusOwnerId.ForForm(QuestKey));
        Assert.True(host.Initialize(instance).Completed);
        var unowned = host.Attach("Bad");
        Assert.True(host.Initialize(unowned).Completed);

        if (mode == 4)
        {
            var target = adopt ? service : legacy;
            var owner = PapyrusValue.FromObject(new EngineObjectReference(QuestKey));
            for (var i = 0; i < CustomEventRegistry.Capacity; i++)
                Assert.True(target.SendCustom(owner, "fill", PapyrusValue.None));
        }

        var result = mode switch
        {
            0 => host.RunEvent(instance, "EmptyEvent", PapyrusValue.FromObject(instance)),
            1 => host.RunEvent(instance, "BadSender", PapyrusValue.FromObject(unowned)),
            2 => host.RunEvent(instance, "EmptySend"),
            3 => host.RunEvent(instance, "GoodSend"),
            _ => host.RunEvent(instance, "GoodSend"),
        };
        return (result.Completed, result.Completed ? "" : TestHosts.Describe(host, result), adopted);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void CustomEventErrorsMatchLegacy(int mode)
    {
        var generated = RunCustomEventError(adopt: true, mode);
        var legacy = RunCustomEventError(adopt: false, mode);

        Assert.Equal(3, generated.Adopted);
        Assert.False(generated.Completed);
        Assert.Equal(legacy.Completed, generated.Completed);
        Assert.Equal(legacy.Failure, generated.Failure);
    }

    private (bool Completed, bool RegisteredResult, int RanCount, int IdleCount, string[] Heard, int Adopted) RunRegisterAnimation(
        bool adopt, int senderKind, bool enableBeforeBind = false)
    {
        var heard = new List<string>();
        var gate = TestHosts.Gate((ReferenceAnimationNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "bool Function RegisterForAnimationEvent(ObjectReference akSender, string asEventName) native",
                "Function UnregisterForAnimationEvent(ObjectReference akSender, string asEventName) native"),
            TestHosts.Stub("ObjectReference", "ScriptObject"),
            TestHosts.Stub("Probe", null,
                "Function Heard(ObjectReference akSource, string asEventName) global native",
                "Function Result(bool abOk) global native"),
            new ScriptSpec("Listener",
                "Scriptname Listener extends ObjectReference\n" +
                "Function Listen(ObjectReference akSender)\n" +
                "  Probe.Result(RegisterForAnimationEvent(akSender, \"Latch\"))\n" +
                "EndFunction\n" +
                "Event OnAnimationEvent(ObjectReference akSource, string asEventName)\n" +
                "  Probe.Heard(akSource, asEventName)\n" +
                "EndEvent\n")));

        var results = new List<bool>();
        host.RegisterNative(new NativeId("Probe", "Result"), arguments => { results.Add(arguments[0].Flag); return PapyrusValue.None; });
        host.RegisterNative(new NativeId("Probe", "Heard"), arguments =>
        {
            heard.Add($"{DescribeValue(arguments[0])}|{arguments[1].Text}");
            return PapyrusValue.None;
        });

        var legacy = new ReferenceAnimations(new NoClips());
        var service = new ReferenceAnimations(new NoClips());
        var quests = new QuestSceneService();
        if (senderKind == 3) Assert.True(quests.ForceAliasToReference(QuestKey, "1", RefOne));
        var services = Services(new CustomEventRegistry(), service, quests);
        var adopted = enableBeforeBind ? HostEventServiceAdoption.Enable(host, services) : 0;
        Assert.Equal(2, new ReferenceAnimationEventNativeAdapters(host, gate, legacy,
            (quest, alias) => quests.ResolveAlias(quest, alias.ToString(CultureInfo.InvariantCulture))).Bind().Bound);
        if (adopt) adopted = HostEventServiceAdoption.Enable(host, services);

        var listener = host.Attach("Listener", owner: PapyrusOwnerId.ForPlacedReference(BaseActor, RefOne));
        Assert.True(host.Initialize(listener).Completed, listener.Failure);

        var sender = senderKind switch
        {
            0 => PapyrusValue.FromObject(new EngineObjectReference(RefOne)),
            1 => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference(BaseActor, RefOne))),
            2 => PapyrusValue.FromObject(new EngineObjectReference("player")),
            3 => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, 1))),
            4 => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, 2))),
            5 => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(BaseActor))),
            _ => PapyrusValue.None,
        };

        var result = host.RunEvent(listener, "Listen", sender);
        var ran = adopt ? service : legacy;
        var idle = adopt ? legacy : service;
        if (result.Completed)
        {
            var postedKey = senderKind == 2 ? SceneRuntime.PlayerRefKey : RefOne;
            Assert.True(ran.Post(postedKey, "Open", "Latch"));
            Assert.Equal(1, ran.Deliver(host, 0));
        }

        return (result.Completed, results.Count > 0 && results[0], ran.Registered, idle.Registered, heard.ToArray(), adopted);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    public void RegisterForAnimationEventMatchesLegacy(int senderKind, bool completes)
    {
        var generated = RunRegisterAnimation(adopt: true, senderKind);
        var legacy = RunRegisterAnimation(adopt: false, senderKind);

        Assert.Equal(1, generated.Adopted);
        Assert.Equal(completes, generated.Completed);
        Assert.Equal(0, generated.IdleCount);
        Assert.Equal((legacy.Completed, legacy.RegisteredResult, legacy.RanCount),
            (generated.Completed, generated.RegisteredResult, generated.RanCount));
        Assert.Equal(legacy.Heard, generated.Heard);
    }

    private (bool Completed, string Failure, string? RanKeyword, string[] RanArgs, string? IdleKeyword, int Adopted) RunSendStoryEvent(
        bool adopt, int receiverKind, bool badArgs = false, bool enableBeforeBind = false)
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("FormList"),
            TestHosts.Stub("Location", "Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Keyword", "Form",
                "Function SendStoryEvent(Location akLoc, ObjectReference akRef1, ObjectReference akRef2, Int aiValue1, Int aiValue2) native"),
            new ScriptSpec("StorySender",
                "Scriptname StorySender extends ObjectReference\n" +
                "Keyword Property Kw Auto\n" +
                "Location Property Loc Auto\n" +
                "ObjectReference Property Ref1 Auto\n" +
                "ObjectReference Property Ref2 Auto\n" +
                "Function Fire()\n" +
                "  Kw.SendStoryEvent(Loc, Ref1, Ref2, 17, -3)\n" +
                "EndFunction\n")));

        string? legacyKeyword = null;
        string[] legacyArgs = Array.Empty<string>();
        string? serviceKeyword = null;
        string[] serviceArgs = Array.Empty<string>();

        var services = Services(new CustomEventRegistry(), dispatchStoryEvent: (keyword, values) =>
        {
            serviceKeyword = keyword;
            serviceArgs = values.Select(DescribeValue).ToArray();
        });
        var adopted = enableBeforeBind ? HostEventServiceAdoption.Enable(host, services) : 0;
        Assert.Equal(5, new KeywordNativeAdapters(host, gate, new KeywordOverlay(), _ => null,
            dispatchStoryEvent: (keyword, values) =>
            {
                legacyKeyword = keyword;
                legacyArgs = values.Select(DescribeValue).ToArray();
            }).Bind().Bound);
        if (adopt) adopted = HostEventServiceAdoption.Enable(host, services);

        var keywordRef = receiverKind switch
        {
            0 => PapyrusValue.FromObject(new EngineObjectReference(KeywordKey) { ScriptType = "Keyword" }),
            1 => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(KeywordKey)) { ScriptType = "Keyword" }),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, 3)) { ScriptType = "Keyword" }),
        };
        var ref1 = badArgs
            ? PapyrusValue.FromObject(host.Attach("StorySender"))
            : PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference(BaseActor, RefOne)) { ScriptType = "ObjectReference" });
        var ref2 = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, 5)) { ScriptType = "ObjectReference" });

        var sender = host.Attach("StorySender", new Dictionary<string, PapyrusValue>
        {
            ["Kw"] = keywordRef,
            ["Loc"] = PapyrusValue.FromObject(new EngineObjectReference(LocationKey) { ScriptType = "Location" }),
            ["Ref1"] = ref1,
            ["Ref2"] = ref2,
        });
        Assert.True(host.Initialize(sender).Completed, sender.Failure);
        var result = host.RunEvent(sender, "Fire");
        var failure = result.Completed ? "" : TestHosts.Describe(host, result);
        return adopt
            ? (result.Completed, failure, serviceKeyword, serviceArgs, legacyKeyword, adopted)
            : (result.Completed, failure, legacyKeyword, legacyArgs, serviceKeyword, adopted);
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1, false, true)]
    [InlineData(2, false, false)]
    [InlineData(0, true, false)]
    public void SendStoryEventMatchesLegacy(int receiverKind, bool badArgs, bool completes)
    {
        var generated = RunSendStoryEvent(adopt: true, receiverKind, badArgs);
        var legacy = RunSendStoryEvent(adopt: false, receiverKind, badArgs);

        Assert.Equal(1, generated.Adopted);
        Assert.Equal(completes, generated.Completed);
        Assert.Null(generated.IdleKeyword);
        Assert.Equal(legacy.Completed, generated.Completed);
        Assert.Equal(legacy.RanKeyword, generated.RanKeyword);
        Assert.Equal(legacy.RanArgs, generated.RanArgs);
        if (!completes) Assert.Equal(legacy.Failure, generated.Failure);
    }

    [Fact]
    public void EnablingBeforeLegacyBindAdoptsNothing()
    {
        var custom = RunCustomEventRoundTrip(adopt: false, ownerKind: 0, sendArgs: true, unregisterFirst: false, enableBeforeBind: true);
        var anim = RunRegisterAnimation(adopt: false, senderKind: 0, enableBeforeBind: true);
        var story = RunSendStoryEvent(adopt: false, receiverKind: 0, enableBeforeBind: true);

        Assert.Equal(0, custom.Adopted);
        Assert.Equal(0, anim.Adopted);
        Assert.Equal(0, story.Adopted);
    }

    [Fact]
    public void MissingScriptHostStateRefusesNewWave5cMembers()
    {
        IScriptHostStateService missing = MissingScriptHostState.Instance;

        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => missing.SendCustomEvent(new object(), "evt", EngineValue.None)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => missing.RegisterAnimationEvent(new object(), EngineRefHandle.Empty, RefOne, "Latch")).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => missing.SendStoryEvent(KeywordKey, Array.Empty<EngineValue>())).Reason);
    }

    private static string DescribeValue(PapyrusValue value) => value.Kind switch
    {
        PapyrusValueKind.None => "none",
        PapyrusValueKind.Int => value.Integer.ToString(CultureInfo.InvariantCulture),
        PapyrusValueKind.Object when value.Reference is EngineObjectReference reference => $"{reference.Identity}|{reference.Owner?.Key}|{reference.ScriptType}",
        _ => value.Kind.ToString(),
    };
}
}

namespace OpenCw.Papyrus.Tests
{

using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class ScriptEventAdoptionPortTests : HostFixture
{
    private const string Bare = "000014:Fallout4.esm";
    private const string ItemBase = "000600:Fallout4.esm";
    private const string PlacedRef = "000124:Test.esm";
    private const string Loose = "Mark";
    private const string Remote = "RemoteEvent";
    private const string Hit = "HitEvent";
    private const string Magic = "MagicEffectApplyEvent";
    private const string Radiation = "RadiationDamageEvent";

    private static readonly PapyrusOwnerId Placed = PapyrusOwnerId.ForPlacedReference("000500:Fallout4.esm", PlacedRef);
    private static readonly PapyrusOwnerId Member = PapyrusOwnerId.ForQuestAlias("000123:Test.esm", 1);
    private static readonly PapyrusOwnerId Item = PapyrusOwnerId.ForForm(ItemBase);

    private static readonly (string Kind, string Filter)[] AfterRun =
    {
        (Remote, $"{Member.Key}|OnDeath"),
        (Remote, $"{Loose}|OnTick"),
        (Remote, $"{Bare}|OnOpen"),
        (Hit, $"{Placed.Key}|{Member.Key}"),
        (Hit, $"{Bare}|none"),
        (Magic, $"{Placed.Key}|false"),
        (Magic, $"{Bare}|true"),
        (Radiation, Loose),
        (Radiation, Item.Key),
        (ScriptEventNativeAdapters.DistanceLessKind, $"{Placed.Key}|{Member.Key}|150"),
        (ScriptEventNativeAdapters.DistanceLessKind, $"{Bare}|{Loose}|20.5"),
        (ScriptEventNativeAdapters.DistanceGreaterKind, $"{Placed.Key}|{Member.Key}|300"),
        (ScriptEventNativeAdapters.InventoryFilterKind, ItemBase),
        (ScriptEventNativeAdapters.InventoryFilterKind, PlacedRef),
        (ScriptEventNativeAdapters.InventoryFilterKind, Member.Key),
        (ScriptEventNativeAdapters.InventoryFilterKind, Loose),
        (ScriptEventNativeAdapters.InventoryFilterKind, Bare),
    };

    private static readonly (string Kind, string Filter)[] AfterUndo =
    {
        (Remote, $"{Loose}|OnTick"),
        (Remote, $"{Bare}|OnOpen"),
        (Hit, $"{Placed.Key}|{Member.Key}"),
        (Magic, $"{Bare}|true"),
        (Radiation, Item.Key),
        (ScriptEventNativeAdapters.DistanceLessKind, $"{Bare}|{Loose}|20.5"),
        (ScriptEventNativeAdapters.InventoryFilterKind, ItemBase),
        (ScriptEventNativeAdapters.InventoryFilterKind, Loose),
        (ScriptEventNativeAdapters.InventoryFilterKind, Bare),
    };

    private sealed class Rig(RadicleScriptHost host, EvidenceGate gate)
    {
        public RadicleScriptHost Host { get; } = host;
        public EventRegistrations Legacy { get; } = new();
        public EventRegistrations Service { get; } = new();

        public EngineServicesContainer Services()
        {
            var world = new WorldQueryService();
            return new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
                new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
                new AudioVisualService(), new UiMenuService())
            {
                ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(ScriptTimers.GameTimeHandlerName), Service, new CustomEventRegistry(),
                    () => null, () => null, () => null, () => null, () => null),
            };
        }

        public void BindLegacy()
        {
            new EventRegistrationNativeAdapters(Host, gate, Legacy).Bind();
            new ScriptEventNativeAdapters(Host, gate, Legacy).Bind();
        }

        private Dictionary<string, PapyrusValue>? _marks;

        private Dictionary<string, PapyrusValue> Marks()
        {
            var placed = Host.Attach(Loose, owner: Placed);
            var member = Host.Attach(Loose, owner: Member);
            var item = Host.Attach(Loose, owner: Item);
            var loose = Host.Attach(Loose);
            foreach (var mark in new[] { placed, member, item, loose }) Assert.True(Host.Initialize(mark).Completed, mark.Failure);
            return new Dictionary<string, PapyrusValue>
            {
                ["Bare"] = PapyrusValue.FromObject(new EngineObjectReference(Bare)),
                ["Placed"] = PapyrusValue.FromObject(placed),
                ["Member"] = PapyrusValue.FromObject(member),
                ["Item"] = PapyrusValue.FromObject(item),
                ["Loose"] = PapyrusValue.FromObject(loose),
            };
        }

        public ScriptInstance Attach()
        {
            var instance = Host.Attach("EventPortUser", _marks ??= Marks());
            Assert.True(Host.Initialize(instance).Completed, instance.Failure);
            return instance;
        }

        public void Run(ScriptInstance instance, string function)
        {
            var result = Host.RunEvent(instance, function);
            Assert.True(result.Completed, TestHosts.Describe(Host, result));
        }
    }

    private static (string Kind, string Filter)[] Kept(EventRegistrations registrations, ScriptInstance owner) =>
        registrations.All.Where(entry => ReferenceEquals(entry.Receiver, owner)).Select(entry => (entry.Kind, entry.Filter)).ToArray();

    private Rig NewRig()
    {
        var gate = TestHosts.Gate((EventRegistrationNativeAdapters.SystemKey, "APPROXIMATED"));
        var scriptObject = TestHosts.Stub("ScriptObject", null,
            "Bool Function RegisterForRemoteEvent(ScriptObject akSender, String asEventName) native",
            "Function UnregisterForRemoteEvent(ScriptObject akSender, String asEventName) native",
            "Function RegisterForHitEvent(ScriptObject akTarget, ScriptObject akAggressor) native",
            "Function UnregisterForHitEvent(ScriptObject akTarget, ScriptObject akAggressor) native",
            "Function RegisterForMagicEffectApplyEvent(ScriptObject akTarget, Bool abMatch) native",
            "Function UnregisterForMagicEffectApplyEvent(ScriptObject akTarget, Bool abMatch) native",
            "Function RegisterForRadiationDamageEvent(ScriptObject akTarget) native",
            "Function UnregisterForRadiationDamageEvent(ScriptObject akTarget) native",
            "Function RegisterForDistanceLessThanEvent(ScriptObject akObj1, ScriptObject akObj2, Float afDistance) native",
            "Function RegisterForDistanceGreaterThanEvent(ScriptObject akObj1, ScriptObject akObj2, Float afDistance) native",
            "Function UnregisterForDistanceEvents(ScriptObject akObj1, ScriptObject akObj2) native",
            "Function AddInventoryEventFilter(Form akFilter) native",
            "Function RemoveInventoryEventFilter(Form akFilter) native");
        var user = new ScriptSpec("EventPortUser", "Scriptname EventPortUser extends ScriptObject\n" +
            "Form Property Bare Auto\nForm Property Placed Auto\nForm Property Member Auto\nForm Property Item Auto\nForm Property Loose Auto\n" +
            "Bool Property Answer Auto\n" +
            "Function Run()\n" +
            "  Answer = RegisterForRemoteEvent(Member, \"OnDeath\")\n" +
            "  RegisterForRemoteEvent(Loose, \"OnTick\")\n" +
            "  RegisterForRemoteEvent(Bare, \"OnOpen\")\n" +
            "  RegisterForHitEvent(Placed, Member)\n" +
            "  RegisterForHitEvent(Bare, None)\n" +
            "  RegisterForMagicEffectApplyEvent(Placed, false)\n" +
            "  RegisterForMagicEffectApplyEvent(Bare, true)\n" +
            "  RegisterForRadiationDamageEvent(Loose)\n" +
            "  RegisterForRadiationDamageEvent(Item)\n" +
            "  RegisterForDistanceLessThanEvent(Placed, Member, 150.0)\n" +
            "  RegisterForDistanceLessThanEvent(Bare, Loose, 20.5)\n" +
            "  RegisterForDistanceGreaterThanEvent(Placed, Member, 300.0)\n" +
            "  AddInventoryEventFilter(Item)\n" +
            "  AddInventoryEventFilter(Placed)\n" +
            "  AddInventoryEventFilter(Member)\n" +
            "  AddInventoryEventFilter(Loose)\n" +
            "  AddInventoryEventFilter(Bare)\n" +
            "  AddInventoryEventFilter(Item)\n" +
            "EndFunction\n" +
            "Function Undo()\n" +
            "  UnregisterForRemoteEvent(Member, \"OnDeath\")\n" +
            "  UnregisterForHitEvent(Bare, None)\n" +
            "  UnregisterForMagicEffectApplyEvent(Placed, false)\n" +
            "  UnregisterForRadiationDamageEvent(Loose)\n" +
            "  UnregisterForDistanceEvents(Placed, Member)\n" +
            "  RemoveInventoryEventFilter(Placed)\n" +
            "  RemoveInventoryEventFilter(Member)\n" +
            "EndFunction\n");
        return new Rig((RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, scriptObject, TestHosts.Stub("Form", "ScriptObject"), TestHosts.Stub(Loose, "Form"), user)), gate);
    }

    private static void AssertRunAndUndo(Rig rig, EventRegistrations used, EventRegistrations untouched)
    {
        var bystander = rig.Attach();
        var caller = rig.Attach();

        rig.Run(caller, "Run");

        Assert.Equal(AfterRun, Kept(used, caller));
        Assert.True(rig.Host.TryReadScalarProperty(caller, "Answer", out var answer));
        Assert.Equal(true, answer);

        rig.Run(caller, "Undo");

        Assert.Equal(AfterUndo, Kept(used, caller));
        Assert.Empty(Kept(used, bystander));
        Assert.Equal(0, untouched.Count);
    }

    [Fact]
    public void AdoptedNativesWriteTheSameFiltersIntoTheServiceTable()
    {
        var rig = NewRig();
        rig.BindLegacy();
        Assert.Equal(ScriptEventServiceNativeAdapters.Adopted.Count, ScriptEventServiceAdoption.Enable(rig.Host, rig.Services()));

        AssertRunAndUndo(rig, rig.Service, rig.Legacy);
    }

    [Fact]
    public void TheLegacyBodiesGiveTheSameFiltersWithoutAdoption()
    {
        var rig = NewRig();
        rig.BindLegacy();

        AssertRunAndUndo(rig, rig.Legacy, rig.Service);
    }

    [Fact]
    public void EnableRegistersAllAdoptedNativesDirectlyWithoutLegacyBinders()
    {
        var rig = NewRig();
        Assert.Equal(ScriptEventServiceNativeAdapters.Adopted.Count, ScriptEventServiceAdoption.Enable(rig.Host, rig.Services()));

        AssertRunAndUndo(rig, rig.Service, rig.Legacy);
    }

    [Fact]
    public void AnAdapterKeepsTheLegacyRefusalsForAMissingScriptAndAWrongArgumentCount()
    {
        var rig = NewRig();
        rig.BindLegacy();
        var services = rig.Services();
        var state = services.ScriptHostState;
        var none = new PapyrusNativeContext(EngineValue.None, services);
        var script = none with { ScriptInstanceContext = rig.Attach() };
        var one = new[] { EngineValue.FromReference(new EngineRefHandle(Bare)) };
        var empty = System.Array.Empty<EngineValue>();

        Assert.Equal("an event registration needs an attached script as receiver",
            Assert.Throws<InvalidOperationException>(() => ScriptEventServiceNativeAdapters.RegisterForHitEvent(none, state, one)).Message);
        Assert.Equal("UnregisterForDistanceEvents takes two object arguments",
            Assert.Throws<InvalidOperationException>(() => ScriptEventServiceNativeAdapters.UnregisterForDistanceEvents(script, state, one)).Message);
        Assert.Equal("AddInventoryEventFilter takes one form argument",
            Assert.Throws<InvalidOperationException>(() => ScriptEventServiceNativeAdapters.AddInventoryEventFilter(script, state, empty)).Message);
        Assert.Equal("RemoveInventoryEventFilter takes one form argument",
            Assert.Throws<InvalidOperationException>(() => ScriptEventServiceNativeAdapters.RemoveInventoryEventFilter(script, state, empty)).Message);
        Assert.Equal(0, rig.Service.Count);
    }
}
}
