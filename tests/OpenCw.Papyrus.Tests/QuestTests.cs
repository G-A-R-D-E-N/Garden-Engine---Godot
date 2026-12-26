namespace OpenCw.Papyrus.Tests
{
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using QuestStartupInput = OpenCommonwealth.Services.Papyrus.Quest.QuestStartupInput;
using QuestRuntime = OpenCommonwealth.Services.Papyrus.Quest.QuestRuntime;
using OpenCommonwealth.Tests;
using Xunit;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Owners;
using System.Text;
using PluginFile = Radicle.Interop.PluginFile;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Save;
using System.Reflection;
using OpenCommonwealth.Core;
using OpenCommonwealth.Simulation.Services;
using GeSaveContainer = OpenCommonwealth.Services.GeSaveContainer;
using GeSaveStatus = OpenCommonwealth.Services.GeSaveStatus;
using OpenCommonwealth;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using System.IO;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using DialogueRules = OpenCommonwealth.Services.Dialogue.DialogueRules;
using FormKey = Radicle.Interop.FormKey;
using IQuestState = OpenCommonwealth.Services.Dialogue.IQuestState;
using QuestStateEntry = OpenCommonwealth.Services.Papyrus.Quest.QuestStateEntry;
using QuestStateSnapshot = OpenCommonwealth.Services.Papyrus.Quest.QuestStateSnapshot;
using SessionQuestState = OpenCommonwealth.Services.Dialogue.SessionQuestState;
using SessionRestore = OpenCommonwealth.Services.Papyrus.Session.SessionRestore;
using QuestScope = Radicle.Interop.Native.QuestScope;
using LifecycleProperty = OpenCommonwealth.Services.Papyrus.Vm.HostQuestProperty;

[Trait("Category", "RealData")]
public sealed class QuestFragmentRealTests
{
    private const string MeetQuest = "027411:Fallout4.esm";
    private const string MeetScene = "03467E:Fallout4.esm";

    private static readonly List<string> Removed = new();

    private sealed class World : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.Spoken, 1, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "override absent");
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => true;
    }

    [RealDataFact]
    public void TheMacCreadyMeetStageFiveFragmentRunsAndStartsTheMeetScene()
    {
        var data = RegistryCorpusRealTests.DataDirectory!;
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(data, "Fallout4.esm") });
        var input = RadicleQuestStartup.Build(environment).Single(row => row.Quest == MeetQuest);
        var archives = Fo4Data.Archives(data);
        using var scripts = OpenedScriptSet.Open(new[] { data }, archives);
        using var cache = new TempCache();
        ScriptCacheBuilder.Build(scripts, data, cache.Store, new[] { input });
        using var session = GameSessionLoader.Load(cache.Store);
        session.BindQuestNatives(session.QuestStartup.Select(row => row.Quest));
        var world = new World();
        var runtime = new SceneRuntime(key => RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(environment), key), world);
        new SceneNativeAdapters(session.Host, session.Gate, runtime, world, _ => { }).Bind();
        new AliasNativeAdapters(session.Host, session.Gate, new QuestAliasResolver(quest => RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(environment), quest), fill => fill.Target), key => new EngineObjectReference(key) { ScriptType = "Actor" }).Bind();
        new FactionNativeAdapters(session.Host, session.Gate, _ => false, _ => -1, (_, _) => true, _ => true, new LoggingActorFactions(Removed)).Bind();
        Assert.True(session.StartNewGame().Applied);
        for (var pump = 0; pump < 8; pump++) { session.RunQueuedFragments(); session.Host.RunStep(PapyrusHostDefaults.StepBudget); }
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(MeetQuest));

        Assert.True(session.QuestStages.Apply(MeetQuest, QuestNative.SetStage, 5));
        var ran = session.RunQueuedFragments();

        Assert.True(session.FragmentFailures.Count == 0, string.Join("; ", session.FragmentFailures));
        Assert.Equal(1, ran);
        Assert.True(runtime.IsPlaying(MeetScene));
        Assert.Single(Removed);
    }

    private sealed class LoggingActorFactions(List<string> removed) : IActorFactions
    {
        public int? Rank(string actor, string faction) => -1;

        public void SetRank(string actor, string faction, int rank) { }

        public void Leave(string actor, string faction) => removed.Add(actor + " " + faction);
    }
}

public sealed class QuestObjectiveSaveTests
{
    private const string Quest = "000800:Quests.esp";

    private static QuestStateMachine Machine() => new(TestHosts.Gate());

    [Fact]
    public void ObjectiveStatesSurviveSaveAndRestoreEvenWithoutOtherQuestState()
    {
        var machine = Machine();
        machine.SetObjectiveDisplayed(Quest, 10);
        machine.SetObjectiveDisplayed(Quest, 20);
        machine.SetObjectiveCompleted(Quest, 20);
        machine.SetObjectiveDisplayed(Quest, 30);
        machine.SetObjectiveFailed(Quest, 30);
        var sections = QuestStateSave.Sections(machine);
        var read = OpenCommonwealth.Services.GeSaveContainer.Read(OpenCommonwealth.Services.GeSaveContainer.Write(sections));
        Assert.Equal(OpenCommonwealth.Services.GeSaveStatus.Ok, read.Status);
        var restored = Machine();

        var refreshes = 0;
        var changes = 0;
        restored.StateRestored += () => refreshes++;
        restored.ObjectiveChanged += _ => changes++;
        restored.Restore(QuestStateSave.Read(read.Sections));
        Assert.Equal(1, refreshes);
        Assert.Equal(0, changes);

        Assert.True(restored.IsObjectiveDisplayed(Quest, 10));
        Assert.True(restored.IsObjectiveCompleted(Quest, 20));
        Assert.True(restored.IsObjectiveFailed(Quest, 30));
        Assert.Equal(sections[QuestStateSave.SectionName], QuestStateSave.Sections(restored)[QuestStateSave.SectionName]);
        restored.Restore(QuestStateSnapshot.Empty);
        Assert.Empty(restored.ObjectivesOf(Quest));
    }

    [Fact]
    public void NoOpObjectiveChangesDoNotCreateSaveState()
    {
        var machine = Machine();
        machine.SetObjectiveDisplayed(Quest, 10, false);
        machine.SetObjectiveCompleted(Quest, 20, false);
        machine.SetObjectiveFailed(Quest, 30, false);

        Assert.Empty(machine.ObjectivesOf(Quest));
        Assert.Empty(QuestStateSave.Sections(machine));
        Assert.Equal(0, machine.StageChanges);
    }

    [Fact]
    public void ObjectiveTransitionsAndForceDisplaySurviveSaveAndRestore()
    {
        var machine = Machine();
        var changes = new List<QuestObjectiveChange>();
        machine.ObjectiveChanged += changes.Add;
        machine.SetObjectiveDisplayed(Quest, 10);
        machine.SetObjectiveDisplayed(Quest, 10);
        machine.SetObjectiveDisplayed(Quest, 10, true, true);
        machine.SetObjectiveFailed(Quest, 10);
        machine.SetObjectiveCompleted(Quest, 10);
        machine.SetObjectiveDisplayed(Quest, 20);
        machine.SetObjectiveDisplayed(Quest, 20, false);

        var restored = Machine();
        restored.Restore(QuestStateSave.Read(QuestStateSave.Sections(machine)));
        Assert.True(restored.IsObjectiveDisplayed(Quest, 10));
        Assert.True(restored.IsObjectiveCompleted(Quest, 10));
        Assert.False(restored.IsObjectiveFailed(Quest, 10));
        Assert.False(restored.IsObjectiveDisplayed(Quest, 20));
        Assert.Equal(6, changes.Count);
    }

    [Fact]
    public void OlderSavesRemainReadableAndMalformedObjectivesAreRejected()
    {
        var old = "{\"version\":1,\"quests\":[{\"quest\":\"" + Quest + "\",\"done\":[]}]}";
        Assert.Null(Assert.Single(QuestStateSave.Deserialize(old).Quests).Objectives);
        Assert.Contains("\"version\": 3", QuestStateSave.Serialize(QuestStateSnapshot.Empty));
        Assert.Empty(QuestStateSave.Deserialize("{\"version\":2,\"quests\":[]}").Quests);
        var row = "{\"id\":10,\"displayed\":true,\"completed\":false,\"failed\":false}";
        var prefix = "{\"version\":1,\"quests\":[{\"quest\":\"" + Quest + "\",\"done\":[],\"objectives\":[";
        Assert.Throws<FormatException>(() => QuestStateSave.Deserialize(prefix + row + "," + row + "]}]}"));
        Assert.Throws<FormatException>(() => QuestStateSave.Deserialize(prefix + row.Replace("\"failed\":false", "\"failed\":1") + "]}]}"));
        Assert.Throws<FormatException>(() => QuestStateSave.Deserialize(prefix + row.Replace("\"completed\":false,\"failed\":false", "\"completed\":true,\"failed\":true") + "]}]}"));
    }
}

public sealed class QuestStartupBindingTests : HostFixture
{
    private const string QuestScriptSource =
        "Scriptname QuestScript\n" +
        "Int Property Count Auto\n" +
        "Float Property SignedZero Auto\n" +
        "Bool Property Flag Auto\n" +
        "String Property Text Auto\n" +
        "Form Property Link Auto\n" +
        "Function OnInit()\n" +
        "EndFunction\n";

    private static readonly string[] GateKeys =
    {
        QuestRuntime.StartupOrderingKey,
        QuestRuntime.FragmentTimingKey,
        QuestRuntime.AliasFillKey,
        "vmad.value_binding",
        "owner.engine_identity",
    };

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DecodedPropertiesAreBoundBeforeOnInitOnTheSharedHost(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate);
        host.Overrides = new ScriptOverrideRegistry(gate);
        IReadOnlyDictionary<string, PapyrusValue>? observed = null;
        host.Overrides.Register("QuestScript", "OnInit", 0, args =>
        {
            observed = args.Instance.Properties;
            return OverrideResult.Handled(PapyrusValue.None);
        });
        var runtime = new QuestRuntime(gate);
        var result = runtime.StartNewGame(new[] { Input() }, host);
        Assert.True(result.Applied);
        var instance = Assert.Single(runtime.InstancesFor("000800:QuestProbe.esp"));
        Assert.Same(instance, Assert.Single(host.Instances));
        Assert.Same(instance.Properties, observed);
        Assert.Equal(17, observed!["Count"].Integer);
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0d), BitConverter.DoubleToInt64Bits(observed["SignedZero"].Real));
        Assert.False(observed["Flag"].Flag);
        Assert.Equal("a text", observed["Text"].Text);
        Assert.Equal("000123:QuestProbe.esp", Assert.IsType<EngineObjectReference>(observed["Link"].Reference).Identity);
        Assert.Equal(1, result.Started);
        Assert.Equal(1, result.AttachedScripts);
    }

    public static IEnumerable<object[]> GateCases()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            foreach (var key in new[] { "vmad.value_binding", "owner.engine_identity" })
            {
                yield return new object[] { host[0], key };
            }
        }
    }

    public static IEnumerable<object[]> DefectCases()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            for (var defect = 0; defect < 7; defect++)
            {
                yield return new object[] { host[0], defect };
            }
        }
    }

    [Theory]
    [MemberData(nameof(DefectCases))]
    public void UnsupportedOrMalformedPropertiesBlockOnlyThatQuestBeforeAttachment(HostKind kind, int defect)
    {
        var input = Input();
        var properties = input.Metadata!.ScriptProperties.ToArray();
        properties[0] = defect switch
        {
            0 => properties[0] with { Type = 13, Value = properties[0].Value with { ElementCount = 2 } },
            1 => properties[0] with { Type = 6 },
            2 => properties[0] with { Value = properties[0].Value with { Integer = null } },
            3 => properties[0] with { Script = "UnattachedScript" },
            4 => properties[0] with { Name = properties[1].Name.ToUpperInvariant() },
            5 => properties[4] with { Value = properties[4].Value with { Alias = 3 } },
            _ => properties[3] with { Value = properties[3].Value with { Text = null } },
        };
        input = input with { Metadata = input.Metadata with { ScriptProperties = properties } };
        var gate = Gate();
        var host = Host(kind, gate);
        var runtime = new QuestRuntime(gate);
        var result = runtime.StartNewGame(new[] { Input() with { Quest = "000700:QuestProbe.esp" }, input }, host);
        Assert.True(result.Applied);
        var reason = Assert.Single(result.Reasons);
        Assert.StartsWith("000800:QuestProbe.esp: ", reason, StringComparison.Ordinal);
        if (defect == 3) Assert.Equal("000800:QuestProbe.esp: quest properties name an unattached script UnattachedScript", reason);
        Assert.Equal("000800:QuestProbe.esp", Assert.Single(result.Blocked).Quest);
        Assert.Equal(new[] { "000700:QuestProbe.esp" }, runtime.Started);
        Assert.Equal(ScriptLifecycle.Ready, Assert.Single(host.Instances).Lifecycle);
        Assert.Equal(1, runtime.AttachedScripts);
        Assert.Equal(1, runtime.BlockedQuests);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AQuestObjectPropertyWithNoResolvedReferenceBindsAsNone(HostKind kind)
    {
        var input = Input();
        var properties = input.Metadata!.ScriptProperties.ToArray();
        properties[4] = properties[4] with { Value = properties[4].Value with { ObjectKey = null } };
        input = input with { Metadata = input.Metadata with { ScriptProperties = properties } };
        var gate = Gate();
        var host = Host(kind, gate);
        var runtime = new QuestRuntime(gate);
        var result = runtime.StartNewGame(new[] { input }, host);
        Assert.True(result.Applied);
        var link = Assert.Single(runtime.InstancesFor("000800:QuestProbe.esp")).Properties["Link"];
        Assert.Equal(PapyrusValueKind.None, link.Kind);
        Assert.Null(link.Reference);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void QuestPropertyTextWithAnEmbeddedNulIsRefusedBeforeAttachment(HostKind kind)
    {
        var input = Input();
        var properties = input.Metadata!.ScriptProperties.ToArray();
        properties[3] = properties[3] with { Value = properties[3].Value with { Text = "a\0text" } };
        input = input with { Metadata = input.Metadata with { ScriptProperties = properties } };
        var gate = Gate();
        var host = Host(kind, gate);
        var runtime = new QuestRuntime(gate);
        var result = runtime.StartNewGame(new[] { input }, host);
        Assert.False(result.Applied);
        Assert.Contains("embedded NUL", string.Join("; ", result.Reasons), StringComparison.Ordinal);
        Assert.Empty(host.Instances);
        Assert.Equal(0, runtime.StartedQuests);
        Assert.Equal(0, runtime.AttachedScripts);
        Assert.Equal(1, runtime.BlockedQuests);
    }

    internal static QuestStartupInput Input() => new("000800:QuestProbe.esp", true, new[] { "QuestScript" }, 0, 0,
        "QuestProbe.esp", Metadata: new QuestStartupMetadata(new[]
        {
            Property("Count", 3, new QuestStartupValue(17, null, null, null, null, null, null, null)),
            Property("SignedZero", 4, new QuestStartupValue(null, BitConverter.SingleToInt32Bits(-0.0f), null, null, null, null, null, null)),
            Property("Flag", 5, new QuestStartupValue(null, null, false, null, null, null, null, null)),
            Property("Text", 2, new QuestStartupValue(null, null, null, "a text", null, null, null, null)),
            Property("Link", 1, new QuestStartupValue(null, null, null, null, 0x123, -1, null, "000123:QuestProbe.esp")),
        }, "", Array.Empty<QuestStartupProperty>(), Array.Empty<QuestStartupFragment>(), Array.Empty<int>(),
            Array.Empty<QuestStartupAliasScript>(), Array.Empty<QuestStartupProperty>()));

    private static QuestStartupProperty Property(string name, byte type, QuestStartupValue value) =>
        new("QuestScript", name, type, 1, value);

    internal static EvidenceGate Gate(string? refusedKey = null) => refusedKey is null
        ? TestHosts.Gate(GateKeys.Select(key => (key, "ENGINE_POLICY")).ToArray())
        : TestHosts.GateDenying(refusedKey, GateKeys);

    private IScriptHost Host(HostKind kind, EvidenceGate gate) =>
        Track(TestHosts.Create(kind, gate, new ScriptSpec("QuestScript", QuestScriptSource),
            TestHosts.Stub("Form")));

}

public sealed class QuestStateMachineTests : HostFixture
{
    private const string Quest = "000800:Quests.esp";
    private const string SecondQuest = "000801:Quests.esp";

    private static readonly (string Key, string Status)[] BaseRows =
    {
        (QuestStateMachine.LifecycleKey, "PROVEN"),
        (QuestStateMachine.SetActiveKey, "UNPROVEN"),
        (QuestRuntime.FragmentTimingKey, "UNPROVEN"),
        ("owner.engine_identity", "ENGINE_POLICY"),
    };

    private static readonly ScriptSpec[] Scripts =
    {
        TestHosts.Stub("Quest", null,
            "Function Start() native",
            "Function Stop() native",
            "Function Reset() native",
            "Function CompleteQuest() native",
            "Function SetActive(Bool abActive) native",
            "Function SetStage(Int aiStage) native"),
        TestHosts.Stub("QuestScript", null, "Function OnInit()\nEndFunction\n"),
    };

    private static readonly ScriptSpec[] StaticScripts =
    {
        TestHosts.Stub("Quest", null,
            "Function Start() global native",
            "Function Stop() native",
            "Function Reset() native",
            "Function CompleteQuest() native",
            "Function SetActive(Bool abActive) native",
            "Function SetStage(Int aiStage) native"),
        TestHosts.Stub("Probe", null, "Function Ping() global native"),
        TestHosts.Stub("Caller", null,
            "Function RunControl()\n  Probe.Ping()\nEndFunction\n" +
            "Function Run()\n  Quest.Start()\nEndFunction\n"),
    };

    private static readonly ScriptSpec QuestSource = TestHosts.Stub("QuestSource", null, "Quest Function Get() global native");

    private static ScriptSpec Caller(string target) => TestHosts.Stub("Caller", null,
        $"Function Run()\n  {target}\n  target.Start()\nEndFunction\n");

    private static VmResult RunCaller(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private static EvidenceGate Gate(params (string Key, string Status)[] extra) =>
        TestHosts.Gate(BaseRows.Concat(extra).ToArray());

    public static IEnumerable<object[]> HostCases() => TestHosts.HostKinds;

    [Fact]
    public void TheLifecycleTransitionsAreProven()
    {
        var machine = new QuestStateMachine(Gate());
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Quest));

        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.Equal(QuestState.Running, machine.StateOf(Quest));

        Assert.True(machine.Apply(Quest, QuestNative.Stop));
        Assert.Equal(QuestState.Stopped, machine.StateOf(Quest));

        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.CompleteQuest));
        Assert.Equal(QuestState.Running, machine.StateOf(Quest));
        Assert.True(machine.IsCompleted(Quest));

        Assert.True(machine.Apply(Quest, QuestNative.Reset));
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Quest));
    }

    [Fact]
    public void RunningQuestsListsOnlyTheQuestsStillRunningAfterARestore()
    {
        const string Other = "000801:Quests.esp";
        var machine = new QuestStateMachine(Gate());
        Assert.Empty(machine.RunningQuests());
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Other, QuestNative.Start));
        Assert.True(machine.Apply(Other, QuestNative.Stop));

        var restored = new QuestStateMachine(Gate());
        restored.Restore(machine.Capture());

        Assert.Equal(new[] { Quest }, restored.RunningQuests());
    }

    [Fact]
    public void AnIllegalTransitionIsRefused()
    {
        var machine = new QuestStateMachine(Gate());

        Assert.False(machine.Apply(Quest, QuestNative.CompleteQuest));
        Assert.False(machine.Apply(Quest, QuestNative.Stop));
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Quest));
    }

    [Fact]
    public void SetStageAppliesOnceTheTimingIsProven()
    {
        var gate = Gate((QuestRuntime.FragmentTimingKey, "PROVEN"));
        var machine = new QuestStateMachine(gate);

        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 20));
        Assert.Equal(20, machine.StageOf(Quest));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheNativeBindingsAreDeterministic(HostKind kind)
    {
        var gate = Gate();
        var first = new QuestStateMachine(gate).Bind(Track(TestHosts.Create(kind, gate, Scripts)), new[] { Quest });
        var second = new QuestStateMachine(gate).Bind(Track(TestHosts.Create(kind, gate, Scripts)), new[] { Quest });

        Assert.Equal(first.Natives, second.Natives);
        Assert.Equal(first.Bound, second.Bound);
        Assert.Equal(first.Blocked, second.Blocked);
    }

    [Fact]
    public void ReviewQuestBindingRefusesANoneReceiver()
    {
        var gate = Gate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, Scripts.Append(QuestSource).Append(
            TestHosts.Stub("Caller", null,
                "Function RunBound()\n  Quest target = QuestSource.Get()\n  target.Start()\nEndFunction\n" +
                "Function RunNone()\n  Quest target = None\n  target.Start()\nEndFunction\n")).ToArray()));
        host.RegisterNative(new NativeId("QuestSource", "Get"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Quest))));
        var machine = new QuestStateMachine(gate);
        machine.Bind(host, new[] { Quest });
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var bound = host.RunEvent(instance, "RunBound");
        Assert.True(bound.Completed, TestHosts.Describe(host, bound));
        Assert.Equal(QuestState.Running, machine.StateOf(Quest));
        var result = host.RunEvent(instance, "RunNone");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Contains(((RadicleScriptHost)host).UnboundNatives, native => native.Script == "None" && native.Function == "Start");
        Assert.Equal(QuestState.Running, machine.StateOf(Quest));
        Assert.Equal(0, machine.StageOf(Quest));
    }

    [Fact]
    public void ReviewQuestBindingRefusesAnUnboundFormOwnerInApplyNative()
    {
        var gate = Gate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, Scripts.Append(QuestSource)
            .Append(Caller("Quest target = QuestSource.Get()")).ToArray()));
        host.RegisterNative(new NativeId("QuestSource", "Get"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(SecondQuest))));
        var machine = new QuestStateMachine(gate);
        machine.Bind(host, new[] { Quest });

        var result = RunCaller(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Contains("the native needs a resolved, known Quest form owner", TestHosts.Describe(host, result),
            StringComparison.Ordinal);
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Quest));
        Assert.Equal(QuestState.NotStarted, machine.StateOf(SecondQuest));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ReviewQuestRebindingCannotOverwriteAnotherQuest(HostKind kind)
    {
        var gate = Gate();
        var host = Track(TestHosts.Create(kind, gate, Scripts.Append(QuestSource).Append(Caller("Quest target = QuestSource.Get()")).ToArray()));
        host.RegisterNative(new NativeId("QuestSource", "Get"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Quest))));
        var first = new QuestStateMachine(gate);
        var second = new QuestStateMachine(gate);
        first.Bind(host, new[] { Quest });
        var report = second.Bind(host, new[] { SecondQuest });
        var result = RunCaller(host);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(QuestState.Running, first.StateOf(Quest));
        Assert.Equal(QuestState.NotStarted, second.StateOf(SecondQuest));
        Assert.Equal(0, report.Bound);
    }

    [Fact]
    public void ReviewQuestBindingRefusesAmbiguousStaticOwnership()
    {
        var gate = Gate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, StaticScripts));
        host.RegisterNative(new NativeId("Probe", "Ping"), _ => PapyrusValue.None, NativeTargetKind.Static);
        var machine = new QuestStateMachine(gate);
        var report = machine.Bind(host, new[] { Quest, SecondQuest });
        Assert.Equal(6, report.Bound);
        Assert.Equal(0, report.Blocked);
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        Assert.True(host.RunEvent(instance, "RunControl").Completed, "a Static native called statically must succeed");
        var result = host.RunEvent(instance, "Run");

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Quest));
    }

}

public class WorkshopNpcScriptTests
{
    static ScriptAttachment Script(string name, params ScriptValue[] values) => new(name, values);

    static ScriptValue Flag(string name, string text) => new(name, ScriptValueKind.Bool, text, null);

    [Fact]
    public void NoWorkshopScriptIsNoSettler()
    {
        Assert.Equal(new WorkshopNpcFacts(false, false), WorkshopNpcScript.Read(new[] { Script("SomethingElse", Flag("bCommandable", "true")) }));
        Assert.Equal(new WorkshopNpcFacts(false, false), WorkshopNpcScript.Read(System.Array.Empty<ScriptAttachment>()));
    }

    [Theory]
    [InlineData("True", true)]
    [InlineData("true", true)]
    [InlineData("False", false)]
    [InlineData("maybe", false)]
    public void CommandableFollowsTheBoolProperty(string text, bool expected)
    {
        var facts = WorkshopNpcScript.Read(new[] { Script("workshopnpcscript", Flag("BCOMMANDABLE", text)) });

        Assert.Equal(new WorkshopNpcFacts(true, expected), facts);
    }

    [Fact]
    public void AMissingOrNonBoolPropertyIsNotCommandable()
    {
        Assert.Equal(new WorkshopNpcFacts(true, false), WorkshopNpcScript.Read(new[] { Script(WorkshopNpcScript.ScriptName) }));
        var text = new ScriptValue("bCommandable", ScriptValueKind.String, "true", null);
        Assert.Equal(new WorkshopNpcFacts(true, false), WorkshopNpcScript.Read(new[] { Script(WorkshopNpcScript.ScriptName, text) }));
    }
}

[Trait("Category", "RealData")]
public sealed class ThirdRailTriggerRealTests
{
    [RealDataFact]
    public void TheThirdRailTriggerSetsTheMacCreadyQuestStage()
    {
        var log = new StringBuilder();
        try { Run(log); }
        finally { Console.Error.WriteLine(log.ToString()); }
    }

    private static void Run(StringBuilder log)
    {
        var data = RegistryCorpusRealTests.DataDirectory!;
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(data, "Fallout4.esm") });
        var inputs = RadicleQuestStartup.Build(environment);
        var archives = Fo4Data.Archives(data);
        using var scripts = OpenedScriptSet.Open(new[] { data }, archives);
        using var temp = new TempCache();
        ScriptCacheBuilder.Build(scripts, data, temp.Store, inputs);
        using var session = GameSessionLoader.Load(temp.Store);
        session.BindQuestNatives(session.QuestStartup.Select(row => row.Quest));
        var start = session.StartNewGame();
        log.AppendLine($"startup applied={start.Applied} started={start.Started}");
        var core = new CoreNativeAdapters(session.Host, session.Gate, () => null, () => "000014:Fallout4.esm", m => log.AppendLine("core: " + m)).Bind();
        foreach (var n in core.Natives.Where(n => n.State != AdapterState.Bound)) log.AppendLine($"core not bound {n.Family.Native}: {n.Reason}");
        var deleted = new List<string>();
        var enable = new EnableNativeAdapters(session.Host, session.Gate, (_, _) => { }, deleted.Add).Bind();
        foreach (var n in enable.Natives.Where(n => n.State != AdapterState.Bound)) log.AppendLine($"enable not bound {n.Family.Native}: {n.Reason}");
        var form = new FormLookupNativeAdapters(session.Host, session.Gate, _ => null, _ => null).Bind();
        foreach (var n in form.Natives.Where(n => n.State != AdapterState.Bound)) log.AppendLine($"form not bound {n.Family.Native}: {n.Reason}");
        log.AppendLine("quest 027411 state " + session.QuestStages.StateOf("027411:Fallout4.esm") + " stage " + session.QuestStages.StageOf("027411:Fallout4.esm"));

        var area = PapyrusOwnerId.ForPlacedReference("03251C:Fallout4.esm", "03468C:Fallout4.esm");
        var player = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", "000014:Fallout4.esm");
        const string meta = "[{\"name\":\"defaultrefontriggerenter\",\"properties\":[{\"name\":\"PlayerTriggerOnly\",\"type\":\"Bool\",\"value\":\"true\"},{\"name\":\"StageToSet\",\"type\":\"Int\",\"value\":\"5\"},{\"name\":\"myQuest\",\"type\":\"Object\",\"value\":\"027411:Fallout4.esm\"}]}]";
        var attach = session.AttachReference("cell", area, meta);
        log.AppendLine($"attach refusal={attach.Refusal} ready={attach.Ready}");
        var host = (RadicleScriptHost)session.Host;
        var batch = session.Trigger(area, player, true, "Actor");
        log.AppendLine($"trigger delivered={batch.Delivered} refused={batch.Refused} nohandler={batch.NoHandler}");
        foreach (var o in batch.Outcomes) log.AppendLine($"outcome {o.Result} {o.Reason}");
        log.AppendLine("lastNativeFailure=" + host.LastNativeFailure);
        log.AppendLine("summary=" + host.LastFailureSummary);
        for (var i = 0; i < 8; i++) { session.RunQueuedFragments(); host.RunStep(10000); }
        log.AppendLine("quest 027411 state " + session.QuestStages.StateOf("027411:Fallout4.esm") + " stage " + session.QuestStages.StageOf("027411:Fallout4.esm") + " done5=" + session.QuestStages.StageDone("027411:Fallout4.esm", 5));
        Assert.True(session.QuestStages.StageDone("027411:Fallout4.esm", 5), log.ToString());
        Assert.Equal(1, batch.Delivered);
        Assert.Equal(0, batch.Refused);
        Assert.Equal(new[] { "03468C:Fallout4.esm" }, deleted.ToArray());
    }
}

public sealed class Mq101EvacuationAndVault111Tests : HostFixture
{
    [Fact]
    public void ElevatorArrivalsFireOnceForThePlayerAndForEachAliasFilledActor()
    {
        const string player = "000014:Fallout4.esm";
        const string mark = "00110010:Fallout4.esm";
        const string able = "00110011:Fallout4.esm";
        const string russell = "00110012:Fallout4.esm";
        const string quest = "01ED86:Fallout4.esm";
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "Function RegisterForDistanceLessThanEvent(ScriptObject akObj1, ScriptObject akObj2, Float afDistance) native",
                "Function UnregisterForDistanceEvents(ScriptObject akObj1, ScriptObject akObj2) native"),
            TestHosts.Stub("Form", "ScriptObject"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Game", null, "Actor Function GetPlayer() global native"),
            new ScriptSpec("ElevatorProbe",
                "Scriptname ElevatorProbe extends ScriptObject\n" +
                "ObjectReference Property Mark Auto\n" +
                "ObjectReference Property Able Auto\n" +
                "ObjectReference Property Russell Auto\n" +
                "Int Property Arrived Auto\n" +
                "Int Property PlayerArrived Auto\n" +
                "Function Register()\n" +
                "  RegisterForDistanceLessThanEvent(Game.GetPlayer(), Mark, 150.0)\n" +
                "  RegisterForDistanceLessThanEvent(Able, Mark, 250.0)\n" +
                "  RegisterForDistanceLessThanEvent(Russell, Mark, 250.0)\n" +
                "EndFunction\n" +
                "Event OnDistanceLessThan(ObjectReference akObj1, ObjectReference akObj2, Float afDistance)\n" +
                "  If akObj1 == Game.GetPlayer()\n" +
                "    PlayerArrived += 1\n" +
                "  EndIf\n" +
                "  UnregisterForDistanceEvents(akObj1, akObj2)\n" +
                "  Arrived += 1\n" +
                "EndEvent\n")));
        var registrations = new EventRegistrations();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(ScriptTimers.GameTimeHandlerName), registrations, new CustomEventRegistry(),
                () => null, () => null, () => null, () => null, () => null),
        };
        new CoreNativeAdapters(host, gate, () => null, () => player, _ => { }).Bind();
        ScriptEventServiceAdoption.Enable(host, services);
        var probe = host.Attach("ElevatorProbe", new Dictionary<string, PapyrusValue>
        {
            ["Mark"] = PapyrusValue.FromObject(new EngineObjectReference(mark) { ScriptType = "ObjectReference" }),
            ["Able"] = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(quest, 1)) { ScriptType = "ObjectReference" }),
            ["Russell"] = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(quest, 2)) { ScriptType = "ObjectReference" }),
        });
        Assert.True(host.Initialize(probe).Completed, probe.Failure);
        var registered = host.RunEvent(probe, "Register");
        Assert.True(registered.Completed, TestHosts.Describe(host, registered));

        var positions = new Dictionary<string, (double, double, double)>
        {
            [mark] = (0, 0, 0), [player] = (1000, 0, 0), [able] = (0, 1000, 0), [russell] = (0, 0, 1000),
        };
        var distances = new ReferenceDistanceEvents(registrations,
            key => positions.TryGetValue(key, out var at) ? at : null,
            key => new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", key)) { ScriptType = "Actor" },
            _ => { });
        Func<string, int, string?> alias = (_, id) => id == 1 ? able : russell;
        Assert.Equal(0, distances.Deliver(host, alias, 1));

        positions[able] = (0, 200, 0);
        positions[russell] = (0, 0, 200);
        Assert.Equal(2, distances.Deliver(host, alias, 1));
        positions[player] = (100, 0, 0);
        Assert.Equal(1, distances.Deliver(host, alias, 1));
        Assert.Equal(0, distances.Deliver(host, alias, 1));

        Assert.True(host.TryReadScalarProperty(probe, "Arrived", out var arrived));
        Assert.Equal("3", arrived!.ToString());
        Assert.True(host.TryReadScalarProperty(probe, "PlayerArrived", out var playerArrived));
        Assert.Equal("1", playerArrived!.ToString());
        Assert.Equal(0, registrations.Count);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void EnableParentAtomicActivationPropagatesAndQueriesIsDisabledIsEnabled(HostKind kind)
    {
        var gate = TestHosts.Gate((EnableNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var parentKey = "00110001:Fallout4.esm";
        var crowdKey = "00110002:Fallout4.esm";
        var preEvacKey = "00110003:Fallout4.esm";

        var overrides = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool EvalEnabled(string key)
        {
            if (overrides.TryGetValue(key, out var own)) return own;
            if (string.Equals(key, parentKey, StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(key, crowdKey, StringComparison.OrdinalIgnoreCase)) return EvalEnabled(parentKey);
            if (string.Equals(key, preEvacKey, StringComparison.OrdinalIgnoreCase)) return !EvalEnabled(parentKey);
            return true;
        }

        var log = new List<string>();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null,
                "Function Enable(bool abFadeIn = false) native",
                "Function Disable(bool abFadeOut = false) native",
                "Function EnableNoWait(bool abFadeIn = false) native",
                "Function DisableNoWait(bool abFadeOut = false) native",
                "bool Function IsDisabled() native",
                "bool Function IsEnabled() native"),
            TestHosts.Stub("Probe", null, "Function Record(string tag, bool value) global native"),
            new ScriptSpec("EvacEnableProbe",
                "Scriptname EvacEnableProbe\n" +
                "ObjectReference Property EvacParent Auto\n" +
                "ObjectReference Property CrowdMarker Auto\n" +
                "ObjectReference Property PreEvacMarker Auto\n" +
                "Function Run()\n" +
                "  Probe.Record(\"crowd-before\", CrowdMarker.IsDisabled())\n" +
                "  Probe.Record(\"preevac-before\", PreEvacMarker.IsEnabled())\n" +
                "  EvacParent.EnableNoWait()\n" +
                "  Probe.Record(\"crowd-after\", CrowdMarker.IsEnabled())\n" +
                "  Probe.Record(\"preevac-after\", PreEvacMarker.IsDisabled())\n" +
                "  EvacParent.DisableNoWait()\n" +
                "  Probe.Record(\"crowd-off\", CrowdMarker.IsDisabled())\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Record"), args =>
        {
            log.Add($"{args[0].Text}={args[1].Flag}");
            return PapyrusValue.None;
        });

        var report = new EnableNativeAdapters(
            host,
            gate,
            (key, enabled) => overrides[key] = enabled,
            key => overrides[key] = false,
            EvalEnabled).Bind();
        Assert.Equal(7, report.Bound);

        var instance = host.Attach("EvacEnableProbe", new Dictionary<string, PapyrusValue>
        {
            ["EvacParent"] = PapyrusValue.FromObject(new EngineObjectReference(parentKey) { ScriptType = "ObjectReference" }),
            ["CrowdMarker"] = PapyrusValue.FromObject(new EngineObjectReference(crowdKey) { ScriptType = "ObjectReference" }),
            ["PreEvacMarker"] = PapyrusValue.FromObject(new EngineObjectReference(preEvacKey) { ScriptType = "ObjectReference" }),
        });
        Assert.True(host.Initialize(instance).Completed);
        Assert.True(host.RunEvent(instance, "Run").Completed);

        Assert.Equal(
            new[]
            {
                "crowd-before=True",
                "preevac-before=True",
                "crowd-after=True",
                "preevac-after=True",
                "crowd-off=True",
            },
            log);
    }

    [Fact]
    public void TriggerAndTranslationCompletionReachDirectAndQuestAliasOwners()
    {
        var gate = TestHosts.Gate(
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("owner.engine_identity", "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));

        var hits = new List<string>();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("ReferenceAlias", null),
            TestHosts.Stub("Probe", null, "Function Hit(string tag) global native"),
            new ScriptSpec("ElevatorTriggerRefScript",
                "Scriptname ElevatorTriggerRefScript extends ObjectReference\n" +
                "Event OnTriggerEnter(ObjectReference akActionRef)\n" +
                "  Probe.Hit(\"direct-enter\")\n" +
                "EndEvent\n" +
                "Event OnTriggerLeave(ObjectReference akActionRef)\n" +
                "  Probe.Hit(\"direct-leave\")\n" +
                "EndEvent\n" +
                "Event OnTranslationComplete()\n" +
                "  Probe.Hit(\"direct-complete\")\n" +
                "EndEvent\n"),
            new ScriptSpec("MQ101ElevatorAliasScript",
                "Scriptname MQ101ElevatorAliasScript extends ReferenceAlias\n" +
                "Event OnTriggerEnter(ObjectReference akActionRef)\n" +
                "  Probe.Hit(\"alias-enter\")\n" +
                "EndEvent\n" +
                "Event OnTriggerLeave(ObjectReference akActionRef)\n" +
                "  Probe.Hit(\"alias-leave\")\n" +
                "EndEvent\n" +
                "Event OnTranslationComplete()\n" +
                "  Probe.Hit(\"alias-complete\")\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            hits.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });

        const string questKey = "01ED86:Fallout4.esm";
        const string triggerRefKey = "001A2B3C:Fallout4.esm";
        const string triggerBaseKey = "0000003B:Fallout4.esm";
        const string playerRefKey = "00000014:Fallout4.esm";
        const string playerBaseKey = "00000007:Fallout4.esm";

        var metadata = new QuestStartupMetadata(
            Array.Empty<QuestStartupProperty>(),
            "",
            Array.Empty<QuestStartupProperty>(),
            Array.Empty<QuestStartupFragment>(),
            new[] { 42 },
            new[] { new QuestStartupAliasScript(42, "MQ101ElevatorAliasScript") },
            Array.Empty<QuestStartupProperty>());
        var startup = new QuestStartupInput(questKey, true, Array.Empty<string>(), 0, 1, "Fallout4.esm", Metadata: metadata);

        using var session = new GameSession(host, gate, new[] { startup });
        session.ResolveQuestAlias = (quest, aliasId) =>
            string.Equals(quest, questKey, StringComparison.OrdinalIgnoreCase) && aliasId == 42
                ? triggerRefKey
                : null;
        session.BindQuestNatives(new[] { questKey });
        Assert.True(session.StartNewGame().Applied);

        var triggerOwner = PapyrusOwnerId.ForPlacedReference(triggerBaseKey, triggerRefKey);
        var playerOwner = PapyrusOwnerId.ForPlacedReference(playerBaseKey, playerRefKey);

        var refInstance = host.Attach("ElevatorTriggerRefScript", owner: triggerOwner);
        Assert.True(host.Initialize(refInstance).Completed);
        session.Events.Register(triggerOwner, refInstance);

        var enterBatch = session.Trigger(triggerOwner, playerOwner, entering: true, scriptType: "Actor");
        var leaveBatch = session.Trigger(triggerOwner, playerOwner, entering: false, scriptType: "Actor");
        var completionBatch = session.TranslationComplete(triggerOwner);

        Assert.Equal(2, completionBatch.Delivered);
        Assert.Equal(2, enterBatch.Delivered);
        Assert.Equal(2, leaveBatch.Delivered);
        Assert.Equal(new[] { "direct-enter", "alias-enter", "direct-leave", "alias-leave", "direct-complete", "alias-complete" }, hits);
    }

    [Fact]
    public void QuestStartSendsAliasInitOnceAndLoadReachesAnAliasWithNoReferenceScript()
    {
        var gate = TestHosts.Gate(
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("owner.engine_identity", "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"),
            (ActorEventFamilies.DirectKey, "ENGINE_POLICY"));

        var hits = new List<string>();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ReferenceAlias", null),
            TestHosts.Stub("Actor", null),
            TestHosts.Stub("Probe", null, "Function Hit(string tag) global native"),
            new ScriptSpec("MQ101SuitGiverAliasScript",
                "Scriptname MQ101SuitGiverAliasScript extends ReferenceAlias\n" +
                "Event OnAliasInit()\n" +
                "  Probe.Hit(\"alias-init\")\n" +
                "EndEvent\n" +
                "Event OnLoad()\n" +
                "  Probe.Hit(\"alias-load\")\n" +
                "EndEvent\n" +
                "Event OnUnload()\n" +
                "  Probe.Hit(\"alias-unload\")\n" +
                "EndEvent\n" +
                "Event OnDeath(Actor akKiller)\n" +
                "  Probe.Hit(\"alias-death\")\n" +
                "EndEvent\n" +
                "Event OnAliasShutdown()\n" +
                "  Probe.Hit(\"alias-shutdown\")\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            hits.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });

        const string questKey = "01ED86:Fallout4.esm";
        const string actorRefKey = "001A2B3C:Fallout4.esm";
        var metadata = new QuestStartupMetadata(
            Array.Empty<QuestStartupProperty>(),
            "",
            Array.Empty<QuestStartupProperty>(),
            Array.Empty<QuestStartupFragment>(),
            new[] { 42 },
            new[] { new QuestStartupAliasScript(42, "MQ101SuitGiverAliasScript") },
            Array.Empty<QuestStartupProperty>());
        var startup = new QuestStartupInput(questKey, true, Array.Empty<string>(), 0, 1, "Fallout4.esm", Metadata: metadata);

        using var session = new GameSession(host, gate, new[] { startup });
        session.ResolveQuestAlias = (_, aliasId) => aliasId == 42 ? actorRefKey : null;
        session.BindQuestNatives(new[] { questKey });
        Assert.True(session.StartNewGame().Applied);
        session.QuestStages.Apply(questKey, QuestNative.Start);

        Assert.Equal(new[] { "alias-init" }, hits);
        Assert.Contains(actorRefKey, session.AliasReferencesHandling("OnLoad"));

        var actor = PapyrusOwnerId.ForPlacedReference("0000003B:Fallout4.esm", actorRefKey);
        session.Lifecycle.TransitionLoad(new[] { actor });

        Assert.Equal(new[] { "alias-init", "alias-load" }, hits);

        Assert.Contains(actorRefKey, session.AliasReferencesHandling("OnUnload"));
        Assert.Empty(session.AliasReferencesHandling("OnHit"));
        session.Lifecycle.TransitionUnload(new[] { actor });
        new ActorDeathEvents(new ActorEventFamilies(session.Events, new ScriptRegistrationRegistry(), gate,
            session.SendToReferenceAndAliases)).Died(actor, null);

        Assert.Equal(new[] { "alias-init", "alias-load", "alias-unload", "alias-death" }, hits);

        session.QuestStages.Apply(questKey, QuestNative.Stop);
        session.QuestStages.Apply(questKey, QuestNative.Stop);
        session.QuestStages.Apply(questKey, QuestNative.Reset);

        Assert.Equal(new[] { "alias-init", "alias-load", "alias-unload", "alias-death", "alias-shutdown" }, hits);
    }

    [Fact]
    public void DoorOpenAndCloseReachTheAliasFilledWithTheDoor()
    {
        var gate = TestHosts.Gate(
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("owner.engine_identity", "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));

        var hits = new List<string>();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("ReferenceAlias", null),
            TestHosts.Stub("Probe", null, "Function Hit(string tag) global native"),
            new ScriptSpec("DefaultAliasOnOpen",
                "Scriptname DefaultAliasOnOpen extends ReferenceAlias\n" +
                "Event OnOpen(ObjectReference akActionRef)\n" +
                "  If akActionRef\n" +
                "    Probe.Hit(\"open-by-someone\")\n" +
                "  EndIf\n" +
                "EndEvent\n" +
                "Event OnClose(ObjectReference akActionRef)\n" +
                "  If !akActionRef\n" +
                "    Probe.Hit(\"close-by-none\")\n" +
                "  EndIf\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            hits.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });

        const string questKey = "01ED86:Fallout4.esm";
        const string doorRefKey = "000478D5:Fallout4.esm";
        var metadata = new QuestStartupMetadata(
            Array.Empty<QuestStartupProperty>(),
            "",
            Array.Empty<QuestStartupProperty>(),
            Array.Empty<QuestStartupFragment>(),
            new[] { 10 },
            new[] { new QuestStartupAliasScript(10, "DefaultAliasOnOpen") },
            Array.Empty<QuestStartupProperty>());
        var startup = new QuestStartupInput(questKey, true, Array.Empty<string>(), 0, 1, "Fallout4.esm", Metadata: metadata);

        using var session = new GameSession(host, gate, new[] { startup });
        session.ResolveQuestAlias = (_, aliasId) => aliasId == 10 ? doorRefKey : null;
        session.BindQuestNatives(new[] { questKey });
        Assert.True(session.StartNewGame().Applied);
        session.QuestStages.Apply(questKey, QuestNative.Start);

        var door = PapyrusOwnerId.ForPlacedReference("00001234:Fallout4.esm", doorRefKey);
        var player = PapyrusOwnerId.ForPlacedReference("00000007:Fallout4.esm", "00000014:Fallout4.esm");
        session.OpenStateChanged(door, true, player, "Actor");
        session.OpenStateChanged(door, false, null);

        Assert.Equal(new[] { "open-by-someone", "close-by-none" }, hits);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void Mq101Stage110To200EvacuationAndVault111TransitionFlowExecutesCleanly(HostKind kind)
    {
        var gate = TestHosts.Gate(
            (ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (CoreNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (EnableNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (NativeWait.Key, "ENGINE_POLICY"));

        var enabled = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var moves = new List<(string Mover, string Target)>();
        var translations = new List<(string RefKey, double Z, double Speed)>();
        var stopped = new List<string>();
        var overlay = new ActorRuntimeOverlay();
        var log = new List<string>();

        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null,
                "Function EnableNoWait(bool abFadeIn = false) native",
                "bool Function IsDisabled() native",
                "bool Function IsEnabled() native",
                "bool Function Is3DLoaded() native",
                "bool Function WaitFor3DLoad() native",
                "Function TranslateTo(float afX, float afY, float afZ, float afAngleX, float afAngleY, float afAngleZ, float afSpeed, float afMaxRotationSpeed = 0.0) native",
                "Function StopTranslation() native",
                "Function MoveTo(ObjectReference akTarget, float afXOffset = 0.0, float afYOffset = 0.0, float afZOffset = 0.0, bool abMatchRotation = true) native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Function SetDontMove(bool abDontMove = true) native",
                "Function SetRestrained(bool abRestrained = true) native",
                "Function AllowPCDialogue(bool abTalk = true) native",
                "Function SetGhost(bool abIsGhost = true) native"),
            TestHosts.Stub("ImageSpaceModifier", null,
                "Function ApplyCrossFade(float afFadeDuration = 1.0) native",
                "Function Remove() native"),
            TestHosts.Stub("Game", null,
                "Function ShakeCamera(ObjectReference akSource = None, float afStrength = 0.5, float afDuration = 0.0) native global",
                "Function ShakeController(float afSmallMotorStrength, float afBigMotorStrength, float afDuration) native global"),
            new ScriptSpec("MQ101WaveEProbe",
                "Scriptname MQ101WaveEProbe\n" +
                "ObjectReference Property EvacParent Auto\n" +
                "ObjectReference Property ElevatorPlatform Auto\n" +
                "ObjectReference Property Vault111IntMarker Auto\n" +
                "Actor Property PlayerRef Auto\n" +
                "Actor Property SpouseRef Auto\n" +
                "ImageSpaceModifier Property BlastFlash Auto\n" +
                "Function RunSequence()\n" +
                "  if (EvacParent.IsDisabled())\n" +
                "    EvacParent.EnableNoWait()\n" +
                "  endif\n" +
                "  SpouseRef.SetGhost(true)\n" +
                "  SpouseRef.AllowPCDialogue(false)\n" +
                "  PlayerRef.SetDontMove(true)\n" +
                "  PlayerRef.SetRestrained(true)\n" +
                "  if (ElevatorPlatform.Is3DLoaded() && ElevatorPlatform.WaitFor3DLoad())\n" +
                "    ElevatorPlatform.TranslateTo(0.0, 0.0, -512.0, 0.0, 0.0, 0.0, 64.0, 0.0)\n" +
                "  endif\n" +
                "  BlastFlash.ApplyCrossFade(0.5)\n" +
                "  Game.ShakeCamera(ElevatorPlatform, 0.8, 2.0)\n" +
                "  Game.ShakeController(0.5, 0.9, 2.0)\n" +
                "  BlastFlash.Remove()\n" +
                "  ElevatorPlatform.StopTranslation()\n" +
                "  PlayerRef.SetDontMove(false)\n" +
                "  PlayerRef.SetRestrained(false)\n" +
                "  PlayerRef.MoveTo(Vault111IntMarker, 0.0, 0.0, 0.0, true)\n" +
                "EndFunction\n")));

        new EnableNativeAdapters(host, gate, (k, v) => enabled[k] = v, null, k => enabled.TryGetValue(k, out var v) && v).Bind();
        new ActorRuntimeNativeAdapters(host, gate, overlay, null, log.Add).Bind();
        host.TryRegisterNative(new NativeId("ImageSpaceModifier", "ApplyCrossFade"), (_, _) => PapyrusValue.None, NativeTargetKind.EngineObject);
        host.TryRegisterNative(new NativeId("ImageSpaceModifier", "Remove"), (_, _) => PapyrusValue.None, NativeTargetKind.EngineObject);
        host.TryRegisterNative(new NativeId("Game", "ShakeCamera"), (_, _) => PapyrusValue.None, NativeTargetKind.Static);
        new ChargenNativeAdapters(
            host,
            gate,
            (mover, target, _) => { moves.Add((mover, target)); return true; },
            log.Add,
            is3DLoaded: _ => true,
            translateTo: (refKey, _, _, z, _, _, _, speed, _) => { translations.Add((refKey, z, speed)); return true; },
            stopTranslation: refKey => stopped.Add(refKey)).Bind();

        var instance = host.Attach("MQ101WaveEProbe", new Dictionary<string, PapyrusValue>
        {
            ["EvacParent"] = PapyrusValue.FromObject(new EngineObjectReference("000A7D40:Fallout4.esm") { ScriptType = "ObjectReference" }),
            ["ElevatorPlatform"] = PapyrusValue.FromObject(new EngineObjectReference("000330C9:Fallout4.esm") { ScriptType = "ObjectReference" }),
            ["Vault111IntMarker"] = PapyrusValue.FromObject(new EngineObjectReference("0001A270:Fallout4.esm") { ScriptType = "ObjectReference" }),
            ["PlayerRef"] = PapyrusValue.FromObject(new EngineObjectReference("00000014:Fallout4.esm") { ScriptType = "Actor" }),
            ["SpouseRef"] = PapyrusValue.FromObject(new EngineObjectReference("000A7D34:Fallout4.esm") { ScriptType = "Actor" }),
            ["BlastFlash"] = PapyrusValue.FromObject(new EngineObjectReference("001B5EE5:Fallout4.esm") { ScriptType = "ImageSpaceModifier" }),
        });

        Assert.True(host.Initialize(instance).Completed);
        Assert.True(host.RunEvent(instance, "RunSequence").Completed);

        Assert.True(enabled["000A7D40:Fallout4.esm"]);
        Assert.True(overlay.IsGhost("000A7D34:Fallout4.esm"));
        Assert.False(overlay.AllowsPcDialogue("000A7D34:Fallout4.esm"));
        Assert.False(overlay.IsDontMove("00000014:Fallout4.esm"));
        Assert.False(overlay.IsRestrained("00000014:Fallout4.esm"));
        Assert.Single(translations);
        Assert.Equal(("000330C9:Fallout4.esm", -512.0, 64.0), translations[0]);
        Assert.Equal(new[] { "000330C9:Fallout4.esm" }, stopped);
        Assert.Single(moves);
        Assert.Equal(("00000014:Fallout4.esm", "0001A270:Fallout4.esm"), moves[0]);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void Mq101Stage50DoorbellTriggerUnlocksTheFrontDoorAndRelocksItOnLeave(HostKind kind)
    {
        var gate = TestHosts.Gate(
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("owner.engine_identity", "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"),
            (AliasNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (ObjectStateNativeAdapters.SystemKey, "ENGINE_POLICY"));

        const string questKey = "01ED86:Fallout4.esm";
        const string doorbellRefKey = "001A2B3C:Fallout4.esm";
        const string doorbellBaseKey = "0000003B:Fallout4.esm";
        const string frontDoorKey = "000A00:Fallout4.esm";
        const string repRefKey = "000A7D34:Fallout4.esm";
        const string repBaseKey = "00000007:Fallout4.esm";

        var hits = new List<string>();
        var records = new List<string>();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Quest", "Form",
                "Bool Function SetStage(Int aiStage) native"),
            TestHosts.Stub("ObjectReference", "Form",
                "Function Lock(Bool abLock = True, Bool abAsOwner = False) native",
                "Bool Function IsLocked() native"),
            TestHosts.Stub("Alias", null,
                "Quest Function GetOwningQuest() native"),
            TestHosts.Stub("ReferenceAlias", "Alias",
                "ObjectReference Function GetReference() native"),
            TestHosts.Stub("Probe", null,
                "Function Hit(String tag) global native",
                "Function Record(String tag, Bool value) global native",
                "ObjectReference Function FrontDoor() global native"),
            new ScriptSpec("MQ101DoorbellRefScript",
                "Scriptname MQ101DoorbellRefScript extends ObjectReference\n" +
                "Event OnTriggerEnter(ObjectReference akActionRef)\n" +
                "  Probe.Hit(\"direct-enter\")\n" +
                "EndEvent\n" +
                "Event OnTriggerLeave(ObjectReference akActionRef)\n" +
                "  Probe.Hit(\"direct-leave\")\n" +
                "EndEvent\n"),
            new ScriptSpec("MQ101DoorbellAliasScript",
                "Scriptname MQ101DoorbellAliasScript extends ReferenceAlias\n" +
                "Event OnTriggerEnter(ObjectReference akActionRef)\n" +
                "  Probe.Hit(\"alias-enter\")\n" +
                "  GetOwningQuest().SetStage(50)\n" +
                "  Probe.FrontDoor().Lock(False)\n" +
                "  Probe.Record(\"unlocked\", Probe.FrontDoor().IsLocked())\n" +
                "EndEvent\n" +
                "Event OnTriggerLeave(ObjectReference akActionRef)\n" +
                "  Probe.Hit(\"alias-leave\")\n" +
                "  Probe.FrontDoor().Lock(True)\n" +
                "  Probe.Record(\"relocked\", Probe.FrontDoor().IsLocked())\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            hits.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Record"), args =>
        {
            records.Add($"{args[0].Text}={args[1].Flag}");
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "FrontDoor"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(frontDoorKey) { ScriptType = "ObjectReference" }));

        var scripted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unlocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recordLocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { frontDoorKey };
        bool IsLocked(string refKey) => scripted.Contains(refKey) || (recordLocked.Contains(refKey) && !unlocked.Contains(refKey));
        var report = new ObjectStateNativeAdapters(host, gate, new ObjectStateHostCallbacks
        {
            IsLocked = IsLocked,
            SetLocked = (refKey, locked, _) =>
            {
                if (locked)
                {
                    scripted.Add(refKey);
                    unlocked.Remove(refKey);
                }
                else
                {
                    scripted.Remove(refKey);
                    unlocked.Add(refKey);
                }
            },
        }, _ => { }).Bind();
        Assert.Contains(report.Natives, outcome => outcome.Family.Native.Function == "Lock" && outcome.State == AdapterState.Bound);
        Assert.Contains(report.Natives, outcome => outcome.Family.Native.Function == "IsLocked" && outcome.State == AdapterState.Bound);

        var resolver = new QuestAliasResolver(
            quest => string.Equals(quest, questKey, StringComparison.OrdinalIgnoreCase)
                ? new[] { new AliasFillDef(questKey, 42, true, doorbellRefKey) }
                : Array.Empty<AliasFillDef>(),
            fill => fill.Specific ? fill.Target : null);
        new AliasNativeAdapters(host, gate, resolver,
            refKey => new EngineObjectReference(refKey) { ScriptType = "ObjectReference" }).Bind();

        var metadata = new QuestStartupMetadata(
            Array.Empty<QuestStartupProperty>(),
            "",
            Array.Empty<QuestStartupProperty>(),
            Array.Empty<QuestStartupFragment>(),
            new[] { 42 },
            new[] { new QuestStartupAliasScript(42, "MQ101DoorbellAliasScript") },
            Array.Empty<QuestStartupProperty>());
        var startup = new QuestStartupInput(questKey, true, Array.Empty<string>(), 0, 1, "Fallout4.esm", Metadata: metadata);

        using var session = new GameSession(host, gate, new[] { startup });
        session.ResolveQuestAlias = resolver.Resolve;
        session.BindQuestNatives(new[] { questKey });
        Assert.True(session.StartNewGame().Applied);

        var triggerOwner = PapyrusOwnerId.ForPlacedReference(doorbellBaseKey, doorbellRefKey);
        var repOwner = PapyrusOwnerId.ForPlacedReference(repBaseKey, repRefKey);
        var refInstance = host.Attach("MQ101DoorbellRefScript", owner: triggerOwner);
        Assert.True(host.Initialize(refInstance).Completed);
        session.Events.Register(triggerOwner, refInstance);

        Assert.True(IsLocked(frontDoorKey));

        var enterBatch = session.Trigger(triggerOwner, repOwner, entering: true, scriptType: "Actor");
        var leaveBatch = session.Trigger(triggerOwner, repOwner, entering: false, scriptType: "Actor");

        Assert.Equal(2, enterBatch.Delivered);
        Assert.Equal(2, leaveBatch.Delivered);
        Assert.Equal(new[] { "direct-enter", "alias-enter", "direct-leave", "alias-leave" }, hits);
        Assert.Equal(50, session.QuestStages.StageOf(questKey));
        Assert.Equal(new[] { "unlocked=False", "relocked=True" }, records);
        Assert.True(IsLocked(frontDoorKey));
    }
}

public sealed class Mq101ScenesAndNativesTests : HostFixture
{
    private const string QuestKey = "01ED86:Fallout4.esm";
    private const string MirrorSceneKey = "0A7D3C:Fallout4.esm";

    private sealed class StubWorld : ISceneWorld
    {
        public List<string> Calls { get; } = new();

        public string? ResolveActor(string quest, int alias) => $"A{alias}:Test.esm";

        public SpeechResult Speak(string context, string topic, string? actor)
        {
            Calls.Add($"speak {topic}");
            return new SpeechResult(SpeechStatus.Spoken, 0.5, "");
        }

        public SpeechResult SpeakCustom(string context, string keyword, string? actor, bool inPlayersHead = false)
        {
            Calls.Add($"say-custom {actor} {keyword} inHead={inPlayersHead}");
            return new SpeechResult(SpeechStatus.Spoken, 0.5, "");
        }

        public void StopSpeech(string context, string actor) => Calls.Add($"stop {actor}");

        public PackageResult BeginPackage(string context, string package, string? actor)
        {
            Calls.Add($"pkg {package}");
            return new PackageResult(true, "");
        }

        public void EndPackage(string package, string? actor, object? invocation) => Calls.Add($"pkg-end {package}");

        public bool SetStage(string quest, int stage)
        {
            Calls.Add($"stage {quest} {stage}");
            return true;
        }

        public void StopQuest(string quest) => Calls.Add($"stop-quest {quest}");
    }

    private static global::Radicle.Interop.SceneFragmentsResult BuildSceneFragments(string scriptName, string? beginFunc, string? endFunc, params (int Phase, bool OnEnd, string Func)[] phases) =>
        new(global::Radicle.Interop.Native.SceneFragmentState.Present, null, 6, 0, scriptName,
            beginFunc is null ? null : new global::Radicle.Interop.SceneFragmentCall(1, scriptName, beginFunc),
            endFunc is null ? null : new global::Radicle.Interop.SceneFragmentCall(1, scriptName, endFunc),
            phases.Select(phase => new global::Radicle.Interop.ScenePhaseFragment((uint)phase.Phase, (byte)(phase.OnEnd ? 2 : 1), 1, scriptName, phase.Func)).ToArray(),
            null);

    [Fact]
    public void QuestStartAutomaticallyStartsBeginOnQuestStartScenes()
    {
        var gate = TestHosts.Gate((QuestStateMachine.LifecycleKey, "ENGINE_POLICY"));
        var machine = new QuestStateMachine(gate);
        var world = new StubWorld();
        var def = new SceneDef(
            MirrorSceneKey,
            QuestKey,
            new[] { new ScenePhaseDef(0, "Start", null, null) },
            Array.Empty<SceneActionDef>(),
            null,
            null,
            BeginOnQuestStart: true);
        var runtime = new SceneRuntime(
            key => key == MirrorSceneKey ? def : null,
            world,
            questStartScenes: quest => quest == QuestKey ? new[] { MirrorSceneKey } : Array.Empty<string>());
        machine.QuestStarted += quest => runtime.StartQuestScenes(quest);

        Assert.True(machine.Apply(QuestKey, QuestNative.Start));

        Assert.True(runtime.IsPlaying(MirrorSceneKey));
        Assert.Contains(runtime.Trace, e => e.Kind == "start" && e.Scene == MirrorSceneKey);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void SceneVmadFragmentsParseAndInvokeBeginPhaseAndEndFragmentsThroughGameSession(bool stoppedByScript, bool saved, bool restarted)
    {
        var fragments = BuildSceneFragments(
            "SF_MQ101_001_MirrorScene",
            "Fragment_Begin",
            "Fragment_End",
            (0, false, "Fragment_Phase_00_Begin"),
            (1, false, "Fragment_Phase_01_Begin"),
            (1, true, "Fragment_Phase_01_End"));

        var parsed = RadicleSceneSource.FragmentsOf(fragments, _ => null);

        Assert.NotNull(parsed);
        Assert.Equal("SF_MQ101_001_MirrorScene", parsed!.Script);
        Assert.Equal("Fragment_Begin", parsed.OnBegin?.Function);
        Assert.Equal("Fragment_End", parsed.OnEnd?.Function);
        Assert.Equal(3, parsed.Phases.Count);

        var gate = TestHosts.Gate(
            (LooksMenuNativeAdapters.SystemKey, "APPROXIMATED"),
            (SceneNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("owner.engine_identity", "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));
        var events = new List<string>();
        var raceMenuOpened = false;
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("Game", null, "Function ShowRaceMenu(ObjectReference akMenuTarget = None, int uiMode = 0, ObjectReference akMenuSpouseFemale = None, ObjectReference akMenuSpouseMale = None, ObjectReference akVendor = None) native global"),
            TestHosts.Stub("Probe", null, "Function Note(string asTag) global native"),
            new ScriptSpec("SF_MQ101_001_MirrorScene",
                "Scriptname SF_MQ101_001_MirrorScene\n" +
                "Function Fragment_Begin()\n  Probe.Note(\"begin\")\nEndFunction\n" +
                "Function Fragment_Phase_00_Begin()\n  Probe.Note(\"p0-begin\")\nEndFunction\n" +
                "Function Fragment_Phase_01_Begin()\n  Probe.Note(\"p1-begin\")\n  Game.ShowRaceMenu()\nEndFunction\n" +
                "Function Fragment_Phase_01_End()\n  Probe.Note(\"p1-end\")\nEndFunction\n" +
                "Function Fragment_End()\n  Probe.Note(\"end\")\nEndFunction\n")));
        SceneRuntime? playing = null;
        GameSession? live = null;
        host.RegisterNative(new NativeId("Probe", "Note"), args =>
        {
            events.Add(args[0].Text ?? "");
            if (stoppedByScript && args[0].Text == "p0-begin") playing!.Stop(MirrorSceneKey);
            if (restarted && args[0].Text == "p0-begin")
            {
                live!.QuestStages.Apply(QuestKey, QuestNative.Stop);
                live!.QuestStages.Apply(QuestKey, QuestNative.Start);
            }

            return PapyrusValue.None;
        });
        var registrations = new EventRegistrations();
        var looks = new LooksMenuNativeAdapters(host, gate, registrations, (_, _) => { raceMenuOpened = true; return true; });
        looks.Bind();
        using var session = new GameSession(host, gate);
        var world = new StubWorld();
        var def = new SceneDef(
            MirrorSceneKey,
            QuestKey,
            new[] { new ScenePhaseDef(0, "Phase0", null, null), new ScenePhaseDef(1, "Phase1", null, null) },
            Array.Empty<SceneActionDef>(),
            null,
            null,
            Fragments: parsed,
            Flags: stoppedByScript ? 0x2u : 0u);
        var runtime = new SceneRuntime(
            key => key == MirrorSceneKey ? def : null,
            world,
            runFragment: (scene, quest, fragments, script, function) => session.RunSceneFragment(scene, quest, fragments, script, function),
            inScriptCall: () => session.InScriptCall);
        playing = runtime;
        live = session;
        session.HostScenes(runtime);
        session.QuestStages.Apply(QuestKey, QuestNative.Start);

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(MirrorSceneKey).Outcome);
        runtime.Tick(0.1);

        if (stoppedByScript)
        {
            Assert.Equal(new[] { "begin", "p0-begin" }, events);
            if (saved) SessionSave.Sections(session);
            else runtime.Tick(0.1);
            Assert.Equal(new[] { "begin", "p0-begin", "end" }, events);
            Assert.Equal(!restarted, world.Calls.Contains($"stop-quest {QuestKey}"));
            return;
        }

        Assert.True(raceMenuOpened);
        Assert.Equal(new[] { "begin", "p0-begin", "p1-begin", "p1-end", "end" }, events);
        Assert.True(runtime.ReportOf(MirrorSceneKey)!.Completed);
    }

    [Fact]
    public void SaveRefusesWhileAStoppedScenesEndingIsHeldAndSucceedsOnceItSettles()
    {
        var gate = TestHosts.Gate();
        var calls = new List<string>();
        var inScript = false;
        using var session = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        var phases = new[] { new ScenePhaseDef(0, "Phase0", null, null) };
        var def = new SceneDef(MirrorSceneKey, QuestKey, phases, Array.Empty<SceneActionDef>(), null, null,
            Fragments: new SceneFragmentsDef("SF", [], null, new("SF", "End"), []));
        var runtime = new SceneRuntime(_ => def, new StubWorld(), inScriptCall: () => inScript,
            runFragment: (_, _, _, _, function) =>
            {
                calls.Add(function);
                return (true, "");
            });
        session.HostScenes(runtime);
        Assert.Equal(SceneStartOutcome.Started, runtime.Start(MirrorSceneKey).Outcome);

        inScript = true;
        Assert.True(runtime.Stop(MirrorSceneKey));
        var refused = Assert.Throws<SessionSaveException>(() => SessionSave.Sections(session));
        Assert.Equal("scene endings", refused.Section);
        Assert.Empty(calls);

        inScript = false;
        SessionSave.Sections(session);
        Assert.Equal(["End"], calls);
    }

    [Fact]
    public void SceneWithConditionsPlayerDialogueTimerQuestStageAndSinglePhasePackageRunsCleanly()
    {
        var world = new StubWorld();
        var def = new SceneDef(
            MirrorSceneKey,
            QuestKey,
            new[] { new ScenePhaseDef(0, "Intro", null, null), new ScenePhaseDef(1, "Choice", null, null) },
            new[]
            {
                new SceneActionDef("Timer#1", SceneActionKind.Timer, -1, 0, 0, false, null, 1.0, QuestStage: 20),
                new SceneActionDef("Package#2", SceneActionKind.Package, 1, 0, 0, true, "000100:Test.esm", 0),
                new SceneActionDef("PlayerDialogue#3", SceneActionKind.PlayerDialogue, 1, 1, 1, true, null, 0),
            },
            null,
            30,
            ConditionRefusal: "the scene has 1 start condition(s)",
            HostRefusal: "action PlayerDialogue#3 is a player dialogue action");
        var runtime = new SceneRuntime(key => key == MirrorSceneKey ? def : null, world);

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(MirrorSceneKey).Outcome);
        runtime.Tick(0.25);
        Assert.True(runtime.IsPlaying(MirrorSceneKey));
        runtime.Tick(1.25);

        Assert.True(runtime.IsPlaying(MirrorSceneKey));
        Assert.Contains($"stage {QuestKey} 20", world.Calls);
        Assert.DoesNotContain($"stage {QuestKey} 30", world.Calls);
        Assert.True(runtime.Stop(MirrorSceneKey));
        Assert.Contains($"stage {QuestKey} 30", world.Calls);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void Mq101Stage10To100NativesBindAndExecuteCleanly(HostKind kind)
    {
        var gate = TestHosts.Gate(
            (ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (NativeWait.Key, "ENGINE_POLICY"),
            (SceneNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (EnableNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (LooksMenuNativeAdapters.SystemKey, "APPROXIMATED"),
            (UnsupportedNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var done = new List<string>();
        var enableCalls = new List<(string Key, bool Enabled)>();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("SoundCategory", null, "Function Push(float afFadeTime = 1.0) native", "Function Remove() native"),
            TestHosts.Stub("Actor", null,
                "Function ChangeAnimArchetype(ObjectReference apKeyword = None) native",
                "Function ChangeAnimFaceArchetype(ObjectReference apKeyword = None) native",
                "Function ChangeAnimFlavor(ObjectReference apKeyword = None) native",
                "bool Function PlayIdle(ObjectReference akIdle) native",
                "Function SetLookAt(ObjectReference akTarget, bool abPathingLookAt = false) native",
                "Function ClearLookAt() native",
                "Function SnapIntoInteraction(ObjectReference akFurniture) native",
                "Function SetOutfit(ObjectReference akOutfit, bool abSleepOutfit = false) native"),
            TestHosts.Stub("ObjectReference", null,
                "Function DisableNoWait(bool abFadeOut = false) native",
                "Function EnableNoWait(bool abFadeIn = false) native",
                "Function SayCustom(ObjectReference akKeyword, ObjectReference akSpeakAs = None, bool abInHead = false) native"),
            TestHosts.Stub("ScriptObject", null,
                "Function RegisterForLooksMenuEvent() native",
                "Function UnregisterForLooksMenuEvent() native"),
            TestHosts.Stub("Quest", "ScriptObject"),
            TestHosts.Stub("Probe", null,
                "SoundCategory Function SoundCat() global native",
                "Actor Function Spouse() global native",
                "ObjectReference Function Ref() global native",
                "ObjectReference Function Kw() global native",
                "Function Done(string asTag) global native"),
            new ScriptSpec("Mq101Probe",
                "Scriptname Mq101Probe extends Quest\n" +
                "Function Run()\n" +
                "  SoundCategory cat = Probe.SoundCat()\n" +
                "  cat.Push(1.0)\n" +
                "  cat.Remove()\n" +
                "  Actor spouse = Probe.Spouse()\n" +
                "  spouse.ChangeAnimArchetype(Probe.Kw())\n" +
                "  spouse.ChangeAnimFaceArchetype(Probe.Kw())\n" +
                "  spouse.ChangeAnimFlavor(Probe.Kw())\n" +
                "  bool played = spouse.PlayIdle(Probe.Kw())\n" +
                "  spouse.SetLookAt(Probe.Ref(), false)\n" +
                "  spouse.ClearLookAt()\n" +
                "  spouse.SnapIntoInteraction(Probe.Ref())\n" +
                "  spouse.SetOutfit(Probe.Kw(), false)\n" +
                "  ObjectReference target = Probe.Ref()\n" +
                "  target.DisableNoWait(false)\n" +
                "  target.EnableNoWait(false)\n" +
                "  target.SayCustom(Probe.Kw())\n" +
                "  Self.RegisterForLooksMenuEvent()\n" +
                "  Self.UnregisterForLooksMenuEvent()\n" +
                "  if played\n" +
                "    Probe.Done(\"ok\")\n" +
                "  endif\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "SoundCat"), _ => PapyrusValue.FromObject(new EngineObjectReference("010001:Fallout4.esm")));
        host.RegisterNative(new NativeId("Probe", "Spouse"), _ => PapyrusValue.FromObject(new EngineObjectReference("010002:Fallout4.esm")));
        host.RegisterNative(new NativeId("Probe", "Ref"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000800:Fallout4.esm", "010003:Fallout4.esm"))));
        host.RegisterNative(new NativeId("Probe", "Kw"), _ => PapyrusValue.FromObject(new EngineObjectReference("010004:Fallout4.esm")));
        host.RegisterNative(new NativeId("Probe", "Done"), args => { done.Add(args[0].Text ?? ""); return PapyrusValue.None; });

        var world = new StubWorld();
        var registrations = new EventRegistrations();
        var idles = new List<(string Actor, string Idle)>();
        var chargenReport = new ChargenNativeAdapters(host, gate, (_, _, _) => true, _ => { },
            playIdle: (actor, idle) => { idles.Add((actor, idle)); return true; }).Bind();
        var sceneReport = new SceneNativeAdapters(host, gate, new SceneRuntime(_ => null, world), world, _ => { }).Bind();
        var enableReport = new EnableNativeAdapters(host, gate, (key, enabled) => enableCalls.Add((key, enabled))).Bind();
        var looksReport = new LooksMenuNativeAdapters(host, gate, registrations, (_, _) => false).Bind();
        var unsupportedReport = new UnsupportedNativeAdapters(host, gate, _ => { }).Bind();

        Assert.Equal(7, chargenReport.Natives.Count(outcome => outcome.Family.Native.Script == "Actor" && outcome.State == AdapterState.Unsupported));
        Assert.Equal(0, sceneReport.Unbound);
        Assert.Equal(0, enableReport.Unbound);
        Assert.Equal(0, looksReport.Unbound);
        Assert.DoesNotContain(UnsupportedNativeAdapters.Table, row => row.Script == "ObjectReference" && row.Function == "SayCustom");
        Assert.All(unsupportedReport.Natives, outcome => Assert.Equal(AdapterState.Unsupported, outcome.State));

        var instance = host.Attach("Mq101Probe");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "ok" }, done);
        Assert.Equal(new[] { ("010002:Fallout4.esm", "010004:Fallout4.esm") }, idles);
        Assert.Equal(new[] { ("010003:Fallout4.esm", false), ("010003:Fallout4.esm", true) }, enableCalls);
        Assert.Contains("say-custom 010003:Fallout4.esm 010004:Fallout4.esm inHead=False", world.Calls);
        Assert.Empty(registrations.Of(LooksMenuNativeAdapters.LooksMenuEventKind));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SayCustomDispatchesKeywordSpeakerAndInHeadToSceneWorld(HostKind kind)
    {
        const string questKey = "01ED86:Fallout4.esm";
        const string codsworthKey = "000AA764:Fallout4.esm";
        const string propKey = "00090001:Fallout4.esm";
        const string keywordKey = "00090002:Fallout4.esm";
        var gate = TestHosts.Gate((SceneNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null,
                "Function SayCustom(ObjectReference akKeyword, ObjectReference akSpeakAs = None, bool abInHead = false) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Prop() global native",
                "ObjectReference Function AliasActor() global native",
                "ObjectReference Function Kw() global native"),
            new ScriptSpec("HousePropCaller",
                "Scriptname HousePropCaller\n" +
                "Function Run()\n" +
                "  ObjectReference prop = Probe.Prop()\n" +
                "  prop.SayCustom(Probe.Kw(), Probe.AliasActor(), True)\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Prop"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000800:Fallout4.esm", propKey))));
        host.RegisterNative(new NativeId("Probe", "AliasActor"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(questKey, 7))));
        host.RegisterNative(new NativeId("Probe", "Kw"), _ => PapyrusValue.FromObject(new EngineObjectReference(keywordKey)));

        var world = new StubWorld();
        var report = new SceneNativeAdapters(host, gate, new SceneRuntime(_ => null, world), world, _ => { },
            resolveAlias: (quest, alias) => quest == questKey && alias == 7 ? codsworthKey : null).Bind();

        Assert.Equal(0, report.Unbound);
        var instance = host.Attach("HousePropCaller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Contains($"say-custom {codsworthKey} {keywordKey} inHead=True", world.Calls);
    }
}

public sealed class QuestAliasFillEdgeTests
{
    internal const string Plugin = "AliasFill.esp";
    private const uint OptionalFlag = 0x2;
    private const uint ForcedIntoFlag = 0x800;

    private static void WithEnvironment(Func<byte[]> build, Action<RadicleEnvironment, FormKey> check)
    {
        var directory = Path.Combine(Path.GetTempPath(), "opencw-alias-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, Plugin);
            File.WriteAllBytes(path, build());
            using var env = RadicleEnvironment.Load(new[] { path });
            var record = env.Winner(new FormKey(Plugin, 0x800));
            Assert.NotNull(record);
            check(env, env.Info(record!.Value).FormKey);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static byte[] StageFiveDoneLogQuest(byte flags)
    {
        using var file = PluginFile.Create(Plugin);
        file.SetNextFormId(0x800);
        var quest = file.CreateRawRecord("QUST", 131);
        file.SetSubrecordBytes(quest, "DNAM", new byte[12]);
        file.SetSubrecordBytes(quest, "INDX", new byte[] { 10, 0, 0, 0 }, 0);
        file.SetSubrecordBytes(quest, "QSDT", new byte[] { 0 }, 0);
        var stageFiveDone = new byte[32];
        stageFiveDone[0] = flags;
        BitConverter.GetBytes(1f).CopyTo(stageFiveDone, 4);
        BitConverter.GetBytes(Radicle.Interop.ConditionFunctions.Id("GetStageDone")!.Value).CopyTo(stageFiveDone, 8);
        BitConverter.GetBytes(quest.LocalId).CopyTo(stageFiveDone, 12);
        BitConverter.GetBytes(5).CopyTo(stageFiveDone, 16);
        file.SetSubrecordBytes(quest, "CTDA", stageFiveDone, 0);
        file.SetSubrecordBytes(quest, "QSDT", new byte[] { 0 }, 1);
        return file.ToBytes();
    }

    private static LiveStateStore QuestStore(out QuestStateMachine progress)
    {
        progress = new QuestStateMachine(TestHosts.Gate((QuestRuntime.FragmentTimingKey, "PROVEN")));
        return new LiveStateStore { Quests = new SessionQuestState(progress) };
    }

    [Fact]
    public void ALogEntryConditionOnAQuestStageIsAnsweredFromQuestProgress()
    {
        WithEnvironment(() => StageFiveDoneLogQuest(0), (env, key) =>
        {
            var store = QuestStore(out var progress);
            Assert.Throws<InvalidOperationException>(() => QuestLogEntries.Select(RecordEnvironmentAdapter.Of(env), key, 10, _ => null));
            Assert.Equal(1, QuestLogEntries.Select(RecordEnvironmentAdapter.Of(env), key, 10, _ => null, store));
            Assert.True(progress.Apply(key.ToString(), QuestNative.SetStage, 5));
            Assert.Equal(0, QuestLogEntries.Select(RecordEnvironmentAdapter.Of(env), key, 10, _ => null, store));
        });
    }

    [Fact]
    public void ALogEntryConditionTakesAFilledValueUnlessItsFlagsNeedMoreContext()
    {
        var filled = 0;
        QuestConditionFill forceTrue = (_, _, rules, inputs) =>
        {
            filled++;
            inputs[0] = RadicleCtdaAdapter.Input(rules[0], 1.0, () => null);
        };
        WithEnvironment(() => StageFiveDoneLogQuest(0), (env, key) =>
        {
            Assert.Equal(1, QuestLogEntries.Select(RecordEnvironmentAdapter.Of(env), key, 10, _ => null, QuestStore(out _)));
            Assert.Equal(0, QuestLogEntries.Select(RecordEnvironmentAdapter.Of(env), key, 10, _ => null, QuestStore(out _), fill: forceTrue));
            Assert.Equal(1, filled);
        });
        WithEnvironment(() => StageFiveDoneLogQuest(0x10), (env, key) =>
            Assert.Throws<InvalidOperationException>(() => QuestLogEntries.Select(RecordEnvironmentAdapter.Of(env), key, 10, _ => null, QuestStore(out _), fill: forceTrue)));
    }

    [Fact]
    public void UniqueActorFillsAreSpecificFalseAndKeepTheirTarget()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(2);
        var actor = plugin.Record("NPC_");
        plugin.Aliases(quest).Reference(1).UniqueActor(actor);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var fill = Assert.Single(RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), key.ToString()));
            Assert.Equal(1, fill.AliasId);
            Assert.False(fill.Specific);
            Assert.Equal(actor.ToString(), fill.Target);
        });
    }

    [Fact]
    public void AStoryEventFillsTheAliasThatNamesItsEventMember()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(2);
        plugin.Aliases(quest).Reference(0).FromEvent(StoryEventData.KillActor, StoryEventData.MemberCode("R2"));
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var records = RecordEnvironmentAdapter.Of(env);
            var context = new QuestConditionContext(new OpenCommonwealth.Services.Papyrus.LiveState.LiveStateStore(), _ => null);
            var arguments = new[] { "000801:QuestProbe.esp", "000802:QuestProbe.esp" }
                .Select(reference => PapyrusValue.FromObject(new EngineObjectReference(reference))).ToArray();

            var filled = RadicleSceneSource.ReadEventFills(records, key.ToString(), StoryEventData.From(StoryEventData.KillActor, arguments), context);

            Assert.Equal("000802:QuestProbe.esp", filled[0]);
            Assert.Empty(RadicleSceneSource.ReadEventFills(records, key.ToString(), StoryEventData.From(StoryEventData.PickLock, arguments), context));
        });
    }

    [Fact]
    public void AStoryEventForcesAPlacedReferenceOnwardAndRefusesABaseForm()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(4);
        var place = plugin.Record("LCTN");
        var door = plugin.PlacedRef();
        var item = plugin.Stat();
        plugin.File.SetSubrecordBytes(door, "XLRL", U32(place.LocalId));
        var aliases = plugin.Aliases(quest);
        aliases.Reference(0).ForcesInto(1).FromEvent(StoryEventData.KillActor, StoryEventData.MemberCode("R2"));
        aliases.Reference(1, ForcedIntoFlag).NoFill();
        aliases.Location(2).ReferenceAliasLocation(1);
        aliases.Reference(3).FromEvent(StoryEventData.KillActor, StoryEventData.MemberCode("R1"));
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var context = new QuestConditionContext(new OpenCommonwealth.Services.Papyrus.LiveState.LiveStateStore(), _ => null);
            var arguments = new[] { item, door }.Select(form => PapyrusValue.FromObject(new EngineObjectReference(form.ToString()))).ToArray();

            var filled = RadicleSceneSource.ReadEventFills(RecordEnvironmentAdapter.Of(env), key.ToString(),
                StoryEventData.From(StoryEventData.KillActor, arguments), context);

            Assert.Equal(door.ToString(), filled[0]);
            Assert.Equal(door.ToString(), filled[1]);
            Assert.Equal(place.ToString(), filled[2]);
            Assert.False(filled.ContainsKey(3));
        });
    }

    [Fact]
    public void AStoryEventSettlesAReversedForcedChainBeforeTheNextAliasCondition()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(5);
        var place = plugin.Record("LCTN");
        var door = plugin.PlacedRef();
        plugin.File.SetSubrecordBytes(door, "XLRL", U32(place.LocalId));
        var chainEndIsFemale = new byte[32];
        BitConverter.GetBytes(1f).CopyTo(chainEndIsFemale, 4);
        BitConverter.GetBytes(Radicle.Interop.ConditionFunctions.Id("GetIsSex")!.Value).CopyTo(chainEndIsFemale, 8);
        BitConverter.GetBytes(1).CopyTo(chainEndIsFemale, 12);
        BitConverter.GetBytes((uint)ConditionRunOn.QuestAlias).CopyTo(chainEndIsFemale, 20);
        BitConverter.GetBytes(2).CopyTo(chainEndIsFemale, 28);
        var aliases = plugin.Aliases(quest);
        aliases.Reference(2, ForcedIntoFlag).NoFill();
        aliases.Reference(1, ForcedIntoFlag).ForcesInto(2).NoFill();
        aliases.Reference(0).ForcesInto(1).FromEvent(StoryEventData.KillActor, StoryEventData.MemberCode("R2"));
        aliases.Reference(4).When(chainEndIsFemale).FromEvent(StoryEventData.KillActor, StoryEventData.MemberCode("R1"));
        aliases.Location(3).ReferenceAliasLocation(2);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var store = new OpenCommonwealth.Services.Papyrus.LiveState.LiveStateStore();
            store.PutActor(door.ToString(), new OpenCommonwealth.Services.Papyrus.LiveState.ActorFacts(null, null, null, null, null, null, Sex: 1));
            var arguments = new[] { door, door }.Select(form => PapyrusValue.FromObject(new EngineObjectReference(form.ToString()))).ToArray();

            var filled = RadicleSceneSource.ReadEventFills(RecordEnvironmentAdapter.Of(env), key.ToString(),
                StoryEventData.From(StoryEventData.KillActor, arguments), new QuestConditionContext(store, _ => null));

            Assert.Equal(door.ToString(), filled[2]);
            Assert.Equal(place.ToString(), filled[3]);
            Assert.Equal(door.ToString(), filled[4]);
        });
    }

    [Fact]
    public void AStoryEventReplacesFallbackValuesAlongAReversedForcedLocationChain()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(7);
        var fallback = plugin.Record("LCTN");
        var named = plugin.Record("LCTN");
        var aliases = plugin.Aliases(quest);
        aliases.Location(2, ForcedIntoFlag).NoFill();
        aliases.Location(1, ForcedIntoFlag).ForcesInto(2).NoFill();
        aliases.Location(0).ForcesInto(1).FromEvent(StoryEventData.ChangeLocation, StoryEventData.MemberCode("L2"));
        aliases.Location(5).ForcesInto(1).SpecificLocation(fallback);
        aliases.Location(6).ForcesInto(2).SpecificLocation(fallback);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var context = new QuestConditionContext(new OpenCommonwealth.Services.Papyrus.LiveState.LiveStateStore(), _ => null);
            var arguments = new[] { PapyrusValue.None, PapyrusValue.None, PapyrusValue.FromObject(new EngineObjectReference(named.ToString())) };

            var filled = RadicleSceneSource.ReadEventFills(RecordEnvironmentAdapter.Of(env), key.ToString(),
                StoryEventData.From(StoryEventData.ChangeLocation, arguments), context);

            Assert.Equal(named.ToString(), filled[1]);
            Assert.Equal(named.ToString(), filled[2]);
        });
    }

    [Fact]
    public void AStoryEventRebuildsDerivedFillsWhenAForcedLocationMoves()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(5);
        var early = plugin.Record("LCTN");
        var late = plugin.Record("LCTN");
        var refType = plugin.Record("LCRT");
        var door = plugin.PlacedRef();
        var earlyRef = plugin.Stat();
        var lateRef = plugin.Stat();
        plugin.File.SetSubrecordBytes(door, "XLRL", U32(late.LocalId));
        plugin.File.SetSubrecordBytes(early, "LCSR", U32(refType.LocalId, earlyRef.LocalId, 0, 0));
        plugin.File.SetSubrecordBytes(late, "LCSR", U32(refType.LocalId, lateRef.LocalId, 0, 0));
        var aliases = plugin.Aliases(quest);
        aliases.Location(0).ForcesInto(3).ReferenceAliasLocation(2);
        aliases.Location(1).ForcesInto(3).FromEvent(StoryEventData.KillActor, StoryEventData.MemberCode("L1"));
        aliases.Reference(2).FromEvent(StoryEventData.KillActor, StoryEventData.MemberCode("R2"));
        aliases.Location(3, ForcedIntoFlag).NoFill();
        aliases.Reference(4).LocationAliasReference(3, refType);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var context = new QuestConditionContext(new OpenCommonwealth.Services.Papyrus.LiveState.LiveStateStore(), _ => null);
            var arguments = new[] { door, door, early }.Select(form => PapyrusValue.FromObject(new EngineObjectReference(form.ToString()))).ToArray();

            var filled = RadicleSceneSource.ReadEventFills(RecordEnvironmentAdapter.Of(env), key.ToString(),
                StoryEventData.From(StoryEventData.KillActor, arguments), context);

            Assert.Equal(late.ToString(), filled[3]);
            Assert.Equal(lateRef.ToString(), filled[4]);
        });
    }

    [Fact]
    public void AStoryEventFollowsALocationFillThroughEveryDerivedAlias()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(5);
        var first = plugin.Record("LCTN");
        var second = plugin.Record("LCTN");
        var refType = plugin.Record("LCRT");
        var door = plugin.PlacedRef();
        var locatedRef = plugin.Stat();
        plugin.File.SetSubrecordBytes(door, "XLRL", U32(second.LocalId));
        plugin.File.SetSubrecordBytes(first, "LCSR", U32(refType.LocalId, door.LocalId, 0, 0));
        plugin.File.SetSubrecordBytes(second, "LCSR", U32(refType.LocalId, locatedRef.LocalId, 0, 0));
        var aliases = plugin.Aliases(quest);
        aliases.Location(1).FromEvent(StoryEventData.ChangeLocation, StoryEventData.MemberCode("L2"));
        aliases.Reference(2).LocationAliasReference(1, refType);
        aliases.Location(3).ReferenceAliasLocation(2);
        aliases.Reference(4).LocationAliasReference(3, refType);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var context = new QuestConditionContext(new OpenCommonwealth.Services.Papyrus.LiveState.LiveStateStore(), _ => null);
            var arguments = new[] { PapyrusValue.None, PapyrusValue.None, PapyrusValue.FromObject(new EngineObjectReference(first.ToString())) };

            var filled = RadicleSceneSource.ReadEventFills(RecordEnvironmentAdapter.Of(env), key.ToString(),
                StoryEventData.From(StoryEventData.ChangeLocation, arguments), context);

            Assert.Equal(locatedRef.ToString(), filled[4]);
        });
    }

    [Fact]
    public void AnUnfilledOptionalAliasDoesNotStopAStoryQuestFromBeingPickedOrStarted()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(2);
        var reference = plugin.Stat();
        var aliases = plugin.Aliases(quest);
        aliases.Reference(0, OptionalFlag).NoFill();
        aliases.Reference(1).SpecificReference(reference);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var story = key.ToString();
            var records = RecordEnvironmentAdapter.Of(env);
            var gate = TestHosts.Gate(
                (QuestRuntime.StartupOrderingKey, "ENGINE_POLICY"), (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"),
                (QuestRuntime.AliasFillKey, "ENGINE_POLICY"), (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
                ("vmad.value_binding", "ENGINE_POLICY"), ("owner.engine_identity", "ENGINE_POLICY"));
            var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
            using var session = new GameSession(host, gate, Array.Empty<QuestStartupInput>());
            session.DecodeQuest = _ => new QuestStartupInput(story, false, Array.Empty<string>(), 0, 2, Plugin,
                Metadata: new QuestStartupMetadata(Array.Empty<QuestStartupProperty>(), "", Array.Empty<QuestStartupProperty>(),
                    Array.Empty<QuestStartupFragment>(), new[] { 0, 1 }, Array.Empty<QuestStartupAliasScript>(), Array.Empty<QuestStartupProperty>()));
            string? live = null;
            var resolver = new QuestAliasResolver(name => RadicleSceneSource.ReadAliasFills(records, name), _ => live);
            session.ResolveQuestAlias = resolver.Resolve;
            session.ProbeQuestAlias = resolver.Probe;
            session.RequiredQuestAliases = name => RadicleSceneSource.ReadRequiredAliases(records, name);

            Assert.False(session.CanStartStoryQuest(story));
            Assert.False(session.StartStoryQuest(story).Applied);
            Assert.DoesNotContain(story, session.Quests.Started);

            live = reference.ToString();
            Assert.True(session.CanStartStoryQuest(story));
            Assert.True(session.StartStoryQuest(story).Applied);
            Assert.Contains(story, session.Quests.Started);
        });
    }

    [Fact]
    public void SpecificReferenceFillsAreSpecificTrueAndForceRefToOverridesThem()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(2);
        var reference = plugin.Stat();
        plugin.Aliases(quest).Reference(1).SpecificReference(reference);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var fills = RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), key.ToString());
            var fill = Assert.Single(fills);
            Assert.True(fill.Specific);

            var resolver = new QuestAliasResolver(_ => fills, value => value.Target);
            Assert.Equal(reference.ToString(), resolver.Resolve(key.ToString(), 1));
            resolver.ForceRefTo(key.ToString(), 1, "000900:Forced.esp");
            Assert.Equal("000900:Forced.esp", resolver.Resolve(key.ToString(), 1));
            Assert.Contains((key.ToString(), 1), resolver.ActiveSlotsFor("000900:Forced.esp"));
            Assert.DoesNotContain((key.ToString(), 1), resolver.ActiveSlotsFor(reference.ToString()));
        });
    }

    [Fact]
    public void EmptyReferenceDiagnosticsRespectLiveAndForcedFillsWithoutHoldingReferences()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(2);
        var reference = plugin.Stat();
        plugin.Aliases(quest).Reference(1).SpecificReference(reference);
        plugin.Aliases(quest).Reference(2).SpecificReference(reference);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var held = 0;
            var resolver = new QuestAliasResolver(q => RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), q), f => f.Target);
            resolver.OnReferenceHeld = _ => held++;
            resolver.Clear(key.ToString(), 2);
            Assert.Contains("alias 2", Assert.Single(RadicleSceneSource.EmptyReferenceAliases(RecordEnvironmentAdapter.Of(env), key.ToString(), resolver)));
            Assert.Equal(0, held);
            resolver.ForceRefTo(key.ToString(), 2, reference.ToString());
            Assert.Empty(RadicleSceneSource.EmptyReferenceAliases(RecordEnvironmentAdapter.Of(env), key.ToString(), resolver));
            Assert.Equal(1, held);
        });
    }

    [Fact]
    public void AForcedIntoAliasIsJudgedAndFilledByTheAliasesThatForceIntoIt()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(3);
        var stat = plugin.Stat();
        var aliases = plugin.Aliases(quest);
        aliases.Reference(1, ForcedIntoFlag).NoFill();
        aliases.Reference(2, OptionalFlag).ForcesInto(1).SpecificReference(stat);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var records = RecordEnvironmentAdapter.Of(env);

            var required = Assert.Single(RadicleSceneSource.ReadRequiredAliases(records, key.ToString())!);

            Assert.Equal(1, required.AliasId);
            Assert.Equal(new[] { 2 }, required.AnyOf);
            var resolver = new QuestAliasResolver(name => RadicleSceneSource.ReadAliasFills(records, name), fill => fill.Target);
            Assert.Equal(stat.ToString(), resolver.Resolve(key.ToString(), 2));
            Assert.Equal(stat.ToString(), resolver.Resolve(key.ToString(), 1));
        });
    }

    [Fact]
    public void AForcedIntoCollectionAliasKeepsItsOwnFill()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(3);
        var own = plugin.Stat();
        var source = plugin.Stat();
        var aliases = plugin.Aliases(quest);
        aliases.Collection(1, ForcedIntoFlag).SpecificReference(own);
        aliases.Reference(2, OptionalFlag).ForcesInto(1).SpecificReference(source);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var records = RecordEnvironmentAdapter.Of(env);

            Assert.Equal(1u, Assert.Single(QuestDefinition.ReadAll(records)).Aliases[0].Id);
            var resolver = new QuestAliasResolver(name => RadicleSceneSource.ReadAliasFills(records, name), fill => fill.Target);
            Assert.Equal(own.ToString(), resolver.Resolve(key.ToString(), 1));
        });
    }

    [Fact]
    public void AForcedIntoAliasTakesAnyOfItsSourcesThatResolves()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(4);
        var absent = plugin.Stat();
        var present = plugin.Stat();
        var aliases = plugin.Aliases(quest);
        aliases.Reference(1, ForcedIntoFlag).NoFill();
        aliases.Reference(2, OptionalFlag).ForcesInto(1).SpecificReference(absent);
        aliases.Reference(3, OptionalFlag).ForcesInto(1).SpecificReference(present);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var records = RecordEnvironmentAdapter.Of(env);

            var required = Assert.Single(RadicleSceneSource.ReadRequiredAliases(records, key.ToString())!);

            Assert.Equal(new[] { 2, 3 }, required.AnyOf);
            var resolver = new QuestAliasResolver(name => RadicleSceneSource.ReadAliasFills(records, name),
                fill => fill.Target == present.ToString() ? fill.Target : null);
            Assert.Equal(present.ToString(), resolver.Resolve(key.ToString(), 1));
        });
    }

    [Fact]
    public void ForcingSourcesKeepTheirOrderAndAnyOfThemMatchesADeath()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(4);
        var held = plugin.Stat();
        var present = plugin.Stat();
        var aliases = plugin.Aliases(quest);
        aliases.Reference(1, ForcedIntoFlag).NoFill();
        aliases.Reference(2, OptionalFlag).ForcesInto(1).NoFill();
        aliases.Reference(3, OptionalFlag).ForcesInto(1).SpecificReference(present);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var records = RecordEnvironmentAdapter.Of(env);
            var resolver = new QuestAliasResolver(name => RadicleSceneSource.ReadAliasFills(records, name), fill => fill.Target);
            resolver.ForceRefTo(key.ToString(), 2, held.ToString());
            Assert.Equal(held.ToString(), resolver.Resolve(key.ToString(), 1));
        });

        const string dead = "027411:Test.esm";
        var fallback = new QuestAliasResolver(_ => [new AliasFillDef(dead, 1, false, "000B00:Test.esm", dead, 2, [3]),
            new AliasFillDef(dead, 3, false, "000B00:Test.esm")], _ => null);
        Assert.Null(fallback.Resolve(dead, 1));
        (string, string, string)[] placed = [("000B00:Test.esm", "000B00:Test.esm", "F1:Test.esm")];
        Assert.Contains((dead, 1), fallback.UniqueSlotsOf("F1:Test.esm", placed));
        fallback.Clear(dead, 3);
        Assert.DoesNotContain((dead, 1), fallback.UniqueSlotsOf("F1:Test.esm", placed));
    }

    [Fact]
    public void ALocationForcedIntoAnAliasIsSeenByTheLocationAliasReader()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(3);
        var location = plugin.Record("LCTN");
        var aliases = plugin.Aliases(quest);
        aliases.Location(1, ForcedIntoFlag).NoFill();
        aliases.Location(2, OptionalFlag).ForcesInto(1).SpecificLocation(location);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            Assert.True(RadicleSceneSource.TryReadLocationAlias(RecordEnvironmentAdapter.Of(env), key.ToString(), 1, out var found));
            Assert.Equal(location.ToString(), found?.ToString());
        });
    }

    [Fact]
    public void AProbeSeesPastOnlyTheProbedQuestBeingStopped()
    {
        const string probed = "000830:Test.esm";
        const string other = "000831:Test.esm";
        var resolver = new QuestAliasResolver(
            quest => quest == probed
                ? new[] { new AliasFillDef(quest, 1, false, "000800:Test.esm"), new AliasFillDef(quest, 2, false, "", other, 1) }
                : new[] { new AliasFillDef(quest, 1, false, "000800:Test.esm") },
            fill => fill.Target);
        resolver.IsStopped = _ => true;

        Assert.Equal("000800:Test.esm", resolver.Probe(probed, 1));
        Assert.Null(resolver.Probe(probed, 2));
    }

    [Fact]
    public void ACollectionAliasIsJudgedOnceUnderItsOwnId()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(3);
        var aliases = plugin.Aliases(quest);
        aliases.Collection(1).NoFill();
        aliases.Collection(2, OptionalFlag).NoFill();
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var required = Assert.Single(RadicleSceneSource.ReadRequiredAliases(RecordEnvironmentAdapter.Of(env), key.ToString())!);

            Assert.Equal(1, required.AliasId);
            Assert.Equal(new[] { 1 }, required.AnyOf);
        });
    }

    [Fact]
    public void EveryRequiredAliasIsListedWhetherOrNotItHasAScript()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(8);
        var stat = plugin.Stat();
        var location = plugin.Record("LCTN");
        var aliases = plugin.Aliases(quest);
        aliases.Reference(7).SpecificReference(stat);
        aliases.Reference(1, OptionalFlag).SpecificReference(stat);
        aliases.Reference(2).NoFill();
        aliases.Reference(3).CreateReference(stat, at: 7);
        aliases.Location(4).SpecificLocation(location);
        aliases.Reference(5).UniqueActor(stat);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var required = RadicleSceneSource.ReadRequiredAliases(RecordEnvironmentAdapter.Of(env), key.ToString());

            Assert.NotNull(required);
            Assert.Equal(new[] { (7, 7), (2, 2), (3, 7), (5, 5) }, required!.Select(alias => (alias.AliasId, alias.Probe)));
        });
    }

    [Fact]
    public void ClearSuppressesAnAuthoredFillAndClearQuestRestoresIt()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(2);
        var reference = plugin.Stat();
        plugin.Aliases(quest).Reference(1).SpecificReference(reference);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var fills = RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), key.ToString());
            var resolver = new QuestAliasResolver(_ => fills, value => value.Target);
            Assert.Equal(reference.ToString(), resolver.Resolve(key.ToString(), 1));

            resolver.Clear(key.ToString(), 1);
            Assert.Null(resolver.Resolve(key.ToString(), 1));
            Assert.Empty(resolver.ActiveSlotsFor(reference.ToString()));

            resolver.ClearQuest(key.ToString());
            Assert.Equal(reference.ToString(), resolver.Resolve(key.ToString(), 1));
        });
    }

    [Fact]
    public void ForcedAliasSlotsAreCaseInsensitiveAndRestoredNullsStayCleared()
    {
        var resolver = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), _ => null);
        resolver.ForceRefTo("027411:Test.esm", 1, "F1:Test.esm");
        resolver.Clear("027411:Test.esm", 2);

        var captured = resolver.Capture();
        Assert.Equal(new ForcedAlias("027411:Test.esm", 1, "F1:Test.esm"), captured[0]);
        Assert.Equal(new ForcedAlias("027411:Test.esm", 2, null), captured[1]);

        var restored = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), _ => null);
        restored.Restore(captured);
        Assert.Equal("F1:Test.esm", restored.Resolve("027411:TEST.ESM", 1));
        Assert.Null(restored.Resolve("027411:test.esm", 2));
        Assert.Contains(("027411:Test.esm", 1), restored.ActiveSlotsFor("f1:test.esm"));
        Assert.Empty(restored.ActiveSlotsFor("F2:Test.esm"));
    }

    [Fact]
    public void AUniqueActorSlotStaysWithItsBaseAfterTheHolderDies()
    {
        var resolver = new QuestAliasResolver(_ => [new AliasFillDef("027411:Test.esm", 1, false, "000A00:Test.esm")], _ => null);
        Assert.Null(resolver.Resolve("027411:Test.esm", 1));
        Assert.Equal([("027411:Test.esm", 1)], resolver.UniqueSlotsOf("f1:test.esm", [("000a00:test.esm", "000a00:test.esm", "F1:Test.esm")]));
        Assert.Equal([("027411:Test.esm", 1)], resolver.UniqueSlotsOf("F1:Test.esm", [("000A00:Test.esm", "000B00:Test.esm", "F1:Test.esm")]));
        resolver.ForceRefTo("027411:Test.esm", 1, "F2:Test.esm");
        Assert.Empty(resolver.UniqueSlotsOf("F1:Test.esm", [("000A00:Test.esm", "000A00:Test.esm", "F1:Test.esm")]));
    }

    [Fact]
    public void AUniqueActorSlotDropsOutWhenItsExternalSourceIsForced()
    {
        var fills = new Dictionary<string, AliasFillDef[]>
        {
            ["027411:Test.esm"] = [new AliasFillDef("027411:Test.esm", 1, false, "000A00:Test.esm")],
            ["027412:Test.esm"] = [new AliasFillDef("027412:Test.esm", 2, false, "000A00:Test.esm", "027411:Test.esm", 1)],
        };
        var resolver = new QuestAliasResolver(quest => fills[quest], _ => null);
        Assert.Null(resolver.Resolve("027412:Test.esm", 2));
        (string, string, string)[] placed = [("000A00:Test.esm", "000A00:Test.esm", "F0:Test.esm")];
        Assert.Contains(("027411:Test.esm", 1), resolver.UniqueSlotsOf("F0:Test.esm", placed));
        Assert.Contains(("027412:Test.esm", 2), resolver.UniqueSlotsOf("F0:Test.esm", placed));
        resolver.ForceRefTo("027411:Test.esm", 1, "F1:Test.esm");
        Assert.Empty(resolver.UniqueSlotsOf("F0:Test.esm", placed));
    }

    [Fact]
    public void AUniqueActorSlotDoesNotPassToAnotherReferenceOfItsBase()
    {
        string? live = "F2:Test.esm";
        var resolver = new QuestAliasResolver(_ => [new AliasFillDef("027411:Test.esm", 1, false, "000A00:Test.esm")], _ => live);
        Assert.Equal("F2:Test.esm", resolver.Resolve("027411:Test.esm", 1));
        (string, string, string)[] placed = [("000A00:Test.esm", "000A00:Test.esm", "F1:Test.esm"), ("000A00:Test.esm", "000A00:Test.esm", "F2:Test.esm")];
        Assert.Empty(resolver.UniqueSlotsOf("F1:Test.esm", placed));
        Assert.Empty(resolver.UniqueSlotsOf("F2:Test.esm", placed));
        live = null;
        Assert.Equal([("027411:Test.esm", 1)], resolver.UniqueSlotsOf("F1:Test.esm", placed));
        Assert.Empty(resolver.UniqueSlotsOf("F2:Test.esm", placed));
    }

    [Fact]
    public void ActiveSlotsForDropsFillsAfterTheEnvironmentVersionChanges()
    {
        object environment = new();
        var target = "000900:Test.esm";
        var resolver = new QuestAliasResolver(_ => new[] { new AliasFillDef("000800:Test.esm", 1, true, target) }, fill => fill.Target, () => environment);
        Assert.Equal(target, resolver.Resolve("000800:Test.esm", 1));
        Assert.Contains(("000800:Test.esm", 1), resolver.ActiveSlotsFor(target));

        environment = new object();
        target = "000A00:Test.esm";
        Assert.Equal(target, resolver.Resolve("000800:Test.esm", 1));
        Assert.DoesNotContain(("000800:Test.esm", 1), resolver.ActiveSlotsFor("000900:Test.esm"));
        Assert.Contains(("000800:Test.esm", 1), resolver.ActiveSlotsFor(target));
    }

    [Fact]
    public void EmptyFillListsAreRetriedAfterAnEnvironmentChange()
    {
        var calls = 0;
        var empty = true;
        object environment = new();
        var resolver = new QuestAliasResolver(_ => { calls++; return empty ? Array.Empty<AliasFillDef>() : new[] { new AliasFillDef("000800:Test.esm", 1, true, "T:Test.esm") }; }, fill => fill.Target, () => environment);
        Assert.Null(resolver.Resolve("000800:Test.esm", 1));
        empty = false;
        Assert.Equal("T:Test.esm", resolver.Resolve("000800:Test.esm", 1));
        Assert.Equal(2, calls);
        environment = new object();
        Assert.Equal("T:Test.esm", resolver.Resolve("000800:Test.esm", 1));
        Assert.Equal(3, calls);
    }

    [Fact]
    public void LocationAliasReferenceUsesAddedRowsBeforeMasterRowsAndSkipsRemovedReferences()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(5);
        var location = plugin.Record("LCTN");
        var refTypeA = plugin.Record("LCRT");
        var refTypeB = plugin.Record("LCRT");
        var refTypeC = plugin.Record("LCRT");
        var removed = plugin.Stat();
        var added = plugin.Stat();
        var master = plugin.Stat();
        plugin.File.SetSubrecordBytes(location, "RCSR", U32(removed.LocalId));
        plugin.File.SetSubrecordBytes(location, "LCSR", U32(
            refTypeA.LocalId, master.LocalId, 0, 0,
            refTypeB.LocalId, removed.LocalId, 0, 0));
        plugin.File.SetSubrecordBytes(location, "ACSR", U32(
            refTypeA.LocalId, added.LocalId, 0, 0,
            refTypeC.LocalId, removed.LocalId, 0, 0));
        plugin.Aliases(quest).Location(1).SpecificLocation(location);
        plugin.Aliases(quest).Reference(2).LocationAliasReference(1, refTypeA);
        plugin.Aliases(quest).Reference(3).LocationAliasReference(1, refTypeB);
        plugin.Aliases(quest).Reference(4).LocationAliasReference(1, refTypeC);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var fills = RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), key.ToString()).ToDictionary(fill => fill.AliasId);
            Assert.Equal(added.ToString(), fills[2].Target);
            Assert.DoesNotContain(3, fills.Keys);
            Assert.DoesNotContain(4, fills.Keys);
            Assert.True(fills[2].Specific);

            var again = RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), key.ToString()).ToDictionary(fill => fill.AliasId);
            Assert.Equal(fills[2], again[2]);
        });
    }

    [Fact]
    public void LocationAliasReferenceOfASpecificLocationResolvesRepeatedly()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(8);
        var location = plugin.Record("LCTN");
        var refType = plugin.Record("LCRT");
        var reference = plugin.Stat();
        plugin.File.SetSubrecordBytes(location, "LCSR", U32(refType.LocalId, reference.LocalId, 0, 0));
        plugin.Aliases(quest).Location(6).SpecificLocation(location);
        plugin.Aliases(quest).Reference(7).LocationAliasReference(6, refType);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            for (var i = 0; i < 3; i++)
            {
                var fills = RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), key.ToString());
                Assert.Equal(reference.ToString(), Assert.Single(fills, fill => fill.AliasId == 7).Target);
            }
        });
    }

    [Fact]
    public void ReferenceAliasLocationTakesTheLocationOfADirectReferenceAlias()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(4);
        var location = plugin.Record("LCTN");
        var refType = plugin.Record("LCRT");
        var reference = plugin.PlacedRef();
        var locatedRef = plugin.Stat();
        plugin.File.SetSubrecordBytes(reference, "XLRL", U32(location.LocalId));
        plugin.File.SetSubrecordBytes(location, "LCSR", U32(refType.LocalId, locatedRef.LocalId, 0, 0));
        plugin.Aliases(quest).Reference(1).SpecificReference(reference);
        plugin.Aliases(quest).Location(2).ReferenceAliasLocation(1);
        plugin.Aliases(quest).Reference(3).LocationAliasReference(2, refType);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var fills = RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), key.ToString());
            Assert.Contains(fills, fill => fill.AliasId == 1 && fill.Target == reference.ToString());
            Assert.Contains(fills, fill => fill.AliasId == 3 && fill.Target == locatedRef.ToString());
        });
    }

    [Fact]
    public void ExternalAliasLocationResolvesAcrossQuests()
    {
        using var plugin = new QuestPlugin();
        var baseQuest = plugin.Quest(2);
        var location = plugin.Record("LCTN");
        var refType = plugin.Record("LCRT");
        var locatedRef = plugin.Stat();
        plugin.File.SetSubrecordBytes(location, "LCSR", U32(refType.LocalId, locatedRef.LocalId, 0, 0));
        plugin.Aliases(baseQuest).Location(1).SpecificLocation(location);

        var topQuest = plugin.Quest(4);
        plugin.Aliases(topQuest).Location(2).ExternalAliasLocation(baseQuest, 1);
        plugin.Aliases(topQuest).Reference(3).LocationAliasReference(2, refType);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var topKey = $"{(uint)topQuest.LocalId:X6}:{Plugin}";
            var fills = RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), topKey);
            Assert.Contains(fills, fill => fill.AliasId == 3 && fill.Target == locatedRef.ToString());
        });
    }

    [Fact]
    public void ReferenceAliasLocationCanTakeItsSourceFromAnExternalAliasReference()
    {
        using var plugin = new QuestPlugin();
        var baseQuest = plugin.Quest(2);
        var location = plugin.Record("LCTN");
        var reference = plugin.PlacedRef();
        var refType = plugin.Record("LCRT");
        var locatedRef = plugin.Stat();
        plugin.File.SetSubrecordBytes(reference, "XLRL", U32(location.LocalId));
        plugin.File.SetSubrecordBytes(location, "LCSR", U32(refType.LocalId, locatedRef.LocalId, 0, 0));
        plugin.Aliases(baseQuest).Reference(1).SpecificReference(reference);

        var topQuest = plugin.Quest(4);
        plugin.Aliases(topQuest).Reference(1).ExternalAliasReference(baseQuest, 1);
        plugin.Aliases(topQuest).Location(2).ReferenceAliasLocation(1);
        plugin.Aliases(topQuest).Reference(3).LocationAliasReference(2, refType);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var topKey = $"{(uint)topQuest.LocalId:X6}:{Plugin}";
            var fills = RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), topKey);
            Assert.Contains(fills, fill => fill.AliasId == 1 && fill.Target == reference.ToString());
            Assert.Contains(fills, fill => fill.AliasId == 3 && fill.Target == locatedRef.ToString());
        });
    }

    [Fact]
    public void ExternalAliasReferenceCopiesSpecificAndTargetThroughAChain()
    {
        using var plugin = new QuestPlugin();
        var baseQuest = plugin.Quest(2);
        var reference = plugin.Stat();
        plugin.Aliases(baseQuest).Reference(1).SpecificReference(reference);

        var middleQuest = plugin.Quest(3);
        plugin.Aliases(middleQuest).Reference(2).ExternalAliasReference(baseQuest, 1);

        var topQuest = plugin.Quest(4);
        plugin.Aliases(topQuest).Reference(3).ExternalAliasReference(middleQuest, 2);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var topKey = $"{(uint)topQuest.LocalId:X6}:{Plugin}";
            var fill = Assert.Single(RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), topKey));
            Assert.Equal(3, fill.AliasId);
            Assert.True(fill.Specific);
            Assert.Equal(reference.ToString(), fill.Target);
            var middleKey = $"{(uint)middleQuest.LocalId:X6}:{Plugin}";
            var baseKey = $"{(uint)baseQuest.LocalId:X6}:{Plugin}";
            var resolver = new QuestAliasResolver(q => RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), q), f => f.Target);
            Assert.Equal(reference.ToString(), resolver.Resolve(topKey, 3));
            resolver.ForceRefTo(baseKey, 1, "123456:Test.esm");
            Assert.Equal("123456:Test.esm", resolver.Resolve(topKey, 3));
            Assert.Contains((topKey, 3), resolver.ActiveSlotsFor("123456:Test.esm"));
            resolver.ForceRefTo(middleKey, 2, "654321:Test.esm");
            Assert.Equal("654321:Test.esm", resolver.Resolve(topKey, 3));
            resolver.Clear(middleKey, 2);
            Assert.Null(resolver.Resolve(topKey, 3));
        });
    }

    [Fact]
    public void ExternalAliasReferenceCyclesResolveToNothingWithoutRecursingForever()
    {
        using var plugin = new QuestPlugin();
        var first = plugin.Quest(2);
        var second = plugin.Quest(2);
        plugin.Aliases(first).Reference(1).ExternalAliasReference(second, 1);
        plugin.Aliases(second).Reference(1).ExternalAliasReference(first, 1);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var firstKey = $"{(uint)first.LocalId:X6}:{Plugin}";
            var secondKey = $"{(uint)second.LocalId:X6}:{Plugin}";
            Assert.All(RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), firstKey), fill => Assert.Empty(fill.Target));
            Assert.All(RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), secondKey), fill => Assert.Empty(fill.Target));
            var resolver = new QuestAliasResolver(q => RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), q), f => f.Target);
            Assert.Null(resolver.Resolve(firstKey, 1));
            Assert.Null(resolver.Resolve(secondKey, 1));
        });
    }

    [Fact]
    public void RuntimeExternalAliasCycleStopsWithoutResolvingAnActor()
    {
        var resolver = new QuestAliasResolver(q => q == "A"
            ? new[] { new AliasFillDef("A", 2, false, "", "B", 3) }
            : new[] { new AliasFillDef("B", 3, false, "", "A", 2) }, _ => "unexpected");
        Assert.Null(resolver.Resolve("A", 2));
        resolver.ForceRefTo("B", 3, "actor");
        Assert.Equal("actor", resolver.Resolve("A", 2));
    }

    [Fact]
    public void UnresolvedExternalAliasIsReportedOnlyWhenTheAliasIsRequired()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(3);
        plugin.Aliases(quest).Reference(1).ExternalAliasReference(quest, 99);
        plugin.Aliases(quest).Reference(2, OptionalFlag).ExternalAliasReference(quest, 99);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var report = RadicleSceneSource.ReadAliasFillsReport(RecordEnvironmentAdapter.Of(env), key.ToString());
            Assert.Empty(report.Fills);
            Assert.True(report.HasRequiredFailures);
            Assert.Contains(report.Failures, failure => failure.AliasId == 1 && failure.Required);
            Assert.Contains(report.Failures, failure => failure.AliasId == 2 && !failure.Required);
        });
    }

    [Fact]
    public void AnUnresolvedLocationReferenceTypeIsReportedForRequiredAndOptionalAliases()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(4);
        var location = plugin.Record("LCTN");
        var refType = plugin.Record("LCRT");
        plugin.Aliases(quest).Location(1).SpecificLocation(location);
        plugin.Aliases(quest).Reference(2).LocationAliasReference(1, refType);
        plugin.Aliases(quest).Reference(3, OptionalFlag).LocationAliasReference(1, refType);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var report = RadicleSceneSource.ReadAliasFillsReport(RecordEnvironmentAdapter.Of(env), key.ToString());
            Assert.Empty(report.Fills);
            Assert.True(report.HasRequiredFailures);
            Assert.Contains(report.Failures, failure => failure.AliasId == 2 && failure.Required && failure.Reason.Contains("location reference type", StringComparison.Ordinal));
            Assert.Contains(report.Failures, failure => failure.AliasId == 3 && !failure.Required);
        });
    }

    [Fact]
    public void AMissingSpecificReferenceTargetIsAReportedFailure()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(3);
        plugin.Aliases(quest).Reference(1).SpecificReference(0);
        plugin.Aliases(quest).Reference(2, OptionalFlag).SpecificReference(0);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var report = RadicleSceneSource.ReadAliasFillsReport(RecordEnvironmentAdapter.Of(env), key.ToString());
            Assert.Empty(report.Fills);
            Assert.True(report.HasRequiredFailures);
            var required = Assert.Single(report.Failures, failure => failure.AliasId == 1);
            Assert.True(required.Required);
            Assert.Contains("missing", required.Reason);
            Assert.False(Assert.Single(report.Failures, failure => failure.AliasId == 2).Required);
        });
    }

    [Fact]
    public void AnUnimplementedFillTypeFailsOnlyForRequiredAliases()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(3);
        var template = plugin.Record("NPC_");
        plugin.Aliases(quest).Reference(1).CreateReference(template);
        plugin.Aliases(quest).Reference(2, OptionalFlag).CreateReference(template);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var report = RadicleSceneSource.ReadAliasFillsReport(RecordEnvironmentAdapter.Of(env), key.ToString());
            Assert.Empty(report.Fills);
            Assert.True(report.HasRequiredFailures);
            Assert.Contains(report.Failures, failure => failure.AliasId == 1 && failure.Required && failure.FillType == "CreateReference");
            Assert.Contains(report.Failures, failure => failure.AliasId == 2 && !failure.Required);
        });
    }

    [Fact]
    public void CreateReferenceAliasesArePlacedAtTheirAnchorOnceWhenTheQuestStarts()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(5);
        var anchor = plugin.PlacedRef();
        var template = plugin.Record("NPC_");
        plugin.Aliases(quest).Reference(1).SpecificReference(anchor);
        plugin.Aliases(quest).Reference(2).CreateReference(template, 1);
        plugin.Aliases(quest).Reference(3).CreateReference(template, 1, 0x8000);
        plugin.Aliases(quest).Reference(4).CreateReference(template, 9);
        plugin.Aliases(quest).Reference(5, 1u << 15).CreateReference(template, 1);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var questKey = key.ToString();
            var creates = RadicleSceneSource.ReadAliasCreates(RecordEnvironmentAdapter.Of(env), questKey);
            Assert.Equal([2, 3, 4, 5], creates.Select(create => create.AliasId));
            Assert.All(creates, create => Assert.Equal(template.ToString(), create.Object));
            Assert.Equal([false, true, false, false], creates.Select(create => create.Inside));
            var resolver = new QuestAliasResolver(q => RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), q), f => f.Target);
            var placed = new List<(string Anchor, string Object, bool Disabled)>();
            string Place(string at, AliasCreateDef create) { placed.Add((at, create.Object, create.Disabled)); return $"000AB{create.AliasId}:Placed.esm"; }

            resolver.CreateReferences(creates, Place);
            resolver.CreateReferences(creates, Place);

            Assert.Equal([(anchor.ToString(), template.ToString(), false), (anchor.ToString(), template.ToString(), true)], placed);
            Assert.Equal("000AB2:Placed.esm", resolver.Resolve(questKey, 2));
            Assert.Equal("000AB5:Placed.esm", resolver.Resolve(questKey, 5));
            Assert.Null(resolver.Resolve(questKey, 3));
            Assert.Null(resolver.Resolve(questKey, 4));
            Assert.Contains(RadicleSceneSource.ReadAliasFillsReport(RecordEnvironmentAdapter.Of(env), questKey).Failures, failure => failure.AliasId == 4);
        });
    }

    [Fact]
    public void AConditionedCreateReferenceAliasIsNeverPlaced()
    {
        const string quest = "000805:Test.esm";
        var resolver = new QuestAliasResolver(q => new[] { new AliasFillDef(q, 1, false, "000800:Test.esm") },
            fill => fill.Target == "000800:Test.esm" ? "000801:Test.esm" : null);
        var placed = new List<(string Anchor, int Alias)>();
        string Place(string at, AliasCreateDef create) { placed.Add((at, create.AliasId)); return $"000AB{create.AliasId}:Placed.esm"; }

        resolver.CreateReferences(
        [
            new AliasCreateDef(quest, 2, "000900:Test.esm", 1, Inside: false, Conditioned: false, Disabled: false),
            new AliasCreateDef(quest, 3, "000900:Test.esm", 1, Inside: false, Conditioned: true, Disabled: false),
        ], Place);
        resolver.RetryCreates();

        Assert.Equal([("000801:Test.esm", 2)], placed);
        Assert.Equal("000AB2:Placed.esm", resolver.Resolve(quest, 2));
        Assert.Null(resolver.Resolve(quest, 3));
    }

    [Fact]
    public void ACreateReferenceWhoseAnchorIsNotLoadedYetIsPlacedOnALaterRetryAndDroppedOnReset()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(2);
        var anchor = plugin.PlacedRef();
        var template = plugin.Record("NPC_");
        plugin.Aliases(quest).Reference(1).SpecificReference(anchor);
        plugin.Aliases(quest).Reference(2).CreateReference(template, 1);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var questKey = key.ToString();
            var creates = RadicleSceneSource.ReadAliasCreates(RecordEnvironmentAdapter.Of(env), questKey);
            var resolver = new QuestAliasResolver(q => RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), q), f => f.Target);
            var loaded = false;
            var tries = 0;
            string? Place(string at, AliasCreateDef create) { tries++; return loaded ? $"000AB{tries}:Placed.esm" : null; }

            resolver.CreateReferences(creates, Place);
            Assert.Null(resolver.Resolve(questKey, 2));
            resolver.RetryCreates();
            loaded = true;
            resolver.RetryCreates();
            resolver.RetryCreates();
            Assert.Equal(3, tries);
            Assert.Equal("000AB3:Placed.esm", resolver.Resolve(questKey, 2));

            resolver.ClearQuest(questKey);
            loaded = false;
            resolver.CreateReferences(creates, Place);
            resolver.ClearQuest(questKey);
            loaded = true;
            resolver.RetryCreates();
            Assert.Equal(4, tries);
            Assert.Null(resolver.Resolve(questKey, 2));
        });
    }

    [Fact]
    public void CreateReferencesDoesNotRetryEarlierQuestsPendingCreates()
    {
        const string questA = "000810:Test.esm";
        const string questB = "000811:Test.esm";
        var resolver = new QuestAliasResolver(
            q => new[] { new AliasFillDef(q, 1, false, "000800:Test.esm") },
            fill => fill.Target == "000800:Test.esm" ? "000801:Test.esm" : null);
        var attempts = new List<string>();
        string? Place(string at, AliasCreateDef create) { attempts.Add(create.Quest); return null; }

        resolver.CreateReferences([new AliasCreateDef(questA, 2, "000900:Test.esm", 1, Inside: false, Conditioned: false, Disabled: false)], Place);
        resolver.CreateReferences([new AliasCreateDef(questB, 2, "000901:Test.esm", 1, Inside: false, Conditioned: false, Disabled: false)], Place);

        Assert.Equal([questA, questB], attempts);
        resolver.RetryCreates();
        Assert.Equal([questA, questB, questA, questB], attempts);
    }

    [Fact]
    public void CreateReferencesPlacesDependentQuestCreateWhenExternalAnchorIsPopulated()
    {
        const string questA = "000812:Test.esm";
        const string questB = "000813:Test.esm";
        const string unrelated = "000814:Test.esm";
        var resolver = new QuestAliasResolver(
            q => q switch
            {
                questA => new[] { new AliasFillDef(q, 1, false, "", ExternalQuest: questB, ExternalAlias: 2) },
                questB => new[] { new AliasFillDef(q, 1, false, "000800:Test.esm") },
                unrelated => new[] { new AliasFillDef(q, 1, false, "000800:Test.esm") },
                _ => Array.Empty<AliasFillDef>(),
            },
            fill => fill.Target == "000800:Test.esm" ? "000801:Test.esm" : null);
        var placed = new List<(string Quest, int Alias, string Anchor)>();
        var unrelatedTries = 0;

        resolver.CreateReferences(
            [new AliasCreateDef(unrelated, 2, "000902:Test.esm", 1, Inside: false, Conditioned: false, Disabled: false)],
            (_, _) => { unrelatedTries++; return null; });
        resolver.CreateReferences(
            [new AliasCreateDef(questA, 2, "000900:Test.esm", 1, Inside: false, Conditioned: false, Disabled: false)],
            (anchor, create) => { placed.Add((create.Quest, create.AliasId, anchor)); return "000AB2:Placed.esm"; });

        Assert.Null(resolver.Resolve(questA, 2));
        Assert.Empty(placed);
        Assert.Equal(1, unrelatedTries);

        resolver.CreateReferences(
            [new AliasCreateDef(questB, 2, "000901:Test.esm", 1, Inside: false, Conditioned: false, Disabled: false)],
            (anchor, create) => { placed.Add((create.Quest, create.AliasId, anchor)); return "000AB1:Placed.esm"; });

        Assert.Equal("000AB1:Placed.esm", resolver.Resolve(questB, 2));
        Assert.Equal("000AB2:Placed.esm", resolver.Resolve(questA, 2));
        Assert.Equal([(questB, 2, "000801:Test.esm"), (questA, 2, "000AB1:Placed.esm")], placed);
        Assert.Equal(1, unrelatedTries);
    }

    [Fact]
    public void CreateReferencesWakesDependentCreateWhenIntermediateChainedExternalAliasIsForced()
    {
        const string questA = "000820:Test.esm";
        const string questB = "000821:Test.esm";
        const string questC = "000822:Test.esm";
        var resolver = new QuestAliasResolver(
            q => q switch
            {
                questA => new[] { new AliasFillDef(q, 1, false, "", ExternalQuest: questB, ExternalAlias: 2) },
                questB => new[] { new AliasFillDef(q, 2, false, "", ExternalQuest: questC, ExternalAlias: 3) },
                _ => Array.Empty<AliasFillDef>(),
            },
            _ => null);
        var placed = new List<(string Quest, int Alias, string Anchor)>();

        resolver.CreateReferences(
            [new AliasCreateDef(questA, 2, "000900:Test.esm", 1, Inside: false, Conditioned: false, Disabled: false)],
            (anchor, create) => { placed.Add((create.Quest, create.AliasId, anchor)); return "000AB9:Placed.esm"; });

        Assert.Null(resolver.Resolve(questA, 2));
        Assert.Empty(placed);

        resolver.ForceRefTo(questB, 2, "000777:Forced.esm");

        Assert.Equal("000AB9:Placed.esm", resolver.Resolve(questA, 2));
        Assert.Equal([(questA, 2, "000777:Forced.esm")], placed);
    }

    [Fact]
    public void CreateReferencesKeepsCurrentAndRemainingCreatesPendingWhenPlacementThrows()
    {
        const string quest = "000830:Test.esm";
        var resolver = new QuestAliasResolver(
            _ => [new AliasFillDef(quest, 0, false, "000100:Anchor.esm")],
            fill => fill.Target);
        var failFirst = true;
        var placed = new List<int>();

        Assert.Throws<InvalidOperationException>(() => resolver.CreateReferences(
            [
                new AliasCreateDef(quest, 1, "000901:Test.esm", 0, Inside: false, Conditioned: false, Disabled: false),
                new AliasCreateDef(quest, 2, "000902:Test.esm", 0, Inside: false, Conditioned: false, Disabled: false),
            ],
            (_, create) =>
            {
                if (failFirst)
                {
                    failFirst = false;
                    throw new InvalidOperationException("transient placement failure");
                }
                placed.Add(create.AliasId);
                return $"000AC{create.AliasId}:Placed.esm";
            }));

        Assert.Null(resolver.Resolve(quest, 1));
        Assert.Null(resolver.Resolve(quest, 2));

        resolver.RetryCreates();

        Assert.Equal("000AC1:Placed.esm", resolver.Resolve(quest, 1));
        Assert.Equal("000AC2:Placed.esm", resolver.Resolve(quest, 2));
        Assert.Equal([1, 2], placed);
    }

    [Fact]
    public void ExternalAliasesFollowAScriptFilledSourceAndThePlayerAlias()
    {
        using var plugin = new QuestPlugin();
        var source = plugin.Quest(2);
        plugin.Aliases(source).Reference(1).NoFill();
        var quest = plugin.Quest(4);
        plugin.Aliases(quest).Reference(2).ExternalAliasReference(source, 1);
        plugin.Aliases(quest).Reference(3).ExternalAliasReference(source, -2);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var sourceKey = $"{(uint)source.LocalId:X6}:{Plugin}";
            var questKey = $"{(uint)quest.LocalId:X6}:{Plugin}";
            var resolver = new QuestAliasResolver(q => RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), q), f => f.Target);
            Assert.Null(resolver.Resolve(questKey, 2));
            Assert.Contains(RadicleSceneSource.ReadAliasFillsReport(RecordEnvironmentAdapter.Of(env), questKey).Failures, failure => failure.AliasId == 2);
            resolver.ForceRefTo(sourceKey, 1, "000ABC:Placed.esm");
            Assert.Equal("000ABC:Placed.esm", resolver.Resolve(questKey, 2));
            Assert.Equal(SceneRuntime.PlayerRefKey, resolver.Resolve(questKey, 3));
        });
    }

    [Fact]
    public void ALoadedModelConditionMarksOnlyAnAliasThatCannotBeFilled()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(3);
        plugin.Aliases(quest).Reference(1).CreateReference(plugin.Record("NPC_"));
        plugin.Aliases(quest).Reference(2).NoFill();
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var loaded = Radicle.Interop.ConditionFunctions.Id("HasLoaded3D")!.Value;
            bool Unfillable(int alias, string? owner) => Assert.Single(RadicleSceneSource.CompletionGate(RecordEnvironmentAdapter.Of(env), env.Winner(key)!.Value, key, [],
                [new DialogueCondition(0, 0x3F800000, loaded, 0, 0, 0, 5, 0, alias, null, null)], owner)!).Unfillable;

            Assert.True(Unfillable(1, key.ToString()));
            Assert.False(Unfillable(2, key.ToString()));
            Assert.False(Unfillable(1, null));
        });
    }

    [Fact]
    public void AliasesWithoutAnAuthoredFillAreNotFailures()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(2);
        plugin.Aliases(quest).Reference(1).NoFill();
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var report = RadicleSceneSource.ReadAliasFillsReport(RecordEnvironmentAdapter.Of(env), key.ToString());
            Assert.Empty(report.Fills);
            Assert.Empty(report.Failures);
            Assert.False(report.HasRequiredFailures);
        });
    }

    [Fact]
    public void AResolvedRequiredAliasIsNotAFailure()
    {
        using var plugin = new QuestPlugin();
        var quest = plugin.Quest(2);
        var reference = plugin.Stat();
        plugin.Aliases(quest).Reference(1).SpecificReference(reference);
        WithEnvironment(plugin.ToBytes, (env, key) =>
        {
            var report = RadicleSceneSource.ReadAliasFillsReport(RecordEnvironmentAdapter.Of(env), key.ToString());
            Assert.Single(report.Fills);
            Assert.Empty(report.Failures);
            Assert.False(report.HasRequiredFailures);
        });
    }

    internal sealed class QuestPlugin : IDisposable
    {
        public QuestPlugin()
        {
            File.SetNextFormId(0x800);
        }

        public PluginFile File { get; } = PluginFile.Create(Plugin);

        public FormKey Quest(uint nextAliasId)
        {
            var quest = File.CreateRawRecord("QUST", 131);
            File.SetSubrecordBytes(quest, "DNAM", new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            File.SetSubrecordBytes(quest, "ANAM", U32(nextAliasId));
            return quest;
        }

        public FormKey Record(string signature) => File.CreateRawRecord(signature, 131);

        public FormKey Stat() => Record("STAT");

        public FormKey PlacedRef()
        {
            var cell = File.CreateInteriorCell("AliasCell");
            return File.CreateRawCellChild(cell, "REFR");
        }

        private readonly Dictionary<FormKey, Aliases> _aliases = new();

        public Aliases Aliases(FormKey quest)
        {
            if (!_aliases.TryGetValue(quest, out var aliases)) _aliases[quest] = aliases = new Aliases(File, quest);
            return aliases;
        }

        public byte[] ToBytes() => File.ToBytes();

        public void Dispose() => File.Dispose();
    }

    internal sealed class Aliases(PluginFile file, FormKey quest)
    {
        private readonly Dictionary<string, int> _occurrences = new(StringComparer.Ordinal);

        public Alias Reference(uint id, uint flags = 0) => Add("ALST", U32(id), flags, $"Ref{id}");
        public Alias Location(uint id, uint flags = 0) => Add("ALLS", U32(id), flags, $"Loc{id}");

        public Alias Collection(uint id, uint flags = 0)
        {
            Put("ALCS", U32(id));
            Put("ALMI", new byte[] { 1 });
            return Reference(id, flags);
        }

        private Alias Add(string start, byte[] id, uint flags, string name)
        {
            Put(start, id);
            Put("ALID", Z(name));
            Put("FNAM", U32(flags));
            return new Alias(this);
        }

        internal void Put(string signature, byte[] bytes)
        {
            _occurrences.TryGetValue(signature, out var occurrence);
            _occurrences[signature] = occurrence + 1;
            file.SetSubrecordBytes(quest, signature, bytes, occurrence);
        }
    }

    internal sealed class Alias(Aliases aliases)
    {
        public void SpecificReference(uint target) { Put("ALFR", U32(target)); End(); }
        public void SpecificReference(FormKey target) => SpecificReference(target.LocalId);
        public void UniqueActor(FormKey target) { Put("ALUA", U32(target.LocalId)); End(); }
        public void ExternalAliasReference(FormKey targetQuest, int alias) =>
            PutAll(("ALEQ", U32(targetQuest.LocalId)), ("ALEA", U32((uint)alias)));
        public void LocationAliasReference(int locationAlias, FormKey refType) =>
            PutAll(("ALFA", U32((uint)locationAlias)), ("ALRT", U32(refType.LocalId)));
        public void SpecificLocation(FormKey location) { Put("ALFL", U32(location.LocalId)); End(); }
        public void ReferenceAliasLocation(int referenceAlias) { Put("ALFA", U32((uint)referenceAlias)); End(); }
        public void ExternalAliasLocation(FormKey targetQuest, int alias) =>
            PutAll(("ALEQ", U32((uint)targetQuest.LocalId)), ("ALEA", U32((uint)alias)));
        public void CreateReference(FormKey template, short at = 0, ushort mode = 0) =>
            PutAll(("ALCO", U32((uint)template.LocalId)), ("ALCA", U32((ushort)at | ((uint)mode << 16))));
        public void NoFill() => End();
        public void FromEvent(uint eventType, uint member) => PutAll(("ALFE", U32(eventType)), ("ALFD", U32(member)));

        private byte[]? _condition;

        public Alias When(byte[] condition)
        {
            _condition = condition;
            return this;
        }

        public Alias ForcesInto(uint target)
        {
            Put("ALFI", U32(target));
            return this;
        }

        private void Put(string signature, byte[] bytes) => aliases.Put(signature, bytes);

        private void PutAll(params (string Signature, byte[] Bytes)[] rows)
        {
            foreach (var row in rows) aliases.Put(row.Signature, row.Bytes);
            End();
        }

        // Constraint: the reader only accepts alias conditions after the fill subrecords.
        private void End()
        {
            if (_condition is not null) Put("CTDA", _condition);
            aliases.Put("ALED", Array.Empty<byte>());
        }
    }

    internal static byte[] U32(params uint[] values)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (var value in values) writer.Write(value);
        return stream.ToArray();
    }

    private static byte[] Z(string text) => Encoding.UTF8.GetBytes(text + "\0");
}

public sealed class QuestDynamicStartTests : HostFixture
{
    private const string Quest = "000800:QuestProbe.esp";

    private static QuestStartupInput MidGameInput() => QuestStartupBindingTests.Input() with { StartGameEnabled = false };

    [Fact]
    public void StoryQuestDecodesAndStartsOnlyWhenNoAliasesNeedEventContext()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.DecodeQuest = _ => MidGameInput() with { Aliases = 1 };
        Assert.False(session.StartStoryQuest(Quest).Applied);
        Assert.DoesNotContain(Quest, session.Quests.Started);

        var noAliases = Session(QuestStartupBindingTests.Gate(), null);
        noAliases.DecodeQuest = _ => MidGameInput();
        Assert.True(noAliases.StartStoryQuest(Quest).Applied);
        Assert.Contains(Quest, noAliases.Quests.Started);
        Assert.Single(noAliases.DecodedQuestStartup);
    }

    [Fact]
    public void AStoryQuestStartsAgainAfterStopOrResetButNotAfterCompletion()
    {
        var session = Session(TestHosts.Gate(
            (QuestRuntime.StartupOrderingKey, "ENGINE_POLICY"), (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"),
            (QuestRuntime.AliasFillKey, "ENGINE_POLICY"), (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("vmad.value_binding", "ENGINE_POLICY"), ("owner.engine_identity", "ENGINE_POLICY")), null);
        session.DecodeQuest = _ => MidGameInput();
        Assert.True(session.CanStartStoryQuest(Quest));
        Assert.True(session.StartStoryQuest(Quest).Applied);
        Assert.True(session.IsStoryQuestRunning(Quest));
        Assert.False(session.CanStartStoryQuest(Quest));

        foreach (var end in new[] { QuestNative.Stop, QuestNative.Reset })
        {
            Assert.True(session.QuestStages.Apply(Quest, end));
            Assert.False(session.IsStoryQuestRunning(Quest));
            Assert.True(session.CanStartStoryQuest(Quest));
            Assert.True(session.StartStoryQuest(Quest).Applied);
            Assert.True(session.IsStoryQuestRunning(Quest));
        }

        Assert.True(session.QuestStages.Apply(Quest, QuestNative.CompleteQuest));
        Assert.False(session.CanStartStoryQuest(Quest));
        Assert.False(session.StartStoryQuest(Quest).Applied);
    }

    [Fact]
    public void AStoppedStoryQuestWithoutScriptsRunsAgain()
    {
        var session = Session(TestHosts.Gate(
            (QuestRuntime.StartupOrderingKey, "ENGINE_POLICY"), (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"),
            (QuestRuntime.AliasFillKey, "ENGINE_POLICY"), (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("vmad.value_binding", "ENGINE_POLICY"), ("owner.engine_identity", "ENGINE_POLICY")), null);
        session.DecodeQuest = _ => MidGameInput();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Stop));
        Assert.DoesNotContain(Quest, session.Quests.Started);

        Assert.True(session.StartStoryQuest(Quest).Applied);

        Assert.Contains(Quest, session.Quests.Started);
        Assert.True(session.IsStoryQuestRunning(Quest));
    }

    [Fact]
    public void MalformedDecodedStartupSectionIsAFormatError()
    {
        var sections = new Dictionary<string, byte[]> { [QuestDecodedStartupSave.SectionName] = System.Text.Encoding.UTF8.GetBytes("{") };
        Assert.Throws<FormatException>(() => QuestDecodedStartupSave.Read(sections));
        sections[QuestDecodedStartupSave.SectionName] = System.Text.Encoding.UTF8.GetBytes("null");
        Assert.Throws<FormatException>(() => QuestDecodedStartupSave.Read(sections));
    }

    [Fact]
    public void PendingStartReusesItsDecodedRowWhenBatchDecoderIsAvailable()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        var singles = 0;
        var batches = 0;
        session.DecodeQuest = _ => { singles++; return MidGameInput(); };
        session.DecodeQuests = _ => { batches++; return Array.Empty<QuestStartupInput>(); };
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.Equal(1, singles);
        Assert.Equal(0, batches);
        Assert.Contains(Quest, session.Quests.Started);
    }

    [Fact]
    public void AJustStartedQuestsScriptsAreAttachedBeforeScenesTick()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.DecodeQuest = _ => MidGameInput();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        Assert.Empty(session.Quests.InstancesFor(Quest));
        var attachedAtTick = 0;
        session.TickScenes(() => attachedAtTick = session.Quests.InstancesFor(Quest).Count);
        Assert.Equal(1, attachedAtTick);
    }

    [Fact]
    public void BuildOneMatchesBuildForTheQuestAndIsNullForAnUnknownKey()
    {
        var directory = Directory.CreateTempSubdirectory("garden-build-one-");
        try
        {
            var path = Path.Combine(directory.FullName, QuestRecordBytes.PluginName);
            File.WriteAllBytes(path, QuestRecordBytes.StartupQuest());
            using var environment = RadicleEnvironment.Load(new[] { path });
            var expected = Assert.Single(RadicleQuestStartup.Build(environment));
            var one = RadicleQuestStartup.BuildOne(environment, expected.Quest);
            Assert.NotNull(one);
            Assert.Equal(expected.Quest, one!.Quest);
            Assert.Equal(expected.Scripts, one.Scripts);
            Assert.Equal(expected.Fragments, one.Fragments);
            Assert.Equal(expected.Stages!.Count, one.Stages!.Count);
            Assert.Null(RadicleQuestStartup.BuildOne(environment, "000801:" + QuestRecordBytes.PluginName));
            var batch = Assert.Single(RadicleQuestStartup.BuildFor(environment, new HashSet<string>(StringComparer.Ordinal) { expected.Quest }));
            Assert.Equal(expected.Quest, batch.Quest);
            Assert.Empty(RadicleQuestStartup.BuildFor(environment, new HashSet<string>(StringComparer.Ordinal) { "000801:" + QuestRecordBytes.PluginName }));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void BuildRetainsQuestOwnedScriptWhenAliasUsesTheSameName()
    {
        var directory = Directory.CreateTempSubdirectory("garden-shared-quest-script-");
        try
        {
            var path = Path.Combine(directory.FullName, QuestRecordBytes.PluginName);
            File.WriteAllBytes(path, QuestRecordBytes.QuestAndAliasSharingScriptName());
            using var environment = RadicleEnvironment.Load(new[] { path });
            var input = Assert.Single(RadicleQuestStartup.Build(environment));
            Assert.Empty(input.Unsupported!);
            Assert.Equal(new[] { "SharedQuestAliasScript" }, input.Scripts);
            var alias = Assert.Single(input.Metadata!.AliasScripts);
            Assert.Equal(1, alias.Alias);
            Assert.Equal("SharedQuestAliasScript", alias.Script);
            var ownedProperty = Assert.Single(input.Metadata.ScriptProperties);
            Assert.Equal("QuestValue", ownedProperty.Name);
            Assert.Equal(17, ownedProperty.Value.Integer);
            var aliasProperty = Assert.Single(input.Metadata.AliasProperties);
            Assert.Equal("AliasValue", aliasProperty.Name);
            Assert.Equal(29, aliasProperty.Value.Integer);
            Assert.Equal(1, aliasProperty.Alias);
        }
        finally { directory.Delete(true); }
    }

    public class FaultingHost : DispatchProxy
    {
        public IScriptHost Inner = null!;
        public string FaultMethod = "";
        public int FaultAt;
        private int _calls;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == FaultMethod && ++_calls == FaultAt) throw new InvalidOperationException("injected failure");
            try { return method.Invoke(Inner, args); }
            catch (TargetInvocationException error) when (error.InnerException is not null)
            {
                throw error.InnerException;
            }
        }
    }

    [Theory]
    [InlineData("Attach", 2)]
    [InlineData("Initialize", 2)]
    public void MidGameExceptionDiscardsEveryAttachedInstance(string method, int faultAt)
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = Session(gate, null);
        var host = DispatchProxy.Create<IScriptHost, FaultingHost>();
        var fault = (FaultingHost)host;
        fault.Inner = session.Host;
        fault.FaultMethod = method;
        fault.FaultAt = faultAt;
        var input = new QuestStartupInput(Quest, false, new[] { "QuestScript", "ReferenceAliasHours" }, 0, 0);
        var runtime = new QuestRuntime(gate);
        Assert.Throws<InvalidOperationException>(() => runtime.StartMidGame(input, host));
        Assert.Empty(session.Host.Instances);
        Assert.Empty(runtime.Started);
        Assert.True(runtime.StartMidGame(input, host).Applied);
    }

    [Theory]
    [InlineData("Attach", 2)]
    [InlineData("Initialize", 2)]
    public void NewGameExceptionDiscardsEveryAttachedInstance(string method, int faultAt)
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = Session(gate, null);
        var host = DispatchProxy.Create<IScriptHost, FaultingHost>();
        var fault = (FaultingHost)host;
        fault.Inner = session.Host;
        fault.FaultMethod = method;
        fault.FaultAt = faultAt;
        var input = new QuestStartupInput(Quest, true, new[] { "QuestScript", "ReferenceAliasHours" }, 0, 0);
        var runtime = new QuestRuntime(gate);
        Assert.Throws<InvalidOperationException>(() => runtime.StartNewGame(new[] { input }, host));
        Assert.Empty(session.Host.Instances);
        Assert.Empty(runtime.Started);
        Assert.True(runtime.StartNewGame(new[] { input }, host).Applied);
    }

    [Fact]
    public void CorrectedInputCanRetryWithoutReset()
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = Session(gate, null);
        var runtime = new QuestRuntime(gate);
        Assert.False(runtime.StartMidGame(MidGameInput() with { Scripts = new[] { "Missing" } }, session.Host).Applied);
        Assert.True(runtime.StartMidGame(MidGameInput(), session.Host).Applied);
    }

    [Fact]
    public void MissingDecoderRetainsPendingStartUntilInstalled()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.DoesNotContain(Quest, session.Quests.Started);
        session.DecodeQuest = _ => MidGameInput();
        session.RunQueuedFragments();
        Assert.Contains(Quest, session.Quests.Started);
    }

    [Fact]
    public void MissingBatchDecoderRetainsPendingStartUntilInstalled()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.DoesNotContain(Quest, session.Quests.Started);
        session.DecodeQuests = wanted => wanted.Select(_ => MidGameInput()).ToArray();
        session.RunQueuedFragments();
        Assert.Contains(Quest, session.Quests.Started);
    }

    [Fact]
    public void FailedDecodedStartRetriesWithFreshInput()
    {
        var gate = QuestStartupBindingTests.Gate();
        FaultingHost fault = null!;
        var session = BuildSession(gate, null, inner =>
        {
            var proxy = DispatchProxy.Create<IScriptHost, FaultingHost>();
            fault = (FaultingHost)proxy;
            fault.Inner = inner;
            fault.FaultMethod = "Attach";
            fault.FaultAt = 1;
            return proxy;
        });
        var calls = 0;
        session.DecodeQuest = _ =>
        {
            calls++;
            var input = MidGameInput();
            var properties = input.Metadata!.ScriptProperties.ToArray();
            properties[0] = properties[0] with { Value = properties[0].Value with { Integer = calls } };
            return input with { Metadata = input.Metadata with { ScriptProperties = properties } };
        };
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.Single(session.QuestStartFailures);
        Assert.DoesNotContain(Quest, session.Quests.Started);
        Assert.Empty(session.Quests.InstancesFor(Quest));
        Assert.Empty(session.DecodedQuestStartup);
        fault.FaultAt = 0;
        Assert.False(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.Contains(Quest, session.Quests.Started);
        Assert.Equal(2, calls);
        Assert.Single(session.Quests.InstancesFor(Quest));
        Assert.Equal(PapyrusValue.FromInt(2), session.Quests.InstancesFor(Quest)[0].Properties["Count"]);
        Assert.Single(session.DecodedQuestStartup);
    }

    [Fact]
    public void StartRunningQuestsRetainsRestoredQuestUntilDecoderInstalled()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.QuestStages.Restore(new QuestStateSnapshot(new[] { new QuestStateEntry(Quest, QuestState.Running, null, Array.Empty<int>()) }));
        session.StartRunningQuests(new[] { Quest });
        session.RunQueuedFragments();
        Assert.DoesNotContain(Quest, session.Quests.Started);
        session.DecodeQuest = _ => MidGameInput();
        session.RunQueuedFragments();
        Assert.Contains(Quest, session.Quests.Started);
    }

    [Fact]
    public void StartRunningQuestsDecodesAllRestoredQuestsInOneBatch()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        var other = "000801:QuestProbe.esp";
        session.BindQuestNatives(new[] { Quest, other });
        session.QuestStages.Restore(new QuestStateSnapshot(new[]
        {
            new QuestStateEntry(Quest, QuestState.Running, null, Array.Empty<int>()),
            new QuestStateEntry(other, QuestState.Running, null, Array.Empty<int>()),
        }));
        var batches = new List<string[]>();
        var singles = 0;
        session.DecodeQuest = _ => { singles++; return null; };
        session.DecodeQuests = wanted =>
        {
            batches.Add(wanted.OrderBy(quest => quest, StringComparer.Ordinal).ToArray());
            return wanted.Select(quest => MidGameInput() with { Quest = quest }).ToArray();
        };
        session.StartRunningQuests(new[] { Quest, other });
        Assert.Equal(new[] { new[] { Quest, other } }, batches);
        Assert.Equal(0, singles);
        Assert.Contains(Quest, session.Quests.Started);
        Assert.Contains(other, session.Quests.Started);
    }

    [Fact]
    public void StartRunningQuestsPrefersTheFreshDecodedRowOverTheStoredOne()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        static QuestStartupInput WithCount(QuestStartupInput input, int count)
        {
            var properties = input.Metadata!.ScriptProperties.ToArray();
            properties[0] = properties[0] with { Value = properties[0].Value with { Integer = count } };
            return input with { Metadata = input.Metadata with { ScriptProperties = properties } };
        }
        session.RestoreDecodedStartup(new[] { WithCount(MidGameInput(), 1) });
        session.QuestStages.Restore(new QuestStateSnapshot(new[] { new QuestStateEntry(Quest, QuestState.Running, null, Array.Empty<int>()) }));
        session.DecodeQuests = _ => new[] { WithCount(MidGameInput(), 2) };
        session.StartRunningQuests(new[] { Quest });
        Assert.Equal(PapyrusValue.FromInt(2), Assert.Single(session.Quests.InstancesFor(Quest)).Properties["Count"]);
        Assert.Equal(2, Assert.Single(session.DecodedQuestStartup).Metadata!.ScriptProperties[0].Value.Integer);
    }

    [Fact]
    public void RestoreDecodedStartupDecodesOnceOnLoadAndReportsFreshDecodeFailures()
    {
        static QuestStartupInput WithCount(QuestStartupInput input, int count)
        {
            var properties = input.Metadata!.ScriptProperties.ToArray();
            properties[0] = properties[0] with { Value = properties[0].Value with { Integer = count } };
            return input with { Metadata = input.Metadata with { ScriptProperties = properties } };
        }
        var snapshot = new QuestStateSnapshot(new[] { new QuestStateEntry(Quest, QuestState.Running, null, Array.Empty<int>()) });

        var fresh = Session(QuestStartupBindingTests.Gate(), null);
        var singleCalls = 0;
        fresh.DecodeQuest = _ => { singleCalls++; return WithCount(MidGameInput(), 2); };
        SessionRestore.Apply(fresh, null, null, snapshot, new[] { WithCount(MidGameInput(), 1) });
        Assert.Equal(1, singleCalls);
        Assert.Equal(2, Assert.Single(fresh.DecodedQuestStartup).Metadata!.ScriptProperties[0].Value.Integer);
        Assert.Equal(PapyrusValue.FromInt(2), Assert.Single(fresh.Quests.InstancesFor(Quest)).Properties["Count"]);

        var batch = Session(QuestStartupBindingTests.Gate(), null);
        var batchCalls = 0;
        batch.DecodeQuests = _ => { batchCalls++; return new[] { WithCount(MidGameInput(), 4) }; };
        SessionRestore.Apply(batch, null, null, snapshot, new[] { WithCount(MidGameInput(), 1) });
        Assert.Equal(1, batchCalls);
        Assert.Equal(4, Assert.Single(batch.DecodedQuestStartup).Metadata!.ScriptProperties[0].Value.Integer);

        var startedCalls = 0;
        batch.DecodeQuests = _ => { startedCalls++; return new[] { WithCount(MidGameInput(), 5) }; };
        batch.RestoreDecodedStartup(new[] { WithCount(MidGameInput(), 1) });
        Assert.Equal(1, startedCalls);
        Assert.Equal(5, Assert.Single(batch.DecodedQuestStartup).Metadata!.ScriptProperties[0].Value.Integer);

        batch.DecodeQuests = _ => throw new InvalidOperationException("decode broke");
        batch.RestoreDecodedStartup(new[] { WithCount(MidGameInput(), 1) });
        Assert.Contains("decode broke", Assert.Single(batch.QuestStartFailures));
        Assert.Equal(5, Assert.Single(batch.DecodedQuestStartup).Metadata!.ScriptProperties[0].Value.Integer);

        var missing = Session(QuestStartupBindingTests.Gate(), null);
        missing.DecodeQuest = _ => null;
        SessionRestore.Apply(missing, null, null, snapshot, new[] { WithCount(MidGameInput(), 1) });
        Assert.Equal(1, Assert.Single(missing.DecodedQuestStartup).Metadata!.ScriptProperties[0].Value.Integer);

        var unset = Session(QuestStartupBindingTests.Gate(), null);
        SessionRestore.Apply(unset, null, null, snapshot, new[] { WithCount(MidGameInput(), 1) });
        Assert.Equal(1, Assert.Single(unset.DecodedQuestStartup).Metadata!.ScriptProperties[0].Value.Integer);
    }

    [Fact]
    public void AStoppedQuestDoesNotRestoreItsSavedDecodedRow()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        SessionRestore.Apply(session, null, null, new QuestStateSnapshot(new[]
        {
            new QuestStateEntry(Quest, QuestState.Stopped, null, Array.Empty<int>()),
        }), new[] { MidGameInput() });
        Assert.Empty(session.DecodedQuestStartup);
        Assert.Equal(QuestState.Stopped, session.QuestStages.StateOf(Quest));
    }

    [Fact]
    public void APendingStartFromBeforeTheLoadDoesNotSurviveIt()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.DecodeQuest = _ => MidGameInput();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        Assert.DoesNotContain(Quest, session.Quests.Started);
        Assert.Single(session.DecodedQuestStartup);
        SessionRestore.Apply(session, null, null, QuestStateSnapshot.Empty);
        Assert.Empty(session.DecodedQuestStartup);
        Assert.DoesNotContain(Quest, session.Quests.Started);
    }

    [Fact]
    public void StartRunningQuestsKeepsTheStoredRowWhenTheFreshDecodeFindsNothing()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.RestoreDecodedStartup(new[] { MidGameInput() });
        session.QuestStages.Restore(new QuestStateSnapshot(new[] { new QuestStateEntry(Quest, QuestState.Running, null, Array.Empty<int>()) }));
        session.DecodeQuests = _ => Array.Empty<QuestStartupInput>();
        session.StartRunningQuests(new[] { Quest });
        Assert.Contains(Quest, session.Quests.Started);
    }

    [Fact]
    public void UndoQuestStartsRollsBackQuestsStartedAfterTheSnapshot()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.DecodeQuest = _ => MidGameInput();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.Contains(Quest, session.Quests.Started);
        Assert.Empty(session.UndoQuestStarts(new HashSet<string>()));
        Assert.DoesNotContain(Quest, session.Quests.Started);
        Assert.Empty(session.DecodedQuestStartup);
        Assert.Empty(session.Quests.InstancesFor(Quest));
    }
    [Fact]
    public void SharedScriptNameAttachesToQuestAndAliasOwners()
    {
        var source = AliasInput();
        var input = source with
        {
            StartGameEnabled = false,
            Metadata = source.Metadata! with
            {
                AliasScripts = new[] { new QuestStartupAliasScript(1, "QuestScript") },
                AliasProperties = Array.Empty<QuestStartupProperty>(),
            },
        };
        var session = Session(QuestStartupBindingTests.Gate(), input);
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        var instances = session.Quests.InstancesFor(Quest);
        Assert.Equal(2, instances.Count);
        Assert.Contains(instances, instance => instance.Owner == PapyrusOwnerId.ForForm(Quest));
        Assert.Contains(instances, instance => instance.Owner == PapyrusOwnerId.ForQuestAlias(Quest, 1));
    }

    private static QuestStartupInput AliasInput()
    {
        var baseInput = QuestStartupBindingTests.Input();
        var link = baseInput.Metadata!.ScriptProperties[4].Value with { Alias = 1, ObjectKey = null };
        var aliasProperty = new QuestStartupProperty("ReferenceAliasHours", "AliasLink", 1, 1, link, 1);
        return baseInput with
        {
            Aliases = 1,
            Metadata = baseInput.Metadata with
            {
                Aliases = new[] { 1 },
                AliasScripts = new[] { new QuestStartupAliasScript(1, "ReferenceAliasHours") },
                AliasProperties = new[] { aliasProperty },
            },
        };
    }

    private GameSession Session(EvidenceGate gate, QuestStartupInput? input, params ScriptSpec[] extra)
        => BuildSession(gate, input, null, extra);

    private GameSession BuildSession(EvidenceGate gate, QuestStartupInput? input,
        Func<IScriptHost, IScriptHost>? wrapHost, params ScriptSpec[] extra)
    {
        var scripts = new[]
        {
            TestHosts.Stub("Form"),
            TestHosts.Stub("ScriptObject"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Quest", null,
                "Function Start() native",
                "Function Stop() native",
                "Function Reset() native",
                "Function CompleteQuest() native",
                "Function SetActive(Bool abActive) native",
                "Function SetStage(Int aiStage) native"),
            TestHosts.Stub("QuestScript", null,
                "Int Property Count Auto",
                "Float Property SignedZero Auto",
                "Bool Property Flag Auto",
                "String Property Text Auto",
                "Form Property Link Auto",
                "Function OnInit()\nEndFunction\n"),
            TestHosts.Stub("ReferenceAlias", "ScriptObject"),
            TestHosts.Stub("ReferenceAliasHours", "ReferenceAlias",
                "ObjectReference Property AliasLink Auto",
                "Function OnInit()\nEndFunction\n"),
        }.Concat(extra).ToArray();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, scripts));
        var session = new GameSession(wrapHost?.Invoke(host) ?? host, gate,
            input is null ? Array.Empty<QuestStartupInput>() : new[] { input });
        session.BindQuestNatives(new[] { Quest });
        return session;
    }

    [Fact]
    public void QuestStartAttachesScriptsForAQuestThatDidNotStartWithTheGame()
    {
        var input = MidGameInput();
        var session = Session(QuestStartupBindingTests.Gate(), input);
        _ = session.StartNewGame();
        Assert.DoesNotContain(Quest, session.Quests.Started);
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.Contains(Quest, session.Quests.Started);
        Assert.Single(session.Quests.InstancesFor(Quest));
        Assert.Equal(ScriptLifecycle.Ready, session.Quests.InstancesFor(Quest)[0].Lifecycle);
    }

    [Fact]
    public void QuestStartUsesDecodeQuestWhenTheQuestIsMissingFromStartup()
    {
        var input = MidGameInput();
        var gate = QuestStartupBindingTests.Gate();
        var scripts = new[]
        {
            TestHosts.Stub("Form"),
            TestHosts.Stub("Quest", null, "Function Start() native", "Function Stop() native", "Function Reset() native",
                "Function CompleteQuest() native", "Function SetActive(Bool abActive) native", "Function SetStage(Int aiStage) native"),
            TestHosts.Stub("QuestScript", null,
                "Int Property Count Auto",
                "Float Property SignedZero Auto",
                "Bool Property Flag Auto",
                "String Property Text Auto",
                "Form Property Link Auto",
                "Function OnInit()\nEndFunction\n"),
        };
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, scripts));
        var session = new GameSession(host, gate, Array.Empty<QuestStartupInput>())
        {
            DecodeQuest = _ => input,
        };
        session.BindQuestNatives(new[] { Quest });
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.Equal(input.Quest, Assert.Single(session.DecodedQuestStartup).Quest);
        Assert.Contains(Quest, session.Quests.Started);
    }

    [Fact]
    public void QuestStartDecodesOncePerStart()
    {
        foreach (var result in new[] { MidGameInput(), null })
        {
            var calls = 0;
            var session = Session(QuestStartupBindingTests.Gate(), null);
            session.DecodeQuest = _ => { calls++; return result; };
            Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
            session.RunQueuedFragments();
            Assert.Equal(1, calls);
        }
    }

    [Fact]
    public void NullOrScriptlessDecodeIsSilentButDecodeFailureIsReported()
    {
        var scriptless = MidGameInput() with { Scripts = Array.Empty<string>() };
        scriptless = scriptless with { Metadata = scriptless.Metadata! with { AliasScripts = Array.Empty<QuestStartupAliasScript>(), ScriptProperties = Array.Empty<QuestStartupProperty>() } };
        foreach (var decode in new Func<string, QuestStartupInput?>[] { _ => null, _ => scriptless })
        {
            var session = Session(QuestStartupBindingTests.Gate(), null);
            session.DecodeQuest = decode;
            Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
            session.RunQueuedFragments();
            Assert.Empty(session.QuestStartFailures);
        }
        var failing = Session(QuestStartupBindingTests.Gate(), null);
        failing.DecodeQuest = _ => throw new InvalidOperationException("decode broke");
        Assert.True(failing.QuestStages.Apply(Quest, QuestNative.Start));
        failing.RunQueuedFragments();
        Assert.Contains("decode broke", Assert.Single(failing.QuestStartFailures));
    }

    [Fact]
    public void NewGameRegistersAliasScriptsUnderTheirOwnOwner()
    {
        var session = Session(QuestStartupBindingTests.Gate(), AliasInput());
        session.StartNewGame();
        Assert.True(session.Events.IsRegistered(PapyrusOwnerId.ForForm(Quest)));
        Assert.True(session.Events.IsRegistered(PapyrusOwnerId.ForQuestAlias(Quest, 1)));
    }

    [Fact]
    public void QuestStartAttachesAliasScriptsOnTheAliasOwner()
    {
        var input = AliasInput() with { StartGameEnabled = false };
        var session = Session(QuestStartupBindingTests.Gate(), input);
        _ = session.StartNewGame();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        var instances = session.Quests.InstancesFor(Quest);
        Assert.Equal(2, instances.Count);
        var alias = Assert.Single(instances, instance => instance.ScriptName == "ReferenceAliasHours");
        Assert.Equal(PapyrusOwnerId.ForQuestAlias(Quest, 1), alias.Owner);
        Assert.Equal(ScriptLifecycle.Ready, alias.Lifecycle);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SetStageRunsFragmentsAfterAMidGameQuestStart(bool stopping)
    {
        var fragment = new QuestStartupFragment(10, 0, "QF_Probe", "Hit");
        var input = MidGameInput() with
        {
            Fragments = 1,
            Metadata = MidGameInput().Metadata! with
            {
                FragmentScript = "QF_Probe",
                Fragments = new[] { fragment },
            },
        };
        var hits = 0;
        var session = Session(QuestStartupBindingTests.Gate(), input,
            TestHosts.Stub("QF_Probe", "Quest", "Function Mark() global native", "Function Hit()\n  Mark()\nEndFunction\n"));
        session.Host.RegisterNative(new NativeId("QF_Probe", "Mark"), _ =>
        {
            hits++;
            return PapyrusValue.None;
        });
        _ = session.StartNewGame();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 10));
        if (stopping) Assert.True(session.StopQuestAfterFragments(Quest));
        Assert.Equal(stopping ? 0 : 1, session.RunQueuedFragments());
        Assert.Equal(1, hits);
        if (stopping) return;
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Equal(0, session.RunQueuedFragments());
    }

    [Fact]
    public void QuestStartIsDeferredUntilTheNextDrain()
    {
        var session = Session(QuestStartupBindingTests.Gate(), MidGameInput());
        _ = session.StartNewGame();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        Assert.DoesNotContain(Quest, session.Quests.Started);
        session.RunQueuedFragments();
        Assert.Contains(Quest, session.Quests.Started);
    }

    [Fact]
    public void AFailedMidGameStartIsReportedAndStaysBlocked()
    {
        var input = MidGameInput() with { Scripts = new[] { "NoSuchScript" } };
        var session = Session(QuestStartupBindingTests.Gate(), input);
        var reported = new List<string>();
        session.QuestStartFailed = reported.Add;
        _ = session.StartNewGame();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.DoesNotContain(Quest, session.Quests.Started);
        Assert.Contains("NoSuchScript", Assert.Single(reported));
        Assert.Empty(session.Quests.InstancesFor(Quest));
        session.EnsureQuestStarted(Quest);
        Assert.Equal(2, reported.Count);
        Assert.DoesNotContain(Quest, session.Quests.Started);
    }

    [Fact]
    public void AFailedStartAfterSetStageDoesNotThrowOnFragmentDrain()
    {
        var fragment = new QuestStartupFragment(10, 0, "Fragments", "Fragment_0");
        var failing = MidGameInput() with { Scripts = new[] { "NoSuchScript" }, Fragments = 1,
            Metadata = MidGameInput().Metadata! with { Fragments = new[] { fragment } } };
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.DecodeQuest = _ => failing;
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Equal(0, session.RunQueuedFragments());
        Assert.DoesNotContain(Quest, session.Quests.Started);
        Assert.Equal(0, session.QuestStages.QueuedFragments);
    }

    [Fact]
    public void UndoQuestStartsUnregistersQuestInstancesFromEvents()
    {
        var session = Session(QuestStartupBindingTests.Gate(), MidGameInput());
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        var owner = PapyrusOwnerId.ForForm(Quest);
        Assert.True(session.Events.IsRegistered(owner));
        session.UndoQuestStarts(new HashSet<string>());
        Assert.False(session.Events.IsRegistered(owner));
    }

    [Fact]
    public void AFailedDecodedStartUnbindsItsFragmentsSoAnEmptyRetryKeepsNone()
    {
        var failing = MidGameInput() with { Scripts = new[] { "NoSuchScript" } };
        failing = failing with { Fragments = 1, Metadata = failing.Metadata! with
        {
            Fragments = new[] { new QuestStartupFragment(10, 0, "Fragments", "Fragment_0") },
        } };
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.DecodeQuest = _ => failing;
        var reported = new List<string>();
        session.QuestStartFailed = reported.Add;
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        Assert.True(session.QuestStages.CaptureFragmentBindings().ContainsKey(Quest));
        session.RunQueuedFragments();
        Assert.DoesNotContain(Quest, session.Quests.Started);
        Assert.Contains("NoSuchScript", Assert.Single(reported));
        Assert.False(session.QuestStages.CaptureFragmentBindings().ContainsKey(Quest));
    }

    [Fact]
    public void ANullDecodeIsSilentAndALaterDecodeStartsTheQuest()
    {
        var input = MidGameInput();
        var decoded = false;
        var reported = new List<string>();
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.DecodeQuest = _ => decoded ? input : null;
        session.QuestStartFailed = reported.Add;
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.Empty(reported);
        Assert.DoesNotContain(Quest, session.Quests.Started);
        decoded = true;
        Assert.False(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.Contains(Quest, session.Quests.Started);
        Assert.Empty(reported);
    }

    [Fact]
    public void RunningQuestsFromSaveAttachWhenTheQuestWasNotInStartup()
    {
        var input = MidGameInput();
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.DecodeQuest = _ => input;
        SessionRestore.Apply(session, null, null, new QuestStateSnapshot(new[]
        {
            new QuestStateEntry(Quest, QuestState.Running, null, Array.Empty<int>()),
        }));
        Assert.Contains(Quest, session.Quests.Started);
        Assert.Single(session.Quests.InstancesFor(Quest));
    }

    [Fact]
    public void LaterTransactionFailureRestoresDecodedStartupAndFragmentBindings()
    {
        var fragment = new QuestStartupFragment(10, 0, "QF_Probe", "Hit");
        var input = MidGameInput() with
        {
            Fragments = 1,
            Metadata = MidGameInput().Metadata! with { FragmentScript = "QF_Probe", Fragments = new[] { fragment } },
        };
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.Quests.StartMidGame(input with { Unsupported = new[] { "prior refusal" } }, session.Host);
        Assert.Equal(QuestStartupState.Blocked, Assert.Single(session.Quests.Preflight(new[] { input }).Outcomes).State);
        var transaction = new LoadTransaction();
        SessionRestore.Register(transaction, session, null, null, new QuestStateSnapshot(new[]
        {
            new QuestStateEntry(Quest, QuestState.Running, null, Array.Empty<int>()),
        }), new[] { input });
        transaction.Add(LoadStage.State, "later state", () => throw new InvalidOperationException("later load failed"));

        var result = transaction.Run();

        Assert.False(result.Succeeded);
        Assert.DoesNotContain(Quest, session.Quests.Started);
        Assert.Empty(session.Quests.InstancesFor(Quest));
        var restoredFailure = Assert.Single(session.Quests.Preflight(new[] { input }).Outcomes);
        Assert.Equal(QuestStartupState.Blocked, restoredFailure.State);
        Assert.Contains("prior refusal", restoredFailure.Reason);
        Assert.Empty(session.DecodedQuestStartup);
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(Quest));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Equal(0, session.QuestStages.QueuedFragments);
    }

    private GameSession StartedMidGame()
    {
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.DecodeQuest = _ => MidGameInput();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.Contains(Quest, session.Quests.Started);
        return session;
    }

    [Fact]
    public void LoadingASaveWithoutAMidGameQuestStopsItAndDiscardsItsRow()
    {
        var session = StartedMidGame();
        SessionRestore.Apply(session, null, null, QuestStateSnapshot.Empty);
        Assert.DoesNotContain(Quest, session.Quests.Started);
        Assert.Empty(session.Quests.InstancesFor(Quest));
        Assert.Empty(session.DecodedQuestStartup);
    }

    [Fact]
    public void LaterFailureAfterStoppingAMidGameQuestRestartsIt()
    {
        var session = StartedMidGame();
        var transaction = new LoadTransaction();
        SessionRestore.Register(transaction, session, null, null, QuestStateSnapshot.Empty);
        transaction.Add(LoadStage.State, "later state", () => throw new InvalidOperationException("later load failed"));
        Assert.False(transaction.Run().Succeeded);
        Assert.Contains(Quest, session.Quests.Started);
        Assert.Single(session.Quests.InstancesFor(Quest));
        Assert.Single(session.DecodedQuestStartup);
    }

    [Fact]
    public void QuestResetClearsABlockedMidGameStartSoTheNextStartCanAttach()
    {
        var failing = MidGameInput() with { Scripts = new[] { "NoSuchScript" } };
        var fixedInput = MidGameInput();
        var gate = QuestStartupBindingTests.Gate();
        var reported = new List<string>();
        var decoded = false;
        var session = Session(gate, null);
        session.DecodeQuest = _ => decoded ? fixedInput : failing;
        session.QuestStartFailed = reported.Add;
        _ = session.StartNewGame();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.DoesNotContain(Quest, session.Quests.Started);
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Reset));
        decoded = true;
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.Contains(Quest, session.Quests.Started);
    }

    [Fact]
    public void DecodedStartupSurvivesASaveRoundtripWithoutDecodeQuest()
    {
        var input = MidGameInput();
        var session = Session(QuestStartupBindingTests.Gate(), null);
        session.DecodeQuest = _ => input;
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        var sections = SessionSave.Sections(session);
        Assert.Contains(QuestDecodedStartupSave.SectionName, sections.Keys);
        var resumed = Session(QuestStartupBindingTests.Gate(), null);
        var decoded = QuestDecodedStartupSave.Read(sections);
        SessionRestore.Apply(resumed, null, null, new QuestStateSnapshot(new[]
        {
            new QuestStateEntry(Quest, QuestState.Running, null, Array.Empty<int>()),
        }), decoded);
        Assert.Contains(Quest, resumed.Quests.Started);
        Assert.Single(resumed.DecodedQuestStartup);
    }

    [Fact]
    public void ADecodedQuestKeepsItsFragmentsWhenSetStageFollowsStartBeforeTheDrain()
    {
        var fragment = new QuestStartupFragment(10, 0, "QF_Probe", "Hit");
        var input = MidGameInput() with
        {
            Fragments = 1,
            Metadata = MidGameInput().Metadata! with { FragmentScript = "QF_Probe", Fragments = new[] { fragment } },
        };
        var hits = 0;
        var session = Session(QuestStartupBindingTests.Gate(), null,
            TestHosts.Stub("QF_Probe", "Quest", "Function Mark() global native", "Function Hit()\n  Mark()\nEndFunction\n"));
        session.DecodeQuest = _ => input;
        session.Host.RegisterNative(new NativeId("QF_Probe", "Mark"), _ =>
        {
            hits++;
            return PapyrusValue.None;
        });
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Equal(1, session.RunQueuedFragments());
        Assert.Equal(1, hits);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void AFragmentThatRestartsItsQuestKeepsOldRunWorkOffTheNewRun(bool stopping, bool budgeted)
    {
        var fragments = new[] { new QuestStartupFragment(10, 0, "QF_Restart", "First"), new QuestStartupFragment(20, 0, "QF_Restart", "Second") };
        var input = MidGameInput() with
        {
            Fragments = fragments.Length,
            Metadata = MidGameInput().Metadata! with { FragmentScript = "QF_Restart", Fragments = fragments },
        };
        var ran = new List<string>();
        var session = Session(QuestStartupBindingTests.Gate(), input,
            TestHosts.Stub("QF_Restart", "Quest", "Function Record(string label) global native",
                "Function First()\n  Record(\"First\")\nEndFunction\nFunction Second()\n  Record(\"Second\")\nEndFunction\n"));
        session.Host.RegisterNative(new NativeId("QF_Restart", "Record"), args =>
        {
            ran.Add(args[0].Text ?? "");
            session.QuestStages.Apply(Quest, QuestNative.Stop);
            session.QuestStages.Apply(Quest, QuestNative.Start);
            return PapyrusValue.None;
        });
        _ = session.StartNewGame();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        session.RunQueuedFragments();
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 10));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 20));

        if (stopping) Assert.False(session.StopQuestAfterFragments(Quest));
        else session.RunQueuedFragments(budgeted ? TimeSpan.Zero : null);
        session.RunQueuedFragments();

        Assert.Equal(["First"], ran);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
    }

    [Fact]
    public void RunQueuedFragmentsRespectsFrameBudgetAndPreservesOrder()
    {
        var fragments = new[]
        {
            new QuestStartupFragment(10, 0, "QF_Budget", "First"),
            new QuestStartupFragment(20, 0, "QF_Budget", "Second"),
            new QuestStartupFragment(30, 0, "QF_Budget", "Third"),
            new QuestStartupFragment(40, 0, "QF_Budget", "Fourth"),
        };
        var input = MidGameInput() with
        {
            Fragments = fragments.Length,
            Metadata = MidGameInput().Metadata! with { FragmentScript = "QF_Budget", Fragments = fragments },
        };
        var ran = new List<string>();
        var session = Session(QuestStartupBindingTests.Gate(), null,
            TestHosts.Stub("QF_Budget", "Quest",
                "Function Record(string label) global native",
                "Function First()\n  Record(\"First\")\nEndFunction\n"
                + "Function Second()\n  Record(\"Second\")\nEndFunction\n"
                + "Function Third()\n  Record(\"Third\")\nEndFunction\n"
                + "Function Fourth()\n  Record(\"Fourth\")\nEndFunction\n"));
        session.DecodeQuest = _ => input;
        session.Host.RegisterNative(new NativeId("QF_Budget", "Record"), args =>
        {
            var label = args[0].Text ?? "";
            ran.Add(label);
            if (label == "First") session.QuestStages.Apply(Quest, QuestNative.SetStage, 40);
            return PapyrusValue.None;
        });
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 10));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 20));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 30));

        Assert.Equal(1, session.RunQueuedFragments(TimeSpan.Zero));
        Assert.Equal(new[] { "First" }, ran);
        Assert.Equal(3, session.QuestStages.QueuedFragments);

        Assert.Equal(1, session.RunQueuedFragments(TimeSpan.Zero));
        Assert.Equal(new[] { "First", "Second" }, ran);
        Assert.Equal(2, session.QuestStages.QueuedFragments);

        Assert.Equal(2, session.RunQueuedFragments());
        Assert.Equal(new[] { "First", "Second", "Third", "Fourth" }, ran);
        Assert.Equal(0, session.QuestStages.QueuedFragments);
    }
}

public sealed class QuestLifecycleSessionTests : HostFixture
{
    private const string Quest = "000800:QuestProbe.esp";

    private static readonly ScriptSpec[] Scripts =
    {
        TestHosts.Stub("ScriptObject"),
        TestHosts.Stub("Form"),
        TestHosts.Stub("QuestScript", null,
            "Int Property Count Auto",
            "Float Property SignedZero Auto",
            "Bool Property Flag Auto",
            "String Property Text Auto",
            "Form Property Link Auto",
            "Function OnInit()\nEndFunction",
            "Function OnProbe()\nEndFunction"),
    };

    private static readonly ScriptSpec[] FragmentScripts = Scripts.Concat(new[]
    {
        TestHosts.Stub("Quest", null,
            "Function Start() native", "Function Stop() native", "Function Reset() native", "Function CompleteQuest() native",
            "Function SetActive(Bool abActive) native", "Bool Function SetStage(Int aiStage) native"),
        TestHosts.Stub("QuestSource", null, "Quest Function Probe() global native"),
        TestHosts.Stub("Recorder", null, "Function Hit(Int stage, Int entry) global native"),
        TestHosts.Stub("QF_Probe", "Quest",
            "Function Fragment_Stage_0010_Item_00()\n  Recorder.Hit(10, 0)\nEndFunction",
            "Function Fragment_Stage_0010_Item_01()\n  Recorder.Hit(10, 1)\nEndFunction",
            "Function Fragment_Stage_0020_Item_00()\n  Recorder.Hit(20, 0)\nEndFunction"),
        TestHosts.Stub("QF_Alias", "Quest",
            "Form Property Alias_Probe Auto",
            "Function Fragment_Stage_0030_Item_00()\n  Recorder.Hit(30, 0)\nEndFunction"),
        new ScriptSpec("Caller", "Scriptname Caller\nFunction Advance(Int stage)\n  Quest target = QuestSource.Probe()\n  target.SetStage(stage)\nEndFunction\n"),
    }).ToArray();

    private static QuestStartupFragment Fragment(int stage, int entry, string? function = null) =>
        new((ushort)stage, entry, "QF_Probe", function ?? $"Fragment_Stage_{stage:D4}_Item_{entry:D2}");

    private ScriptSpec[] _fragmentScripts = FragmentScripts;

    private GameSession FragmentSession(out List<(int, int)> hits, QuestStartupStage[]? stages, params QuestStartupFragment[] fragments)
    {
        var input = Scalar(stages ?? new[]
        {
            new QuestStartupStage(10, false, fragments.Count(fragment => fragment.Stage == 10)),
            new QuestStartupStage(20, false, fragments.Count(fragment => fragment.Stage == 20)),
        });
        input = input with { Fragments = fragments.Length, Metadata = input.Metadata! with { FragmentScript = "QF_Probe", Fragments = fragments } };
        var session = Session(QuestStartupBindingTests.Gate(), _fragmentScripts, input);
        var seen = new List<(int, int)>();
        session.Host.RegisterNative(new NativeId("Recorder", "Hit"), args =>
        {
            seen.Add(((int)args[0].Integer, (int)args[1].Integer));
            return PapyrusValue.None;
        });
        session.Host.RegisterNative(new NativeId("QuestSource", "Probe"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Quest))));
        session.BindQuestNatives(new[] { Quest });
        Start(session);
        hits = seen;
        return session;
    }

    private static VmResult Advance(GameSession session, int stage)
    {
        var caller = session.Host.Instances.FirstOrDefault(instance => instance.ScriptName == "Caller") ?? session.Host.Attach("Caller");
        Assert.True(session.Host.Initialize(caller).Completed);
        return session.Host.RunEvent(caller, "Advance", PapyrusValue.FromInt(stage));
    }

    [Fact]
    public void AScriptSetStageRunsTheBoundFragmentsAfterTheCallReturnsAndOnlyOnce()
    {
        var session = FragmentSession(out var hits, null, Fragment(10, 1), Fragment(10, 0), Fragment(20, 0));
        Assert.True(Advance(session, 10).Completed);
        Assert.Empty(hits);
        Assert.Equal(2, session.RunQueuedFragments());
        Assert.Equal(new[] { (10, 0), (10, 1) }, hits);
        Assert.True(Advance(session, 10).Completed);
        Assert.Equal(0, session.RunQueuedFragments());
        Assert.True(Advance(session, 20).Completed);
        Assert.Equal(1, session.RunQueuedFragments());
        Assert.Equal(new[] { (10, 0), (10, 1), (20, 0) }, hits);
        Assert.Equal(3, session.FragmentsRun);
        Assert.Equal(0, session.FragmentsRefused);
    }

    [Fact]
    public void AFragmentThatWaitsOnALatentNativeIsHeldNotRefused()
    {
        _fragmentScripts = FragmentScripts.Where(spec => spec.Name != "QF_Probe").Concat(new[]
        {
            new ScriptSpec("External", "Scriptname External\nInt Function Answer() global native\n"),
            TestHosts.Stub("QF_Probe", "Quest", "Function Fragment_Stage_0010_Item_00()\n  Int got = External.Answer()\nEndFunction"),
        }).ToArray();
        var session = FragmentSession(out _, null, Fragment(10, 0));
        session.Host.RegisterNative(new NativeId("External", "Answer"), _ => throw new NativeWait(5), NativeTargetKind.Static);
        Assert.True(Advance(session, 10).Completed);

        Assert.Equal(1, session.RunQueuedFragments());

        Assert.Equal(0, session.FragmentsRefused);
        Assert.Equal(1, session.Host.WaitingCount);
    }

    [Fact]
    public void AStageSetRunsTheOneBoundPairExactlyOnce()
    {
        var session = FragmentSession(out var hits, null, Fragment(10, 0));
        Assert.True(Advance(session, 10).Completed);
        Assert.Equal(1, session.RunQueuedFragments());
        Assert.Equal(new[] { (10, 0) }, hits);
        Assert.Equal(0, session.FragmentsRefused);
    }

    [Fact]
    public void AStopDropsTheFragmentsQueuedBeforeIt()
    {
        var session = FragmentSession(out var hits, null, Fragment(10, 0), Fragment(20, 0));
        Assert.True(Advance(session, 10).Completed);
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Stop));

        Assert.Equal(0, session.RunQueuedFragments());
        Assert.Empty(hits);
        Assert.Equal(0, session.FragmentsRefused);

        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        Assert.True(Advance(session, 20).Completed);
        Assert.Equal(1, session.RunQueuedFragments());
        Assert.Equal(new[] { (20, 0) }, hits);
    }

    [Fact]
    public void AStageSetWhileStoppedRunsNoFragment()
    {
        var session = FragmentSession(out var hits, null, Fragment(10, 0));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Stop));
        Assert.True(Advance(session, 10).Completed);

        Assert.Equal(0, session.RunQueuedFragments());
        Assert.Empty(hits);
        Assert.False(session.QuestStages.StageDone(Quest, 10));
    }

    [Fact]
    public void ARefusedFragmentIsRecordedWithQuestStageScriptFunctionAndReason()
    {
        var session = FragmentSession(out _, null, Fragment(10, 0), Fragment(20, 0, "Fragment_Missing"));
        var seen = new List<FragmentFailure>();
        session.FragmentFailed = seen.Add;
        Assert.True(Advance(session, 20).Completed);

        Assert.Equal(0, session.RunQueuedFragments());

        var failure = Assert.Single(session.FragmentFailures);
        Assert.Equal((Quest, 20, "QF_Probe", "Fragment_Missing"), (failure.Quest, failure.Stage, failure.Script, failure.Function));
        Assert.Equal(new[] { failure }, seen);
        Assert.Equal(1, session.FragmentsRefused);
        Assert.Contains($"quest {Quest} stage 20 fragment QF_Probe.Fragment_Missing refused:", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AFailureCallbackThatThrowsIsRecordedAndDoesNotStopTheDrain()
    {
        var session = FragmentSession(out _, null, Fragment(10, 0), Fragment(20, 0, "Fragment_Missing"));
        session.FragmentFailed = _ => throw new InvalidOperationException("sink broke");
        Assert.True(Advance(session, 20).Completed);

        Assert.Equal(0, session.RunQueuedFragments());

        Assert.Equal(1, session.FragmentsRefused);
        Assert.Equal("InvalidOperationException: sink broke", session.FragmentCallbackError);
    }

    [Fact]
    public void AFragmentFunctionTheScriptDoesNotDeclareIsRefusedWithItsNameAndTheHostMessage()
    {
        var session = FragmentSession(out var hits, null, Fragment(10, 0), Fragment(20, 0, "Fragment_Missing"));
        Assert.True(Advance(session, 20).Completed);

        Assert.Equal(0, session.RunQueuedFragments());

        var failure = Assert.Single(session.FragmentFailures);
        Assert.Equal((Quest, 20, "QF_Probe", "Fragment_Missing"), (failure.Quest, failure.Stage, failure.Script, failure.Function));
        Assert.Contains("Fragment_Missing", failure.Reason, StringComparison.Ordinal);
        Assert.Empty(hits);
    }

    [Fact]
    public void AFragmentScriptWithAnAliasPropertyAttachesAndRunsItsStageFragment()
    {
        var alias = new QuestStartupProperty("QF_Alias", "Alias_Probe", 1, 1, new QuestStartupValue(null, null, null, null, 0x123, 3, null, Quest));
        var input = Scalar(new QuestStartupStage(30, false, 1));
        var fragments = new[] { new QuestStartupFragment(30, 0, "QF_Alias", "Fragment_Stage_0030_Item_00") };
        input = input with { Fragments = 1, Metadata = input.Metadata! with { FragmentScript = "QF_Alias", FragmentProperties = new[] { alias }, Fragments = fragments } };
        var session = Session(QuestStartupBindingTests.Gate(), _fragmentScripts, input);
        var seen = new List<(int, int)>();
        session.Host.RegisterNative(new NativeId("Recorder", "Hit"), args => { seen.Add(((int)args[0].Integer, (int)args[1].Integer)); return PapyrusValue.None; });
        session.Host.RegisterNative(new NativeId("QuestSource", "Probe"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Quest))));
        session.BindQuestNatives(new[] { Quest });
        Start(session);
        Assert.True(Advance(session, 30).Completed);

        Assert.Equal(1, session.RunQueuedFragments());

        Assert.Equal(new[] { (30, 0) }, seen);
        Assert.Empty(session.FragmentFailures);
        var script = Assert.Single(session.Host.Instances, instance => instance.ScriptName == "QF_Alias");
        var handle = Assert.IsType<EngineObjectReference>(script.Properties["Alias_Probe"].Reference);
        Assert.Equal(PapyrusOwnerId.ForQuestAlias(Quest, 3), handle.Owner);
    }

    [Fact]
    public void ALoadWithoutAStageSectionDropsTheFragmentsTheReplacedWorldQueued()
    {
        var session = FragmentSession(out var hits, null, Fragment(10, 0), Fragment(20, 0));
        var capture = ((RadicleScriptHost)session.Host).CaptureState();
        Assert.True(Advance(session, 10).Completed);
        Assert.Equal(1, session.QuestStages.QueuedFragments);

        SessionRestore.Apply(session, new OpenCommonwealth.Services.Papyrus.Save.PapyrusStateSnapshot(capture.Blob, capture.Digest, capture.Engine), null, null);

        Assert.Equal(0, session.QuestStages.QueuedFragments);
        Assert.Equal(0, session.RunQueuedFragments());
        Assert.Empty(hits);
        Assert.True(Advance(session, 20).Completed);
        Assert.Equal(1, session.RunQueuedFragments());
        Assert.Equal(new[] { (20, 0) }, hits);
    }

    [Fact]
    public void ALoadWithAStageSectionDropsTheOldFragmentsAndRunsOnlyLaterOnes()
    {
        var session = FragmentSession(out var hits, new[] { new QuestStartupStage(10, true, 1) }, Fragment(10, 0));
        Assert.Equal(1, session.QuestStages.QueuedFragments);
        var other = new QuestStateEntry("000999:QuestProbe.esp", QuestState.Running, null, Array.Empty<int>());

        SessionRestore.Apply(session, null, null, new QuestStateSnapshot(new[] { other }));
        Assert.Equal(0, session.QuestStages.QueuedFragments);
        Assert.Equal(0, session.RunQueuedFragments());
        Assert.Empty(hits);
        Assert.True(Advance(session, 10).Completed);
        Assert.Equal(1, session.RunQueuedFragments());
        Assert.Equal(new[] { (10, 0) }, hits);
    }

    [Fact]
    public void AStartupStageFragmentRunsOnceAfterStart()
    {
        var session = FragmentSession(out var hits, new[] { new QuestStartupStage(10, true, 1) }, Fragment(10, 0));
        Assert.Equal(10, session.QuestStages.StageOf(Quest));
        Assert.Empty(hits);
        Assert.Equal(1, session.RunQueuedFragments());
        Assert.Equal(new[] { (10, 0) }, hits);
        Assert.Equal(0, session.RunQueuedFragments());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AScriptStartedQuestSetsItsStartupStageUnlessAStageWasAlreadySet(bool stageSetFirst)
    {
        var fragments = new[] { Fragment(10, 0), Fragment(20, 0) };
        var input = Scalar(new QuestStartupStage(10, true, 1), new QuestStartupStage(20, false, 1)) with { StartGameEnabled = false };
        input = input with { Fragments = 2, Metadata = input.Metadata! with { FragmentScript = "QF_Probe", Fragments = fragments } };
        var session = Session(QuestStartupBindingTests.Gate(), _fragmentScripts, input);
        var hits = new List<(int, int)>();
        session.Host.RegisterNative(new NativeId("Recorder", "Hit"), args => { hits.Add(((int)args[0].Integer, (int)args[1].Integer)); return PapyrusValue.None; });
        session.BindQuestNatives(new[] { Quest });
        Start(session);
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(Quest));

        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        if (stageSetFirst) Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 20));
        session.RunQueuedFragments();

        Assert.Contains(Quest, session.Quests.Started);
        Assert.Equal(stageSetFirst ? 20 : 10, session.QuestStages.StageOf(Quest));
        Assert.Equal(stageSetFirst ? new[] { (20, 0) } : new[] { (10, 0) }, hits);
    }

    [Fact]
    public void ASetStageStartsAQuestThatIsNotRunningAndKeepsWhatWasWrittenOnIt()
    {
        _fragmentScripts = FragmentScripts.Where(spec => spec.Name != "QuestScript").Concat(new[]
        {
            TestHosts.Stub("QuestScript", "Quest",
                "Int Property Count Auto", "Float Property SignedZero Auto", "Bool Property Flag Auto", "String Property Text Auto",
                "Form Property Link Auto", "Bool Property Linked Auto",
                "Function OnInit()\nEndFunction",
                "Function Check()\n  Linked = Link != None\nEndFunction"),
            new ScriptSpec("Waker", "Scriptname Waker\nQuestScript Property Target Auto\nForm Property Thing Auto\n" +
                "Function Wake()\n  Target.Link = Thing\n  Target.SetStage(10)\nEndFunction\n"),
        }).ToArray();
        var input = Scalar(new QuestStartupStage(10, false, 1)) with { StartGameEnabled = false };
        input = input with { Fragments = 1, Metadata = input.Metadata! with { FragmentScript = "QF_Probe", Fragments = new[] { Fragment(10, 0) } } };
        var session = Session(QuestStartupBindingTests.Gate(), _fragmentScripts, input);
        var hits = new List<(int, int)>();
        session.Host.RegisterNative(new NativeId("Recorder", "Hit"), args => { hits.Add(((int)args[0].Integer, (int)args[1].Integer)); return PapyrusValue.None; });
        session.BindQuestNatives(new[] { Quest });
        Start(session);
        var waker = session.Host.Attach("Waker", new Dictionary<string, PapyrusValue>
        {
            ["Target"] = PapyrusValue.FromObject(new EngineObjectReference(Quest)),
            ["Thing"] = PapyrusValue.FromObject(new EngineObjectReference("000900:QuestProbe.esp")),
        });
        Assert.True(session.Host.Initialize(waker).Completed);
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(Quest));

        var run = session.Host.RunEvent(waker, "Wake");
        Assert.True(run.Completed, run.Message);
        session.RunQueuedFragments();

        Assert.Equal(new[] { (10, 0) }, hits);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
        var script = Assert.Single(session.Quests.InstancesFor(Quest), instance => instance.ScriptName == "QuestScript");
        Assert.True(session.Host.RunEvent(script, "Check").Completed, script.Failure);
        Assert.True(((RadicleScriptHost)session.Host).TryReadScalarProperty(script, "Linked", out var linked));
        Assert.Equal(true, linked);
    }

    [Fact]
    public void AFragmentThatCannotRunIsCountedAndKeepsTheStage()
    {
        var session = FragmentSession(out var hits, null, Fragment(10, 0, "Fragment_Missing"), Fragment(10, 1));
        Assert.True(Advance(session, 10).Completed);
        Assert.Equal(1, session.RunQueuedFragments());
        Assert.Equal(new[] { (10, 1) }, hits);
        Assert.Equal(1, session.FragmentsRefused);
        Assert.Equal(10, session.QuestStages.StageOf(Quest));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
    }

    private sealed class FaultingHost : IScriptHost
    {
        private readonly IScriptHost _inner;
        public bool FaultInitialize, FaultRunEvent, FaultDiscard;
        public int Faults;
        public FaultingHost(IScriptHost inner) => _inner = inner;
        public EvidenceGate Gate => _inner.Gate;
        public ScriptOverrideRegistry? Overrides { get => _inner.Overrides; set => _inner.Overrides = value; }
        public IReadOnlyList<ScriptInstance> Instances => _inner.Instances;
        public int WaitingCount => _inner.WaitingCount;
        public ScriptInstance Attach(string scriptName, IReadOnlyDictionary<string, PapyrusValue>? properties = null,
            PapyrusOwnerId? owner = null, PapyrusOwnerId? stateIdentity = null) => _inner.Attach(scriptName, properties, owner, stateIdentity);
        public void Discard(ScriptInstance instance)
        {
            if (FaultDiscard) throw new InvalidOperationException("discard failed");
            _inner.Discard(instance);
        }
        public VmResult Initialize(ScriptInstance instance) =>
            FaultInitialize && instance.ScriptName == "QF_Probe" ? Fault() : _inner.Initialize(instance);
        public VmResult RunEvent(ScriptInstance instance, string functionName, params PapyrusValue[] arguments) =>
            FaultRunEvent && instance.ScriptName == "QF_Probe" ? Fault() : _inner.RunEvent(instance, functionName, arguments);
        private VmResult Fault() { Faults++; throw new NotSupportedException("probe"); }
        public void RegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) => _inner.RegisterNative(native, body, kind, requiredScript);
        public void RegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) => _inner.RegisterNative(native, body, kind, requiredScript);
        public bool TryRegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) => _inner.TryRegisterNative(native, body, kind, requiredScript);
        public bool TryRegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) => _inner.TryRegisterNative(native, body, kind, requiredScript);
        public bool HasScript(string name) => _inner.HasScript(name);
        public bool HasInvalidParentChain(string name) => _inner.HasInvalidParentChain(name);
        public int RunStep(int budget) => _inner.RunStep(budget);
        public bool CompleteLatent(long token, PapyrusValue value) => _inner.CompleteLatent(token, value);
    }

    [Fact]
    public void FailedRollbackRefusesSavingAndRestartingTheSession()
    {
        var gate = QuestStartupBindingTests.Gate();
        var inner = Track(TestHosts.Create(HostKind.Radicle, gate,
            new ScriptSpec("QuestScript", TestHosts.FailingOnInitSource("QuestScript"))));
        TestHosts.RegisterBoom(inner, "QuestScript");
        var host = new FaultingHost(inner) { FaultDiscard = true };
        var session = new GameSession(host, gate,
            new[] { new QuestStartupInput(Quest, true, new[] { "QuestScript" }, 0, 0, Metadata: new QuestStartupMetadata(Array.Empty<QuestStartupProperty>(), "", Array.Empty<QuestStartupProperty>(),
                    Array.Empty<QuestStartupFragment>(), Array.Empty<int>(), Array.Empty<QuestStartupAliasScript>(),
                    Array.Empty<QuestStartupProperty>())) });

        Assert.Throws<QuestCleanupException>(() => session.StartNewGame());
        Assert.Single(inner.Instances);
        Assert.NotEmpty(PapyrusStateSave.Sections(inner));
        Assert.Throws<SessionSaveException>(() => SessionSave.Sections(session));
        Assert.Throws<QuestCleanupException>(() => session.StartNewGame());
    }

    private (GameSession Session, FaultingHost Host) FaultingFragmentSession()
    {
        var input = Scalar(new QuestStartupStage(10, false, 1));
        var fragment = Fragment(10, 0);
        input = input with { Fragments = 1, Metadata = input.Metadata! with { FragmentScript = "QF_Probe", Fragments = new[] { fragment } } };
        var gate = QuestStartupBindingTests.Gate();
        var inner = Track(TestHosts.Create(HostKind.Radicle, gate, FragmentScripts));
        var host = new FaultingHost(inner);
        var session = new GameSession(host, gate, new[] { input });
        host.RegisterNative(new NativeId("Recorder", "Hit"), _ => PapyrusValue.None);
        host.RegisterNative(new NativeId("QuestSource", "Probe"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Quest))));
        session.QuestStages.Bind(inner, new[] { Quest });
        Start(session);
        Assert.DoesNotContain(host.Instances, instance => instance.ScriptName == "QF_Probe");
        return (session, host);
    }

    [Fact]
    public void AFragmentWhoseInitializeThrowsAnUnexpectedExceptionDiscardsItsInstance()
    {
        var (session, host) = FaultingFragmentSession();
        host.FaultInitialize = true;
        Assert.True(Advance(session, 10).Completed);
        Assert.Equal(0, session.RunQueuedFragments());
        Assert.Equal(1, session.FragmentsRefused);
        Assert.Equal(1, host.Faults);
        Assert.DoesNotContain(host.Instances, instance => instance.ScriptName == "QF_Probe");
    }

    [Fact]
    public void AFragmentThatThrowsAnUnexpectedExceptionDiscardsItsInstance()
    {
        var (session, host) = FaultingFragmentSession();
        host.FaultRunEvent = true;
        Assert.True(Advance(session, 10).Completed);
        Assert.Equal(0, session.RunQueuedFragments());
        Assert.Equal(1, session.FragmentsRefused);
        Assert.Equal(1, host.Faults);
        Assert.DoesNotContain(host.Instances, instance => instance.ScriptName == "QF_Probe");
    }

    private static QuestStartupInput Scalar(params QuestStartupStage[] stages)
    {
        var input = QuestStartupBindingTests.Input();
        return input with
        {
            Metadata = input.Metadata! with { ScriptProperties = input.Metadata.ScriptProperties.Take(4).ToArray() },
            Stages = stages,
        };
    }

    private GameSession Session(EvidenceGate gate, params QuestStartupInput[] startup) =>
        new(Track(TestHosts.Create(HostKind.Radicle, gate, Scripts)), gate, startup);

    private GameSession Session(EvidenceGate gate, ScriptSpec[] scripts, params QuestStartupInput[] startup) =>
        new(Track(TestHosts.Create(HostKind.Radicle, gate, scripts)), gate, startup);

    private static void Start(GameSession session)
    {
        var result = session.StartNewGame();
        Assert.True(result.Applied, string.Join("; ", result.Reasons));
    }

    private static int NativeInstances(GameSession session) => ((RadicleScriptHost)session.Host).Runtime.ListInstances().Count;

    [Fact]
    public void StartQuestStartsOneQuestNotStartedAtNewGameOnceAndRefusesAnUnknownOne()
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = Session(gate, Scalar(new QuestStartupStage(5, false, 0), new QuestStartupStage(10, true, 0)) with { StartGameEnabled = false });
        session.BindQuestNatives(new[] { Quest });
        Assert.True(session.StartNewGame().Applied);
        Assert.Empty(session.Quests.InstancesFor(Quest));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(Quest));

        var started = session.StartQuest(Quest);
        Assert.True(started.Applied, string.Join("; ", started.Reasons));
        Assert.Single(session.Quests.InstancesFor(Quest));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
        Assert.Equal(10, session.QuestStages.StageOf(Quest));
        var changes = session.QuestStages.StageChanges;

        Assert.True(session.StartQuest(Quest).Applied);
        Assert.Single(session.Quests.InstancesFor(Quest));
        Assert.Equal(changes, session.QuestStages.StageChanges);

        var unknown = session.StartQuest("000999:Missing.esp");
        Assert.False(unknown.Applied);
        Assert.Contains("no quest startup row", Assert.Single(unknown.Reasons));
    }

    [Fact]
    public void AQuestStartedWithStartQuestRestoresItsScriptScalarsAfterSessionRestore()
    {
        var gate = QuestStartupBindingTests.Gate();
        var input = Scalar(new QuestStartupStage(10, true, 0)) with { StartGameEnabled = false };
        var before = Session(gate, input);
        before.BindQuestNatives(new[] { Quest });
        Assert.True(before.StartNewGame().Applied);
        Assert.True(before.StartQuest(Quest).Applied);
        var instance = Assert.Single(before.Quests.InstancesFor(Quest));
        ((RadicleScriptHost)before.Host).WriteScalarProperty(instance, "Count", 42);

        var sections = SessionSave.Sections(before);
        var after = Session(gate, input);
        after.BindQuestNatives(new[] { Quest });
        Assert.True(after.StartNewGame().Applied);
        Assert.Empty(after.Quests.InstancesFor(Quest));

        var result = SessionRestore.Apply(after,
            PapyrusStateSave.Read(sections),
            QuestScriptSave.Read(sections),
            QuestStateSave.Read(sections));

        Assert.Equal(0, result.Scripts!.DroppedQuests);
        Assert.Equal(42, ((RadicleScriptHost)after.Host).ReadScalarProperties(Assert.Single(after.Quests.InstancesFor(Quest)))
            .Single(property => property.Name == "Count").Value);
    }

    [Fact]
    public void AScalarQuestStartsThroughTheLifecycleAndItsInstanceIsAdopted()
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = Session(gate, Scalar());
        session.Host.Overrides = new ScriptOverrideRegistry(gate);
        IReadOnlyDictionary<string, PapyrusValue>? seen = null;
        session.Host.Overrides.Register("QuestScript", "OnInit", 0, args =>
        {
            seen = args.Instance.Properties;
            return OverrideResult.Handled(PapyrusValue.None);
        });
        Start(session);
        Assert.Equal(17, seen!["Count"].Integer);
        var instance = Assert.Single(session.Quests.InstancesFor(Quest));
        Assert.Same(instance, Assert.Single(session.Host.Instances));
        Assert.Same(seen, instance.Properties);
        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
        Assert.Equal(1, NativeInstances(session));
        Assert.Equal(1, session.Events.RegisteredOwners);
        Assert.True(session.Host.RunEvent(instance, "OnProbe").Completed);
    }

    [Fact]
    public void AQuestWithAnObjectPropertyStaysOnTheDirectPath()
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = Session(gate, QuestStartupBindingTests.Input());
        Start(session);
        Assert.Equal(1, session.Quests.StartedQuests);
    }

    [Theory]
    [InlineData(true, 20)]
    [InlineData(false, 20)]
    public void TheStartupFlaggedStageIsSeededForAStartedQuest(bool scalar, int expected)
    {
        var gate = QuestStartupBindingTests.Gate();
        var stages = new[] { new QuestStartupStage(10, false, 0), new QuestStartupStage(20, true, 0) };
        var input = scalar ? Scalar(stages) : QuestStartupBindingTests.Input() with { Stages = stages };
        var session = Session(gate, input);
        session.BindQuestNatives(new[] { Quest });
        Start(session);
        Assert.Equal(expected, session.QuestStages.StageOf(Quest));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
        Assert.True(session.QuestStages.StageDone(Quest, expected));
        Assert.Equal(1, session.SeededStages);
        Assert.Equal(expected, Assert.Single(session.StartupStages!.Stages).Value);
    }

    [Fact]
    public void StartQuestWithoutAStartupStageStillStartsTheState()
    {
        var session = Session(QuestStartupBindingTests.Gate(), Scalar() with { StartGameEnabled = false });
        session.BindQuestNatives(new[] { Quest });
        Assert.True(session.StartQuest(Quest).Applied);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StartupStageWithoutLogSelectionQueuesAllFragments(bool newGame)
    {
        var fragments = new[] { Fragment(10, 0), Fragment(10, 1) };
        var input = Scalar(new QuestStartupStage(10, true, 2));
        input = input with { Fragments = 2, Metadata = input.Metadata! with { FragmentScript = "QF_Probe", Fragments = fragments } };
        var session = Session(QuestStartupBindingTests.Gate(), FragmentScripts, input);
        session.BindQuestNatives(new[] { Quest });
        session.QuestStages.LogEntrySelector = (_, _) => null;

        if (newGame) Assert.True(session.StartNewGame().Applied); else Assert.True(session.StartQuest(Quest).Applied);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
        Assert.True(session.QuestStages.StageDone(Quest, 10));
        Assert.Equal(new[] { "Fragment_Stage_0010_Item_00", "Fragment_Stage_0010_Item_01" },
            session.QuestStages.TakeQueuedFragments().Select(fragment => fragment.Function));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SelectorFailureDuringStartupCleansUpAndRetries(bool newGame)
    {
        var fragments = new[] { Fragment(10, 0), Fragment(10, 1) };
        var input = Scalar(new QuestStartupStage(10, true, 2));
        input = input with { Fragments = 2, Metadata = input.Metadata! with { FragmentScript = "QF_Probe", Fragments = fragments } };
        var session = Session(QuestStartupBindingTests.Gate(), FragmentScripts, input);
        session.BindQuestNatives(new[] { Quest });
        session.QuestStages.LogEntrySelector = (_, _) => throw new InvalidOperationException("selection unavailable");
        if (newGame)
        {
            var blocked = session.StartNewGame();
            Assert.False(blocked.Applied);
            Assert.Contains(blocked.Blocked, entry => entry.Quest == Quest && entry.State == QuestStartupState.Blocked);
            Assert.Contains(blocked.Reasons, reason => reason.Contains(Quest, StringComparison.Ordinal));
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => session.StartQuest(Quest));
        }
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(Quest));
        Assert.False(session.QuestStages.StageDone(Quest, 10));
        Assert.Empty(session.QuestStages.TakeQueuedFragments());
        Assert.Empty(session.Quests.Started);
        Assert.All(session.Host.Instances, instance => Assert.True(instance.Detached));
        session.QuestStages.LogEntrySelector = (_, _) => 1;
        if (newGame) Assert.True(session.StartNewGame().Applied); else Assert.True(session.StartQuest(Quest).Applied);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
        Assert.True(session.QuestStages.StageDone(Quest, 10));
        Assert.Equal("Fragment_Stage_0010_Item_01", Assert.Single(session.QuestStages.TakeQueuedFragments()).Function);
        Assert.Single(session.Quests.Started);
    }

    [Fact]
    public void SelectorFailureOnAStoryRestartKeepsThePreviousStateForAnotherTry()
    {
        var fragments = new[] { Fragment(10, 0), Fragment(10, 1) };
        var input = Scalar(new QuestStartupStage(10, true, 2));
        input = input with { Fragments = 2, Metadata = input.Metadata! with { FragmentScript = "QF_Probe", Fragments = fragments } };
        var session = Session(TestHosts.Gate(
            (QuestRuntime.StartupOrderingKey, "ENGINE_POLICY"), (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"),
            (QuestRuntime.AliasFillKey, "ENGINE_POLICY"), (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("vmad.value_binding", "ENGINE_POLICY"), ("owner.engine_identity", "ENGINE_POLICY")), FragmentScripts, input);
        session.BindQuestNatives(new[] { Quest });
        session.QuestStages.LogEntrySelector = (_, _) => 1;
        Assert.True(session.StartQuest(Quest).Applied);
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Reset));
        Assert.Contains(Quest, session.Quests.Started);
        session.QuestStages.LogEntrySelector = (_, _) => throw new InvalidOperationException("selection unavailable");

        Assert.Throws<InvalidOperationException>(() => session.StartStoryQuest(Quest));

        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(Quest));
        Assert.False(session.QuestStages.StageDone(Quest, 10));
        Assert.True(session.CanStartStoryQuest(Quest));
        session.QuestStages.LogEntrySelector = (_, _) => 1;
        Assert.True(session.StartStoryQuest(Quest).Applied);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
        Assert.True(session.QuestStages.StageDone(Quest, 10));
    }

    [Fact]
    public void StartupRetryPreservesEarlierQuestAndSeedsBothStagesOnce()
    {
        const string earlier = "000700:QuestProbe.esp";
        var fragments = new[] { Fragment(10, 0), Fragment(10, 1) };
        var input = Scalar(new QuestStartupStage(10, true, 2));
        input = input with { Fragments = 2, Metadata = input.Metadata! with { FragmentScript = "QF_Probe", Fragments = fragments } };
        var session = Session(QuestStartupBindingTests.Gate(), FragmentScripts, input with { Quest = earlier }, input);
        session.BindQuestNatives(new[] { earlier, Quest });
        session.QuestStages.LogEntrySelector = (quest, _) => quest == Quest ? throw new InvalidOperationException("unavailable") : 0;
        var initial = session.StartNewGame();
        Assert.True(initial.Applied);
        Assert.Equal(1, initial.Started);
        Assert.Contains(initial.Blocked, entry => entry.Quest == Quest && entry.State == QuestStartupState.Blocked);
        Assert.Equal(new[] { earlier }, session.Quests.Started);
        Assert.True(session.QuestStages.StageDone(earlier, 10));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(Quest));
        session.QuestStages.LogEntrySelector = (quest, _) => quest == Quest ? 1 : 0;
        Assert.True(session.StartQuest(Quest).Applied);
        Assert.Equal(2, session.Quests.StartedQuests);
        Assert.True(session.QuestStages.StageDone(Quest, 10));
        var queued = session.QuestStages.TakeQueuedFragments();
        Assert.Equal(2, queued.Count);
        Assert.Contains(queued, fragment => fragment.Quest == earlier && fragment.Function == "Fragment_Stage_0010_Item_00");
        Assert.Contains(queued, fragment => fragment.Quest == Quest && fragment.Function == "Fragment_Stage_0010_Item_01");
        Assert.Equal(1, session.SeededStages);
    }

    [Fact]
    public void FailingStartupQuestStageDoesNotAbortSessionAndAllowsMq101ToStart()
    {
        const string dlcCoastQuest = "040DF1:DLCCoast.esm";
        const string mq101 = "01ED86:Fallout4.esm";
        var fragments = new[] { Fragment(10, 0), Fragment(10, 1) };
        var template = Scalar(new QuestStartupStage(10, true, 2));
        template = template with { Fragments = 2, Metadata = template.Metadata! with { FragmentScript = "QF_Probe", Fragments = fragments } };
        var session = Session(QuestStartupBindingTests.Gate(), FragmentScripts,
            template with { Quest = dlcCoastQuest },
            template with { Quest = mq101 });
        session.BindQuestNatives(new[] { dlcCoastQuest, mq101 });
        session.QuestStages.LogEntrySelector = (quest, stage) =>
            quest == dlcCoastQuest && stage == 10
                ? throw new InvalidOperationException("Unable to evaluate log conditions for quest stage 10, entry 0.")
                : 0;

        var result = session.StartNewGame();

        Assert.True(result.Applied);
        Assert.Equal(1, result.Started);
        Assert.Contains(result.Blocked, entry => entry.Quest == dlcCoastQuest && entry.State == QuestStartupState.Blocked);
        Assert.Contains(result.Reasons, reason => reason.Contains(dlcCoastQuest, StringComparison.Ordinal));
        Assert.Equal(new[] { mq101 }, session.Quests.Started);
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(dlcCoastQuest));
        Assert.False(session.QuestStages.StageDone(dlcCoastQuest, 10));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(mq101));
        Assert.True(session.QuestStages.StageDone(mq101, 10));
        var queued = Assert.Single(session.QuestStages.TakeQueuedFragments());
        Assert.Equal((mq101, 10, "Fragment_Stage_0010_Item_00"), (queued.Quest, queued.Stage, queued.Function));
    }

    [Fact]
    public void AQuestRuntimeGivenARadicleHostStartsScalarQuestsThroughItsLifecycle()
    {
        var gate = QuestStartupBindingTests.Gate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, Scripts));
        var runtime = new QuestRuntime(gate);
        Assert.True(runtime.StartNewGame(new[] { Scalar() }, host).Applied);
        Assert.Equal(1, ((RadicleScriptHost)host).Runtime.ListInstances().Count);
    }

    [Fact]
    public void AQuestWhoseParentChainDoesNotEndInALoadedRootGoesDirectWithItsPropertiesIntact()
    {
        var gate = QuestStartupBindingTests.Gate();
        var scripts = new[]
        {
            TestHosts.Stub("Form"),
            TestHosts.Stub("QuestScript", "ScriptObject",
                "Int Property Count Auto", "Float Property SignedZero Auto", "Bool Property Flag Auto",
                "String Property Text Auto", "Form Property Link Auto", "Function OnInit()\nEndFunction"),
        };
        var session = Session(gate, scripts, Scalar());
        var host = (RadicleScriptHost)session.Host;
        Assert.False(host.ChainEndsInLoadedRoot("QuestScript"));
        Assert.False(host.HasInvalidParentChain("QuestScript"));
        Start(session);
        Assert.Equal(1, session.Quests.StartedQuests);
        var instance = Assert.Single(session.Quests.InstancesFor(Quest));
        Assert.Equal(17, instance.Properties["Count"].Integer);
        Assert.Equal("a text", instance.Properties["Text"].Text);
        Assert.False(instance.Properties["Flag"].Flag);
        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
    }

    [Fact]
    public void ASecondStartNewGameAfterSuccessDoesNotReseedOrRecount()
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = Session(gate, Scalar(new QuestStartupStage(10, true, 0)));
        session.BindQuestNatives(new[] { Quest });
        Start(session);
        Start(session);
        Assert.Equal(1, session.SeededStages);
        Assert.Equal(1, session.Quests.AttachedScripts);
        Assert.Equal(1, session.QuestStages.StageChanges);
        Assert.Equal(1, NativeInstances(session));
    }

    [Fact]
    public void TheStartupStageIsSeededFromQuestRecordBytesThroughBuild()
    {
        var directory = Directory.CreateTempSubdirectory("garden-quest-seed-");
        try
        {
            var path = Path.Combine(directory.FullName, QuestRecordBytes.PluginName);
            File.WriteAllBytes(path, QuestRecordBytes.StartupQuest());
            using var environment = RadicleEnvironment.Load(new[] { path });
            var definition = Assert.Single(QuestDefinition.ReadAll(RecordEnvironmentAdapter.Of(environment)));
            var input = Assert.Single(RadicleQuestStartup.Build(environment));
            Assert.Equal(Quest, input.Quest);
            Assert.Equal(definition.Stages.Select(stage => (int)stage.Index), input.Stages!.Select(stage => stage.Index));
            Assert.Equal(new[] { false, true }, input.Stages!.Select(stage => stage.IsStartup));
            var session = Session(QuestStartupBindingTests.Gate(), input);
            session.BindQuestNatives(new[] { Quest });
            Start(session);
            Assert.Equal(20, session.QuestStages.StageOf(Quest));
            Assert.Equal(1, session.SeededStages);
            Assert.Equal(20, Assert.Single(session.StartupStages!.Stages).Value);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void AQuestAlreadyPastNotStartedIsNotSeeded()
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = Session(gate, Scalar(new QuestStartupStage(10, true, 0)));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Stop));
        Assert.Equal(QuestState.Stopped, session.QuestStages.StateOf(Quest));
        Start(session);
        Assert.Equal(0, session.SeededStages);
        Assert.Equal(QuestState.Stopped, session.QuestStages.StateOf(Quest));
        Assert.Equal(0, session.QuestStages.StageOf(Quest));
        Assert.Equal(10, Assert.Single(session.StartupStages!.Stages).Value);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 2)]
    public void AFlaggedStageWithFragmentsRecordsRelianceOnTheUnprovenDispatchTiming(int fragments, int stops)
    {
        var gate = TestHosts.GateDenying(QuestRuntime.FragmentTimingKey);
        var session = Session(gate, Scalar(new QuestStartupStage(10, false, 0), new QuestStartupStage(20, true, fragments)));
        Start(session);
        Assert.Equal(1, session.SeededStages);
        Assert.Equal(20, session.QuestStages.StageOf(Quest));
        Assert.Equal(stops, gate.Stops[QuestRuntime.FragmentTimingKey]);
    }

    [Fact]
    public void ARefusedLifecycleStartCanRetryAfterCleanup()
    {
        var gate = QuestStartupBindingTests.Gate();
        var scripts = new[]
        {
            TestHosts.Stub("ScriptObject"),
            TestHosts.Stub("Form"),
            new ScriptSpec("External", "Scriptname External\nInt Function Answer() global native\n"),
            TestHosts.Stub("QuestScript", null,
                "Int Property Count Auto", "Float Property SignedZero Auto", "Bool Property Flag Auto",
                "String Property Text Auto", "Form Property Link Auto",
                "Function OnInit()\n  Int got = External.Answer()\nEndFunction"),
        };
        var input = Scalar() with { StartGameEnabled = false };
        var session = Session(gate, scripts, input);
        var host = (RadicleScriptHost)session.Host;
        var first = true;
        host.RegisterNative(new NativeId("External", "Answer"), _ =>
        {
            if (first) { first = false; throw new InvalidOperationException("boom"); }
            return PapyrusValue.FromInt(1);
        }, NativeTargetKind.Static);
        Assert.False(session.Quests.StartMidGame(input, host).Applied);
        Assert.Equal(0, host.WaitingCount);
        Assert.True(session.Quests.StartMidGame(input, host).Applied);
        Assert.Single(session.Quests.InstancesFor(Quest));
    }

    [Fact]
    public void AHostWhoseRuntimeIsGoneRefusesAQuestStartInsteadOfThrowing()
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = Session(gate, Scalar());
        var host = (RadicleScriptHost)session.Host;
        host.Dispose();
        var start = host.StartQuest(Quest, new[] { "QuestScript" }, Array.Empty<HostQuestProperty>(), 0, 0,
            new Dictionary<string, Dictionary<string, PapyrusValue>>());
        Assert.False(start.Applied);
        Assert.StartsWith(Quest + ": ", start.Reason, StringComparison.Ordinal);
        Assert.Contains("PapyrusRuntime", start.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AFailedDiscardIsRetriedUntilItSucceedsAndOnlyThenClearsTheCleanupFailure()
    {
        var gate = QuestStartupBindingTests.Gate();
        var inner = Track(TestHosts.Create(HostKind.Radicle, gate,
            new ScriptSpec("QuestScript", TestHosts.FailingOnInitSource("QuestScript"))));
        TestHosts.RegisterBoom(inner, "QuestScript");
        var host = new FaultingHost(inner) { FaultDiscard = true };
        var session = new GameSession(host, gate,
            new[] { new QuestStartupInput(Quest, true, new[] { "QuestScript" }, 0, 0, Metadata: new QuestStartupMetadata(Array.Empty<QuestStartupProperty>(), "", Array.Empty<QuestStartupProperty>(),
                    Array.Empty<QuestStartupFragment>(), Array.Empty<int>(), Array.Empty<QuestStartupAliasScript>(),
                    Array.Empty<QuestStartupProperty>())) });

        Assert.Throws<QuestCleanupException>(() => session.StartNewGame());
        Assert.Throws<QuestCleanupException>(() => session.StartNewGame());
        Assert.NotNull(session.Quests.CleanupFailure);
        Assert.Single(inner.Instances);

        host.FaultDiscard = false;
        var result = session.StartNewGame();
        Assert.Null(session.Quests.CleanupFailure);
        Assert.Empty(inner.Instances);
        Assert.Equal(Quest, Assert.Single(result.Blocked).Quest);
        SessionSave.Sections(session);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void NoStageIsSeededWhenTheStartupFlagIsMissingOrAmbiguous(int flagged)
    {
        var gate = QuestStartupBindingTests.Gate();
        var stages = Enumerable.Range(0, 3).Select(index => new QuestStartupStage(10 * (index + 1), index < flagged, 0)).ToArray();
        var session = Session(gate, Scalar(stages));
        Start(session);
        Assert.Equal(0, session.SeededStages);
        Assert.Empty(session.StartupStages!.Stages);
        Assert.Equal(1, session.StartupStages.Unresolved);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
        Assert.Equal(0, session.QuestStages.StageOf(Quest));
    }

    [Fact]
    public void AStartedQuestWithNoStageDataIsRunningInTheMachineAndAdmittedByDialogue()
    {
        var session = Session(QuestStartupBindingTests.Gate(), QuestStartupBindingTests.Input());
        Start(session);
        Assert.Null(session.StartupStages);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
        Assert.True(DialogueRules.QuestAllows(SessionQuestState.From(session), QuestKey));
    }

    [Fact]
    public void AQuestThatDoesNotStartWithTheGameStaysNotStartedUntilAScriptStartsIt()
    {
        var session = Session(QuestStartupBindingTests.Gate(), QuestStartupBindingTests.Input() with { StartGameEnabled = false });
        Start(session);
        var dialogue = SessionQuestState.From(session);
        Assert.False(DialogueRules.QuestAllows(dialogue, QuestKey));
        Assert.Equal(0.0, DialogueValue(dialogue, ConditionFunctions.GetQuestRunning, 0));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
        Assert.True(DialogueRules.QuestAllows(dialogue, QuestKey));
        Assert.Equal(1.0, DialogueValue(dialogue, ConditionFunctions.GetQuestRunning, 0));
    }

    [Fact]
    public void DialogueSeesTheStartStageAndEverySetStageAndCompleteFromTheSessionMachine()
    {
        var session = Session(QuestStartupBindingTests.Gate(), Scalar(new QuestStartupStage(10, true, 0)));
        Start(session);
        var dialogue = SessionQuestState.From(session);
        Assert.Equal(QuestKey.ToString(), Quest);
        Assert.Equal(10.0, DialogueValue(dialogue, ConditionFunctions.GetStage, 0));
        Assert.Equal(1.0, DialogueValue(dialogue, ConditionFunctions.GetStageDone, 10));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 20));
        Assert.Equal(20.0, DialogueValue(dialogue, ConditionFunctions.GetStage, 0));
        Assert.Equal(1.0, DialogueValue(dialogue, ConditionFunctions.GetStageDone, 10));
        Assert.Equal(1.0, DialogueValue(dialogue, ConditionFunctions.GetStageDone, 20));
        Assert.Equal(0.0, DialogueValue(dialogue, ConditionFunctions.GetStageDone, 15));
        Assert.True(DialogueRules.QuestAllows(dialogue, QuestKey));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.CompleteQuest));
        Assert.True(DialogueRules.QuestAllows(dialogue, QuestKey));
        Assert.Equal(1.0, DialogueValue(dialogue, ConditionFunctions.GetQuestCompleted, 0));
        Assert.Equal(20.0, DialogueValue(dialogue, ConditionFunctions.GetStage, 0));
    }

    [Fact]
    public void ARestoredQuestSnapshotShowsInDialogueWithoutRebuildingTheDialogueState()
    {
        var session = Session(QuestStartupBindingTests.Gate(), Scalar());
        Start(session);
        var dialogue = SessionQuestState.From(session);
        Assert.Equal(0.0, DialogueValue(dialogue, ConditionFunctions.GetStage, 0));
        session.QuestStages.Restore(new QuestStateSnapshot(new[] { new QuestStateEntry(Quest, QuestState.Completed, 200, new[] { 100, 200 }) }));
        Assert.Equal(200.0, DialogueValue(dialogue, ConditionFunctions.GetStage, 0));
        Assert.Equal(1.0, DialogueValue(dialogue, ConditionFunctions.GetStageDone, 100));
        Assert.Equal(1.0, DialogueValue(dialogue, ConditionFunctions.GetQuestCompleted, 0));
        Assert.True(DialogueRules.QuestAllows(dialogue, QuestKey));
        session.QuestStages.Restore(QuestStateSnapshot.Empty);
        Assert.Equal(0.0, DialogueValue(dialogue, ConditionFunctions.GetStage, 0));
        Assert.Equal(0.0, DialogueValue(dialogue, ConditionFunctions.GetStageDone, 100));
        Assert.False(DialogueRules.QuestAllows(dialogue, QuestKey));
    }

    [Fact]
    public void ARefusedQuestStartupStillLeavesTheStartGameQuestsRunningAndAdmittedByDialogue()
    {
        var good = QuestStartupBindingTests.Input();
        var unsupported = good with { Quest = "000900:QuestProbe.esp", Unsupported = new[] { "synthetic unsupported entry" } };
        var session = Session(QuestStartupBindingTests.Gate(), good, unsupported);
        var result = session.StartNewGame();
        Assert.True(result.Applied);
        Assert.Equal(new[] { Quest }, session.Quests.Started);
        Assert.Equal(unsupported.Quest, Assert.Single(result.Blocked).Quest);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(unsupported.Quest));
        Assert.True(DialogueRules.QuestAllows(SessionQuestState.From(session), QuestKey));
        Assert.Same(result, session.StartNewGame());
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));

        var alone = Session(QuestStartupBindingTests.Gate(), unsupported with { Quest = Quest });
        Assert.False(alone.StartNewGame().Applied);
        Assert.Empty(alone.Quests.Started);
        Assert.Equal(QuestState.Running, alone.QuestStages.StateOf(Quest));
        Assert.True(DialogueRules.QuestAllows(SessionQuestState.From(alone), QuestKey));
    }

    [Fact]
    public void ARestoreWithNoEntryForAStartGameQuestLeavesItRunning()
    {
        var session = Session(QuestStartupBindingTests.Gate(), Scalar());
        Start(session);
        var other = new QuestStateEntry("000999:QuestProbe.esp", QuestState.Running, null, Array.Empty<int>());
        SessionRestore.Apply(session, null, null, new QuestStateSnapshot(new[] { other }));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(other.Quest));
        Assert.True(DialogueRules.QuestAllows(SessionQuestState.From(session), QuestKey));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadingEarlierStateDetachesManuallyStartedCachedQuest(bool recorded)
    {
        var session = Session(QuestStartupBindingTests.Gate(), Scalar() with { StartGameEnabled = false });
        Start(session);
        Assert.True(session.StartQuest(Quest).Applied);
        var instance = Assert.Single(session.Quests.InstancesFor(Quest));
        var entries = recorded
            ? new[] { new QuestStateEntry(Quest, QuestState.NotStarted, null, Array.Empty<int>()) }
            : Array.Empty<QuestStateEntry>();

        SessionRestore.Apply(session, null, null, new QuestStateSnapshot(entries));

        Assert.DoesNotContain(Quest, session.Quests.Started);
        Assert.Empty(session.Quests.InstancesFor(Quest));
        Assert.True(instance.Detached);
    }

    [Fact]
    public void FailedLoadRestoresAttachmentsForAnAlreadyStoppedStartGameQuest()
    {
        var session = Session(QuestStartupBindingTests.Gate(), Scalar());
        Start(session);
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Stop));
        var original = Assert.Single(session.Quests.InstancesFor(Quest));
        Assert.False(original.Detached);
        var stages = new QuestStateSnapshot(new[] { new QuestStateEntry(Quest, QuestState.Stopped, null, Array.Empty<int>()) });
        var transaction = new LoadTransaction();
        SessionRestore.Register(transaction, session, null, null, stages);
        transaction.Add(LoadStage.State, "failure", () =>
        {
            Assert.True(original.Detached);
            Assert.Empty(session.Quests.InstancesFor(Quest));
            throw new InvalidOperationException("load failed");
        });

        var failure = Assert.Single(transaction.Run().Failures);

        Assert.IsType<InvalidOperationException>(failure.Error);
        Assert.False(failure.Error!.Data.Contains(SessionRestore.QuestStartUndoFailureKey));
        Assert.Equal(QuestState.Stopped, session.QuestStages.StateOf(Quest));
        Assert.Contains(Quest, session.Quests.Started);
        Assert.False(Assert.Single(session.Quests.InstancesFor(Quest)).Detached);
    }

    [Theory]
    [InlineData(QuestState.Stopped)]
    [InlineData(QuestState.Completed)]
    [InlineData(QuestState.NotStarted)]
    public void ARestoreKeepsTheStateRecordedForAStartGameQuest(QuestState recorded)
    {
        var session = Session(QuestStartupBindingTests.Gate(), Scalar());
        Start(session);
        var entry = new QuestStateEntry(Quest, recorded, 30, new[] { 30 });
        SessionRestore.Apply(session, null, null, new QuestStateSnapshot(new[] { entry }));
        Assert.Equal(recorded == QuestState.Completed ? QuestState.Running : recorded, session.QuestStages.StateOf(Quest));
        Assert.Equal(30, session.QuestStages.StageOf(Quest));
        Assert.Equal(recorded == QuestState.Completed, session.Quests.Started.Contains(Quest));
    }

    private static readonly FormKey QuestKey = new("QuestProbe.esp", 0x800);

    private static double? DialogueValue(IQuestState state, ushort function, int stage)
    {
        var live = new StoreLiveState(new LiveStateStore { Quests = state }, _ => null);
        double? Flag(bool? value) => value is { } flag ? (flag ? 1.0 : 0.0) : null;
        return function == ConditionFunctions.GetQuestRunning ? Flag(live.QuestRunning(QuestKey))
            : function == ConditionFunctions.GetQuestCompleted ? Flag(live.QuestCompleted(QuestKey))
            : function == ConditionFunctions.GetStage ? live.QuestStage(QuestKey)
            : Flag(live.QuestStageDone(QuestKey, stage));
    }

    [Fact]
    public void ARealCacheLoadedWithTheEmbeddedRegistryStartsThroughTheLifecycleAndSeedsItsStage()
    {
        using var cache = new TempCache();
        var script = CacheFixture.Candidates(TestHosts.Stub("ScriptObject"), TestHosts.Stub("QuestScript", null, "Int Property Count Auto",
            "Float Property SignedZero Auto", "Bool Property Flag Auto", "String Property Text Auto",
            "Function OnInit()\nEndFunction"));
        var scriptless = Scalar();
        CacheFixture.Build(cache.Store, script, new[]
        {
            Scalar(new QuestStartupStage(5, false, 0), new QuestStartupStage(15, true, 0)),
            scriptless with
            {
                Quest = "000900:QuestProbe.esp",
                Scripts = Array.Empty<string>(),
                Metadata = scriptless.Metadata! with { ScriptProperties = Array.Empty<QuestStartupProperty>() },
            },
        });
        using var session = GameSessionLoader.Load(cache.Store);
        session.BindQuestNatives(new[] { Quest });
        var result = session.StartNewGame();
        Assert.True(result.Applied, string.Join("; ", result.Reasons));
        Assert.Equal(15, session.QuestStages.StageOf(Quest));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
        Assert.Equal(1, session.SeededStages);
        Assert.Equal(1, NativeInstances(session));
    }
}

public sealed class QuestLogEntriesTests
{
    private const uint Debug = 0x000A7D31;

    private static QuestStoredCondition GlobalEquals(uint global, float value) =>
        new(0, BitConverter.SingleToUInt32Bits(value), ConditionFunctions.GetGlobalValue, 0, (int)global, 0, 0, 0, 0, null, null);

    private static QuestStoredStructure Quest(params QuestStoredConditionList[] lists)
    {
        var logs = Enumerable.Range(0, 3).Select(_ => new QuestStoredLog(0, null, null)).ToArray();
        var stages = new[]
        {
            new QuestStoredStage(5, 0, 0, Array.Empty<QuestStoredLog>()),
            new QuestStoredStage(0, 2, 0, logs, IsStartup: true),
        };
        return new QuestStoredStructure("Fallout4.esm", true, true, true, stages, Array.Empty<QuestStoredObjective>(),
            Array.Empty<QuestStoredAlias>(), lists, Array.Empty<QuestStoredUnsupported>());
    }

    private static QuestStoredConditionList Entry(int entry, params QuestStoredCondition[] conditions) =>
        new(QuestScope.LogEntry, 1, (nuint)entry, true, conditions);

    [Fact]
    public void StageWithoutLogEntriesQueuesAllBoundFragments()
    {
        var machine = new QuestStateMachine(QuestStartupBindingTests.Gate());
        machine.BindFragments("quest", new[] { new QuestStartupFragment(5, 1, "QF_Probe", "Second"), new QuestStartupFragment(5, 0, "QF_Probe", "First") });
        machine.LogEntrySelector = (_, stage) => QuestLogEntries.Passing(Quest(), stage, _ => null);

        Assert.True(machine.Apply("quest", QuestNative.SetStage, 5));
        Assert.Equal(new[] { "First", "Second" }, machine.TakeQueuedFragments().Select(fragment => fragment.Function));
    }

    [Fact]
    public void TheFirstEntryWhoseGlobalMatchesIsChosenByStagePosition()
    {
        var quest = Quest(Entry(0, GlobalEquals(Debug, 0)), Entry(1, GlobalEquals(Debug, 1)), Entry(2, GlobalEquals(Debug, 2)));
        Assert.Equal(1, QuestLogEntries.Select(quest, 0, id => id == Debug ? 1.0 : null));
        Assert.Equal(2, QuestLogEntries.Select(quest, 0, id => id == Debug ? 2.0 : null));
        Assert.Equal(-1, QuestLogEntries.Select(quest, 0, id => id == Debug ? 7.0 : null));
    }

    [Fact]
    public void AnUnconditionedEntryPassesAndUnavailableSelectionThrows()
    {
        Assert.Equal(0, QuestLogEntries.Select(Quest(), 0, _ => null));
        var gated = Quest(Entry(0, GlobalEquals(Debug, 0)));
        Assert.Throws<InvalidOperationException>(() => QuestLogEntries.Select(gated, 0, _ => null));
        var other = new QuestStoredCondition(0, 0, ConditionFunctions.GetStage, 0, 1, 0, 0, 0, 0, null, null);
        Assert.Throws<InvalidOperationException>(() => QuestLogEntries.Select(Quest(Entry(0, other)), 0, _ => 0.0));
        Assert.Throws<InvalidOperationException>(() => QuestLogEntries.Select(gated, 99, _ => 0.0));
        Assert.Null(QuestLogEntries.Select(gated, 5, _ => 0.0));
    }

    [Fact]
    public void DefiniteConditionGroupsResolveEvenWhenAnotherRowIsUnknown()
    {
        var unknown = new QuestStoredCondition(0, 0, ConditionFunctions.GetStage, 0, 1, 0, 0, 0, 0, null, null);
        var trueOr = GlobalEquals(Debug, 1) with { FlagsByte = 0x01 };
        Assert.Equal(0, QuestLogEntries.Select(Quest(Entry(0, trueOr, unknown)), 0, _ => 1));
        Assert.Equal(1, QuestLogEntries.Select(Quest(Entry(0, GlobalEquals(Debug, 0), unknown)), 0, _ => 1));
        Assert.Throws<InvalidOperationException>(() => QuestLogEntries.Select(Quest(Entry(0, unknown)), 0, _ => 1));
    }

    [Fact]
    public void GlobalComparisonUsesResolvedComparisonValue()
    {
        const uint comparison = 0x1234;
        var condition = GlobalEquals(Debug, 0) with { FlagsByte = 0x04, ComparisonRaw = comparison };
        double? Resolve(uint id) => id == Debug ? 2 : id == comparison ? 2 : null;
        Assert.Equal(0, QuestLogEntries.Select(Quest(Entry(0, condition)), 0, Resolve));
        Assert.Equal(1, QuestLogEntries.Select(Quest(Entry(0, condition)), 0, id => id == Debug ? 2 : 3));
        Assert.Throws<InvalidOperationException>(() => QuestLogEntries.Select(Quest(Entry(0, condition)), 0, id => id == Debug ? 2 : null));
    }
}

public sealed class StoryEventRoutingTests
{
    private static StoryManagerStoredNode Node(uint id, Radicle.Interop.Native.StoryManagerNodeKind kind, int? parent,
        int[] children, StoryManagerStoredQuestEntry[]? quests = null) =>
        new(new FormKey("Story.esp", id), kind, "Story.esp", "", parent is null ? null : new FormKey("Story.esp", (uint)parent.Value + 1), null,
            StoryManagerNodeFlags.None, null, kind == Radicle.Interop.Native.StoryManagerNodeKind.Event ? 42u : null,
            null, null, parent, children, Array.Empty<QuestStoredCondition>(), quests ?? Array.Empty<StoryManagerStoredQuestEntry>(), 0);

    private static StoryManagerStoredTree Tree() => new(new[]
    {
        Node(1, Radicle.Interop.Native.StoryManagerNodeKind.Event, null, new[] { 1 }),
        Node(2, Radicle.Interop.Native.StoryManagerNodeKind.Branch, 0, new[] { 2 }),
        Node(3, Radicle.Interop.Native.StoryManagerNodeKind.Quest, 1, Array.Empty<int>(),
            new[] { new StoryManagerStoredQuestEntry(new FormKey("Story.esp", 4), null) }),
    }, new[] { 0 });

    [Fact]
    public void FindsOnlyTheSingleUnconditionedQuestForTheMatchingEvent()
    {
        var tree = Tree();
        Assert.Null(StoryEventRouting.FindSingleQuest(tree, 99));
        Assert.Equal(tree.Nodes[2].Quests[0].Quest, StoryEventRouting.FindSingleQuest(tree, 42));
    }

    [Fact]
    public void EventRootsMayHaveOrderedPreviousSiblings()
    {
        var tree = Tree();
        var other = Node(5, Radicle.Interop.Native.StoryManagerNodeKind.Event, null, Array.Empty<int>())
            with { EventType = 43, PreviousNode = tree.Nodes[0].Key };
        var extended = tree with { Nodes = tree.Nodes.Append(other).ToArray(), Roots = new[] { 0, 3 } };
        Assert.Equal(tree.Nodes[2].Quests[0].Quest, StoryEventRouting.FindSingleQuest(extended, 42));
        Assert.Null(StoryEventRouting.FindSingleQuest(extended with { Roots = new[] { 3, 0 } }, 42));
    }

    [Fact]
    public void UnsupportedOrMalformedPathsFailClosed()
    {
        var tree = Tree();
        var nodes = tree.Nodes.ToArray();
        nodes[1] = nodes[1] with { Flags = StoryManagerNodeFlags.Random };
        Assert.Null(StoryEventRouting.FindSingleQuest(tree with { Nodes = nodes }, 42));
        nodes[1] = tree.Nodes[1] with { Children = new[] { 0 } };
        Assert.Null(StoryEventRouting.FindSingleQuest(tree with { Nodes = nodes }, 42));
        nodes[1] = tree.Nodes[1] with { Conditions = new[] { new QuestStoredCondition(0, 0, 1, 0, 0, 0, 0, 0, 0, null, null) } };
        Assert.Null(StoryEventRouting.FindSingleQuest(tree with { Nodes = nodes }, 42));
        Assert.Null(StoryEventRouting.FindSingleQuest(tree with { Roots = new[] { 0, 99 } }, 42));
        nodes = tree.Nodes.ToArray();
        nodes[0] = nodes[0] with { ParentNode = new FormKey("Story.esp", 100) };
        Assert.Null(StoryEventRouting.FindSingleQuest(tree with { Nodes = nodes }, 42));
        nodes = tree.Nodes.ToArray();
        nodes[1] = nodes[1] with { PreviousNode = new FormKey("Story.esp", 100) };
        Assert.Null(StoryEventRouting.FindSingleQuest(tree with { Nodes = nodes }, 42));
    }

    [Fact]
    public void StoryEventsWaitForDrainAndPreservePayload()
    {
        var queue = new StoryEventQueue();
        var payload = new[] { PapyrusValue.FromInt(7) };
        Assert.True(queue.Enqueue(Tree(), 42, "OnStoryHello", payload));
        payload[0] = PapyrusValue.FromInt(9);
        var calls = new List<(string Quest, string Event, PapyrusValue Value)>();
        Assert.Equal(1, queue.Drain(_ => true, (quest, name, args) => calls.Add((quest, name, args[0]))));
        Assert.Single(calls);
        Assert.Equal(Tree().Nodes[2].Quests[0].Quest.ToString(), calls[0].Quest);
        Assert.Equal("OnStoryHello", calls[0].Event);
        Assert.Equal(PapyrusValue.FromInt(7), calls[0].Value);
        Assert.Equal(0, queue.Drain(_ => true, (_, _, _) => throw new Exception()));
    }

    [Fact]
    public void StoryEventsFailClosedAndSendOnlyAfterNewQuestStarts()
    {
        var queue = new StoryEventQueue();
        Assert.False(queue.Enqueue(Tree(), 99, "OnStoryHello", Array.Empty<PapyrusValue>()));
        Assert.True(queue.Enqueue(Tree(), 42, "OnStoryHello", Array.Empty<PapyrusValue>()));
        Assert.Equal(0, queue.Drain(_ => false, (_, _, _) => throw new Exception()));
        Assert.Equal(0, queue.Drain(_ => true, (_, _, _) => throw new Exception()));
    }

    [Fact]
    public void EventsQueuedDuringDrainWaitForNextDrainAndCanBeCleared()
    {
        var queue = new StoryEventQueue();
        Assert.True(queue.Enqueue(Tree(), 42, "OnStoryHello", Array.Empty<PapyrusValue>()));
        Assert.Equal(1, queue.Drain(_ => true, (_, _, _) =>
            Assert.True(queue.Enqueue(Tree(), 42, "OnStoryHello", Array.Empty<PapyrusValue>()))));
        queue.Clear();
        Assert.Equal(0, queue.Drain(_ => true, (_, _, _) => throw new Exception()));
    }
}

public sealed class QuestGameSessionTests : HostFixture
{
    private static readonly ScriptSpec[] Scripts =
    {
        TestHosts.Stub("Form"),
        TestHosts.Stub("QuestScript", null,
            "Int Property Count Auto",
            "Float Property SignedZero Auto",
            "Bool Property Flag Auto",
            "String Property Text Auto",
            "Form Property Link Auto",
            "Function OnInit()\nEndFunction",
            "Function OnProbe()\nEndFunction"),
    };

    private GameSession Session(EvidenceGate gate, params QuestStartupInput[] startup) =>
        new(Track(TestHosts.Create(HostKind.Radicle, gate, Scripts)), gate, startup);

    [Fact]
    public void DirectSessionConstructionRefusesMissingStartupMetadata()
    {
        Assert.Throws<InvalidOperationException>(() => Session(QuestStartupBindingTests.Gate(),
            QuestStartupBindingTests.Input() with { Metadata = null }));
    }

    [Fact]
    public void SessionStartsQuestsOnceOnItsOwnHostBeforeRegisteringTheirOwners()
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = Session(gate, QuestStartupBindingTests.Input());
        session.Host.Overrides = new ScriptOverrideRegistry(gate);
        var initialized = 0;
        session.Host.Overrides.Register("QuestScript", "OnInit", 0, args =>
        {
            Assert.Equal(17, args.Instance.Properties["Count"].Integer);
            initialized++;
            return OverrideResult.Handled(PapyrusValue.None);
        });
        var result = session.StartNewGame();
        Assert.True(result.Applied);
        Assert.Same(result, session.StartNewGame());
        var instance = Assert.Single(session.Quests.InstancesFor(session.QuestStartup[0].Quest));
        Assert.Same(instance, Assert.Single(session.Host.Instances));
        Assert.Equal(1, session.Events.RegisteredOwners);
        session.DetachCell("unrelated-cell");
        Assert.True(session.Host.RunEvent(instance, "OnProbe").Completed);
        Assert.Equal(1, initialized);
        Assert.Equal(1, session.Quests.StartedQuests);
        Assert.Equal(1, session.Quests.AttachedScripts);
    }

    [Fact]
    public void SessionRetainsTheFirstInitializationFailureWithoutRerunningIt()
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = Session(gate, QuestStartupBindingTests.Input());
        session.Host.Overrides = new ScriptOverrideRegistry(gate);
        var attempts = 0;
        session.Host.Overrides.Register("QuestScript", "OnInit", 0, _ =>
        {
            attempts++;
            return OverrideResult.Refused("synthetic initialization failure");
        });
        var result = session.StartNewGame();
        Assert.False(result.Applied);
        Assert.Null(session.StartupResult);
        Assert.False(session.StartNewGame().Applied);
        Assert.Equal(1, attempts);
        Assert.Equal(0, session.Quests.StartedQuests);
        Assert.Equal(1, session.Quests.BlockedQuests);
        Assert.Equal(0, session.Quests.AttachedScripts);
        Assert.Empty(session.Host.Instances);
    }
}

public sealed class QuestLifecyclePropertyTests
{
    private static QuestStartupValue Value(int? integer = null, int? realBits = null, bool? boolean = null, string? text = null) =>
        new(integer, realBits, boolean, text, null, null, null, null);

    private static QuestStartupProperty Property(string name, byte type, QuestStartupValue value) =>
        new("QuestScript", name, type, 1, value);

    private static QuestStartupInput Input(params QuestStartupProperty[] properties) =>
        new("000800:Quests.esp", true, new[] { "QuestScript" }, 0, 0,
            Metadata: new QuestStartupMetadata(properties, "", Array.Empty<QuestStartupProperty>(),
                Array.Empty<QuestStartupFragment>(), Array.Empty<int>(), Array.Empty<QuestStartupAliasScript>(),
                Array.Empty<QuestStartupProperty>()));

    [Fact]
    public void ScalarPropertiesConvertToLifecyclePropertiesInOrder()
    {
        var input = Input(
            Property("Text", 2, Value(text: "a text")),
            Property("Count", 3, Value(integer: 17)),
            Property("Ratio", 4, Value(realBits: BitConverter.SingleToInt32Bits(1.5f))),
            Property("Flag", 5, Value(boolean: true)));

        Assert.True(QuestStartupBinding.TryLifecycleProperties(input, out var properties));

        Assert.Equal(new List<LifecycleProperty>
        {
            new("QuestScript", "Text", "String", Text: "a text"),
            new("QuestScript", "Count", "Int", Integer: 17),
            new("QuestScript", "Ratio", "Float", Real: 1.5),
            new("QuestScript", "Flag", "Bool", Boolean: true),
        }, properties);
    }

    [Fact]
    public void NoMetadataMeansNoLifecyclePropertiesAndTheDirectPath()
    {
        var input = new QuestStartupInput("000800:Quests.esp", true, new[] { "QuestScript" }, 0, 0);

        Assert.False(QuestStartupBinding.TryLifecycleProperties(input, out var properties));

        Assert.Empty(properties);
    }

    [Fact]
    public void AnEmptyPropertyListStillTakesTheLifecyclePath()
    {
        Assert.True(QuestStartupBinding.TryLifecycleProperties(Input(), out var properties));

        Assert.Empty(properties);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(11)]
    [InlineData(17)]
    public void ObjectArrayAndStructPropertiesRefuseTheLifecyclePath(byte type)
    {
        var input = Input(Property("Count", 3, Value(integer: 1)), Property("Other", type, Value(integer: 2)));

        Assert.False(QuestStartupBinding.TryLifecycleProperties(input, out _));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void AScalarPropertyWhoseValueIsMissingRefusesTheLifecyclePath(byte type)
    {
        Assert.False(QuestStartupBinding.TryLifecycleProperties(Input(Property("Missing", type, Value())), out _));
    }
}

internal static class QuestRecordBytes
{
    internal const string PluginName = "QuestProbe.esp";

    internal static byte[] StartupQuest()
    {
        var vmad = Bytes(writer =>
        {
            writer.Write((ushort)5); writer.Write((ushort)2); writer.Write((ushort)1);
            Text(writer, "QuestScript"); writer.Write((byte)0); writer.Write((ushort)4);
            void Property(string name, byte type) { Text(writer, name); writer.Write(type); writer.Write((byte)1); }
            Property("Count", 3); writer.Write(17);
            Property("SignedZero", 4); writer.Write(0x80000000u);
            Property("Flag", 5); writer.Write((byte)0);
            Property("Text", 2); Text(writer, "a text");
        });
        using var file = PluginFile.Create(PluginName);
        file.SetNextFormId(0x800);
        var quest = file.CreateRawRecord("QUST", 131);
        if (quest.LocalId != 0x800) throw new InvalidOperationException($"Radicle allocated {quest.LocalId:X} instead of 800");
        file.SetSubrecordBytes(quest, "DNAM", Bytes(writer => { writer.Write((ushort)1); writer.Write(new byte[10]); }));
        file.SetSubrecordBytes(quest, "VMAD", vmad);
        file.SetSubrecordBytes(quest, "INDX", new byte[] { 10, 0, 0, 0 }, 0);
        file.SetSubrecordBytes(quest, "INDX", new byte[] { 20, 0, 2, 0 }, 1);
        return file.ToBytes();
    }

    internal static byte[] QuestAndAliasSharingScriptName()
    {
        var vmad = Bytes(writer =>
        {
            writer.Write((ushort)5); writer.Write((ushort)2); writer.Write((ushort)1);
            Text(writer, "SharedQuestAliasScript"); writer.Write((byte)0); writer.Write((ushort)1);
            Text(writer, "QuestValue"); writer.Write((byte)3); writer.Write((byte)1); writer.Write(17);
            writer.Write((byte)0); writer.Write((ushort)0); Text(writer, "");
            writer.Write((ushort)1); writer.Write((ushort)0); writer.Write((short)1); writer.Write(0u);
            writer.Write((ushort)5); writer.Write((ushort)2); writer.Write((ushort)1);
            Text(writer, "SharedQuestAliasScript"); writer.Write((byte)0); writer.Write((ushort)1);
            Text(writer, "AliasValue"); writer.Write((byte)3); writer.Write((byte)1); writer.Write(29);
        });
        using var file = PluginFile.Create(PluginName);
        file.SetNextFormId(0x800);
        var quest = file.CreateRawRecord("QUST", 131);
        if (quest.LocalId != 0x800) throw new InvalidOperationException($"Radicle allocated {quest.LocalId:X} instead of 800");
        file.SetSubrecordBytes(quest, "DNAM", Bytes(writer => { writer.Write((ushort)1); writer.Write(new byte[10]); }));
        file.SetSubrecordBytes(quest, "VMAD", vmad);
        file.SetSubrecordBytes(quest, "ANAM", Bytes(writer => writer.Write(1u)));
        file.SetSubrecordBytes(quest, "ALST", Bytes(writer => writer.Write(1u)), 0);
        file.SetSubrecordBytes(quest, "ALID", Encoding.UTF8.GetBytes("SharedAlias\0"), 0);
        file.SetSubrecordBytes(quest, "FNAM", Bytes(writer => writer.Write(0u)), 0);
        file.SetSubrecordBytes(quest, "ALED", Array.Empty<byte>(), 0);
        return file.ToBytes();
    }

    internal static byte[] LocationAliasAndDisplayNamePlugin()
    {
        using var file = PluginFile.Create(PluginName);
        file.SetNextFormId(0x800);
        var quest = file.CreateRawRecord("QUST", 131);
        var lctn = file.CreateRawRecord("LCTN", 131);
        var lcrtA = file.CreateRawRecord("LCRT", 131);
        var lcrtB = file.CreateRawRecord("LCRT", 131);
        var mesg = file.CreateRawRecord("MESG", 131);
        var refA = 0x00000810u;
        var refRemoved = 0x00000811u;
        var refB = 0x00000812u;

        file.SetSubrecordBytes(lctn, "RCSR", Bytes(writer => writer.Write(refRemoved)));
        file.SetSubrecordBytes(lctn, "LCSR", Bytes(writer =>
        {
            writer.Write(lcrtA.LocalId); writer.Write(refA); writer.Write(0u); writer.Write(0u);
            writer.Write(lcrtB.LocalId); writer.Write(refRemoved); writer.Write(0u); writer.Write(0u);
            writer.Write(lcrtB.LocalId); writer.Write(refB); writer.Write(0u); writer.Write(0u);
        }));

        file.SetSubrecordBytes(quest, "DNAM", Bytes(writer => { writer.Write((ushort)1); writer.Write(new byte[10]); }));
        file.SetSubrecordBytes(quest, "ANAM", Bytes(writer => writer.Write(15u)));
        file.SetSubrecordBytes(quest, "ALLS", Bytes(writer => writer.Write(6u)), 0);
        file.SetSubrecordBytes(quest, "ALID", Encoding.UTF8.GetBytes("HouseLocation\0"), 0);
        file.SetSubrecordBytes(quest, "FNAM", Bytes(writer => writer.Write(0u)), 0);
        file.SetSubrecordBytes(quest, "ALFL", Bytes(writer => writer.Write(lctn.LocalId)), 0);
        file.SetSubrecordBytes(quest, "ALED", Array.Empty<byte>(), 0);

        file.SetSubrecordBytes(quest, "ALST", Bytes(writer => writer.Write(10u)), 0);
        file.SetSubrecordBytes(quest, "ALID", Encoding.UTF8.GetBytes("HouseDoor\0"), 1);
        file.SetSubrecordBytes(quest, "FNAM", Bytes(writer => writer.Write(0u)), 1);
        file.SetSubrecordBytes(quest, "ALFA", Bytes(writer => writer.Write(6u)), 0);
        file.SetSubrecordBytes(quest, "ALRT", Bytes(writer => writer.Write(lcrtA.LocalId)), 0);
        file.SetSubrecordBytes(quest, "ALED", Array.Empty<byte>(), 1);

        file.SetSubrecordBytes(quest, "ALST", Bytes(writer => writer.Write(14u)), 1);
        file.SetSubrecordBytes(quest, "ALID", Encoding.UTF8.GetBytes("RadioTransmitter\0"), 2);
        file.SetSubrecordBytes(quest, "FNAM", Bytes(writer => writer.Write(0u)), 2);
        file.SetSubrecordBytes(quest, "ALFA", Bytes(writer => writer.Write(6u)), 1);
        file.SetSubrecordBytes(quest, "ALRT", Bytes(writer => writer.Write(lcrtB.LocalId)), 1);
        file.SetSubrecordBytes(quest, "ALDN", Bytes(writer => writer.Write(mesg.LocalId)), 0);
        file.SetSubrecordBytes(quest, "ALED", Array.Empty<byte>(), 2);
        return file.ToBytes();
    }

    internal static byte[] ExternalAliasDiamondAndCyclePlugin(int depth, out uint topQuestId, out uint cycleQuestId, out uint targetRefId)
    {
        using var file = PluginFile.Create(PluginName);
        file.SetNextFormId(0x900);
        var lctn = file.CreateRawRecord("LCTN", 131);
        var lcrt = file.CreateRawRecord("LCRT", 131);
        const uint refTarget = 0x00000999u;
        targetRefId = refTarget;
        file.SetSubrecordBytes(lctn, "LCSR", Bytes(writer =>
        {
            writer.Write(lcrt.LocalId); writer.Write(refTarget); writer.Write(0u); writer.Write(0u);
        }));

        var baseQuest = file.CreateRawRecord("QUST", 131);
        file.SetSubrecordBytes(baseQuest, "DNAM", Bytes(writer => { writer.Write((ushort)1); writer.Write(new byte[10]); }));
        file.SetSubrecordBytes(baseQuest, "ANAM", Bytes(writer => writer.Write(3u)));
        file.SetSubrecordBytes(baseQuest, "ALLS", Bytes(writer => writer.Write(0u)), 0);
        file.SetSubrecordBytes(baseQuest, "ALID", Encoding.UTF8.GetBytes("BaseLoc\0"), 0);
        file.SetSubrecordBytes(baseQuest, "FNAM", Bytes(writer => writer.Write(0u)), 0);
        file.SetSubrecordBytes(baseQuest, "ALFL", Bytes(writer => writer.Write(lctn.LocalId)), 0);
        file.SetSubrecordBytes(baseQuest, "ALED", Array.Empty<byte>(), 0);
        file.SetSubrecordBytes(baseQuest, "ALST", Bytes(writer => writer.Write(1u)), 0);
        file.SetSubrecordBytes(baseQuest, "ALID", Encoding.UTF8.GetBytes("BaseRef\0"), 1);
        file.SetSubrecordBytes(baseQuest, "FNAM", Bytes(writer => writer.Write(0u)), 1);
        file.SetSubrecordBytes(baseQuest, "ALFA", Bytes(writer => writer.Write(0u)), 0);
        file.SetSubrecordBytes(baseQuest, "ALRT", Bytes(writer => writer.Write(lcrt.LocalId)), 0);
        file.SetSubrecordBytes(baseQuest, "ALED", Array.Empty<byte>(), 1);

        var prevQuestId = baseQuest.LocalId;
        for (var level = 0; level < depth; level++)
        {
            var q = file.CreateRawRecord("QUST", 131);
            file.SetSubrecordBytes(q, "DNAM", Bytes(writer => { writer.Write((ushort)1); writer.Write(new byte[10]); }));
            file.SetSubrecordBytes(q, "ANAM", Bytes(writer => writer.Write(3u)));
            for (var branch = 0; branch < 2; branch++)
            {
                file.SetSubrecordBytes(q, "ALST", Bytes(writer => writer.Write((uint)(branch + 1))), branch);
                file.SetSubrecordBytes(q, "ALID", Encoding.UTF8.GetBytes($"Hop{level}_{branch}\0"), branch);
                file.SetSubrecordBytes(q, "FNAM", Bytes(writer => writer.Write(0u)), branch);
                file.SetSubrecordBytes(q, "ALEQ", Bytes(writer => writer.Write(prevQuestId)), branch);
                file.SetSubrecordBytes(q, "ALEA", Bytes(writer => writer.Write(1u)), branch);
                file.SetSubrecordBytes(q, "ALED", Array.Empty<byte>(), branch);
            }
            prevQuestId = q.LocalId;
        }
        topQuestId = prevQuestId;

        var cycleA = file.CreateRawRecord("QUST", 131);
        var cycleB = file.CreateRawRecord("QUST", 131);
        cycleQuestId = cycleA.LocalId;
        foreach (var (self, other) in new[] { (cycleA, cycleB), (cycleB, cycleA) })
        {
            file.SetSubrecordBytes(self, "DNAM", Bytes(writer => { writer.Write((ushort)1); writer.Write(new byte[10]); }));
            file.SetSubrecordBytes(self, "ANAM", Bytes(writer => writer.Write(2u)));
            file.SetSubrecordBytes(self, "ALST", Bytes(writer => writer.Write(1u)), 0);
            file.SetSubrecordBytes(self, "ALID", Encoding.UTF8.GetBytes("CycleRef\0"), 0);
            file.SetSubrecordBytes(self, "FNAM", Bytes(writer => writer.Write(0u)), 0);
            file.SetSubrecordBytes(self, "ALEQ", Bytes(writer => writer.Write(other.LocalId)), 0);
            file.SetSubrecordBytes(self, "ALEA", Bytes(writer => writer.Write(1u)), 0);
            file.SetSubrecordBytes(self, "ALED", Array.Empty<byte>(), 0);
        }
        return file.ToBytes();
    }

    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        write(writer);
        return stream.ToArray();
    }

    private static void Text(BinaryWriter writer, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        writer.Write((ushort)bytes.Length); writer.Write(bytes);
    }
}

public class QuestRuntimeTests : HostFixture
{
    private static readonly (string Key, string Status)[] PolicyRows =
    {
        (EvidenceKeys.Frames, "ENGINE_POLICY"),
        (EvidenceKeys.Return, "ENGINE_POLICY"),
        (EvidenceKeys.OnInitBarrier, "ENGINE_POLICY"),
        (EvidenceKeys.EventDuringOnInit, "APPROXIMATED"),
        (EvidenceKeys.SchedulerBudget, "ENGINE_POLICY"),
        (EvidenceKeys.Host, "ENGINE_POLICY"),
        (EvidenceKeys.FailClosed, "ENGINE_POLICY"),
        (QuestRuntime.StartupOrderingKey, "UNPROVEN"),
        (QuestRuntime.FragmentTimingKey, "UNPROVEN"),
        (QuestRuntime.AliasFillKey, "UNPROVEN"),
    };

    private static EvidenceGate Gate(params (string Key, string Status)[] overrides)
    {
        var rows = PolicyRows.ToDictionary(row => row.Key, row => row.Status, StringComparer.Ordinal);
        foreach (var pair in overrides)
        {
            rows[pair.Key] = pair.Status;
        }
        var entries = rows.Select(row => $"{{\"key\":\"{row.Key}\",\"status\":\"{row.Value}\"}}");
        return new EvidenceGate(EvidenceRegistry.Load(
            $"{{\"schema\":\"{EvidenceRegistry.SchemaName}\",\"rows\":[{string.Join(",", entries)}]}}"));
    }

    private IScriptHost Host(HostKind kind, EvidenceGate gate, params string[] scripts)
    {
        var host = TestHosts.Create(kind, gate, scripts.Select(script => new ScriptSpec(script,
            $"Scriptname {script}\nFunction OnInit()\nEndFunction\n")).ToArray());
        return Track(host);
    }

    public static IEnumerable<object[]> OrderingCases()
    {
        var rows = new (string Status, bool SuppliedPlan)[]
        {
            ("APPROXIMATED", false),
            ("APPROXIMATED", true),
            ("UNPROVEN", false),
            ("UNPROVEN", true),
            ("PROVEN", false),
            ("ENGINE_POLICY", false),
        };
        foreach (var host in TestHosts.HostKinds)
        {
            foreach (var (status, suppliedPlan) in rows)
            {
                yield return new object[] { host[0], status, suppliedPlan };
            }
        }
    }

    private static QuestStartupInput Input(string quest, bool enabled, string[] scripts, int fragments = 0, int aliases = 0) =>
        new(quest, enabled, scripts, fragments, aliases);

    private static QuestStartupInput Unsupported(string quest) =>
        Input(quest, true, Array.Empty<string>()) with { Unsupported = new[] { "probe" } };

    [Fact]
    public void StartEnabledQuestsPreflightAndStart()
    {
        var gate = Gate();
        var runtime = new QuestRuntime(gate);
        var plan = runtime.Preflight(new[]
        {
            Input("000800:Quests.esp", true, Array.Empty<string>()),
            Input("000900:Quests.esp", false, Array.Empty<string>()),
        });

        Assert.Equal(new[]
        {
            new QuestStartupOutcome("000800:Quests.esp", QuestStartupState.Ready, null),
            new QuestStartupOutcome("000900:Quests.esp", QuestStartupState.Skipped, "not start-game enabled"),
        }, plan.Outcomes);
        Assert.Equal(0, plan.Blocked);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AProvenChainStartsAndSharesTheHost(HostKind kind)
    {
        var gate = Gate(
            (QuestRuntime.StartupOrderingKey, "PROVEN"),
            (QuestRuntime.FragmentTimingKey, "PROVEN"),
            (QuestRuntime.AliasFillKey, "PROVEN"));
        var runtime = new QuestRuntime(gate);
        var host = Host(kind, gate, "QuestScript", "AliasScript");
        var result = runtime.StartNewGame(new[]
        {
            Input("000800:Quests.esp", true, new[] { "QuestScript", "AliasScript" }, fragments: 1, aliases: 1),
        }, host);

        Assert.True(result.Applied);
        Assert.Equal(1, result.Started);
        Assert.Equal(2, result.AttachedScripts);
        Assert.Equal(2, host.Instances.Count);
        Assert.Equal(1, runtime.StartedQuests);
        Assert.Equal(2, runtime.AttachedScripts);
        Assert.Equal(0, runtime.BlockedQuests);
    }

    [Fact]
    public void CountersAreExactAndThePlanIsDeterministic()
    {
        var gate = Gate();
        var runtime = new QuestRuntime(gate);
        var inputs = new List<QuestStartupInput>
        {
            Unsupported("000A00:Quests.esp"),
            Input("000800:Quests.esp", false, Array.Empty<string>()),
            Input("000900:Quests.esp", true, Array.Empty<string>()),
        };

        var first = runtime.Preflight(inputs);
        var shuffled = runtime.Preflight(inputs.AsEnumerable().Reverse());

        Assert.Equal(first.Outcomes, shuffled.Outcomes);
        Assert.Equal(new[]
        {
            new QuestStartupOutcome("000800:Quests.esp", QuestStartupState.Skipped, "not start-game enabled"),
            new QuestStartupOutcome("000900:Quests.esp", QuestStartupState.Ready, null),
            new QuestStartupOutcome("000A00:Quests.esp", QuestStartupState.Blocked, "probe"),
        }, first.Outcomes);
        Assert.Equal(1, first.Blocked);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ABlockedQuestDoesNotStopTheReadyQuestFromStarting(HostKind kind)
    {
        var gate = Gate();
        var runtime = new QuestRuntime(gate);
        var host = Host(kind, gate, "QuestScript");
        var plan = runtime.Preflight(new[]
        {
            Input("000800:Quests.esp", true, Array.Empty<string>()),
            Unsupported("000900:Quests.esp"),
        });

        Assert.Equal(new[] { QuestStartupState.Ready, QuestStartupState.Blocked }, plan.Outcomes.Select(outcome => outcome.State));
        Assert.Equal(1, plan.Blocked);

        var result = runtime.Apply(plan, host);

        Assert.True(result.Applied);
        Assert.Equal(1, result.Started);
        Assert.Equal(new[] { "000800:Quests.esp" }, runtime.Started);
        Assert.Equal("000900:Quests.esp", Assert.Single(result.Blocked).Quest);
        Assert.Equal(0, host.Instances.Count);
        Assert.Equal(1, runtime.StartedQuests);
        Assert.Equal(1, runtime.BlockedQuests);
    }

    [Fact]
    public void LocationAliasReferenceAndDisplayNameResolveEngineWide()
    {
        var dir = Path.Combine(Path.GetTempPath(), "OpenCw_LocAlias_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, QuestRecordBytes.PluginName);
            File.WriteAllBytes(path, QuestRecordBytes.LocationAliasAndDisplayNamePlugin());
            using var env = Radicle.Interop.RadicleEnvironment.Load(new[] { path });
            var questKey = $"000800:{QuestRecordBytes.PluginName}";

            var fills = OpenCommonwealth.Services.Papyrus.Scenes.RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), questKey);
            var door = Assert.Single(fills, f => f.AliasId == 10);
            Assert.True(door.Specific);
            Assert.Equal($"000810:{QuestRecordBytes.PluginName}", door.Target);

            var radio = Assert.Single(fills, f => f.AliasId == 14);
            Assert.True(radio.Specific);
            Assert.Equal($"000812:{QuestRecordBytes.PluginName}", radio.Target);

            var displayNames = OpenCommonwealth.Services.Papyrus.Scenes.RadicleSceneSource.ReadAliasDisplayNames(RecordEnvironmentAdapter.Of(env), questKey);
            Assert.True(displayNames.TryGetValue(14, out var mesgKey));
            Assert.Equal($"000804:{QuestRecordBytes.PluginName}", mesgKey.ToString());

            var resolver = new OpenCommonwealth.Services.Papyrus.Scenes.QuestAliasResolver(
                q => OpenCommonwealth.Services.Papyrus.Scenes.RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), q),
                fill => fill.Target);
            Assert.Equal($"000810:{QuestRecordBytes.PluginName}", resolver.Resolve(questKey, 10));
            Assert.Equal($"000812:{QuestRecordBytes.PluginName}", resolver.Resolve(questKey, 14));
            Assert.Contains((questKey, 14), resolver.ActiveSlotsFor($"000812:{QuestRecordBytes.PluginName}"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ExternalAliasDiamondGraphResolvesLinearlyWithoutBlowup()
    {
        var dir = Path.Combine(Path.GetTempPath(), "OpenCw_AliasMemo_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, QuestRecordBytes.PluginName);
            File.WriteAllBytes(path, QuestRecordBytes.ExternalAliasDiamondAndCyclePlugin(20, out var topQuestId, out var cycleQuestId, out var targetRefId));
            using var env = Radicle.Interop.RadicleEnvironment.Load(new[] { path });
            var topKey = $"{topQuestId:X6}:{QuestRecordBytes.PluginName}";
            var expectedTarget = $"{targetRefId:X6}:{QuestRecordBytes.PluginName}";

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var fills = OpenCommonwealth.Services.Papyrus.Scenes.RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), topKey);
            watch.Stop();

            Assert.Equal(2, fills.Count);
            Assert.All(fills, fill => Assert.Equal(expectedTarget, fill.Target));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Expected memoized diamond resolution to complete rapidly, took {watch.Elapsed}.");

            var cycleFills = OpenCommonwealth.Services.Papyrus.Scenes.RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), $"{cycleQuestId:X6}:{QuestRecordBytes.PluginName}");
            Assert.All(cycleFills, fill => Assert.Empty(fill.Target));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}

public sealed class QuestStartupArrayTests : HostFixture
{
    private const string Source =
        "Scriptname QuestScript\n" +
        "Int[] Property Counts Auto\n" +
        "String[] Property Names Auto\n" +
        "Float[] Property Reals Auto\n" +
        "Bool[] Property Flags Auto\n" +
        "Form[] Property Links Auto\n" +
        "Int[] Property Empty Auto\n" +
        "Quest[] Property Quests Auto\n" +
        "ObjectReference[] Property Refs Auto\n" +
        "Function OnInit()\n" +
        "EndFunction\n";

    internal static QuestStartupValue Scalar(int? integer = null, int? realBits = null, bool? flag = null, string? text = null,
        string? key = null, short alias = -1) => new(integer, realBits, flag, text, null, alias, null, key);

    internal static QuestStartupProperty Array(string name, byte type, params QuestStartupValue[] elements) =>
        new("QuestScript", name, type, 1, new QuestStartupValue(null, null, null, null, null, null, (uint)elements.Length, null, elements));

    internal static QuestStartupInput With(params QuestStartupProperty[] properties)
    {
        var input = QuestStartupBindingTests.Input();
        return input with { Metadata = input.Metadata! with { ScriptProperties = properties } };
    }

    private static QuestStartupInput Arrays() => With(
        Array("Counts", 13, Scalar(4), Scalar(9)),
        Array("Names", 12, Scalar(text: "a"), Scalar(text: "")),
        Array("Reals", 14, Scalar(realBits: BitConverter.SingleToInt32Bits(1.5f))),
        Array("Flags", 15, Scalar(flag: true), Scalar(flag: false)),
        Array("Links", 11, Scalar(key: "000123:QuestProbe.esp"), Scalar(key: "000124:QuestProbe.esp")),
        Array("Empty", 13),
        Array("Quests", 11, Scalar(key: "000800:QuestProbe.esp")),
        Array("Refs", 11, Scalar(key: "000900:QuestProbe.esp"), Scalar(key: "000901:QuestProbe.esp")));

    [Fact]
    public void ArrayPropertiesBindEveryElementTypeInOrder()
    {
        Assert.Null(QuestStartupBinding.Prepare(Arrays(), out var scripts));
        var values = scripts["QuestScript"];
        Assert.Equal(new long[] { 4, 9 }, values["Counts"].Elements!.Select(item => item.Integer).ToArray());
        Assert.Equal(new[] { "a", "" }, values["Names"].Elements!.Select(item => item.Text).ToArray());
        Assert.Equal(1.5, Assert.Single(values["Reals"].Elements!).Real);
        Assert.Equal(new[] { true, false }, values["Flags"].Elements!.Select(item => item.Flag).ToArray());
        Assert.Equal(new[] { "000123:QuestProbe.esp", "000124:QuestProbe.esp" },
            values["Links"].Elements!.Select(item => ((EngineObjectReference)item.Reference!).Identity).ToArray());
        Assert.Equal(PapyrusValueKind.Array, values["Empty"].Kind);
        Assert.Empty(values["Empty"].Elements!);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ArrayPropertiesReachTheHostBeforeOnInit(HostKind kind)
    {
        var gate = QuestStartupBindingTests.Gate();
        var host = Track(TestHosts.Create(kind, gate, new ScriptSpec("QuestScript", Source), TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"),
            TestHosts.Stub("ObjectReference", "Form")));
        var result = new QuestRuntime(gate).StartNewGame(new[] { Arrays() }, host);
        Assert.True(result.Applied, string.Join("; ", result.Reasons));
        var instance = Assert.Single(host.Instances);
        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
        Assert.Equal(2, instance.Properties["Counts"].Elements!.Count);
        Assert.Equal(2, instance.Properties["Refs"].Elements!.Count);
    }

    [Fact]
    public void StructArraysAndArraysWithoutDecodedElementsStillRefuseTheQuest()
    {
        var bare = new QuestStartupProperty("QuestScript", "Items", 13, 1,
            new QuestStartupValue(null, null, null, null, null, null, 2, null));
        var structs = new QuestStartupProperty("QuestScript", "Rows", 17, 1,
            new QuestStartupValue(null, null, null, null, null, null, 2, null));
        Assert.Contains("type 13", QuestStartupBinding.Prepare(With(bare), out _), StringComparison.Ordinal);
        Assert.Contains("type 17", QuestStartupBinding.Prepare(With(structs), out _), StringComparison.Ordinal);
    }

    [Fact]
    public void AnObjectElementWithNoReferenceBindsAsNone()
    {
        Assert.Null(QuestStartupBinding.Prepare(With(Array("Links", 11, Scalar(key: "000123:QuestProbe.esp"), Scalar(key: null))), out var scripts));
        var elements = scripts["QuestScript"]["Links"].Elements!;
        Assert.Equal(PapyrusValueKind.Object, elements[0].Kind);
        Assert.Equal(PapyrusValueKind.None, elements[1].Kind);
    }

    [Fact]
    public void AnObjectElementWithABlankReferenceIsRefusedNotDefaulted()
    {
        Assert.Equal("form:000800:QuestProbe.esp# Links: Array: element 0 Object: an object property carried a blank reference",
            QuestStartupBinding.Prepare(With(Array("Links", 11, Scalar(key: " "))), out _));
    }

    [Fact]
    public void AnArrayOfAliasBoundObjectsBindsToTypedAliasHandlesNotNone()
    {
        Assert.Null(QuestStartupBinding.Prepare(With(Array("Links", 11, Scalar(key: "000123:QuestProbe.esp", alias: 3), Scalar(key: "000123:QuestProbe.esp", alias: 0))), out var scripts));
        var elements = scripts["QuestScript"]["Links"].Elements!;
        Assert.Equal(2, elements.Count);
        Assert.Equal(PapyrusOwnerId.ForQuestAlias("000123:QuestProbe.esp", 3).Key, Assert.IsType<EngineObjectReference>(elements[0].Reference).Identity);
        Assert.Equal(PapyrusOwnerId.ForQuestAlias("000123:QuestProbe.esp", 0).Key, Assert.IsType<EngineObjectReference>(elements[1].Reference).Identity);
    }
}

public sealed class QuestStartupCacheTests
{
    private static readonly ScriptSourceCandidate[] Scripts = CacheFixture.Candidates(TestHosts.Stub("QuestScript"));

    private static ScriptCacheBuildResult Build(IScriptCacheStore store, IReadOnlyList<QuestStartupInput>? inputs = null) =>
        CacheFixture.Build(store, Scripts, inputs);

    private static QuestStartupInput Input()
    {
        var value = new QuestStartupValue(17, null, null, null, null, null, null, null);
        var property = new QuestStartupProperty("QuestScript", "Count", 3, 1, value);
        var zero = new QuestStartupProperty("QuestScript", "SignedZero", 4, 1,
            new QuestStartupValue(null, unchecked((int)0x80000000), null, null, null, null, null, null));
        var text = new QuestStartupProperty("QuestScript", "Text", 2, 1,
            new QuestStartupValue(null, null, null, "a\0text", null, null, null, null));
        var link = new QuestStartupProperty("QuestScript", "Link", 1, 1,
            new QuestStartupValue(null, null, null, null, 0x123, -1, null, "000123:QuestProbe.esp"));
        var alias = new QuestStartupProperty("AliasScript", "AliasLink", 1, 1,
            link.Value with { Alias = 3, ObjectKey = null }, 3);
        return new QuestStartupInput("000800:QuestProbe.esp", true, new[] { "QuestScript" }, 1, 1,
            "QuestProbe.esp", new[] { "synthetic decode refusal" },
            new QuestStartupMetadata(new[] { property, zero, text, link }, "FragmentScript",
                new[] { property with { Script = "FragmentScript" } },
                new[] { new QuestStartupFragment(20, 2, "FragmentScript", "Fragment_2") }, new[] { 3 },
                new[] { new QuestStartupAliasScript(3, "AliasScript") }, new[] { alias }));
    }

    [Fact]
    public void NonemptyStartupMetadataRoundTripsWithTheScriptSnapshot()
    {
        using var cache = new TempCache();
        var input = Input();
        var built = Build(cache.Store, new[] { input });
        using var session = GameSessionLoader.Load(cache.Store);
        var loaded = Assert.Single(session.QuestStartup);
        Assert.Equal(new QuestStartupDatabase(1, new[] { input }).ToJson(),
            new QuestStartupDatabase(1, new[] { loaded }).ToJson());
        Assert.Equal(1, built.Manifest.QuestStartupCount);
        Assert.Equal(ScriptCacheBuilder.Fingerprint(cache.Store.Files[ScriptCacheLayout.QuestStartupEntry]),
            built.Manifest.QuestStartupSha256);
        Assert.Equal(unchecked((int)0x80000000), loaded.Metadata!.ScriptProperties[1].Value.RealBits);
        Assert.Equal(3, loaded.Metadata.AliasProperties[0].Alias);
    }

    [Fact]
    public void StandaloneQuestStartupBytesAreTheBytesTheScriptCacheManifestHashes()
    {
        using var cache = new TempCache();
        var inputs = new[] { Input() };
        var built = Build(cache.Store, inputs);
        var standalone = QuestStartupDatabase.ToBytes(inputs);
        Assert.Equal(cache.Store.Files[ScriptCacheLayout.QuestStartupEntry], standalone);
        Assert.Equal(built.Manifest.QuestStartupSha256, ScriptCacheBuilder.Fingerprint(standalone));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void IncompleteMetadataCannotBecomeAValidStartupSnapshot(int defect)
    {
        var input = Input();
        input = defect switch
        {
            0 => input with { Metadata = null },
            1 => input with { Fragments = 2 },
            2 => input with { Aliases = 2 },
            3 => input with { Metadata = input.Metadata! with { ScriptProperties = null! } },
            _ => input with { Metadata = input.Metadata! with
                { ScriptProperties = new[] { input.Metadata.ScriptProperties[0] with { Value = null! } } } },
        };
        Assert.Throws<InvalidOperationException>(() => QuestStartupDatabase.FromJson(
            new QuestStartupDatabase(1, new[] { input }).ToJson()));
    }

    [Fact]
    public void QuestOnlyChangesRebuildTheSnapshotWithoutReusingStaleStartupData()
    {
        using var cache = new TempCache();
        var first = Build(cache.Store, new[] { Input() });
        var second = Build(cache.Store, new[] { Input() with { Quest = "000900:QuestProbe.esp" } });
        Assert.Equal(1, second.ReusedCount);
        Assert.Equal(0, second.ConvertedCount);
        Assert.NotEqual(first.Manifest.QuestStartupSha256, second.Manifest.QuestStartupSha256);
        using var session = GameSessionLoader.Load(cache.Store);
        Assert.Equal("000900:QuestProbe.esp", Assert.Single(session.QuestStartup).Quest);
    }

    [Fact]
    public void AFailedRebuildLeavesTheCommittedQuestDataAndScriptsTogether()
    {
        using var cache = new TempCache();
        var first = Build(cache.Store, new[] { Input() });
        var before = cache.Store.Files.ToDictionary(pair => pair.Key, pair => pair.Value);
        cache.Store.Files[ScriptCacheLayout.PexRelativePath("QuestScript")] = Encoding.UTF8.GetBytes("partial");
        Assert.ThrowsAny<Exception>(() => Build(cache.Store, new[] { Input() with { Quest = "000900:QuestProbe.esp" } }));
        cache.Store.Files[ScriptCacheLayout.PexRelativePath("QuestScript")] = before[ScriptCacheLayout.PexRelativePath("QuestScript")];
        Assert.Equal(first.Manifest.QuestStartupSha256, ScriptCacheBuilder.Load(cache.Store)!.QuestStartupSha256);
        using var loaded = GameSessionLoader.Load(cache.Store);
        Assert.Equal(Input().Quest, Assert.Single(loaded.QuestStartup).Quest);
        Assert.True(loaded.Host.HasScript("QuestScript"));
    }

    [Fact]
    public void EveryCacheHasAnExplicitQuestStartupPayloadEvenWhenEmpty()
    {
        using var cache = new TempCache();
        Build(cache.Store);
        Assert.True(cache.Store.Files.ContainsKey(ScriptCacheLayout.QuestStartupEntry));
        Assert.True(cache.Store.Files.ContainsKey(ScriptCacheLayout.QuestStartupBinaryEntry));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadingRefusesAnUnversionedOrChangedQuestStartupPayload(bool missing)
    {
        using var cache = new TempCache();
        Build(cache.Store);
        cache.Store.Files.Remove(ScriptCacheLayout.QuestStartupBinaryEntry);
        if (missing) cache.Store.Files.Remove(ScriptCacheLayout.QuestStartupEntry);
        else cache.Store.Files[ScriptCacheLayout.QuestStartupEntry] = Encoding.UTF8.GetBytes("{\"FormatVersion\":999,\"Inputs\":[]}");
        Assert.ThrowsAny<Exception>(() => GameSessionLoader.Load(cache.Store));
    }

    [Fact]
    public void ADamagedQuestStartupBinaryFallsBackToTheCheckedJson()
    {
        using var cache = new TempCache();
        Build(cache.Store, new[] { Input() });
        cache.Store.Files[ScriptCacheLayout.QuestStartupBinaryEntry] = new byte[] { 1, 2, 3 };
        using var session = GameSessionLoader.Load(cache.Store);
        Assert.Equal(Input().Quest, Assert.Single(session.QuestStartup).Quest);
    }
}

public sealed class QuestStartupOwnershipTests : HostFixture
{
    private const string Healthy = "Scriptname QuestScript\nFunction OnInit()\nEndFunction\n";

    private static EvidenceGate Gate(bool ordering) =>
        TestHosts.Gate((QuestRuntime.StartupOrderingKey, ordering ? "ENGINE_POLICY" : "UNPROVEN"));

    private (QuestRuntime Runtime, IScriptHost Host) Setup(HostKind kind, bool ordering = true, bool failing = false)
    {
        var gate = Gate(ordering);
        var host = Track(TestHosts.Create(kind, gate, new ScriptSpec("QuestScript",
            failing ? TestHosts.FailingOnInitSource("QuestScript") : Healthy)));
        if (failing)
        {
            TestHosts.RegisterBoom(host, "QuestScript");
        }
        return (new QuestRuntime(gate), host);
    }

    private static QuestStartupInput Input() => new("000800:QuestProbe.esp", true, new[] { "QuestScript" }, 0, 0);

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void StartupInitializesTheAttachedQuestInstance(HostKind kind)
    {
        var (runtime, host) = Setup(kind);
        Assert.True(runtime.StartNewGame(new[] { Input() }, host).Applied);
        Assert.Equal(ScriptLifecycle.Ready, Assert.Single(host.Instances).Lifecycle);
        Assert.Same(host.Instances[0], Assert.Single(runtime.InstancesFor(Input().Quest)));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void FailedInitializationDoesNotReportAStartedQuestOrRetrySuccess(HostKind kind)
    {
        var (runtime, host) = Setup(kind, failing: true);
        var first = runtime.StartNewGame(new[] { Input() }, host);
        Assert.False(first.Applied);
        Assert.Equal(0, first.Started);
        Assert.Equal(1, first.AttachedScripts);
        Assert.Equal(0, runtime.StartedQuests);
        Assert.Empty(host.Instances);
        Assert.False(runtime.StartNewGame(new[] { Input() }, host).Applied);
        Assert.Empty(host.Instances);
    }

    [Fact]
    public void ARolledBackDirectAttachmentLeavesNoInstanceForASaveToCapture()
    {
        var (runtime, host) = Setup(HostKind.Radicle, failing: true);

        Assert.False(runtime.StartNewGame(new[] { Input() }, host).Applied);

        Assert.Empty(host.Instances);
        Assert.Empty(PapyrusStateSave.Sections(host));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void RepeatingStartupDoesNotAttachAnotherInstanceOrRecountStarts(HostKind kind)
    {
        var (runtime, host) = Setup(kind);
        runtime.StartNewGame(new[] { Input() }, host);
        var second = runtime.StartNewGame(new[] { Input() }, host);
        Assert.True(second.Applied);
        Assert.Equal(0, second.Started);
        Assert.Equal(0, second.AttachedScripts);
        Assert.Single(host.Instances);
        Assert.Equal(1, runtime.StartedQuests);
        Assert.Equal(1, runtime.AttachedScripts);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DuplicateQuestInputsBlockBeforeAnyAttachment(HostKind kind)
    {
        var (runtime, host) = Setup(kind);
        var result = runtime.StartNewGame(new[] { Input(), Input() }, host);
        Assert.False(result.Applied);
        Assert.Empty(host.Instances);
        Assert.Equal(0, runtime.StartedQuests);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void InitializationFailureRollsBackOnlyTheFailingQuests(HostKind kind)
    {
        var (runtime, host) = Setup(kind, failing: true);
        var result = runtime.StartNewGame(new[]
        {
            new QuestStartupInput("000600:QuestProbe.esp", false, Array.Empty<string>(), 0, 0),
            new QuestStartupInput("000700:QuestProbe.esp", true, Array.Empty<string>(), 0, 0),
            Input(),
            new QuestStartupInput("000900:QuestProbe.esp", true, new[] { "QuestScript" }, 0, 0),
        }, host);
        Assert.True(result.Applied);
        Assert.Equal(1, result.Started);
        Assert.Equal(2, result.AttachedScripts);
        Assert.Equal(new[] { "000700:QuestProbe.esp" }, runtime.Started);
        Assert.Equal(1, runtime.StartedQuests);
        Assert.Empty(runtime.InstancesFor("000700:QuestProbe.esp"));
        Assert.Empty(runtime.InstancesFor("000800:QuestProbe.esp"));
        Assert.Empty(runtime.InstancesFor("000900:QuestProbe.esp"));
        Assert.Empty(host.Instances);
        Assert.Equal(0, runtime.AttachedScripts);
        Assert.Equal(2, runtime.BlockedQuests);
        Assert.Equal(new[] { "000800:QuestProbe.esp", "000900:QuestProbe.esp" }, result.Blocked.Select(outcome => outcome.Quest));
    }

    public static IEnumerable<object[]> PreAttachmentCases()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            foreach (var missingScript in new[] { false, true })
            {
                yield return new object[] { host[0], missingScript };
            }
        }
    }

    [Theory]
    [MemberData(nameof(PreAttachmentCases))]
    public void PreAttachmentFailureStillCountsMixedSkippedDecisions(HostKind kind, bool missingScript)
    {
        var (runtime, host) = Setup(kind);
        var blocked = missingScript ? Input() with { Scripts = new[] { "Missing" } }
            : Input() with { Unsupported = new[] { "project-authored decode refusal" } };
        var result = runtime.StartNewGame(new[]
        {
            new QuestStartupInput("000600:QuestProbe.esp", false, Array.Empty<string>(), 0, 0), blocked,
        }, host);
        Assert.False(result.Applied);
        Assert.Empty(host.Instances);
        Assert.Equal(1, runtime.BlockedQuests);
    }
}

public sealed class QuestStartupRollbackTests : HostFixture
{
    private static readonly ScriptSpec[] Scripts =
    {
        TestHosts.Stub("Form"),
        TestHosts.Stub("QuestScript", null,
            "Int Property Count Auto",
            "Float Property SignedZero Auto",
            "Bool Property Flag Auto",
            "String Property Text Auto",
            "Form Property Link Auto",
            "Function OnInit()\nEndFunction",
            "Function OnProbe()\nEndFunction"),
        new("BrokenScript", TestHosts.FailingOnInitSource("BrokenScript")),
    };

    private GameSession Session(EvidenceGate gate, params QuestStartupInput[] startup)
    {
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, Scripts));
        TestHosts.RegisterBoom(host, "BrokenScript");
        return new GameSession(host, gate, startup);
    }

    private static QuestStartupInput DisabledInput(string quest) =>
        QuestStartupBindingTests.Input() with { Quest = quest, StartGameEnabled = false, Scripts = Array.Empty<string>() };

    [Fact]
    public void RetryingABlockedPlanReportsOneAttemptsCounters()
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = Session(gate, QuestStartupBindingTests.Input(), DisabledInput("000900:QuestProbe.esp"));
        session.Host.Overrides = new ScriptOverrideRegistry(gate);
        session.Host.Overrides.Register("QuestScript", "OnInit", 0,
            _ => OverrideResult.Refused("synthetic initialization failure"));

        Assert.False(session.StartNewGame().Applied);
        Assert.Equal(1, session.Quests.BlockedQuests);

        Assert.False(session.StartNewGame().Applied);
        Assert.Equal(1, session.Quests.BlockedQuests);
    }

    [Fact]
    public void AnOnInitThatFailsRollsBackOnlyThatQuest()
    {
        var gate = QuestStartupBindingTests.Gate();
        var first = QuestStartupBindingTests.Input() with { Quest = "000700:QuestProbe.esp" };
        var last = first with { Quest = "000900:QuestProbe.esp" };
        var bad = first with
        {
            Quest = "000800:QuestProbe.esp",
            Scripts = new[] { "BrokenScript" },
            Metadata = new QuestStartupMetadata(Array.Empty<QuestStartupProperty>(), "",
                Array.Empty<QuestStartupProperty>(), Array.Empty<QuestStartupFragment>(), Array.Empty<int>(),
                Array.Empty<QuestStartupAliasScript>(), Array.Empty<QuestStartupProperty>()),
        };
        var session = Session(gate, last, bad, first);

        var result = session.StartNewGame();

        Assert.True(result.Applied);
        Assert.Equal(2, result.Started);
        Assert.Equal(new[] { first.Quest, last.Quest }, session.Quests.Started);
        Assert.Empty(session.Quests.InstancesFor(bad.Quest));
        foreach (var quest in new[] { first.Quest, last.Quest })
        {
            var started = Assert.Single(session.Quests.InstancesFor(quest));
            Assert.Equal(ScriptLifecycle.Ready, started.Lifecycle);
            Assert.False(started.Detached);
            Assert.True(session.Host.RunEvent(started, "OnProbe").Completed);
        }
        Assert.Equal(2, session.Host.Instances.Count);
        Assert.DoesNotContain(session.Host.Instances, instance => instance.Lifecycle == ScriptLifecycle.Failed);
        Assert.Equal(2, session.Quests.AttachedScripts);
        Assert.Equal(1, session.Quests.BlockedQuests);
        var outcome = Assert.Single(result.Blocked);
        Assert.Equal(bad.Quest, outcome.Quest);
        Assert.StartsWith(bad.Quest + ": ", Assert.Single(result.Reasons), StringComparison.Ordinal);
        Assert.Same(result, session.StartupResult);
        Assert.Equal(2, session.Events.RegisteredOwners);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(bad.Quest));
    }

    [Theory]
    [InlineData(0, "synthetic unsupported entry")]
    [InlineData(1, "missing script Missing")]
    [InlineData(2, "unattached script Elsewhere")]
    public void OneBlockedQuestOfThreeLeavesTheOtherTwoStarted(int cause, string expected)
    {
        var gate = QuestStartupBindingTests.Gate();
        var template = QuestStartupBindingTests.Input();
        var first = template with { Quest = "000700:QuestProbe.esp" };
        var last = template with { Quest = "000900:QuestProbe.esp" };
        var properties = template.Metadata!.ScriptProperties.ToArray();
        properties[0] = properties[0] with { Script = "Elsewhere" };
        var blocked = cause switch
        {
            0 => template with { Unsupported = new[] { "synthetic unsupported entry" } },
            1 => template with { Scripts = new[] { "Missing" } },
            _ => template with { Metadata = template.Metadata with { ScriptProperties = properties } },
        };
        var session = Session(gate, last, blocked, first);

        var result = session.StartNewGame();

        Assert.True(result.Applied);
        Assert.Equal(2, result.Started);
        Assert.Equal(new[] { first.Quest, last.Quest }, session.Quests.Started);
        var outcome = Assert.Single(result.Blocked);
        Assert.Equal(blocked.Quest, outcome.Quest);
        Assert.Equal(QuestStartupState.Blocked, outcome.State);
        Assert.Contains(expected, outcome.Reason!, StringComparison.Ordinal);
        Assert.Equal(blocked.Quest + ": " + outcome.Reason, Assert.Single(result.Reasons));
        Assert.Equal(2, session.Host.Instances.Count);
        Assert.All(session.Host.Instances, instance =>
        {
            Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
            Assert.False(instance.Detached);
        });
        Assert.Equal(1, session.Quests.BlockedQuests);
        Assert.Equal(2, session.Quests.AttachedScripts);
        Assert.Same(result, session.StartupResult);
        Assert.Equal(2, session.Events.RegisteredOwners);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(blocked.Quest));
    }

    [Fact]
    public void AnUnsupportedQuestThatIsNotStartGameEnabledIsSkippedWithItsWarning()
    {
        var runtime = new QuestRuntime(QuestStartupBindingTests.Gate());
        var disabled = DisabledInput("000800:QuestProbe.esp") with { Unsupported = new[] { "project-authored decode refusal" } };

        var plan = runtime.Preflight(new[] { disabled });

        Assert.Equal(0, plan.Blocked);
        Assert.Empty(plan.Reasons);
        var outcome = Assert.Single(plan.Outcomes);
        Assert.Equal(QuestStartupState.Skipped, outcome.State);
        Assert.Contains("not start-game enabled", outcome.Reason!, StringComparison.Ordinal);
        Assert.Contains("project-authored decode refusal", outcome.Reason!, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnsupportedQuestThatIsStartGameEnabledStillBlocks()
    {
        var runtime = new QuestRuntime(QuestStartupBindingTests.Gate());
        var enabled = QuestStartupBindingTests.Input() with { Unsupported = new[] { "project-authored decode refusal" } };

        var plan = runtime.Preflight(new[] { enabled });

        Assert.Equal(1, plan.Blocked);
        Assert.Equal(QuestStartupState.Blocked, Assert.Single(plan.Outcomes).State);
        Assert.Contains("project-authored decode refusal", string.Join(" ", plan.Reasons), StringComparison.Ordinal);
    }
}

public sealed class QuestStartupStructTests : HostFixture
{
    private const string Source =
        "Scriptname QuestScript\n" +
        "Struct Config\n" +
        "  Int Speed = 1\n" +
        "  String Label = \"default\"\n" +
        "EndStruct\n" +
        "Config Property Cfg Auto\n" +
        "Function Report(Int bound) global native\n" +
        "Function OnInit()\n" +
        "  If Cfg == None\n" +
        "    Report(0)\n" +
        "  Else\n" +
        "    Report(1)\n" +
        "  EndIf\n" +
        "EndFunction\n";

    private const string ReadSource =
        "Scriptname QuestScript\n" +
        "Struct Config\n" +
        "  Int Speed = 1\n" +
        "  String Label = \"default\"\n" +
        "EndStruct\n" +
        "Config Property Cfg Auto\n" +
        "Function Report(Int bound) global native\n" +
        "Function OnInit()\n" +
        "  Report(Cfg.Speed)\n" +
        "EndFunction\n";

    private const string RowsSource =
        "Scriptname QuestScript\n" +
        "Struct Config\n" +
        "  Int Speed = 1\n" +
        "  String Label = \"default\"\n" +
        "EndStruct\n" +
        "Config[] Property Rows Auto\n" +
        "Function Report(Int bound) global native\n" +
        "Function OnInit()\n" +
        "  Rows[1].Speed = Rows[1].Speed + 3\n" +
        "  Report(Rows[1].Speed)\n" +
        "EndFunction\n";

    private static QuestStartupValue Scalar(int? integer = null, int? realBits = null, bool? flag = null, string? text = null,
        string? key = null, short alias = -1) => new(integer, realBits, flag, text, null, alias, null, key);

    private static QuestStartupMember Member(string name, byte type, QuestStartupValue value) => new(name, type, value);

    private static QuestStartupProperty Struct(string name, params QuestStartupMember[] members) =>
        new("QuestScript", name, 7, 1, new QuestStartupValue(null, null, null, null, null, null, (uint)members.Length, null,
            Structs: new[] { new QuestStartupStruct(members) }));

    private static QuestStartupInput With(params QuestStartupProperty[] properties)
    {
        var input = QuestStartupBindingTests.Input();
        return input with { Metadata = input.Metadata! with { ScriptProperties = properties } };
    }

    private static QuestStartupProperty Config() => Struct("Cfg",
        Member("Speed", 3, Scalar(7)),
        Member("Label", 2, Scalar(text: "go")),
        Member("Enabled", 5, Scalar(flag: true)),
        Member("Scale", 4, Scalar(realBits: BitConverter.SingleToInt32Bits(1.5f))));

    [Fact]
    public void AStructPropertyBindsItsMembersCaseInsensitively()
    {
        Assert.Null(QuestStartupBinding.Prepare(With(Config()), out var scripts));
        var cfg = scripts["QuestScript"]["Cfg"];
        Assert.Equal(PapyrusValueKind.Struct, cfg.Kind);
        Assert.Equal(7, cfg.Members!["speed"].Integer);
        Assert.Equal("go", cfg.Members["LABEL"].Text);
        Assert.True(cfg.Members["Enabled"].Flag);
        Assert.Equal(1.5, cfg.Members["Scale"].Real);
    }

    [Fact]
    public void AStructMemberWithNoObjectReferenceBindsAsNone()
    {
        Assert.Null(QuestStartupBinding.Prepare(With(Struct("Cfg", Member("Speed", 3, Scalar(7)), Member("Link", 1, Scalar(key: null)))), out var scripts));
        var cfg = scripts["QuestScript"]["Cfg"];
        Assert.Equal(7, cfg.Members!["Speed"].Integer);
        Assert.Equal(PapyrusValueKind.None, cfg.Members["Link"].Kind);
    }

    [Fact]
    public void ARadicleRefusedMemberRefusesTheWholeStructInsteadOfDefaulting()
    {
        var invalid = Prepare(Struct("Cfg", Member("Link", 1, Scalar(key: " "))));
        var empty = Prepare(Struct("Cfg"));
        Assert.Contains("Cfg", invalid, StringComparison.Ordinal);
        Assert.Contains("Cfg", empty, StringComparison.Ordinal);
    }

    [Fact]
    public void AMemberTypeGardenCannotShapeRefusesTheStruct()
    {
        Assert.Contains("Cfg", Prepare(Struct("Cfg", Member("Items", 13, Scalar()))), StringComparison.Ordinal);
    }

    [Fact]
    public void AStructRadicleDidNotDecodeStillRefusesTheQuest()
    {
        var bare = new QuestStartupProperty("QuestScript", "Cfg", 7, 1,
            new QuestStartupValue(null, null, null, null, null, null, 2, null));
        Assert.Contains("type 7", Prepare(bare), StringComparison.Ordinal);
    }

    [Fact]
    public void AStructArrayPropertyBindsEveryElementsMembers()
    {
        Assert.Null(QuestStartupBinding.Prepare(With(Rows()), out var scripts));
        var rows = scripts["QuestScript"]["Rows"];
        Assert.Equal(PapyrusValueKind.Array, rows.Kind);
        Assert.Equal(new long[] { 1, 2 }, rows.Elements!.Select(item => item.Members!["SPEED"].Integer).ToArray());
        Assert.Equal(new[] { "a", "b" }, rows.Elements!.Select(item => item.Members!["label"].Text).ToArray());
    }

    [Fact]
    public void AStructArrayElementRadicleRefusesRefusesTheWholeArray()
    {
        var invalid = new QuestStartupProperty("QuestScript", "Rows", 17, 1, new QuestStartupValue(null, null, null, null, null, null, 1, null,
            Structs: new[] { new QuestStartupStruct(new[] { Member("Link", 1, Scalar(key: " ")) }) }));
        Assert.Contains("Rows", Prepare(invalid), StringComparison.Ordinal);
    }

    private static QuestStartupProperty Rows() => new("QuestScript", "Rows", 17, 1, new QuestStartupValue(null, null, null, null, null, null, 2, null,
        Structs: new[]
        {
            new QuestStartupStruct(new[] { Member("Speed", 3, Scalar(1)), Member("Label", 2, Scalar(text: "a")) }),
            new QuestStartupStruct(new[] { Member("Speed", 3, Scalar(2)), Member("Label", 2, Scalar(text: "b")) }),
        }));

    [Fact]
    public void AStructArrayAttachesWithTheDeclaredElementTypeAndAScriptReadsAMember()
    {
        var gate = QuestStartupBindingTests.Gate();
        var pex = ConformanceScripts.Compile(new[] { ("QuestScript", RowsSource) }).Values;
        var host = (RadicleScriptHost)Track(new RadicleScriptHost(gate, pex));
        var seen = new List<long>();
        Assert.True(host.TryRegisterNative(new NativeId("QuestScript", "Report"), args => { seen.Add(args[0].Integer); return PapyrusValue.None; },
            NativeTargetKind.Static, "QuestScript"));
        var result = new QuestRuntime(gate).StartNewGame(new[] { With(Rows()) }, host);
        Assert.True(result.Applied, string.Join("; ", result.Reasons));
        Assert.Empty(host.PropertyRefusals);
        Assert.Equal(new long[] { 5 }, seen);
    }

    [Fact]
    public void TheAdapterGivesEachStructArrayElementTheDeclaredElementTypeName()
    {
        var adapter = new RadicleValueAdapter(new HostObjectTable());
        var element = PapyrusValue.FromStruct(new Dictionary<string, PapyrusValue> { ["Speed"] = PapyrusValue.FromInt(7) });
        var array = PapyrusValue.FromArray(new[] { element, element });
        var typed = Assert.IsAssignableFrom<IReadOnlyList<object?>>(adapter.ToRadicle(array, "QuestScript#Config[]"));
        Assert.All(typed, item => Assert.Equal("QuestScript#Config", Assert.IsType<Radicle.Interop.PapyrusStructValue>(item).TypeName));
        var untyped = Assert.IsAssignableFrom<IReadOnlyList<object?>>(adapter.ToRadicle(array, null));
        Assert.All(untyped, item => Assert.Equal("", Assert.IsType<Radicle.Interop.PapyrusStructValue>(item).TypeName));
    }

    [Fact]
    public void StructsSurviveTheStartupCacheJson()
    {
        var input = With(Config());
        var round = QuestStartupDatabase.FromJson(new QuestStartupDatabase(1, new[] { input }).ToJson());
        var members = round.Inputs[0].Metadata!.ScriptProperties[0].Value.Structs!.Single().Members;
        Assert.Equal(new[] { "Speed", "Label", "Enabled", "Scale" }, members.Select(member => member.Name));
        Assert.Equal(7, members[0].Value.Integer);
        Assert.Null(QuestStartupBinding.Prepare(round.Inputs[0], out _));
    }

    [Fact]
    public void ACacheStructWithANullMemberIsRejected()
    {
        var bad = new QuestStartupProperty("QuestScript", "Cfg", 7, 1, new QuestStartupValue(null, null, null, null, null, null, 1, null,
            Structs: new[] { new QuestStartupStruct(new QuestStartupMember[] { null! }) }));
        Assert.Throws<InvalidOperationException>(() =>
            new QuestStartupDatabase(1, new[] { With(bad) }).Validate());
    }

    [Fact]
    public void ARadicleCompiledScriptReadsAStructMember()
    {
        Assert.Equal(new long[] { 7 }, ReadSpeed(ConformanceScripts.Compile(new[] { ("QuestScript", ReadSource) }).Values));
    }

    [Fact]
    public void AStructValueOnANonStructPropertyIsRefusedAtAttach()
    {
        var gate = QuestStartupBindingTests.Gate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            new ScriptSpec("QuestScript", "Scriptname QuestScript\nInt Property Count Auto\nInt[] Property Counts Auto\nFunction Probe()\nEndFunction\n")));
        var value = PapyrusValue.FromStruct(new Dictionary<string, PapyrusValue> { ["Speed"] = PapyrusValue.FromInt(7) });
        host.Attach("QuestScript", new Dictionary<string, PapyrusValue> { ["Count"] = value, ["Counts"] = value, ["Missing"] = value });
        Assert.Equal(3, host.PropertyRefusals.Count);
        Assert.Contains("QuestScript.Count", host.PropertyRefusals[0], StringComparison.Ordinal);
        Assert.Contains("Int[]", host.PropertyRefusals[1], StringComparison.Ordinal);
        Assert.Contains("unknown", host.PropertyRefusals[2], StringComparison.Ordinal);
        Assert.Contains("property:", host.LastFailureSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void AStructPropertyWithCaseOnlyDuplicateMembersTakesTheLast()
    {
        var adapter = new RadicleValueAdapter(new HostObjectTable());
        var value = PapyrusValue.FromStruct(new Dictionary<string, PapyrusValue>
        {
            ["Speed"] = PapyrusValue.FromInt(1), ["speed"] = PapyrusValue.FromInt(2),
        });
        var carried = Assert.IsType<Radicle.Interop.PapyrusStructValue>(adapter.ToRadicle(value, "QuestScript#Config"));
        Assert.Equal(2, carried.Members["SPEED"]);
        Assert.Single(carried.Members);
    }

    private IReadOnlyList<long> ReadSpeed(IEnumerable<byte[]> pex)
    {
        var gate = QuestStartupBindingTests.Gate();
        var host = Track(new RadicleScriptHost(gate, pex));
        var seen = new List<long>();
        Assert.True(host.TryRegisterNative(new NativeId("QuestScript", "Report"), args => { seen.Add(args[0].Integer); return PapyrusValue.None; },
            NativeTargetKind.Static, "QuestScript"));
        var result = new QuestRuntime(gate).StartNewGame(new[] { With(Config()) }, host);
        Assert.True(result.Applied, string.Join("; ", result.Reasons));
        return seen;
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AStructPropertyBindsToTheScriptBeforeOnInit(HostKind kind)
    {
        var gate = QuestStartupBindingTests.Gate();
        var host = Track(TestHosts.Create(kind, gate, new ScriptSpec("QuestScript", Source), TestHosts.Stub("Form")));
        var seen = new List<long>();
        Assert.True(host.TryRegisterNative(new NativeId("QuestScript", "Report"), args => { seen.Add(args[0].Integer); return PapyrusValue.None; },
            NativeTargetKind.Static, "QuestScript"));
        var result = new QuestRuntime(gate).StartNewGame(new[] { With(Config()) }, host);
        Assert.True(result.Applied, string.Join("; ", result.Reasons));
        Assert.Equal(new long[] { 1 }, seen);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AScriptWithoutAStructPropertyValueSeesNone(HostKind kind)
    {
        var gate = QuestStartupBindingTests.Gate();
        var host = Track(TestHosts.Create(kind, gate, new ScriptSpec("QuestScript", Source), TestHosts.Stub("Form")));
        var seen = new List<long>();
        Assert.True(host.TryRegisterNative(new NativeId("QuestScript", "Report"), args => { seen.Add(args[0].Integer); return PapyrusValue.None; },
            NativeTargetKind.Static, "QuestScript"));
        var result = new QuestRuntime(gate).StartNewGame(new[] { With() }, host);
        Assert.True(result.Applied, string.Join("; ", result.Reasons));
        Assert.Equal(new long[] { 0 }, seen);
    }

    [Fact]
    public void TheAdapterGivesAStructItsDeclaredTypeName()
    {
        var adapter = new RadicleValueAdapter(new HostObjectTable());
        var value = PapyrusValue.FromStruct(new Dictionary<string, PapyrusValue> { ["Speed"] = PapyrusValue.FromInt(7) });
        var carried = Assert.IsType<Radicle.Interop.PapyrusStructValue>(adapter.ToRadicle(value, "QuestScript#Config"));
        Assert.Equal("QuestScript#Config", carried.TypeName);
        Assert.Equal(7, carried.Members["speed"]);
    }

    private static string Prepare(QuestStartupProperty property) =>
        QuestStartupBinding.Prepare(With(property), out _) ?? throw new InvalidOperationException("the quest was not refused");
}

public sealed class QuestStateMachineEdgeTests
{
    private const string Quest = "000800:Quests.esp";

    private static EvidenceGate Gate(params string[] proven) =>
        TestHosts.Gate(proven.Select(key => (key, "ENGINE_POLICY")).ToArray());

    private static QuestStateMachine Open() =>
        new(Gate(QuestStateMachine.LifecycleKey, QuestRuntime.FragmentTimingKey));

    [Fact]
    public void SetActiveFlagsTheQuestWithoutStartingOrStoppingIt()
    {
        var machine = new QuestStateMachine(Gate(QuestStateMachine.LifecycleKey, QuestStateMachine.SetActiveKey));
        Assert.True(machine.Apply(Quest, QuestNative.SetActive, active: true));
        Assert.True(machine.IsActive(Quest));
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Quest));
        Assert.Equal(0, machine.StageChanges);

        Assert.True(machine.Apply(Quest, QuestNative.SetActive, active: false));
        Assert.False(machine.IsActive(Quest));
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Quest));
    }

    [Fact]
    public void TheActiveFlagOfAMiscellaneousQuestSurvivesEveryLifecycleNativeAndSetStage()
    {
        var machine = new QuestStateMachine(Gate(QuestStateMachine.LifecycleKey, QuestStateMachine.SetActiveKey, QuestRuntime.FragmentTimingKey))
        {
            StageRules = _ => new QuestStageRules(new HashSet<int> { 10 }, false, Miscellaneous: true),
        };
        Assert.True(machine.Apply(Quest, QuestNative.SetActive, active: true));
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.True(machine.Apply(Quest, QuestNative.Stop));
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.CompleteQuest));
        Assert.True(machine.Apply(Quest, QuestNative.Reset));
        Assert.True(machine.IsActive(Quest));
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Quest));
    }

    [Fact]
    public void CompletingAQuestClearsItsActiveFlag()
    {
        var machine = new QuestStateMachine(Gate(QuestStateMachine.LifecycleKey, QuestStateMachine.SetActiveKey));
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.SetActive, active: true));

        Assert.True(machine.Apply(Quest, QuestNative.CompleteQuest));

        Assert.False(machine.IsActive(Quest));
    }

    [Fact]
    public void TheActiveFlagRoundTripsThroughCaptureAndTheSaveSection()
    {
        var machine = new QuestStateMachine(Gate(QuestStateMachine.LifecycleKey, QuestStateMachine.SetActiveKey));
        Assert.True(machine.Apply(Quest, QuestNative.SetActive, active: true));
        var entry = Assert.Single(machine.Capture().Quests);
        Assert.True(entry.Active);
        Assert.Null(entry.State);

        var sections = QuestStateSave.Sections(machine);
        var fresh = new QuestStateMachine(Gate(QuestStateMachine.LifecycleKey));
        fresh.Restore(QuestStateSave.Read(sections));
        Assert.True(fresh.IsActive(Quest));
        Assert.Equal(QuestState.NotStarted, fresh.StateOf(Quest));
        Assert.Equal(sections[QuestStateSave.SectionName], QuestStateSave.Sections(fresh)[QuestStateSave.SectionName]);

        fresh.Restore(QuestStateSnapshot.Empty);
        Assert.False(fresh.IsActive(Quest));
    }

    [Fact]
    public void TheFirstShownObjectiveTracksOnlyTheFirstRunningQuestAndIsSaved()
    {
        const string other = "000999:Quests.esp";
        var machine = new QuestStateMachine(Gate(QuestStateMachine.LifecycleKey, QuestStateMachine.SetActiveKey));
        var announced = new List<string>();
        machine.QuestAnnounced += announced.Add;
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(other, QuestNative.Start));

        machine.SetObjectiveDisplayed(Quest, 10);
        machine.SetObjectiveDisplayed(other, 10);
        machine.SetObjectiveDisplayed(Quest, 20);

        Assert.True(machine.IsActive(Quest));
        Assert.False(machine.IsActive(other));
        Assert.Equal([Quest, other], announced);

        var restored = new QuestStateMachine(Gate(QuestStateMachine.LifecycleKey, QuestStateMachine.SetActiveKey));
        restored.QuestAnnounced += announced.Add;
        restored.Restore(QuestStateSave.Read(QuestStateSave.Sections(machine)));
        restored.SetObjectiveDisplayed(other, 20);

        Assert.Equal(2, announced.Count);
        Assert.False(restored.IsActive(other));
    }

    [Fact]
    public void AMiscellaneousQuestIsNeverAnnouncedAndItsClosedObjectiveDoesNotHoldTracking()
    {
        const string other = "000999:Quests.esp";
        var machine = new QuestStateMachine(Gate(QuestStateMachine.LifecycleKey, QuestStateMachine.SetActiveKey)) { IsMiscellaneous = quest => quest == Quest };
        var announced = new List<string>();
        machine.QuestAnnounced += announced.Add;
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(other, QuestNative.Start));

        machine.SetObjectiveDisplayed(Quest, 10);
        machine.SetObjectiveCompleted(Quest, 10);
        machine.SetObjectiveDisplayed(other, 10);

        Assert.True(machine.IsActive(Quest));
        Assert.True(machine.IsActive(other));
        Assert.Equal([other], announced);
    }

    [Fact]
    public void ASaveWrittenBeforeTheActiveFlagRestoresInactive()
    {
        var old = "{\"version\":1,\"quests\":[{\"quest\":\"" + Quest + "\",\"state\":\"Running\",\"stage\":10,\"done\":[10]}]}";
        var machine = new QuestStateMachine(Gate(QuestStateMachine.LifecycleKey));
        machine.Restore(QuestStateSave.Deserialize(old));
        Assert.Equal(QuestState.Running, machine.StateOf(Quest));
        Assert.False(machine.IsActive(Quest));
        Assert.Throws<FormatException>(() => QuestStateSave.Deserialize(old.Replace("\"done\"", "\"active\":1,\"done\"")));
    }

    [Fact]
    public void AnUnprovenTimingKeyStillAppliesSetStageAndCountsOneStop()
    {
        var gate = Gate(QuestStateMachine.LifecycleKey);
        var machine = new QuestStateMachine(gate);
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 30));
        Assert.Equal(30, machine.StageOf(Quest));
        Assert.Equal(1, gate.StopCount);
        Assert.Equal(1, gate.Stops[QuestRuntime.FragmentTimingKey]);
    }

    [Fact]
    public void AnUnprovenLifecycleKeyStillStartsTheQuestAndCountsOneStop()
    {
        var gate = Gate(QuestRuntime.FragmentTimingKey);
        var machine = new QuestStateMachine(gate);
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.Equal(QuestState.Running, machine.StateOf(Quest));
        Assert.Equal(1, gate.Stops[QuestStateMachine.LifecycleKey]);
    }

    [Fact]
    public void StartIsRefusedWhileRunningAndAfterCompletion()
    {
        var machine = Open();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.False(machine.Apply(Quest, QuestNative.Start));
        Assert.Equal(QuestState.Running, machine.StateOf(Quest));
        Assert.True(machine.Apply(Quest, QuestNative.CompleteQuest));
        Assert.False(machine.Apply(Quest, QuestNative.Start));
        Assert.Equal(QuestState.Running, machine.StateOf(Quest));
        Assert.True(machine.IsCompleted(Quest));
    }

    [Fact]
    public void StopAndCompleteAreRefusedFromStopped()
    {
        var machine = Open();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.Stop));
        Assert.False(machine.Apply(Quest, QuestNative.Stop));
        Assert.False(machine.Apply(Quest, QuestNative.CompleteQuest));
        Assert.Equal(QuestState.Stopped, machine.StateOf(Quest));
    }

    [Fact]
    public void ResetClearsStageAndDoneSetAndMovesTheRevision()
    {
        var machine = Open();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 20));
        Assert.Equal(2, machine.StageChanges);

        Assert.True(machine.Apply(Quest, QuestNative.Reset));

        Assert.Equal(3, machine.StageChanges);
        Assert.Equal(0, machine.StageOf(Quest));
        Assert.False(machine.StageDone(Quest, 10));
        Assert.False(machine.StageDone(Quest, 20));
        var entry = Assert.Single(machine.Capture().Quests);
        Assert.Equal(QuestState.NotStarted, entry.State);
        Assert.Null(entry.Stage);
        Assert.Empty(entry.Done);
    }

    [Fact]
    public void SetStageKeepsEveryStageEverReachedInTheDoneSet()
    {
        var machine = Open();
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 40));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Equal(40, machine.StageOf(Quest));
        Assert.True(machine.StageDone(Quest, 40));
        Assert.True(machine.StageDone(Quest, 10));
        Assert.False(machine.StageDone(Quest, 20));
        Assert.True(machine.IsKnown(Quest));
        Assert.Equal(new[] { 10, 40 }, machine.Capture().Quests.Single().Done);
    }

    [Fact]
    public void ASecondSetStageOfTheSameStageStillMovesTheRevision()
    {
        var machine = Open();
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Equal(2, machine.StageChanges);
    }
}

public sealed class QuestStageStateTests : HostFixture
{
    private const string Quest = "000800:Quests.esp";
    private const string Other = "000801:Quests.esp";

    private static EvidenceGate Gate() => TestHosts.Gate(
        new[] { QuestStateMachine.LifecycleKey, QuestRuntime.FragmentTimingKey }.Select(key => (key, "ENGINE_POLICY")).ToArray());

    private static QuestStartupFragment Fragment(int stage, int entry, string function) => new((ushort)stage, entry, "QF_Probe", function);
    [Fact]
    public void SetStageQueuesItsFragmentsInLogEntryOrderOnce()
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(10, 1, "Second"), Fragment(20, 0, "Other"), Fragment(10, 0, "First") });
        Assert.Empty(machine.TakeQueuedFragments());
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Equal(new[] { "First", "Second" }, machine.TakeQueuedFragments().Select(fragment => fragment.Function));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Empty(machine.TakeQueuedFragments());
        Assert.True(machine.Apply(Other, QuestNative.SetStage, 10));
        Assert.Empty(machine.TakeQueuedFragments());
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 20));
        var queued = Assert.Single(machine.TakeQueuedFragments());
        Assert.Equal((Quest, 20, 0, "Other"), (queued.Quest, queued.Stage, queued.LogEntry, queued.Function));
    }

    [Theory]
    [InlineData(1, true, false)]
    [InlineData(2, true, true)]
    [InlineData(3, true, false)]
    [InlineData(0, false, false)]
    public void ALogEntryFlagCompletesOrFailsAQuestThatKeepsRunning(int flags, bool completes, bool fails)
    {
        var machine = new QuestStateMachine(Gate());
        var completed = new List<string>();
        var failed = new List<string>();
        machine.QuestCompleted += completed.Add;
        machine.QuestFailed += failed.Add;
        machine.LogEntrySelector = (_, stage) => stage == 100 ? new QuestLogPicks([new QuestLogPick(0, (byte)flags)]) : null;
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        machine.SetObjectiveDisplayed(Quest, 5);

        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 100));

        Assert.Equal((completes, fails), (machine.IsCompleted(Quest), machine.IsFailed(Quest)));
        Assert.Equal((completes && !fails ? 1 : 0, fails ? 1 : 0), (completed.Count, failed.Count));
        Assert.Equal(completes || fails ? 0 : 1, machine.ActiveObjectives().Count);
        Assert.Equal(QuestState.Running, machine.StateOf(Quest));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 110));

        var restored = new QuestStateMachine(Gate());
        restored.Restore(QuestStateSave.Deserialize(QuestStateSave.Serialize(machine.Capture())));
        Assert.Equal((QuestState.Running, completes, fails), (restored.StateOf(Quest), restored.IsCompleted(Quest), restored.IsFailed(Quest)));
        Assert.True(restored.Apply(Quest, QuestNative.Stop));
    }

    [Fact]
    public void EveryPassingLogEntryAppliesAndTheLastWithTextIsTheJournalEntry()
    {
        var logs = new[]
        {
            new QuestStoredLog(0, new QuestStoredText(null, new byte[] { 0x61 }), null),
            new QuestStoredLog(1, new QuestStoredText(null, new byte[] { 0x62 }), null),
            new QuestStoredLog(2, new QuestStoredText(null, Array.Empty<byte>()), null),
        };
        var structure = new QuestStoredStructure("Fallout4.esm", true, true, true,
            new[] { new QuestStoredStage(10, 0, 0, logs) }, Array.Empty<QuestStoredObjective>(),
            Array.Empty<QuestStoredAlias>(), Array.Empty<QuestStoredConditionList>(), Array.Empty<QuestStoredUnsupported>());
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(10, 0, "First"), Fragment(10, 1, "Second"), Fragment(10, 2, "Third") });
        machine.LogEntrySelector = (_, stage) => QuestLogEntries.Passing(structure, stage, _ => null);

        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));

        Assert.Equal(new[] { "First", "Second", "Third" }, machine.TakeQueuedFragments().Select(fragment => fragment.Function));
        Assert.True(machine.IsCompleted(Quest));
        Assert.False(machine.IsFailed(Quest));
        Assert.Equal(1, machine.JournalEntry(Quest, 10));
        var restored = new QuestStateMachine(Gate());
        restored.Restore(QuestStateSave.Deserialize(QuestStateSave.Serialize(machine.Capture())));
        Assert.Equal(1, restored.JournalEntry(Quest, 10));
        Assert.Null(restored.JournalEntry(Quest, 20));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStageRunsAgainOnlyOnAQuestThatAllowsRepeatsAndAnUnknownStageIsRefused(bool repeats)
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(10, 0, "First"), Fragment(30, 0, "Unknown") });
        machine.StageRules = _ => new QuestStageRules(new HashSet<int> { 10 }, repeats);
        var sets = 0;
        machine.StageSet += (_, _, _) => sets++;

        Assert.False(machine.Apply(Quest, QuestNative.SetStage, 30));
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Quest));
        Assert.False(machine.StageDone(Quest, 30));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Single(machine.TakeQueuedFragments());
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));

        Assert.Equal(repeats ? 1 : 0, machine.TakeQueuedFragments().Count);
        Assert.Equal(repeats ? 2 : 1, sets);
    }

    [Fact]
    public void ALogEntrySelectorQueuesOnlyTheChosenEntry()
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(0, 0, "Slice"), Fragment(0, 1, "House"), Fragment(0, 3, "Skip"), Fragment(10, 0, "Mirror") });
        machine.LogEntrySelector = (quest, stage) => stage == 0 ? 1 : 0;
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 0));
        Assert.Equal(new[] { "House" }, machine.TakeQueuedFragments().Select(fragment => fragment.Function));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Equal(new[] { "Mirror" }, machine.TakeQueuedFragments().Select(fragment => fragment.Function));
        machine.BindFragments(Other, new[] { Fragment(0, 0, "Gated") });
        machine.LogEntrySelector = (_, _) => -1;
        Assert.True(machine.Apply(Other, QuestNative.SetStage, 0));
        Assert.Empty(machine.TakeQueuedFragments());
    }

    [Fact]
    public void AnUnavailableLogEntrySelectionDoesNotSetTheStageOrQueueFragmentsAndCanBeRetried()
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(10, 0, "First"), Fragment(10, 1, "Second") });
        machine.LogEntrySelector = (_, _) => throw new InvalidOperationException("unavailable");
        Assert.Throws<InvalidOperationException>(() => machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Empty(machine.TakeQueuedFragments());
        machine.LogEntrySelector = (_, _) => 1;
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Equal(new[] { "Second" }, machine.TakeQueuedFragments().Select(fragment => fragment.Function));
    }

    [Fact]
    public void ARestartSelectsItsStageEntryAgainOnceTheScriptsAreReplaced()
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(10, 0, "First"), Fragment(10, 1, "Second") });
        machine.LogEntrySelector = (_, _) => 0;
        Assert.True(machine.StartWithStage(Quest, 10));
        Assert.True(machine.Apply(Quest, QuestNative.Stop));
        var replaced = false;
        machine.PrepareRestart = _ => replaced = true;
        var seen = new List<(QuestState State, bool Done, bool Replaced)>();
        machine.LogEntrySelector = (quest, stage) =>
        {
            seen.Add((machine.StateOf(quest), machine.StageDone(quest, stage), replaced));
            return replaced ? 1 : 0;
        };

        Assert.True(machine.StartWithStage(Quest, 10));

        Assert.Equal(new[] { (QuestState.Running, false, false), (QuestState.Running, false, true) }, seen);
        Assert.Equal(new[] { "Second" }, machine.TakeQueuedFragments().Select(fragment => fragment.Function));
        Assert.True(machine.StageDone(Quest, 10));
    }

    [Fact]
    public void AQueuedStageEntryIsSelectedAgainForReplacedScripts()
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(10, 0, "First"), Fragment(10, 1, "Second") });
        var entry = 0;
        machine.LogEntrySelector = (_, _) => entry;
        Assert.True(machine.StartWithStage(Quest, 10));
        entry = 1;

        machine.ReselectQueuedEntries(Quest);

        Assert.Equal(new[] { "Second" }, machine.TakeQueuedFragments().Select(fragment => fragment.Function));
        Assert.Equal(1, machine.ItemFor(Quest, 10, 0));
        Assert.Equal(0, machine.ItemFor(Quest, 10, 0));
    }

    [Fact]
    public void ARestartWhoseStageEntryFailsAfterTheProbeStopsTheQuestAgain()
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(10, 0, "First") });
        Assert.True(machine.StartWithStage(Quest, 10));
        Assert.True(machine.Apply(Quest, QuestNative.Stop));
        var stops = 0;
        machine.QuestStopped += _ => stops++;
        var selections = 0;
        machine.LogEntrySelector = (_, _) => ++selections == 1 ? 0 : throw new InvalidOperationException("unavailable");

        Assert.Throws<InvalidOperationException>(() => machine.StartWithStage(Quest, 10));

        Assert.Equal((2, 1), (selections, stops));
        Assert.Equal(QuestState.Stopped, machine.StateOf(Quest));
        Assert.True(machine.StageDone(Quest, 10));
        Assert.Empty(machine.TakeQueuedFragments());
    }

    [Fact]
    public void ReselectionSeesOnlyTheStagesSetEarlierInTheSameRun()
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(10, 0, "First"), Fragment(20, 0, "Second"), Fragment(20, 1, "Third") });
        var seen = new List<(bool Earlier, bool Own, int Current)>();
        machine.LogEntrySelector = (quest, stage) =>
        {
            if (stage == 10) return 0;
            seen.Add((machine.StageDone(quest, 10), machine.StageDone(quest, 20), machine.StageOf(quest)));
            return machine.StageDone(quest, 10) ? 1 : 0;
        };
        Assert.True(machine.StartWithStage(Quest, 10));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 20));

        machine.ReselectQueuedEntries(Quest);

        Assert.Equal(new[] { (true, false, 10), (true, false, 10) }, seen);
        Assert.Equal(new[] { "First", "Third" }, machine.TakeQueuedFragments().Select(fragment => fragment.Function));
        Assert.True(machine.StageDone(Quest, 20));
        Assert.Equal(20, machine.StageOf(Quest));
    }

    [Fact]
    public void LogEntryMarksHeldForAReplacementFollowTheReplacedSelection()
    {
        var machine = new QuestStateMachine(Gate());
        var selected = new QuestLogPick(0, 1, true);
        machine.LogEntrySelector = (_, _) => new QuestLogPicks([selected]);
        var (completions, failures) = (0, 0);
        machine.QuestCompleted += _ => completions++;
        machine.QuestFailed += _ => failures++;
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        machine.HoldLogEntries(Quest);
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.False(machine.IsCompleted(Quest));
        selected = new QuestLogPick(1, 2, true);

        machine.ReselectQueuedEntries(Quest);

        Assert.Equal((0, 1), (completions, failures));
        Assert.Equal((true, true), (machine.IsCompleted(Quest), machine.IsFailed(Quest)));
        Assert.Equal(1, machine.JournalEntry(Quest, 10));
    }

    [Fact]
    public void StoppingAQuestAppliesTheLogEntryMarksItStillHolds()
    {
        var machine = new QuestStateMachine(Gate());
        machine.LogEntrySelector = (_, _) => new QuestLogPicks([new QuestLogPick(0, 1)]);
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        machine.HoldLogEntries(Quest);
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.False(machine.IsCompleted(Quest));

        Assert.True(machine.Apply(Quest, QuestNative.Stop));

        Assert.True(machine.IsCompleted(Quest));
    }

    [Fact]
    public void ARepeatableStageSetTwiceBeforeTheReplacementKeepsBothRuns()
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(10, 0, "First") });
        machine.StageRules = _ => new QuestStageRules(new HashSet<int> { 10 }, true);
        machine.LogEntrySelector = (_, _) => 0;
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        machine.HoldLogEntries(Quest);
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));

        machine.ReselectQueuedEntries(Quest);

        Assert.Equal(new[] { "First", "First" }, machine.TakeQueuedFragments().Select(fragment => fragment.Function));
    }

    [Fact]
    public void AFailedSelectionOnAStageWithoutAFragmentIsRetriedByTheNextSetStage()
    {
        var machine = new QuestStateMachine(Gate());
        var sets = 0;
        machine.StageSet += (_, _, _) => sets++;
        machine.LogEntrySelector = (_, _) => throw new InvalidOperationException("unavailable");
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Null(machine.JournalEntry(Quest, 10));
        var restored = new QuestStateMachine(Gate());
        restored.Restore(QuestStateSave.Deserialize(QuestStateSave.Serialize(machine.Capture())));
        restored.StageSet += (_, _, _) => sets++;
        restored.LogEntrySelector = (_, _) => new QuestLogPicks([new QuestLogPick(0, 1, true)]);

        Assert.True(restored.Apply(Quest, QuestNative.SetStage, 10));

        Assert.True(restored.IsCompleted(Quest));
        Assert.Equal(0, restored.JournalEntry(Quest, 10));
        Assert.Equal(1, sets);
    }

    [Fact]
    public void ARefusedRestartKeepsTheFragmentQueuedWhileStopped()
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(10, 0, "First") });
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        var saved = machine.Capture();
        machine.Restore(new QuestStateSnapshot(
            saved.Quests.Select(entry => entry with { State = QuestState.Stopped }).ToArray(),
            saved.Queued));
        machine.PrepareRestart = _ => false;

        Assert.False(machine.Apply(Quest, QuestNative.Start));

        Assert.Equal(new[] { "First" }, machine.TakeQueuedFragments().Select(fragment => fragment.Function));
    }

    [Fact]
    public void TheSimulationReportsACompletedQuestStoppedOnlyOnceStopped()
    {
        var quests = new OpenCommonwealth.Simulation.Services.QuestSceneService();
        Assert.True(quests.StartQuest("q"));
        Assert.True(quests.CompleteQuest("q"));
        Assert.False(quests.IsQuestStopped("q"));
        Assert.True(quests.StopQuest("q"));
        Assert.True(quests.IsQuestStopped("q"));
    }

    [Fact]
    public void AStageWithoutFragmentsDoesNotRequireLogSelection()
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(10, 0, "First") });
        machine.LogEntrySelector = (_, _) => throw new InvalidOperationException("unexpected selection");
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 20));
        Assert.Empty(machine.TakeQueuedFragments());
    }

    [Fact]
    public void AResetOrARestoreDropsQueuedFragments()
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(Quest, new[] { Fragment(10, 0, "First") });
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.True(machine.Apply(Quest, QuestNative.Reset));
        Assert.Empty(machine.TakeQueuedFragments());
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Single(machine.TakeQueuedFragments());
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.Empty(machine.TakeQueuedFragments());
        Assert.True(machine.Apply(Quest, QuestNative.Reset));
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        machine.Restore(new QuestStateSnapshot(Array.Empty<QuestStateEntry>()));
        Assert.Empty(machine.TakeQueuedFragments());
    }

    [Fact]
    public void StageDoneRemembersEveryStageEverSet()
    {
        var machine = new QuestStateMachine(Gate());
        Assert.False(machine.StageDone(Quest, 10));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 20));
        Assert.Equal(20, machine.StageOf(Quest));
        Assert.True(machine.StageDone(Quest, 10));
        Assert.True(machine.StageDone(Quest, 20));
        Assert.False(machine.StageDone(Quest, 15));
        Assert.False(machine.StageDone(Other, 10));
        Assert.Equal(2, machine.StageChanges);
    }

    [Fact]
    public void ResetClearsTheStageAndTheDoneSet()
    {
        var machine = new QuestStateMachine(Gate());
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        var before = machine.StageChanges;
        Assert.True(machine.Apply(Quest, QuestNative.Reset));
        Assert.Equal(0, machine.StageOf(Quest));
        Assert.False(machine.StageDone(Quest, 10));
        Assert.Equal(before + 1, machine.StageChanges);
    }

    [Fact]
    public void IsKnownCoversOwnersAndStagedQuestsOnly()
    {
        var gate = Gate();
        var machine = new QuestStateMachine(gate);
        Assert.False(machine.IsKnown(Quest));
        machine.Bind(Track(TestHosts.Create(HostKind.Radicle, gate)), new[] { Quest });
        Assert.True(machine.IsKnown(Quest));
        Assert.False(machine.IsKnown(Other));
        Assert.True(machine.Apply(Other, QuestNative.SetStage, 5));
        Assert.True(machine.IsKnown(Other));
    }

    [Fact]
    public void ASessionOwnsAStageMachineAndBindsOnlyWhenAsked()
    {
        var gate = Gate();
        var session = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        Assert.False(session.QuestStages.IsKnown(Quest));
        Assert.Equal(0, gate.StopCount);
        session.BindQuestNatives(new[] { Quest });
        Assert.True(session.QuestStages.IsKnown(Quest));
        Assert.Equal(0, session.QuestStages.StageOf(Quest));
        Assert.Equal(0, session.QuestStages.StageChanges);
    }
}

public sealed class QuestStateSaveTests
{
    private const string Quest = "000800:Quests.esp";
    private const string Other = "000801:Quests.esp";
    private const string Third = "000802:Quests.esp";

    private static EvidenceGate Gate() => TestHosts.Gate(
        new[] { QuestStateMachine.LifecycleKey, QuestRuntime.FragmentTimingKey }.Select(key => (key, "ENGINE_POLICY")).ToArray());

    private static QuestStateMachine Played()
    {
        var machine = new QuestStateMachine(Gate());
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 20));
        Assert.True(machine.Apply(Other, QuestNative.Start));
        Assert.True(machine.Apply(Other, QuestNative.CompleteQuest));
        Assert.True(machine.Apply(Third, QuestNative.SetStage, 5));
        return machine;
    }

    private static string Doc(string quests, string version = "1") => "{\"version\":" + version + ",\"quests\":[" + quests + "]}";

    [Fact]
    public void AnEmptyMachineWritesNoSection()
    {
        Assert.Empty(QuestStateSave.Sections(new QuestStateMachine(Gate())));
        Assert.Empty(QuestStateSave.Sections(null));
    }

    [Fact]
    public void StatesStagesAndDoneSetsRoundTripThroughTheSection()
    {
        var sections = QuestStateSave.Sections(Played());
        var snapshot = QuestStateSave.Read(sections);
        var fresh = new QuestStateMachine(Gate());
        fresh.Restore(snapshot);

        Assert.Equal(QuestState.Running, fresh.StateOf(Quest));
        Assert.Equal(20, fresh.StageOf(Quest));
        Assert.True(fresh.StageDone(Quest, 10));
        Assert.True(fresh.StageDone(Quest, 20));
        Assert.False(fresh.StageDone(Quest, 15));
        Assert.Equal(QuestState.Running, fresh.StateOf(Other));
        Assert.True(fresh.IsCompleted(Other));
        Assert.Equal(QuestState.Running, fresh.StateOf(Third));
        Assert.Equal(5, fresh.StageOf(Third));
        Assert.True(fresh.StageDone(Third, 5));
        Assert.Equal(sections[QuestStateSave.SectionName], QuestStateSave.Sections(fresh)[QuestStateSave.SectionName]);
    }

    [Fact]
    public void TheSectionTextIsPinned()
    {
        var text = Encoding.UTF8.GetString(QuestStateSave.Sections(Played())[QuestStateSave.SectionName]);
        const string expected = "{\n  \"version\": 3,\n  \"quests\": [\n" +
            "    {\n      \"quest\": \"000800:Quests.esp\",\n      \"state\": \"Running\",\n      \"stage\": 20,\n      \"done\": [\n        10,\n        20\n      ]\n    },\n" +
            "    {\n      \"quest\": \"000801:Quests.esp\",\n      \"state\": \"Running\",\n      \"done\": [],\n      \"completed\": true\n    },\n" +
            "    {\n      \"quest\": \"000802:Quests.esp\",\n      \"state\": \"Running\",\n      \"stage\": 5,\n      \"done\": [\n        5\n      ]\n    }\n  ]\n}";
        Assert.Equal(expected, text);
    }

    [Fact]
    public void RestoreReplacesWhatWasThereWithoutTheGate()
    {
        var machine = Played();
        var snapshot = machine.Capture();
        var target = new QuestStateMachine(Gate());
        Assert.True(target.Apply("000899:Quests.esp", QuestNative.Start));
        var revision = target.StageChanges;

        target.Restore(snapshot);

        Assert.Equal(QuestState.NotStarted, target.StateOf("000899:Quests.esp"));
        Assert.Equal(QuestState.Running, target.StateOf(Quest));
        Assert.Equal(revision + 1, target.StageChanges);
    }

    [Fact]
    public void RestoringAnEmptySnapshotResetsTheMachineAndStillMovesTheRevision()
    {
        var machine = Played();
        var revision = machine.StageChanges;
        machine.Restore(QuestStateSnapshot.Empty);
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Quest));
        Assert.Equal(0, machine.StageOf(Quest));
        Assert.False(machine.StageDone(Quest, 10));
        Assert.Equal(revision + 1, machine.StageChanges);
    }

    [Fact]
    public void ARestoredRunningQuestKeepsObeyingTheLifecycleRules()
    {
        var machine = new QuestStateMachine(Gate());
        machine.Restore(QuestStateSave.Read(QuestStateSave.Sections(Played())));
        Assert.False(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.CompleteQuest));
        Assert.True(machine.IsCompleted(Quest));
        Assert.True(machine.Apply(Other, QuestNative.Stop));
        Assert.Equal(QuestState.Stopped, machine.StateOf(Other));
        Assert.True(machine.IsCompleted(Other));
        Assert.False(machine.Apply(Other, QuestNative.Stop));
    }

    [Fact]
    public void ASaveWithoutTheSectionReadsAsEmpty()
    {
        Assert.True(QuestStateSave.Read(new Dictionary<string, byte[]> { ["npc.actors.json"] = new byte[] { 1 } }).IsEmpty);
    }

    [Theory]
    [InlineData("{\"version\":1,\"quests\":[]")]
    [InlineData("[]")]
    [InlineData("{\"quests\":[]}")]
    [InlineData("{\"version\":0,\"quests\":[]}")]
    [InlineData("{\"version\":4,\"quests\":[]}")]
    [InlineData("{\"version\":\"1\",\"quests\":[]}")]
    [InlineData("{\"version\":1,\"version\":1,\"quests\":[]}")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":1,\"quests\":[]} x")]
    [InlineData("{\"version\":1,\"quests\":[]}{}")]
    [InlineData("{\"version\":1,\"quests\":[null]}")]
    public void ADocumentOutsideTheFormatIsRefused(string json)
    {
        Assert.Throws<FormatException>(() => QuestStateSave.Deserialize(json));
    }

    [Theory]
    [InlineData("{\"quest\":\"\",\"done\":[]}")]
    [InlineData("{\"done\":[]}")]
    [InlineData("{\"quest\":\"A\",\"state\":\"Paused\",\"done\":[]}")]
    [InlineData("{\"quest\":\"A\",\"state\":\"running\",\"done\":[]}")]
    [InlineData("{\"quest\":\"A\",\"state\":\"1\",\"done\":[]}")]
    [InlineData("{\"quest\":\"A\",\"state\":1,\"done\":[]}")]
    [InlineData("{\"quest\":\"A\",\"stage\":\"10\",\"done\":[]}")]
    [InlineData("{\"quest\":\"A\",\"stage\":1.5,\"done\":[]}")]
    [InlineData("{\"quest\":\"A\"}")]
    [InlineData("{\"quest\":\"A\",\"done\":[1,1]}")]
    [InlineData("{\"quest\":\"A\",\"done\":[\"1\"]}")]
    [InlineData("{\"quest\":\"A\",\"done\":[]},{\"quest\":\"A\",\"done\":[]}")]
    [InlineData("{\"quest\":\"A\",\"quest\":\"B\",\"done\":[]}")]
    [InlineData("{\"quest\":\"A\",\"done\":[],\"done\":[]}")]
    [InlineData("7")]
    [InlineData("null")]
    [InlineData("{\"quest\":\"A\",\"done\":[null]}")]
    [InlineData("{\"quest\":\"A\",\"stage\":3,\"done\":[]}")]
    [InlineData("{\"quest\":\"A\",\"stage\":3,\"done\":[4]}")]
    public void AnEntryOutsideTheFormatIsRefused(string quests)
    {
        Assert.Throws<FormatException>(() => QuestStateSave.Deserialize(Doc(quests)));
    }

    [Fact]
    public void UnknownFieldsAreIgnored()
    {
        var json = "{\"version\":1,\"extra\":{\"a\":1},\"quests\":[{\"quest\":\"A\",\"note\":[1],\"state\":\"Running\",\"stage\":3,\"done\":[3]}]}";
        var entry = Assert.Single(QuestStateSave.Deserialize(json).Quests);
        Assert.Equal("A", entry.Quest);
        Assert.Equal(QuestState.Running, entry.State);
        Assert.Equal(3, entry.Stage);
        Assert.Equal(new[] { 3 }, entry.Done);
    }

    [Fact]
    public void ADoneSetWithoutAStageIsAccepted()
    {
        var entry = Assert.Single(QuestStateSave.Deserialize(Doc("{\"quest\":\"A\",\"done\":[4]}")).Quests);
        Assert.Null(entry.Stage);
        Assert.Equal(new[] { 4 }, entry.Done);
    }

    [Fact]
    public void RestoreRefusesAStageOutsideItsDoneSetAndChangesNothing()
    {
        var machine = Played();
        var before = QuestStateSave.Sections(machine)[QuestStateSave.SectionName];
        var revision = machine.StageChanges;
        var bad = new QuestStateSnapshot(new[] { new QuestStateEntry("A", QuestState.Running, 3, new[] { 4 }) });

        Assert.Throws<FormatException>(() => machine.Restore(bad));

        Assert.Equal(before, QuestStateSave.Sections(machine)[QuestStateSave.SectionName]);
        Assert.Equal(revision, machine.StageChanges);
    }

    [Fact]
    public void ABoundMachineDropsAQuestThatIsNotAKnownOwnerAndRestoresTheRest()
    {
        var machine = Played();
        using var host = new RadicleScriptHost(Gate(), Array.Empty<byte[]>());
        machine.Bind(host, new[] { Quest, Other });
        var revision = machine.StageChanges;
        var snapshot = new QuestStateSnapshot(new[]
        {
            new QuestStateEntry(Quest, QuestState.Running, 40, new[] { 40 }),
            new QuestStateEntry("000999:Quests.esp", QuestState.Running, 7, new[] { 7 }),
        });

        Assert.Equal(1, machine.Restore(snapshot));

        Assert.Equal(QuestState.Running, machine.StateOf(Quest));
        Assert.Equal(40, machine.StageOf(Quest));
        Assert.True(machine.StageDone(Quest, 40));
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Other));
        Assert.Equal(QuestState.NotStarted, machine.StateOf("000999:Quests.esp"));
        Assert.Equal(0, machine.StageOf("000999:Quests.esp"));
        Assert.False(machine.StageDone("000999:Quests.esp", 7));
        Assert.Equal(revision + 1, machine.StageChanges);
    }

    [Fact]
    public void AnInvalidEntryIsStillRefusedBeforeAnyDropAndChangesNothing()
    {
        var machine = Played();
        using var host = new RadicleScriptHost(Gate(), Array.Empty<byte[]>());
        machine.Bind(host, new[] { Quest, Other });
        var before = QuestStateSave.Sections(machine)[QuestStateSave.SectionName];
        var revision = machine.StageChanges;
        var bad = new QuestStateSnapshot(new[]
        {
            new QuestStateEntry(Quest, QuestState.Running, null, Array.Empty<int>()),
            new QuestStateEntry("000999:Quests.esp", QuestState.Running, 3, new[] { 4 }),
        });

        Assert.Throws<FormatException>(() => machine.Restore(bad));

        Assert.Equal(before, QuestStateSave.Sections(machine)[QuestStateSave.SectionName]);
        Assert.Equal(revision, machine.StageChanges);
    }

    [Fact]
    public void AnUnboundMachineDropsNothing()
    {
        var machine = new QuestStateMachine(Gate());
        Assert.Equal(0, machine.Restore(machine.Capture()));
        Assert.Equal(0, machine.Restore(Played().Capture()));
        Assert.Equal(QuestState.Running, machine.StateOf(Quest));
        Assert.True(machine.IsCompleted(Other));
    }

    [Fact]
    public void ANegativeStageIsKeptBecauseApplyAcceptsAnyInteger()
    {
        var machine = new QuestStateMachine(Gate());
        machine.Restore(QuestStateSave.Deserialize(Doc("{\"quest\":\"A\",\"stage\":-3,\"done\":[-3]}")));
        Assert.Equal(-3, machine.StageOf("A"));
        Assert.True(machine.StageDone("A", -3));
    }
}

public sealed class StoreLiveStateTests
{
    static FormKey Key(uint id) => new("Fallout4.esm", id);

    static LiveSubject On(ConditionRunOn runOn = ConditionRunOn.Subject) => new((uint)runOn, null, 0, 0);

    static StoreLiveState Subjects(LiveStateStore store, IReadOnlyDictionary<FormKey, IReadOnlyList<FormKey>>? lists = null) =>
        new(store, who => who.RunOn == (uint)ConditionRunOn.Subject ? "self" : who.RunOn == (uint)ConditionRunOn.Target ? "other" : null, lists);

    static LiveStateStore With(ActorFacts facts)
    {
        var store = new LiveStateStore();
        store.PutActor("self", facts);
        return store;
    }

    sealed class Quests(Func<FormKey, QuestState> state, Func<FormKey, int> stage, Func<FormKey, int, bool> done) : IQuestState
    {
        public int Reads;

        public Func<FormKey, bool> Known = _ => true;

        public bool IsKnown(FormKey quest) => Known(quest);

        public QuestState StateOf(FormKey quest) { Reads++; return state(quest); }

        public int StageOf(FormKey quest) { Reads++; return stage(quest); }

        public bool StageDone(FormKey quest, int stage) { Reads++; return done(quest, stage); }
    }

    [Fact]
    public void Actor_facts_answer_from_the_actor_the_run_on_resolves_to()
    {
        var facts = new ActorFacts(Key(1), Key(2), new Dictionary<FormKey, int> { [Key(3)] = 2 }, new HashSet<FormKey> { Key(4) }, 7, true, Key(5));
        var store = With(facts);
        store.HourOfDay = 13;
        var state = Subjects(store);
        Assert.Equal(13, state.CurrentTime());
        Assert.True(state.IsDead(On()));
        Assert.Equal(7, state.Level(On()));
        Assert.True(state.IsId(On(), Key(1)));
        Assert.False(state.IsId(On(), Key(9)));
        Assert.True(state.IsRace(On(), Key(2)));
        Assert.True(state.InFaction(On(), Key(3)));
        Assert.False(state.InFaction(On(), Key(9)));
        Assert.Equal(2, state.FactionRank(On(), Key(3)));
        Assert.Equal(-1, state.FactionRank(On(), Key(9)));
        Assert.True(state.HasKeyword(On(), Key(4)));
        Assert.False(state.HasKeyword(On(), Key(9)));
        Assert.True(state.IsVoiceType(On(), Key(5)));
        Assert.False(state.IsVoiceType(On(), Key(9)));
    }

    [Fact]
    public void A_fact_the_store_does_not_hold_is_unknown_and_never_false()
    {
        var state = Subjects(With(new ActorFacts(null, null, null, null, null, null)));
        Assert.Null(state.CurrentTime());
        Assert.Null(state.IsDead(On()));
        Assert.Null(state.Level(On()));
        Assert.Null(state.IsId(On(), Key(1)));
        Assert.Null(state.IsRace(On(), Key(1)));
        Assert.Null(state.InFaction(On(), Key(1)));
        Assert.Null(state.FactionRank(On(), Key(1)));
        Assert.Null(state.HasKeyword(On(), Key(1)));
        Assert.Null(state.IsVoiceType(On(), Key(1)));
        Assert.Null(state.ActorValue(On(), Key(1)));
        Assert.Null(state.GlobalValue(Key(1)));
        Assert.Null(state.QuestStage(Key(1)));
        Assert.Null(state.QuestStageDone(Key(1), 10));
        Assert.Null(state.QuestRunning(Key(1)));
        Assert.Null(state.QuestCompleted(Key(1)));
    }

    [Theory]
    [InlineData(ConditionRunOn.Reference)]
    [InlineData(ConditionRunOn.CombatTarget)]
    [InlineData(ConditionRunOn.QuestAlias)]
    public void A_run_on_no_actor_stands_for_is_unknown(ConditionRunOn runOn)
    {
        var values = new Dictionary<FormKey, double?> { [Key(6)] = 5 };
        var state = Subjects(With(new ActorFacts(Key(1), Key(2), new Dictionary<FormKey, int> { [Key(3)] = 2 }, new HashSet<FormKey> { Key(4) }, 7, true, Key(5), values)));
        Assert.Null(state.IsDead(On(runOn)));
        Assert.Null(state.Level(On(runOn)));
        Assert.Null(state.IsId(On(runOn), Key(1)));
        Assert.Null(state.IsRace(On(runOn), Key(2)));
        Assert.Null(state.InFaction(On(runOn), Key(3)));
        Assert.Null(state.FactionRank(On(runOn), Key(3)));
        Assert.Null(state.HasKeyword(On(runOn), Key(4)));
        Assert.Null(state.IsVoiceType(On(runOn), Key(5)));
        Assert.Null(state.ActorValue(On(runOn), Key(6)));
    }

    [Fact]
    public void Two_actors_in_the_store_answer_separately()
    {
        var store = With(new ActorFacts(Key(1), null, null, null, 3, false));
        store.PutActor("other", new ActorFacts(Key(2), null, null, null, 40, true));
        var state = Subjects(store);
        Assert.Equal(3, state.Level(On(ConditionRunOn.Subject)));
        Assert.Equal(40, state.Level(On(ConditionRunOn.Target)));
        Assert.False(state.IsDead(On(ConditionRunOn.Subject)));
        Assert.True(state.IsDead(On(ConditionRunOn.Target)));
    }

    [Fact]
    public void A_form_list_matches_when_any_member_does_and_is_unknown_when_a_member_cannot_be_decided()
    {
        var list = Key(50);
        var lists = new Dictionary<FormKey, IReadOnlyList<FormKey>> { [list] = new[] { Key(8), Key(9) } };
        Assert.True(Subjects(With(new ActorFacts(Key(9), Key(9), null, null, null, null, Key(9))), lists).IsId(On(), list));
        Assert.False(Subjects(With(new ActorFacts(Key(1), Key(1), null, null, null, null, Key(1))), lists).IsRace(On(), list));
        Assert.Null(Subjects(With(new ActorFacts(Key(1), null, null, null, null, null)), lists).IsRace(On(), list));
        Assert.Null(Subjects(With(new ActorFacts(Key(1), null, null, null, null, null)), new Dictionary<FormKey, IReadOnlyList<FormKey>> { [list] = Array.Empty<FormKey>() }).IsId(On(), list));
    }

    [Fact]
    public void An_actor_value_comes_from_the_stored_values_only()
    {
        var values = new Dictionary<FormKey, double?> { [Key(6)] = 5, [Key(7)] = null };
        var state = Subjects(With(new ActorFacts(Key(1), null, null, null, null, null, null, values)));
        Assert.Equal(5, state.ActorValue(On(), Key(6)));
        Assert.Null(state.ActorValue(On(), Key(7)));
        Assert.Null(state.ActorValue(On(), Key(8)));
    }

    [Fact]
    public void A_runtime_global_wins_over_the_primed_record_value_and_an_unset_overlay_falls_back_to_it()
    {
        var store = new LiveStateStore();
        var reads = 0;
        store.PrimeGlobals(new[] { Key(5), Key(6) }, key => { reads++; return key == Key(5) ? 0.5 : null; });
        var state = Subjects(store);
        Assert.Equal(2, reads);
        Assert.Equal(0.5, state.GlobalValue(Key(5)));
        Assert.Null(state.GlobalValue(Key(6)));
        Assert.Null(state.GlobalValue(Key(8)));
        store.GlobalOverlay = key => key == Key(5) ? 3 : null;
        Assert.Equal(3, state.GlobalValue(Key(5)));
        Assert.Null(state.GlobalValue(Key(6)));
        Assert.Equal(2, reads);
    }

    [Fact]
    public void A_package_condition_can_run_on_a_quest_alias_a_reference_or_the_player()
    {
        var store = new LiveStateStore();
        store.PutActor("000001:Fallout4.esm", new ActorFacts(null, null, null, null, null, null, Sex: 0));
        store.PutActor("000002:Fallout4.esm", new ActorFacts(null, null, null, null, null, null, Sex: 1));
        store.PutActor(LiveStateStore.PlayerKey, new ActorFacts(null, null, null, null, null, null, Sex: 1));
        var state = new StoreLiveState(store, StoreLiveState.PackageSubjects("000001:Fallout4.esm",
            alias => alias == 2 ? "000002:Fallout4.esm" : alias == 3 ? "000014:Fallout4.esm" : null));
        int? Sex(ConditionRunOn runOn, FormKey? reference = null, int alias = -1) => state.SexOf(new LiveSubject((uint)runOn, reference, 0, alias));

        Assert.Equal(0, Sex(ConditionRunOn.Subject));
        Assert.Equal(1, Sex(ConditionRunOn.QuestAlias, alias: 2));
        Assert.Equal(1, Sex(ConditionRunOn.QuestAlias, alias: 3));
        Assert.Equal(1, Sex(ConditionRunOn.Reference, Key(2)));
        Assert.Equal(1, Sex(ConditionRunOn.Reference, Key(0x14)));
        Assert.Null(Sex(ConditionRunOn.QuestAlias, alias: 4));
        Assert.Null(Sex(ConditionRunOn.Target));
    }

    [Fact]
    public void A_keyword_condition_sees_what_scripts_added_and_removed_on_that_reference()
    {
        var keywords = new KeywordOverlay();
        var store = new LiveStateStore { Keywords = keywords };
        var own = new HashSet<FormKey> { Key(10) };
        store.PutActor("speaker", new ActorFacts(null, null, null, own, null, null, Ref: Key(1)));
        store.PutActor("bystander", new ActorFacts(null, null, null, own, null, null, Ref: Key(2)));
        keywords.Set(Key(1).ToString(), Key(10).ToString(), false);
        keywords.Set(Key(1).ToString(), Key(11).ToString(), true);
        keywords.Set(Key(0x14).ToString(), Key(11).ToString(), true);
        bool? Has(string actor, FormKey keyword) => new StoreLiveState(store, _ => actor).HasKeyword(On(), keyword);

        Assert.False(Has("speaker", Key(10)));
        Assert.True(Has("speaker", Key(11)));
        Assert.True(Has("bystander", Key(10)));
        Assert.False(Has("bystander", Key(11)));
        Assert.True(Has(LiveStateStore.PlayerKey, Key(11)));
        Assert.Null(Has(LiveStateStore.PlayerKey, Key(10)));
    }

    [Fact]
    public void A_faction_condition_sees_what_scripts_joined_and_left_on_that_reference()
    {
        var changes = new OpenCommonwealth.Services.Ui.Character.ActorFactions();
        var store = new LiveStateStore
        {
            FactionOverlay = (actor, faction) => changes.Changed(OpenCommonwealth.Services.Ui.Records.RecordKey.Format(actor), OpenCommonwealth.Services.Ui.Records.RecordKey.Format(faction)),
        };
        string Text(uint id) => OpenCommonwealth.Services.Ui.Records.RecordKey.Format(Key(id));
        var own = new Dictionary<FormKey, int> { [Key(10)] = 2 };
        store.PutActor("speaker", new ActorFacts(null, null, own, null, null, null, Ref: Key(1)));
        store.PutActor("bystander", new ActorFacts(null, null, own, null, null, null, Ref: Key(2)));
        store.PutActor("unread", new ActorFacts(null, null, null, null, null, null, Ref: Key(3)));
        changes.Leave(Key(1).ToString(), Key(10).ToString());
        changes.SetRank(Key(1).ToString(), Key(11).ToString(), 0);
        changes.SetRank(Text(3), Text(10), 4);
        (bool?, int?) Of(string actor, uint faction)
        {
            var live = new StoreLiveState(store, _ => actor);
            return (live.InFaction(On(), Key(faction)), live.FactionRank(On(), Key(faction)));
        }

        Assert.Equal((false, -1), Of("speaker", 10));
        Assert.Equal((true, 0), Of("speaker", 11));
        Assert.Equal((true, 2), Of("bystander", 10));
        Assert.Equal((false, -1), Of("bystander", 11));
        Assert.Equal((true, 4), Of("unread", 10));
        Assert.Equal((null, null), Of("unread", 11));
    }

    [Fact]
    public void SetGlobal_and_InvalidateGlobal_immediately_update_or_clear_primed_values_without_stale_cache()
    {
        var store = new LiveStateStore();
        store.PrimeGlobals(new[] { Key(5) }, _ => 1.0);
        var state = Subjects(store);

        Assert.Equal(1.0, state.GlobalValue(Key(5)));
        store.SetGlobal(Key(5), 4.25);
        Assert.Equal(4.25, state.GlobalValue(Key(5)));
        store.InvalidateGlobal(Key(5));
        Assert.Null(state.GlobalValue(Key(5)));
    }

    [Fact]
    public void Quest_facts_follow_the_bound_quest_source_and_stay_unknown_without_one()
    {
        var store = new LiveStateStore();
        var state = Subjects(store);
        var quests = new Quests(quest => quest == Key(6) ? QuestState.Running : QuestState.Completed, quest => quest == Key(6) ? 30 : 100, (quest, stage) => stage <= 30);
        Assert.Null(state.QuestRunning(Key(6)));
        store.Quests = quests;
        Assert.Equal(30, state.QuestStage(Key(6)));
        Assert.True(state.QuestStageDone(Key(6), 20));
        Assert.False(state.QuestStageDone(Key(6), 40));
        Assert.True(state.QuestRunning(Key(6)));
        Assert.False(state.QuestCompleted(Key(6)));
        Assert.False(state.QuestRunning(Key(7)));
        Assert.True(state.QuestCompleted(Key(7)));
        store.Quests = null;
        Assert.Null(state.QuestStage(Key(6)));
    }

    [Fact]
    public void A_known_only_state_answers_unknown_for_a_quest_the_source_does_not_know()
    {
        var store = new LiveStateStore { Quests = new Quests(_ => QuestState.NotStarted, _ => 0, (_, _) => false) { Known = quest => quest == Key(6) } };
        var state = new StoreLiveState(store, _ => null, knownQuestsOnly: true);
        Assert.Equal(0, state.QuestStage(Key(6)));
        Assert.False(state.QuestStageDone(Key(6), 10));
        Assert.False(state.QuestRunning(Key(6)));
        Assert.False(state.QuestCompleted(Key(6)));
        Assert.Null(state.QuestStage(Key(7)));
        Assert.Null(state.QuestStageDone(Key(7), 10));
        Assert.Null(state.QuestRunning(Key(7)));
        Assert.Null(state.QuestCompleted(Key(7)));
    }

    [Fact]
    public void Without_the_known_only_flag_an_unknown_quest_still_answers_the_source_default()
    {
        var store = new LiveStateStore { Quests = new Quests(_ => QuestState.NotStarted, _ => 0, (_, _) => false) { Known = _ => false } };
        var state = Subjects(store);
        Assert.Equal(0, state.QuestStage(Key(7)));
        Assert.False(state.QuestStageDone(Key(7), 10));
        Assert.False(state.QuestRunning(Key(7)));
    }

    [Fact]
    public void Dialogue_build_pin_reads_quest_state_from_the_snapshot_not_the_live_store_binding()
    {
        var quest = Key(7);
        var live = new Quests(_ => QuestState.NotStarted, _ => 0, (_, _) => false);
        var pinned = new Quests(_ => QuestState.Running, _ => 4, (_, _) => true);
        var store = new LiveStateStore { Quests = live };
        using (LiveStateStore.BeginBuild(pinned, null))
        {
            var built = Subjects(store);
            Assert.True(built.QuestRunning(quest));
            Assert.Equal(4, built.QuestStage(quest));
        }
        Assert.Equal(0, live.Reads);
        Assert.True(pinned.Reads > 0);
        Assert.False(Subjects(store).QuestRunning(quest));
    }

    [Fact]
    public void ClearQuestsIf_clears_only_the_binding_the_caller_owns()
    {
        var mine = new Quests(_ => QuestState.Running, _ => 1, (_, _) => true);
        var newer = new Quests(_ => QuestState.Running, _ => 2, (_, _) => true);
        var store = new LiveStateStore { Quests = newer };

        store.ClearQuestsIf(mine);
        Assert.Same(newer, store.Quests);
        store.ClearQuestsIf(null);
        Assert.Same(newer, store.Quests);
        store.ClearQuestsIf(newer);
        Assert.Null(store.Quests);
    }

    [Fact]
    public void Reset_drops_actors_primed_globals_and_the_hour_but_keeps_the_bound_sources()
    {
        var store = With(new ActorFacts(Key(1), null, null, null, 3, false));
        store.HourOfDay = 9;
        store.PrimeGlobals(new[] { Key(5) }, _ => 0.5);
        var quests = new Quests(_ => QuestState.Running, _ => 10, (_, _) => true);
        store.Quests = quests;
        store.GlobalOverlay = key => key == Key(7) ? 1 : null;

        store.Reset();

        var state = Subjects(store);
        Assert.Null(state.Level(On()));
        Assert.Null(state.CurrentTime());
        Assert.Null(state.GlobalValue(Key(5)));
        Assert.Equal(1, state.GlobalValue(Key(7)));
        Assert.True(state.QuestRunning(Key(1)));
    }

    [Fact]
    public void A_query_never_reads_a_source_it_was_not_asked_about()
    {
        var quests = new Quests(_ => QuestState.Running, _ => 10, (_, _) => true);
        var store = With(new ActorFacts(Key(1), null, null, null, 3, false));
        store.Quests = quests;
        var state = Subjects(store);
        state.Level(On());
        state.IsDead(On());
        state.GlobalValue(Key(5));
        Assert.Equal(0, quests.Reads);
        state.QuestStage(Key(1));
        Assert.Equal(1, quests.Reads);
    }

    [Fact]
    public void The_trace_is_silent_until_a_sink_is_set_and_then_names_each_answer()
    {
        var store = With(new ActorFacts(Key(1), null, null, null, 3, null));
        var state = Subjects(store);
        Assert.False(store.Trace.Enabled);
        Assert.Equal(3, state.Level(On()));

        var lines = new List<(string, string)>();
        store.Trace.Sink = (category, message) => lines.Add((category, message));
        Assert.Equal(3, state.Level(On()));
        Assert.Null(state.IsDead(On()));
        Assert.Null(state.GlobalValue(Key(5)));

        Assert.Equal(3, lines.Count);
        Assert.All(lines, line => Assert.Equal("Condition", line.Item1));
        Assert.Contains("Level", lines[0].Item2);
        Assert.EndsWith("-> 3", lines[0].Item2);
        Assert.Contains("IsDead", lines[1].Item2);
        Assert.EndsWith("-> unknown", lines[1].Item2);
        Assert.Contains("GlobalValue", lines[2].Item2);
    }

    [Fact]
    public void A_throwing_sink_does_not_change_the_answer_and_its_exception_is_kept()
    {
        var store = With(new ActorFacts(Key(1), null, null, null, 3, null));
        store.Trace.Sink = (_, _) => throw new InvalidOperationException("sink");
        Assert.Equal(3, Subjects(store).Level(On()));
        Assert.Equal("sink", store.Trace.SinkFailure!.Message);
    }

    sealed class Aliases(Func<FormKey, int, FormKey, FormKey?, bool?> answer) : IAliasState
    {
        public readonly List<(FormKey Quest, int Alias, FormKey Reference, FormKey? Base)> Asked = new();

        public bool? IsAliasRef(FormKey quest, int alias, FormKey reference, FormKey? baseForm)
        {
            Asked.Add((quest, alias, reference, baseForm));
            return answer(quest, alias, reference, baseForm);
        }
    }

    [Fact]
    public void Sex_comes_from_the_actor_facts_and_a_missing_sex_or_actor_is_unknown()
    {
        var state = Subjects(With(new ActorFacts(Key(1), null, null, null, null, null, Sex: 1)));
        Assert.Equal(1, state.SexOf(On()));
        Assert.Null(state.SexOf(On(ConditionRunOn.Target)));
        Assert.Null(Subjects(With(new ActorFacts(Key(1), null, null, null, null, null))).SexOf(On()));
    }

    [Fact]
    public void Item_count_asks_the_actors_inventory_and_an_actor_without_one_is_unknown()
    {
        var state = Subjects(With(new ActorFacts(Key(1), null, null, null, null, null, Items: item => item == Key(9) ? 3 : 0)));
        Assert.Equal(3, state.ItemCount(On(), Key(9)));
        Assert.Equal(0, state.ItemCount(On(), Key(8)));
        Assert.Null(state.ItemCount(On(ConditionRunOn.Target), Key(9)));
        Assert.Null(Subjects(With(new ActorFacts(Key(1), null, null, null, null, null))).ItemCount(On(), Key(9)));
    }

    [Fact]
    public void An_alias_ref_compares_the_quest_and_alias_with_the_subjects_reference_and_base()
    {
        var aliases = new Aliases((quest, alias, reference, _) => quest == Key(7) && alias == 3 && reference == Key(20));
        var store = With(new ActorFacts(Key(1), null, null, null, null, null, Ref: Key(20)));
        store.Aliases = aliases;
        var state = Subjects(store);

        Assert.True(state.IsAliasRef(On(), Key(7), 3));
        Assert.False(state.IsAliasRef(On(), Key(7), 4));
        Assert.Equal((Key(7), 3, Key(20), (FormKey?)Key(1)), aliases.Asked[0]);
    }

    [Fact]
    public void An_alias_ref_with_no_quest_reference_actor_or_alias_source_is_unknown_and_never_false()
    {
        var aliases = new Aliases((_, _, _, _) => true);
        var store = With(new ActorFacts(Key(1), null, null, null, null, null, Ref: Key(20)));
        store.Aliases = aliases;
        var state = Subjects(store);
        Assert.Null(state.IsAliasRef(On(), null, 3));
        Assert.Null(state.IsAliasRef(On(ConditionRunOn.Target), Key(7), 3));
        Assert.Empty(aliases.Asked);

        var noRef = With(new ActorFacts(Key(1), null, null, null, null, null));
        noRef.Aliases = aliases;
        Assert.Null(Subjects(noRef).IsAliasRef(On(), Key(7), 3));
        Assert.Null(Subjects(With(new ActorFacts(Key(1), null, null, null, null, null, Ref: Key(20)))).IsAliasRef(On(), Key(7), 3));
        Assert.Empty(aliases.Asked);
    }

    [Fact]
    public void An_alias_ref_for_a_row_that_names_no_quest_uses_the_quest_the_host_is_evaluating_for()
    {
        var aliases = new Aliases((quest, _, _, _) => quest == Key(7));
        var store = With(new ActorFacts(Key(1), null, null, null, null, null, Ref: Key(20)));
        store.Aliases = aliases;
        var state = new StoreLiveState(store, _ => "self", contextQuest: Key(7));
        Assert.True(state.IsAliasRef(On(), null, 3));
        Assert.False(state.IsAliasRef(On(), Key(8), 3));
        Assert.Null(new StoreLiveState(store, _ => "self").IsAliasRef(On(), null, 3));
    }

    [Fact]
    public void In_cell_compares_the_subjects_cell_and_is_unknown_when_cell_or_actor_is_missing()
    {
        var state = Subjects(With(new ActorFacts(Key(1), null, null, null, null, null, Cell: Key(0x50))));
        Assert.True(state.InCell(On(), Key(0x50)));
        Assert.False(state.InCell(On(), Key(0x51)));
        Assert.Null(state.InCell(On(ConditionRunOn.Target), Key(0x50)));
        Assert.Null(Subjects(With(new ActorFacts(Key(1), null, null, null, null, null))).InCell(On(), Key(0x50)));
    }

    [Fact]
    public void Same_sex_as_pc_compares_subject_and_player_sex_and_is_unknown_when_either_is_missing()
    {
        var store = With(new ActorFacts(Key(1), null, null, null, null, null, Sex: 1));
        store.PutActor(LiveStateStore.PlayerKey, new ActorFacts(Key(7), null, null, null, null, null, Sex: 1));
        var state = Subjects(store);
        Assert.True(state.SameSexAsPc(On()));
        Assert.Null(state.SameSexAsPc(On(ConditionRunOn.Target)));

        store.PutActor(LiveStateStore.PlayerKey, new ActorFacts(Key(7), null, null, null, null, null, Sex: 0));
        Assert.False(state.SameSexAsPc(On()));

        store.PutActor(LiveStateStore.PlayerKey, new ActorFacts(Key(7), null, null, null, null, null));
        Assert.Null(state.SameSexAsPc(On()));

        var missingSubjectSex = With(new ActorFacts(Key(1), null, null, null, null, null));
        missingSubjectSex.PutActor(LiveStateStore.PlayerKey, new ActorFacts(Key(7), null, null, null, null, null, Sex: 1));
        Assert.Null(Subjects(missingSubjectSex).SameSexAsPc(On()));
    }
}

public sealed class LiveQuestSceneServiceTests : HostFixture
{
    [Fact]
    public void QuestAndAliasesUseLiveStateInBothDirections()
    {
        const string quest = "000800:Quests.esp";
        var gate = TestHosts.Gate((QuestStateMachine.LifecycleKey, "ENGINE_POLICY"), (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));
        using var session = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        var aliases = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), _ => null);
        var service = new LiveQuestSceneService(() => session, () => null, () => aliases);
        Assert.True(session.QuestStages.Apply(quest, QuestNative.Start));
        Assert.True(service.IsQuestRunning(quest));
        Assert.True(service.SetQuestStage(quest, 20));
        Assert.Equal(20, session.QuestStages.StageOf(quest));
        Assert.True(session.QuestStages.Apply(quest, QuestNative.SetStage, 30));
        Assert.Equal(30, service.GetQuestStage(quest));
        Assert.True(service.SetObjectiveDisplayed(quest, 1, true));
        Assert.True(session.QuestStages.IsObjectiveDisplayed(quest, 1));
        Assert.True(service.ForceAliasToReference(quest, "2", "000014:Fallout4.esm"));
        Assert.Equal("000014:Fallout4.esm", aliases.Resolve(quest, 2));
        aliases.ForceRefTo(quest, 2, "000015:Fallout4.esm");
        Assert.Equal("000015:Fallout4.esm", service.ResolveAlias(quest, "2"));
        Assert.Null(service.ResolveAlias(quest, "unknown"));
        Assert.True(service.StopQuest(quest));
        Assert.Equal(QuestState.Stopped, session.QuestStages.StateOf(quest));
    }

    [Fact]
    public void ACompletedQuestIsStoppedOnlyOnceItNoLongerRuns()
    {
        const string quest = "000802:Quests.esp";
        var gate = TestHosts.Gate((QuestStateMachine.LifecycleKey, "ENGINE_POLICY"), (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));
        using var session = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        var service = new LiveQuestSceneService(() => session, () => null, () => null);
        Assert.True(service.IsQuestStopped(quest));
        Assert.True(session.QuestStages.Apply(quest, QuestNative.Start));
        Assert.True(service.CompleteQuest(quest));

        Assert.False(service.IsQuestStopped(quest));

        Assert.True(service.StopQuest(quest));
        Assert.True(service.IsQuestStopped(quest));
        Assert.True(service.IsQuestCompleted(quest));
    }

    [Fact]
    public void MissingOwnersFailSafely()
    {
        var service = new LiveQuestSceneService(() => null, () => null, () => null);
        Assert.False(service.StartQuest("quest"));
        Assert.False(service.SetQuestStage("quest", 10));
        Assert.False(service.StartScene("scene"));
        Assert.False(service.ForceAliasToReference("quest", "1", "ref"));
        Assert.Null(service.ResolveAlias("quest", "1"));
    }

    [Fact]
    public void ObjectiveMutationsRequireRunningQuestUnlessForced()
    {
        const string quest = "000801:Quests.esp";
        var gate = TestHosts.Gate((QuestStateMachine.LifecycleKey, "ENGINE_POLICY"), (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));
        using var session = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        var service = new LiveQuestSceneService(() => session, () => null, () => null);
        var changes = new List<QuestObjectiveChange>();
        session.QuestStages.ObjectiveChanged += change => changes.Add(change);

        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(quest));
        Assert.False(service.SetObjectiveDisplayed(quest, 10, true));
        Assert.False(service.SetObjectiveCompleted(quest, 10, true));
        Assert.False(service.SetObjectiveFailed(quest, 10, true));
        Assert.False(service.CompleteAllObjectives(quest));
        Assert.False(service.FailAllObjectives(quest));
        Assert.False(service.SetObjectiveDisplayed(quest, -1, true, force: true));
        Assert.False(session.QuestStages.IsObjectiveDisplayed(quest, 10));
        Assert.False(session.QuestStages.IsObjectiveCompleted(quest, 10));
        Assert.False(session.QuestStages.IsObjectiveFailed(quest, 10));
        Assert.Empty(changes);

        Assert.True(service.SetObjectiveDisplayed(quest, 10, true, force: true));
        Assert.True(session.QuestStages.IsObjectiveDisplayed(quest, 10));
        Assert.Single(changes);
        Assert.False(service.CompleteAllObjectives(quest));
        Assert.False(service.FailAllObjectives(quest));
        Assert.False(session.QuestStages.IsObjectiveCompleted(quest, 10));
        Assert.False(session.QuestStages.IsObjectiveFailed(quest, 10));

        Assert.True(session.QuestStages.Apply(quest, QuestNative.Start));
        Assert.False(service.SetObjectiveDisplayed(quest, -1, true));
        Assert.False(service.SetObjectiveCompleted(quest, -1, true));
        Assert.False(service.SetObjectiveFailed(quest, -1, true));

        Assert.True(service.SetObjectiveDisplayed(quest, 20, true));
        Assert.True(service.SetObjectiveCompleted(quest, 20, true));
        Assert.True(service.SetObjectiveFailed(quest, 30, true));
        Assert.True(session.QuestStages.IsObjectiveDisplayed(quest, 20));
        Assert.True(session.QuestStages.IsObjectiveCompleted(quest, 20));
        Assert.True(session.QuestStages.IsObjectiveFailed(quest, 30));

        Assert.True(service.SetObjectiveDisplayed(quest, 35, true));
        Assert.True(service.FailAllObjectives(quest));
        Assert.True(session.QuestStages.IsObjectiveFailed(quest, 35));

        Assert.True(service.SetObjectiveDisplayed(quest, 45, true));
        Assert.True(session.QuestStages.Apply(quest, QuestNative.CompleteQuest));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(quest));
        Assert.True(session.QuestStages.IsCompleted(quest));
        Assert.True(service.SetObjectiveCompleted(quest, 40, true));
        Assert.True(session.QuestStages.IsObjectiveCompleted(quest, 40));
        Assert.False(service.SetObjectiveCompleted(quest, -1, true));
        Assert.True(service.CompleteAllObjectives(quest));
        Assert.True(session.QuestStages.IsObjectiveCompleted(quest, 45));
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using Xunit;
using OpenCommonwealth.Services.Papyrus.Session;

public sealed class QuestAliasesActivateAndObjectivesTests : HostFixture
{
    private const string QuestKey = "000100:Test.esm";
    private const string CribBaseKey = "000200:Test.esm";
    private const string CribRefKey = "000E27BF:Test.esm";
    private const string PlayerBaseKey = "000007:Test.esm";
    private const string PlayerRefKey = "000014:Test.esm";

    private static EvidenceGate OpenGate() => TestHosts.Gate(
        (AliasNativeAdapters.SystemKey, "ENGINE_POLICY"),
        (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
        (QuestStateMachine.SetActiveKey, "ENGINE_POLICY"),
        (QuestRuntime.StartupOrderingKey, "ENGINE_POLICY"),
        (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"),
        (QuestRuntime.AliasFillKey, "ENGINE_POLICY"),
        ("vmad.value_binding", "ENGINE_POLICY"),
        ("owner.engine_identity", "ENGINE_POLICY"),
        ("vm.session.activation_routing", "ENGINE_POLICY"),
        ("event.OnActivate", "ENGINE_POLICY"));

    [Fact]
    public void SpecificReferenceNonNpcAliasResolvesAndGetOwningQuestReturnsQuestOwner()
    {
        var gate = OpenGate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Quest", "Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            new ScriptSpec("Alias",
                "Scriptname Alias\n" +
                "Quest Function GetOwningQuest() native\n"),
            new ScriptSpec("ReferenceAlias",
                "Scriptname ReferenceAlias extends Alias\n" +
                "ObjectReference Function GetReference() native\n"),
            TestHosts.Stub("Probe", null, "ReferenceAlias Function Alias() global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\n" +
                "ObjectReference Function Ref()\n" +
                "  Return Probe.Alias().GetReference()\n" +
                "EndFunction\n" +
                "Quest Function OwnerQuest()\n" +
                "  Return Probe.Alias().GetOwningQuest()\n" +
                "EndFunction\n")));

        host.RegisterNative(new NativeId("Probe", "Alias"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, 4))));

        var resolver = new QuestAliasResolver(
            quest => new[] { new AliasFillDef(quest, 4, true, CribRefKey) },
            fill => fill.Specific ? fill.Target : null);
        var report = new AliasNativeAdapters(host, gate, resolver,
            refKey => new EngineObjectReference(refKey) { ScriptType = "ObjectReference" }).Bind();

        Assert.Equal(4, report.Bound);

        var caller = host.Attach("Caller");
        Assert.True(host.Initialize(caller).Completed);

        var refResult = host.RunEvent(caller, "Ref");
        Assert.True(refResult.Completed, TestHosts.Describe(host, refResult));
        Assert.Equal(CribRefKey, Assert.IsType<EngineObjectReference>(refResult.Value.Reference).Identity);

        var questResult = host.RunEvent(caller, "OwnerQuest");
        Assert.True(questResult.Completed, TestHosts.Describe(host, questResult));
        var questRef = Assert.IsType<EngineObjectReference>(questResult.Value.Reference);
        Assert.Equal(PapyrusOwnerId.ForForm(QuestKey), questRef.Owner);
    }

    [Fact]
    public void ActivateForwardsOnActivateToRunningQuestReferenceAliasScripts()
    {
        var gate = OpenGate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Quest", "Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            new ScriptSpec("Alias",
                "Scriptname Alias\n" +
                "Quest Function GetOwningQuest() native\n"),
            new ScriptSpec("ReferenceAlias",
                "Scriptname ReferenceAlias extends Alias\n" +
                "ObjectReference Function GetReference() native\n"),
            TestHosts.Stub("Probe", null, "Function Ping(ObjectReference akActivator, Quest akQuest) global native"),
            new ScriptSpec("CribAliasScript",
                "Scriptname CribAliasScript extends ReferenceAlias\n" +
                "Event OnActivate(ObjectReference akActionRef)\n" +
                "  Probe.Ping(akActionRef, GetOwningQuest())\n" +
                "EndEvent\n")));

        var pings = new List<(string Activator, string Quest)>();
        host.RegisterNative(new NativeId("Probe", "Ping"), args =>
        {
            var activator = Assert.IsType<EngineObjectReference>(args[0].Reference).Identity;
            var quest = Assert.IsType<EngineObjectReference>(args[1].Reference).Owner!.Value.BaseFormKey;
            pings.Add((activator, quest));
            return PapyrusValue.None;
        });

        var resolver = new QuestAliasResolver(
            quest => new[] { new AliasFillDef(quest, 7, true, CribRefKey) },
            fill => fill.Specific ? fill.Target : null);
        new AliasNativeAdapters(host, gate, resolver,
            refKey => new EngineObjectReference(refKey) { ScriptType = "ObjectReference" }).Bind();

        var metadata = new QuestStartupMetadata(
            Array.Empty<QuestStartupProperty>(),
            "",
            Array.Empty<QuestStartupProperty>(),
            Array.Empty<QuestStartupFragment>(),
            new[] { 7 },
            new[] { new QuestStartupAliasScript(7, "CribAliasScript") },
            Array.Empty<QuestStartupProperty>());
        var startup = new QuestStartupInput(QuestKey, true, Array.Empty<string>(), 0, 1, "Test.esm", Metadata: metadata);

        var session = new GameSession(host, gate, new[] { startup });
        session.ResolveQuestAlias = resolver.Resolve;
        session.BindQuestNatives(new[] { QuestKey });
        var started = session.StartNewGame();
        Assert.True(started.Applied, string.Join("; ", started.Reasons));

        var crib = PapyrusOwnerId.ForPlacedReference(CribBaseKey, CribRefKey);
        var player = PapyrusOwnerId.ForPlacedReference(PlayerBaseKey, PlayerRefKey);
        var batch = session.Activate(crib, player, "Actor");

        Assert.Equal(1, batch.Delivered);
        var ping = Assert.Single(pings);
        Assert.Equal(player.Key, ping.Activator);
        Assert.Equal(QuestKey, ping.Quest);

        var blocked = new OpenCommonwealth.Services.Interaction.ActivationDispatcher(
            _ => session.Activate(crib, player, "Actor").Delivered > 0, _ => true);
        var result = blocked.Dispatch(new OpenCommonwealth.Services.Interaction.ActivationTarget(
            CribRefKey, CribBaseKey, "Actor", new HashSet<string>()));
        Assert.Equal(OpenCommonwealth.Services.Interaction.ActivationStatus.Blocked, result.Status);
        Assert.Equal(2, pings.Count);

        Assert.True(session.QuestStages.Apply(QuestKey, QuestNative.Stop));
        var afterStop = session.Activate(crib, player, "Actor");
        Assert.Equal(0, afterStop.Delivered);
        Assert.Equal(2, pings.Count);
    }

    [Fact]
    public void PickingUpAPlacedItemSendsOnContainerChangedWithTheNewHolder()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Game", null, "Actor Function GetPlayer() global native"),
            TestHosts.Stub("Probe", null, "Function Ping(ObjectReference akNew, ObjectReference akOld) global native"),
            new ScriptSpec("BatonTakeScript",
                "Scriptname BatonTakeScript extends ObjectReference\n" +
                "Event OnContainerChanged(ObjectReference akNewContainer, ObjectReference akOldContainer)\n" +
                "  If akNewContainer == Game.GetPlayer()\n    Probe.Ping(akNewContainer, akOldContainer)\n  EndIf\n" +
                "EndEvent\n")));
        new CoreNativeAdapters(host, gate, () => null, () => PlayerRefKey, _ => { }).Bind();
        var pings = new List<(string? New, object? Old)>();
        host.RegisterNative(new NativeId("Probe", "Ping"), args =>
        {
            pings.Add(((args[0].Reference as EngineObjectReference)?.Identity, args[1].Reference));
            return PapyrusValue.None;
        });
        var session = new GameSession(host, gate);
        var baton = PapyrusOwnerId.ForPlacedReference("000300:Test.esm", "000301:Test.esm");
        Assert.True(session.AttachReference("Vault111", baton, "[{\"name\":\"BatonTakeScript\",\"properties\":[]}]").Ready);

        var npc = PapyrusOwnerId.ForPlacedReference("0A7D35:Test.esm", "0A7D38:Test.esm");
        Assert.Equal(1, session.ContainerChanged(baton, npc, null, "Actor").Delivered);
        Assert.Empty(pings);

        var player = PapyrusOwnerId.ForPlacedReference(PlayerBaseKey, PlayerRefKey);
        var taken = session.ContainerChanged(baton, player, null, "Actor");
        Assert.True(taken.Delivered == 1, string.Join("; ", taken.Outcomes.Select(o => $"{o.Owner.Key}={o.Result} {o.Reason}")));
        var ping = Assert.Single(pings);
        Assert.Equal(player.Key, ping.New);
        Assert.Null(ping.Old);
    }

    [Fact]
    public void FrontDoorAliasSetsItsStagesOnPlayerActivateAndOnOpenByAnyone()
    {
        var gate = TestHosts.Gate(
            (AliasNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (CoreNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            (QuestRuntime.StartupOrderingKey, "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"),
            (QuestRuntime.AliasFillKey, "ENGINE_POLICY"),
            ("vmad.value_binding", "ENGINE_POLICY"),
            ("owner.engine_identity", "ENGINE_POLICY"),
            ("vm.session.activation_routing", "ENGINE_POLICY"),
            ("event.OnActivate", "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            new ScriptSpec("Quest",
                "Scriptname Quest extends Form\n" +
                "Bool Function IsStageDone(Int aiStage) native\n" +
                "Bool Function SetCurrentStageID(Int aiStage) native\n" +
                "Int Function GetStage() native\n" +
                "Bool Function GetStageDone(Int aiStage)\n  Return IsStageDone(aiStage)\nEndFunction\n" +
                "Bool Function SetStage(Int aiStage)\n  Return SetCurrentStageID(aiStage)\nEndFunction\n"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference", "Bool Function IsDead() native", "Bool Function IsInCombat() native", "Bool Function IsInPowerArmor() native", "Int Function GetSitState() native"),
            TestHosts.Stub("Faction", "Form"),
            TestHosts.Stub("Location", "Form"),
            TestHosts.Stub("Message", "Form", "Function Show(Float afArg1 = 0.0) native"),
            TestHosts.Stub("Game", null, "Actor Function GetPlayer() global native"),
            new ScriptSpec("Alias", "Scriptname Alias\nQuest Function GetOwningQuest() native\n"),
            new ScriptSpec("LocationAlias", "Scriptname LocationAlias extends Alias\n"),
            new ScriptSpec("ReferenceAlias", "Scriptname ReferenceAlias extends Alias\nObjectReference Function GetReference() native\nActor Function GetActorRef() native\n"),
            new ScriptSpec("DefaultScriptFunctions",
                "Scriptname DefaultScriptFunctions\n" +
                "Function SafeSetStage(Quest theQuest, Int aiStage) Global\n  If aiStage > -1\n    theQuest.SetStage(aiStage)\n  EndIf\nEndFunction\n" +
                "Bool Function CheckFormAgainstArray(Form FormToCheck, Form[] FormArray) Global\n  Return False\nEndFunction\n" +
                "Bool Function CheckObjectReferenceAgainstArray(ObjectReference RefToCheck, ObjectReference[] ReferenceArray) Global\n  Return False\nEndFunction\n" +
                "Bool Function TryToSetStage(Quest QuestToSet, Int StageToSet, Int PrereqStage, Int TurnOffStage, Bool PlayerCheckOverride = False, ObjectReference RefToCheck = None, Form FormToCheck = None, ObjectReference[] ReferenceArray = None, ReferenceAlias[] AliasArray = None, Faction[] FactionArray = None, Form[] FormArray = None, Location[] LocationArray = None, LocationAlias[] LocationAliasArray = None, Bool LocationMatchIfChild = False) Global\n" +
                "  Bool returnVal = False\n" +
                "  If QuestToSet.GetStageDone(StageToSet)\n    Return True\n" +
                "  ElseIf (PrereqStage > -1 && QuestToSet.GetStageDone(PrereqStage) == False)\n" +
                "  ElseIf (TurnOffStage > -1 && QuestToSet.GetStage() >= TurnOffStage)\n" +
                "  ElseIf PlayerCheckOverride\n" +
                "    If RefToCheck == Game.GetPlayer()\n      SafeSetStage(QuestToSet, StageToSet)\n      returnVal = True\n    EndIf\n" +
                "  ElseIf ReferenceArray.Length > 0 || AliasArray.Length > 0 || FactionArray.Length > 0 || FormArray.Length > 0 || LocationArray.Length > 0 || LocationAliasArray.Length > 0\n" +
                "    If CheckFormAgainstArray(FormToCheck, FormArray) || CheckObjectReferenceAgainstArray(RefToCheck, ReferenceArray)\n      SafeSetStage(QuestToSet, StageToSet)\n      returnVal = True\n    EndIf\n" +
                "  Else\n    SafeSetStage(QuestToSet, StageToSet)\n    returnVal = True\n" +
                "  EndIf\n" +
                "  Return returnVal\n" +
                "EndFunction\n"),
            new ScriptSpec("DefaultAlias",
                "Scriptname DefaultAlias extends ReferenceAlias Const Hidden Default\n" +
                "Int Property StageToSet = -1 Auto Const\n" +
                "Int Property PrereqStage = -1 Auto Const\n" +
                "Int Property TurnOffStage = -1 Auto Const\n" +
                "Bool Property TurnOffWhenDead = False Auto Const\n" +
                "Bool Property ShowTraces = False Auto Const\n" +
                "Function TryToSetStage(Bool PlayerCheckOverride = False, ObjectReference RefToCheck = None, Form FormToCheck = None, ObjectReference[] ReferenceArray = None, ReferenceAlias[] AliasArray = None, Faction[] FactionArray = None, Form[] FormArray = None, Location[] LocationArray = None, LocationAlias[] LocationAliasArray = None, Bool LocationMatchIfChild = False)\n" +
                "  If TurnOffWhenDead\n    Actor myActor = GetActorRef()\n    If myActor && myActor.IsDead()\n      Return\n    EndIf\n  EndIf\n" +
                "  DefaultScriptFunctions.TryToSetStage(GetOwningQuest(), StageToSet, PrereqStage, TurnOffStage, PlayerCheckOverride, RefToCheck, FormToCheck, ReferenceArray, AliasArray, FactionArray, FormArray, LocationArray, LocationAliasArray, LocationMatchIfChild)\n" +
                "EndFunction\n"),
            new ScriptSpec("DefaultAliasOnActivate",
                "Scriptname DefaultAliasOnActivate extends DefaultAlias Const Default\n" +
                "Bool Property PlayerActivateOnly = True Auto Const\n" +
                "ObjectReference[] Property ActivatedByReferences Auto Const\n" +
                "ReferenceAlias[] Property ActivatedByAliases Auto Const\n" +
                "Faction[] Property ActivatedByFactions Auto Const\n" +
                "Bool Property BlockWhilePlayerIsInCombat = False Auto Const\n" +
                "Message Property PowerArmorNoActivate Auto Const\n" +
                "Message Property CombatNoActivate Auto Const\n" +
                "Bool Property BlockWhilePlayerIsInPowerArmor = False Auto Const\n" +
                "Bool Property BlockWhilePlayerIsSitting = False Auto Const\n" +
                "Event OnActivate(ObjectReference akActionRef)\n" +
                "  Actor PlayerREF = Game.GetPlayer()\n" +
                "  Bool ReadyToTrySetStage = False\n" +
                "  If akActionRef == PlayerREF\n" +
                "    If (BlockWhilePlayerIsInCombat) && (PlayerREF.IsInCombat())\n      CombatNoActivate.Show()\n" +
                "    ElseIf (BlockWhilePlayerIsInPowerArmor) && (PlayerREF.IsInPowerArmor())\n      PowerArmorNoActivate.Show()\n" +
                "    ElseIf (BlockWhilePlayerIsSitting) && (PlayerREF.GetSitState() != 0)\n" +
                "    Else\n      ReadyToTrySetStage = True\n    EndIf\n" +
                "  Else\n    ReadyToTrySetStage = True\n  EndIf\n" +
                "  If ReadyToTrySetStage == True\n" +
                "    TryToSetStage(PlayerCheckOverride = PlayerActivateOnly, RefToCheck = akActionRef, ReferenceArray = ActivatedByReferences, AliasArray = ActivatedByAliases, FactionArray = ActivatedByFactions)\n" +
                "  EndIf\n" +
                "EndEvent\n"),
            new ScriptSpec("DefaultAliasOnOpen",
                "Scriptname DefaultAliasOnOpen extends DefaultAlias Const Default\n" +
                "Bool Property PlayerTriggerOnly = True Auto Const\n" +
                "ObjectReference[] Property TriggeredByReferences Auto Const\n" +
                "ReferenceAlias[] Property TriggeredByAliases Auto Const\n" +
                "Faction[] Property TriggeredByFactions Auto Const\n" +
                "Event OnOpen(ObjectReference akActionRef)\n" +
                "  TryToSetStage(PlayerCheckOverride = PlayerTriggerOnly, RefToCheck = akActionRef, ReferenceArray = TriggeredByReferences, AliasArray = TriggeredByAliases, FactionArray = TriggeredByFactions)\n" +
                "EndEvent\n")));
        new CoreNativeAdapters(host, gate, () => null, () => PlayerRefKey, _ => { }).Bind();

        using var plugin = new QuestAliasFillEdgeTests.QuestPlugin();
        var mq101 = plugin.Quest(11);
        var houseLocation = plugin.Record("LCTN");
        var doorRefType = plugin.Record("LCRT");
        var doorBase = plugin.Record("DOOR");
        var doorRef = plugin.PlacedRef();
        plugin.File.SetSubrecordBytes(doorRef, "NAME", QuestAliasFillEdgeTests.U32(doorBase.LocalId));
        plugin.File.SetSubrecordBytes(houseLocation, "LCSR", QuestAliasFillEdgeTests.U32(doorRefType.LocalId, doorRef.LocalId, 0, 0));
        plugin.Aliases(mq101).Location(6).SpecificLocation(houseLocation);
        plugin.Aliases(mq101).Reference(10).LocationAliasReference(6, doorRefType);
        var espPath = Path.Combine(Directory.CreateTempSubdirectory("opencw-door-").FullName, QuestAliasFillEdgeTests.Plugin);
        File.WriteAllBytes(espPath, plugin.ToBytes());
        using var environment = RadicleEnvironment.Load(new[] { espPath });
        var doorRefKey = doorRef.ToString();
        var resolver = new QuestAliasResolver(
            _ => RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(environment), mq101.ToString()),
            fill => fill.Specific ? fill.Target : null);
        new AliasNativeAdapters(host, gate, resolver,
            refKey => new EngineObjectReference(refKey) { ScriptType = "ObjectReference" }).Bind();

        var stageToSet = new QuestStartupProperty("DefaultAliasOnActivate", "StageToSet", 3, 1,
            new QuestStartupValue(97, null, null, null, null, null, null, null), 10);
        var openStage = new QuestStartupProperty("DefaultAliasOnOpen", "StageToSet", 3, 1,
            new QuestStartupValue(100, null, null, null, null, null, null, null), 10);
        var anyoneOpens = new QuestStartupProperty("DefaultAliasOnOpen", "PlayerTriggerOnly", 5, 1,
            new QuestStartupValue(null, null, false, null, null, null, null, null), 10);
        var metadata = new QuestStartupMetadata(
            Array.Empty<QuestStartupProperty>(),
            "",
            Array.Empty<QuestStartupProperty>(),
            Array.Empty<QuestStartupFragment>(),
            new[] { 10 },
            new[] { new QuestStartupAliasScript(10, "DefaultAliasOnActivate"), new QuestStartupAliasScript(10, "DefaultAliasOnOpen") },
            new[] { stageToSet, openStage, anyoneOpens });
        var startup = new QuestStartupInput(QuestKey, true, Array.Empty<string>(), 0, 1, "Test.esm", Metadata: metadata);

        var session = new GameSession(host, gate, new[] { startup });
        session.ResolveQuestAlias = resolver.Resolve;
        session.BindQuestNatives(new[] { QuestKey });
        var started = session.StartNewGame();
        Assert.True(started.Applied, string.Join("; ", started.Reasons));

        Assert.Equal(doorRefKey, resolver.Inspect(QuestKey, 10));
        var doorBaseKey = environment.PlacedReference(environment.Winner(doorRef)!.Value).Base?.ToString();
        Assert.Equal(doorBase.ToString(), doorBaseKey);
        var door = PapyrusOwnerId.ForPlacedReference(doorBaseKey!, doorRefKey);
        var npc = PapyrusOwnerId.ForPlacedReference("0A7D35:Test.esm", "0A7D38:Test.esm");
        var byNpc = session.Activate(door, npc, "Actor");
        Assert.True(byNpc.Delivered == 1, string.Join("; ", byNpc.Outcomes.Select(o => $"{o.Owner.Key}={o.Result} {o.Reason}")));
        Assert.False(session.QuestStages.StageDone(QuestKey, 97));

        var player = PapyrusOwnerId.ForPlacedReference(PlayerBaseKey, PlayerRefKey);
        var byPlayer = session.Activate(door, player, "Actor");
        Assert.True(byPlayer.Delivered == 1, string.Join("; ", byPlayer.Outcomes.Select(o => $"{o.Owner.Key}={o.Result} {o.Reason}")));
        Assert.True(session.QuestStages.StageDone(QuestKey, 97));

        var opened = session.OpenStateChanged(door, true, null);
        Assert.True(opened.Delivered == 1, string.Join("; ", opened.Outcomes.Select(o => $"{o.Owner.Key}={o.Result} {o.Reason}")));
        Assert.True(session.QuestStages.StageDone(QuestKey, 100));
    }

    [Fact]
    public void AliasBoundMembersInsideStructArrayBindToQuestAliasHandles()
    {
        var questOwner = PapyrusOwnerId.ForForm(QuestKey);
        var report = VmadValueBinder.Bind(questOwner, new[]
        {
            new VmadValueShape("Entries", "Array", ElementCount: 2, ElementType: "Struct", Elements: new[]
            {
                new VmadValueShape("", "Struct", ElementCount: 2, Members: new[]
                {
                    new VmadValueShape("Stage", "Int", Integer: 10),
                    new VmadValueShape("TargetAlias", "Object", HasAlias: true, Object: QuestKey, Alias: 3),
                }),
                new VmadValueShape("", "Struct", ElementCount: 2, Members: new[]
                {
                    new VmadValueShape("Stage", "Int", Integer: 20),
                    new VmadValueShape("TargetAlias", "Object", HasAlias: true, Object: null, Alias: 5),
                }),
            }),
        });

        Assert.Equal(1, report.Bound);
        Assert.Equal(0, report.Unsupported);
        var property = Assert.Single(report.Properties);
        Assert.Equal(BoundKind.Array, property.Kind);
        Assert.True(property.IsBound);
        var rows = property.Value.Elements!;
        Assert.Equal(2, rows.Count);
        Assert.Equal(10, rows[0].Members!["Stage"].Integer);
        Assert.Equal(PapyrusOwnerId.ForQuestAlias(QuestKey, 3), Assert.IsType<EngineObjectReference>(rows[0].Members!["TargetAlias"].Reference).Owner);
        Assert.Equal(20, rows[1].Members!["Stage"].Integer);
        Assert.Equal(PapyrusOwnerId.ForQuestAlias(QuestKey, 5), Assert.IsType<EngineObjectReference>(rows[1].Members!["TargetAlias"].Reference).Owner);

        var startupStructArray = new QuestStartupProperty("QuestScript", "Entries", 17, 1,
            new QuestStartupValue(null, null, null, null, null, null, 1, null, Structs: new[]
            {
                new QuestStartupStruct(new[]
                {
                    new QuestStartupMember("Stage", 3, new QuestStartupValue(30, null, null, null, null, -1, null, null)),
                    new QuestStartupMember("TargetAlias", 1, new QuestStartupValue(null, null, null, null, null, 9, null, QuestKey)),
                }),
            }));
        var metadata = new QuestStartupMetadata(
            new[] { startupStructArray },
            "",
            Array.Empty<QuestStartupProperty>(),
            Array.Empty<QuestStartupFragment>(),
            Array.Empty<int>(),
            Array.Empty<QuestStartupAliasScript>(),
            Array.Empty<QuestStartupProperty>());
        var input = new QuestStartupInput(QuestKey, true, new[] { "QuestScript" }, 0, 0, "Test.esm", Metadata: metadata);

        Assert.Null(QuestStartupBinding.Prepare(input, out var scripts));
        var boundRow = Assert.Single(scripts["QuestScript"]["Entries"].Elements!);
        Assert.Equal(30, boundRow.Members!["Stage"].Integer);
        Assert.Equal(PapyrusOwnerId.ForQuestAlias(QuestKey, 9), Assert.IsType<EngineObjectReference>(boundRow.Members!["TargetAlias"].Reference).Owner);
    }

    [Fact]
    public void ObjectiveNativesUpdateStateAndEmitMainframeEvents()
    {
        var gate = OpenGate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            new ScriptSpec("Quest",
                "Scriptname Quest extends Form\n" +
                "Bool Function Start() native\n" +
                "Function CompleteQuest() native\n" +
                "Function SetObjectiveDisplayed(Int aiObjective, Bool abDisplayed = true, Bool abForce = false) native\n" +
                "Function SetObjectiveCompleted(Int aiObjective, Bool abCompleted = true) native\n" +
                "Function SetObjectiveFailed(Int aiObjective, Bool abFailed = true) native\n" +
                "Bool Function IsObjectiveDisplayed(Int aiObjective) native\n" +
                "Bool Function IsObjectiveCompleted(Int aiObjective) native\n" +
                "Bool Function IsObjectiveFailed(Int aiObjective) native\n" +
                "Function CompleteAllObjectives() native\n"),
            TestHosts.Stub("Probe", null, "Function Record(Bool abValue) global native"),
            new ScriptSpec("Driver",
                "Scriptname Driver extends Quest\n" +
                "Function Run()\n" +
                "  Probe.Record(IsObjectiveDisplayed(10))\n" +
                "  SetObjectiveDisplayed(10, true, false)\n" +
                "  Probe.Record(IsObjectiveDisplayed(10))\n" +
                "  SetObjectiveDisplayed(20, true, false)\n" +
                "  SetObjectiveDisplayed(30, true, false)\n" +
                "  SetObjectiveFailed(30, true)\n" +
                "  Probe.Record(IsObjectiveFailed(30))\n" +
                "  SetObjectiveCompleted(10, true)\n" +
                "  Probe.Record(IsObjectiveCompleted(10))\n" +
                "  CompleteAllObjectives()\n" +
                "  Probe.Record(IsObjectiveCompleted(20))\n" +
                "  CompleteQuest()\n" +
                "EndFunction\n")));

        var recorded = new List<bool>();
        host.RegisterNative(new NativeId("Probe", "Record"), args =>
        {
            recorded.Add(args[0].Flag);
            return PapyrusValue.None;
        });

        var machine = new QuestStateMachine(gate);
        var started = new List<string>();
        var completed = new List<string>();
        var changes = new List<QuestObjectiveChange>();
        machine.QuestStarted += started.Add;
        machine.QuestCompleted += completed.Add;
        machine.ObjectiveChanged += changes.Add;

        machine.Bind(host, new[] { QuestKey });
        Assert.True(machine.Apply(QuestKey, QuestNative.Start));
        Assert.Equal(new[] { QuestKey }, started);

        var driver = host.Attach("Driver", owner: PapyrusOwnerId.ForForm(QuestKey));
        Assert.True(host.Initialize(driver).Completed);
        var run = host.RunEvent(driver, "Run");
        Assert.True(run.Completed, TestHosts.Describe(host, run));

        Assert.Equal(new[] { false, true, true, true, true }, recorded);
        Assert.True(machine.IsObjectiveDisplayed(QuestKey, 10));
        Assert.True(machine.IsObjectiveCompleted(QuestKey, 10));
        Assert.True(machine.IsObjectiveCompleted(QuestKey, 20));
        Assert.True(machine.IsObjectiveFailed(QuestKey, 30));
        Assert.False(machine.IsObjectiveCompleted(QuestKey, 30));
        Assert.Equal(new[] { QuestKey }, completed);
        Assert.Equal(6, changes.Count);
        Assert.Equal(new QuestObjectiveChange(QuestKey, 10, true, false, false), changes[0]);
        Assert.Equal(new QuestObjectiveChange(QuestKey, 20, true, false, false), changes[1]);
        Assert.Equal(new QuestObjectiveChange(QuestKey, 30, true, false, false), changes[2]);
        Assert.Equal(new QuestObjectiveChange(QuestKey, 30, true, false, true), changes[3]);
        Assert.Equal(new QuestObjectiveChange(QuestKey, 10, true, true, false), changes[4]);
        Assert.Equal(new QuestObjectiveChange(QuestKey, 20, true, true, false), changes[5]);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;
using OpenCommonwealth.Services.Papyrus.Session;

public sealed class QuestNativeSelfTests : HostFixture
{
    private const string First = "000800:QuestProbe.esp";
    private const string Second = "000801:QuestProbe.esp";

    private static readonly ScriptSpec QuestStub = TestHosts.Stub("Quest", null,
        "Function Observe() native");

    private static readonly ScriptSpec ObserverStub = TestHosts.Stub("Observer", null,
        "Function Observe() global native");

    private static EvidenceGate Gate(bool identityAllowed = true) => identityAllowed
        ? TestHosts.Gate(("owner.engine_identity", "ENGINE_POLICY"),
            (QuestRuntime.StartupOrderingKey, "ENGINE_POLICY"))
        : TestHosts.GateDenying("owner.engine_identity", QuestRuntime.StartupOrderingKey);

    private static ScriptSpec Probe(string name, bool onInit, bool global) => new(name,
        $"Scriptname {name} extends Quest\n" +
        (onInit ? "Function OnInit()\n" : "Function OnProbe()\n") +
        (global ? "  Observer.Observe()\n" : "  Observe()\n") +
        "EndFunction\n");

    private static ScriptSpec[] Scripts(bool onInit, bool global) =>
        new[] { QuestStub, ObserverStub, Probe("QuestProbe", onInit, global), Probe("OtherProbe", onInit, global) };

    private static QuestStartupInput Input(string quest, params string[] scripts) => new(quest, true, scripts, 0, 0,
        Metadata: new QuestStartupMetadata(Array.Empty<QuestStartupProperty>(), "",
            Array.Empty<QuestStartupProperty>(), Array.Empty<QuestStartupFragment>(), Array.Empty<int>(),
            Array.Empty<QuestStartupAliasScript>(), Array.Empty<QuestStartupProperty>()));

    private GameSession Session(HostKind kind, EvidenceGate gate, bool onInit, bool global,
        params QuestStartupInput[] inputs)
    {
        var host = Track(TestHosts.Create(kind, gate, Scripts(onInit, global)));
        return new GameSession(host, gate, inputs);
    }

    public static IEnumerable<object[]> HostAndBool()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            yield return new object[] { host[0], false };
            yield return new object[] { host[0], true };
        }
    }

    public static IEnumerable<object[]> HostAndTwoBools()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            foreach (var onInit in new[] { false, true })
            {
                foreach (var sessionPath in new[] { false, true })
                {
                    yield return new object[] { host[0], onInit, sessionPath };
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(HostAndTwoBools))]
    public void QuestStartupRetainsItsOwnerBeforeInitializationAndLaterNativeCalls(HostKind kind, bool onInit,
        bool sessionPath)
    {
        var session = Session(kind, Gate(), onInit, false, Input(First, "QuestProbe"));
        var observed = new List<PapyrusOwnerId>();
        session.Host.RegisterNative(new NativeId("Quest", "Observe"), (receiver, _) =>
        {
            observed.Add(Assert.IsType<EngineObjectReference>(receiver.Reference).Owner!.Value);
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);
        var result = sessionPath ? session.StartNewGame()
            : session.Quests.StartNewGame(session.QuestStartup, session.Host);
        Assert.True(result.Applied, string.Join("; ", result.Reasons));
        var instance = Assert.Single(session.Quests.InstancesFor(First));
        if (!onInit) Assert.True(session.Host.RunEvent(instance, "OnProbe").Completed);
        Assert.Equal(PapyrusOwnerId.ForForm(First), Assert.Single(observed));
        Assert.Equal(PapyrusOwnerId.ForForm(First), instance.Owner);
        Assert.Equal(1, result.Started);
        Assert.Equal(1, result.AttachedScripts);
        Assert.Equal(0, TestHosts.NativeTargetRefusals(session.Host));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnprovenOwnerIdentityKeyIsCountedAndTheNativeStillRunsWithTheQuestOwner(HostKind kind)
    {
        var gate = Gate(false);
        var session = Session(kind, gate, false, false, Input(First, "QuestProbe"));
        var observed = new List<PapyrusOwnerId>();
        session.Host.RegisterNative(new NativeId("Quest", "Observe"), (receiver, _) =>
        {
            observed.Add(Assert.IsType<EngineObjectReference>(receiver.Reference).Owner!.Value);
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);
        var result = session.StartNewGame();
        Assert.True(result.Applied, string.Join("; ", result.Reasons));
        var instance = Assert.Single(session.Quests.InstancesFor(First));
        gate.Stops.TryGetValue("owner.engine_identity", out var before);
        Assert.True(session.Host.RunEvent(instance, "OnProbe").Completed);
        Assert.Equal(PapyrusOwnerId.ForForm(First), Assert.Single(observed));
        Assert.Equal(0, TestHosts.NativeTargetRefusals(session.Host));
        Assert.True(gate.Stops["owner.engine_identity"] > before);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void MultipleScriptsKeepTheirQuestOwnerWithoutCollapsingOtherQuests(HostKind kind)
    {
        var session = Session(kind, Gate(), false, false,
            Input(First, "QuestProbe", "OtherProbe"), Input(Second, "QuestProbe"));
        var observed = new List<PapyrusOwnerId>();
        session.Host.RegisterNative(new NativeId("Quest", "Observe"), (receiver, _) =>
        {
            observed.Add(Assert.IsType<EngineObjectReference>(receiver.Reference).Owner!.Value);
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);
        Assert.True(session.StartNewGame().Applied);
        foreach (var quest in new[] { First, Second })
            foreach (var instance in session.Quests.InstancesFor(quest))
                Assert.True(session.Host.RunEvent(instance, "OnProbe").Completed);
        Assert.Equal(new[] { PapyrusOwnerId.ForForm(First), PapyrusOwnerId.ForForm(First),
            PapyrusOwnerId.ForForm(Second) }, observed);
        Assert.Equal(2, session.Events.RegisteredOwners);
        Assert.Equal(3, session.Host.Instances.Count);
    }

    [Theory]
    [MemberData(nameof(HostAndBool))]
    public void OtherNativeTargetKindsKeepTheOriginalQuestScriptSelf(HostKind kind, bool global)
    {
        var session = Session(kind, Gate(), false, global, Input(First, "QuestProbe"));
        ScriptInstance? observed = null;
        var calls = 0;
        session.Host.RegisterNative(new NativeId(global ? "Observer" : "Quest", "Observe"), (receiver, _) =>
        {
            calls++;
            observed = receiver.Reference as ScriptInstance;
            return PapyrusValue.None;
        }, global ? NativeTargetKind.Static : NativeTargetKind.ScriptInstance);
        Assert.True(session.StartNewGame().Applied);
        var instance = Assert.Single(session.Quests.InstancesFor(First));
        Assert.True(session.Host.RunEvent(instance, "OnProbe").Completed);
        Assert.Equal(1, calls);
        if (global)
        {
            Assert.Null(observed);
        }
        else
        {
            Assert.Same(instance, observed);
        }
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

public sealed class QuestQueryNativeTests : HostFixture
{
    private const string Quest = "000800:Quests.esp";

    private static readonly ScriptSpec QuestStub = TestHosts.Stub("Quest", null,
        "Bool Function SetCurrentStageID(Int aiStageID) native",
        "Function Start() native",
        "Bool Function IsStageDone(Int auiStageID) native",
        "Int Function GetCurrentStageID() native",
        "Bool Function IsRunning() native",
        "Bool Function IsStopped() native",
        "Bool Function IsCompleted() native");

    private static readonly ScriptSpec SourceStub = TestHosts.Stub("QuestSource", null, "Quest Function Get() global native", "Quest Function GetBare() global native");

    private static readonly ScriptSpec Reader = new("Reader",
        "Scriptname Reader\n" +
        "Bool Property Done5 Auto\n" +
        "Bool Property Done6 Auto\n" +
        "Int Property Stage Auto\n" +
        "Int Property Current Auto\n" +
        "Bool Property Running Auto\n" +
        "Bool Property Stopped Auto\n" +
        "Function Read()\n" +
        "  Quest target = QuestSource.Get()\n" +
        "  Done5 = target.IsStageDone(5)\n" +
        "  Done6 = target.IsStageDone(6)\n" +
        "  Stage = target.GetCurrentStageID()\n" +
        "  Current = target.GetCurrentStageID()\n" +
        "  Running = target.IsRunning()\n" +
        "  Stopped = target.IsStopped()\n" +
        "EndFunction\n" +
        "Function Bump()\n" +
        "  Quest target = QuestSource.GetBare()\n" +
        "  target.SetCurrentStageID(6)\n" +
        "EndFunction\n");

    private (RadicleScriptHost Host, QuestStateMachine Machine, ScriptInstance Reader) Setup()
    {
        var gate = TestHosts.Gate(new[] { QuestStateMachine.LifecycleKey, "owner.engine_identity", QuestRuntime.FragmentTimingKey }
            .Select(key => (key, "ENGINE_POLICY")).ToArray());
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, QuestStub, SourceStub, Reader));
        host.RegisterNative(new NativeId("QuestSource", "Get"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Quest))));
        host.RegisterNative(new NativeId("QuestSource", "GetBare"), _ => PapyrusValue.FromObject(new EngineObjectReference(Quest)));
        var machine = new QuestStateMachine(gate);
        machine.Bind(host, new[] { Quest });
        var reader = host.Attach("Reader");
        Assert.True(host.Initialize(reader).Completed, reader.Failure);
        return (host, machine, reader);
    }

    private static bool Flag(RadicleScriptHost host, ScriptInstance reader, string name) =>
        host.TryReadScalarProperty(reader, name, out var value) && value is true;

    [Fact]
    public void AScriptReadsTheStageAndStateTheMachineHolds()
    {
        var (host, machine, reader) = Setup();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 5));

        var run = host.RunEvent(reader, "Read");

        Assert.True(run.Completed, run.Message + " / " + host.LastNativeFailure);
        Assert.True(Flag(host, reader, "Done5"));
        Assert.False(Flag(host, reader, "Done6"));
        Assert.True(host.TryReadScalarProperty(reader, "Stage", out var stage));
        Assert.Equal(5, Convert.ToInt32(stage));
        Assert.True(host.TryReadScalarProperty(reader, "Current", out var current));
        Assert.Equal(5, Convert.ToInt32(current));
        Assert.True(Flag(host, reader, "Running"));
        Assert.False(Flag(host, reader, "Stopped"));
    }

    [Fact]
    public void AQuestThatWasNeverStartedReadsAsStageZeroNotRunning()
    {
        var (host, _, reader) = Setup();

        var run = host.RunEvent(reader, "Read");

        Assert.True(run.Completed, run.Message + " / " + host.LastNativeFailure);
        Assert.False(Flag(host, reader, "Done5"));
        Assert.False(Flag(host, reader, "Running"));
        Assert.True(Flag(host, reader, "Stopped"));
        Assert.True(host.TryReadScalarProperty(reader, "Stage", out var stage));
        Assert.Equal(0, Convert.ToInt32(stage));
    }

    [Fact]
    public void AQuestHeldAsAPropertyByItsFormKeyAloneCanBeStaged()
    {
        var (host, machine, reader) = Setup();
        Assert.True(machine.Apply(Quest, QuestNative.Start));

        var run = host.RunEvent(reader, "Bump");

        Assert.True(run.Completed, run.Message + " / " + host.LastNativeFailure);
        Assert.True(machine.StageDone(Quest, 6));
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

public sealed class QuestReceiverNativeTests : HostFixture
{
    private const string First = "000800:Quests.esp";
    private const string Second = "000801:Quests.esp";

    private static readonly string[] QuestNatives =
    {
        "Function Start() native",
        "Function Stop() native",
        "Function Reset() native",
        "Function CompleteQuest() native",
        "Function SetActive(Bool abActive) native",
        "Bool Function SetStage(Int aiStage) native",
    };

    private static readonly ScriptSpec SourceStub = TestHosts.Stub("QuestSource", null,
        "Quest Function First() global native",
        "Quest Function Second() global native",
        "Quest Function Probe() global native");

    private static ScriptSpec QuestStub(string? native = null, string? declaration = null) => TestHosts.Stub("Quest", null,
        QuestNatives.Select(line => native is not null && line.Contains($" {native}(", StringComparison.Ordinal)
            ? declaration! : line).ToArray());

    private static EvidenceGate Gate(string? blocked = null, bool stageAllowed = false) => TestHosts.Gate(
        new[] { QuestStateMachine.LifecycleKey, "owner.engine_identity", QuestRuntime.FragmentTimingKey }
            .Select(key => (key, key == blocked || key == QuestRuntime.FragmentTimingKey && !stageAllowed
                ? "UNPROVEN" : "ENGINE_POLICY"))
            .ToArray());

    private static PapyrusValue Receiver(string quest) =>
        PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(quest)));

    private static ScriptSpec Caller(params string[] functions) => new("Caller",
        "Scriptname Caller\n" + string.Concat(functions));

    private static string Call(string name, string quest, string statement) =>
        $"Function {name}()\n  Quest target = QuestSource.{quest}()\n  target.{statement}\nEndFunction\n";

    private IScriptHost QuestHost(HostKind kind, EvidenceGate gate, PapyrusValue? probe, params string[] functions) =>
        QuestHost(kind, gate, probe, QuestStub(), functions);

    private IScriptHost QuestHost(HostKind kind, EvidenceGate gate, PapyrusValue? probe, ScriptSpec quest,
        params string[] functions)
    {
        var host = Track(TestHosts.Create(kind, gate, quest, SourceStub, Caller(functions)));
        host.RegisterNative(new NativeId("QuestSource", "First"), _ => Receiver(First));
        host.RegisterNative(new NativeId("QuestSource", "Second"), _ => Receiver(Second));
        host.RegisterNative(new NativeId("QuestSource", "Probe"), _ => probe ?? PapyrusValue.None);
        return host;
    }

    private static VmResult RunCaller(IScriptHost host, string function)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, function);
    }

    private static PapyrusValue UnsupportedReceiver(int kind) => kind switch
    {
        0 => Receiver(Second),
        1 => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference(First, "placed"))),
        2 => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForDynamicReference(First, "dynamic"))),
        3 => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(First, 1))),
        4 => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForRuntimeInstance(First, 1))),
        5 => PapyrusValue.FromObject(new EngineObjectReference("000999:Other.esp")),
        7 => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(First)) { Identity = "forged" }),
        _ => PapyrusValue.None,
    };

    private static void AssertStopped(IScriptHost host, VmResult result)
    {
        Assert.False(result.Completed, TestHosts.Describe(host, result));
    }

    public static IEnumerable<object[]> VoidLifecycleCases()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            yield return new object[] { host[0], "Halt", "Stop()" };
            yield return new object[] { host[0], "Restart", "Reset()" };
            yield return new object[] { host[0], "Finish", "CompleteQuest()" };
        }
    }

    public static IEnumerable<object[]> UnsupportedReceiverCases()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            for (var receiver = 0; receiver <= 7; receiver++)
            {
                yield return new object[] { host[0], receiver };
            }
        }
    }

    public static IEnumerable<object[]> ExtraArgumentCases()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            foreach (var native in new[] { QuestNative.Start, QuestNative.Stop, QuestNative.Reset, QuestNative.CompleteQuest })
            {
                yield return new object[] { host[0], native };
            }
        }
    }

    public static IEnumerable<object[]> MalformedStageCases()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            for (var shape = 0; shape <= 2; shape++)
            {
                yield return new object[] { host[0], shape };
            }
        }
    }

    [Theory]
    [MemberData(nameof(ExtraArgumentCases))]
    public void ExtraArgumentsCannotMutateQuestState(HostKind kind, QuestNative native)
    {
        var gate = Gate();
        var host = QuestHost(kind, gate, null, QuestStub(native.ToString(), $"Function {native}(Int aiExtra) native"),
            Call("Run", "First", $"{native}(7)"));
        var machine = new QuestStateMachine(gate);
        machine.Bind(host, new[] { First });
        machine.Apply(First, QuestNative.Start);

        var result = RunCaller(host, "Run");

        AssertStopped(host, result);
        Assert.Contains("needs no arguments", TestHosts.Describe(host, result), StringComparison.Ordinal);
        Assert.Equal(QuestState.Running, machine.StateOf(First));
    }

    [Theory]
    [MemberData(nameof(VoidLifecycleCases))]
    public void VoidLifecycleNativesReturnNone(HostKind kind, string function, string statement)
    {
        var gate = Gate();
        var host = QuestHost(kind, gate, null, Call("Begin", "First", "Start()"), Call(function, "First", statement));
        var machine = new QuestStateMachine(gate);
        machine.Bind(host, new[] { First });
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        Assert.True(host.RunEvent(instance, "Begin").Completed);

        var result = host.RunEvent(instance, function);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(PapyrusValueKind.None, result.Value.Kind);
    }

    [Theory]
    [MemberData(nameof(UnsupportedReceiverCases))]
    public void UnknownAndUnsupportedReceiversCannotMutateQuestState(HostKind kind, int receiverKind)
    {
        var gate = Gate();
        var host = QuestHost(kind, gate, UnsupportedReceiver(receiverKind), Call("Run", "Probe", "Start()"));
        var machine = new QuestStateMachine(gate);
        machine.Bind(host, new[] { First });
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Run");
        if (kind == HostKind.Radicle && receiverKind == 6)
        {
            Assert.True(result.Completed, TestHosts.Describe(host, result));
            Assert.Contains(((OpenCommonwealth.Services.Papyrus.Host.RadicleScriptHost)host).UnboundNatives, native => native.Script == "None" && native.Function == "Start");
        }
        else
        {
            AssertStopped(host, result);
        }

        Assert.Equal(QuestState.NotStarted, machine.StateOf(First));
    }

    [Theory]
    [MemberData(nameof(MalformedStageCases))]
    public void MalformedStageArgumentsCannotMutateQuestState(HostKind kind, int shape)
    {
        var (declaration, call) = shape switch
        {
            0 => ("Bool Function SetStage() native", "SetStage()"),
            1 => ("Bool Function SetStage(Bool abStage) native", "SetStage(True)"),
            _ => ("Bool Function SetStage(Int aiStage, Int aiExtra) native", "SetStage(20, 30)"),
        };
        var gate = Gate(stageAllowed: true);
        var host = QuestHost(kind, gate, null, QuestStub("SetStage", declaration), Call("Run", "First", call));
        var machine = new QuestStateMachine(gate);
        machine.Bind(host, new[] { First });

        var result = RunCaller(host, "Run");

        AssertStopped(host, result);
        Assert.Equal(0, machine.StageOf(First));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnAllowedStageRoutesToOnlyItsReceiver(HostKind kind)
    {
        var gate = Gate(stageAllowed: true);
        var host = QuestHost(kind, gate, null,
            "Bool Function Advance()\n  Quest target = QuestSource.Second()\n  Return target.SetStage(20)\nEndFunction\n");
        var machine = new QuestStateMachine(gate);
        machine.Bind(host, new[] { First, Second });
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Advance");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(result.Value.Flag);
        Assert.Equal(0, machine.StageOf(First));
        Assert.Equal(20, machine.StageOf(Second));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TwoKnownQuestsRouteThroughIndependentBytecodeReceivers(HostKind kind)
    {
        var gate = Gate();
        var host = QuestHost(kind, gate, null,
            Call("First", "First", "Start()"),
            Call("Second", "Second", "Start()"),
            Call("StopFirst", "First", "Stop()"));
        var machine = new QuestStateMachine(gate);
        var report = machine.Bind(host, new[] { First, Second });
        Assert.Equal(6, report.Bound);
        Assert.Equal(0, report.Blocked);
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        Assert.True(host.RunEvent(instance, "First").Completed);
        Assert.Equal(QuestState.Running, machine.StateOf(First));
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Second));
        Assert.True(host.RunEvent(instance, "Second").Completed);
        Assert.True(host.RunEvent(instance, "StopFirst").Completed);
        Assert.Equal(QuestState.Stopped, machine.StateOf(First));
        Assert.Equal(QuestState.Running, machine.StateOf(Second));
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System.Reflection;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class QuestSceneAdoptionTests : HostFixture
{
    private const string Quest = "000800:Quests.esp";

    private static readonly NativeId[] ExpectedAdopted =
    [
        new("Quest", "IsRunning"), new("Quest", "IsCompleted"), new("Quest", "GetCurrentStageID"), new("Quest", "IsStageDone"),
        new("Quest", "Stop"), new("Quest", "CompleteQuest"), new("Quest", "SetStage"), new("Quest", "SetCurrentStageID"),
        new("Quest", "SetObjectiveDisplayed"), new("Quest", "SetObjectiveCompleted"), new("Scene", "IsPlaying"), new("Scene", "Stop"),
        new("Scene", "GetOwningQuest"),
        new("Quest", "Reset"), new("Quest", "SetActive"), new("Quest", "IsActive"), new("Quest", "IsStarting"), new("Quest", "IsStopped"),
        new("Quest", "IsStopping"), new("Quest", "IsObjectiveDisplayed"), new("Quest", "IsObjectiveCompleted"), new("Quest", "IsObjectiveFailed"),
        new("Quest", "SetObjectiveFailed"), new("Quest", "CompleteAllObjectives"), new("Quest", "FailAllObjectives"), new("Quest", "Start"),
    ];

    private static readonly NativeId[] StayLegacy =
    [
        new("Scene", "Start"), new("Scene", "ForceStart"),
    ];

    private sealed class RecordingQuests(IQuestSceneService inner, List<string> calls) : IQuestSceneService
    {
        public bool IsQuestKnown(string questKey) { calls.Add("known"); return inner.IsQuestKnown(questKey); }
        public bool IsQuestRunning(string questKey) { calls.Add("running"); return inner.IsQuestRunning(questKey); }
        public bool IsQuestCompleted(string questKey) { calls.Add("completed"); return inner.IsQuestCompleted(questKey); }
        public bool IsQuestStopped(string questKey) { calls.Add("stopped"); return inner.IsQuestStopped(questKey); }
        public int GetQuestStage(string questKey) { calls.Add("stage"); return inner.GetQuestStage(questKey); }
        public bool IsQuestStageDone(string questKey, int stage) { calls.Add($"done {stage}"); return inner.IsQuestStageDone(questKey, stage); }
        public bool StartQuest(string questKey) { calls.Add("start"); return inner.StartQuest(questKey); }
        public bool ApplyQuestStart(string questKey) { calls.Add("apply-start"); return inner.ApplyQuestStart(questKey); }
        public bool StopQuest(string questKey) { calls.Add("stop"); return inner.StopQuest(questKey); }
        public bool CompleteQuest(string questKey) { calls.Add("complete"); return inner.CompleteQuest(questKey); }
        public bool SetQuestStage(string questKey, int stage) { calls.Add($"set {stage}"); return inner.SetQuestStage(questKey, stage); }

        public bool SetObjectiveDisplayed(string questKey, int objectiveIndex, bool displayed, bool force = false)
        {
            calls.Add($"displayed {objectiveIndex} {displayed} {force}");
            return inner.SetObjectiveDisplayed(questKey, objectiveIndex, displayed, force);
        }

        public bool SetObjectiveCompleted(string questKey, int objectiveIndex, bool completed)
        {
            calls.Add($"objective-completed {objectiveIndex} {completed}");
            return inner.SetObjectiveCompleted(questKey, objectiveIndex, completed);
        }

        public bool ForceAliasToReference(string questKey, string aliasName, string refKey) => inner.ForceAliasToReference(questKey, aliasName, refKey);
        public bool ClearAlias(string questKey, string aliasName) => inner.ClearAlias(questKey, aliasName);
        public bool StartScene(string sceneKey) { calls.Add("start-scene"); return inner.StartScene(sceneKey); }
        public bool StopScene(string sceneKey) { calls.Add("stop-scene"); return inner.StopScene(sceneKey); }
        public bool IsScenePlaying(string sceneKey) { calls.Add("scene-playing"); return inner.IsScenePlaying(sceneKey); }
        public string? OwningQuestOfScene(string sceneKey) { calls.Add("scene-owner"); return inner.OwningQuestOfScene(sceneKey); }
        public QuestStageStatus GetQuestStatus(string questKey) => inner.GetQuestStatus(questKey);
    }

    private sealed class EmptyWorld : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.NoLine, 0, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "");
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => false;
    }

    private sealed record Rig(RadicleScriptHost Host, GameSession Session, ScriptInstance Driver, List<string> Calls, List<string> Events);

    private static readonly ScriptSpec QuestStub = TestHosts.Stub("Quest", null, "Function Start() native");

    private static readonly ScriptSpec SourceStub = TestHosts.Stub("QuestSource", null, "Quest Function GetBare() global native", "Quest Function GetOther() global native");

    private static readonly ScriptSpec Caller = new("QuestCaller",
        "Scriptname QuestCaller\nFunction Begin()\n  QuestSource.GetBare().Start()\nEndFunction\n" +
        "Function Other()\n  QuestSource.GetOther().Start()\nEndFunction\n");

    private static readonly ScriptSpec FullQuestStub = TestHosts.Stub("Quest", null,
        "Bool Function Start() native", "Bool Function IsRunning() native", "Bool Function IsCompleted() native",
        "Int Function GetCurrentStageID() native", "Bool Function IsStageDone(Int auiStageID) native", "Function Stop() native",
        "Function CompleteQuest() native", "Bool Function SetStage(Int auiStageID) native",
        "Bool Function SetCurrentStageID(Int auiStageID) native",
        "Function SetObjectiveDisplayed(Int aiObjective, Bool abDisplayed = true, Bool abForce = false) native",
        "Function SetObjectiveCompleted(Int aiObjective, Bool abCompleted = true) native");

    private static readonly ScriptSpec SceneStub = TestHosts.Stub("Scene", null, "Bool Function IsPlaying() native", "Function Stop() native");

    private static readonly ScriptSpec FullSourceStub = TestHosts.Stub("QuestSource", null,
        "Quest Function GetBare() global native", "Quest Function GetOther() global native", "Scene Function GetScene() global native",
        "Quest Function GetForm() global native", "Scene Function GetFormScene() global native", "Scene Function GetBareScene() global native",
        "Scene Function GetPlacedScene() global native");

    private const string KeyWithoutColon = "scene-without-colon";

    private static readonly ScriptSpec SceneFormDriver = new("QuestSceneFormDriver",
        "Scriptname QuestSceneFormDriver\nBool Property FormPlaying Auto\n" +
        "Function Form()\n  FormPlaying = QuestSource.GetFormScene().IsPlaying()\n  QuestSource.GetFormScene().Stop()\nEndFunction\n" +
        "Function Bare()\n  FormPlaying = QuestSource.GetBareScene().IsPlaying()\nEndFunction\n" +
        "Function Placed()\n  FormPlaying = QuestSource.GetPlacedScene().IsPlaying()\nEndFunction\n");

    private const string FormCalls =
        "  Set10 = {0}SetStage(10)\n  Stage = {0}GetCurrentStageID()\n  Running = {0}IsRunning()\n  {0}Stop()\n  RunningAfterStop = {0}IsRunning()\n";

    private const string FormProperties = "Bool Property Set10 Auto\nInt Property Stage Auto\nBool Property Running Auto\nBool Property RunningAfterStop Auto\n";

    private static readonly ScriptSpec FormDriver = new("QuestFormDriver",
        "Scriptname QuestFormDriver\n" + FormProperties + "Function Begin()\n  QuestSource.GetForm().Start()\n" +
        FormCalls.Replace("{0}", "QuestSource.GetForm().") + "EndFunction\n");

    private static readonly ScriptSpec SelfDriver = new("QuestSelfDriver",
        "Scriptname QuestSelfDriver extends Quest\n" + FormProperties + "Function Begin()\n  Start()\n" +
        FormCalls.Replace("{0}", "") + "EndFunction\n");

    private static readonly ScriptSpec Driver = new("QuestDriver",
        "Scriptname QuestDriver\n" +
        "Bool Property Set10 Auto\nBool Property SetNegative Auto\nBool Property SetCurrent Auto\nInt Property Stage Auto\n" +
        "Bool Property Done10 Auto\nBool Property DoneNegative Auto\nBool Property Running Auto\nBool Property RunningAfterStop Auto\n" +
        "Bool Property Completed Auto\nBool Property ScenePlaying Auto\n" +
        "Function Begin()\n" +
        "  QuestSource.GetBare().Start()\n" +
        "  Set10 = QuestSource.GetBare().SetStage(10)\n" +
        "  SetNegative = QuestSource.GetBare().SetStage(0 - 5)\n" +
        "  SetCurrent = QuestSource.GetBare().SetCurrentStageID(20)\n" +
        "  Stage = QuestSource.GetBare().GetCurrentStageID()\n" +
        "  Done10 = QuestSource.GetBare().IsStageDone(10)\n" +
        "  DoneNegative = QuestSource.GetBare().IsStageDone(0 - 5)\n" +
        "  Running = QuestSource.GetBare().IsRunning()\n" +
        "  QuestSource.GetBare().SetObjectiveDisplayed(3)\n" +
        "  QuestSource.GetBare().SetObjectiveDisplayed(4, false, true)\n" +
        "  QuestSource.GetBare().SetObjectiveCompleted(3)\n" +
        "  QuestSource.GetBare().SetObjectiveCompleted(0 - 1, true)\n" +
        "  ScenePlaying = QuestSource.GetScene().IsPlaying()\n" +
        "  QuestSource.GetScene().Stop()\n" +
        "  QuestSource.GetBare().Stop()\n" +
        "  RunningAfterStop = QuestSource.GetBare().IsRunning()\n" +
        "EndFunction\n" +
        "Function Finish()\n" +
        "  QuestSource.GetBare().Start()\n" +
        "  QuestSource.GetBare().CompleteQuest()\n" +
        "  Completed = QuestSource.GetBare().IsCompleted()\n" +
        "EndFunction\n" +
        "Function Other()\n  QuestSource.GetOther().IsRunning()\nEndFunction\n" +
        "Function Query()\n  Running = QuestSource.GetBare().IsRunning()\nEndFunction\n");

    private static EvidenceGate QuestGate() =>
        TestHosts.Gate(new[] { QuestStateMachine.LifecycleKey, "owner.engine_identity", QuestRuntime.FragmentTimingKey, SceneNativeAdapters.SystemKey }
            .Select(key => (key, "ENGINE_POLICY")).ToArray());

    private GameSession Setup(out RadicleScriptHost host, out ScriptInstance caller)
    {
        var gate = QuestGate();
        host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, QuestStub, SourceStub, Caller));
        host.RegisterNative(new NativeId("QuestSource", "GetBare"), _ => PapyrusValue.FromObject(new EngineObjectReference(Quest)));
        host.RegisterNative(new NativeId("QuestSource", "GetOther"), _ => PapyrusValue.FromObject(new EngineObjectReference("000999:Quests.esp")));
        var session = new GameSession(host, gate);
        session.BindQuestNatives(new[] { Quest });
        caller = host.Attach("QuestCaller");
        Assert.True(host.Initialize(caller).Completed, caller.Failure);
        return session;
    }

    private static EngineServicesContainer Services(IQuestSceneService quests)
    {
        var simulation = new WorldQueryService();
        return new EngineServicesContainer(simulation, new WorldMutationService(simulation), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), quests,
            new AudioVisualService(), new UiMenuService());
    }

    private Rig NewRig(bool adopted, bool unprovenLifecycle = false, string script = "QuestDriver", PapyrusOwnerId? owner = null)
    {
        var gate = unprovenLifecycle
            ? TestHosts.Gate((QuestStateMachine.LifecycleKey, "UNPROVEN"), ("owner.engine_identity", "ENGINE_POLICY"),
                (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"), (SceneNativeAdapters.SystemKey, "ENGINE_POLICY"))
            : QuestGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, FullQuestStub, SceneStub, FullSourceStub, Driver, FormDriver, SelfDriver, SceneFormDriver));
        host.RegisterNative(new NativeId("QuestSource", "GetBare"), _ => PapyrusValue.FromObject(new EngineObjectReference(Quest)));
        host.RegisterNative(new NativeId("QuestSource", "GetFormScene"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(KeyWithoutColon))));
        host.RegisterNative(new NativeId("QuestSource", "GetPlacedScene"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000800:Scenes.esp", "000801:Scenes.esp"))));
        host.RegisterNative(new NativeId("QuestSource", "GetBareScene"), _ => PapyrusValue.FromObject(new EngineObjectReference(KeyWithoutColon)));
        host.RegisterNative(new NativeId("QuestSource", "GetOther"), _ => PapyrusValue.FromObject(new EngineObjectReference("000999:Quests.esp")));
        host.RegisterNative(new NativeId("QuestSource", "GetScene"), _ => PapyrusValue.FromObject(new EngineObjectReference("000700:Scenes.esp")));
        host.RegisterNative(new NativeId("QuestSource", "GetForm"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Quest))));
        var session = new GameSession(host, gate);
        session.BindQuestNatives(new[] { Quest });
        var world = new EmptyWorld();
        var scenes = new SceneRuntime(_ => null, world);
        new SceneNativeAdapters(host, gate, scenes, world, _ => { }).Bind();
        var calls = new List<string>();
        if (adopted)
        {
            var quests = new RecordingQuests(new LiveQuestSceneService(() => session, () => scenes, () => null), calls);
            Assert.Equal(ExpectedAdopted.Length,QuestSceneAdoption.Enable(host, Services(quests)));
        }
        var events = new List<string>();
        session.QuestStages.QuestStarted += quest => events.Add("started " + quest);
        session.QuestStages.QuestCompleted += quest => events.Add("completed " + quest);
        session.QuestStages.ObjectiveChanged += change => events.Add(change.ToString());
        var driver = host.Attach(script, owner: owner);
        Assert.True(host.Initialize(driver).Completed, driver.Failure);
        return new Rig(host, session, driver, calls, events);
    }

    private static string RunFormCallsAndObserve(Rig rig)
    {
        Assert.True(rig.Host.RunEvent(rig.Driver, "Begin").Completed, rig.Host.LastNativeFailure);
        var properties = new[] { "Set10", "Stage", "Running", "RunningAfterStop" }
            .Select(name => rig.Host.TryReadScalarProperty(rig.Driver, name, out var value) ? $"{name}={value}" : $"{name}=unreadable");
        var machine = rig.Session.QuestStages;
        return string.Join("|", properties) + $"|state={machine.StateOf(Quest)}|stage={machine.StageOf(Quest)}|changes={machine.StageChanges}|events={string.Join(";", rig.Events)}";
    }

    private static string RunAndObserve(Rig rig)
    {
        Assert.True(rig.Host.RunEvent(rig.Driver, "Begin").Completed, rig.Host.LastNativeFailure);
        Assert.True(rig.Host.RunEvent(rig.Driver, "Finish").Completed, rig.Host.LastNativeFailure);
        var properties = new[] { "Set10", "SetNegative", "SetCurrent", "Stage", "Done10", "DoneNegative", "Running", "RunningAfterStop", "Completed", "ScenePlaying" }
            .Select(name => rig.Host.TryReadScalarProperty(rig.Driver, name, out var value) ? $"{name}={value}" : $"{name}=unreadable");
        var machine = rig.Session.QuestStages;
        var objectives = machine.ObjectivesOf(Quest).OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}:{pair.Value}");
        return string.Join("|", properties) + $"|state={machine.StateOf(Quest)}|stage={machine.StageOf(Quest)}|changes={machine.StageChanges}" +
            $"|done10={machine.StageDone(Quest, 10)}|doneNeg={machine.StageDone(Quest, -5)}|objectives={string.Join(",", objectives)}|events={string.Join(";", rig.Events)}";
    }

    [Fact]
    public void TheAdoptedSetIsExactlyTheListedQuestAndSceneNatives()
    {
        Assert.Equal(ExpectedAdopted.Select(native => native.ToString()).Order(), QuestSceneNativeAdapters.Adopted.Select(native => native.ToString()).Order());
        Assert.DoesNotContain(CoreServiceNativeAdapters.Adopted, native => native.Script is "Quest" or "Scene");
        foreach (var native in StayLegacy) Assert.DoesNotContain(native, QuestSceneNativeAdapters.Adopted);
        var generated = typeof(QuestSceneNativeAdapters).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(method => method.GetCustomAttribute<PapyrusNativeAttribute>())
            .Where(attribute => attribute is not null)
            .Select(attribute => new NativeId(attribute!.ScriptName, attribute.FunctionName).ToString());
        Assert.Equal(ExpectedAdopted.Select(native => native.ToString()).Order(), generated.Order());
        var coreGenerated = typeof(CoreServiceNativeAdapters).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(method => method.GetCustomAttribute<PapyrusNativeAttribute>())
            .Where(attribute => attribute is { ScriptName: "Quest" or "Scene" });
        Assert.Empty(coreGenerated);
    }

    [Fact]
    public void TheAdoptedNativesAnswerAndChangeStateLikeTheLegacyNativesAndReachTheService()
    {
        var legacyRig = NewRig(false);
        var adoptedRig = NewRig(true);
        using var legacySession = legacyRig.Session;
        using var adoptedSession = adoptedRig.Session;

        var legacyResult = RunAndObserve(legacyRig);
        var adoptedResult = RunAndObserve(adoptedRig);

        Assert.Equal(legacyResult, adoptedResult);
        Assert.Contains("state=Running", adoptedResult);
        Assert.Contains("Completed=True", adoptedResult);
        Assert.Contains("SetNegative=True", adoptedResult);
        Assert.Contains("DoneNegative=True", adoptedResult);
        Assert.Contains("Stage=20", adoptedResult);
        Assert.Empty(legacyRig.Calls);
        Assert.Equal(
            ["known", "apply-start", "known", "set 10", "known", "set -5", "known", "set 20", "known", "stage", "known", "done 10", "known", "done -5", "known", "running",
             "known", "displayed 3 True False", "known", "displayed 4 False True", "known", "objective-completed 3 True", "known", "objective-completed -1 True",
             "scene-playing", "stop-scene", "known", "stop", "known", "running", "known", "apply-start", "known", "complete", "known", "completed"],
            adoptedRig.Calls);
    }

    [Fact]
    public void SceneGetOwningQuestReturnsFormOwnedQuestThroughTheServiceOnceAdopted()
    {
        const string knownScene = "000700:Scenes.esp";
        const string missingScene = "000701:Scenes.esp";
        (string Seen, string[] Calls) Run(bool adopted)
        {
            var gate = QuestGate();
            var seen = new List<string>();
            var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
                FullQuestStub,
                TestHosts.Stub("Scene", null, "Function Start() native", "Function ForceStart() native", "Function Stop() native",
                    "Bool Function IsPlaying() native", "Quest Function GetOwningQuest() native"),
                TestHosts.Stub("Probe", null, "Scene Function SceneOf(Int i) global native", "Function Seen(Quest q) global native"),
                new ScriptSpec("SceneOwnerDriver", "Scriptname SceneOwnerDriver\nFunction Go()\n  Probe.Seen(Probe.SceneOf(0).GetOwningQuest())\n  Probe.Seen(Probe.SceneOf(1).GetOwningQuest())\nEndFunction\n")));
            host.RegisterNative(new NativeId("Probe", "SceneOf"), arguments => PapyrusValue.FromObject(new EngineObjectReference(arguments[0].Integer == 0 ? knownScene : missingScene)));
            host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
            {
                seen.Add(arguments[0].Reference is EngineObjectReference form ? $"{form.Identity}|{form.Owner?.Key}|{form.ScriptType}" : "none");
                return PapyrusValue.None;
            });
            using var session = new GameSession(host, gate);
            var world = new EmptyWorld();
            var scenes = new SceneRuntime(key => key == knownScene ? new SceneDef(key, Quest, Array.Empty<ScenePhaseDef>(), Array.Empty<SceneActionDef>(), null, null) : null, world);
            new SceneNativeAdapters(host, gate, scenes, world, _ => { }).Bind();
            var calls = new List<string>();
            if (adopted)
            {
                var quests = new RecordingQuests(new LiveQuestSceneService(() => session, () => scenes, () => null), calls);
                Assert.Equal(3, QuestSceneAdoption.Enable(host, Services(quests)));
            }
            var driver = host.Attach("SceneOwnerDriver");
            Assert.True(host.Initialize(driver).Completed, driver.Failure);
            Assert.True(host.RunEvent(driver, "Go").Completed, host.LastNativeFailure);
            return (string.Join(";", seen), calls.ToArray());
        }

        var legacy = Run(false);
        var adopted = Run(true);

        Assert.Equal(legacy.Seen, adopted.Seen);
        Assert.Equal($"{PapyrusOwnerId.ForForm(Quest).Key}|{PapyrusOwnerId.ForForm(Quest).Key}|;none", adopted.Seen);
        Assert.Empty(legacy.Calls);
        Assert.Equal(["scene-owner", "scene-owner"], adopted.Calls);
    }

    [Theory]
    [InlineData("QuestFormDriver", false)]
    [InlineData("QuestSelfDriver", true)]
    public void AFormOwnerReceiverAndAQuestScriptCallingANativeOnItselfBehaveLikeTheLegacyNatives(string script, bool owned)
    {
        PapyrusOwnerId? owner = owned ? PapyrusOwnerId.ForForm(Quest) : null;
        var legacyRig = NewRig(false, script: script, owner: owner);
        var adoptedRig = NewRig(true, script: script, owner: owner);
        using var legacySession = legacyRig.Session;
        using var adoptedSession = adoptedRig.Session;

        var legacyResult = RunFormCallsAndObserve(legacyRig);
        var adoptedResult = RunFormCallsAndObserve(adoptedRig);

        Assert.Equal(legacyResult, adoptedResult);
        Assert.Contains("Set10=True", adoptedResult);
        Assert.Contains("Stage=10", adoptedResult);
        Assert.Empty(legacyRig.Calls);
        Assert.Equal(["known", "apply-start", "known", "set 10", "known", "stage", "known", "running", "known", "stop", "known", "running"], adoptedRig.Calls);
    }

    [Fact]
    public void QuestNativesBoundAfterTheFirstEnableStayLegacyUntilTheSecondEnableOverlaysThem()
    {
        var gate = QuestGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, FullQuestStub, SceneStub, FullSourceStub, Driver, FormDriver, SelfDriver));
        host.RegisterNative(new NativeId("QuestSource", "GetBare"), _ => PapyrusValue.FromObject(new EngineObjectReference(Quest)));
        using var session = new GameSession(host, gate);
        var calls = new List<string>();
        var services = Services(new RecordingQuests(new LiveQuestSceneService(() => session, () => null, () => null), calls));

        Assert.Equal(0, QuestSceneAdoption.Enable(host, services));
        session.BindQuestNatives(new[] { Quest });
        var driver = host.Attach("QuestDriver");
        Assert.True(host.Initialize(driver).Completed, driver.Failure);
        Assert.True(host.RunEvent(driver, "Query").Completed, host.LastNativeFailure);
        Assert.Empty(calls);

        Assert.Equal(ExpectedAdopted.Count(native => native.Script == "Quest"), QuestSceneAdoption.Enable(host, services));
        Assert.True(host.RunEvent(driver, "Query").Completed, host.LastNativeFailure);
        Assert.Equal(["known", "running"], calls);
    }

    [Fact]
    public void AnAdoptedQuestNativeOnAQuestOutsideTheOwnerSetFailsTheThreadLikeTheLegacyNative()
    {
        foreach (var adopted in new[] { false, true })
        {
            var rig = NewRig(adopted);
            using var session = rig.Session;
            var run = rig.Host.RunEvent(rig.Driver, "Other");
            Assert.False(run.Completed);
            Assert.Contains("known Quest form owner", TestHosts.Describe(rig.Host, run) + rig.Host.LastNativeFailure, StringComparison.Ordinal);
            Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf("000999:Quests.esp"));
        }
    }

    [Fact]
    public void AnUnprovenLifecycleRowStillBindsAndOverlaysEveryAdoptedNativeLikeTheLegacyNatives()
    {
        foreach (var adopted in new[] { false, true })
        {
            var rig = NewRig(adopted, unprovenLifecycle: true);
            using var session = rig.Session;
            Assert.True(rig.Host.IsNativeRegistered(new NativeId("Quest", "IsRunning")));
            Assert.True(rig.Host.IsNativeRegistered(new NativeId("Quest", "Stop")));
            Assert.True(rig.Host.RunEvent(rig.Driver, "Query").Completed, rig.Host.LastNativeFailure);
            Assert.Equal(adopted ? new[] { "known", "running" } : Array.Empty<string>(), rig.Calls);
        }
    }

    [Fact]
    public void ASceneNativeRefusesAReceiverThatIsNotAFormKey()
    {
        var quests = new LiveQuestSceneService(() => null, () => null, () => null);
        foreach (var key in new[] { "scene", "000700:Scenes.esp#1" })
        {
            var receiver = EngineValue.FromReference(new EngineRefHandle(key));
            Assert.Equal(RefusalReason.InvalidArgument, Assert.Throws<UnimplementedNativeException>(() => QuestSceneNativeAdapters.IsScenePlaying(quests, receiver)).Reason);
            Assert.Equal(RefusalReason.InvalidArgument, Assert.Throws<UnimplementedNativeException>(() => QuestSceneNativeAdapters.StopScene(quests, receiver)).Reason);
        }
        Assert.False(QuestSceneNativeAdapters.IsScenePlaying(quests, EngineValue.FromReference(new EngineRefHandle("000700:Scenes.esp"))));
        Assert.False(QuestSceneNativeAdapters.IsScenePlaying(quests, EngineValue.FromReference(new EngineRefHandle("scene", FormOwner: true))));
    }

    [Fact]
    public void ASceneNativeOnAFormOwnerKeyWithoutAColonRunsLikeTheLegacyNativeWhileABareIdentityWithoutOneFailsOnBothPaths()
    {
        var legacyRig = NewRig(false, script: "QuestSceneFormDriver");
        var adoptedRig = NewRig(true, script: "QuestSceneFormDriver");
        using var legacySession = legacyRig.Session;
        using var adoptedSession = adoptedRig.Session;

        foreach (var rig in new[] { legacyRig, adoptedRig })
        {
            Assert.True(rig.Host.RunEvent(rig.Driver, "Form").Completed, rig.Host.LastNativeFailure);
            Assert.True(rig.Host.TryReadScalarProperty(rig.Driver, "FormPlaying", out var playing));
            Assert.Equal("False", $"{playing}");
        }
        Assert.Empty(legacyRig.Calls);
        Assert.Equal(["scene-playing", "stop-scene"], adoptedRig.Calls);

        adoptedRig.Calls.Clear();
        foreach (var rig in new[] { legacyRig, adoptedRig })
        {
            Assert.False(rig.Host.RunEvent(rig.Driver, "Bare").Completed);
        }
        Assert.Empty(adoptedRig.Calls);
    }

    [Fact]
    public void ASceneNativeOnAPlacedReferenceReceiverFailsTheThreadOnBothPathsWithNoServiceCall()
    {
        foreach (var adopted in new[] { false, true })
        {
            var rig = NewRig(adopted, script: "QuestSceneFormDriver");
            using var session = rig.Session;
            Assert.False(rig.Host.RunEvent(rig.Driver, "Placed").Completed);
            Assert.Contains("not a form", rig.Host.LastNativeFailure, StringComparison.Ordinal);
            Assert.Empty(rig.Calls);
        }
    }

    [Fact]
    public void TheSceneAdapterRefusesAnOwnerThatIsNotAFormAndAcceptsAFormOwnerKeyWithoutAColon()
    {
        var quests = new LiveQuestSceneService(() => null, () => null, () => null);
        var other = EngineValue.FromReference(new EngineRefHandle("000800:Scenes.esp", FormOwner: false));
        Assert.Equal(RefusalReason.InvalidArgument, Assert.Throws<UnimplementedNativeException>(() => QuestSceneNativeAdapters.IsScenePlaying(quests, other)).Reason);
        Assert.Equal(RefusalReason.InvalidArgument, Assert.Throws<UnimplementedNativeException>(() => QuestSceneNativeAdapters.StopScene(quests, other)).Reason);
        Assert.False(QuestSceneNativeAdapters.IsScenePlaying(quests, EngineValue.FromReference(new EngineRefHandle(KeyWithoutColon, FormOwner: true))));
    }

    [Fact]
    public void TheDefaultQuestKnownAnswerRefusesWithAMissingServiceAndTheAdapterPropagatesIt()
    {
        var receiver = EngineValue.FromReference(new EngineRefHandle(Quest));
        var refusal = Assert.Throws<UnimplementedNativeException>(() => QuestSceneNativeAdapters.IsRunning(new QuestSceneService(), receiver));
        Assert.Equal(RefusalReason.MissingService, refusal.Reason);
        var invalid = Assert.Throws<UnimplementedNativeException>(() => QuestSceneNativeAdapters.IsRunning(new QuestSceneService(), EngineValue.None));
        Assert.Equal(RefusalReason.InvalidArgument, invalid.Reason);
    }

    [Fact]
    public void TheLegacyQuestStartAppliesToAQuestWithNoStartupRowWhereTheServiceRefuses()
    {
        using var legacy = Setup(out var host, out var caller);
        Assert.True(host.RunEvent(caller, "Begin").Completed, host.LastNativeFailure);
        Assert.Equal(QuestState.Running, legacy.QuestStages.StateOf(Quest));

        using var live = Setup(out _, out _);
        var service = new LiveQuestSceneService(() => live, () => null, () => null);
        Assert.False(service.StartQuest(Quest));
        Assert.Equal(QuestState.NotStarted, live.QuestStages.StateOf(Quest));
    }

    [Fact]
    public void TheLegacyQuestNativeFailsForAQuestOutsideTheOwnerSetWhereTheServiceAnswersFalse()
    {
        using var session = Setup(out var host, out var caller);
        var run = host.RunEvent(caller, "Other");
        Assert.False(run.Completed);
        Assert.Contains("known Quest form owner", TestHosts.Describe(host, run) + host.LastNativeFailure, StringComparison.Ordinal);
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf("000999:Quests.esp"));

        var service = new LiveQuestSceneService(() => session, () => null, () => null);
        Assert.False(service.StartQuest("000999:Quests.esp"));
        Assert.False(service.IsQuestRunning("000999:Quests.esp"));
        Assert.Equal(0, service.GetQuestStage("000999:Quests.esp"));
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System.Text;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;
using GeSaveContainer = OpenCommonwealth.Services.GeSaveContainer;
using GeSaveStatus = OpenCommonwealth.Services.GeSaveStatus;
using OpenCommonwealth.Services.Papyrus.Session;

public sealed class QuestScriptSaveTests : HostFixture
{
    private const string Quest = "000800:QuestProbe.esp";
    private const string Direct = "000801:QuestProbe.esp";
    private const string Second = "000802:QuestProbe.esp";
    private const string Decoy = "000700:QuestProbe.esp";

    private static readonly ScriptSpec StateScript = TestHosts.Stub("StateScript", null,
        "Struct Pair\n  Int A\n  String B\nEndStruct",
        "Function GoToState(String asNewState) native",
        "Int Property Count Auto",
        "Int[] Property Items Auto",
        "Pair Property Snap Auto",
        "StateScript Property Friend Auto",
        "Form Property Target Auto",
        "Form Function Pick() global native",
        "String Function Describe(Form subject) global native",
        "Function Fill()\n  Items = new Int[3]\n  Items[0] = 4\n  Items[1] = 5\n  Items[2] = 6\n  Snap = new Pair\n  Snap.A = 9\n  Snap.B = \"nine\"\n  Count = 3\nEndFunction",
        "Function GoBusy()\n  GoToState(\"Busy\")\nEndFunction",
        "State Busy\n  Function OnX()\n  EndFunction\nEndState",
        "Function Grab()\n  Target = Pick()\nEndFunction",
        "Int Function ReadA()\n  Return Snap.A\nEndFunction",
        "String Function ReadB()\n  Return Snap.B\nEndFunction",
        "Int Function ReadItem(Int index)\n  Return Items[index]\nEndFunction",
        "String Function Who()\n  Return Describe(Target)\nEndFunction");

    private static readonly ScriptSpec[] Scripts =
    {
        TestHosts.Stub("ScriptObject"),
        TestHosts.Stub("Form"),
        StateScript,
        TestHosts.Stub("QuestScript", null,
            "Int Property Count Auto",
            "Float Property SignedZero Auto",
            "Bool Property Flag Auto",
            "String Property Text Auto",
            "Form Property Link Auto",
            "Int Property Level = 7 Auto",
            "Bool Property Armed Auto",
            "Int Property Total Auto",
            "String Property Label Auto",
            "Function OnInit()\nEndFunction",
            "Function Bump()\n  Count = Count + 5\n  SignedZero = 2.5\n  Flag = true\n  Text = \"bumped\"\n  Level = Level + 1\n  Armed = true\n  Total = Total + 3\n  Label = \"set\"\nEndFunction"),
    };

    private static QuestStartupInput Holder(string quest)
    {
        var input = QuestStartupBindingTests.Input();
        return input with { Quest = quest, Scripts = new[] { "StateScript" }, Metadata = input.Metadata! with { ScriptProperties = Array.Empty<QuestStartupProperty>() } };
    }

    private static QuestStartupInput Scalar(string quest = Quest)
    {
        var input = QuestStartupBindingTests.Input();
        return input with
        {
            Quest = quest,
            Metadata = input.Metadata! with { ScriptProperties = input.Metadata.ScriptProperties.Take(4).ToArray() },
        };
    }

    private GameSession Started(params QuestStartupInput[] startup) => StartedWith(Scripts, startup);

    private GameSession StartedWith(ScriptSpec[] scripts, params QuestStartupInput[] startup)
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate, scripts)), gate, startup);
        var result = session.StartNewGame();
        Assert.True(result.Applied, string.Join("; ", result.Reasons));
        return session;
    }

    private static ScriptInstance Only(GameSession session, string quest = Quest) => Assert.Single(session.Quests.InstancesFor(quest));

    private static Dictionary<string, object> Values(GameSession session, string quest = Quest) =>
        ((RadicleScriptHost)session.Host).ReadScalarProperties(Only(session, quest)).ToDictionary(property => property.Name, property => property.Value);

    private static void Bump(GameSession session, string quest = Quest) => Assert.True(session.Host.RunEvent(Only(session, quest), "Bump").Completed);

    private static QuestScriptRestoreReport RoundTrip(GameSession from, GameSession to) =>
        QuestScriptSave.Restore(QuestScriptSave.Read(QuestScriptSave.Sections(from.Quests, from.Host)), to.Quests, to.Host);

    private static string Doc(string quests, string version = "1") => "{\"version\":" + version + ",\"quests\":[" + quests + "]}";

    private const string GoodQuest = "{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[{\"name\":\"N\",\"type\":\"Int\",\"value\":1}]}]}";

    [Fact]
    public void ThePropertiesAScriptChangedAreReadBackAndRestoredIntoAFreshSession()
    {
        var before = Started(Scalar());
        Assert.Equal(17, Values(before)["Count"]);
        Bump(before);
        var played = Values(before);
        Assert.Equal(22, played["Count"]);

        var after = Started(Scalar());
        Assert.Equal(17, Values(after)["Count"]);
        var report = RoundTrip(before, after);

        Assert.Equal(played.Count, report.Written);
        Assert.Equal(0, report.Reset + report.DroppedQuests + report.DroppedScripts + report.DroppedProperties + report.NotInSave);
        Assert.Equal(played, Values(after));
        Bump(after);
        Assert.Equal(27, Values(after)["Count"]);
    }

    [Fact]
    public void AConditionReadsTheScriptVariableNowAndACopyKeepsTheValueItWasTakenAt()
    {
        var session = Started(Scalar());
        Assert.True(OpenCommonwealth.Services.Papyrus.Scenes.FormKeyComparer.TryParseKey(Quest, out var quest));
        Assert.True(OpenCommonwealth.Services.Papyrus.Scenes.FormKeyComparer.TryParseKey(Decoy, out var other));
        var live = OpenCommonwealth.Services.Dialogue.SessionQuestState.From(session);
        var frozen = new OpenCommonwealth.Services.Dialogue.FrozenQuestState(session.QuestStages.Capture(), OpenCommonwealth.Services.Papyrus.Quest.QuestScriptVariables.Capture(session.Host));

        Bump(session);

        Assert.Equal(22, live.Variable(quest, "::Count_var"));
        Assert.Equal(17, frozen.Variable(quest, "::Count_var"));
        Assert.Equal(7, frozen.Variable(quest, "level"));
        Assert.Equal(8, live.Variable(quest, "level"));
        Assert.Null(frozen.Variable(quest, "Text"));
        Assert.Null(live.Variable(quest, "Missing"));
        Assert.Equal(0, frozen.Variable(other, "Count"));
        Assert.Equal(0, live.Variable(other, "Count"));
        Assert.Null(OpenCommonwealth.Services.Papyrus.Quest.QuestScriptVariables.Capture(null).Value(other, "Count"));
        Assert.Null(OpenCommonwealth.Services.Papyrus.Quest.QuestScriptVariables.Live(null, other, "Count"));
    }

    [Fact]
    public void ObjectPropertiesAreNotCapturedAndNeverAppearInTheSection()
    {
        var session = Started(Scalar());
        var names = QuestScriptSave.Capture(session.Quests, session.Host).Quests.Single().Scripts.Single().Properties.Select(property => property.Name);
        Assert.Equal(new[] { "Count", "Flag", "SignedZero", "Text" }, names.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("Link", Encoding.UTF8.GetString(QuestScriptSave.Sections(session.Quests, session.Host)[QuestScriptSave.SectionName]));
    }

    [Fact]
    public void ADirectPathQuestIsRecordedAsStartedWithNoPropertiesCaptured()
    {
        var session = Started(Scalar(), QuestStartupBindingTests.Input() with { Quest = Direct });
        Assert.False(session.Quests.IsLifecycle(Direct));
        var snapshot = QuestScriptSave.Capture(session.Quests, session.Host);
        Assert.Equal(new[] { Quest, Direct }, snapshot.Quests.Select(entry => entry.Quest));
        Assert.Empty(snapshot.Quests.Single(entry => entry.Quest == Direct).Scripts);
    }

    [Fact]
    public void AQuestTheSessionNeverStartedIsDroppedAndLeavesTheRestAlone()
    {
        var saved = Started(Scalar(), Scalar("000802:QuestProbe.esp"));
        Bump(saved);
        Bump(saved, "000802:QuestProbe.esp");
        var loaded = Started(Scalar());

        var report = RoundTrip(saved, loaded);

        Assert.Equal(1, report.DroppedQuests);
        Assert.Equal(Values(saved).Count, report.Written);
        Assert.Equal(22, Values(loaded)["Count"]);
    }

    [Fact]
    public void AStartedQuestMissingFromTheSaveKeepsItsStartupValuesAndIsCounted()
    {
        var saved = Started(Scalar());
        var loaded = Started(Scalar(), Scalar("000802:QuestProbe.esp"));
        Bump(loaded, "000802:QuestProbe.esp");

        var report = RoundTrip(saved, loaded);

        Assert.Equal(1, report.NotInSave);
        Assert.Equal(22, Values(loaded, "000802:QuestProbe.esp")["Count"]);
    }

    [Fact]
    public void AScriptOrPropertyTheLoadedScriptsNoLongerDeclareIsDroppedWithoutBlockingTheRest()
    {
        var session = Started(Scalar());
        Bump(session);
        var snapshot = new QuestScriptSnapshot(new[]
        {
            new QuestScriptEntry(Quest, new[]
            {
                new QuestScriptInstance("QuestScript", new[]
                {
                    new QuestScriptProperty("Count", "Int", 99),
                    new QuestScriptProperty("Removed", "Int", 1),
                    new QuestScriptProperty("Text", "Int", 7),
                    new QuestScriptProperty("Link", "String", "x"),
                }),
                new QuestScriptInstance("GoneScript", new[] { new QuestScriptProperty("Count", "Int", 5) }),
            }),
        });

        var report = QuestScriptSave.Restore(snapshot, session.Quests, session.Host);

        Assert.Equal(1, report.Written);
        Assert.Equal(6, report.Reset);
        Assert.Equal(1, report.DroppedScripts);
        Assert.Equal(4, report.DroppedProperties);
        var values = Values(session);
        Assert.Equal(99, values["Count"]);
        Assert.Equal("bumped", values["Text"]);
        Assert.Equal(false, values["Flag"]);
        Assert.Equal(7, values["Level"]);
    }

    [Fact]
    public void ANegativeZeroFloatKeepsItsSignThroughTheSection()
    {
        var before = Started(Scalar());
        var after = Started(Scalar());
        Bump(after);
        Assert.Equal(2.5f, Values(after)["SignedZero"]);

        RoundTrip(before, after);

        Assert.Equal(BitConverter.SingleToInt32Bits(-0.0f), BitConverter.SingleToInt32Bits((float)Values(after)["SignedZero"]));
    }

    [Fact]
    public void APropertyTheSaveNeverMentionedIsResetToItsInitialValueOnAQuickload()
    {
        var session = Started(Scalar());
        var snapshot = QuestScriptSave.Read(QuestScriptSave.Sections(session.Quests, session.Host));
        Bump(session);
        Assert.Equal(8, Values(session)["Level"]);
        Assert.Equal(true, Values(session)["Armed"]);

        var report = QuestScriptSave.Restore(snapshot, session.Quests, session.Host);

        var values = Values(session);
        Assert.Equal(7, values["Level"]);
        Assert.Equal(false, values["Armed"]);
        Assert.Equal(0, values["Total"]);
        Assert.Equal("", values["Label"]);
        Assert.Equal(17, values["Count"]);
        Assert.Equal(4, report.Written);
        Assert.Equal(4, report.Reset);
    }

    [Fact]
    public void AFailedWritePutsTheEarlierWritesBackAndRethrows()
    {
        var session = Started(Scalar());
        Bump(session);
        var snapshot = new QuestScriptSnapshot(new[]
        {
            new QuestScriptEntry(Quest, new[]
            {
                new QuestScriptInstance("QuestScript", new[]
                {
                    new QuestScriptProperty("Count", "Int", 99),
                    new QuestScriptProperty("Flag", "Bool", new object()),
                }),
            }),
        });
        var before = Values(session);

        Assert.Throws<ArgumentException>(() => QuestScriptSave.Restore(snapshot, session.Quests, session.Host));

        Assert.Equal(before, Values(session));
    }

    [Fact]
    public void TheRestoreLineIsSilentOnlyWhenEveryCountIsZero()
    {
        Assert.Null(new QuestScriptRestoreReport(0, 0, 0, 0, 0, 0).ToLine());
        Assert.Contains("2 started quest(s) not in the save", new QuestScriptRestoreReport(0, 0, 0, 0, 0, 2).ToLine());
        Assert.Contains("reset 3", new QuestScriptRestoreReport(0, 3, 0, 0, 0, 0).ToLine());
    }

    [Fact]
    public void ASessionWithoutAStartedQuestWritesNoSectionAndAMissingSectionReadsAsEmpty()
    {
        Assert.Empty(QuestScriptSave.Sections(null, null));
        Assert.Empty(QuestScriptSave.Sections(new QuestRuntime(QuestStartupBindingTests.Gate()), null));
        Assert.True(QuestScriptSave.Read(new Dictionary<string, byte[]>()).IsEmpty);
    }

    [Fact]
    public void TheSectionTextIsPinned()
    {
        var session = Started(Scalar());
        var text = Encoding.UTF8.GetString(QuestScriptSave.Sections(session.Quests, session.Host)[QuestScriptSave.SectionName]);
        const string expected = "{\n  \"version\": 1,\n  \"quests\": [\n    {\n      \"quest\": \"000800:QuestProbe.esp\",\n      \"scripts\": [\n        {\n          \"script\": \"QuestScript\",\n          \"properties\": [\n" +
            "            {\n              \"name\": \"Count\",\n              \"type\": \"Int\",\n              \"value\": 17\n            },\n" +
            "            {\n              \"name\": \"Flag\",\n              \"type\": \"Bool\",\n              \"value\": false\n            },\n" +
            "            {\n              \"name\": \"SignedZero\",\n              \"type\": \"Float\",\n              \"value\": -0\n            },\n" +
            "            {\n              \"name\": \"Text\",\n              \"type\": \"String\",\n              \"value\": \"a text\"\n            }\n" +
            "          ]\n        }\n      ]\n    }\n  ]\n}";
        Assert.Equal(expected, text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"quests\":[]}")]
    [InlineData("{\"version\":\"1\",\"quests\":[]}")]
    [InlineData("{\"version\":2,\"quests\":[]}")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":1,\"version\":1,\"quests\":[]}")]
    public void AMalformedEnvelopeIsRefused(string json) => Assert.Throws<FormatException>(() => QuestScriptSave.Deserialize(json));

    [Theory]
    [InlineData("1")]
    [InlineData("{\"scripts\":[]}")]
    [InlineData("{\"quest\":\"\",\"scripts\":[]}")]
    [InlineData("{\"quest\":\"q\"}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[1]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"properties\":[]}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\"}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[]},{\"script\":\"s\",\"properties\":[]}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[1]}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[{\"name\":\"N\",\"type\":\"Int\",\"value\":1},{\"name\":\"n\",\"type\":\"Int\",\"value\":1}]}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[{\"name\":\"N\",\"type\":\"Object\",\"value\":1}]}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[{\"name\":\"N\",\"type\":\"int\",\"value\":1}]}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[{\"name\":\"N\",\"type\":\"Int\",\"value\":1.5}]}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[{\"name\":\"N\",\"type\":\"Int\",\"value\":3000000000}]}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[{\"name\":\"N\",\"type\":\"Int\",\"value\":\"1\"}]}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[{\"name\":\"N\",\"type\":\"Int\"}]}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[{\"name\":\"N\",\"type\":\"Float\",\"value\":1e999}]}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[{\"name\":\"N\",\"type\":\"Bool\",\"value\":1}]}]}")]
    [InlineData("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[{\"name\":\"N\",\"type\":\"String\",\"value\":null}]}]}")]
    public void AMalformedQuestEntryIsRefused(string entry) => Assert.Throws<FormatException>(() => QuestScriptSave.Deserialize(Doc(entry)));

    [Fact]
    public void ADuplicateQuestIsRefused() => Assert.Throws<FormatException>(() => QuestScriptSave.Deserialize(Doc(GoodQuest + "," + GoodQuest)));

    [Fact]
    public void AWellFormedEntryDecodesEveryType()
    {
        var snapshot = QuestScriptSave.Deserialize(Doc("{\"quest\":\"q\",\"scripts\":[{\"script\":\"S\",\"properties\":[" +
            "{\"name\":\"I\",\"type\":\"Int\",\"value\":-5},{\"name\":\"F\",\"type\":\"Float\",\"value\":0.5},{\"name\":\"B\",\"type\":\"Bool\",\"value\":true},{\"name\":\"T\",\"type\":\"String\",\"value\":\"\"}]}]}"));
        var properties = snapshot.Quests.Single().Scripts.Single().Properties;
        Assert.Equal(new object[] { -5, 0.5f, true, "" }, properties.Select(property => property.Value));
    }

    [Fact]
    public void ANonFiniteFloatCannotBeWritten() =>
        Assert.Throws<FormatException>(() => QuestScriptSave.Serialize(new QuestScriptSnapshot(new[]
        {
            new QuestScriptEntry("q", new[] { new QuestScriptInstance("S", new[] { new QuestScriptProperty("N", "Float", float.NaN) }) }),
        })));

    [Fact]
    public void AValueOfTheWrongClrTypeCannotBeWritten() =>
        Assert.Throws<FormatException>(() => QuestScriptSave.Serialize(new QuestScriptSnapshot(new[]
        {
            new QuestScriptEntry("q", new[] { new QuestScriptInstance("S", new[] { new QuestScriptProperty("N", "Int", "text") }) }),
        })));

    private GameSession Holders(params string[] quests) => Started(quests.Select(Holder).ToArray());

    private static RadicleScriptHost Radicle(GameSession session) => (RadicleScriptHost)session.Host;

    private static ulong IdOf(GameSession session, string quest) => Only(session, quest).HostId;

    private static object? Prop(GameSession session, string quest, string name) =>
        Radicle(session).Runtime.TryGetProperty(IdOf(session, quest), name, out var value) ? value : null;

    private static PapyrusValue Call(GameSession session, string quest, string function, params PapyrusValue[] arguments)
    {
        var result = session.Host.RunEvent(Only(session, quest), function, arguments);
        Assert.True(result.Completed, result.Message ?? result.Reason.ToString());
        return result.Value;
    }

    private static void Link(GameSession session, string quest, string other) =>
        Radicle(session).Runtime.SetVariable(IdOf(session, quest), "::Friend_var", new Radicle.Interop.PapyrusObjectRef(IdOf(session, other), "StateScript", ""));

    private static Dictionary<string, byte[]> Saved(GameSession session)
    {
        var sections = QuestScriptSave.Sections(session.Quests, session.Host).ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var (name, payload) in PapyrusStateSave.Sections(session.Host)) sections[name] = payload;
        return sections;
    }

    private static PapyrusStateRestoreReport Load(IReadOnlyDictionary<string, byte[]> sections, GameSession to)
    {
        var report = PapyrusStateSave.Restore(PapyrusStateSave.Read(sections)!, to.Host);
        QuestScriptSave.Restore(QuestScriptSave.Read(sections), to.Quests, to.Host);
        return report;
    }

    private static void RegisterEngineNatives(GameSession session, Func<string> pick)
    {
        session.Host.RegisterNative(new NativeId("StateScript", "Pick"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(pick()))));
        session.Host.RegisterNative(new NativeId("StateScript", "Describe"), arguments => PapyrusValue.FromString(((EngineObjectReference)arguments[0].Reference!).Identity));
    }

    [Fact]
    public void ObjectArrayAndStructPropertiesRoundTripIntoAFreshSessionWithDifferentHandles()
    {
        var before = Holders(Decoy, Quest, Second);
        Call(before, Quest, "Fill");
        Link(before, Quest, Second);
        var sections = Saved(before);
        Assert.Contains(PapyrusStateSave.SectionName, sections.Keys);

        var after = Holders(Quest, Second);
        Assert.NotEqual(IdOf(before, Quest), IdOf(after, Quest));
        Assert.NotEqual(IdOf(before, Second), IdOf(after, Second));
        Assert.Null(Prop(after, Quest, "Items"));
        var report = Load(sections, after);

        Assert.Null(report.Refused);
        Assert.Equal((2, 1, 0), (report.Instances, report.SkippedInstances, report.UnboundReferences));
        Assert.Equal(3, Prop(after, Quest, "Count"));
        Assert.Equal(new object?[] { 4, 5, 6 }, ((IEnumerable<object?>)Prop(after, Quest, "Items")!).ToArray());
        Assert.Equal(IdOf(after, Second), ((Radicle.Interop.PapyrusObjectRef)Prop(after, Quest, "Friend")!).Handle);
        Assert.Equal(9, Call(after, Quest, "ReadA").Integer);
        Assert.Equal("nine", Call(after, Quest, "ReadB").Text);
        Assert.Equal(6, Call(after, Quest, "ReadItem", PapyrusValue.FromInt(2)).Integer);
    }

    [Fact]
    public void AnInstanceTheLoadedSessionLacksIsSkippedAndTheRestStillRestores()
    {
        var before = Holders(Quest, Second);
        Call(before, Quest, "Fill");
        Link(before, Quest, Second);
        var sections = Saved(before);

        var after = Holders(Quest);
        var report = Load(sections, after);

        Assert.Null(report.Refused);
        Assert.Equal(1, report.Instances);
        Assert.Equal(1, report.SkippedInstances);
        Assert.Equal(1, report.UnboundReferences);
        Assert.Equal(3, Prop(after, Quest, "Count"));
        Assert.Equal(9, Call(after, Quest, "ReadA").Integer);
        Assert.Equal(new object?[] { 4, 5, 6 }, ((IEnumerable<object?>)Prop(after, Quest, "Items")!).ToArray());
    }

    [Fact]
    public void AnEngineObjectReferenceFollowsItsIdentityToTheLiveSessionsHandle()
    {
        var before = Holders(Quest);
        RegisterEngineNatives(before, () => "000901:Probe.esp");
        Call(before, Quest, "Grab");
        var handle = Assert.Single(Radicle(before).CaptureState().Engine);
        Assert.Equal(0x8000000000000001UL, handle.Handle);
        Assert.Equal(PapyrusOwnerId.ForForm("000901:Probe.esp"), handle.Owner);
        var sections = Saved(before);

        var after = Holders(Quest);
        RegisterEngineNatives(after, () => "000999:Probe.esp");
        Call(after, Quest, "Grab");
        Assert.Equal("form:000999:Probe.esp#", Call(after, Quest, "Who").Text);

        var report = Load(sections, after);

        Assert.Null(report.Refused);
        Assert.Equal(0, report.UnboundReferences);
        Assert.Equal("form:000901:Probe.esp#", Call(after, Quest, "Who").Text);
    }

    [Fact]
    public void TwoSavedHandlesForOneReferenceRestoreOntoOneLiveHandle()
    {
        var before = Holders(Quest, Second);
        var picked = "000901:Probe.esp";
        RegisterEngineNatives(before, () => picked);
        Call(before, Quest, "Grab");
        picked = "000902:Probe.esp";
        Call(before, Second, "Grab");
        Assert.Equal(2, Radicle(before).CaptureState().Engine.Count);
        var sections = Saved(before);
        var old = Encoding.UTF8.GetString(sections[PapyrusStateSave.SectionName]).Replace("000902:Probe.esp", "000901:Probe.esp");
        Assert.Equal(2, PapyrusStateSave.Deserialize(old).Engine.Count(entry => entry.Identity == "form:000901:Probe.esp#"));
        sections[PapyrusStateSave.SectionName] = Encoding.UTF8.GetBytes(old);

        var after = Holders(Quest, Second);
        RegisterEngineNatives(after, () => "000999:Probe.esp");
        Call(after, Quest, "Grab");
        Call(after, Second, "Grab");

        var report = Load(sections, after);

        Assert.Null(report.Refused);
        Assert.Equal(0, report.UnboundReferences);
        Assert.Equal("form:000901:Probe.esp#", Call(after, Quest, "Who").Text);
        Assert.Equal("form:000901:Probe.esp#", Call(after, Second, "Who").Text);
        Assert.Single(Radicle(after).CaptureState().Engine);
    }

    [Fact]
    public void ARadicleRefusalIsReportedWithNoArrayWrittenAndTheScalarSectionStillApplies()
    {
        var before = Started(Scalar(), Holder(Second));
        Bump(before);
        Call(before, Second, "Fill");
        var sections = Saved(before);

        var changed = TestHosts.Stub("StateScript", null, "Int Property Count Auto", "Int Property Items Auto");
        var after = StartedWith(new[] { Scripts[0], Scripts[1], changed, Scripts[3] }, Scalar(), Holder(Second));
        var report = Load(sections, after);

        Assert.StartsWith("papyrus state: refused, instance state left as started: ", report.ToLine());
        Assert.Equal(0, report.Instances);
        Assert.Equal(3, Prop(after, Second, "Count"));
        Assert.Equal(0, Prop(after, Second, "Items"));
        Assert.Equal(22, Values(after)["Count"]);
    }

    [Fact]
    public void ARadicleRefusalOnLoadIsAWarningInTheTransactionAndTheLoadStillSucceeds()
    {
        var before = Started(Scalar(), Holder(Second));
        Call(before, Second, "Fill");
        var sections = Saved(before);
        var changed = TestHosts.Stub("StateScript", null, "Int Property Count Auto", "Int Property Items Auto");
        var after = StartedWith(new[] { Scripts[0], Scripts[1], changed, Scripts[3] }, Scalar(), Holder(Second));

        var transaction = new LoadTransaction();
        var outcome = SessionRestore.Register(transaction, after, PapyrusStateSave.Read(sections), null, null);
        var result = transaction.Run();

        Assert.True(result.Succeeded);
        Assert.NotNull(outcome.Instances!.Refused);
        var warning = Assert.Single(result.Warnings, issue => issue.Owner == "papyrus instances");
        Assert.Contains("refused", warning.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ASaveTakenInsideANativeCallbackRefusesInsteadOfDroppingTheInstanceState()
    {
        var session = Holders(Quest);
        Exception? inside = null;
        RegisterEngineNatives(session, () =>
        {
            try { SessionSave.Sections(session); }
            catch (SessionSaveException error) { inside = error; }
            return "000901:Probe.esp";
        });
        Call(session, Quest, "Grab");

        var refused = Assert.IsType<SessionSaveException>(inside);
        Assert.Contains(refused.Section, new[] { QuestScriptSave.SectionName, PapyrusStateSave.SectionName });
        Assert.NotNull(refused.InnerException);
        Assert.IsAssignableFrom<FormatException>(refused);
        var outside = SessionSave.Sections(session);
        Assert.Contains(PapyrusStateSave.SectionName, outside.Keys);
        Assert.Contains(QuestScriptSave.SectionName, outside.Keys);
        Assert.Empty(SessionSave.Sections(null));
    }

    [Fact]
    public void ASessionWithNothingAttachedWritesNoStateSectionAndASaveWithoutOneReadsAsNone()
    {
        var gate = QuestStartupBindingTests.Gate();
        var empty = Track(TestHosts.Create(HostKind.Radicle, gate, Scripts));
        Assert.Empty(PapyrusStateSave.Sections(empty));
        Assert.Empty(PapyrusStateSave.Sections(null));
        var scalarSession = Started(Scalar());
        Assert.Null(PapyrusStateSave.Read(QuestScriptSave.Sections(scalarSession.Quests, scalarSession.Host)));
        Assert.Null(PapyrusStateSave.Read(new Dictionary<string, byte[]>()));
    }

    [Fact]
    public void TheStateSectionKeepsItsEngineHandlesAndRefusesATamperedBlob()
    {
        var before = Holders(Quest);
        RegisterEngineNatives(before, () => "000901:Probe.esp");
        Call(before, Quest, "Grab");
        var section = Encoding.UTF8.GetString(Saved(before)[PapyrusStateSave.SectionName]);
        var read = PapyrusStateSave.Deserialize(section);
        Assert.Single(read.Engine);
        Assert.Equal(PapyrusStateSave.Serialize(read), section);
        Assert.Equal(64, read.Digest.Length);
        Assert.Throws<FormatException>(() => PapyrusStateSave.Deserialize(section.Replace("StateScript", "StateScripT")));
    }

    private const string XDigest = "2d711642b726b04401627ca9fbac32f5c8530fb1903cc4db02258717921a4881";

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"blob\":\"x\",\"digest\":\"2d711642b726b04401627ca9fbac32f5c8530fb1903cc4db02258717921a4881\",\"engine\":[]}")]
    [InlineData("{\"version\":2,\"blob\":\"x\",\"digest\":\"2d711642b726b04401627ca9fbac32f5c8530fb1903cc4db02258717921a4881\",\"engine\":[]}")]
    [InlineData("{\"version\":1,\"digest\":\"2d711642b726b04401627ca9fbac32f5c8530fb1903cc4db02258717921a4881\",\"engine\":[]}")]
    [InlineData("{\"version\":1,\"blob\":\"x\",\"engine\":[]}")]
    [InlineData("{\"version\":1,\"blob\":\"x\",\"digest\":\"y\",\"engine\":[]}")]
    [InlineData("{\"version\":1,\"blob\":\"x\",\"digest\":\"2d711642b726b04401627ca9fbac32f5c8530fb1903cc4db02258717921a4881\"}")]
    [InlineData("{\"version\":1,\"version\":1,\"blob\":\"x\",\"digest\":\"2d711642b726b04401627ca9fbac32f5c8530fb1903cc4db02258717921a4881\",\"engine\":[]}")]
    public void AMalformedStateEnvelopeIsRefused(string json) => Assert.Throws<FormatException>(() => PapyrusStateSave.Deserialize(json));

    [Theory]
    [InlineData("1")]
    [InlineData("{\"identity\":\"i\"}")]
    [InlineData("{\"handle\":\"x\",\"identity\":\"i\"}")]
    [InlineData("{\"handle\":\"1\"}")]
    [InlineData("{\"handle\":\"1\",\"identity\":\"i\"},{\"handle\":\"1\",\"identity\":\"j\"}")]
    [InlineData("{\"handle\":\"1\",\"identity\":\"i\",\"owner\":1}")]
    [InlineData("{\"handle\":\"1\",\"identity\":\"i\",\"owner\":{\"kind\":\"Nope\",\"base\":\"b\",\"disc\":\"\"}}")]
    [InlineData("{\"handle\":\"1\",\"identity\":\"form:b#\",\"owner\":{\"kind\":\"Form\",\"base\":\"c\",\"disc\":\"\"}}")]
    public void AMalformedEngineEntryIsRefused(string entry) =>
        Assert.Throws<FormatException>(() => PapyrusStateSave.Deserialize("{\"version\":1,\"blob\":\"x\",\"digest\":\"" + XDigest + "\",\"engine\":[" + entry + "]}"));

    [Fact]
    public void AWellFormedEngineEntryDecodesWithAndWithoutAnOwner()
    {
        var read = PapyrusStateSave.Deserialize("{\"version\":1,\"blob\":\"x\",\"digest\":\"" + XDigest + "\",\"engine\":[" +
            "{\"handle\":\"9223372036854775809\",\"identity\":\"form:b#\",\"owner\":{\"kind\":\"Form\",\"base\":\"b\",\"disc\":\"\"}}," +
            "{\"handle\":\"9223372036854775810\",\"identity\":\"loose\"}]}");
        Assert.Equal(new[] { 0x8000000000000001UL, 0x8000000000000002UL }, read.Engine.Select(handle => handle.Handle));
        Assert.Equal(PapyrusOwnerId.ForForm("b"), read.Engine[0].Owner);
        Assert.Null(read.Engine[1].Owner);
    }

    [Fact]
    public void TwoLiveInstancesWithOneIdentityRefuseTheCaptureSoNoStateSectionIsWritten()
    {
        var session = Holders(Quest);
        var owner = PapyrusOwnerId.ForForm("000950:QuestProbe.esp");
        session.Host.Attach("StateScript", null, owner);
        session.Host.Attach("StateScript", null, owner);

        Assert.ThrowsAny<InvalidOperationException>(() => PapyrusStateSave.Sections(session.Host));
    }

    private static void SetCount(GameSession session, ScriptInstance instance, int value) =>
        Radicle(session).Runtime.SetVariable(instance.HostId, "::Count_var", value);

    private static object? CountOf(GameSession session, ScriptInstance instance) =>
        Radicle(session).Runtime.TryGetProperty(instance.HostId, "Count", out var value) ? value : null;

    [Fact]
    public void AnAliasScriptKeepsItsStateWhenALaterSessionAttachesTheAliasesInAnotherOrder()
    {
        var one = PapyrusOwnerId.ForQuestAlias(Quest, 1);
        var two = PapyrusOwnerId.ForQuestAlias(Quest, 2);
        var before = Holders(Quest);
        var first = before.Host.Attach("StateScript", null, stateIdentity: one);
        var second = before.Host.Attach("StateScript", null, stateIdentity: two);
        Assert.Null(first.Owner);
        SetCount(before, first, 11);
        SetCount(before, second, 22);
        var sections = Saved(before);

        var after = Holders(Quest);
        var swappedTwo = after.Host.Attach("StateScript", null, stateIdentity: two);
        var swappedOne = after.Host.Attach("StateScript", null, stateIdentity: one);
        var report = Load(sections, after);

        Assert.Null(report.Refused);
        Assert.Equal((3, 0), (report.Instances, report.SkippedInstances));
        Assert.Equal(22, CountOf(after, swappedTwo));
        Assert.Equal(11, CountOf(after, swappedOne));
    }

    [Fact]
    public void AFunctionOfTheRestoredStateIsDeclaredEvenWhenItWasQueriedBeforeTheRestore()
    {
        var before = Holders(Quest);
        Call(before, Quest, "GoBusy");
        var sections = Saved(before);

        var after = Holders(Quest);
        Assert.False(Only(after).DefinesFunction("OnX"));
        Load(sections, after);

        Assert.True(Only(after).DefinesFunction("OnX"));
    }

    [Fact]
    public void AFailedScalarRestorePutsTheInstanceStateBackAndRethrows()
    {
        var before = Holders(Second);
        Call(before, Second, "Fill");
        var instances = PapyrusStateSave.Read(Saved(before))!;

        var session = Started(Scalar(), Holder(Second));
        var sessionBefore = Saved(session);
        var scripts = new QuestScriptSnapshot(new[]
        {
            new QuestScriptEntry(Quest, new[]
            {
                new QuestScriptInstance("QuestScript", new[]
                {
                    new QuestScriptProperty("Count", "Int", 99),
                    new QuestScriptProperty("Flag", "Bool", new object()),
                }),
            }),
        });

        Assert.Throws<ArgumentException>(() => SessionRestore.Apply(session, instances, scripts, null));

        Assert.Equal(sessionBefore[PapyrusStateSave.SectionName], Saved(session)[PapyrusStateSave.SectionName]);
        Assert.Null(Prop(session, Second, "Items"));
        Assert.Null(Prop(session, Second, "Count"));
    }

    [Fact]
    public void ASessionRestoreAppliesInstancesScriptsAndStagesTogether()
    {
        var before = Holders(Quest);
        Call(before, Quest, "Fill");
        var instances = PapyrusStateSave.Read(Saved(before))!;
        var session = Holders(Quest);

        var result = SessionRestore.Apply(session, instances, null, QuestStateSnapshot.Empty);

        Assert.Null(result.Instances!.Refused);
        Assert.Null(result.Scripts);
        Assert.Equal(0, result.DroppedQuestStages);
        Assert.Equal(3, Prop(session, Quest, "Count"));
    }

    [Fact]
    public void FailureDetailReportsAFailedQuestStartUndo()
    {
        var error = new InvalidOperationException("load failed");
        error.Data[SessionRestore.StageUndoFailureKey] = "stage boom";
        error.Data[SessionRestore.QuestStartUndoFailureKey] = "start boom";

        var detail = SessionRestore.FailureDetail(error);

        Assert.Contains("restoring the quest stages also failed: stage boom", detail);
        Assert.Contains("restoring the started quests also failed: start boom", detail);
        Assert.Equal("", SessionRestore.FailureDetail(new InvalidOperationException()));
    }

    [Fact]
    public void AFailedStageRestoreLeavesTheInstanceStateAsItWas()
    {
        var session = Started(Scalar());
        Bump(session);
        var before = Values(session);
        var scripts = new QuestScriptSnapshot(new[]
        {
            new QuestScriptEntry(Quest, new[] { new QuestScriptInstance("QuestScript", new[] { new QuestScriptProperty("Count", "Int", 99) }) }),
        });
        var stages = new QuestStateSnapshot(new[] { new QuestStateEntry(Quest, null, 5, Array.Empty<int>()) });

        var error = Assert.Throws<FormatException>(() => SessionRestore.Apply(session, null, scripts, stages));

        Assert.False(error.Data.Contains(SessionRestore.RollbackFailureKey));
        Assert.Equal(before, Values(session));
    }

    [Fact]
    public void ARestoreThatCannotCaptureTheEarlierStateSaysSoOnTheException()
    {
        var session = Started(Scalar(), Holder(Second));
        var scripts = new QuestScriptSnapshot(new[]
        {
            new QuestScriptEntry(Quest, new[] { new QuestScriptInstance("QuestScript", new[] { new QuestScriptProperty("Count", "Int", 99) }) }),
        });
        Exception? caught = null;
        session.Host.RegisterNative(new NativeId("StateScript", "Pick"), _ =>
        {
            caught = Record.Exception(() => SessionRestore.Apply(session, null, scripts, null));
            return PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Second)));
        });

        Call(session, Second, "Grab");

        Assert.IsType<InvalidOperationException>(caught);
        Assert.True(caught!.Data.Contains(SessionRestore.RollbackUnavailableKey));
    }

    [Fact]
    public void AnInstanceRestoreThatThrowsIsInsideTheRollbackAndSaysTheEarlierStateWasUnavailable()
    {
        var session = Started(Scalar(), Holder(Second));
        var instances = PapyrusStateSave.Read(Saved(session))!;
        Exception? caught = null;
        session.Host.RegisterNative(new NativeId("StateScript", "Pick"), _ =>
        {
            caught = Record.Exception(() => SessionRestore.Apply(session, instances, null, null));
            return PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Second)));
        });

        Call(session, Second, "Grab");

        Assert.IsType<InvalidOperationException>(caught);
        Assert.Contains("restored", caught!.Message);
        Assert.True(caught.Data.Contains(SessionRestore.RollbackUnavailableKey));
    }

    private static int CapturedInstances(GameSession session) =>
        System.Text.Json.Nodes.JsonNode.Parse(Radicle(session).CaptureState().Blob)!["instances"]!.AsArray().Count;

    [Fact]
    public void ADiscardedInstanceLeavesTheRuntimeAndTheHostListAndItsIdentityCanBeAttachedAgain()
    {
        var session = Holders(Quest);
        var identity = PapyrusOwnerId.ForQuestAlias(Quest, 1);
        var instance = session.Host.Attach("StateScript", null, stateIdentity: identity);
        var host = Radicle(session);
        Assert.Equal(2, CapturedInstances(session));

        host.Discard(instance);

        Assert.True(instance.Detached);
        Assert.DoesNotContain(instance, session.Host.Instances);
        Assert.Equal(1, CapturedInstances(session));
        Assert.False(session.Host.RunEvent(instance, "Fill").Completed);
        host.Discard(instance);
        session.Host.Attach("StateScript", null, stateIdentity: identity);
        Assert.Contains(PapyrusStateSave.SectionName, PapyrusStateSave.Sections(session.Host).Keys);
    }

    [Fact]
    public void ADiscardInsideANativeCallbackIsRefusedAndLeavesTheInstanceAttached()
    {
        var session = Holders(Quest);
        var instance = session.Host.Attach("StateScript", null, stateIdentity: PapyrusOwnerId.ForQuestAlias(Quest, 1));
        Exception? refused = null;
        RegisterEngineNatives(session, () =>
        {
            try { Radicle(session).Discard(instance); }
            catch (InvalidOperationException error) { refused = error; }
            return "000999:QuestProbe.esp";
        });

        Call(session, Quest, "Grab");

        Assert.Equal("a script cannot be discarded inside a native callback", refused!.Message);
        Assert.False(instance.Detached);
        Assert.Contains(instance, session.Host.Instances);
    }

    private static readonly ScriptSpec SeedScript = TestHosts.Stub("SeedScript", null,
        "Int Property Seed Auto",
        "Function OnInit()\n  Seed = 5\nEndFunction");

    private static readonly ScriptSpec[] ScriptsWithSeed = Scripts.Append(SeedScript).ToArray();

    private static object? SeedOf(GameSession session, ScriptInstance instance) =>
        Radicle(session).Runtime.TryGetProperty(instance.HostId, "Seed", out var value) ? value : null;

    private static PapyrusOwnerId Alias(int index) => PapyrusOwnerId.ForQuestAlias(Quest, index);

    private static ScriptInstance AttachReady(GameSession session, string script, PapyrusOwnerId identity)
    {
        var instance = session.Host.Attach(script, null, stateIdentity: identity);
        Assert.True(session.Host.Initialize(instance).Completed);
        return instance;
    }

    [Fact]
    public void AnInstanceAttachedAfterTheLoadGetsItsSavedValuesWhileAnEarlierOneKeepsItsNewerValues()
    {
        var before = Holders(Quest);
        SetCount(before, AttachReady(before, "StateScript", Alias(1)), 11);
        SetCount(before, AttachReady(before, "StateScript", Alias(2)), 22);
        Call(before, Quest, "Fill");
        var sections = Saved(before);

        var after = Holders(Quest);
        var early = AttachReady(after, "StateScript", Alias(1));
        var report = Load(sections, after);
        Assert.Equal((2, 1), (report.Instances, report.SkippedInstances));
        Assert.Equal(11, CountOf(after, early));
        SetCount(after, early, 77);

        var late = AttachReady(after, "StateScript", Alias(2));

        Assert.Equal(22, CountOf(after, late));
        Assert.Equal(77, CountOf(after, early));
        Assert.Equal(3, Prop(after, Quest, "Count"));
        Assert.Equal(1, Radicle(after).LateRestoredInstances);
        Assert.Empty(Radicle(after).LateRestoreRefusals);
    }

    [Fact]
    public void SavingBeforeAnInstanceBindsAgainKeepsItsSavedValues()
    {
        var before = Holders(Quest);
        SetCount(before, AttachReady(before, "StateScript", Alias(1)), 11);
        SetCount(before, AttachReady(before, "StateScript", Alias(2)), 22);
        var sections = Saved(before);

        var middle = Holders(Quest);
        SetCount(middle, AttachReady(middle, "StateScript", Alias(1)), 33);
        Assert.Equal(1, Load(sections, middle).SkippedInstances);
        SetCount(middle, AttachReady(middle, "StateScript", Alias(3)), 44);
        var resaved = Saved(middle);

        var after = Holders(Quest);
        var first = AttachReady(after, "StateScript", Alias(1));
        var second = AttachReady(after, "StateScript", Alias(2));
        var third = AttachReady(after, "StateScript", Alias(3));
        Assert.Equal(0, Load(resaved, after).SkippedInstances);

        Assert.Equal(11, CountOf(after, first));
        Assert.Equal(22, CountOf(after, second));
        Assert.Equal(44, CountOf(after, third));
    }

    [Fact]
    public void AnInstanceRestoredLateKeepsTheSavedValueOverWhatOnInitWrote()
    {
        var before = StartedWith(ScriptsWithSeed, Holder(Quest));
        var saved = AttachReady(before, "SeedScript", Alias(1));
        Assert.Equal(5, SeedOf(before, saved));
        Radicle(before).Runtime.SetVariable(saved.HostId, "::Seed_var", 99);
        var sections = Saved(before);

        var after = StartedWith(ScriptsWithSeed, Holder(Quest));
        Assert.Equal(1, Load(sections, after).SkippedInstances);
        var late = AttachReady(after, "SeedScript", Alias(1));

        Assert.Equal(99, SeedOf(after, late));
        Assert.Equal(1, Radicle(after).LateRestoredInstances);
    }

    [Fact]
    public void ADiscardedAndReattachedIdentityIsNotRestoredASecondTime()
    {
        var before = Holders(Quest);
        SetCount(before, AttachReady(before, "StateScript", Alias(2)), 22);
        var sections = Saved(before);

        var after = Holders(Quest);
        Assert.Equal(1, Load(sections, after).SkippedInstances);
        var first = AttachReady(after, "StateScript", Alias(2));
        Assert.Equal(22, CountOf(after, first));
        Radicle(after).Discard(first);

        var again = AttachReady(after, "StateScript", Alias(2));
        SetCount(after, again, 5);
        Radicle(after).Discard(again);
        var third = AttachReady(after, "StateScript", Alias(2));

        Assert.Null(CountOf(after, third));
        Assert.Equal(1, Radicle(after).LateRestoredInstances);
    }

    [Fact]
    public void ALoadThatSkippedNothingRetainsNothingAndARolledBackLoadKeepsWhatWasRetained()
    {
        var before = Started(Scalar(), Holder(Second));
        SetCount(before, AttachReady(before, "StateScript", Alias(2)), 22);
        var sections = Saved(before);

        var complete = Started(Scalar(), Holder(Second));
        AttachReady(complete, "StateScript", Alias(2));
        Assert.Equal(0, Load(sections, complete).SkippedInstances);
        var extra = AttachReady(complete, "StateScript", Alias(3));
        Assert.Null(CountOf(complete, extra));
        Assert.Equal(0, Radicle(complete).LateRestoredInstances);

        var skipped = Started(Scalar(), Holder(Second));
        Assert.Equal(1, Load(sections, skipped).SkippedInstances);
        var scripts = new QuestScriptSnapshot(new[]
        {
            new QuestScriptEntry(Quest, new[] { new QuestScriptInstance("QuestScript", new[] { new QuestScriptProperty("Count", "Int", new object()) }) }),
        });
        var other = Started(Scalar(), Holder(Second));
        SetCount(other, AttachReady(other, "StateScript", Alias(2)), 99);
        var attempted = PapyrusStateSave.Read(Saved(other))!;
        Assert.ThrowsAny<Exception>(() => SessionRestore.Apply(skipped, attempted, scripts, null));

        var late = AttachReady(skipped, "StateScript", Alias(2));
        Assert.Equal(22, CountOf(skipped, late));
        Assert.Equal(1, Radicle(skipped).LateRestoredInstances);
    }

    [Fact]
    public void AFailedRestoreWhoseEarlierStateCouldNotBeCapturedDropsTheRetainedState()
    {
        var before = Started(Scalar(), Holder(Second));
        SetCount(before, AttachReady(before, "StateScript", Alias(2)), 22);
        var sections = Saved(before);

        var session = Started(Scalar(), Holder(Second));
        Assert.Equal(1, Load(sections, session).SkippedInstances);
        var instances = PapyrusStateSave.Read(Saved(session))!;
        Exception? caught = null;
        session.Host.RegisterNative(new NativeId("StateScript", "Pick"), _ =>
        {
            caught = Record.Exception(() => SessionRestore.Apply(session, instances, null, null));
            return PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Second)));
        });
        Call(session, Second, "Grab");
        Assert.True(caught!.Data.Contains(SessionRestore.RollbackUnavailableKey));

        var late = AttachReady(session, "StateScript", Alias(2));

        Assert.Null(CountOf(session, late));
        Assert.Equal(0, Radicle(session).LateRestoredInstances);
    }

    private const string Third = "000803:QuestProbe.esp";

    private GameSession SaveSession() => Started(Scalar(), Holder(Second), Holder(Third));

    private GameSession Played()
    {
        var session = SaveSession();
        Bump(session);
        Call(session, Second, "Fill");
        Call(session, Third, "GoBusy");
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 10));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 20));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetActive));
        Assert.True(session.QuestStages.Apply(Second, QuestNative.CompleteQuest));
        return session;
    }

    private static Dictionary<string, byte[]> AllSections(GameSession session)
    {
        var sections = QuestStateSave.Sections(session.QuestStages).ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var (name, payload) in Saved(session)) sections[name] = payload;
        return sections;
    }

    private static SessionRestoreResult Reload(IReadOnlyDictionary<string, byte[]> sections, GameSession to) =>
        SessionRestore.Apply(to, PapyrusStateSave.Read(sections),
            sections.ContainsKey(QuestScriptSave.SectionName) ? QuestScriptSave.Read(sections) : null,
            sections.ContainsKey(QuestStateSave.SectionName) ? QuestStateSave.Read(sections) : null);

    private static string Fingerprint(GameSession session) =>
        string.Join("|", AllSections(session).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + Convert.ToHexString(pair.Value)));

    [Fact]
    public void AFullSaveRestoresStagesScriptValuesAndInstanceVariablesIntoAFreshSessionThroughTheContainer()
    {
        var before = Played();
        var playedValues = Values(before);
        Assert.Equal(22, playedValues["Count"]);
        var file = GeSaveContainer.Write(AllSections(before));

        var after = SaveSession();
        Assert.Equal(0, after.QuestStages.StageOf(Quest));
        Assert.False(after.QuestStages.IsActive(Quest));
        Assert.Equal(QuestState.Running, after.QuestStages.StateOf(Second));
        Assert.Equal(17, Values(after)["Count"]);
        Assert.False(Only(after, Third).DefinesFunction("OnX"));

        var read = GeSaveContainer.Read(file);
        Assert.Equal(GeSaveStatus.Ok, read.Status);
        Assert.Equal(new[] { PapyrusStateSave.SectionName, QuestScriptSave.SectionName, QuestStateSave.SectionName }, read.Sections.Keys.Order(StringComparer.Ordinal));
        var result = Reload(read.Sections, after);

        Assert.Null(result.Instances!.Refused);
        Assert.Equal(0, result.Instances.SkippedInstances);
        Assert.Equal(0, result.Instances.UnboundReferences);
        Assert.Equal(0, result.DroppedQuestStages);
        var scripts = result.Scripts!;
        Assert.Equal(0, scripts.DroppedQuests + scripts.DroppedScripts + scripts.DroppedProperties + scripts.NotInSave);

        Assert.Equal(QuestState.Running, after.QuestStages.StateOf(Quest));
        Assert.Equal(20, after.QuestStages.StageOf(Quest));
        Assert.True(after.QuestStages.StageDone(Quest, 10));
        Assert.True(after.QuestStages.StageDone(Quest, 20));
        Assert.False(after.QuestStages.StageDone(Quest, 15));
        Assert.True(after.QuestStages.IsActive(Quest));
        Assert.True(after.QuestStages.IsCompleted(Second));
        Assert.Equal(AllSections(before)[QuestStateSave.SectionName], QuestStateSave.Sections(after.QuestStages)[QuestStateSave.SectionName]);

        Assert.Equal(playedValues, Values(after));
        Assert.Equal(3, Prop(after, Second, "Count"));
        Assert.Equal(new object?[] { 4, 5, 6 }, ((IEnumerable<object?>)Prop(after, Second, "Items")!).ToArray());
        Assert.Equal(9, Call(after, Second, "ReadA").Integer);
        Assert.Equal("nine", Call(after, Second, "ReadB").Text);
        Assert.Equal(6, Call(after, Second, "ReadItem", PapyrusValue.FromInt(2)).Integer);
        Assert.True(Only(after, Third).DefinesFunction("OnX"));
        Bump(after);
        Assert.Equal(27, Values(after)["Count"]);
    }

    [Fact]
    public void AQuestBearingSaveThatIsTruncatedOrTamperedOrNewerIsRefusedWithNoSections()
    {
        var file = GeSaveContainer.Write(AllSections(Played()));
        Assert.Equal(GeSaveStatus.Ok, GeSaveContainer.Read(file).Status);

        foreach (var cut in new[] { 0, 7, 39, file.Length / 2, file.Length - 1 })
        {
            var truncated = GeSaveContainer.Read(file[..cut]);
            Assert.Equal(GeSaveStatus.Corrupt, truncated.Status);
            Assert.Empty(truncated.Sections);
        }

        var flipped = (byte[])file.Clone();
        flipped[file.Length / 2] ^= 0x01;
        var tampered = GeSaveContainer.Read(flipped);
        Assert.Equal(GeSaveStatus.Corrupt, tampered.Status);
        Assert.Empty(tampered.Sections);

        foreach (var (version, status) in new[] { ((byte)2, GeSaveStatus.UnsupportedVersion), ((byte)0, GeSaveStatus.Corrupt) })
        {
            var body = file[..^32];
            body[4] = version;
            var read = GeSaveContainer.Read(body.Concat(System.Security.Cryptography.SHA256.HashData(body)).ToArray());
            Assert.Equal(status, read.Status);
            Assert.Empty(read.Sections);
        }
    }

    [Theory]
    [InlineData(QuestStateSave.SectionName)]
    [InlineData(QuestScriptSave.SectionName)]
    [InlineData(PapyrusStateSave.SectionName)]
    public void ASectionOfAnotherVersionOrCutShortRefusesTheLoadAndLeavesTheLiveSessionAsItWas(string section)
    {
        var sections = GeSaveContainer.Read(GeSaveContainer.Write(AllSections(Played()))).Sections;
        var text = Encoding.UTF8.GetString(sections[section]);
        var version = section == QuestStateSave.SectionName ? QuestStateSave.CurrentVersion : 1;
        Assert.Contains($"\"version\": {version}", text);
        var after = SaveSession();
        var untouched = Fingerprint(after);

        foreach (var change in new Func<string, string>[] { saved => saved.Replace($"\"version\": {version}", "\"version\": 999"), saved => saved[..^10] })
        {
            var damaged = new Dictionary<string, byte[]>(sections) { [section] = Encoding.UTF8.GetBytes(change(text)) };
            Assert.Throws<FormatException>(() => Reload(damaged, after));
            Assert.Equal(untouched, Fingerprint(after));
            Assert.Equal(17, Values(after)["Count"]);
        }
    }

    private Dictionary<string, byte[]> SectionsLinkedToAnAlias()
    {
        var before = Holders(Quest);
        var alias = AttachReady(before, "StateScript", Alias(2));
        Radicle(before).Runtime.SetVariable(IdOf(before, Quest), "::Friend_var", new Radicle.Interop.PapyrusObjectRef(alias.HostId, "StateScript", ""));
        return Saved(before);
    }

    [Fact]
    public void ARegisteredRestoreRunsQuestStagesThenScriptStateThenTheReferencePass()
    {
        var sections = AllSections(Played());
        var after = SaveSession();
        var transaction = new LoadTransaction();
        SessionRestore.Register(transaction, after, PapyrusStateSave.Read(sections), QuestScriptSave.Read(sections), QuestStateSave.Read(sections));

        var result = transaction.Run();

        Assert.True(result.Succeeded, string.Join("; ", result.Failures.Select(failure => failure.Line)));
        Assert.Equal(new[] { "Quests:quest stages", "Scripts:papyrus instances", "Scripts:quest scripts", "Scripts:script references" }, result.Ran);
        Assert.Empty(result.Warnings);
        Assert.Equal(22, Values(after)["Count"]);
        Assert.Equal(20, after.QuestStages.StageOf(Quest));
    }

    [Fact]
    public void AFailedQuestStageIsNamedAndTheScriptStepsThatNeedItAreSkippedUntouched()
    {
        var session = Started(Scalar());
        var scripts = new QuestScriptSnapshot(new[]
        {
            new QuestScriptEntry(Quest, new[] { new QuestScriptInstance("QuestScript", new[] { new QuestScriptProperty("Count", "Int", 99) }) }),
        });
        var stages = new QuestStateSnapshot(new[] { new QuestStateEntry(Quest, null, 5, Array.Empty<int>()) });
        var transaction = new LoadTransaction();
        SessionRestore.Register(transaction, session, null, scripts, stages);

        var result = transaction.Run();

        var failure = Assert.Single(result.Failures);
        Assert.Equal((LoadStage.Quests, "quest stages"), (failure.Stage, failure.Owner));
        Assert.IsType<FormatException>(failure.Error);
        Assert.Equal("quest scripts", Assert.Single(result.Skipped).Owner);
        Assert.Equal(17, Values(session)["Count"]);
    }

    [Fact]
    public void AFailedScriptStepPutsTheQuestStagesBackWithTheInstanceState()
    {
        var session = Started(Scalar(), Holder(Second));
        var stageBefore = session.QuestStages.StageOf(Quest);
        var valuesBefore = Values(session);
        var scripts = new QuestScriptSnapshot(new[]
        {
            new QuestScriptEntry(Quest, new[] { new QuestScriptInstance("QuestScript", new[] { new QuestScriptProperty("Count", "Int", 99), new QuestScriptProperty("Flag", "Bool", new object()) }) }),
        });
        var stages = new QuestStateSnapshot(new[] { new QuestStateEntry(Quest, QuestState.Running, 10, new[] { 10 }) });

        Assert.Throws<ArgumentException>(() => SessionRestore.Apply(session, null, scripts, stages));

        Assert.NotEqual(10, stageBefore);
        Assert.Equal(stageBefore, session.QuestStages.StageOf(Quest));
        Assert.Equal(valuesBefore, Values(session));
    }

    [Fact]
    public void AFailedScriptStepAfterTheInstancesWereRestoredPutsTheInstanceStateAndTheStagesBack()
    {
        var before = Holders(Second);
        Call(before, Second, "Fill");
        var instances = PapyrusStateSave.Read(Saved(before))!;
        var session = Started(Scalar(), Holder(Second));
        var sessionBefore = Saved(session);
        var stageBefore = session.QuestStages.StageOf(Quest);
        var scripts = new QuestScriptSnapshot(new[]
        {
            new QuestScriptEntry(Quest, new[] { new QuestScriptInstance("QuestScript", new[] { new QuestScriptProperty("Count", "Int", 99), new QuestScriptProperty("Flag", "Bool", new object()) }) }),
        });
        var stages = new QuestStateSnapshot(new[] { new QuestStateEntry(Quest, QuestState.Running, 10, new[] { 10 }) });
        var transaction = new LoadTransaction();
        SessionRestore.Register(transaction, session, instances, scripts, stages);

        var result = transaction.Run();

        Assert.Equal(new[] { "Quests:quest stages", "Scripts:papyrus instances", "Scripts:quest scripts" }, result.Ran);
        var failure = Assert.Single(result.Failures);
        Assert.Equal((LoadStage.Scripts, "quest scripts"), (failure.Stage, failure.Owner));
        Assert.Equal("script references", Assert.Single(result.Skipped).Owner);
        Assert.Equal(sessionBefore[PapyrusStateSave.SectionName], Saved(session)[PapyrusStateSave.SectionName]);
        Assert.Null(Prop(session, Second, "Items"));
        Assert.Equal(stageBefore, session.QuestStages.StageOf(Quest));
    }

    [Fact]
    public void AReferenceToAnInstanceThatAttachesAfterTheLoadIsResolvedWithoutRewindingTheHolder()
    {
        var after = Holders(Quest);
        var report = Load(SectionsLinkedToAnAlias(), after);
        Assert.Equal((1, 1, 1), (report.Instances, report.SkippedInstances, report.UnboundReferences));
        Assert.Null(Prop(after, Quest, "Friend"));
        var pending = Radicle(after).ResolveReferences();
        Assert.Equal(0, pending.Resolved);
        var name = Assert.Single(pending.Unresolved);
        Assert.Contains("StateScript on " + Quest, name);
        Assert.Contains("friend", name, StringComparison.OrdinalIgnoreCase);
        SetCount(after, Only(after, Quest), 77);

        var late = AttachReady(after, "StateScript", Alias(2));

        Assert.Equal(late.HostId, Assert.IsType<Radicle.Interop.PapyrusObjectRef>(Prop(after, Quest, "Friend")).Handle);
        Assert.Equal(77, CountOf(after, Only(after, Quest)));
        Assert.Equal(1, Radicle(after).LateResolvedReferences);
        Assert.Empty(Radicle(after).ResolveReferences().Unresolved);
    }

    [Fact]
    public void AReferenceToAnInstanceThatNeverAttachesStaysListedByName()
    {
        var after = Holders(Quest);
        Load(SectionsLinkedToAnAlias(), after);

        AttachReady(after, "StateScript", Alias(3));

        var report = Radicle(after).ResolveReferences();
        Assert.Equal(0, report.Resolved);
        Assert.Contains("friend", Assert.Single(report.Unresolved), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, Radicle(after).LateResolvedReferences);
    }

    [Fact]
    public void AReferenceTheScriptSetSinceTheLoadIsNotReplacedWhenTheTargetAttaches()
    {
        var after = Holders(Quest);
        Load(SectionsLinkedToAnAlias(), after);
        var own = new Radicle.Interop.PapyrusObjectRef(IdOf(after, Quest), "StateScript", "");
        Radicle(after).Runtime.SetVariable(IdOf(after, Quest), "::Friend_var", own);

        AttachReady(after, "StateScript", Alias(2));

        Assert.Equal(own.Handle, Assert.IsType<Radicle.Interop.PapyrusObjectRef>(Prop(after, Quest, "Friend")).Handle);
        Assert.Equal(0, Radicle(after).LateResolvedReferences);
        Assert.Empty(Radicle(after).ResolveReferences().Unresolved);
    }

    [Fact]
    public void AReferencePendingFromAnEarlierLoadIsForgottenByTheNextLoad()
    {
        var after = Holders(Quest);
        Load(SectionsLinkedToAnAlias(), after);
        Assert.Single(Radicle(after).ResolveReferences().Unresolved);

        Radicle(after).DropRetainedState();

        Assert.Empty(Radicle(after).ResolveReferences().Unresolved);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class QuestAdoptionPortTests : HostFixture
{
    private const string QuestKey = "000800:Quests.esp";
    private const string OtherKey = "000999:Quests.esp";

    private static readonly NativeId[] Ported =
    [
        new("Quest", "Reset"), new("Quest", "SetActive"), new("Quest", "IsActive"), new("Quest", "IsStarting"), new("Quest", "IsStopped"),
        new("Quest", "IsStopping"), new("Quest", "IsObjectiveDisplayed"), new("Quest", "IsObjectiveCompleted"), new("Quest", "IsObjectiveFailed"),
        new("Quest", "SetObjectiveFailed"), new("Quest", "CompleteAllObjectives"), new("Quest", "FailAllObjectives"),
    ];

    private sealed class ForwardingQuests(IQuestSceneService inner, List<string> calls) : IQuestSceneService
    {
        public bool IsQuestKnown(string questKey) { calls.Add("known"); return inner.IsQuestKnown(questKey); }
        public bool IsQuestRunning(string questKey) { calls.Add("running"); return inner.IsQuestRunning(questKey); }
        public bool IsQuestCompleted(string questKey) { calls.Add("completed"); return inner.IsQuestCompleted(questKey); }
        public bool IsQuestStopped(string questKey) { calls.Add("stopped"); return inner.IsQuestStopped(questKey); }
        public int GetQuestStage(string questKey) => inner.GetQuestStage(questKey);
        public bool IsQuestStageDone(string questKey, int stage) => inner.IsQuestStageDone(questKey, stage);
        public bool StartQuest(string questKey) { calls.Add("start"); return inner.StartQuest(questKey); }
        public bool ApplyQuestStart(string questKey) { calls.Add("apply-start"); return inner.ApplyQuestStart(questKey); }
        public bool StopQuest(string questKey) => inner.StopQuest(questKey);
        public bool CompleteQuest(string questKey) => inner.CompleteQuest(questKey);
        public bool SetQuestStage(string questKey, int stage) => inner.SetQuestStage(questKey, stage);
        public bool SetObjectiveDisplayed(string questKey, int objectiveIndex, bool displayed, bool force = false) =>
            inner.SetObjectiveDisplayed(questKey, objectiveIndex, displayed, force);
        public bool SetObjectiveCompleted(string questKey, int objectiveIndex, bool completed) =>
            inner.SetObjectiveCompleted(questKey, objectiveIndex, completed);
        public string? ResolveAlias(string questKey, string aliasName) => inner.ResolveAlias(questKey, aliasName);
        public bool IsQuestActive(string questKey) { calls.Add("active"); return inner.IsQuestActive(questKey); }
        public bool SetQuestActive(string questKey, bool active) { calls.Add($"set-active {active}"); return inner.SetQuestActive(questKey, active); }
        public bool ResetQuest(string questKey) { calls.Add("reset"); return inner.ResetQuest(questKey); }
        public bool IsObjectiveDisplayed(string questKey, int objectiveIndex) { calls.Add($"shown {objectiveIndex}"); return inner.IsObjectiveDisplayed(questKey, objectiveIndex); }
        public bool IsObjectiveCompleted(string questKey, int objectiveIndex) { calls.Add($"done {objectiveIndex}"); return inner.IsObjectiveCompleted(questKey, objectiveIndex); }
        public bool IsObjectiveFailed(string questKey, int objectiveIndex) { calls.Add($"failed {objectiveIndex}"); return inner.IsObjectiveFailed(questKey, objectiveIndex); }

        public bool SetObjectiveFailed(string questKey, int objectiveIndex, bool failed)
        {
            calls.Add($"set-failed {objectiveIndex} {failed}");
            return inner.SetObjectiveFailed(questKey, objectiveIndex, failed);
        }

        public bool CompleteAllObjectives(string questKey) { calls.Add("complete-all"); return inner.CompleteAllObjectives(questKey); }
        public bool FailAllObjectives(string questKey) { calls.Add("fail-all"); return inner.FailAllObjectives(questKey); }
        public bool ForceAliasToReference(string questKey, string aliasName, string refKey) => inner.ForceAliasToReference(questKey, aliasName, refKey);
        public bool ClearAlias(string questKey, string aliasName) => inner.ClearAlias(questKey, aliasName);
        public bool StartScene(string sceneKey) => inner.StartScene(sceneKey);
        public bool StopScene(string sceneKey) => inner.StopScene(sceneKey);
        public bool IsScenePlaying(string sceneKey) => inner.IsScenePlaying(sceneKey);
        public QuestStageStatus GetQuestStatus(string questKey) => inner.GetQuestStatus(questKey);
    }

    private sealed record Rig(RadicleScriptHost Host, GameSession Session, ScriptInstance Driver, List<string> Calls, List<string> Events);

    private static readonly string[] Flags =
    [
        "StoppedBefore", "ActiveBefore", "ActiveOn", "ActiveOff", "StoppedRunning", "Starting", "Stopping", "ObjectiveShown",
        "ObjectiveDone", "ObjectiveFailed", "FailedCleared", "DoneAll", "FailedAll", "StoppedAfterReset",
    ];

    private static readonly ScriptSpec QuestStub = TestHosts.Stub("Quest", null,
        "Bool Function Start() native", "Function Reset() native", "Function SetActive(Bool abActive) native",
        "Bool Function IsActive() native", "Bool Function IsStarting() native", "Bool Function IsStopped() native",
        "Bool Function IsStopping() native",
        "Function SetObjectiveDisplayed(Int aiObjective, Bool abDisplayed = true, Bool abForce = false) native",
        "Function SetObjectiveCompleted(Int aiObjective, Bool abCompleted = true) native",
        "Function SetObjectiveFailed(Int aiObjective, Bool abFailed = true) native",
        "Bool Function IsObjectiveDisplayed(Int aiObjective) native", "Bool Function IsObjectiveCompleted(Int aiObjective) native",
        "Bool Function IsObjectiveFailed(Int aiObjective) native", "Function CompleteAllObjectives() native",
        "Function FailAllObjectives() native");

    private static readonly ScriptSpec SourceStub = TestHosts.Stub("QuestSource", null,
        "Quest Function GetBare() global native", "Quest Function GetOther() global native");

    private static readonly ScriptSpec Driver = new("QuestPortDriver",
        "Scriptname QuestPortDriver\n" +
        string.Concat(Flags.Select(name => $"Bool Property {name} Auto\n")) +
        "Function Begin()\n" +
        "  StoppedBefore = QuestSource.GetBare().IsStopped()\n" +
        "  ActiveBefore = QuestSource.GetBare().IsActive()\n" +
        "  QuestSource.GetBare().SetActive(true)\n" +
        "  ActiveOn = QuestSource.GetBare().IsActive()\n" +
        "  QuestSource.GetBare().SetActive(false)\n" +
        "  ActiveOff = QuestSource.GetBare().IsActive()\n" +
        "  QuestSource.GetBare().SetActive(true)\n" +
        "  QuestSource.GetBare().Start()\n" +
        "  StoppedRunning = QuestSource.GetBare().IsStopped()\n" +
        "  Starting = QuestSource.GetBare().IsStarting()\n" +
        "  Stopping = QuestSource.GetBare().IsStopping()\n" +
        "  QuestSource.GetBare().SetObjectiveDisplayed(1)\n" +
        "  QuestSource.GetBare().SetObjectiveDisplayed(2)\n" +
        "  QuestSource.GetBare().SetObjectiveDisplayed(3)\n" +
        "  QuestSource.GetBare().SetObjectiveDisplayed(4)\n" +
        "  ObjectiveShown = QuestSource.GetBare().IsObjectiveDisplayed(1)\n" +
        "  QuestSource.GetBare().SetObjectiveCompleted(1)\n" +
        "  ObjectiveDone = QuestSource.GetBare().IsObjectiveCompleted(1)\n" +
        "  QuestSource.GetBare().SetObjectiveFailed(2)\n" +
        "  ObjectiveFailed = QuestSource.GetBare().IsObjectiveFailed(2)\n" +
        "  QuestSource.GetBare().SetObjectiveFailed(2, false)\n" +
        "  FailedCleared = QuestSource.GetBare().IsObjectiveFailed(2)\n" +
        "  QuestSource.GetBare().CompleteAllObjectives()\n" +
        "  DoneAll = QuestSource.GetBare().IsObjectiveCompleted(3)\n" +
        "EndFunction\n" +
        "Function Fail()\n" +
        "  QuestSource.GetBare().SetObjectiveDisplayed(5)\n" +
        "  QuestSource.GetBare().FailAllObjectives()\n" +
        "  FailedAll = QuestSource.GetBare().IsObjectiveFailed(5)\n" +
        "EndFunction\n" +
        "Function Wipe()\n" +
        "  QuestSource.GetBare().Reset()\n" +
        "  StoppedAfterReset = QuestSource.GetBare().IsStopped()\n" +
        "EndFunction\n" +
        "Function Other()\n  QuestSource.GetOther().SetActive(true)\nEndFunction\n");

    private static EvidenceGate QuestGate() =>
        TestHosts.Gate(new[] { QuestStateMachine.LifecycleKey, QuestStateMachine.SetActiveKey, "owner.engine_identity", QuestRuntime.FragmentTimingKey }
            .Select(key => (key, "ENGINE_POLICY")).ToArray());

    private static EngineServicesContainer Services(IQuestSceneService quests)
    {
        var simulation = new WorldQueryService();
        return new EngineServicesContainer(simulation, new WorldMutationService(simulation), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), quests,
            new AudioVisualService(), new UiMenuService());
    }

    private Rig NewRig(bool adopted)
    {
        var gate = QuestGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, QuestStub, SourceStub, Driver));
        host.RegisterNative(new NativeId("QuestSource", "GetBare"), _ => PapyrusValue.FromObject(new EngineObjectReference(QuestKey)));
        host.RegisterNative(new NativeId("QuestSource", "GetOther"), _ => PapyrusValue.FromObject(new EngineObjectReference(OtherKey)));
        var session = new GameSession(host, gate);
        session.BindQuestNatives(new[] { QuestKey });
        var calls = new List<string>();
        if (adopted)
        {
            var quests = new ForwardingQuests(new LiveQuestSceneService(() => session, () => null, () => null), calls);
            Assert.Equal(QuestSceneNativeAdapters.Adopted.Count(native => native.Script == "Quest"), QuestSceneAdoption.Enable(host, Services(quests)));
        }
        var events = new List<string>();
        session.QuestStages.QuestStarted += quest => events.Add("started " + quest);
        session.QuestStages.QuestReset += quest => events.Add("reset " + quest);
        session.QuestStages.ObjectiveChanged += change => events.Add(change.ToString());
        var driver = host.Attach("QuestPortDriver");
        Assert.True(host.Initialize(driver).Completed, driver.Failure);
        return new Rig(host, session, driver, calls, events);
    }

    private static string Observe(Rig rig)
    {
        var properties = Flags.Select(name => rig.Host.TryReadScalarProperty(rig.Driver, name, out var value) ? $"{name}={value}" : $"{name}=unreadable");
        var machine = rig.Session.QuestStages;
        var objectives = machine.ObjectivesOf(QuestKey).OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}:{pair.Value}");
        return string.Join("|", properties) + $"|state={machine.StateOf(QuestKey)}|active={machine.IsActive(QuestKey)}|changes={machine.StageChanges}" +
            $"|objectives={string.Join(",", objectives)}|events={string.Join(";", rig.Events)}";
    }

    private static string RunAndObserve(Rig rig, string function)
    {
        Assert.True(rig.Host.RunEvent(rig.Driver, function).Completed, rig.Host.LastNativeFailure);
        return Observe(rig);
    }

    [Fact]
    public void EveryPortedNativeAndQuestStartIsAdopted()
    {
        foreach (var native in Ported) Assert.Contains(native, QuestSceneNativeAdapters.Adopted);
        Assert.Contains(new NativeId("Quest", "Start"), QuestSceneNativeAdapters.Adopted);
    }

    [Fact]
    public void ThePortedNativesAnswerAndChangeStateLikeTheLegacyNativesAndReachTheService()
    {
        var legacyRig = NewRig(false);
        var adoptedRig = NewRig(true);
        using var legacySession = legacyRig.Session;
        using var adoptedSession = adoptedRig.Session;

        var legacyBegin = RunAndObserve(legacyRig, "Begin");
        var adoptedBegin = RunAndObserve(adoptedRig, "Begin");

        Assert.Equal(legacyBegin, adoptedBegin);
        foreach (var expected in new[]
                 {
                     "StoppedBefore=True", "ActiveBefore=False", "ActiveOn=True", "ActiveOff=False", "StoppedRunning=False", "Starting=False",
                     "Stopping=False", "ObjectiveShown=True", "ObjectiveDone=True", "ObjectiveFailed=True", "FailedCleared=False", "DoneAll=True",
                     "state=Running", "active=True",
                 })
            Assert.Contains(expected, adoptedBegin);
        Assert.Empty(legacyRig.Calls);
        Assert.Equal(
            ["stopped", "active", "set-active True", "active", "set-active False", "active", "set-active True", "apply-start", "stopped",
             "shown 1", "done 1", "set-failed 2 True", "failed 2", "set-failed 2 False", "failed 2", "complete-all", "done 3"],
            adoptedRig.Calls.Where(call => call != "known").ToList());
        Assert.Equal(24, adoptedRig.Calls.Count(call => call == "known"));

        adoptedRig.Calls.Clear();
        var legacyFail = RunAndObserve(legacyRig, "Fail");
        var adoptedFail = RunAndObserve(adoptedRig, "Fail");
        Assert.Equal(legacyFail, adoptedFail);
        Assert.Contains("FailedAll=True", adoptedFail);
        Assert.Equal(["known", "known", "fail-all", "known", "failed 5"], adoptedRig.Calls);

        adoptedRig.Calls.Clear();
        var legacyWipe = RunAndObserve(legacyRig, "Wipe");
        var adoptedWipe = RunAndObserve(adoptedRig, "Wipe");
        Assert.Equal(legacyWipe, adoptedWipe);
        Assert.Contains("StoppedAfterReset=True", adoptedWipe);
        Assert.Contains("state=NotStarted", adoptedWipe);
        Assert.Contains("objectives=|", adoptedWipe);
        Assert.Contains("reset " + QuestKey, adoptedWipe);
        Assert.Equal(["known", "reset", "known", "stopped"], adoptedRig.Calls);
    }

    [Fact]
    public void APortedNativeOnAQuestOutsideTheOwnerSetFailsTheThreadLikeTheLegacyNative()
    {
        foreach (var adopted in new[] { false, true })
        {
            var rig = NewRig(adopted);
            using var session = rig.Session;
            var run = rig.Host.RunEvent(rig.Driver, "Other");
            Assert.False(run.Completed);
            Assert.Contains("known Quest form owner", TestHosts.Describe(rig.Host, run) + rig.Host.LastNativeFailure, StringComparison.Ordinal);
            Assert.False(session.QuestStages.IsActive(OtherKey));
            Assert.Equal(adopted ? new[] { "known" } : Array.Empty<string>(), rig.Calls);
        }
    }

    [Fact]
    public void AServiceWithoutTheQuestStateMembersRefusesWithAMissingService()
    {
        IQuestSceneService simulation = new QuestSceneService();
        var refusals = new Func<bool>[]
        {
            () => simulation.IsQuestActive(QuestKey), () => simulation.SetQuestActive(QuestKey, true), () => simulation.ResetQuest(QuestKey),
            () => simulation.IsObjectiveDisplayed(QuestKey, 1), () => simulation.IsObjectiveCompleted(QuestKey, 1),
            () => simulation.IsObjectiveFailed(QuestKey, 1), () => simulation.SetObjectiveFailed(QuestKey, 1, true),
            () => simulation.CompleteAllObjectives(QuestKey), () => simulation.FailAllObjectives(QuestKey),
        };
        foreach (var call in refusals)
            Assert.Equal(RefusalReason.MissingService, Assert.Throws<UnimplementedNativeException>(() => call()).Reason);

        var receiver = EngineValue.FromReference(new EngineRefHandle(QuestKey));
        Assert.Equal(RefusalReason.MissingService,
            Assert.Throws<UnimplementedNativeException>(() => QuestSceneNativeAdapters.IsStarting(simulation, receiver)).Reason);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using Radicle.Interop;
using StoryManagerNodeKind = Radicle.Interop.Native.StoryManagerNodeKind;
using Xunit;

public sealed class QuestNativeGapTests : HostFixture
{
    private const string Plugin = "QuestGap.esp";
    private const string Missing = "000FFF:" + Plugin;
    private const string KeywordKey = "000B00:" + Plugin;
    private const string LocationKey = "000A00:" + Plugin;
    private const uint StoryScriptEvent = 1414546259u;

    private static readonly ScriptSpec Form = TestHosts.Stub("Form");
    private static readonly ScriptSpec Probe = TestHosts.Stub("Probe", null, "Function Seen(Form akForm) global native");

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("garden-quest-gap-");
    private RadicleEnvironment? _env;
    private FormKey _quest, _bare, _root, _mid, _leaf, _stray, _loopA, _loopB, _owned, _unowned;

    public override void Dispose()
    {
        base.Dispose();
        _env?.Dispose();
        _directory.Delete(true);
    }

    private RadicleEnvironment Records()
    {
        if (_env is not null) return _env;
        var path = Path.Combine(_directory.FullName, Plugin);
        using (var file = PluginFile.Create(Plugin))
        {
            _quest = file.CreateRecord("QUST", "GapQuest");
            _bare = file.CreateRecord("QUST", "BareQuest");
            Assert.True(file.AddQuestObjective(_quest, 10, 0, "Find it"));
            Assert.True(file.AddQuestObjective(_quest, 20, 0, "Bring it back"));
            _root = file.CreateRecord("LCTN", "RootPlace");
            _mid = file.CreateRecord("LCTN", "MidPlace");
            _leaf = file.CreateRecord("LCTN", "LeafPlace");
            _stray = file.CreateRecord("LCTN", "StrayPlace");
            _loopA = file.CreateRecord("LCTN", "LoopA");
            _loopB = file.CreateRecord("LCTN", "LoopB");
            Parent(file, _mid, _root);
            Parent(file, _leaf, _mid);
            Parent(file, _loopA, _loopB);
            Parent(file, _loopB, _loopA);
            _owned = file.CreateRawRecord("PACK");
            _unowned = file.CreateRawRecord("PACK");
            Assert.True(file.SetSubrecordBytes(_owned, "QNAM", BitConverter.GetBytes(_quest.LocalId)));
            file.Write(path);
        }
        return _env = RadicleEnvironment.Load(new[] { path });
    }

    private static void Parent(PluginFile file, FormKey child, FormKey parent)
    {
        Assert.True(file.SetSubrecordBytes(child, "PNAM", BitConverter.GetBytes(parent.LocalId)));
    }

    private sealed class QueueWaiter(StoryEventQueue queue, StoryManagerStoredTree? tree) : IStoryEventWaiter
    {
        public List<(string Keyword, IReadOnlyList<PapyrusValue> Arguments, long Token)> Sent { get; } = [];

        public bool TrySend(string keyword, IReadOnlyList<PapyrusValue> arguments, long token)
        {
            if (tree is null || !queue.Enqueue(tree, StoryScriptEvent, "OnStoryScript", arguments, token)) return false;
            Sent.Add((keyword, arguments, token));
            return true;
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

    private static PapyrusValue Object(object key, string type) => PapyrusValue.FromObject(new EngineObjectReference(key.ToString()!) { ScriptType = type });

    private static EvidenceGate QuestGate() => TestHosts.Gate((QuestRecordNatives.SystemKey, "ENGINE_POLICY"), (StoryEventWaitNatives.SystemKey, "ENGINE_POLICY"), (NativeWait.Key, "ENGINE_POLICY"));

    private static ScriptInstance Attach(RadicleScriptHost host, string script, string owner)
    {
        var instance = host.Attach(script, owner: PapyrusOwnerId.ForForm(owner));
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        return instance;
    }

    [Fact]
    public void HasObjectiveAnswersFromTheObjectivesOfTheQuestRecord()
    {
        var gate = QuestGate();
        var host = Host(gate, [], TestHosts.Stub("Quest", "Form", "bool Function HasObjective(int aiObjective) native"),
            new ScriptSpec("Objectives",
                "Scriptname Objectives extends Quest\n" +
                "Bool Property Has Auto\n" +
                "Function Ask(Int index)\n" +
                "  Has = HasObjective(index)\n" +
                "EndFunction\n"));
        var report = new QuestRecordNatives(host, gate, new RadicleQuestRecordSource(RecordEnvironmentAdapter.Of(Records()))).Bind();
        Assert.Contains(report.Natives, outcome => outcome.Family.Native == new NativeId("Quest", "HasObjective") && outcome.State == AdapterState.Bound);
        var quest = Attach(host, "Objectives", _quest.ToString());
        var bare = Attach(host, "Objectives", _bare.ToString());

        foreach (var (index, expected) in new[] { (10, true), (20, true), (15, false), (0, false), (-1, false) })
        {
            Run(host, quest, "Ask", PapyrusValue.FromInt(index));
            Assert.Equal(expected, Read<bool>(host, quest, "Has"));
        }
        Run(host, bare, "Ask", PapyrusValue.FromInt(10));
        Assert.False(Read<bool>(host, bare, "Has"));
        Assert.False(host.RunEvent(Attach(host, "Objectives", _root.ToString()), "Ask", PapyrusValue.FromInt(10)).Completed);
        Assert.False(host.RunEvent(Attach(host, "Objectives", Missing), "Ask", PapyrusValue.FromInt(10)).Completed);
    }

    [Fact]
    public void GetOwningQuestAnswersTheQuestOfThePackageRecordOrNone()
    {
        var gate = QuestGate();
        var seen = new List<string?>();
        var host = Host(gate, seen, TestHosts.Stub("Quest", "Form"), TestHosts.Stub("Package", "Form", "Quest Function GetOwningQuest() native"),
            new ScriptSpec("Boxed",
                "Scriptname Boxed extends Package\n" +
                "Quest Property Expected Auto\n" +
                "Bool Property Same Auto\n" +
                "Function Remember(Quest akQuest)\n" +
                "  Expected = akQuest\n" +
                "EndFunction\n" +
                "Function Ask()\n" +
                "  Quest found = GetOwningQuest()\n" +
                "  Same = found == Expected\n" +
                "  Probe.Seen(found)\n" +
                "EndFunction\n"));
        var report = new QuestRecordNatives(host, gate, new RadicleQuestRecordSource(RecordEnvironmentAdapter.Of(Records()))).Bind();
        Assert.Contains(report.Natives, outcome => outcome.Family.Native == new NativeId("Package", "GetOwningQuest") && outcome.State == AdapterState.Bound);
        var owned = Attach(host, "Boxed", _owned.ToString());
        var unowned = Attach(host, "Boxed", _unowned.ToString());
        var notAPackage = Attach(host, "Boxed", _root.ToString());

        Run(host, owned, "Remember", Object(_quest, "Quest"));
        Run(host, owned, "Ask");
        Run(host, unowned, "Ask");

        Assert.True(Read<bool>(host, owned, "Same"));
        Assert.Equal([_quest.ToString(), null], seen);
        Assert.False(host.RunEvent(notAPackage, "Ask").Completed);
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public void ADeclarationThatDiffersFromTheOriginalIsRefusedRatherThanGuessed()
    {
        var gate = QuestGate();
        var host = Host(gate, [], TestHosts.Stub("Quest", "Form", "bool Function HasObjective(float afObjective) native"),
            TestHosts.Stub("Package", "Form", "Quest Function GetOwningQuest(int aiExtra) native"),
            new ScriptSpec("Wrong",
                "Scriptname Wrong extends Quest\n" +
                "Function Objective()\n" +
                "  HasObjective(10.0)\n" +
                "EndFunction\n"),
            new ScriptSpec("WrongPackage",
                "Scriptname WrongPackage extends Package\n" +
                "Function Owner()\n" +
                "  GetOwningQuest(1)\n" +
                "EndFunction\n"));
        new QuestRecordNatives(host, gate, new RadicleQuestRecordSource(RecordEnvironmentAdapter.Of(Records()))).Bind();

        Assert.False(host.RunEvent(Attach(host, "Wrong", _quest.ToString()), "Objective").Completed);
        Assert.False(host.RunEvent(Attach(host, "WrongPackage", _owned.ToString()), "Owner").Completed);
    }

    private static StoryManagerStoredTree StoryTree(FormKey quest)
    {
        var eventKey = new FormKey(Plugin, 0x900);
        var questKey = new FormKey(Plugin, 0x901);
        return new StoryManagerStoredTree(
        [
            new StoryManagerStoredNode(eventKey, StoryManagerNodeKind.Event, Plugin, "Event", null, null, StoryManagerNodeFlags.None,
                null, StoryScriptEvent, null, null, null, [1], [], [], 0),
            new StoryManagerStoredNode(questKey, StoryManagerNodeKind.Quest, Plugin, "Start", eventKey, null, StoryManagerNodeFlags.None,
                null, null, null, null, 0, [], [], [new StoryManagerStoredQuestEntry(quest, null)], 0),
        ], [0]);
    }

    private RadicleScriptHost StoryHost(EvidenceGate gate, IStoryEventWaiter waiter)
    {
        var host = Host(gate, [], TestHosts.Stub("Location", "Form"), TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Keyword", "Form", "bool Function SendStoryEventAndWait(Location akLoc = None, ObjectReference akRef1 = None, ObjectReference akRef2 = None, int aiValue1 = 0, int aiValue2 = 0) native"),
            new ScriptSpec("Teller",
                "Scriptname Teller\n" +
                "Bool Property Started Auto\n" +
                "Bool Property Done Auto\n" +
                "Function Tell(Keyword akKeyword, Location akLoc, ObjectReference akRef)\n" +
                "  Started = akKeyword.SendStoryEventAndWait(akLoc, akRef, None, 3, 4)\n" +
                "  Done = true\n" +
                "EndFunction\n"));
        var report = new StoryEventWaitNatives(host, gate, waiter).Bind();
        Assert.Contains(report.Natives, outcome => outcome.Family == StoryEventWaitNatives.WaitFamily && outcome.State == AdapterState.Bound);
        return host;
    }

    private static VmResult Tell(RadicleScriptHost host, ScriptInstance teller) =>
        host.RunEvent(teller, "Tell", Object(KeywordKey, "Keyword"), Object(LocationKey, "Location"), Object("000C01:" + Plugin, "ObjectReference"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SendStoryEventAndWaitWaitsForTheDrainAndAnswersWhetherAQuestStarted(bool starts)
    {
        var queue = new StoryEventQueue();
        var quest = new FormKey(Plugin, 0x800);
        var waiter = new QueueWaiter(queue, StoryTree(quest));
        var host = StoryHost(QuestGate(), waiter);
        var teller = host.Attach("Teller");
        Assert.True(host.Initialize(teller).Completed, teller.Failure);

        var waiting = Tell(host, teller);
        Assert.Equal(VmStopReason.Waiting, waiting.Reason);
        Assert.Equal(1, host.WaitingCount);
        var sent = Assert.Single(waiter.Sent);
        Assert.Equal(KeywordKey, sent.Keyword);
        Assert.Equal([LocationKey, "000C01:" + Plugin, null], sent.Arguments.Take(3).Select(value => (value.Reference as EngineObjectReference)?.Identity));
        Assert.Equal([3, 4], sent.Arguments.Skip(3).Select(value => (int)value.Integer));

        var started = new List<string>();
        var delivered = queue.Drain(key => { started.Add(key); return starts; }, (_, _, _) => { },
            (token, ok) => Assert.True(host.CompleteLatent(token, PapyrusValue.FromBool(ok))));
        host.RunStep(32);

        Assert.Equal([quest.ToString()], started);
        Assert.Equal(starts ? 1 : 0, delivered);
        Assert.Equal(0, host.WaitingCount);
        Assert.True(Read<bool>(host, teller, "Done"));
        Assert.Equal(starts, Read<bool>(host, teller, "Started"));
    }

    [Fact]
    public void SendStoryEventAndWaitRefusesWhenTheStoryManagerHasNoRouteForTheEvent()
    {
        var queue = new StoryEventQueue();
        foreach (var tree in new StoryManagerStoredTree?[] { null, new StoryManagerStoredTree([], []) })
        {
            var host = StoryHost(QuestGate(), new QueueWaiter(queue, tree));
            var teller = host.Attach("Teller");
            Assert.True(host.Initialize(teller).Completed, teller.Failure);
            var result = Tell(host, teller);
            Assert.NotEqual(VmStopReason.Waiting, result.Reason);
            Assert.False(result.Completed);
            Assert.Equal(0, host.WaitingCount);
        }
    }

    [Fact]
    public void ClearingTheStoryQueueReleasesWaitingScriptsWithFalseAndEachWaitGetsItsOwnToken()
    {
        var queue = new StoryEventQueue();
        var waiter = new QueueWaiter(queue, StoryTree(new FormKey(Plugin, 0x800)));
        var host = StoryHost(QuestGate(), waiter);
        var first = host.Attach("Teller");
        var second = host.Attach("Teller");
        Assert.True(host.Initialize(first).Completed, first.Failure);
        Assert.True(host.Initialize(second).Completed, second.Failure);

        Assert.Equal(VmStopReason.Waiting, Tell(host, first).Reason);
        Assert.Equal(VmStopReason.Waiting, Tell(host, second).Reason);
        Assert.Equal(2, host.WaitingCount);
        Assert.Equal(2, waiter.Sent.Select(entry => entry.Token).Distinct().Count());

        var released = queue.Clear();
        Assert.Equal(waiter.Sent.Select(entry => entry.Token).Order(), released.Order());
        foreach (var token in released) Assert.True(host.CompleteLatent(token, PapyrusValue.FromBool(false)));
        host.RunStep(32);

        Assert.Equal(0, host.WaitingCount);
        foreach (var teller in new[] { first, second })
        {
            Assert.True(Read<bool>(host, teller, "Done"));
            Assert.False(Read<bool>(host, teller, "Started"));
        }
        Assert.Empty(queue.Clear());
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
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class AliasAdoptionPortTests : HostFixture
{
    private const string QuestKey = "000800:Alias.esp";
    private const string BaseActor = "000900:Alias.esp";
    private const string RefOne = "000A01:Alias.esp";
    private const string RefTwo = "000A02:Alias.esp";
    private const string RefMissing = "000A03:Alias.esp";
    private const string DynamicToken = "dyn-42";
    private const string LocKey = "000B01:Alias.esp";

    private sealed class FakeReferenceHost : IAliasReferenceHost
    {
        public List<string> Lookups { get; } = new();

        public EngineObjectReference? ResolveReference(string refKey)
        {
            Lookups.Add(refKey);
            if (string.Equals(refKey, RefOne, StringComparison.OrdinalIgnoreCase))
                return new EngineObjectReference(PapyrusOwnerId.ForPlacedReference(BaseActor, RefOne)) { ScriptType = "Actor" };
            if (string.Equals(refKey, RefTwo, StringComparison.OrdinalIgnoreCase))
                return new EngineObjectReference(RefTwo) { ScriptType = "ObjectReference" };
            if (string.Equals(refKey, DynamicToken, StringComparison.OrdinalIgnoreCase))
                return new EngineObjectReference(PapyrusOwnerId.ForDynamicReference(BaseActor, DynamicToken)) { ScriptType = "Actor" };
            return null;
        }
    }

    private sealed class FakeLocations : IAliasLocationSource
    {
        public List<string> Lookups { get; } = new();

        public bool TryLocationOfAlias(string quest, int alias, out string? location)
        {
            Lookups.Add($"{quest}#{alias}");
            if (alias == 10)
            {
                location = LocKey;
                return true;
            }
            if (alias == 11)
            {
                location = null;
                return true;
            }
            location = null;
            return false;
        }
    }

    private sealed class Side
    {
        public Side()
        {
            Aliases = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), _ => null);
        }

        public QuestAliasResolver Aliases { get; }
        public FakeReferenceHost References { get; } = new();
        public FakeLocations Locations { get; } = new();
    }

    private sealed record Run(bool Completed, string Failure, int[] Counts, string[] Seen, Side Ran, Side Idle, int Adopted);

    private Run Play(bool adopt, string body, bool enableBeforeBind = false, bool bindLocations = true)
    {
        var counts = new List<int>();
        var seen = new List<string>();
        var gate = TestHosts.Gate((AliasNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Quest", "Form"),
            TestHosts.Stub("Location", "Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Alias", null, "Quest Function GetOwningQuest() native"),
            TestHosts.Stub("ReferenceAlias", "Alias",
                "ObjectReference Function GetReference() native",
                "Function ForceRefTo(ObjectReference akNewRef) native",
                "Function Clear() native"),
            TestHosts.Stub("LocationAlias", "Alias",
                "Location Function GetLocation() native",
                "Function ForceLocationTo(Location akNewLocation) native"),
            TestHosts.Stub("RefCollectionAlias", "Alias",
                "Int Function Find(ObjectReference akFindRef) native",
                "Int Function GetCount() native",
                "ObjectReference Function GetAt(Int aiIndex) native",
                "Function AddRef(ObjectReference akNewRef) native",
                "Function RemoveRef(ObjectReference akRemoveRef) native",
                "Function RemoveAll() native"),
            TestHosts.Stub("Probe", null,
                "ReferenceAlias Function RefAlias(Int aiId) global native",
                "ReferenceAlias Function BadAlias() global native",
                "LocationAlias Function LocAlias(Int aiId) global native",
                "RefCollectionAlias Function ColAlias(Int aiId) global native",
                "ObjectReference Function Placed() global native",
                "ObjectReference Function Plain() global native",
                "ObjectReference Function Missing() global native",
                "ObjectReference Function DynamicRef() global native",
                "ObjectReference Function FormArg() global native",
                "Location Function FormLocation() global native",
                "ObjectReference Function AliasArg() global native",
                "Function Seen(Form akForm) global native",
                "Function Count(Int aiValue) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n" + body + "EndFunction\n")));

        host.RegisterNative(new NativeId("Probe", "RefAlias"), arguments => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, (int)arguments[0].Integer)) { ScriptType = "ReferenceAlias" }));
        host.RegisterNative(new NativeId("Probe", "BadAlias"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForForm(QuestKey)) { ScriptType = "ReferenceAlias" }));
        host.RegisterNative(new NativeId("Probe", "LocAlias"), arguments => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, (int)arguments[0].Integer)) { ScriptType = "LocationAlias" }));
        host.RegisterNative(new NativeId("Probe", "ColAlias"), arguments => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, (int)arguments[0].Integer)) { ScriptType = "RefCollectionAlias" }));
        host.RegisterNative(new NativeId("Probe", "Placed"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForPlacedReference(BaseActor, RefOne)) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Plain"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(RefTwo) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Missing"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(RefMissing) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "DynamicRef"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForDynamicReference(BaseActor, DynamicToken)) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "FormArg"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForForm(BaseActor)) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "FormLocation"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForForm(LocKey)) { ScriptType = "Location" }));
        host.RegisterNative(new NativeId("Probe", "AliasArg"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, 99)) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
        {
            seen.Add(arguments[0].Reference is EngineObjectReference form ? $"{form.Identity}|{form.Owner?.Key}|{form.ScriptType}" : "none");
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Count"), arguments => { counts.Add((int)arguments[0].Integer); return PapyrusValue.None; });

        var legacy = new Side();
        var service = new Side();
        var session = new GameSession(host, gate)
        {
            AliasReferenceHost = service.References,
            AliasLocations = bindLocations ? service.Locations : null,
        };
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(), new ActorPresentationService(),
            new FactionService(), new InputLayerService(), new InventoryService(),
            new LiveQuestSceneService(() => session, () => null, () => service.Aliases), new AudioVisualService(), new UiMenuService());

        var adopted = enableBeforeBind ? AliasServiceAdoption.Enable(host, services) : 0;
        var aliasAdapter = new AliasNativeAdapters(host, gate, legacy.Aliases, legacy.References)
        {
            Locations = bindLocations ? legacy.Locations : null,
        };
        Assert.Equal(bindLocations ? 6 : 4, aliasAdapter.Bind().Bound);
        Assert.Equal(6, new CollectionAliasNativeAdapters(host, gate, legacy.Aliases, legacy.References).Bind().Bound);
        if (adopt) adopted = AliasServiceAdoption.Enable(host, services);

        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        var failure = result.Completed ? "" : TestHosts.Describe(host, result);
        return adopt
            ? new Run(result.Completed, failure, counts.ToArray(), seen.ToArray(), service, legacy, adopted)
            : new Run(result.Completed, failure, counts.ToArray(), seen.ToArray(), legacy, service, adopted);
    }

    private (Run Generated, Run Legacy) Both(string body, bool bindLocations = true)
    {
        var generated = Play(true, body, bindLocations: bindLocations);
        var legacy = Play(false, body, bindLocations: bindLocations);
        Assert.Equal(bindLocations ? 12 : 10, generated.Adopted);
        Assert.Equal(legacy.Completed, generated.Completed);
        Assert.Equal(legacy.Counts, generated.Counts);
        Assert.Equal(legacy.Seen, generated.Seen);
        Assert.Equal(legacy.Ran.References.Lookups, generated.Ran.References.Lookups);
        Assert.Empty(generated.Idle.References.Lookups);
        Assert.Empty(legacy.Idle.References.Lookups);
        Assert.Equal(legacy.Ran.Locations.Lookups, generated.Ran.Locations.Lookups);
        Assert.Empty(generated.Idle.Locations.Lookups);
        Assert.Empty(legacy.Idle.Locations.Lookups);
        return (generated, legacy);
    }

    [Fact]
    public void ReferenceAliasForceGetAndClearMatchLegacyOnTheServiceSide()
    {
        var (generated, _) = Both(
            "  ReferenceAlias a = Probe.RefAlias(1)\n" +
            "  Probe.Seen(a.GetReference())\n" +
            "  a.ForceRefTo(Probe.Placed())\n" +
            "  Probe.Seen(a.GetReference())\n" +
            "  a.ForceRefTo(Probe.DynamicRef())\n" +
            "  Probe.Seen(a.GetReference())\n" +
            "  a.ForceRefTo(Probe.Missing())\n" +
            "  Probe.Seen(a.GetReference())\n" +
            "  a.ForceRefTo(None)\n" +
            "  Probe.Seen(a.GetReference())\n" +
            "  a.ForceRefTo(Probe.Plain())\n" +
            "  Probe.Seen(a.GetReference())\n" +
            "  a.Clear()\n" +
            "  Probe.Seen(a.GetReference())\n");

        var placedOwner = PapyrusOwnerId.ForPlacedReference(BaseActor, RefOne).Key;
        var dynamicOwner = PapyrusOwnerId.ForDynamicReference(BaseActor, DynamicToken).Key;
        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal(new[]
        {
            "none",
            $"{placedOwner}|{placedOwner}|Actor",
            $"{dynamicOwner}|{dynamicOwner}|Actor",
            "none",
            "none",
            $"{RefTwo}||ObjectReference",
            "none",
        }, generated.Seen);
        Assert.Null(generated.Ran.Aliases.Resolve(QuestKey, 1));
    }

    [Fact]
    public void AliasGetOwningQuestReturnsTheFormOwnerAcrossAliasSubtypes()
    {
        var (generated, _) = Both(
            "  Probe.Seen(Probe.RefAlias(1).GetOwningQuest())\n" +
            "  Probe.Seen(Probe.LocAlias(10).GetOwningQuest())\n" +
            "  Probe.Seen(Probe.ColAlias(20).GetOwningQuest())\n");

        var owner = PapyrusOwnerId.ForForm(QuestKey).Key;
        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal(3, generated.Seen.Length);
        foreach (var entry in generated.Seen) Assert.StartsWith($"{owner}|{owner}|", entry);
    }

    [Fact]
    public void LocationAliasGetLocationAnswersTypedLocationNoneOrFailure()
    {
        var (known, _) = Both(
            "  Probe.Seen(Probe.LocAlias(10).GetLocation())\n" +
            "  Probe.Seen(Probe.LocAlias(11).GetLocation())\n");
        var (unknown, unknownLegacy) = Both("  Probe.Seen(Probe.LocAlias(12).GetLocation())\n");

        Assert.True(known.Completed, known.Failure);
        Assert.Equal(new[] { $"{LocKey}||Location", "none" }, known.Seen);
        Assert.False(unknown.Completed);
        Assert.Contains($"the location of alias 12 of quest {QuestKey} cannot be resolved by the engine", unknown.Failure);
        Assert.Contains($"the location of alias 12 of quest {QuestKey} cannot be resolved by the engine", unknownLegacy.Failure);
    }

    [Fact]
    public void LocationAliasForceLocationToOverridesTheRecordFillOnBothPaths()
    {
        var (generated, legacy) = Both(
            "  Location here = Probe.LocAlias(10).GetLocation()\n" +
            "  Probe.LocAlias(12).ForceLocationTo(here)\n" +
            "  Probe.Seen(Probe.LocAlias(12).GetLocation())\n" +
            "  Probe.LocAlias(10).ForceLocationTo(None)\n" +
            "  Probe.Seen(Probe.LocAlias(10).GetLocation())\n");

        Assert.True(generated.Completed, generated.Failure);
        Assert.True(legacy.Completed, legacy.Failure);
        Assert.Equal(new[] { $"{LocKey}||Location", "none" }, generated.Seen);
        Assert.Equal(generated.Seen, legacy.Seen);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LocationAliasForceLocationToTakesAFormOwnedLocation(bool generated)
    {
        var run = Play(generated,
            "  Probe.LocAlias(12).ForceLocationTo(Probe.FormLocation())\n" +
            "  Probe.Seen(Probe.LocAlias(12).GetLocation())\n");

        Assert.True(run.Completed, run.Failure);
        Assert.Equal(new[] { $"{LocKey}||Location" }, run.Seen);
    }

    [Fact]
    public void RefCollectionAliasOperationsMatchLegacyOnTheServiceSide()
    {
        var (generated, _) = Both(
            "  RefCollectionAlias c = Probe.ColAlias(20)\n" +
            "  Probe.Count(c.GetCount())\n" +
            "  c.AddRef(Probe.Placed())\n" +
            "  c.AddRef(Probe.Plain())\n" +
            "  c.AddRef(Probe.Placed())\n" +
            "  c.AddRef(None)\n" +
            "  Probe.Count(c.GetCount())\n" +
            "  Probe.Count(c.Find(Probe.Placed()))\n" +
            "  Probe.Count(c.Find(Probe.Plain()))\n" +
            "  Probe.Count(c.Find(Probe.Missing()))\n" +
            "  Probe.Count(c.Find(None))\n" +
            "  Probe.Seen(c.GetAt(0))\n" +
            "  Probe.Seen(c.GetAt(1))\n" +
            "  Probe.Seen(c.GetAt(-1))\n" +
            "  Probe.Seen(c.GetAt(2))\n" +
            "  c.RemoveRef(None)\n" +
            "  c.RemoveRef(Probe.Placed())\n" +
            "  Probe.Count(c.GetCount())\n" +
            "  Probe.Count(c.Find(Probe.Plain()))\n" +
            "  c.RemoveAll()\n" +
            "  Probe.Count(c.GetCount())\n");

        var placedOwner = PapyrusOwnerId.ForPlacedReference(BaseActor, RefOne).Key;
        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal(new[] { 0, 2, 0, 1, -1, -1, 1, 0, 0 }, generated.Counts);
        Assert.Equal(new[] { $"{placedOwner}|{placedOwner}|Actor", $"{RefTwo}||ObjectReference", "none", "none" }, generated.Seen);
        Assert.Empty(generated.Ran.Aliases.Members(QuestKey, 20));
    }

    [Fact]
    public void NonAliasReceiverAndUnsupportedArgumentOwnersFailTheSameOnBothPaths()
    {
        var (badReceiver, badReceiverLegacy) = Both("  Probe.BadAlias().Clear()\n");
        var (formArg, formArgLegacy) = Both("  Probe.RefAlias(1).ForceRefTo(Probe.FormArg())\n");
        var (aliasArg, aliasArgLegacy) = Both("  Probe.ColAlias(20).AddRef(Probe.AliasArg())\n");

        Assert.False(badReceiver.Completed);
        Assert.Contains("the receiver is not a quest alias", badReceiver.Failure);
        Assert.Contains("the receiver is not a quest alias", badReceiverLegacy.Failure);
        Assert.False(formArg.Completed);
        Assert.Contains("the receiver owner kind Form is unsupported", formArg.Failure);
        Assert.Contains("the receiver owner kind Form is unsupported", formArgLegacy.Failure);
        Assert.False(aliasArg.Completed);
        Assert.Contains("the receiver owner kind QuestAlias is unsupported", aliasArg.Failure);
        Assert.Contains("the receiver owner kind QuestAlias is unsupported", aliasArgLegacy.Failure);
    }

    [Fact]
    public void EnablingBeforeLegacyBindAdoptsNothingAndMissingLocationSourceSkipsGetLocation()
    {
        var before = Play(false, "  Probe.RefAlias(1).ForceRefTo(Probe.Plain())\n  Probe.Seen(Probe.RefAlias(1).GetReference())\n", enableBeforeBind: true);
        var (noLoc, _) = Both("  Probe.RefAlias(1).ForceRefTo(Probe.Plain())\n  Probe.Seen(Probe.RefAlias(1).GetReference())\n", bindLocations: false);

        Assert.Equal(0, before.Adopted);
        Assert.True(before.Completed, before.Failure);
        Assert.Equal(new[] { $"{RefTwo}||ObjectReference" }, before.Seen);
        Assert.True(noLoc.Completed, noLoc.Failure);
        Assert.Equal(new[] { $"{RefTwo}||ObjectReference" }, noLoc.Seen);
    }
}
}
