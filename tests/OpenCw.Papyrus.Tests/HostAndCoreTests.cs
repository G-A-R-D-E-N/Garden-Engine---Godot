namespace OpenCw.Papyrus.Tests
{
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class CoreAdoptionPortTests : HostFixture
{
    private const string Modifier = "000100:Fallout4.esm";
    private const string Other = "000200:Fallout4.esm";

    private sealed class RecordingSink : IAudioVisualService
    {
        public readonly List<(string Operation, string? Key, double Value)> Calls = new();

        public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null) => AudioPlayHandle.Invalid;

        public bool StopSound(AudioPlayHandle handle)
        {
            Calls.Add(("stop", null, handle.InstanceId));
            return false;
        }

        public bool SetMusicTypeActive(string musicTypeKey, bool active) => true;
        public bool SetRadioStationActive(string radioRefKey, bool active) => true;
        public bool IsRadioStationActive(string radioRefKey) => false;

        public bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0)
        {
            Calls.Add(("apply", imodKey, strength));
            return true;
        }

        public bool CrossFadeImageSpaceModifier(string imodKey, double fadeSeconds)
        {
            Calls.Add(("cross", imodKey, fadeSeconds));
            return true;
        }

        public bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0) => true;

        public bool RemoveImageSpaceModifier(string imodKey)
        {
            Calls.Add(("remove", imodKey, 0.0));
            return true;
        }

        public bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0)
        {
            Calls.Add(("removecross", null, fadeSeconds));
            return true;
        }

        public bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF) => true;
    }

    private static EngineServicesContainer Services(InputLayerService layers, AudioVisualService audioVisual)
    {
        var world = new WorldQueryService();
        return new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), layers, new InventoryService(), new QuestSceneService(),
            audioVisual, new UiMenuService());
    }

    [Fact]
    public void LayerNativesOnTheGeneratedPathTolerateAMissingLayerLikeTheLegacyBodies()
    {
        var input = TestHosts.Stub("InputEnableLayer", null,
            "InputEnableLayer Function Create() global native",
            "Function EnableMovement(Bool enabled = true) native",
            "Function EnableCamSwitch(Bool enabled = true) native",
            "Function Reset() native",
            "Function Delete() native");
        var user = new ScriptSpec("LayerPortUser", "Scriptname LayerPortUser\n" +
            "Event OnInit()\n  InputEnableLayer layer = InputEnableLayer.Create()\n  layer.EnableMovement(false)\n" +
            "  layer.Delete()\n  layer.Delete()\n  layer.Reset()\n  layer.EnableCamSwitch()\n  layer.EnableMovement()\n" +
            "  layer.EnableCamSwitch(false)\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), input, user));
        var legacy = 0;
        var create = new NativeId("InputEnableLayer", "Create");
        var natives = new[]
        {
            new NativeId("InputEnableLayer", "EnableMovement"), new NativeId("InputEnableLayer", "EnableCamSwitch"),
            new NativeId("InputEnableLayer", "Reset"), new NativeId("InputEnableLayer", "Delete"),
        };
        host.TryRegisterNative(create, _ => { legacy++; return PapyrusValue.None; });
        foreach (var native in natives)
            host.TryRegisterNative(native, (_, _) => { legacy++; return PapyrusValue.None; }, NativeTargetKind.EngineObject);
        var layers = new InputLayerService();
        var services = Services(layers, new AudioVisualService());
        host.EnableGeneratedDispatch(services, natives);
        host.EnableGeneratedDispatch(services, [create]);

        var instance = host.Attach("LayerPortUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Assert.Equal(0, legacy);
        Assert.True(layers.IsControlEnabled(InputLayerFlags.Movement));
        Assert.False(layers.IsControlEnabled(InputLayerFlags.CamSwitch));
        Assert.True(layers.SetLayerFlags(1, InputLayerFlags.None));
        Assert.Equal(2, layers.CreateLayer(InputLayerFlags.None, "test"));
    }

    [Fact]
    public void DisablingAControlOnAMissingLayerCreatesItAndEnablingDoesNot()
    {
        var layers = new InputLayerService();
        CoreServiceNativeAdapters.EnableMovement(layers, new EngineRefHandle("InputEnableLayer:9"), true);
        Assert.False(layers.SetLayerFlags(9, InputLayerFlags.None));

        CoreServiceNativeAdapters.EnableMovement(layers, new EngineRefHandle("InputEnableLayer:9"), false);
        Assert.False(layers.IsControlEnabled(InputLayerFlags.Movement));
        Assert.True(layers.IsControlEnabled(InputLayerFlags.CamSwitch));
        Assert.Equal(10, layers.CreateLayer(InputLayerFlags.None, "test"));

        CoreServiceNativeAdapters.ResetLayer(layers, new EngineRefHandle("InputEnableLayer:9"));
        Assert.True(layers.IsControlEnabled(InputLayerFlags.Movement));
        CoreServiceNativeAdapters.DeleteLayer(layers, new EngineRefHandle("InputEnableLayer:9"));
        CoreServiceNativeAdapters.DeleteLayer(layers, new EngineRefHandle("InputEnableLayer:9"));
        CoreServiceNativeAdapters.ResetLayer(layers, new EngineRefHandle("InputEnableLayer:9"));
        Assert.False(layers.SetLayerFlags(9, InputLayerFlags.None));
    }

    [Fact]
    public void ImageSpaceAndSoundNativesOnTheGeneratedPathAcceptWhatTheLegacyBodiesAccept()
    {
        var imod = TestHosts.Stub("ImageSpaceModifier", null,
            "Function Apply(Float afStrength = 1.0) native",
            "Function ApplyCrossFade(Float afFadeDuration = 1.0) native",
            "Function PopTo(ImageSpaceModifier akNewModifier, Float afStrength = 1.0) native",
            "Function RemoveCrossFade(Float afFadeDuration = 1.0) native global");
        var sound = TestHosts.Stub("Sound", null, "Function StopInstance(Int aiPlaybackInstance) native global");
        var user = new ScriptSpec("AvPortUser", "Scriptname AvPortUser\n" +
            "ImageSpaceModifier Property Imod Auto\nImageSpaceModifier Property Target Auto\nFloat Property Negative Auto\n" +
            "Event OnInit()\n  Imod.Apply(Negative)\n  Imod.ApplyCrossFade(0.0)\n  Imod.PopTo(Target, 0.5)\n  Imod.PopTo(None)\n" +
            "  ImageSpaceModifier.RemoveCrossFade(Negative)\n  Sound.StopInstance(0)\n  Sound.StopInstance(7)\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), imod, sound, user));
        var legacy = 0;
        var members = new[]
        {
            new NativeId("ImageSpaceModifier", "Apply"), new NativeId("ImageSpaceModifier", "ApplyCrossFade"),
            new NativeId("ImageSpaceModifier", "PopTo"),
        };
        var globals = new[] { new NativeId("ImageSpaceModifier", "RemoveCrossFade"), new NativeId("Sound", "StopInstance") };
        foreach (var native in members)
            host.TryRegisterNative(native, (_, _) => { legacy++; return PapyrusValue.None; }, NativeTargetKind.EngineObject);
        foreach (var native in globals)
            host.TryRegisterNative(native, (_, _) => { legacy++; return PapyrusValue.None; }, NativeTargetKind.Static);
        var sink = new RecordingSink();
        var services = Services(new InputLayerService(), new AudioVisualService(sink));
        host.EnableGeneratedDispatch(services, members);
        host.EnableGeneratedDispatch(services, globals);

        var instance = host.Attach("AvPortUser", new Dictionary<string, PapyrusValue>
        {
            ["Imod"] = PapyrusValue.FromObject(new EngineObjectReference(Modifier)),
            ["Target"] = PapyrusValue.FromObject(new EngineObjectReference(Other)),
            ["Negative"] = PapyrusValue.FromFloat(-2.0),
        });
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Assert.Equal(0, legacy);
        Assert.Equal(new (string, string?, double)[]
        {
            ("apply", Modifier, 0.0), ("cross", Modifier, 0.0), ("remove", Modifier, 0.0), ("apply", Other, 0.5),
            ("remove", Modifier, 0.0), ("removecross", null, 0.0), ("stop", null, 7.0),
        }, sink.Calls);
    }

    private sealed class DecliningFadeSink : IAudioVisualService
    {
        public int FadeCalls;
        public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null) => AudioPlayHandle.Invalid;
        public bool StopSound(AudioPlayHandle handle) => false;
        public bool SetMusicTypeActive(string musicTypeKey, bool active) => false;
        public bool SetRadioStationActive(string radioRefKey, bool active) => false;
        public bool IsRadioStationActive(string radioRefKey) => false;
        public bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0) => false;
        public bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0) => false;
        public bool RemoveImageSpaceModifier(string imodKey) => false;
        public bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0) => false;
        public bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF) => false;
        public bool TriggerScreenFade(bool fadeOut, bool blackFade, double delaySeconds, double durationSeconds, bool stayFaded)
        {
            FadeCalls++;
            return false;
        }
    }

    [Fact]
    public void AdoptedSoundPlayMusicTypeAndFadeOutGameMatchLegacyToleranceAndRefusal()
    {
        var sound = TestHosts.Stub("Sound", null, "Int Function Play(ObjectReference akSource) native");
        var music = TestHosts.Stub("MusicType", null, "Function Add() native", "Function Remove() native");
        var game = TestHosts.Stub("Game", null,
            "Function FadeOutGame(Bool abFadingOut = true, Bool abBlackFade = true, Float afSecsBeforeFade = 0.0, Float afFadeDuration = 1.0, Bool abStayFaded = false) native global");
        var reference = TestHosts.Stub("ObjectReference", null);
        var user = new ScriptSpec("CoreWave2cUser", "Scriptname CoreWave2cUser\n" +
            "Sound Property Snd Auto\nObjectReference Property Src Auto\nMusicType Property Mus Auto\n" +
            "Int Property WithSource Auto\nInt Property WithoutSource Auto\n" +
            "Event OnInit()\n  WithSource = Snd.Play(Src)\n  WithoutSource = Snd.Play(None)\n" +
            "  Mus.Add()\n  Mus.Remove()\n  Game.FadeOutGame(true, false, 0.5, 1.5, true)\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), reference, sound, music, game, user));
        var legacy = 0;
        host.TryRegisterNative(new NativeId("Sound", "Play"), (_, _) => { legacy++; return PapyrusValue.FromInt(99); }, NativeTargetKind.EngineObject);
        host.TryRegisterNative(new NativeId("MusicType", "Add"), (_, _) => { legacy++; return PapyrusValue.None; }, NativeTargetKind.EngineObject);
        host.TryRegisterNative(new NativeId("MusicType", "Remove"), (_, _) => { legacy++; return PapyrusValue.None; }, NativeTargetKind.EngineObject);
        host.TryRegisterNative(new NativeId("Game", "FadeOutGame"), (_, _) => { legacy++; return PapyrusValue.None; }, NativeTargetKind.Static);
        var av = new AudioVisualService();
        CoreServiceAdoption.Enable(host, Services(new InputLayerService(), av));

        const string musicKey = "000300:Fallout4.esm";
        var instance = host.Attach("CoreWave2cUser", new Dictionary<string, PapyrusValue>
        {
            ["Snd"] = PapyrusValue.FromObject(new EngineObjectReference(Modifier)),
            ["Src"] = PapyrusValue.FromObject(new EngineObjectReference(Other)),
            ["Mus"] = PapyrusValue.FromObject(new EngineObjectReference(musicKey)),
        });
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Assert.Equal(0, legacy);
        Assert.True(host.TryReadScalarProperty(instance, "WithSource", out var withSource));
        Assert.Equal(1, withSource);
        Assert.True(host.TryReadScalarProperty(instance, "WithoutSource", out var withoutSource));
        Assert.Equal(2, withoutSource);
        Assert.False(av.IsMusicTypeActive(musicKey));
        Assert.Equal((true, false, 0.5, 1.5, true), av.LastScreenFadePlan);

        var declining = new DecliningFadeSink();
        var decliningAv = new AudioVisualService(declining);
        Assert.True(EngineFormKey.TryParse(Modifier, out var modifierKey));
        Assert.Equal(0, CoreServiceNativeAdapters.PlaySound(decliningAv, modifierKey, EngineRefHandle.Empty));
        CoreServiceNativeAdapters.FadeGame(decliningAv, true, true, -1.0, -2.0, true);
        Assert.Equal(1, declining.FadeCalls);
        Assert.Throws<UnimplementedNativeException>(() => CoreServiceNativeAdapters.AddMusic(decliningAv, modifierKey));
        Assert.Throws<UnimplementedNativeException>(() => CoreServiceNativeAdapters.RemoveMusic(decliningAv, modifierKey));
    }
}
}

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
                Assert.True(target.Send(owner, "fill", PapyrusValue.None));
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
        Assert.Equal(6, new KeywordNativeAdapters(host, gate, new KeywordOverlay(), _ => null,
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

namespace OpenCw.Papyrus.Tests
{

using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class ScriptHostLatentAdoptionPortTests : HostFixture
{
    private const string QuestKey = "000201:Test.esm";
    private const string ActorKey = "000202:Test.esm";
    private const string OtherActorKey = "000203:Test.esm";
    private const string TopicKey = "000204:Test.esm";
    private const string KeywordKey = "000205:Test.esm";
    private const string LocationKey = "000206:Test.esm";
    private const string MessageKey = "000207:Test.esm";

    private sealed class AllClips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => new(animation, 1f, Array.Empty<AnimationKey>());
    }

    private sealed class RecordingSceneWorld : ISceneWorld
    {
        public List<string> Calls { get; } = new();
        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => Speak(context, topic, actor, false);
        public SpeechResult Speak(string context, string topic, string? actor, bool inPlayersHead)
        {
            Calls.Add($"say|{context}|{topic}|{actor}|{inPlayersHead}");
            return new SpeechResult(SpeechStatus.Spoken, 1.5, "ok");
        }
        public SpeechResult SpeakCustom(string context, string keyword, string? actor, bool inPlayersHead = false)
        {
            Calls.Add($"saycustom|{context}|{keyword}|{actor}|{inPlayersHead}");
            return new SpeechResult(SpeechStatus.Spoken, 2.0, "custom");
        }
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "");
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => false;
    }

    private sealed class RecordingStoryWaiter : IStoryEventWaiter
    {
        public List<(string Keyword, IReadOnlyList<PapyrusValue> Args, long Token)> Sent { get; } = new();
        public bool Accept { get; set; } = true;

        public bool TrySend(string keyword, IReadOnlyList<PapyrusValue> arguments, long token)
        {
            if (!Accept) return false;
            Sent.Add((keyword, arguments.ToArray(), token));
            return true;
        }
    }

    private sealed class Rig
    {
        public required RadicleScriptHost Host { get; init; }
        public required GameSession Session { get; init; }
        public required ScriptInstance Instance { get; init; }
        public required ChargenNativeAdapters Chargen { get; init; }
        public required ChargenHostContext ChargenContext { get; init; }
        public required LooksMenuNativeAdapters Looks { get; init; }
        public required ReferenceAnimations AnimationPlayback { get; init; }
        public required ReferenceAnimationNativeAdapters AnimationAdapters { get; init; }
        public required RecordingStoryWaiter StoryWaiter { get; init; }
        public required RecordingSceneWorld SceneWorld { get; init; }
        public required RecordingUiService UiService { get; init; }
        public required UiServices UiSeam { get; init; }
        public required List<string> Logs { get; init; }
        public required List<string> SceneLogs { get; init; }
        public required List<int> LooksModes { get; init; }
        public required List<Action> BinkCompleters { get; init; }
        public required List<Action<SpecialAllocationResult>> SpecialCompleters { get; init; }
        public required int AdoptedCount { get; init; }
    }

    private static PapyrusValue RefObj(string key, string script) =>
        PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = script });

    private static PapyrusValue FormObj(string key, string script) =>
        PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(key)) { ScriptType = script });

    private static PapyrusValue AliasObj(int alias, string script) =>
        PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, alias)) { ScriptType = script });

    private Rig Build(bool adopt, bool allowBink = true, bool acceptStory = true, bool loaded3D = false)
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Topic", "Form"),
            TestHosts.Stub("Keyword", "Form",
                "Bool Function SendStoryEventAndWait(Form akLoc = None, ObjectReference akRef1 = None, ObjectReference akRef2 = None, Int aiValue1 = 0, Int aiValue2 = 0) native"),
            TestHosts.Stub("Message", "Form", "Int Function Show(Float afArg1 = 0.0) native"),
            TestHosts.Stub("Debug", null,
                "Function Trace(String asTextToPrint, Int aiSeverity = 0) native global",
                "Function Notification(String asNotificationText) native global",
                "Function MessageBox(String asMessageBoxText) native global"),
            TestHosts.Stub("Utility", null, "Function Wait(Float afSeconds) native global"),
            TestHosts.Stub("Game", null,
                "Function SetInCharGen(Bool abDisableSaving, Bool abDisableWaiting, Bool abShowChargenMenu) native global",
                "Function SetCharGenHUDMode(Int aiMode) native global",
                "Function ShowSPECIALMenu(Bool abHideName = false, Int aiPoints = 0) native global",
                "Function ShowRaceMenu(ObjectReference akTarget = None, Int aiMode = 0) native global",
                "Function PlayBink(String asFileName, Bool abInterruptible = false, Bool abMuteAudio = true, Bool abMuteMusic = true, Bool abLetterbox = true, Bool abIsNewGameBink = false) native global"),
            TestHosts.Stub("ObjectReference", "Form",
                "Bool Function Is3DLoaded() native",
                "Bool Function WaitFor3DLoad() native",
                "Bool Function PlayAnimationAndWait(String asAnimation, String asEventName) native",
                "Function Say(Topic akTopic, Actor akActorToSpeakAs = None, Bool abSpeakInPlayersHead = false) native",
                "Function SayCustom(Keyword akKeyword, Actor akActorToSpeakAs = None, Bool abSpeakInPlayersHead = false) native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Function SetHasCharGenSkeleton(Bool abHas = true) native",
                "Bool Function ChangeAnimArchetype(Keyword akKeyword = None) native",
                "Function ChangeAnimFaceArchetype(Keyword akKeyword = None) native",
                "Bool Function ChangeAnimFlavor(Keyword akKeyword = None) native",
                "Function SnapIntoInteraction(ObjectReference akTarget = None) native",
                "Function SetOutfit(Form akOutfit, Bool abSleepOutfit = false) native"),
            TestHosts.Stub("Probe", null,
                "Actor Function FilledActor() global native",
                "Actor Function OtherActor() global native",
                "Actor Function UnfilledAlias() global native",
                "Topic Function SpeakTopic() global native",
                "Keyword Function SpeakKeyword() global native",
                "Form Function StoryLocation() global native",
                "Message Function PromptMessage() global native"),
            new ScriptSpec("Wave3deUser",
                "Scriptname Wave3deUser\n" +
                "Bool Property LoadedResult Auto\n" +
                "Bool Property Wait3DResult Auto\n" +
                "Bool Property AnimResult Auto\n" +
                "Bool Property StoryResult Auto\n" +
                "Int Property MessageResult Auto\n" +
                "Bool Property ArchResult Auto\n" +
                "Bool Property FlavorResult Auto\n" +
                "Function RunWave3d()\n" +
                "  Game.SetInCharGen(true, false, false)\n" +
                "  Game.SetCharGenHUDMode(2)\n" +
                "  Game.ShowSPECIALMenu()\n" +
                "  LoadedResult = Probe.FilledActor().Is3DLoaded()\n" +
                "  Game.ShowRaceMenu(None, 3)\n" +
                "  Debug.Trace(\"wave3d-line\")\n" +
                "EndFunction\n" +
                "Function RunSay()\n" +
                "  Probe.FilledActor().Say(Probe.SpeakTopic(), None, true)\n" +
                "  Probe.FilledActor().SayCustom(Probe.SpeakKeyword(), Probe.OtherActor(), false)\n" +
                "EndFunction\n" +
                "Function RunWave5bOnUnfilled()\n" +
                "  Probe.UnfilledAlias().SetHasCharGenSkeleton(true)\n" +
                "  ArchResult = Probe.UnfilledAlias().ChangeAnimArchetype()\n" +
                "  Probe.UnfilledAlias().ChangeAnimFaceArchetype()\n" +
                "  FlavorResult = Probe.UnfilledAlias().ChangeAnimFlavor()\n" +
                "  Probe.UnfilledAlias().SnapIntoInteraction()\n" +
                "  Probe.UnfilledAlias().SetOutfit(None)\n" +
                "EndFunction\n" +
                "Function RunUtilityWait()\n" +
                "  Utility.Wait(2.5)\n" +
                "EndFunction\n" +
                "Function RunPlayBink()\n" +
                "  Game.PlayBink(\"intro.bk2\", true, true, true, true, false)\n" +
                "EndFunction\n" +
                "Function RunWait3D()\n" +
                "  Wait3DResult = Probe.FilledActor().WaitFor3DLoad()\n" +
                "EndFunction\n" +
                "Function RunPlayAnimWait()\n" +
                "  AnimResult = Probe.FilledActor().PlayAnimationAndWait(\"Open\", \"Opened\")\n" +
                "EndFunction\n" +
                "Function RunStoryWait()\n" +
                "  StoryResult = Probe.SpeakKeyword().SendStoryEventAndWait(Probe.StoryLocation(), Probe.FilledActor(), Probe.OtherActor(), 7, 9)\n" +
                "EndFunction\n" +
                "Function RunMessageShow()\n" +
                "  MessageResult = Probe.PromptMessage().Show()\n" +
                "EndFunction\n")));

        host.RegisterNative(new NativeId("Probe", "FilledActor"), _ => AliasObj(1, "Actor"));
        host.RegisterNative(new NativeId("Probe", "OtherActor"), _ => RefObj(OtherActorKey, "Actor"));
        host.RegisterNative(new NativeId("Probe", "UnfilledAlias"), _ => AliasObj(2, "Actor"));
        host.RegisterNative(new NativeId("Probe", "SpeakTopic"), _ => FormObj(TopicKey, "Topic"));
        host.RegisterNative(new NativeId("Probe", "SpeakKeyword"), _ => FormObj(KeywordKey, "Keyword"));
        host.RegisterNative(new NativeId("Probe", "StoryLocation"), _ => FormObj(LocationKey, "Form"));
        host.RegisterNative(new NativeId("Probe", "PromptMessage"), _ => FormObj(MessageKey, "Message"));

        var session = new GameSession(host, gate);
        session.NativeSinks.BindBaseSet();
        session.NativeSinks.Install(host);

        var logs = new List<string>();
        var sceneLogs = new List<string>();
        var looksModes = new List<int>();
        var binkCompleters = new List<Action>();
        var specialCompleters = new List<Action<SpecialAllocationResult>>();

        var aliases = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), _ => null);
        aliases.ForceRefTo(QuestKey, 1, ActorKey);

        var chargenContext = new ChargenHostContext
        {
            MoveTo = (_, _, _) => true,
            Log = logs.Add,
            Is3DLoaded = loaded3D ? _ => true : null,
            ResolveAlias = aliases.Resolve,
        };
        var chargen = new ChargenNativeAdapters(host, gate, chargenContext)
        {
            PlayBink = allowBink ? (_, done) => { binkCompleters.Add(done); return true; } : null,
            OpenSpecialMenu = (_, done) => { specialCompleters.Add(done); return true; },
        };
        chargen.Bind();

        var registrations = new EventRegistrations();
        var looks = new LooksMenuNativeAdapters(host, gate, registrations, (mode, _) => { looksModes.Add(mode); return true; });
        looks.Bind();

        var sceneWorld = new RecordingSceneWorld();
        session.SceneWorld = sceneWorld;
        session.SceneLog = sceneLogs.Add;
        var scenes = new SceneRuntime(_ => null, sceneWorld);
        new SceneNativeAdapters(host, gate, scenes, sceneWorld, sceneLogs.Add, aliases.Resolve).Bind();

        var animationPlayback = new ReferenceAnimations(new AllClips());
        var animationAdapters = new ReferenceAnimationNativeAdapters(host, gate, animationPlayback, aliases.Resolve);
        animationAdapters.Bind();

        var storyWaiter = new RecordingStoryWaiter { Accept = acceptStory };
        var storyAdapters = new StoryEventWaitNatives(host, gate, storyWaiter);
        session.StoryEventWaiter = storyAdapters;
        storyAdapters.Bind();

        var uiService = new RecordingUiService();
        var uiSeam = new UiServices(host, uiService, gate, messageText: id => id.Contains(MessageKey, StringComparison.Ordinal) ? "Continue?" : null);
        uiSeam.Attach();

        var state = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(ScriptTimers.GameTimeHandlerName), registrations,
            new CustomEventRegistry(), () => animationPlayback, () => null, () => null, () => looks, () => chargenContext)
        {
            ChargenAdaptersSource = () => chargen,
            NativeSinksSource = () => session.NativeSinks,
            ReferenceAnimationsAdapterSource = () => animationAdapters,
            StoryEventWaitAdapterSource = () => storyAdapters,
            ScriptHostSource = () => host,
        };
        var questService = new LiveQuestSceneService(() => session, () => scenes, () => aliases);
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            questService, new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = state,
        };

        var adoptedCount = adopt ? ScriptHostLatentAdoption.Enable(host, services) : 0;
        var instance = host.Attach("Wave3deUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        return new Rig
        {
            Host = host,
            Session = session,
            Instance = instance,
            Chargen = chargen,
            ChargenContext = chargenContext,
            Looks = looks,
            AnimationPlayback = animationPlayback,
            AnimationAdapters = animationAdapters,
            StoryWaiter = storyWaiter,
            SceneWorld = sceneWorld,
            UiService = uiService,
            UiSeam = uiSeam,
            Logs = logs,
            SceneLogs = sceneLogs,
            LooksModes = looksModes,
            BinkCompleters = binkCompleters,
            SpecialCompleters = specialCompleters,
            AdoptedCount = adoptedCount,
        };
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 20)]
    public void Wave3dNativesMatchBetweenLegacyAndGeneratedPaths(bool adopt, int expectedAdopted)
    {
        var rig = Build(adopt, loaded3D: true);
        Assert.Equal(expectedAdopted, rig.AdoptedCount);

        var result = rig.Host.RunEvent(rig.Instance, "RunWave3d");
        Assert.True(result.Completed, TestHosts.Describe(rig.Host, result));
        Assert.True(rig.Chargen.InCharGen);
        Assert.Equal(2, rig.Chargen.CharGenHudMode);
        Assert.True(rig.Chargen.IsSpecialMenuOpen);
        Assert.Single(rig.SpecialCompleters);
        Assert.True(rig.Host.TryReadScalarProperty(rig.Instance, "LoadedResult", out var loaded));
        Assert.Equal(true, loaded);
        Assert.True(rig.Looks.IsOpen);
        Assert.Equal(new[] { 3 }, rig.LooksModes);
        Assert.Equal(new[] { "wave3d-line" }, rig.Session.NativeSinks.Traces);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Wave3eSayAndSayCustomMatchBetweenLegacyAndGeneratedPaths(bool adopt)
    {
        var rig = Build(adopt);

        var result = rig.Host.RunEvent(rig.Instance, "RunSay");
        Assert.True(result.Completed, TestHosts.Describe(rig.Host, result));
        Assert.Equal(new[]
        {
            $"say|ObjectReference.Say (in player head) topic {TopicKey}|{TopicKey}|{ActorKey}|True",
            $"saycustom|ObjectReference.SayCustom keyword {KeywordKey}|{KeywordKey}|{OtherActorKey}|False",
        }, rig.SceneWorld.Calls);
        Assert.Equal(2, rig.SceneLogs.Count);
        Assert.Contains($"ObjectReference.Say {ActorKey} topic={TopicKey} inHead=True", rig.SceneLogs[0]);
        Assert.Contains($"ObjectReference.SayCustom {OtherActorKey} keyword={KeywordKey} inHead=False", rig.SceneLogs[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Wave5bActorStubsIgnoreUnfilledAliasReceiverOnBothPaths(bool adopt)
    {
        var rig = Build(adopt);

        var result = rig.Host.RunEvent(rig.Instance, "RunWave5bOnUnfilled");
        Assert.True(result.Completed, TestHosts.Describe(rig.Host, result));
        Assert.True(rig.Host.TryReadScalarProperty(rig.Instance, "ArchResult", out var arch));
        Assert.Equal(false, arch);
        Assert.True(rig.Host.TryReadScalarProperty(rig.Instance, "FlavorResult", out var flavor));
        Assert.Equal(false, flavor);
        Assert.Equal(new[]
        {
            "Actor.SetHasCharGenSkeleton: presentation only, nothing is drawn",
            "Actor.ChangeAnimArchetype is not supported: Garden has no actor presentation host connected",
            "Actor.ChangeAnimFaceArchetype is not supported: Garden has no actor presentation host connected",
            "Actor.ChangeAnimFlavor is not supported: Garden has no actor presentation host connected",
            "Actor.SnapIntoInteraction is not supported: Garden has no actor presentation host connected",
            "Actor.SetOutfit is not supported: Garden has no actor presentation host connected",
        }, rig.Logs);
        Assert.Equal(new[]
        {
            "Actor.ChangeAnimArchetype",
            "Actor.ChangeAnimFaceArchetype",
            "Actor.ChangeAnimFlavor",
            "Actor.SetHasCharGenSkeleton",
            "Actor.SetOutfit",
            "Actor.SnapIntoInteraction",
        }, rig.ChargenContext.Silent.Names(SilentOutcome.CosmeticNoop).OrderBy(name => name, StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UtilityWaitSuspendsAndResumesOnTickOnBothPaths(bool adopt)
    {
        var rig = Build(adopt);

        var result = rig.Host.RunEvent(rig.Instance, "RunUtilityWait");
        Assert.Equal(VmStopReason.Waiting, result.Reason);
        Assert.Equal(1, rig.Chargen.PendingWaits);
        Assert.Equal(0, rig.Chargen.Tick(1.0));
        Assert.Equal(1, rig.Chargen.Tick(2.0));
        Assert.Equal(0, rig.Chargen.PendingWaits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlayBinkSuspendsAndCompletesOnCallbackAndTickOnBothPaths(bool adopt)
    {
        var rig = Build(adopt, allowBink: true);

        var result = rig.Host.RunEvent(rig.Instance, "RunPlayBink");
        Assert.Equal(VmStopReason.Waiting, result.Reason);
        Assert.Single(rig.BinkCompleters);
        rig.BinkCompleters[0]();
        Assert.Equal(1, rig.Chargen.Tick(0.1));
    }

    private static void Step(IScriptHost host)
    {
        for (var i = 0; i < 10; i++) host.RunStep(512);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WaitFor3DLoadSuspendsUntilNotify3DLoadedOnBothPaths(bool adopt)
    {
        var rig = Build(adopt, loaded3D: false);

        var result = rig.Host.RunEvent(rig.Instance, "RunWait3D");
        Assert.Equal(VmStopReason.Waiting, result.Reason);
        Assert.Equal(1, rig.Chargen.Pending3DLoadWaits);
        Assert.Equal(1, rig.Chargen.Notify3DLoaded(ActorKey));
        Step(rig.Host);
        Assert.True(rig.Host.TryReadScalarProperty(rig.Instance, "Wait3DResult", out var waited));
        Assert.Equal(true, waited);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlayAnimationAndWaitSuspendsAndRecordsRequestOnBothPaths(bool adopt)
    {
        var rig = Build(adopt);

        var result = rig.Host.RunEvent(rig.Instance, "RunPlayAnimWait");
        Assert.Equal(VmStopReason.Waiting, result.Reason);
        Assert.Equal(1, rig.AnimationAdapters.RequestCount);
        var request = Assert.Single(rig.AnimationAdapters.Requests);
        Assert.Equal(new AnimationRequest(ActorKey, "Open", "Opened"), request);
        Assert.True(rig.AnimationPlayback.Post(ActorKey, "Open", "Opened"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SendStoryEventAndWaitSuspendsAndReturnsCompletionResultOnBothPaths(bool adopt)
    {
        var rig = Build(adopt, acceptStory: true);

        var result = rig.Host.RunEvent(rig.Instance, "RunStoryWait");
        Assert.Equal(VmStopReason.Waiting, result.Reason);
        var sent = Assert.Single(rig.StoryWaiter.Sent);
        Assert.Equal(KeywordKey, sent.Keyword);
        Assert.Equal(5, sent.Args.Count);
        Assert.Equal(7, sent.Args[3].Integer);
        Assert.Equal(9, sent.Args[4].Integer);
        Assert.True(rig.Host.CompleteLatent(sent.Token, PapyrusValue.FromBool(true)));
        Step(rig.Host);
        Assert.True(rig.Host.TryReadScalarProperty(rig.Instance, "StoryResult", out var started));
        Assert.Equal(true, started);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MessageShowSuspendsAndReturnsChosenButtonOnBothPaths(bool adopt)
    {
        var rig = Build(adopt);

        var result = rig.Host.RunEvent(rig.Instance, "RunMessageShow");
        Assert.Equal(VmStopReason.Waiting, result.Reason);
        Assert.Equal(new[] { "Continue?" }, rig.UiService.Shown);
        Assert.Single(rig.UiService.Answers);
        rig.UiService.Answers[0](2);
        Step(rig.Host);
        Assert.True(rig.Host.TryReadScalarProperty(rig.Instance, "MessageResult", out var choice));
        Assert.Equal(2L, Convert.ToInt64(choice));
    }

    [Fact]
    public void DefaultInterfaceImplementationsRefuseNewMembersAsMissingService()
    {
        IScriptHostStateService state = MissingScriptHostState.Instance;
        IQuestSceneService quests = new QuestSceneService();

        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.SetInCharGen(true)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.SetCharGenHudMode(1)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.ShowSpecialMenu()).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.IsReference3DLoaded(ActorKey)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.ShowRaceMenu(0)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.RecordDebugTrace("x")).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.BeginUtilityWait(1.0)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.TryBeginPlayBink("a", true, true, true, true, false)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.TryBeginWaitFor3DLoad(ActorKey, out _)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.TryPlayAnimationAndWait(ActorKey, "Open", "Opened", out _)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.BeginStoryEventWait(KeywordKey, Array.Empty<EngineValue>())).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.BeginMessageShow(MessageKey, null)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => quests.SpeakTopic(ActorKey, TopicKey, false)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => quests.SpeakCustom(ActorKey, KeywordKey, false)).Reason);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class ScriptHostStateServiceTests
{
    private const string Door = "000A00:Fallout4.esm";
    private const string FormList = "000100:Fallout4.esm";
    private const string BaseMember = "000200:Fallout4.esm";
    private const string AddedMember = "000300:Fallout4.esm";
    private const string Mod = "000400:Fallout4.esm";

    private sealed class NoFunctions : IScriptFunctionMetadata
    {
        public bool DefinesFunction(ulong hostId, string name) => false;
        public int? DeclaredParameterCount(ulong hostId, string name) => null;
    }

    private sealed class AllClips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => new(animation, 1f, Array.Empty<AnimationKey>());
    }

    private sealed class OneList : IFormListSource
    {
        public IReadOnlyList<string>? BaseForms(string listKey) => listKey == FormList ? new[] { BaseMember } : null;
    }

    private sealed record Rig(
        IScriptHostStateService Service,
        ScriptTimers Timers,
        ScriptTimers GameTimers,
        EventRegistrations Registrations,
        CustomEventRegistry CustomEvents,
        ReferenceAnimations Animations,
        FormListRuntime FormLists,
        ObjectModStack ObjectMods,
        LooksMenuNativeAdapters Looks,
        List<string> ChargenLog);

    private static ScriptInstance Script(ulong id = 1) =>
        new("S", new NoFunctions(), id, new Dictionary<string, PapyrusValue>(), null);

    private static Rig Build()
    {
        var timers = new ScriptTimers();
        var gameTimers = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        var registrations = new EventRegistrations();
        var customEvents = new CustomEventRegistry();
        var animations = new ReferenceAnimations(new AllClips());
        var formLists = new FormListRuntime(new OneList());
        var objectMods = new ObjectModStack(_ => Array.Empty<Radicle.Interop.OmodPropertyEntry>(), _ => false, (_, _) => false);
        var looks = new LooksMenuNativeAdapters(null!, null!, registrations, (_, _) => false);
        var log = new List<string>();
        var chargen = new ChargenHostContext { MoveTo = (_, _, _) => true, Log = log.Add, PlayerRefKey = () => Door };
        var service = new LiveScriptHostState(timers, gameTimers, registrations, customEvents,
            () => animations, () => formLists, () => objectMods, () => looks, () => chargen);
        return new Rig(service, timers, gameTimers, registrations, customEvents, animations, formLists, objectMods, looks, log);
    }

    [Fact]
    public void TimersStartAndCancelOnTheRealTimeAndGameTimeTables()
    {
        var rig = Build();
        var script = Script();

        Assert.True(rig.Service.StartTimer(script, 2.0, 7, gameTime: false));
        Assert.True(rig.Service.StartTimer(script, 3.0, 8, gameTime: true));
        Assert.Equal((script, 7, 2.0), Assert.Single(rig.Timers.Scheduled));
        Assert.Equal((script, 8, 3.0), Assert.Single(rig.GameTimers.Scheduled));
        Assert.False(rig.Service.StartTimer(script, double.NaN, 9, gameTime: false));

        Assert.False(rig.Service.CancelTimer(script, 8, gameTime: false));
        Assert.True(rig.Service.CancelTimer(script, 7, gameTime: false));
        Assert.True(rig.Service.CancelTimer(script, 8, gameTime: true));
        Assert.Equal(0, rig.Timers.Count + rig.GameTimers.Count);
        Assert.Throws<InvalidOperationException>(() => rig.Service.StartTimer("not a script", 1.0, 1, gameTime: false));
    }

    [Fact]
    public void EventRegistrationsAreKeptPerScriptAndKind()
    {
        var rig = Build();
        var script = Script();
        var other = Script(2);

        rig.Service.AddEventRegistration(script, "HitEvent", "a");
        rig.Service.AddEventRegistration(script, "HitEvent", "b");
        rig.Service.AddEventRegistration(other, "HitEvent", "c");
        Assert.Equal(3, rig.Registrations.Of("HitEvent").Count);
        Assert.Equal(new[] { "a", "b" }, rig.Service.EventRegistrationFilters(script, "HitEvent").ToArray());
        Assert.Empty(rig.Service.EventRegistrationFilters(script, "PlayerSleep"));

        rig.Service.RemoveEventRegistration(script, "HitEvent", "a");
        Assert.Equal(new[] { "b" }, rig.Service.EventRegistrationFilters(script, "HitEvent").ToArray());
        Assert.Equal(2, rig.Registrations.Count);
    }

    [Fact]
    public void CustomEventReceiversAreRegisteredOnTheRealRegistry()
    {
        var rig = Build();
        var script = Script();

        rig.Service.RegisterCustomEvent(script, Door, "Opened");
        Assert.Same(script, Assert.Single(rig.CustomEvents.ReceiversOf(Door, "opened")));

        rig.Service.UnregisterCustomEvent(script, Door, "Opened");
        Assert.Empty(rig.CustomEvents.ReceiversOf(Door, "Opened"));
    }

    [Fact]
    public void AnimationsPlayAndUnregisterOnTheRealTable()
    {
        var rig = Build();
        var script = Script();

        Assert.Null(rig.Service.AnimationOpenState(Door));
        Assert.True(rig.Service.PlayAnimation(Door, ReferenceAnimations.OpenAnimation));
        Assert.Equal(1, rig.Animations.Playing);
        Assert.Equal(ReferenceOpenStates.Opening, rig.Service.AnimationOpenState(Door));
        Assert.True(rig.Service.PlayAnimation(Door, "Spin", "Done", ReferenceAnimations.NextToken()));
        Assert.True(rig.Animations.Post(Door, "Spin", "done"));

        Assert.True(rig.Animations.Register(script, PapyrusValue.None, Door, "Latch"));
        Assert.Equal(1, rig.Animations.Registered);
        rig.Service.UnregisterAnimationEvent(script, Door, "Latch");
        Assert.Equal(0, rig.Animations.Registered);
    }

    [Fact]
    public void FormListCallsReachTheRealRuntime()
    {
        var rig = Build();

        Assert.True(rig.Service.IsFormList(FormList));
        Assert.False(rig.Service.IsFormList(BaseMember));
        Assert.True(rig.Service.FormListAdd(FormList, AddedMember));
        Assert.Equal(new[] { AddedMember }, rig.FormLists.AddedForms(FormList).ToArray());
        Assert.Equal(2, rig.Service.FormListSize(FormList));
        Assert.Equal(AddedMember, rig.Service.FormListAt(FormList, 1));
        Assert.Equal(1, rig.Service.FormListFind(FormList, AddedMember));
        Assert.True(rig.Service.FormListHas(FormList, BaseMember));

        Assert.True(rig.Service.FormListRemoveAdded(FormList, AddedMember));
        Assert.False(rig.Service.FormListHas(FormList, AddedMember));
        Assert.True(rig.Service.FormListAdd(FormList, AddedMember));
        Assert.Equal(1, rig.Service.FormListRevert(FormList));
        Assert.Equal(1, rig.FormLists.Size(FormList));
    }

    [Fact]
    public void ObjectModCallsReachTheRealStack()
    {
        var rig = Build();

        Assert.True(rig.Service.AttachObjectMod(Door, BaseMember, Mod));
        Assert.False(rig.Service.AttachObjectMod(Door, BaseMember, Mod));
        Assert.Equal(new[] { Mod }, rig.ObjectMods.ModsOf(Door, BaseMember).ToArray());
        Assert.Equal(new[] { Mod }, rig.Service.ObjectModsOf(Door, BaseMember).ToArray());

        Assert.True(rig.Service.RemoveObjectMod(Door, BaseMember, Mod));
        Assert.True(rig.Service.AttachObjectMod(Door, BaseMember, Mod));
        Assert.Equal(1, rig.Service.RemoveAllObjectMods(Door, BaseMember));
        Assert.False(rig.ObjectMods.HasMods);
    }

    [Fact]
    public void LooksMenuEventsAreQueuedOnTheRealAdapter()
    {
        var rig = Build();

        rig.Service.EnqueueLooksMenuEvent(LooksMenuNativeAdapters.MenuName, true);
        Assert.Equal(1, rig.Looks.Pending);
    }

    [Fact]
    public void ChargenCallsReachTheRealHost()
    {
        var rig = Build();

        rig.Service.ChargenLog("hello");
        Assert.Equal(new[] { "hello" }, rig.ChargenLog.ToArray());
        Assert.True(rig.Service.ChargenMoveTo(Door, BaseMember, new double[3]));
        Assert.Equal(Door, rig.Service.ChargenPlayerRefKey());
        Assert.False(rig.Service.ChargenHasSoundPlayer());
        Assert.False(rig.Service.ChargenHasActorValueWriter());
        Assert.False(rig.Service.ChargenHasAliasResolver());
        Assert.Null(rig.Service.ChargenPlayIdle(Door, "Idle"));
    }

    [Fact]
    public void HostObjectsThatAreNotBoundYetRefuseAsMissingService()
    {
        IScriptHostStateService service = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), new EventRegistrations(),
            new CustomEventRegistry(), () => null, () => null, () => null, () => null, () => null);

        var refusals = new[]
        {
            Assert.Throws<UnimplementedNativeException>(() => service.PlayAnimation(Door, "Open")),
            Assert.Throws<UnimplementedNativeException>(() => service.FormListSize(FormList)),
            Assert.Throws<UnimplementedNativeException>(() => service.ObjectModsOf(Door, BaseMember)),
            Assert.Throws<UnimplementedNativeException>(() => service.EnqueueLooksMenuEvent("LooksMenu", true)),
            Assert.Throws<UnimplementedNativeException>(() => service.ChargenLog("hello")),
        };
        Assert.All(refusals, refusal => Assert.Equal(RefusalReason.MissingService, refusal.Reason));
        Assert.Equal("IScriptHostStateService.FormListSize", refusals[1].Key);
    }

    [Fact]
    public void TheContainerReturnsTheServiceForTheSlot()
    {
        var live = Build().Service;
        var world = new WorldQueryService();
        var container = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = live,
        };

        Assert.Same(live, container.ScriptHostState);
        Assert.True(container.TryGetService(EngineServiceSlot.ScriptHostState, out var resolved));
        Assert.Same(live, resolved);
        Assert.Same(live, CompatibilityDispatch.RequireService<IScriptHostStateService>(container, EngineServiceSlot.ScriptHostState, "op"));
    }

    [Fact]
    public void ADefaultImplementerRefusesEveryCallAsMissingService()
    {
        IScriptHostStateService missing = MissingScriptHostState.Instance;

        var timer = Assert.Throws<UnimplementedNativeException>(() => missing.StartTimer(Script(), 1.0, 1, gameTime: false));
        Assert.Equal(RefusalReason.MissingService, timer.Reason);
        Assert.Equal("IScriptHostStateService.StartTimer", timer.Key);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => missing.FormListSize(FormList)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => missing.ChargenPlayerRefKey()).Reason);
    }
}
}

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
            "Function UnregisterForMenuOpenCloseEvent(String asMenuName) native");
        var quest = TestHosts.Stub("Quest", "ScriptObject",
            "Function RegisterForLooksMenuEvent() native",
            "Function UnregisterForLooksMenuEvent() native");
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
        Assert.Equal(new[] { (3, 0.033), (0, 4.0) }, used.Game(caller));
        Assert.Equal(AfterRun, used.Kept(caller));
        Assert.Equal(2, used.Timers.Count);
        Assert.Equal(2, used.GameTimers.Count);
        Assert.Equal(SeedOnly, used.Kept(bystander));

        rig.Run(caller, "Undo");

        Assert.Equal(new[] { (0, 2.0) }, used.Real(caller));
        Assert.Equal(new[] { (3, 0.033) }, used.Game(caller));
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

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class Wave2afAdoptionPortTests : HostFixture
{
    private const string ListKey = "000300:Base.esm";
    private const string MissingListKey = "000399:Base.esm";
    private const string BaseOne = "000301:Base.esm";
    private const string BaseTwo = "000302:Base.esm";
    private const string AddedForm = "000303:Base.esm";
    private const string SceneOne = "000401:Base.esm";
    private const string SceneTwo = "000402:Base.esm";
    private const string QuestKey = "000400:Base.esm";

    private sealed class DisconnectedStartupHost(List<string> logs) : IStartupNativeHost
    {
        public void Log(string message) => logs.Add(message);
        public bool HasDifficulty => false;
        public int Difficulty() => throw new InvalidOperationException();
        public bool HasIsPluginInstalled => false;
        public bool IsPluginInstalled(string name) => false;
        public bool HasSetPlayerAiDriven => false;
        public void SetPlayerAiDriven(bool driven) => throw new InvalidOperationException();
        public bool HasRequestAutoSave => false;
        public void RequestAutoSave() => throw new InvalidOperationException();
        public bool HasRequestSave => false;
        public void RequestSave() => throw new InvalidOperationException();
        public bool HasIsInMenuMode => false;
        public bool IsInMenuMode() => false;
        public bool HasStopSoundInstance => false;
        public void StopSoundInstance(int instance) => throw new InvalidOperationException();
        public bool HasSetCamSwitch => false;
        public void SetCamSwitch(string layer, bool enabled) => throw new InvalidOperationException();
        public bool HasSetMusicType => false;
        public void SetMusicType(string music, bool active) => throw new InvalidOperationException();
        public bool HasChangeImageSpace => false;
        public void ChangeImageSpace(string? modifier, bool active, double seconds) => throw new InvalidOperationException();
        public bool HasPopImageSpace => false;
        public void PopImageSpace(string modifier, string? target, double strength) => throw new InvalidOperationException();
        public bool HasPreloadTargetArea => false;
        public void PreloadTargetArea(string reference) => throw new InvalidOperationException();
        public bool HasSetRadioOn => false;
        public void SetRadioOn(string reference, bool on) => throw new InvalidOperationException();
        public bool HasIsRadioOn => false;
        public bool IsRadioOn(string reference) => false;
        public bool HasHasDirectLos => false;
        public bool HasDirectLos(string viewer, string target, string sourceNode, string targetNode) => false;
        public bool HasIsTalking => false;
        public bool IsTalking(string reference) => throw new InvalidOperationException();
        public bool HasMergeNamingRules => false;
        public void MergeNamingRules(string target, string source) => throw new InvalidOperationException();
    }

    private sealed class StaticFormListSource(string[] members) : IFormListSource
    {
        public IReadOnlyList<string>? BaseForms(string listKey) =>
            string.Equals(listKey, ListKey, StringComparison.OrdinalIgnoreCase) ? members : null;
    }

    private sealed class StubSceneWorld : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.NoLine, 0, "stub");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "stub");
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => false;
    }

    private static EngineServicesContainer Services(IScriptHostStateService? state = null, IQuestSceneService? quests = null)
    {
        var query = new WorldQueryService();
        return new EngineServicesContainer(
            query,
            new WorldMutationService(query),
            new ActorStateService(),
            new ActorPresentationService(),
            new FactionService(),
            new InputLayerService(),
            new InventoryService(),
            quests ?? new QuestSceneService(),
            new AudioVisualService(),
            new UiMenuService())
        {
            ScriptHostState = state ?? MissingScriptHostState.Instance,
        };
    }

    private static LiveScriptHostState HostState(FormListRuntime? lists = null) =>
        new(
            new ScriptTimers(),
            new ScriptTimers(ScriptTimers.GameTimeHandlerName),
            new EventRegistrations(),
            new CustomEventRegistry(),
            () => null,
            () => lists,
            () => null,
            () => null,
            () => null);

    private static SceneRuntime CreateSceneRuntime() =>
        new(
            key => string.Equals(key, SceneOne, StringComparison.OrdinalIgnoreCase) || string.Equals(key, SceneTwo, StringComparison.OrdinalIgnoreCase)
                ? new SceneDef(key, QuestKey, Array.Empty<ScenePhaseDef>(), Array.Empty<SceneActionDef>(), null, null)
                : null,
            new StubSceneWorld());

    [Theory]
    [InlineData("CallGetDifficulty", "Game.GetDifficulty", "difficulty reader")]
    [InlineData("CallSetPlayerAiDriven", "Game.SetPlayerAIDriven", "player AI control")]
    [InlineData("CallIsTalking", "Actor.IsTalking", "dialogue state reader")]
    [InlineData("CallMergeWith", "InstanceNamingRules.MergeWith", "naming rule store")]
    [InlineData("CallSetLockLevel", "ObjectReference.SetLockLevel", "lock level writer")]
    [InlineData("CallSetActivateTextOverride", "ObjectReference.SetActivateTextOverride", "activation prompt override")]
    [InlineData("CallPlayGamebryoAnimation", "ObjectReference.PlayGamebryoAnimation", "legacy animation player")]
    [InlineData("CallSetEnemy", "Faction.SetEnemy", "faction relation store")]
    [InlineData("CallSetAlly", "Faction.SetAlly", "faction relation store")]
    public void Wave2aRefuseStubsFailClosedThroughGeneratedDispatch(string functionName, string nativeName, string missingSubsystem)
    {
        var gate = TestHosts.Gate((StartupNativeAdapters.SystemKey, "APPROXIMATED"), (ObjectStateNativeAdapters.SystemKey, "APPROXIMATED"));
        var user = new ScriptSpec("RefuseUser", "Scriptname RefuseUser\n" +
            "Actor Property TargetActor Auto\n" +
            "ObjectReference Property DoorRef Auto\n" +
            "Message Property PromptMsg Auto\n" +
            "Faction Property FacA Auto\n" +
            "Faction Property FacB Auto\n" +
            "InstanceNamingRules Property RulesA Auto\n" +
            "InstanceNamingRules Property RulesB Auto\n" +
            "Int Function CallGetDifficulty()\n  Return Game.GetDifficulty()\nEndFunction\n" +
            "Function CallSetPlayerAiDriven()\n  Game.SetPlayerAIDriven(True)\nEndFunction\n" +
            "Bool Function CallIsTalking()\n  Return TargetActor.IsTalking()\nEndFunction\n" +
            "Function CallMergeWith()\n  RulesA.MergeWith(RulesB)\nEndFunction\n" +
            "Function CallSetLockLevel()\n  DoorRef.SetLockLevel(50)\nEndFunction\n" +
            "Function CallSetActivateTextOverride()\n  DoorRef.SetActivateTextOverride(PromptMsg)\nEndFunction\n" +
            "Bool Function CallPlayGamebryoAnimation()\n  Return DoorRef.PlayGamebryoAnimation(\"Open\", True, 0.25)\nEndFunction\n" +
            "Function CallSetEnemy()\n  FacA.SetEnemy(FacB, True, False)\nEndFunction\n" +
            "Function CallSetAlly()\n  FacA.SetAlly(FacB)\nEndFunction\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(
            HostKind.Radicle,
            gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Message", "Form"),
            TestHosts.Stub("InstanceNamingRules", "Form", "Function MergeWith(InstanceNamingRules aSource) native"),
            TestHosts.Stub("Faction", "Form",
                "Function SetEnemy(Faction akOther, Bool abSelfIsNeutralToOther = false, Bool abOtherIsNeutralToSelf = false) native",
                "Function SetAlly(Faction akOther, Bool abSelfIsFriendToOther = false, Bool abOtherIsFriendToSelf = false) native"),
            TestHosts.Stub("ObjectReference", "Form",
                "Function SetLockLevel(Int aiLockLevel) native",
                "Function SetActivateTextOverride(Message akText) native",
                "Bool Function PlayGamebryoAnimation(String asAnimation, Bool abStartOver = false, Float afEaseInTime = 0.0) native"),
            TestHosts.Stub("Actor", "ObjectReference", "Bool Function IsTalking() native"),
            TestHosts.Stub("Game", null,
                "Int Function GetDifficulty() native global",
                "Function SetPlayerAIDriven(Bool abAIDriven = true) native global"),
            user));

        var legacyLogs = new List<string>();
        new StartupNativeAdapters(host, gate, new DisconnectedStartupHost(legacyLogs)).Bind(presentationOwnsImageSpace: true);
        new ObjectStateNativeAdapters(host, gate, new ObjectStateHostCallbacks(), legacyLogs.Add).Bind();

        Assert.Equal(9, RefuseServiceAdoption.Enable(host, Services()));

        var instance = host.Attach("RefuseUser", new Dictionary<string, PapyrusValue>
        {
            ["TargetActor"] = PapyrusValue.FromObject(new EngineObjectReference("000501:Base.esm")),
            ["DoorRef"] = PapyrusValue.FromObject(new EngineObjectReference("000502:Base.esm")),
            ["PromptMsg"] = PapyrusValue.FromObject(new EngineObjectReference("000503:Base.esm")),
            ["FacA"] = PapyrusValue.FromObject(new EngineObjectReference("000504:Base.esm")),
            ["FacB"] = PapyrusValue.FromObject(new EngineObjectReference("000505:Base.esm")),
            ["RulesA"] = PapyrusValue.FromObject(new EngineObjectReference("000506:Base.esm")),
            ["RulesB"] = PapyrusValue.FromObject(new EngineObjectReference("000507:Base.esm")),
        });
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        var result = host.RunEvent(instance, functionName);
        Assert.False(result.Completed);
        Assert.Contains(nativeName, host.LastNativeFailure ?? string.Empty);
        Assert.Contains(missingSubsystem, host.LastNativeFailure ?? string.Empty);
        Assert.Empty(legacyLogs);
    }

    [Fact]
    public void FormListNativesRouteThroughScriptHostStateWithLegacyParity()
    {
        var gate = TestHosts.Gate((FormListNativeAdapters.SystemKey, "APPROXIMATED"));
        var user = new ScriptSpec("FormListWave2fUser", "Scriptname FormListWave2fUser\n" +
            "FormList Property Stock Auto\n" +
            "FormList Property Missing Auto\n" +
            "Form Property First Auto\n" +
            "Form Property Extra Auto\n" +
            "Int Property FoundBefore Auto\n" +
            "Int Property FoundAfterAdd Auto\n" +
            "Int Property FoundNone Auto\n" +
            "Bool Property HasBefore Auto\n" +
            "Bool Property HasAfterAdd Auto\n" +
            "Bool Property HasAfterRemove Auto\n" +
            "Bool Property HasNone Auto\n" +
            "Function RunChecks()\n" +
            "  FoundBefore = Stock.Find(Extra)\n" +
            "  HasBefore = Stock.HasForm(Extra)\n" +
            "  FoundNone = Stock.Find(None)\n" +
            "  HasNone = Stock.HasForm(None)\n" +
            "  Stock.AddForm(None)\n" +
            "  Stock.AddForm(Extra)\n" +
            "  FoundAfterAdd = Stock.Find(Extra)\n" +
            "  HasAfterAdd = Stock.HasForm(Extra)\n" +
            "  Stock.RemoveAddedForm(None)\n" +
            "  Stock.RemoveAddedForm(Extra)\n" +
            "  HasAfterRemove = Stock.HasForm(Extra)\n" +
            "  Missing.AddForm(Extra)\n" +
            "EndFunction\n");

        RadicleScriptHost CreateHost() => (RadicleScriptHost)Track(TestHosts.Create(
            HostKind.Radicle,
            gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("FormList", "Form",
                "Function AddForm(Form apForm) native",
                "Int Function Find(Form apForm) native",
                "Bool Function HasForm(Form apForm) native",
                "Function RemoveAddedForm(Form apForm) native"),
            user));

        var legacyLists = new FormListRuntime(new StaticFormListSource([BaseOne, BaseTwo]));
        var legacyHost = CreateHost();
        Assert.Equal(7, new FormListNativeAdapters(legacyHost, gate, legacyLists, null!, _ => { }, _ => null).Bind(includeLeveled: false).Bound);

        var bypassedLists = new FormListRuntime(new StaticFormListSource([BaseOne]));
        var serviceLists = new FormListRuntime(new StaticFormListSource([BaseOne, BaseTwo]));
        var adoptedHost = CreateHost();
        Assert.Equal(7, new FormListNativeAdapters(adoptedHost, gate, bypassedLists, null!, _ => { }, _ => null).Bind(includeLeveled: false).Bound);
        Assert.Equal(4, FormListAndSceneServiceAdoption.Enable(adoptedHost, Services(HostState(serviceLists))));

        var props = new Dictionary<string, PapyrusValue>
        {
            ["Stock"] = PapyrusValue.FromObject(new EngineObjectReference(ListKey)),
            ["Missing"] = PapyrusValue.FromObject(new EngineObjectReference(MissingListKey)),
            ["First"] = PapyrusValue.FromObject(new EngineObjectReference(BaseOne)),
            ["Extra"] = PapyrusValue.FromObject(new EngineObjectReference(AddedForm)),
        };

        var legacyInstance = legacyHost.Attach("FormListWave2fUser", props);
        Assert.True(legacyHost.Initialize(legacyInstance).Completed, legacyInstance.Failure);
        Assert.True(legacyHost.RunEvent(legacyInstance, "RunChecks").Completed, legacyHost.LastNativeFailure);

        var adoptedInstance = adoptedHost.Attach("FormListWave2fUser", props);
        Assert.True(adoptedHost.Initialize(adoptedInstance).Completed, adoptedInstance.Failure);
        Assert.True(adoptedHost.RunEvent(adoptedInstance, "RunChecks").Completed, adoptedHost.LastNativeFailure);

        foreach (var property in new[] { "FoundBefore", "FoundAfterAdd", "FoundNone", "HasBefore", "HasAfterAdd", "HasAfterRemove", "HasNone" })
        {
            Assert.True(legacyHost.TryReadScalarProperty(legacyInstance, property, out var expected));
            Assert.True(adoptedHost.TryReadScalarProperty(adoptedInstance, property, out var actual));
            Assert.Equal(expected, actual);
        }

        Assert.True(adoptedHost.TryReadScalarProperty(adoptedInstance, "FoundBefore", out var foundBefore));
        Assert.Equal(-1, (int)foundBefore);
        Assert.True(adoptedHost.TryReadScalarProperty(adoptedInstance, "FoundAfterAdd", out var foundAfterAdd));
        Assert.Equal(2, (int)foundAfterAdd);
        Assert.True(adoptedHost.TryReadScalarProperty(adoptedInstance, "HasAfterAdd", out var hasAfterAdd));
        Assert.Equal(true, hasAfterAdd);
        Assert.True(adoptedHost.TryReadScalarProperty(adoptedInstance, "HasAfterRemove", out var hasAfterRemove));
        Assert.Equal(false, hasAfterRemove);
        Assert.Empty(bypassedLists.AddedForms(ListKey));
        Assert.Empty(serviceLists.AddedForms(ListKey));
    }

    [Fact]
    public void SceneStartAndForceStartRouteThroughQuestSceneService()
    {
        var gate = TestHosts.Gate((SceneNativeAdapters.SystemKey, "APPROXIMATED"));
        var user = new ScriptSpec("SceneWave2fUser", "Scriptname SceneWave2fUser\n" +
            "Scene Property FirstScene Auto\n" +
            "Scene Property SecondScene Auto\n" +
            "Function StartBoth()\n" +
            "  FirstScene.Start()\n" +
            "  SecondScene.ForceStart()\n" +
            "EndFunction\n");

        var bypassedScenes = CreateSceneRuntime();
        var serviceScenes = CreateSceneRuntime();
        var host = (RadicleScriptHost)Track(TestHosts.Create(
            HostKind.Radicle,
            gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Scene", "Form",
                "Function Start() native",
                "Function ForceStart() native"),
            user));

        Assert.Equal(7, new SceneNativeAdapters(host, gate, bypassedScenes, new StubSceneWorld(), _ => { }).Bind().Bound);
        var liveQuests = new LiveQuestSceneService(() => null, () => serviceScenes, () => null);
        Assert.Equal(2, FormListAndSceneServiceAdoption.Enable(host, Services(quests: liveQuests)));

        var instance = host.Attach("SceneWave2fUser", new Dictionary<string, PapyrusValue>
        {
            ["FirstScene"] = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(SceneOne))),
            ["SecondScene"] = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(SceneTwo))),
        });
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.RunEvent(instance, "StartBoth").Completed, host.LastNativeFailure);

        Assert.True(serviceScenes.IsPlaying(SceneOne));
        Assert.True(serviceScenes.IsPlaying(SceneTwo));
        Assert.False(bypassedScenes.IsPlaying(SceneOne));
        Assert.False(bypassedScenes.IsPlaying(SceneTwo));
    }

    [Fact]
    public void SceneStartRefusesNonFormReceiver()
    {
        var gate = TestHosts.Gate((SceneNativeAdapters.SystemKey, "APPROXIMATED"));
        var user = new ScriptSpec("SceneInvalidReceiverUser", "Scriptname SceneInvalidReceiverUser\n" +
            "Scene Property BadScene Auto\n" +
            "Function StartBad()\n" +
            "  BadScene.Start()\n" +
            "EndFunction\n");

        var scenes = CreateSceneRuntime();
        var host = (RadicleScriptHost)Track(TestHosts.Create(
            HostKind.Radicle,
            gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Scene", "Form", "Function Start() native"),
            user));

        Assert.Equal(7, new SceneNativeAdapters(host, gate, scenes, new StubSceneWorld(), _ => { }).Bind().Bound);
        var liveQuests = new LiveQuestSceneService(() => null, () => scenes, () => null);
        Assert.Equal(2, FormListAndSceneServiceAdoption.Enable(host, Services(quests: liveQuests)));

        var instance = host.Attach("SceneInvalidReceiverUser", new Dictionary<string, PapyrusValue>
        {
            ["BadScene"] = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000020:Base.esm", "000401:Base.esm"))),
        });
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        var result = host.RunEvent(instance, "StartBad");
        Assert.False(result.Completed);
        Assert.Contains("owner is not a form", host.LastNativeFailure ?? string.Empty);
    }
}
}

namespace OpenCw.Papyrus.Tests
{

using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class GeneratedReceiverTests : HostFixture
{
    private const string QuestKey = "000123:Test.esm";
    private const string Filled = "000124:Test.esm";
    private const string Source = "000300:Fallout4.esm";
    private const string Held = "000500:Fallout4.esm";
    private const string Moved = "000600:Fallout4.esm";

    private static EngineServicesContainer Services(QuestSceneService quests, InventoryService inventory)
    {
        var world = new WorldQueryService();
        return new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), inventory, quests,
            new AudioVisualService(), new UiMenuService());
    }

    private (RadicleScriptHost Host, ScriptInstance Instance) AliasUser(EngineServicesContainer services)
    {
        var form = TestHosts.Stub("Form", null);
        var reference = TestHosts.Stub("ObjectReference", "Form",
            "Int Function GetItemCount(Form akItem = None) native",
            "Function RemoveAllItems(ObjectReference akTransferTo = None, Bool abKeepOwnership = false) native");
        var probe = TestHosts.Stub("Probe", null, "ObjectReference Function Target() global native");
        var user = new ScriptSpec("AliasUser", "Scriptname AliasUser\n" +
            "ObjectReference Property Source Auto\nInt Property Held Auto\n" +
            "Function Run()\n  Held = Probe.Target().GetItemCount()\n  Source.RemoveAllItems(Probe.Target())\nEndFunction\n" +
            "Function Move()\n  Source.RemoveAllItems(Probe.Target())\nEndFunction\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), form, reference, probe, user));
        host.RegisterNative(new NativeId("Probe", "Target"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, 1)) { ScriptType = "ObjectReference" }));
        host.RegisterGeneratedNative(new NativeId("ObjectReference", "GetItemCount"), services, NativeTargetKind.EngineObject);
        host.RegisterGeneratedNative(new NativeId("ObjectReference", "RemoveAllItems"), services, NativeTargetKind.EngineObject);
        var instance = host.Attach("AliasUser", new Dictionary<string, PapyrusValue>
        {
            ["Source"] = PapyrusValue.FromObject(new EngineObjectReference(Source)),
        });
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        return (host, instance);
    }

    [Fact]
    public void AnAliasReceiverAndAnAliasArgumentResolveToTheReferenceTheAliasIsFilledWith()
    {
        var quests = new QuestSceneService();
        Assert.True(quests.ForceAliasToReference(QuestKey, "1", Filled));
        var inventory = new InventoryService();
        inventory.AddItem(Filled, Held, 4);
        inventory.AddItem(Source, Moved, 2);
        var (host, instance) = AliasUser(Services(quests, inventory));

        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(host.TryReadScalarProperty(instance, "Held", out var held));
        Assert.Equal(4, held);
        Assert.Equal(2, inventory.GetItemCount(Filled, Moved));
        Assert.Equal(0, inventory.GetItemCount(Source, Moved));
    }

    [Fact]
    public void AnUnfilledAliasReceiverFailsTheCallWithTheLegacyReason()
    {
        var inventory = new InventoryService();
        inventory.AddItem(Source, Moved, 2);
        var (host, instance) = AliasUser(Services(new QuestSceneService(), inventory));

        var result = host.RunEvent(instance, "Run");

        Assert.False(result.Completed);
        Assert.Contains($"the receiver quest alias {QuestKey}#1 is currently unfilled", host.LastNativeFailure);
        Assert.Equal(2, inventory.GetItemCount(Source, Moved));
    }

    [Fact]
    public void AnUnfilledAliasArgumentFailsTheCallAndNamesTheArgument()
    {
        var inventory = new InventoryService();
        inventory.AddItem(Source, Moved, 2);
        var (host, instance) = AliasUser(Services(new QuestSceneService(), inventory));

        var result = host.RunEvent(instance, "Move");

        Assert.False(result.Completed);
        Assert.Contains($"the argument quest alias {QuestKey}#1 is currently unfilled", host.LastNativeFailure);
        Assert.DoesNotContain("receiver", host.LastNativeFailure);
        Assert.Equal(2, inventory.GetItemCount(Source, Moved));
    }

    [Fact]
    public void AFilledAliasInAFormSlotIsRefusedWhileAFormAndAReferenceStillReadAsKeys()
    {
        var quests = new QuestSceneService();
        Assert.True(quests.ForceAliasToReference(QuestKey, "1", Filled));
        var services = Services(quests, new InventoryService());
        var alias = RadicleNativeRegistry.ToEngineValue(
            PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, 1))), services, argument: true);
        var form = RadicleNativeRegistry.ToEngineValue(
            PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Held))), services, argument: true);
        var placed = RadicleNativeRegistry.ToEngineValue(
            PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference(Held, Filled))), services, argument: true);

        var refusal = Assert.Throws<UnimplementedNativeException>(() => CompatibilityDispatch.ArgFormKey(new[] { alias }, 0, false, "Actor.EquipItem"));

        Assert.True(alias.Reference.IsQuestAlias);
        Assert.Equal(Filled, alias.Reference.RefKey);
        Assert.Contains("argument 0 is a quest alias, not a form", refusal.Message);
        Assert.Equal(Held, CompatibilityDispatch.ArgFormKey(new[] { form }, 0, false, "Actor.EquipItem").ToString());
        Assert.Equal(Filled, CompatibilityDispatch.ArgFormKey(new[] { placed }, 0, false, "Actor.EquipItem").ToString());
        Assert.False(form.Reference.IsQuestAlias);
        Assert.False(placed.Reference.IsQuestAlias);
        Assert.Equal(EngineFormKey.Empty, CompatibilityDispatch.ArgFormKey(new[] { EngineValue.None }, 0, false, "Actor.EquipItem"));
    }

    [Fact]
    public void TheGeneratedContextCarriesTheReceiverScriptInstance()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), TestHosts.Stub("TimerUser", null)));
        var instance = host.Attach("TimerUser");
        var services = Services(new QuestSceneService(), new InventoryService());

        var script = RadicleNativeRegistry.GeneratedContext(NativeTargetKind.ScriptInstance, PapyrusValue.FromObject(instance), instance, services);
        var engine = RadicleNativeRegistry.GeneratedContext(NativeTargetKind.EngineObject, PapyrusValue.FromObject(new EngineObjectReference(Source)), null, services);

        Assert.Same(instance, script.ScriptInstanceContext);
        Assert.Equal(EngineValueKind.None, script.Receiver.Kind);
        Assert.Same(services, script.Services);
        Assert.Null(engine.ScriptInstanceContext);
        Assert.Equal(Source, engine.Receiver.Reference.RefKey);
    }

    [Fact]
    public void AConvertedObjectCarriesItsScriptIdentityAndTheSameHandleAsBefore()
    {
        var quests = new QuestSceneService();
        Assert.True(quests.ForceAliasToReference(QuestKey, "1", Filled));
        var services = Services(quests, new InventoryService());
        var placedOwner = PapyrusOwnerId.ForPlacedReference(Held, Filled);
        var formOwner = PapyrusOwnerId.ForForm(Held);
        var aliasOwner = PapyrusOwnerId.ForQuestAlias(QuestKey, 1);

        var placed = RadicleNativeRegistry.ToEngineValue(PapyrusValue.FromObject(new EngineObjectReference(placedOwner)), services).Reference;
        var form = RadicleNativeRegistry.ToEngineValue(PapyrusValue.FromObject(new EngineObjectReference(formOwner)), services).Reference;
        var alias = RadicleNativeRegistry.ToEngineValue(PapyrusValue.FromObject(new EngineObjectReference(aliasOwner)), services).Reference;
        var bare = RadicleNativeRegistry.ToEngineValue(PapyrusValue.FromObject(new EngineObjectReference(Source)), services).Reference;

        Assert.Equal(new EngineRefHandle(Filled, Held, FormOwner: false), placed);
        Assert.Equal(new EngineRefHandle(Held, null, FormOwner: true), form);
        Assert.Equal(new EngineRefHandle(Filled, null, FormOwner: false), alias);
        Assert.Equal(new EngineRefHandle(Source), bare);
        Assert.Equal(placedOwner.Key, placed.Identity);
        Assert.Equal(formOwner.Key, form.Identity);
        Assert.Equal(aliasOwner.Key, alias.Identity);
        Assert.Equal(Source, bare.Identity);
        Assert.Equal(new EngineRefHandle(Source).GetHashCode(), bare.GetHashCode());
        Assert.Null(new EngineRefHandle(Source).Identity);
    }

    [Fact]
    public void AnUnresolvedConversionKeepsObjectsThatHaveNoReferenceKey()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), TestHosts.Stub("TimerUser", null)));
        var loose = PapyrusValue.FromObject(host.Attach("TimerUser"));
        var services = Services(new QuestSceneService(), new InventoryService());
        var aliasOwner = PapyrusOwnerId.ForQuestAlias(QuestKey, 1);
        var unfilled = PapyrusValue.FromObject(new EngineObjectReference(aliasOwner));
        var placed = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference(Held, Filled)));

        var keptAlias = RadicleNativeRegistry.ToEngineValue(unfilled, services, unresolved: true).Reference;
        var keptScript = RadicleNativeRegistry.ToEngineValue(PapyrusValue.FromArray(new[] { loose }), services, unresolved: true).Elements![0].Reference;
        var keptPlaced = RadicleNativeRegistry.ToEngineValue(placed, services, unresolved: true).Reference;

        Assert.False(keptAlias.IsValid);
        Assert.Null(keptAlias.FormOwner);
        Assert.Equal(aliasOwner.Key, keptAlias.Identity);
        Assert.False(keptScript.IsValid);
        Assert.Equal("TimerUser", keptScript.Identity);
        Assert.Equal(RadicleNativeRegistry.ToEngineValue(placed, services).Reference, keptPlaced);
        Assert.Equal(RadicleNativeRegistry.ToEngineValue(placed, services).Reference.Identity, keptPlaced.Identity);
        Assert.Throws<InvalidOperationException>(() => RadicleNativeRegistry.ToEngineValue(unfilled, services));
        Assert.Throws<InvalidOperationException>(() => RadicleNativeRegistry.ToEngineValue(loose, services));
    }

    private static EngineObjectReference[] LegacyReturnShapes()
    {
        var owners = new[]
        {
            PapyrusOwnerId.ForForm(Source),
            PapyrusOwnerId.ForPlacedReference(Held, Filled),
            PapyrusOwnerId.ForDynamicReference(Held, "token-7"),
            PapyrusOwnerId.ForQuestAlias(QuestKey, 3),
            PapyrusOwnerId.ForRuntimeInstance(Held, 42),
        };
        var shapes = new List<EngineObjectReference> { new(Source), new(Source) { ScriptType = "Actor" } };
        foreach (var owner in owners)
        {
            shapes.Add(new EngineObjectReference(owner));
            shapes.Add(new EngineObjectReference(owner) { ScriptType = "Quest" });
        }
        return shapes.ToArray();
    }

    [Fact]
    public void EveryReferenceShapeALegacyBodyReturnsComesBackEqualFromAGeneratedReturn()
    {
        foreach (var shape in LegacyReturnShapes())
        {
            var back = RadicleNativeRegistry.FromEngineValue(EngineValue.FromReference(NativeReferenceKeys.Handle(shape)));

            var reference = Assert.IsType<EngineObjectReference>(back.Reference);
            Assert.Equal(shape, reference);
            Assert.Equal(shape.Identity, reference.Identity);
            Assert.Equal(shape.Owner, reference.Owner);
            Assert.Equal(shape.ScriptType, reference.ScriptType);
            Assert.Equal(shape.GetHashCode(), reference.GetHashCode());
        }
    }

    [Fact]
    public void AnArrayOfReturnedReferencesKeepsEveryShapeAndAnEmptyHandleIsNone()
    {
        var shapes = LegacyReturnShapes();
        var handles = shapes.Select(shape => EngineValue.FromReference(NativeReferenceKeys.Handle(shape)))
            .Append(EngineValue.FromReference(EngineRefHandle.Empty)).ToArray();

        var back = RadicleNativeRegistry.FromEngineValue(EngineValue.FromArray(handles));

        Assert.Equal(PapyrusValueKind.Array, back.Kind);
        Assert.Equal(shapes.Length + 1, back.Elements!.Count);
        for (var index = 0; index < shapes.Length; index++) Assert.Equal(shapes[index], back.Elements[index].Reference);
        Assert.Equal(PapyrusValueKind.None, back.Elements[shapes.Length].Kind);
        Assert.Equal(PapyrusValueKind.None, RadicleNativeRegistry.FromEngineValue(EngineValue.FromReference(EngineRefHandle.Empty)).Kind);
        Assert.Equal(PapyrusValueKind.None, RadicleNativeRegistry.FromEngineValue(EngineValue.None).Kind);
    }

    [Fact]
    public void AHandleWithoutAnOwnerKindStillComesBackAsAPlainKeyAndTheNewFieldsStayOutOfEquality()
    {
        var plain = RadicleNativeRegistry.FromEngineValue(EngineValue.FromReference(new EngineRefHandle(Filled, Held, FormOwner: false) { Identity = "kept" }));
        var typed = new EngineRefHandle(Source) { ScriptType = "Actor", OwnerKind = nameof(PapyrusOwnerKind.Form) };

        Assert.Equal(new EngineObjectReference(Filled), plain.Reference);
        Assert.Equal(new EngineRefHandle(Source), typed);
        Assert.Equal(new EngineRefHandle(Source).GetHashCode(), typed.GetHashCode());
        Assert.Null(new EngineRefHandle(Source).ScriptType);
        Assert.Null(new EngineRefHandle(Source).OwnerKind);
    }

    [Fact]
    public void UnresolvedContextKeepsAnUnfilledAliasReceiverAndToEngineValueCarriesOwnerKind()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), TestHosts.Stub("TimerUser", null)));
        var loose = PapyrusValue.FromObject(host.Attach("TimerUser"));
        var quests = new QuestSceneService();
        Assert.True(quests.ForceAliasToReference(QuestKey, "2", Filled));
        var services = Services(quests, new InventoryService());
        var unfilledAlias = PapyrusOwnerId.ForQuestAlias(QuestKey, 1);
        var filledAlias = PapyrusOwnerId.ForQuestAlias(QuestKey, 2);
        var placedOwner = PapyrusOwnerId.ForPlacedReference(Held, Filled);
        var dynamicOwner = PapyrusOwnerId.ForDynamicReference(Held, "dyn-1");
        var formOwner = PapyrusOwnerId.ForForm(Held);
        var runtimeOwner = PapyrusOwnerId.ForRuntimeInstance(Held, 9);

        var context = RadicleNativeRegistry.GeneratedContext(NativeTargetKind.EngineObject,
            PapyrusValue.FromObject(new EngineObjectReference(unfilledAlias) { ScriptType = "ReferenceAlias" }), null, services, unresolved: true);
        var resolvedAlias = RadicleNativeRegistry.ToEngineValue(
            PapyrusValue.FromObject(new EngineObjectReference(filledAlias) { ScriptType = "ReferenceAlias" }), services, argument: true).Reference;
        var placed = RadicleNativeRegistry.ToEngineValue(
            PapyrusValue.FromObject(new EngineObjectReference(placedOwner) { ScriptType = "Actor" }), services, argument: true).Reference;
        var dynamic = RadicleNativeRegistry.ToEngineValue(
            PapyrusValue.FromObject(new EngineObjectReference(dynamicOwner) { ScriptType = "ObjectReference" }), services, argument: true).Reference;
        var form = RadicleNativeRegistry.ToEngineValue(
            PapyrusValue.FromObject(new EngineObjectReference(formOwner) { ScriptType = "Quest" }), services, argument: true).Reference;
        var runtime = RadicleNativeRegistry.ToEngineValue(
            PapyrusValue.FromObject(new EngineObjectReference(runtimeOwner)), services, unresolved: true, argument: true).Reference;
        var bare = RadicleNativeRegistry.ToEngineValue(
            PapyrusValue.FromObject(new EngineObjectReference(Source) { ScriptType = "Actor" }), services, argument: true).Reference;
        var script = RadicleNativeRegistry.ToEngineValue(loose, services, unresolved: true, argument: true).Reference;

        Assert.False(context.Receiver.Reference.IsValid);
        Assert.Equal(unfilledAlias.Key, context.Receiver.Reference.Identity);
        Assert.Equal(nameof(PapyrusOwnerKind.QuestAlias), context.Receiver.Reference.OwnerKind);
        Assert.Equal("ReferenceAlias", context.Receiver.Reference.ScriptType);
        Assert.Equal(nameof(PapyrusOwnerKind.QuestAlias), resolvedAlias.OwnerKind);
        Assert.Equal(nameof(PapyrusOwnerKind.PlacedReference), placed.OwnerKind);
        Assert.Equal("Actor", placed.ScriptType);
        Assert.Equal(nameof(PapyrusOwnerKind.DynamicReference), dynamic.OwnerKind);
        Assert.Equal(dynamicOwner.Key, dynamic.Identity);
        Assert.Equal(nameof(PapyrusOwnerKind.Form), form.OwnerKind);
        Assert.Equal(nameof(PapyrusOwnerKind.RuntimeInstance), runtime.OwnerKind);
        Assert.Equal(runtimeOwner.Key, runtime.Identity);
        Assert.Null(bare.OwnerKind);
        Assert.Equal("Actor", bare.ScriptType);
        Assert.Null(script.OwnerKind);
    }
}
}
