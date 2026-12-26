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
        public List<string?> Aims { get; } = new();
        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => Speak(context, topic, actor, false);
        public SpeechResult Speak(string context, string topic, string? actor, bool inPlayersHead)
        {
            Calls.Add($"say|{context}|{topic}|{actor}|{inPlayersHead}");
            Aims.Add(OpenCommonwealth.Services.Dialogue.DialogueAim.Target);
            return new SpeechResult(SpeechStatus.Spoken, 1.5, "ok");
        }
        public SpeechResult SpeakCustom(string context, string keyword, string? actor, bool inPlayersHead = false)
        {
            Calls.Add($"saycustom|{context}|{keyword}|{actor}|{inPlayersHead}");
            Aims.Add(OpenCommonwealth.Services.Dialogue.DialogueAim.Target);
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
        public required IEngineServices Services { get; init; }
    }

    private static PapyrusValue RefObj(string key, string script) =>
        PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = script });

    private static PapyrusValue FormObj(string key, string script) =>
        PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(key)) { ScriptType = script });

    private static PapyrusValue AliasObj(int alias, string script) =>
        PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, alias)) { ScriptType = script });

    private Rig Build(bool adopt, bool allowBink = true, bool acceptStory = true, bool loaded3D = false, IActorPresentationHost? presentation = null)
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
                "Bool Function WaitForAnimationEvent(String asEventName) native",
                "Function Say(Topic akTopic, Actor akActorToSpeakAs = None, Bool abSpeakInPlayersHead = false, ObjectReference akTarget = None) native",
                "Function SayCustom(Keyword akKeyword, Actor akActorToSpeakAs = None, Bool abSpeakInPlayersHead = false, ObjectReference akTarget = None) native"),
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
            TestHosts.Stub("ScriptObject", null,
                "Bool Function RegisterForAnimationEvent(ObjectReference akSender, String asEventName) native"),
            new ScriptSpec("Swapper",
                "Scriptname Swapper extends ScriptObject\n" +
                "String Property DroppedEvent Auto\n" +
                "String Property HeardEvent Auto\n" +
                "Function Listen(String asEventName)\n" +
                "  RegisterForAnimationEvent(Probe.OtherActor(), asEventName)\n" +
                "EndFunction\n" +
                "Function Swap()\n" +
                "  Probe.OtherActor().SetHasCharGenSkeleton(true)\n" +
                "EndFunction\n" +
                "Event OnAnimationEventUnregistered(ObjectReference akSource, String asEventName)\n" +
                "  DroppedEvent = asEventName\n" +
                "  Listen(\"initiateStart\")\n" +
                "EndEvent\n" +
                "Event OnAnimationEvent(ObjectReference akSource, String asEventName)\n" +
                "  HeardEvent = asEventName\n" +
                "EndEvent\n"),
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
                "Function RunSayAt()\n" +
                "  Probe.FilledActor().Say(Probe.SpeakTopic(), None, false, Probe.OtherActor())\n" +
                "  Probe.FilledActor().SayCustom(Probe.SpeakKeyword(), akTarget = Probe.OtherActor())\n" +
                "EndFunction\n" +
                "Function RunSayAtUnfilled()\n" +
                "  Probe.FilledActor().Say(Probe.SpeakTopic(), None, false, Probe.UnfilledAlias())\n" +
                "EndFunction\n" +
                "Function RunSayAtNothing()\n" +
                "  SayAbout(None)\n" +
                "EndFunction\n" +
                "Function SayAbout(ObjectReference akAbout)\n" +
                "  Probe.FilledActor().SayCustom(Probe.SpeakKeyword(), akTarget = akAbout)\n" +
                "EndFunction\n" +
                "Function RunWave5bOnUnfilled()\n" +
                "  Probe.UnfilledAlias().SetHasCharGenSkeleton(true)\n" +
                "  ArchResult = Probe.UnfilledAlias().ChangeAnimArchetype()\n" +
                "  Probe.UnfilledAlias().ChangeAnimFaceArchetype()\n" +
                "  FlavorResult = Probe.UnfilledAlias().ChangeAnimFlavor()\n" +
                "  Probe.UnfilledAlias().SnapIntoInteraction()\n" +
                "  Probe.UnfilledAlias().SetOutfit(None)\n" +
                "EndFunction\n" +
                "Function RunWave5bOnFilled()\n" +
                "  ArchResult = Probe.FilledActor().ChangeAnimArchetype(Probe.SpeakKeyword())\n" +
                "  Probe.FilledActor().ChangeAnimFaceArchetype(Probe.SpeakKeyword())\n" +
                "  FlavorResult = Probe.FilledActor().ChangeAnimFlavor(Probe.SpeakKeyword())\n" +
                "  Probe.FilledActor().SnapIntoInteraction(Probe.OtherActor())\n" +
                "  Probe.FilledActor().SetOutfit(Probe.StoryLocation(), true)\n" +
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
            Presentation = presentation,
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
            Services = services,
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
        Assert.Equal(VmStopReason.Waiting, result.Reason);
        Assert.True(rig.Chargen.InCharGen);
        Assert.Equal(2, rig.Chargen.CharGenHudMode);
        Assert.True(rig.Chargen.IsSpecialMenuOpen);
        Assert.Single(rig.SpecialCompleters);
        rig.SpecialCompleters[0](new SpecialAllocationResult(new Dictionary<string, int>(), null, true));
        Assert.Equal(1, rig.Chargen.Tick(0.016));
        rig.Host.RunStep(10000);
        Assert.True(rig.Host.TryReadScalarProperty(rig.Instance, "LoadedResult", out var loaded));
        Assert.Equal(true, loaded);
        Assert.True(rig.Looks.IsOpen);
        Assert.Equal(new[] { 3 }, rig.LooksModes);
    }

    [Fact]
    public void ASkeletonChangeUnregistersAnimationEventsThenStartsTheNewGraph()
    {
        var rig = Build(adopt: true);
        Assert.True(rig.Host.TryRegisterGeneratedNative(new NativeId("ScriptObject", "RegisterForAnimationEvent"), rig.Services, NativeTargetKind.ScriptInstance));
        var swapper = rig.Host.Attach("Swapper");
        Assert.True(rig.Host.Initialize(swapper).Completed, swapper.Failure);
        Assert.True(rig.Host.RunEvent(swapper, "Listen", PapyrusValue.FromString("FirstPersonInitialized")).Completed);

        Assert.True(rig.Host.RunEvent(swapper, "Swap").Completed);
        rig.AnimationPlayback.SetCharGenSkeleton(OtherActorKey, false);
        Assert.Equal(0, rig.AnimationPlayback.Registered);
        Assert.Equal(1, rig.AnimationPlayback.Deliver(rig.Host, 0.0));
        Assert.True(rig.Host.TryReadScalarProperty(swapper, "DroppedEvent", out var dropped));
        Assert.Equal("FirstPersonInitialized", dropped);

        Assert.Equal(1, rig.AnimationPlayback.Deliver(rig.Host, 0.0));
        Assert.True(rig.Host.TryReadScalarProperty(swapper, "HeardEvent", out var heard));
        Assert.Equal("initiateStart", heard);

        rig.AnimationPlayback.SetCharGenSkeleton(OtherActorKey, false);
        Assert.Equal(1, rig.AnimationPlayback.Registered);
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
    public void SayAimsTheLineAtItsTargetOnlyWhileItIsChosen(bool adopt)
    {
        var rig = Build(adopt);

        foreach (var function in new[] { "RunSayAt", "RunSay", "RunSayAtNothing" })
        {
            var result = rig.Host.RunEvent(rig.Instance, function);
            Assert.True(result.Completed, TestHosts.Describe(rig.Host, result));
        }

        Assert.Equal(new[] { OtherActorKey, OtherActorKey, null, null, null }, rig.SceneWorld.Aims);
        Assert.Null(OpenCommonwealth.Services.Dialogue.DialogueAim.Target);
    }

    [Fact]
    public void SayStillSpeaksOnTheLegacyPathWhenItsTargetAliasIsUnfilled()
    {
        var rig = Build(false);

        var result = rig.Host.RunEvent(rig.Instance, "RunSayAtUnfilled");

        Assert.True(result.Completed, TestHosts.Describe(rig.Host, result));
        Assert.Equal(new string?[] { null }, rig.SceneWorld.Aims);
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

    private sealed class RecordingActorPresentation : IActorPresentationHost
    {
        public List<string> Calls { get; } = new();
        public bool ChangeAnimArchetype(string actor, string? keyword) { Calls.Add($"arch|{actor}|{keyword}"); return true; }
        public bool ChangeAnimFaceArchetype(string actor, string? keyword) { Calls.Add($"face|{actor}|{keyword}"); return true; }
        public bool ChangeAnimFlavor(string actor, string? keyword) { Calls.Add($"flavor|{actor}|{keyword}"); return true; }
        public bool SnapIntoInteraction(string actor, string target) { Calls.Add($"snap|{actor}|{target}"); return true; }
        public bool SetOutfit(string actor, string? outfit, bool sleep) { Calls.Add($"outfit|{actor}|{outfit}|{sleep}"); return true; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Wave5bActorPresentationHostRunsOnFilledAndSkipsUnfilledOnBothPaths(bool adopt)
    {
        var presentation = new RecordingActorPresentation();
        var rig = Build(adopt, presentation: presentation);

        var filled = rig.Host.RunEvent(rig.Instance, "RunWave5bOnFilled");
        Assert.True(filled.Completed, TestHosts.Describe(rig.Host, filled));
        Assert.True(rig.Host.TryReadScalarProperty(rig.Instance, "ArchResult", out var arch));
        Assert.Equal(true, arch);
        Assert.True(rig.Host.TryReadScalarProperty(rig.Instance, "FlavorResult", out var flavor));
        Assert.Equal(true, flavor);
        Assert.Equal(new[]
        {
            $"arch|{ActorKey}|{KeywordKey}",
            $"face|{ActorKey}|{KeywordKey}",
            $"flavor|{ActorKey}|{KeywordKey}",
            $"snap|{ActorKey}|{OtherActorKey}",
            $"outfit|{ActorKey}|{LocationKey}|True",
        }, presentation.Calls);
        Assert.DoesNotContain(rig.Logs, line => line.Contains("no actor presentation host"));

        presentation.Calls.Clear();
        var unfilled = rig.Host.RunEvent(rig.Instance, "RunWave5bOnUnfilled");
        Assert.True(unfilled.Completed, TestHosts.Describe(rig.Host, unfilled));
        Assert.Empty(presentation.Calls);
        Assert.True(rig.Host.TryReadScalarProperty(rig.Instance, "ArchResult", out var unfilledArch));
        Assert.Equal(false, unfilledArch);
        Assert.True(rig.Host.TryReadScalarProperty(rig.Instance, "FlavorResult", out var unfilledFlavor));
        Assert.Equal(false, unfilledFlavor);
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
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.BeginUtilityWait(1.0)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.TryBeginPlayBink("a", true, true, true, true, false)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.TryBeginWaitFor3DLoad(ActorKey, out _)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.TryPlayAnimationAndWait(ActorKey, "Open", "Opened", out _)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.TryPlayAnimationAndWait(ActorKey, "Open", "Opened", true, out _)).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.BeginStoryEventWait(KeywordKey, Array.Empty<EngineValue>())).Reason);
        Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => state.BeginMessageShow(MessageKey, null, [])).Reason);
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
    public void ARefusedSuspendCancelsTheNamedWaitThroughTheStateService()
    {
        var rig = Build();
        ((LiveScriptHostState)rig.Service).ReferenceAnimationsAdapterSource = () => new ReferenceAnimationNativeAdapters(null!, null!, rig.Animations);
        var door = EngineValue.FromReference(new EngineRefHandle(Door, null, FormOwner: false));
        var wait = Assert.Throws<NativeWait>(() => ScriptHostLatentNativeAdapters.WaitForAnimationEvent(
            rig.Service, new PapyrusNativeContext(EngineValue.None, null!), door, [EngineValue.FromString("Latch")]));

        wait.Refused!();

        Assert.False(rig.Animations.Post(Door, "", "Latch"));
    }

    [Fact]
    public void ASyncedPlayWithNoSecondReferenceSendsNothingAndAnswersFalse()
    {
        var rig = Build();
        ((LiveScriptHostState)rig.Service).ReferenceAnimationsAdapterSource = () => new ReferenceAnimationNativeAdapters(null!, null!, rig.Animations);
        var door = EngineValue.FromReference(new EngineRefHandle(Door, null, FormOwner: false));

        Assert.False(ScriptHostLatentNativeAdapters.PlaySyncedAnimationAndWaitSS(rig.Service, new PapyrusNativeContext(EngineValue.None, null!), door,
            [EngineValue.FromString("Open"), EngineValue.FromString("Opened"), EngineValue.None, EngineValue.FromString("Open"), EngineValue.FromString("Opened")]));

        Assert.Equal(0, rig.Animations.Playing);
    }

    [Fact]
    public void AParkedWaitTiesItsCallerThroughTheStateService()
    {
        var rig = Build();
        ((LiveScriptHostState)rig.Service).ReferenceAnimationsAdapterSource = () => new ReferenceAnimationNativeAdapters(null!, null!, rig.Animations);
        var door = EngineValue.FromReference(new EngineRefHandle(Door, null, FormOwner: false));
        var wait = Assert.Throws<NativeWait>(() => ScriptHostLatentNativeAdapters.WaitForAnimationEvent(
            rig.Service, new PapyrusNativeContext(EngineValue.None, null!), door, [EngineValue.FromString("Latch")]));
        var host = TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), TestHosts.Stub("Form"));

        wait.Parked!(ulong.MaxValue);
        rig.Animations.Deliver(host, 0);

        Assert.False(rig.Animations.Post(Door, "", "Latch"));
        TestHosts.Dispose(host);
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
