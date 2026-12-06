namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class DialogueAdoptionPortTests : HostFixture
{
    private const string QuestKey = "000800:Lane.esp";
    private const string BareQuest = "000801:Lane.esp";
    private const string UnreadQuest = "000802:Lane.esp";
    private const string Root = "000A00:Lane.esp";
    private const string Mid = "000A01:Lane.esp";
    private const string Leaf = "000A02:Lane.esp";
    private const string Stray = "000A03:Lane.esp";
    private const string LoopA = "000A04:Lane.esp";
    private const string LoopB = "000A05:Lane.esp";
    private const string Unread = "000A06:Lane.esp";
    private static readonly string[] Quests = { QuestKey, BareQuest, UnreadQuest };
    private static readonly string[] Places = { Root, Mid, Leaf, Stray, LoopA, Unread };
    private const string SceneKey = "000A00:Dialogue.esp";
    private const string Vendor = "000C01:Dialogue.esp";
    private const string Stranger = "000C02:Dialogue.esp";
    private const string KnownInfo = "000D01:Dialogue.esp";
    private const string OtherInfo = "000D02:Dialogue.esp";
    private const string OwnedPackage = "000E01:Dialogue.esp";
    private const string FreePackage = "000E02:Dialogue.esp";
    private const string UnreadPackage = "000E03:Dialogue.esp";
    private static readonly string[] Infos = { KnownInfo, OtherInfo };
    private static readonly string[] Packages = { OwnedPackage, FreePackage, UnreadPackage };

    private sealed class FakeDialogue(bool talking) : IDialogueNativeHost
    {
        public List<string> Calls { get; } = new();

        public void ShowBarter(string actor)
        {
            if (actor == Stranger) throw new InvalidOperationException("no vendor chest");
            Calls.Add($"barter {actor}");
        }

        public void OpenInventory(string actor, bool force) => Calls.Add($"inventory {actor} force={force}");

        public bool IsInDialogueWithPlayer(string actor) => talking && actor == Vendor;

        public string? DialogueTargetOf(string actor)
        {
            Calls.Add($"target {actor}");
            return actor == Vendor ? Stranger : null;
        }

        public void StartDialogueCamera(string? target) => Calls.Add($"camera-start {target ?? "none"}");

        public void StopDialogueCamera() => Calls.Add("camera-stop");
    }

    private sealed class StubWorld : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => alias == 1 ? Vendor : null;

        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.NoLine, 0, "");

        public void StopSpeech(string context, string actor) { }

        public PackageResult BeginPackage(string context, string package, string? actor) => new(true, "");

        public void EndPackage(string package, string? actor, object? invocation) { }

        public bool SetStage(string quest, int stage) => true;
    }

    private sealed class FakeTopics : ITopicInfoQuestSource
    {
        public List<string> Asked { get; } = new();

        public string? OwningQuestOfInfo(string info)
        {
            Asked.Add(info);
            return info == KnownInfo ? QuestKey : null;
        }
    }

    private sealed class FakeRecords : IQuestRecordSource
    {
        private static readonly Dictionary<string, string?> Parents = new()
        {
            [Root] = null, [Mid] = Root, [Leaf] = Mid, [Stray] = null, [LoopA] = LoopB, [LoopB] = LoopA,
        };

        public List<string> Reads { get; } = new();

        public bool TryHasObjective(string quest, int objective, out bool has)
        {
            Reads.Add($"objective {quest} {objective}");
            has = quest == QuestKey && (objective == 10 || objective == 20);
            return quest != UnreadQuest;
        }

        public bool TryParentLocation(string location, out string? parent)
        {
            Reads.Add($"parent {location}");
            return Parents.TryGetValue(location, out parent);
        }

        public bool TryOwningQuest(string package, out string? quest)
        {
            Reads.Add($"owner {package}");
            quest = package == OwnedPackage ? QuestKey : null;
            return package != UnreadPackage;
        }
    }

    private sealed class Side
    {
        public Side(bool live)
        {
            Dialogue = new FakeDialogue(live);
            var def = new SceneDef(SceneKey, QuestKey, [new ScenePhaseDef(0, "Wait", null, null)],
                [new SceneActionDef("Timer#0", SceneActionKind.Timer, 1, 0, 0, false, null, 5)], null, null);
            Runtime = new SceneRuntime(key => key == SceneKey ? def : null, new StubWorld());
            if (!live) return;
            Assert.True(Runtime.Start(SceneKey).Outcome == SceneStartOutcome.Started);
            Runtime.Tick(0.1);
        }

        public FakeDialogue Dialogue { get; }
        public FakeRecords Records { get; } = new();
        public FakeTopics Topics { get; } = new();
        public SceneRuntime Runtime { get; }

        public bool HeldAfterAMinute()
        {
            Runtime.Tick(60);
            return Runtime.IsPlaying(SceneKey);
        }
    }

    private sealed record Run(bool Completed, string Failure, bool[] Reported, Side Ran, Side Idle, int Adopted, string[] Seen);

    private Run Play(bool adopt, string body, bool enableBeforeBind = false)
    {
        var reported = new List<bool>();
        var seen = new List<string>();
        var gate = TestHosts.Gate((DialogueNativeAdapters.SystemKey, "ENGINE_POLICY"), (QuestRecordNatives.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Scene", "Form", "Function Pause(Bool abPause) native"),
            TestHosts.Stub("Quest", "Form", "Bool Function HasObjective(Int aiObjective) native"),
            TestHosts.Stub("TopicInfo", "Form", "Quest Function GetOwningQuest() native"),
            TestHosts.Stub("Package", "Form", "Quest Function GetOwningQuest() native"),
            TestHosts.Stub("ObjectReference", "Form",
                "Bool Function IsInDialogueWithPlayer() native",
                "Scene Function GetCurrentScene() native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Function ShowBarterMenu() native",
                "Function OpenInventory(Bool abForceOpen = false) native",
                "Actor Function GetDialogueTarget() native",
                "Bool Function IsInScene() native"),
            TestHosts.Stub("Location", "Form", "Bool Function IsChild(Location akOther) native"),
            TestHosts.Stub("Game", null,
                "Function StartDialogueCameraOrCenterOnTarget(ObjectReference akCameraTarget = None) global native",
                "Function StopDialogueCamera(Bool abConsiderResume = false, Bool abSwitchingTo1stP = false) global native"),
            TestHosts.Stub("Probe", null,
                "Actor Function Vendor() global native",
                "Actor Function Stranger() global native",
                "Actor Function Alias() global native",
                "Scene Function Stage() global native",
                "Quest Function Q(Int i) global native",
                "Quest Function QuestAlias() global native",
                "Location Function L(Int i) global native",
                "TopicInfo Function Info(Int i) global native",
                "Package Function Pack(Int i) global native",
                "Function Seen(Form akForm) global native",
                "Function Report(Bool abValue) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n  Actor a = Probe.Vendor()\n" + body + "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Vendor"), _ => PapyrusValue.FromObject(new EngineObjectReference(Vendor) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Stranger"), _ => PapyrusValue.FromObject(new EngineObjectReference(Stranger) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Alias"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, 1)) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Stage"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForForm(SceneKey)) { ScriptType = "Scene" }));
        host.RegisterNative(new NativeId("Probe", "Q"), arguments => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForForm(Quests[arguments[0].Integer])) { ScriptType = "Quest" }));
        host.RegisterNative(new NativeId("Probe", "QuestAlias"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, 1)) { ScriptType = "Quest" }));
        host.RegisterNative(new NativeId("Probe", "L"), arguments => PapyrusValue.FromObject(
            new EngineObjectReference(Places[arguments[0].Integer]) { ScriptType = "Location" }));
        host.RegisterNative(new NativeId("Probe", "Info"), arguments => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForForm(Infos[arguments[0].Integer])) { ScriptType = "TopicInfo" }));
        host.RegisterNative(new NativeId("Probe", "Pack"), arguments => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForForm(Packages[arguments[0].Integer])) { ScriptType = "Package" }));
        host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
        {
            seen.Add(arguments[0].Reference is EngineObjectReference form ? $"{form.Identity}|{form.Owner?.Key}|{form.ScriptType}" : "none");
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Report"), arguments => { reported.Add(arguments[0].Flag); return PapyrusValue.None; });

        var legacy = new Side(!adopt);
        var service = new Side(adopt);
        var session = new GameSession(host, gate) { DialogueHost = service.Dialogue, QuestRecords = service.Records };
        session.RunInfoFragment(KnownInfo, InfoVmadParse.Failed("no script"), new InfoFragmentRow(true, "Absent", "Fragment_End"), null, QuestKey);
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(), new ActorPresentationService(),
            new FactionService(), new InputLayerService(), new InventoryService(),
            new LiveQuestSceneService(() => session, () => service.Runtime, () => null), new AudioVisualService(), new UiMenuService());

        var adopted = enableBeforeBind ? DialogueServiceAdoption.Enable(host, services) : 0;
        Assert.Equal(10, new DialogueNativeAdapters(host, gate, legacy.Topics, legacy.Dialogue, legacy.Runtime).Bind().Bound);
        Assert.Equal(3, new QuestRecordNatives(host, gate, legacy.Records).Bind().Bound);
        if (adopt) adopted = DialogueServiceAdoption.Enable(host, services);

        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        var failure = result.Completed ? "" : TestHosts.Describe(host, result);
        return adopt
            ? new Run(result.Completed, failure, reported.ToArray(), service, legacy, adopted, seen.ToArray())
            : new Run(result.Completed, failure, reported.ToArray(), legacy, service, adopted, seen.ToArray());
    }

    private (Run Generated, Run Legacy) Both(string body)
    {
        var generated = Play(true, body);
        var legacy = Play(false, body);
        Assert.Equal(13, generated.Adopted);
        Assert.Equal(legacy.Completed, generated.Completed);
        Assert.Equal(legacy.Reported, generated.Reported);
        Assert.Equal(legacy.Seen, generated.Seen);
        Assert.Empty(generated.Idle.Topics.Asked);
        Assert.Equal(legacy.Ran.Dialogue.Calls, generated.Ran.Dialogue.Calls);
        Assert.Empty(generated.Idle.Dialogue.Calls);
        Assert.Empty(legacy.Idle.Dialogue.Calls);
        Assert.Equal(legacy.Ran.Records.Reads, generated.Ran.Records.Reads);
        Assert.Empty(generated.Idle.Records.Reads);
        Assert.Empty(legacy.Idle.Records.Reads);
        return (generated, legacy);
    }

    [Fact]
    public void BarterAndInventoryReachTheDialogueHostThroughTheQuestSceneService()
    {
        var (generated, _) = Both("  a.ShowBarterMenu()\n  a.OpenInventory()\n  a.OpenInventory(true)\n");

        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal([$"barter {Vendor}", $"inventory {Vendor} force=False", $"inventory {Vendor} force=True"], generated.Ran.Dialogue.Calls);
    }

    [Fact]
    public void AnActorWithoutAVendorStopsTheScriptOnBothPaths()
    {
        var (generated, legacy) = Both("  Probe.Stranger().ShowBarterMenu()\n  a.ShowBarterMenu()\n");

        Assert.False(generated.Completed);
        Assert.Contains("no vendor chest", generated.Failure);
        Assert.Contains("no vendor chest", legacy.Failure);
        Assert.Empty(generated.Ran.Dialogue.Calls);
    }

    [Fact]
    public void DialogueStateIsReadFromTheServiceSideOnceAdopted()
    {
        var (generated, _) = Both("  Probe.Report(a.IsInDialogueWithPlayer())\n  Probe.Report(Probe.Stranger().IsInDialogueWithPlayer())\n");

        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal(new[] { true, false }, generated.Reported);
    }

    [Fact]
    public void TheDialogueCameraStartsOnTheGivenTargetOrWithNoneAndStops()
    {
        var (generated, _) = Both(
            "  Game.StartDialogueCameraOrCenterOnTarget(a)\n  Game.StartDialogueCameraOrCenterOnTarget()\n" +
            "  Game.StartDialogueCameraOrCenterOnTarget(None)\n  Game.StopDialogueCamera(true)\n  Game.StopDialogueCamera()\n");

        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal([$"camera-start {Vendor}", "camera-start none", "camera-start none", "camera-stop", "camera-stop"], generated.Ran.Dialogue.Calls);
    }

    [Fact]
    public void SceneMembershipIsReadFromTheServiceSideOnceAdopted()
    {
        var (generated, _) = Both("  Probe.Report(a.IsInScene())\n  Probe.Report(Probe.Stranger().IsInScene())\n");

        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal(new[] { true, false }, generated.Reported);
    }

    [Fact]
    public void PausingASceneHoldsItsTimerOnTheServiceSideUntilUnpaused()
    {
        var (held, heldLegacy) = Both("  Probe.Stage().Pause(true)\n");
        var (released, releasedLegacy) = Both("  Probe.Stage().Pause(true)\n  Probe.Stage().Pause(false)\n");

        Assert.True(held.Completed, held.Failure);
        Assert.True(released.Completed, released.Failure);
        Assert.True(held.Ran.HeldAfterAMinute());
        Assert.True(heldLegacy.Ran.HeldAfterAMinute());
        Assert.False(released.Ran.HeldAfterAMinute());
        Assert.False(releasedLegacy.Ran.HeldAfterAMinute());
        Assert.False(held.Idle.Runtime.IsPlaying(SceneKey));
    }

    [Fact]
    public void AQuestAliasReceiverOrTargetStaysOnTheLegacyBodyOnceAdopted()
    {
        var receiver = Play(true, "  Probe.Alias().ShowBarterMenu()\n");
        var target = Play(true, "  Game.StartDialogueCameraOrCenterOnTarget(Probe.Alias())\n");

        foreach (var run in new[] { receiver, target })
        {
            Assert.Equal(13, run.Adopted);
            Assert.False(run.Completed);
            Assert.Contains("QuestAlias", run.Failure);
            Assert.Empty(run.Ran.Dialogue.Calls);
            Assert.Empty(run.Idle.Dialogue.Calls);
        }
    }

    [Fact]
    public void HasObjectiveAnswersFromTheServiceSideRecordsWithTheSameClamp()
    {
        var (generated, _) = Both(
            "  Probe.Report(Probe.Q(0).HasObjective(10))\n  Probe.Report(Probe.Q(0).HasObjective(15))\n" +
            "  Probe.Report(Probe.Q(0).HasObjective(-5))\n  Probe.Report(Probe.Q(1).HasObjective(10))\n");

        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal(new[] { true, false, false, false }, generated.Reported);
        Assert.Contains($"objective {QuestKey} -1", generated.Ran.Records.Reads);
    }

    [Fact]
    public void AQuestWhoseObjectivesCannotBeReadStopsTheScriptOnBothPaths()
    {
        var (generated, legacy) = Both("  Probe.Report(Probe.Q(2).HasObjective(10))\n");

        Assert.False(generated.Completed);
        Assert.Contains("cannot be read from the records", generated.Failure);
        Assert.Contains("cannot be read from the records", legacy.Failure);
        Assert.NotEmpty(generated.Ran.Records.Reads);
    }

    [Fact]
    public void IsChildWalksTheParentChainOnTheServiceSide()
    {
        var (generated, _) = Both(
            "  Probe.Report(Probe.L(0).IsChild(Probe.L(2)))\n  Probe.Report(Probe.L(0).IsChild(Probe.L(1)))\n" +
            "  Probe.Report(Probe.L(1).IsChild(Probe.L(2)))\n  Probe.Report(Probe.L(2).IsChild(Probe.L(0)))\n" +
            "  Probe.Report(Probe.L(0).IsChild(Probe.L(3)))\n  Probe.Report(Probe.L(0).IsChild(Probe.L(0)))\n" +
            "  Probe.Report(Probe.L(0).IsChild(None))\n");

        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal(new[] { true, true, true, false, false, false, false }, generated.Reported);
        Assert.NotEmpty(generated.Ran.Records.Reads);
    }

    [Fact]
    public void ALoopingOrUnreadableParentChainStopsTheScriptOnBothPaths()
    {
        var (looping, loopingLegacy) = Both("  Probe.Report(Probe.L(0).IsChild(Probe.L(4)))\n");
        var (unread, unreadLegacy) = Both("  Probe.Report(Probe.L(0).IsChild(Probe.L(5)))\n");

        Assert.False(looping.Completed);
        Assert.Contains("loops", looping.Failure);
        Assert.Contains("loops", loopingLegacy.Failure);
        Assert.False(unread.Completed);
        Assert.Contains("cannot be read from the records", unread.Failure);
        Assert.Contains("cannot be read from the records", unreadLegacy.Failure);
        Assert.NotEmpty(looping.Ran.Records.Reads);
        Assert.NotEmpty(unread.Ran.Records.Reads);
    }

    [Fact]
    public void AQuestAliasReceiverStaysOnTheLegacyBodyOnceAdopted()
    {
        var run = Play(true, "  Probe.Report(Probe.QuestAlias().HasObjective(10))\n");

        Assert.Equal(13, run.Adopted);
        Assert.False(run.Completed);
        Assert.Contains("has no reference key", run.Failure);
        Assert.Empty(run.Ran.Records.Reads);
        Assert.Empty(run.Idle.Records.Reads);
    }

    [Fact]
    public void DialogueTargetAndCurrentSceneComeBackTypedFromTheServiceSide()
    {
        var (generated, legacy) = Both(
            "  Probe.Seen(a.GetDialogueTarget())\n  Probe.Seen(Probe.Stranger().GetDialogueTarget())\n" +
            "  Probe.Seen(a.GetCurrentScene())\n  Probe.Seen(Probe.Stranger().GetCurrentScene())\n");

        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal([$"{Stranger}||Actor", "none", $"{SceneKey}||Scene", "none"], generated.Seen);
        Assert.Equal([$"target {Vendor}", $"target {Stranger}"], generated.Ran.Dialogue.Calls);
        Assert.NotEmpty(legacy.Ran.Dialogue.Calls);
    }

    [Fact]
    public void ATopicInfoAnswersItsOwningQuestAsAFormOwnerFromTheSessionAndAnUnknownInfoStopsTheScript()
    {
        var (known, knownLegacy) = Both("  Probe.Seen(Probe.Info(0).GetOwningQuest())\n");
        var (unknown, unknownLegacy) = Both("  Probe.Seen(Probe.Info(1).GetOwningQuest())\n");
        var owner = PapyrusOwnerId.ForForm(QuestKey).Key;

        Assert.True(known.Completed, known.Failure);
        Assert.StartsWith($"{owner}|{owner}|", Assert.Single(known.Seen));
        Assert.Equal([KnownInfo], knownLegacy.Ran.Topics.Asked);
        Assert.False(unknown.Completed);
        Assert.Contains($"the owning quest of topic info {OtherInfo} is not known", unknown.Failure);
        Assert.Contains($"the owning quest of topic info {OtherInfo} is not known", unknownLegacy.Failure);
        Assert.Empty(unknown.Seen);
    }

    [Fact]
    public void APackageAnswersItsOwningQuestFromTheServiceSideRecordsOrNoneOrStopsTheScript()
    {
        var (read, _) = Both("  Probe.Seen(Probe.Pack(0).GetOwningQuest())\n  Probe.Seen(Probe.Pack(1).GetOwningQuest())\n");
        var (unread, unreadLegacy) = Both("  Probe.Seen(Probe.Pack(2).GetOwningQuest())\n");

        Assert.True(read.Completed, read.Failure);
        Assert.Equal([$"{QuestKey}||Quest", "none"], read.Seen);
        Assert.Equal([$"owner {OwnedPackage}", $"owner {FreePackage}"], read.Ran.Records.Reads);
        Assert.False(unread.Completed);
        Assert.Contains($"the owning quest of package {UnreadPackage} cannot be read from the records", unread.Failure);
        Assert.Contains($"the owning quest of package {UnreadPackage} cannot be read from the records", unreadLegacy.Failure);
    }

    [Fact]
    public void AQuestAliasReceiverKeepsTheTypedReturnNativesOnTheLegacyBody()
    {
        var run = Play(true, "  Probe.Seen(Probe.Alias().GetDialogueTarget())\n");

        Assert.Equal(13, run.Adopted);
        Assert.False(run.Completed);
        Assert.Contains("QuestAlias", run.Failure);
        Assert.Empty(run.Ran.Dialogue.Calls);
        Assert.Empty(run.Idle.Dialogue.Calls);
    }

    [Fact]
    public void EnablingBeforeTheLegacyBindersAdoptsNothing()
    {
        var run = Play(false, "  a.ShowBarterMenu()\n  Game.StopDialogueCamera()\n  Probe.Report(Probe.Q(0).HasObjective(20))\n", enableBeforeBind: true);

        Assert.Equal(0, run.Adopted);
        Assert.True(run.Completed, run.Failure);
        Assert.Equal([$"barter {Vendor}", "camera-stop"], run.Ran.Dialogue.Calls);
        Assert.Empty(run.Idle.Dialogue.Calls);
        Assert.Equal(new[] { true }, run.Reported);
        Assert.NotEmpty(run.Ran.Records.Reads);
        Assert.Empty(run.Idle.Records.Reads);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;
using Xunit;

public sealed class DialogueAndSceneNativeGapTests : HostFixture
{
    private const string Quest = "000800:Dialogue.esp";
    private const string Info = "000900:Dialogue.esp";
    private const string OtherInfo = "000901:Dialogue.esp";
    private const string Scene = "000A00:Dialogue.esp";
    private const string Base = "000C00:Dialogue.esp";
    private const string Vendor = "000C01:Dialogue.esp";
    private const string Stranger = "000C02:Dialogue.esp";
    private const string Player = "000014:Fallout4.esm";

    private static readonly ScriptSpec Form = TestHosts.Stub("Form");
    private static readonly ScriptSpec Probe = TestHosts.Stub("Probe", null, "Function Seen(Form akForm) global native", "Function Flag(Bool abValue) global native");

    private sealed class FakeDialogue : IDialogueNativeHost
    {
        public List<string> Calls { get; } = new();

        public string? InDialogueWith { get; set; }

        public void ShowBarter(string actor)
        {
            if (actor == Stranger) throw new InvalidOperationException("no vendor chest");
            Calls.Add($"barter {actor}");
        }

        public void OpenInventory(string actor, bool force) => Calls.Add($"inventory {actor} force={force}");

        public bool IsInDialogueWithPlayer(string actor) => actor == InDialogueWith;

        public string? DialogueTargetOf(string actor) => InDialogueWith is null ? null : actor == Player ? InDialogueWith : actor == InDialogueWith ? Player : null;

        public void StartDialogueCamera(string? target) => Calls.Add($"camera-start {target ?? "none"}");

        public void StopDialogueCamera() => Calls.Add("camera-stop");
    }

    private sealed class StubWorld : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => alias == 1 ? Vendor : alias == 2 ? Player : null;

        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.NoLine, 0, "");

        public void StopSpeech(string context, string actor) { }

        public PackageResult BeginPackage(string context, string package, string? actor) => new(true, "");

        public void EndPackage(string package, string? actor, object? invocation) { }

        public bool SetStage(string quest, int stage) => true;
    }

    private RadicleScriptHost Host(EvidenceGate gate, List<string?> seen, List<bool> flags, params ScriptSpec[] scripts)
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, [Form, Probe, .. scripts]));
        RegisterProbe(host, seen, flags);
        return host;
    }

    private static void RegisterProbe(RadicleScriptHost host, List<string?> seen, List<bool> flags)
    {
        host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
        {
            seen.Add(arguments[0].Reference is EngineObjectReference form ? form.Owner?.BaseFormKey ?? form.Identity : null);
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Flag"), arguments =>
        {
            flags.Add(arguments[0].Flag);
            return PapyrusValue.None;
        });
    }

    private static void Run(RadicleScriptHost host, ScriptInstance instance, string function, params PapyrusValue[] arguments)
    {
        var result = host.RunEvent(instance, function, arguments);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
    }

    private static PapyrusValue Reference(string key) => PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "Actor" });

    [Fact]
    public void ATopicInfoAnswersTheQuestTheDialogueLayerRanItUnderAndAnUnknownInfoStopsTheScript()
    {
        var gate = TestHosts.Gate((DialogueNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var seen = new List<string?>();
        var scripts = new[]
        {
            TestHosts.Stub("Quest", "Form"),
            TestHosts.Stub("TopicInfo", "Form", "Quest Function GetOwningQuest() native"),
            new ScriptSpec("Line",
                "Scriptname Line extends TopicInfo\n" +
                "Function Fragment_End()\n" +
                "  Quest owner = GetOwningQuest()\n" +
                "  Probe.Seen(owner)\n" +
                "EndFunction\n"),
        };
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, [Form, Probe, .. scripts]));
        RegisterProbe(host, seen, []);
        using var session = new GameSession(host, gate);
        var report = new DialogueNativeAdapters(host, gate, session).Bind();
        Assert.Equal(1, report.Bound);
        var parse = new InfoVmadParse("Line", Array.Empty<VmadValueShape>(), [new InfoFragmentRow(true, "Line", "Fragment_End")], null);

        var known = session.RunInfoFragment(Info, parse, parse.Rows[0], null, Quest);
        Assert.True(known.Completed, known.Detail);
        Assert.Equal([Quest], seen);
        Assert.Equal(Quest, session.OwningQuestOfInfo(Info.ToLowerInvariant()));

        var unknown = session.RunInfoFragment(OtherInfo, parse, parse.Rows[0], null);
        Assert.False(unknown.Completed);
        Assert.Contains("owning quest", unknown.Detail);
        Assert.Equal([Quest], seen);
        Assert.Null(session.OwningQuestOfInfo(OtherInfo));
    }

    [Fact]
    public void TheDialogueLayerRunningAnInfoFragmentRecordsItsQuestForTheNative()
    {
        var gate = TestHosts.Gate((DialogueNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var seen = new List<string?>();
        var scripts = new[]
        {
            TestHosts.Stub("Quest", "Form"),
            TestHosts.Stub("TopicInfo", "Form", "Quest Function GetOwningQuest() native"),
            new ScriptSpec("Line",
                "Scriptname Line extends TopicInfo\n" +
                "Function Fragment_End()\n" +
                "  Probe.Seen(GetOwningQuest())\n" +
                "EndFunction\n"),
        };
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, [Form, Probe, .. scripts]));
        RegisterProbe(host, seen, []);
        using var session = new GameSession(host, gate);
        new DialogueNativeAdapters(host, gate, session).Bind();
        var quest = new Radicle.Interop.FormKey("Dialogue.esp", 0x800);
        var info = new Radicle.Interop.FormKey("Dialogue.esp", 0x900);
        var parse = new InfoVmadParse("Line", Array.Empty<VmadValueShape>(), [new InfoFragmentRow(true, "Line", "Fragment_End")], null);
        var data = new OpenCommonwealth.Services.Dialogue.DialogueInfoData(info, null!, [], null, [], quest, false, new OpenCommonwealth.Services.Dialogue.InfoResult(null, null, true, null, parse));

        var outcomes = OpenCommonwealth.Services.Dialogue.QuestStageEffects.For(session).Run(data, true);

        Assert.Equal([quest.ToString()], seen);
        Assert.Equal(quest.ToString(), session.OwningQuestOfInfo(info.ToString()));
        Assert.Single(outcomes);
    }

    [Fact]
    public void WithoutADialogueHostOrSceneRuntimeOnlyTheTopicInfoNativeBinds()
    {
        var gate = TestHosts.Gate((DialogueNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Host(gate, [], [],
            TestHosts.Stub("TopicInfo", "Form", "Form Function GetOwningQuest() native"),
            TestHosts.Stub("Actor", "Form", "Function ShowBarterMenu() native"));
        using var session = new GameSession(host, gate);
        var report = new DialogueNativeAdapters(host, gate, session).Bind();
        Assert.Equal(1, report.Bound);
        Assert.DoesNotContain(report.Natives, outcome => outcome.Family.Native.Script is "Actor" or "Game" or "Scene");
    }

    [Fact]
    public void BarterInventoryAndDialogueStateReachTheDialogueHostAndAnActorWithoutAVendorStopsTheScript()
    {
        var gate = TestHosts.Gate((DialogueNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var seen = new List<string?>();
        var flags = new List<bool>();
        var host = Host(gate, seen, flags,
            TestHosts.Stub("ObjectReference", "Form", "Bool Function IsInDialogueWithPlayer() native"),
            TestHosts.Stub("Actor", "ObjectReference", "Function ShowBarterMenu() native", "Function OpenInventory(Bool abForceOpen = false) native", "Actor Function GetDialogueTarget() native"),
            new ScriptSpec("Talker",
                "Scriptname Talker extends Actor\n" +
                "Function Trade()\n" +
                "  ShowBarterMenu()\n" +
                "EndFunction\n" +
                "Function Look()\n" +
                "  OpenInventory()\n" +
                "  OpenInventory(true)\n" +
                "EndFunction\n" +
                "Function Ask()\n" +
                "  Probe.Flag(IsInDialogueWithPlayer())\n" +
                "  Probe.Seen(GetDialogueTarget())\n" +
                "EndFunction\n"));
        var dialogue = new FakeDialogue { InDialogueWith = Vendor };
        var report = new DialogueNativeAdapters(host, gate, new FakeSource(), dialogue).Bind();
        Assert.Equal(7, report.Bound);
        var vendor = host.Attach("Talker", owner: PapyrusOwnerId.ForPlacedReference(Base, Vendor));
        var stranger = host.Attach("Talker", owner: PapyrusOwnerId.ForPlacedReference(Base, Stranger));
        var player = host.Attach("Talker", owner: PapyrusOwnerId.ForPlacedReference(Base, Player));
        foreach (var instance in new[] { vendor, stranger, player }) Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Run(host, vendor, "Trade");
        Run(host, vendor, "Look");
        Run(host, vendor, "Ask");
        Run(host, stranger, "Ask");
        Run(host, player, "Ask");

        Assert.Equal([$"barter {Vendor}", $"inventory {Vendor} force=False", $"inventory {Vendor} force=True"], dialogue.Calls);
        Assert.Equal([true, false, false], flags);
        Assert.Equal([Player, null, Vendor], seen);
        var refused = host.RunEvent(stranger, "Trade");
        Assert.False(refused.Completed);
        Assert.Contains("no vendor chest", TestHosts.Describe(host, refused));
        Assert.Equal(3, dialogue.Calls.Count);
    }

    [Fact]
    public void TheDialogueCameraNativesStartOnTheGivenTargetOrWithNoneAndStop()
    {
        var gate = TestHosts.Gate((DialogueNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Host(gate, [], [],
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Game", null,
                "Function StartDialogueCameraOrCenterOnTarget(ObjectReference akCameraTarget = None) global native",
                "Function StopDialogueCamera(Bool abConsiderResume = false, Bool abSwitchingTo1stP = false) global native"),
            new ScriptSpec("Director",
                "Scriptname Director\n" +
                "Function Frame(ObjectReference akTarget)\n" +
                "  Game.StartDialogueCameraOrCenterOnTarget(akTarget)\n" +
                "  Game.StartDialogueCameraOrCenterOnTarget()\n" +
                "  Game.StopDialogueCamera(true)\n" +
                "EndFunction\n"));
        var dialogue = new FakeDialogue();
        new DialogueNativeAdapters(host, gate, new FakeSource(), dialogue).Bind();
        var director = host.Attach("Director");
        Assert.True(host.Initialize(director).Completed, director.Failure);

        Run(host, director, "Frame", Reference(Vendor));

        Assert.Equal([$"camera-start {Vendor}", "camera-start none", "camera-stop"], dialogue.Calls);
    }

    [Fact]
    public void AnActorIsInTheSceneItsAliasesPlayAndAPausedSceneKeepsItsTimerUntilUnpaused()
    {
        var gate = TestHosts.Gate((DialogueNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var seen = new List<string?>();
        var flags = new List<bool>();
        var host = Host(gate, seen, flags,
            TestHosts.Stub("Scene", "Form", "Function Pause(Bool abPause) native"),
            TestHosts.Stub("ObjectReference", "Form", "Scene Function GetCurrentScene() native"),
            TestHosts.Stub("Actor", "ObjectReference", "Bool Function IsInScene() native"),
            new ScriptSpec("Member",
                "Scriptname Member extends Actor\n" +
                "Function Where()\n" +
                "  Probe.Flag(IsInScene())\n" +
                "  Probe.Seen(GetCurrentScene())\n" +
                "EndFunction\n"),
            new ScriptSpec("Stage",
                "Scriptname Stage extends Scene\n" +
                "Function Hold(Bool abPause)\n" +
                "  Pause(abPause)\n" +
                "EndFunction\n"));
        var def = new SceneDef(Scene, Quest, [new ScenePhaseDef(0, "Wait", null, null)],
            [new SceneActionDef("Timer#0", SceneActionKind.Timer, 1, 0, 0, false, null, 5)], null, null);
        var runtime = new SceneRuntime(key => key == Scene ? def : null, new StubWorld());
        var report = new DialogueNativeAdapters(host, gate, new FakeSource(), null, runtime).Bind();
        Assert.Equal(4, report.Bound);
        var inside = host.Attach("Member", owner: PapyrusOwnerId.ForPlacedReference(Base, Vendor));
        var outside = host.Attach("Member", owner: PapyrusOwnerId.ForPlacedReference(Base, Stranger));
        var stage = host.Attach("Stage", owner: PapyrusOwnerId.ForForm(Scene));
        foreach (var instance in new[] { inside, outside, stage }) Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Run(host, inside, "Where");
        Run(host, outside, "Where");
        Assert.Equal([false, false], flags);
        Assert.Equal([null, null], seen);

        Assert.True(runtime.Start(Scene).Outcome == SceneStartOutcome.Started);
        flags.Clear();
        seen.Clear();
        Run(host, inside, "Where");
        Run(host, outside, "Where");
        Assert.Equal([true, false], flags);
        Assert.Equal([Scene, null], seen);

        runtime.Tick(0.1);
        Run(host, stage, "Hold", PapyrusValue.FromBool(true));
        runtime.Tick(60);
        Assert.True(runtime.IsPlaying(Scene));
        Run(host, stage, "Hold", PapyrusValue.FromBool(false));
        runtime.Tick(4.0);
        Assert.True(runtime.IsPlaying(Scene));
        runtime.Tick(1.5);
        Assert.False(runtime.IsPlaying(Scene));
        Assert.True(runtime.ReportOf(Scene)!.Completed);
    }

    [Fact]
    public void AnUnpausedSceneFinishesItsTimerWithoutTheNative()
    {
        var def = new SceneDef(Scene, Quest, [new ScenePhaseDef(0, "Wait", null, null)],
            [new SceneActionDef("Timer#0", SceneActionKind.Timer, 1, 0, 0, false, null, 5)], null, null);
        var runtime = new SceneRuntime(key => key == Scene ? def : null, new StubWorld());
        runtime.Start(Scene);
        runtime.Tick(0.1);
        runtime.Tick(60);
        Assert.False(runtime.IsPlaying(Scene));
        Assert.False(runtime.Pause(Scene, true));
        Assert.Null(runtime.SceneOf(Vendor));
    }

    private sealed class FakeSource : ITopicInfoQuestSource
    {
        public string? OwningQuestOfInfo(string info) => info == Info ? Quest : null;
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Tests;
using Radicle.Interop;
using QuestAliasKind = Radicle.Interop.Native.QuestAliasKind;
using QuestFillType = Radicle.Interop.Native.QuestFillType;
using Xunit;

public sealed class QuestDialogueNativesTests : HostFixture
{
    private const string Quest = "000800:Quests.esp";
    private const string Info = "000900:Quests.esp";
    private const string Location = "000A00:Quests.esp";
    private const string Keyword = "000B00:Quests.esp";
    private const string Base = "000C00:Quests.esp";
    private const string RefA = "000C01:Quests.esp";
    private const string RefB = "000C02:Quests.esp";
    private const string RefC = "000C03:Quests.esp";
    private const string RefD = "000C04:Quests.esp";

    private static readonly ScriptSpec Form = TestHosts.Stub("Form");
    private static readonly ScriptSpec Probe = TestHosts.Stub("Probe", null, "Function Seen(Form akForm) global native");

    private sealed class Locations : IAliasLocationSource
    {
        public bool TryLocationOfAlias(string quest, int alias, out string? location)
        {
            location = alias == 3 ? Location : null;
            return quest == Quest && alias is 3 or 4;
        }
    }

    private RadicleScriptHost Host(EvidenceGate gate, List<string?> seen, params ScriptSpec[] scripts)
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, [Form, Probe, .. scripts]));
        host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
        {
            seen.Add(arguments[0].Reference is EngineObjectReference form ? form.Owner?.BaseFormKey ?? form.Identity : null);
            return PapyrusValue.None;
        });
        return host;
    }

    private static T Read<T>(RadicleScriptHost host, ScriptInstance instance, string property)
    {
        Assert.True(host.TryReadScalarProperty(instance, property, out var value), property);
        return (T)Convert.ChangeType(value, typeof(T));
    }

    private static void Run(RadicleScriptHost host, ScriptInstance instance, string function, params PapyrusValue[] arguments)
    {
        var result = host.RunEvent(instance, function, arguments);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
    }

    [Fact]
    public void RandomIntCoversBothEndsOfTheRangeAndDefaultsToZeroThroughOneHundred()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var unit = 0.0;
        var host = Host(gate, [],
            TestHosts.Stub("Utility", null, "int Function RandomInt(int aiMin = 0, int aiMax = 100) global native"),
            new ScriptSpec("Roller",
                "Scriptname Roller\n" +
                "Int Property Rolled Auto\n" +
                "Int Property Plain Auto\n" +
                "Function Roll()\n" +
                "  Rolled = Utility.RandomInt(1, 6)\n" +
                "  Plain = Utility.RandomInt()\n" +
                "EndFunction\n" +
                "Function Backwards()\n" +
                "  Rolled = Utility.RandomInt(6, 1)\n" +
                "EndFunction\n"));
        var report = new CoreNativeAdapters(host, gate, () => unit, () => 3.0, () => "000014:Fallout4.esm", _ => { }).Bind();
        Assert.Contains(report.Natives, outcome => outcome.Family.Native == new NativeId("Utility", "RandomInt") && outcome.State == AdapterState.Bound);
        var roller = host.Attach("Roller");
        Assert.True(host.Initialize(roller).Completed, roller.Failure);

        foreach (var (roll, six, hundred) in new[] { (0.0, 1, 0), (0.5, 4, 50), (0.999, 6, 100), (1.0, 6, 100) })
        {
            unit = roll;
            Run(host, roller, "Roll");
            Assert.Equal(six, Read<int>(host, roller, "Rolled"));
            Assert.Equal(hundred, Read<int>(host, roller, "Plain"));
        }
        Assert.False(host.RunEvent(roller, "Backwards").Completed);
    }

    [Fact]
    public void GetNthLinkedRefWalksTheLinkThatManyTimesAndAnswersNoneWhenTheChainEnds()
    {
        var gate = TestHosts.Gate((ReferenceLinkNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var seen = new List<string?>();
        var host = Host(gate, seen,
            TestHosts.Stub("Keyword", "Form"),
            TestHosts.Stub("ObjectReference", "Form", "ObjectReference Function GetNthLinkedRef(int aiLinkedRef, Keyword apKeyword = None) native"),
            new ScriptSpec("Walker",
                "Scriptname Walker extends ObjectReference\n" +
                "Bool Property ZeroEqualsThePassedInReference Auto\n" +
                "Bool Property ZeroEqualsSelfKnownGap Auto\n" +
                "Bool Property PastTheEnd Auto\n" +
                "Function Walk(Keyword akKeyword, ObjectReference akSelf)\n" +
                "  ZeroEqualsThePassedInReference = GetNthLinkedRef(0) == akSelf\n" +
                "  ZeroEqualsSelfKnownGap = GetNthLinkedRef(0) == Self\n" +
                "  Probe.Seen(GetNthLinkedRef(0))\n" +
                "  Probe.Seen(GetNthLinkedRef(1))\n" +
                "  Probe.Seen(GetNthLinkedRef(2))\n" +
                "  Probe.Seen(GetNthLinkedRef(1, akKeyword))\n" +
                "  PastTheEnd = GetNthLinkedRef(3) == None && GetNthLinkedRef(2, akKeyword) == None\n" +
                "EndFunction\n" +
                "Function Behind()\n" +
                "  GetNthLinkedRef(-1)\n" +
                "EndFunction\n"));
        var links = new Dictionary<(string, string?), string> { [(RefA, null)] = RefB, [(RefB, null)] = RefC, [(RefA, Keyword)] = RefD };
        var report = new ReferenceLinkNativeAdapters(host, gate, (reference, keyword) => links.GetValueOrDefault((reference, keyword))).Bind();
        Assert.Contains(report.Natives, outcome => outcome.Family == ReferenceLinkNativeAdapters.GetNthFamily && outcome.State == AdapterState.Bound);
        var walker = host.Attach("Walker", owner: PapyrusOwnerId.ForPlacedReference(Base, RefA));
        Assert.True(host.Initialize(walker).Completed, walker.Failure);
        Run(host, walker, "Walk", PapyrusValue.FromObject(new EngineObjectReference(Keyword) { ScriptType = "Keyword" }), PapyrusValue.FromObject(new EngineObjectReference(RefA) { ScriptType = "ObjectReference" }));
        Assert.True(Read<bool>(host, walker, "ZeroEqualsThePassedInReference"));
        Assert.False(Read<bool>(host, walker, "ZeroEqualsSelfKnownGap"));
        Assert.Equal([RefA, RefB, RefC, RefD], seen);
        Assert.True(Read<bool>(host, walker, "PastTheEnd"));
        Assert.False(host.RunEvent(walker, "Behind").Completed);
    }

    [Fact]
    public void FailAllObjectivesFailsShownOpenObjectivesAndSkippingTheRestIsAnUnverifiedEngineChoice()
    {
        var gate = TestHosts.Gate();
        var host = Host(gate, [],
            TestHosts.Stub("Quest", "Form", "Function FailAllObjectives() native"),
            new ScriptSpec("Tracker",
                "Scriptname Tracker extends Quest\n" +
                "Function GiveUp()\n" +
                "  FailAllObjectives()\n" +
                "EndFunction\n"));
        var machine = new QuestStateMachine(gate);
        machine.Bind(host, [Quest]);
        machine.SetObjectiveDisplayed(Quest, 10);
        machine.SetObjectiveDisplayed(Quest, 20);
        machine.SetObjectiveCompleted(Quest, 20);
        machine.SetObjectiveCompleted(Quest, 30);
        machine.SetObjectiveDisplayed(Quest, 40);
        var changes = new List<QuestObjectiveChange>();
        machine.ObjectiveChanged += changes.Add;
        var tracker = host.Attach("Tracker", owner: PapyrusOwnerId.ForForm(Quest));
        Assert.True(host.Initialize(tracker).Completed, tracker.Failure);
        Run(host, tracker, "GiveUp");
        Assert.True(machine.IsObjectiveFailed(Quest, 10));
        Assert.True(machine.IsObjectiveFailed(Quest, 40));
        Assert.True(machine.IsObjectiveCompleted(Quest, 20));
        Assert.False(machine.IsObjectiveFailed(Quest, 20));
        Assert.False(machine.IsObjectiveFailed(Quest, 30));
        Assert.Equal([10, 40], changes.ConvertAll(change => change.Objective));
        Assert.All(changes, change => Assert.True(change.Failed && change.Displayed && !change.Completed));
    }

    [Fact]
    public void ALocationAliasAnswersItsLocationOrNoneOrRefusesAndATopicInfoOwningQuestIsNotBound()
    {
        var gate = TestHosts.Gate((AliasNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var seen = new List<string?>();
        var host = Host(gate, seen,
            TestHosts.Stub("Quest", "Form"), TestHosts.Stub("Location", "Form"), TestHosts.Stub("Alias"),
            TestHosts.Stub("LocationAlias", "Alias", "Location Function GetLocation() native"),
            TestHosts.Stub("TopicInfo", "Form", "Quest Function GetOwningQuest() native"),
            new ScriptSpec("Place",
                "Scriptname Place extends LocationAlias\n" +
                "Bool Property Empty Auto\n" +
                "Bool Property Remembered Auto\n" +
                "Bool Property SameAsTheLocationProperty Auto\n" +
                "Location Property Expected Auto\n" +
                "Function Remember(Location place)\n" +
                "  Expected = place\n" +
                "  Remembered = Expected != None\n" +
                "EndFunction\n" +
                "Function Ask()\n" +
                "  Location found = GetLocation()\n" +
                "  Empty = found == None\n" +
                "  SameAsTheLocationProperty = found == Expected\n" +
                "  Probe.Seen(found)\n" +
                "EndFunction\n"),
            new ScriptSpec("Line",
                "Scriptname Line extends TopicInfo\n" +
                "Function Ask()\n" +
                "  Probe.Seen(GetOwningQuest())\n" +
                "EndFunction\n"));
        var resolver = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), fill => fill.Target);
        var report = new AliasNativeAdapters(host, gate, resolver, key => new EngineObjectReference(key) { ScriptType = "ObjectReference" }) { Locations = new Locations() }.Bind();
        Assert.Equal(5, report.Bound);
        Assert.DoesNotContain(report.Natives, outcome => outcome.Family.Native.Script == "TopicInfo");
        var filled = host.Attach("Place", owner: PapyrusOwnerId.ForQuestAlias(Quest, 3));
        var unfilled = host.Attach("Place", owner: PapyrusOwnerId.ForQuestAlias(Quest, 4));
        var owned = host.Attach("Line", owner: PapyrusOwnerId.ForForm(Info));
        var unresolvable = host.Attach("Place", owner: PapyrusOwnerId.ForQuestAlias(Quest, 5));
        foreach (var instance in new[] { filled, unfilled, unresolvable, owned }) Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Run(host, filled, "Remember", PapyrusValue.FromObject(new EngineObjectReference(Location) { ScriptType = "Location" }));
        Run(host, filled, "Ask");
        Run(host, unfilled, "Ask");

        Assert.True(Read<bool>(host, filled, "Remembered"));
        Assert.True(Read<bool>(host, filled, "SameAsTheLocationProperty"));
        Assert.False(Read<bool>(host, filled, "Empty"));
        Assert.True(Read<bool>(host, unfilled, "Empty"));
        Assert.Equal([Location, null], seen);
        var unbound = host.RunEvent(owned, "Ask");
        Assert.False(unbound.Completed);
        Assert.Contains("GetOwningQuest", TestHosts.Describe(host, unbound));
        var refused = host.RunEvent(unresolvable, "Ask");
        Assert.False(refused.Completed);
        Assert.Contains("cannot be resolved", TestHosts.Describe(host, refused));
        Assert.Equal([Location, null], seen);
    }

    [Fact]
    public void TheAliasLocationIsReadFromRecordsAndAnUnreadableLocationAliasIsNotAnAnswer()
    {
        const string Plugin = "Owning.esp";
        var directory = Directory.CreateTempSubdirectory("garden-alias-location-");
        try
        {
            var path = Path.Combine(directory.FullName, Plugin);
            FormKey quest, stray, place;
            using (var file = PluginFile.Create(Plugin))
            {
                quest = file.CreateRecord("QUST", "OwningQuest");
                stray = file.CreateRecord("QUST", "OtherQuest");
                place = file.CreateRecord("LCTN", "OwnedPlace");
                Assert.True(file.SetSubrecordBytes(quest, "ANAM", BitConverter.GetBytes(0u)));
                Assert.True(file.AddQuestAlias(quest, new QuestAliasEdit(QuestAliasKind.Location, 2) { FillType = QuestFillType.SpecificLocation, Target = place }));
                Assert.True(file.AddQuestAlias(quest, new QuestAliasEdit(QuestAliasKind.Location, 3)));
                Assert.True(file.AddQuestAlias(quest, new QuestAliasEdit(QuestAliasKind.Location, 4) { FillType = QuestFillType.ExternalAliasLocation, Target = stray, FillAlias = 9 }));
                file.Write(path);
            }
            using var env = RadicleEnvironment.Load(new[] { path });

            var gate = TestHosts.Gate((AliasNativeAdapters.SystemKey, "ENGINE_POLICY"));
            var seen = new List<string?>();
            var host = Host(gate, seen,
                TestHosts.Stub("Quest", "Form"), TestHosts.Stub("Location", "Form"), TestHosts.Stub("Alias"),
                TestHosts.Stub("LocationAlias", "Alias", "Location Function GetLocation() native"),
                new ScriptSpec("Place",
                    "Scriptname Place extends LocationAlias\n" +
                    "Function Ask()\n" +
                    "  Probe.Seen(GetLocation())\n" +
                    "EndFunction\n"));
            var resolver = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), fill => fill.Target);
            new AliasNativeAdapters(host, gate, resolver, key => new EngineObjectReference(key)) { Locations = new RecordLocations(env) }.Bind();
            var noAlias = host.Attach("Place", owner: PapyrusOwnerId.ForQuestAlias(quest.ToString(), 1));
            var filled = host.Attach("Place", owner: PapyrusOwnerId.ForQuestAlias(quest.ToString(), 2));
            var unfilled = host.Attach("Place", owner: PapyrusOwnerId.ForQuestAlias(quest.ToString(), 3));
            var external = host.Attach("Place", owner: PapyrusOwnerId.ForQuestAlias(quest.ToString(), 4));
            var noQuest = host.Attach("Place", owner: PapyrusOwnerId.ForQuestAlias("000FFF:" + Plugin, 1));
            foreach (var instance in new[] { noAlias, filled, unfilled, external, noQuest }) Assert.True(host.Initialize(instance).Completed, instance.Failure);

            Run(host, filled, "Ask");
            Run(host, unfilled, "Ask");

            Assert.Equal([place.ToString(), null], seen);
            Assert.False(RadicleSceneSource.TryReadLocationAlias(env, quest.ToString(), 1, out _));
            Assert.False(host.RunEvent(noAlias, "Ask").Completed);
            Assert.False(host.RunEvent(external, "Ask").Completed);
            Assert.False(host.RunEvent(noQuest, "Ask").Completed);
            Assert.Equal(2, seen.Count);
        }
        finally { directory.Delete(true); }
    }

    private sealed class RecordLocations(RadicleEnvironment env) : IAliasLocationSource
    {
        public bool TryLocationOfAlias(string quest, int alias, out string? location) => RadicleSceneSource.TryReadLocationAlias(env, quest, alias, out location);
    }

    [Fact]
    public void WithoutALocationSourceTheAliasAdaptersBindOnlyTheReferenceNatives()
    {
        var gate = TestHosts.Gate((AliasNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Host(gate, []);
        var resolver = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), fill => fill.Target);
        var report = new AliasNativeAdapters(host, gate, resolver, key => new EngineObjectReference(key)).Bind();
        Assert.Equal(4, report.Bound);
        Assert.DoesNotContain(report.Natives, outcome => outcome.Family.Native.Script is "LocationAlias" or "TopicInfo");
    }
}
}
