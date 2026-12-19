namespace OpenCw.Papyrus.Tests
{
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Audio;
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

        public RadioBroadcaster PlayerRadio { get; } = new();

        public double? ListenerDistanceTo(string refKey) => 50.0;

        public void LoadRadioStations() => Calls.Add(("stations", null, 0));

        public bool SetSoundVolume(AudioPlayHandle handle, float volume)
        {
            Calls.Add(("volume", null, handle.InstanceId + volume));
            return true;
        }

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

    [Fact]
    public void ScriptsSetASoundsVolumeAndReadAndSwitchThePlayerRadio()
    {
        var sound = TestHosts.Stub("Sound", null, "Function SetInstanceVolume(Int aiPlaybackInstance, Float afVolume) native global");
        var game = TestHosts.Stub("Game", null,
            "Bool Function IsPlayerRadioOn() native global",
            "Float Function GetPlayerRadioFrequency() native global",
            "Function TurnPlayerRadioOn(Bool abRadioOn = true) native global",
            "Bool Function IsPlayerInRadioRange(Float afFrequency) native global");
        var user = new ScriptSpec("RadioPortUser", "Scriptname RadioPortUser\n" +
            "Float Property Heard Auto\nBool Property WasOn Auto\nBool Property OffAfter Auto\nBool Property InRange Auto\nBool Property OutOfBand Auto\n" +
            "Event OnInit()\n  Sound.SetInstanceVolume(7, 0.5)\n  Sound.SetInstanceVolume(0, 0.5)\n" +
            "  WasOn = Game.IsPlayerRadioOn()\n  Heard = Game.GetPlayerRadioFrequency()\n  Game.TurnPlayerRadioOn(False)\n" +
            "  OffAfter = Game.IsPlayerRadioOn()\n  Game.TurnPlayerRadioOn()\n" +
            "  InRange = Game.IsPlayerInRadioRange(95.0)\n  OutOfBand = Game.IsPlayerInRadioRange(88.0)\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), sound, game, user));
        var sink = new RecordingSink();
        sink.PlayerRadio.Register(new RadioStationFacts(Modifier, Other, 95.0, 100.0, 200.0));
        sink.PlayerRadio.Tune(Modifier);
        CoreServiceAdoption.Enable(host, Services(new InputLayerService(), new AudioVisualService(sink)));

        var instance = host.Attach("RadioPortUser", new Dictionary<string, PapyrusValue>());
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Assert.Equal([("volume", null, 7.5), ("stations", null, 0), ("stations", null, 0)], sink.Calls);
        foreach (var (property, expected) in new (string, object)[] { ("WasOn", true), ("Heard", 95.0), ("OffAfter", false), ("InRange", true), ("OutOfBand", false) })
        {
            Assert.True(host.TryReadScalarProperty(instance, property, out var value));
            Assert.Equal(expected.ToString(), value?.ToString());
        }
        Assert.Equal(Modifier, sink.PlayerRadio.Tuned);
    }

    [Fact]
    public void ScriptSoundVolumeReachesOnlyLiveSounds()
    {
        var handles = new ScriptSoundHandles();
        var level = new RecordingLevel();
        var id = handles.Add(() => { }, level);
        Assert.True(handles.SetVolume(id, 0.25f));
        Assert.False(handles.SetVolume(id, float.NaN));
        Assert.True(handles.Stop(id));
        Assert.False(handles.SetVolume(id, 1f));
        Assert.Equal([0.25f], level.Levels);
        Assert.Equal(0f, ScriptSoundHandles.GainDb(1f));
        Assert.Equal(-80f, ScriptSoundHandles.GainDb(0f), 3);
    }

    private sealed class RecordingLevel : IScriptSoundLevel
    {
        public readonly List<float> Levels = new();

        public void SetVolume(float volume) => Levels.Add(volume);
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
    public void AdoptedSoundPlayMusicTypeAndFadeOutGameMatchLegacyTolerance()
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
        var chargen = new ChargenHostContext { MoveTo = (_, _, _) => true, Log = _ => { } };
        var state = new OpenCommonwealth.Services.Papyrus.Session.LiveScriptHostState(null!, null!, null!, null!, null!, null!, null!, null!, () => chargen);
        CoreServiceNativeAdapters.AddMusic(decliningAv, state, modifierKey);
        CoreServiceNativeAdapters.RemoveMusic(decliningAv, state, modifierKey);
        Assert.Equal(["MusicType.Add", "MusicType.Remove"], chargen.Silent.Names(SilentOutcome.CosmeticNoop));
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
    [InlineData("CallSetPlayerAiDriven", "Game.SetPlayerAIDriven", "player AI control")]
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
            "Function CallMergeWith()\n  RulesA.MergeWith(RulesB)\nEndFunction\n" +
            "Function CallSetLockLevel()\n  DoorRef.SetLockLevel(50)\nEndFunction\n" +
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

        Assert.Equal(2, RefuseServiceAdoption.Enable(host, Services()));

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
    public void LiveStartupAndRelationNativesSucceedThroughGeneratedDispatch()
    {
        var gate = TestHosts.Gate((StartupNativeAdapters.SystemKey, "APPROXIMATED"), (ObjectStateNativeAdapters.SystemKey, "APPROXIMATED"));
        var user = new ScriptSpec("LiveStartupUser", "Scriptname LiveStartupUser\n" +
            "ObjectReference Property DoorRef Auto\n" +
            "Faction Property FacA Auto\n" +
            "Faction Property FacB Auto\n" +
            "Faction Property FacC Auto\n" +
            "InstanceNamingRules Property RulesA Auto\n" +
            "InstanceNamingRules Property RulesB Auto\n" +
            "Int Property ReadDifficulty Auto\n" +
            "Function RunLiveCalls()\n" +
            "  ReadDifficulty = Game.GetDifficulty()\n" +
            "  RulesA.MergeWith(RulesB)\n" +
            "  DoorRef.SetLockLevel(50)\n" +
            "  FacA.SetEnemy(FacB, True, False)\n" +
            "  FacA.SetAlly(FacC)\n" +
            "EndFunction\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(
            HostKind.Radicle,
            gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("InstanceNamingRules", "Form", "Function MergeWith(InstanceNamingRules aSource) native"),
            TestHosts.Stub("Faction", "Form",
                "Function SetEnemy(Faction akOther, Bool abSelfIsNeutralToOther = false, Bool abOtherIsNeutralToSelf = false) native",
                "Function SetAlly(Faction akOther, Bool abSelfIsFriendToOther = false, Bool abOtherIsFriendToSelf = false) native"),
            TestHosts.Stub("ObjectReference", "Form",
                "Function SetLockLevel(Int aiLockLevel) native",
                "Int Function GetLockLevel() native"),
            TestHosts.Stub("Game", null, "Int Function GetDifficulty() native global"),
            user));

        var legacyLogs = new List<string>();
        new StartupNativeAdapters(host, gate, new DisconnectedStartupHost(legacyLogs)).Bind(presentationOwnsImageSpace: true);
        new ObjectStateNativeAdapters(host, gate, new ObjectStateHostCallbacks(), legacyLogs.Add).Bind();

        var query = new WorldQueryService();
        query.RegisterCell("000010:Base.esm");
        query.RegisterReference("000502:Base.esm", new WorldQueryService.ReferenceState("000010:Base.esm", "000100:Base.esm", EngineTransform.Identity));
        var mutation = new WorldMutationService(query);
        var actors = new ActorStateService { Difficulty = 2 };
        var factions = new FactionService();
        var services = new EngineServicesContainer(
            query, mutation, actors, new ActorPresentationService(), factions,
            new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService());

        Assert.Equal(5, LiveStartupAndRelationAdoption.Enable(host, services));

        var instance = host.Attach("LiveStartupUser", new Dictionary<string, PapyrusValue>
        {
            ["DoorRef"] = PapyrusValue.FromObject(new EngineObjectReference("000502:Base.esm")),
            ["FacA"] = PapyrusValue.FromObject(new EngineObjectReference("000504:Base.esm")),
            ["FacB"] = PapyrusValue.FromObject(new EngineObjectReference("000505:Base.esm")),
            ["FacC"] = PapyrusValue.FromObject(new EngineObjectReference("000508:Base.esm")),
            ["RulesA"] = PapyrusValue.FromObject(new EngineObjectReference("000506:Base.esm")),
            ["RulesB"] = PapyrusValue.FromObject(new EngineObjectReference("000507:Base.esm")),
        });
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        var result = host.RunEvent(instance, "RunLiveCalls");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(host.TryReadScalarProperty(instance, "ReadDifficulty", out var diff));
        Assert.Equal(2, diff);
        Assert.Equal(50, query.GetLockLevel("000502:Base.esm"));
        Assert.True(mutation.HasMergedNamingRules("000506:Base.esm", "000507:Base.esm"));
        Assert.False(factions.AreFactionsEnemies("000504:Base.esm", "000505:Base.esm"));
        Assert.True(factions.AreFactionsEnemies("000505:Base.esm", "000504:Base.esm"));
        Assert.True(factions.AreFactionsAllies("000504:Base.esm", "000508:Base.esm"));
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
            "Scene[] Property ListedScenes Auto\n" +
            "Function StartBoth()\n" +
            "  FirstScene.Start()\n" +
            "  ListedScenes[0].ForceStart()\n" +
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
            ["ListedScenes"] = PapyrusValue.FromArray(new[] { PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(SceneTwo))) }),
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

        var script = RadicleNativeRegistry.GeneratedContext(NativeTargetKind.ScriptInstance, PapyrusValue.FromObject(instance), instance, services, false, null);
        var engine = RadicleNativeRegistry.GeneratedContext(NativeTargetKind.EngineObject, PapyrusValue.FromObject(new EngineObjectReference(Source)), null, services, false, null);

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
            var back = NativeReferenceKeys.FromEngineValue(EngineValue.FromReference(NativeReferenceKeys.Handle(shape)));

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

        var back = NativeReferenceKeys.FromEngineValue(EngineValue.FromArray(handles));

        Assert.Equal(PapyrusValueKind.Array, back.Kind);
        Assert.Equal(shapes.Length + 1, back.Elements!.Count);
        for (var index = 0; index < shapes.Length; index++) Assert.Equal(shapes[index], back.Elements[index].Reference);
        Assert.Equal(PapyrusValueKind.None, back.Elements[shapes.Length].Kind);
        Assert.Equal(PapyrusValueKind.None, NativeReferenceKeys.FromEngineValue(EngineValue.FromReference(EngineRefHandle.Empty)).Kind);
        Assert.Equal(PapyrusValueKind.None, NativeReferenceKeys.FromEngineValue(EngineValue.None).Kind);
    }

    [Fact]
    public void AHandleWithoutAnOwnerKindStillComesBackAsAPlainKeyAndTheNewFieldsStayOutOfEquality()
    {
        var plain = NativeReferenceKeys.FromEngineValue(EngineValue.FromReference(new EngineRefHandle(Filled, Held, FormOwner: false) { Identity = "kept" }));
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
            PapyrusValue.FromObject(new EngineObjectReference(unfilledAlias) { ScriptType = "ReferenceAlias" }), null, services, unresolved: true, caller: null);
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
