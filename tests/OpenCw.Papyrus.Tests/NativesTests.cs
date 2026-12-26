namespace OpenCw.Papyrus.Tests
{
using OpenCommonwealth.Services.Papyrus.Events;
using Xunit;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Host;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vmad;
using FormKey = Radicle.Interop.FormKey;
using DialogueInfo = Radicle.Interop.DialogueInfo;
using DialogueText = Radicle.Interop.DialogueText;
using NameKind = Radicle.Interop.Native.NameKind;
using System.IO;
using System.Text.Json;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Papyrus.Session;
using System.Text;
using Radicle.Interop;
using InfoFragmentState = Radicle.Interop.Native.InfoFragmentState;
using VmadValueKind = Radicle.Interop.Native.VmadValueKind;
using System.Reflection;
using System.Globalization;
using Record = Radicle.Interop.Record;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using OpenCommonwealth.Tests;
using System.Text.Json.Serialization;
using OpenCommonwealth.Services.Papyrus.Ui;
using System.Numerics;
using Vector3 = System.Numerics.Vector3;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Simulation.Services;
using System.Text.RegularExpressions;
using AssetResolver = Radicle.Interop.AssetResolver;
using PexFile = Radicle.Interop.PexFile;
using Interaction = OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Generated;
using OpenCommonwealth.Services.Conditions;

public sealed class EventArgumentTypingTests : HostFixture
{
    private const string PlayerRef = "000014:Fallout4.esm";

    private static readonly PapyrusOwnerId Player = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", PlayerRef);

    private static readonly ScriptSpec CheckerSpec = new("Checker",
        "Scriptname Checker\n" +
        "Bool Property Same Auto\n" +
        "Event OnTriggerEnter(ObjectReference akActionRef)\n" +
        "  Same = akActionRef == Game.GetPlayer()\n" +
        "EndEvent\n");

    private RadicleScriptHost Host(bool ownedResult = false)
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"), TestHosts.Stub("ObjectReference", "Form"), TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Game", null, "Actor Function GetPlayer() global native"),
            TestHosts.Stub("PlayerOne", "Actor"), TestHosts.Stub("PlayerTwo", "Actor"), CheckerSpec));
        if (ownedResult) host.RegisterNative(new NativeId("Game", "GetPlayer"), _ => PapyrusValue.FromObject(new EngineObjectReference(Player) { ScriptType = "Actor" }));
        new CoreNativeAdapters(host, gate, () => 3.0, () => PlayerRef, _ => { }).Bind();
        return host;
    }

    private static bool SameAsPlayer(RadicleScriptHost host, string? scriptType)
    {
        var checker = host.Attach("Checker");
        Assert.True(host.Initialize(checker).Completed, checker.Failure);
        var result = host.RunEvent(checker, "OnTriggerEnter", PapyrusValue.FromObject(new EngineObjectReference(Player) { ScriptType = scriptType }));
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(host.TryReadScalarProperty(checker, "Same", out var same));
        return (bool)same!;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void AnEventArgumentEqualsTheNativePlayerWhateverNumberOfScriptsTheReferenceHolds(int scripts) => Compare(scripts, false);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AnEventArgumentEqualsANativeResultThatCarriesTheOwnerWhateverNumberOfScripts(int scripts) => Compare(scripts, true);

    private void Compare(int scripts, bool ownedResult)
    {
        var host = Host(ownedResult);
        foreach (var name in new[] { "PlayerOne", "PlayerTwo" }.Take(scripts)) host.Attach(name, owner: Player);

        Assert.True(SameAsPlayer(host, "Actor"));
    }
}

public class GameSessionTests
{
    private static readonly PapyrusOwnerId Owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Ref:Probe.esp");
    private static readonly PapyrusOwnerId Activator = PapyrusOwnerId.ForPlacedReference("Actor:Probe.esp", "Player:Probe.esp");
    private const string Metadata = "[{\"name\":\"First\",\"properties\":[{\"name\":\"Count\",\"type\":\"Int\",\"value\":\"7\"}]},{\"name\":\"Second\",\"properties\":[]}]";

    private static readonly string[] SessionKeys =
    {
        "vm.session.cell_lifecycle", "vm.session.activation_routing", "vmad.reference_compiled_attachments",
        "owner.engine_identity", "event.OnActivate",
    };

    private static ScriptSpec Handler(string name, bool waiting, string members) => new(name,
        $"Scriptname {name}\n" + members +
        "Function OnActivate(ObjectReference akActionRef)\n" +
        (waiting ? "  Int got = External.Answer()\n  External.Observe(got)\n" : "") +
        "EndFunction\n");

    internal static GameSession Session(bool sourceAllowed = true, bool waiting = false,
        string? bindingStatus = "ENGINE_POLICY")
    {
        var rows = SessionKeys.Select(key => (key, "ENGINE_POLICY")).ToList();
        rows.Add(("vmad.reference_source", sourceAllowed ? "ENGINE_POLICY" : "UNPROVEN"));
        if (bindingStatus is not null) rows.Add(("vmad.value_binding", bindingStatus));
        var gate = TestHosts.Gate(rows.ToArray());
        return new GameSession(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference"),
            TestHosts.Stub("External", null, "Int Function Answer() global native", "Function Observe(Int value) global native"),
            Handler("First", waiting, "Int Property Count Auto\n"),
            Handler("Second", waiting, "")), gate);
    }

    private static GameSession RealRegistrySession(bool waiting)
    {
        using var resource = typeof(GameSession).Assembly.GetManifestResourceStream("OpenCw.Papyrus.EvidenceRegistry")!;
        using var reader = new StreamReader(resource);
        var gate = new EvidenceGate(EvidenceRegistry.Load(reader.ReadToEnd()));
        return new GameSession(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference"),
            TestHosts.Stub("External", null, "Int Function Answer() global native", "Function Observe(Int value) global native"),
            Handler("First", waiting, "Int Property Count Auto\n"),
            Handler("Second", waiting, "")), gate);
    }

    [Fact]
    public void TheEmbeddedRegistryAttachesAScriptAndDeliversOnActivate()
    {
        using var session = RealRegistrySession(waiting: false);
        var attached = session.AttachReference("Played", Owner, Metadata);
        Assert.Null(attached.Refusal);
        Assert.Equal(PapyrusValue.FromInt(7), attached.Instances[0].Properties["Count"]);
        Assert.Equal(2, session.Activate(Owner, Activator).Delivered);
    }

    [Fact]
    public void AMissingNativeDegradesToANonDeliveryAndTheSessionKeepsRunning()
    {
        using var session = RealRegistrySession(waiting: true);
        Assert.Null(session.AttachReference("Played", Owner, Metadata).Refusal);
        var batch = session.Activate(Owner, Activator);
        Assert.Equal(0, batch.Delivered);
        Assert.Equal(2, batch.Outcomes.Count);
        var other = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Other:Probe.esp");
        Assert.Null(session.AttachReference("Played", other, Metadata).Refusal);
    }

    [Fact]
    public void AnAttachWhoseOnInitWaitsIsReadyAndAFailingOnInitIsNot()
    {
        using var resource = typeof(GameSession).Assembly.GetManifestResourceStream("OpenCw.Papyrus.EvidenceRegistry")!;
        using var reader = new StreamReader(resource);
        var gate = new EvidenceGate(EvidenceRegistry.Load(reader.ReadToEnd()));
        using var session = new GameSession(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference"),
            TestHosts.Stub("External", null, "Int Function Answer() global native"),
            new ScriptSpec("Sleeper", "Scriptname Sleeper\nEvent OnInit()\n  Int got = External.Answer()\nEndEvent\n"),
            new ScriptSpec("Quiet", "Scriptname Quiet\nEvent OnInit()\nEndEvent\n")), gate);
        session.Host.RegisterNative(new NativeId("External", "Answer"), _ => throw new NativeWait(1));

        var waiting = session.AttachReference("Cell", Owner, "[{\"name\":\"Sleeper\",\"properties\":[]}]");
        var quiet = session.AttachReference("Cell", PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Quiet:Probe.esp"), "[{\"name\":\"Quiet\",\"properties\":[]}]");

        Assert.Equal(VmStopReason.Waiting, Assert.Single(waiting.Initialization).Reason);
        Assert.True(waiting.Ready);
        Assert.True(quiet.Ready);
        Assert.False(new ReferenceAttachResult(waiting.Instances, new[] { new VmResult(VmStopReason.NativeFailed, PapyrusValue.None, null, "boom", 0) }, null).Ready);
        Assert.False(new ReferenceAttachResult(waiting.Instances, waiting.Initialization, "refused").Ready);
    }

    [Fact]
    public void ATriggerEntryReachesTheAreaScriptWithTheEnteringReference()
    {
        using var resource = typeof(GameSession).Assembly.GetManifestResourceStream("OpenCw.Papyrus.EvidenceRegistry")!;
        using var reader = new StreamReader(resource);
        var gate = new EvidenceGate(EvidenceRegistry.Load(reader.ReadToEnd()));
        using var session = new GameSession(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference"),
            new ScriptSpec("Zone", "Scriptname Zone\nFunction OnTriggerEnter(ObjectReference akActionRef)\nEndFunction\n")), gate);
        Assert.Null(session.AttachReference("Played", Owner, "[{\"name\":\"Zone\",\"properties\":[]}]").Refusal);
        Assert.Equal(1, session.Trigger(Owner, Activator, true).Delivered);
        Assert.Equal(1, session.Trigger(Owner, Activator, false).NoHandler);
    }

    [Fact]
    public void HolotapeHooksDeliverArgumentsToTheSpecifiedReferenceAndRespectParking()
    {
        using var resource = typeof(GameSession).Assembly.GetManifestResourceStream("OpenCw.Papyrus.EvidenceRegistry")!;
        using var reader = new StreamReader(resource);
        var gate = new EvidenceGate(EvidenceRegistry.Load(reader.ReadToEnd()));
        using var session = new GameSession(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference"),
            TestHosts.Stub("External", null, "Function Play(ObjectReference value) global native", "Function Chatter(String text, Float value) global native"),
            new ScriptSpec("Tape", "Scriptname Tape\nFunction OnHolotapePlay(ObjectReference terminal)\n  External.Play(terminal)\nEndFunction\nFunction OnHolotapeChatter(String text, Float value)\n  External.Chatter(text, value)\nEndFunction\n")), gate);
        var played = new List<PapyrusValue>();
        var chatter = new List<PapyrusValue>();
        session.Host.RegisterNative(new NativeId("External", "Play"), values => { played.Add(values[0]); return PapyrusValue.None; });
        session.Host.RegisterNative(new NativeId("External", "Chatter"), values => { chatter.AddRange(values); return PapyrusValue.None; });
        Assert.Null(session.AttachReference("Played", Owner, "[{\"name\":\"Tape\",\"properties\":[]}]").Refusal);
        Assert.Equal(1, session.HolotapePlay(Owner, Activator).Delivered);
        Assert.Equal(1, session.HolotapePlay(Owner, null).Delivered);
        Assert.Equal(PapyrusValue.FromObject(new EngineObjectReference(Activator)), played[0]);
        Assert.Equal(PapyrusValue.None, played[1]);
        Assert.Equal(1, session.HolotapeChatter(Owner, "score", 42.5).Delivered);
        Assert.Equal(new[] { PapyrusValue.FromString("score"), PapyrusValue.FromFloat(42.5) }, chatter);
        session.DetachCell("Played");
        Assert.Equal(1, session.HolotapePlay(Owner, Activator).SkippedParked);
        Assert.Equal(2, played.Count);
    }

    [Fact]
    public void AReattachedCellOwnerReceivesCellAttachOnlyAfterReattach()
    {
        using var resource = typeof(GameSession).Assembly.GetManifestResourceStream("OpenCw.Papyrus.EvidenceRegistry")!;
        using var reader = new StreamReader(resource);
        var gate = new EvidenceGate(EvidenceRegistry.Load(reader.ReadToEnd()));
        using var session = new GameSession(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference"),
            new ScriptSpec("Zone", "Scriptname Zone\nFunction OnCellAttach()\nEndFunction\n")), gate);
        Assert.Null(session.AttachReference("Cell", Owner, "[{\"name\":\"Zone\",\"properties\":[]}]").Refusal);
        session.DetachCell("Cell");
        Assert.False(session.Lifecycle.Transition(Owner, LifecycleTransition.CellAttached).Delivered);
        session.ReattachCell("Cell", new HashSet<PapyrusOwnerId> { Owner });
        Assert.True(session.Lifecycle.Transition(Owner, LifecycleTransition.CellAttached).Delivered);
    }

    [Fact]
    public void ANestedEventFromAHandlerStaysBounded()
    {
        using var resource = typeof(GameSession).Assembly.GetManifestResourceStream("OpenCw.Papyrus.EvidenceRegistry")!;
        using var reader = new StreamReader(resource);
        var gate = new EvidenceGate(EvidenceRegistry.Load(reader.ReadToEnd()));
        using var session = new GameSession(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference"),
            TestHosts.Stub("External", null, "Function Ping() global native"),
            new ScriptSpec("Loop", "Scriptname Loop\nFunction OnActivate(ObjectReference akActionRef)\n  External.Ping()\nEndFunction\n")), gate);
        var calls = 0;
        session.Host.RegisterNative(new NativeId("External", "Ping"), _ =>
        {
            calls++;
            session.Events.Send(new EngineEvent("OnActivate", Array.Empty<PapyrusValue>(), Owner));
            session.Events.Send(new EngineEvent("OnActivate", Array.Empty<PapyrusValue>()));
            return PapyrusValue.None;
        });
        Assert.Null(session.AttachReference("Cell", Owner, "[{\"name\":\"Loop\",\"properties\":[]}]").Refusal);
        session.Activate(Owner, Activator);
        Assert.InRange(calls, 1, 9);
    }

    [Fact]
    public void TheManifestNamesEveryFieldThatDiffersFromThePin()
    {
        var stale = new ScriptCacheManifest(1, RadiclePin.Repository, "oldcommit", RadiclePin.AbiVersion - 1, "Data", 2, 0, 0, 0,
            Array.Empty<string>(), Array.Empty<ScriptCacheEntry>());
        var text = stale.DescribeMismatch();
        Assert.Contains("format 1", text);
        Assert.Contains("count 2", text);
        Assert.Contains($"ABI {RadiclePin.AbiVersion - 1} (pin {RadiclePin.AbiVersion})", text);
        Assert.Contains("commit oldcommit", text);
        var current = new ScriptCacheManifest(ScriptCacheManifest.CurrentFormatVersion, RadiclePin.Repository, RadiclePin.Commit,
            RadiclePin.AbiVersion, "Data", 0, 0, 0, 0, Array.Empty<string>(), Array.Empty<ScriptCacheEntry>());
        Assert.Null(current.DescribeMismatch());
    }

    [Fact]
    public void TwoCellsShareOneHostAndReattachTheExactInstances()
    {
        using var session = Session();
        var first = session.AttachReference("Played", Owner, Metadata);
        var streamed = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Streamed:Probe.esp");
        var second = session.AttachReference("Streamed", streamed, Metadata);
        Assert.Null(first.Refusal);
        Assert.Null(second.Refusal);
        Assert.Equal(4, session.Host.Instances.Count);
        Assert.Equal(PapyrusValue.FromInt(7), first.Instances[0].Properties["Count"]);
        Assert.Equal(2, session.Activate(Owner, Activator).Delivered);
        session.DetachCell("Streamed");
        Assert.Equal(2, session.Activate(streamed, Activator).SkippedParked);
        session.ReattachCell("Streamed");
        var restored = session.AttachReference("Streamed", streamed, Metadata);
        Assert.Same(second, restored);
        Assert.Same(second.Instances[0], session.Cells.InstanceFor(streamed.Key));
        Assert.Equal(2, session.Activate(streamed, Activator).Delivered);
        Assert.Equal(4, session.Host.Instances.Count);
    }

    [Theory]
    [InlineData("[{\"name\":\"First\",\"properties\":[]},{\"name\":\"first\",\"properties\":[]}]", false, "duplicate script attachments are unsupported")]
    [InlineData("[{\"name\":\"Missing\",\"properties\":[]}]", false, "the cache has no script named Missing")]
    [InlineData("[{\"name\":\"First\",\"properties\":[]}]", true, "Radicle reported a partial reference VMAD decode")]
    [InlineData("[42]", false, "compiled script metadata has an invalid attachment or property shape")]
    public void ReferencePreflightRefusesWithoutAttachingAnything(string metadata, bool partial, string refusal)
    {
        using var session = Session();
        Assert.Equal(refusal, session.AttachReference("Cell", Owner, metadata, partial).Refusal);
        Assert.Empty(session.Host.Instances);
        Assert.Equal(1, session.RefusedReferences);
    }

    [Fact]
    public void AMissingScriptRefusesOnlyItselfAndItsSiblingAttaches()
    {
        using var session = Session();
        var result = session.AttachReference("Cell", Owner,
            "[{\"name\":\"First\",\"properties\":[]},{\"name\":\"Missing\",\"properties\":[]}]");
        Assert.Null(result.Refusal);
        Assert.True(result.Partial);
        Assert.Equal("First", Assert.Single(result.Instances).ScriptName);
        var issue = Assert.Single(result.Issues);
        Assert.Equal((Owner.Key, "Missing", (string?)null), (issue.Owner, issue.Script, issue.Property));
        Assert.Equal("the cache has no script named Missing", issue.Reason);
        Assert.Equal((0, 1, 1, 0), (session.RefusedReferences, session.PartialReferences, session.RefusedScripts, session.UnboundProperties));
        Assert.Single(session.Host.Instances);
    }

    [Fact]
    public void APartialResultIsReusedForTheSameMetadataWithoutRecountingIssues()
    {
        using var session = Session();
        const string metadata = "[{\"name\":\"First\",\"properties\":[]},{\"name\":\"Missing\",\"properties\":[]}]";
        var first = session.AttachReference("Cell", Owner, metadata);
        var again = session.AttachReference("Cell", Owner, metadata);
        Assert.Same(first, again);
        Assert.Equal((0, 1, 1), (session.RefusedReferences, session.PartialReferences, session.RefusedScripts));
        Assert.Single(session.AttachIssues);
        Assert.Single(session.Host.Instances);
    }

    [Fact]
    public void AnUnsupportedPropertyLeavesOnlyThatPropertyUnboundAndNamed()
    {
        using var session = Session();
        var result = session.AttachReference("Cell", Owner, """
            [{"name":"First","properties":[
              {"name":"Count","type":"Int","value":"7"},
              {"name":"Refs","type":"Array","elementType":"Object","elements":[
                {"name":"","type":"Object","value":null,"unsupported":"object value is empty"}]}]}]
            """);
        Assert.Null(result.Refusal);
        var instance = Assert.Single(result.Instances);
        Assert.Equal(PapyrusValue.FromInt(7), instance.Properties["Count"]);
        Assert.False(instance.Properties.ContainsKey("Refs"));
        var issue = Assert.Single(result.Issues);
        Assert.Equal(("First", "Refs"), (issue.Script, issue.Property));
        Assert.StartsWith("an attachment carries an unsupported property value", issue.Reason);
        Assert.Equal((0, 1, 0, 1), (session.RefusedReferences, session.PartialReferences, session.RefusedScripts, session.UnboundProperties));
    }

    [Fact]
    public void DuplicatePropertyNamesRefuseOnlyThatScript()
    {
        using var session = Session();
        var result = session.AttachReference("Cell", Owner, """
            [{"name":"First","properties":[
              {"name":"Count","type":"Int","value":"1"},{"name":"count","type":"Int","value":"2"}]},
             {"name":"Second","properties":[]}]
            """);
        Assert.Null(result.Refusal);
        Assert.Equal("Second", Assert.Single(result.Instances).ScriptName);
        var issue = Assert.Single(result.Issues);
        Assert.Equal(("First", "duplicate property names are unsupported"), (issue.Script, issue.Reason));
        Assert.Equal(1, session.RefusedScripts);
    }

    [Fact]
    public void AnOwnerWhoseEveryScriptIsRefusedIsRefusedWithTheFirstIssue()
    {
        using var session = Session();
        var result = session.AttachReference("Cell", Owner,
            "[{\"name\":\"Gone\",\"properties\":[]},{\"name\":\"Lost\",\"properties\":[]}]");
        Assert.Equal("the cache has no script named Gone", result.Refusal);
        Assert.Empty(result.Instances);
        Assert.Equal(new[] { "Gone", "Lost" }, result.Issues.Select(issue => issue.Script));
        Assert.Equal((1, 0, 2), (session.RefusedReferences, session.PartialReferences, session.RefusedScripts));
        Assert.Empty(session.Host.Instances);
    }

    [Fact]
    public void TheAttachIssueLogKeepsOnlyTheNewestEntries()
    {
        using var session = Session();
        for (var index = 0; index < 70; index++)
        {
            var owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", $"Ref{index}:Probe.esp");
            session.AttachReference("Cell", owner, "[{\"name\":\"Missing\",\"properties\":[]}]");
        }
        Assert.Equal(64, session.AttachIssues.Count);
        Assert.Equal(70, session.RefusedReferences);
        Assert.Contains("Ref69", session.AttachIssues.Last().Owner);
    }

    [Fact]
    public void FailedLaterBindingRollsBackOnlyNewInstances()
    {
        using var session = Session();
        var existing = session.Cells.Bind("Cell", Owner.Key, "Second", owner: Owner);
        var result = session.AttachReference("Cell", Owner, Metadata);
        Assert.NotNull(result.Refusal);
        Assert.Equal(1, session.Cells.BoundInstances);
        Assert.Same(existing, session.Cells.InstanceFor(Owner.Key));
        Assert.False(session.Events.IsRegistered(Owner));
        session.Cells.Unbind(Owner.Key, existing);
        Assert.True(session.AttachReference("Cell", Owner, Metadata).Ready);
        Assert.Equal(2, session.Cells.BoundInstances);
    }

    [Fact]
    public void EventRecipientsAreSnapshottedBeforeHandlersMutateRegistration()
    {
        using var session = Session(waiting: true);
        var attached = session.AttachReference("Cell", Owner, Metadata);
        var hits = 0;
        session.Host.RegisterNative(new NativeId("External", "Answer"), _ =>
        {
            session.Events.Unregister(Owner, attached.Instances[1]);
            return PapyrusValue.FromInt(1);
        });
        session.Host.RegisterNative(new NativeId("External", "Observe"), _ =>
        {
            hits++;
            return PapyrusValue.None;
        });
        var batch = session.Activate(Owner, Activator);
        Assert.Equal(2, batch.Delivered);
        Assert.Equal(2, hits);
    }

    [Fact]
    public void AClosedValueBindingGateDoesNotRefusePropertyFreeAttachments()
    {
        using var session = Session(bindingStatus: "UNPROVEN");
        var result = session.AttachReference("Cell", Owner, "[{\"name\":\"First\",\"properties\":[]}]");
        Assert.Null(result.Refusal);
        Assert.Single(result.Instances);
        Assert.Equal(0, session.RefusedReferences);
    }

    [Fact]
    public void DetachingCellsWithoutScriptsDoesNotAccumulateParkedEntries()
    {
        using var session = Session();
        foreach (var cell in new[] { "EmptyFirst", "EmptySecond", "EmptyThird" }) session.DetachCell(cell);
        Assert.Equal(0, session.Cells.ParkedInstances);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADetachedWaitingHandlerResumesOnTheRadicleHostAndIsNotRerunOnReattach(bool completeFirst)
    {
        using var session = Session(waiting: true);
        session.AttachReference("Cell", Owner, "[{\"name\":\"First\",\"properties\":[]}]");
        var observed = new List<PapyrusValue>();
        session.Host.RegisterNative(new NativeId("External", "Answer"), _ => throw new NativeWait(42));
        session.Host.RegisterNative(new NativeId("External", "Observe"), values =>
        {
            observed.Add(values[0]);
            return PapyrusValue.None;
        });
        Assert.Equal(1, session.Activate(Owner, Activator).Pending);
        if (completeFirst) Assert.True(session.Host.CompleteLatent(42, PapyrusValue.FromInt(9)));
        session.DetachCell("Cell");
        if (!completeFirst) Assert.True(session.Host.CompleteLatent(42, PapyrusValue.FromInt(9)));
        session.Host.RunStep(32);
        Assert.Equal(PapyrusValue.FromInt(9), Assert.Single(observed));
        session.ReattachCell("Cell");
        session.Host.RunStep(32);
        Assert.Equal(PapyrusValue.FromInt(9), Assert.Single(observed));
        Assert.Equal(1, session.Events.Pending);
        Assert.Equal(0, session.Events.Delivered);
    }

    [Fact]
    public void LoadingRefusesWhenTheManifestIsMissing()
    {
        using var cache = new TempCache();
        var error = Assert.Throws<InvalidOperationException>(() => GameSessionLoader.Load(cache.Store));
        Assert.Contains(cache.Store.Location, error.Message, StringComparison.Ordinal);
        Assert.Contains("asset converter", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--scripts-only", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadingValidatesCachePinAndMissingPex(bool missingPex)
    {
        using var cache = new TempCache();
        var built = CacheFixture.Build(cache.Store, TestHosts.Stub("First"));
        using (var session = GameSessionLoader.Load(cache.Store)) Assert.True(session.Host.HasScript("First"));
        if (missingPex) cache.Store.Files.Remove(Assert.Single(built.Manifest.Entries).PexFile);
        else cache.Store.Files[ScriptCacheLayout.ManifestEntry] = Encoding.UTF8.GetBytes((built.Manifest with { RadicleAbiVersion = 7 }).ToJson());
        Assert.Throws<InvalidOperationException>(() => GameSessionLoader.Load(cache.Store));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadOrRebuildRebuildsAMissingOrStaleCacheThenLoads(bool stalePin)
    {
        using var cache = new TempCache();
        if (stalePin)
        {
            var built = CacheFixture.Build(cache.Store, TestHosts.Stub("First"));
            cache.Store.Files[ScriptCacheLayout.ManifestEntry] = Encoding.UTF8.GetBytes((built.Manifest with { RadicleAbiVersion = 7 }).ToJson());
        }
        var refusals = new List<string>();
        using var session = GameSessionLoader.LoadOrRebuild(refusal =>
        {
            refusals.Add(refusal);
            CacheFixture.Build(cache.Store, TestHosts.Stub("First"));
        }, cache.Store);
        Assert.True(session.Host.HasScript("First"));
        Assert.Contains(stalePin ? "Radicle pin" : "no script cache", Assert.Single(refusals), StringComparison.Ordinal);
    }

    [Fact]
    public void LoadOrRebuildLeavesAMatchingCacheAlone()
    {
        using var cache = new TempCache();
        CacheFixture.Build(cache.Store, TestHosts.Stub("First"));
        using var session = GameSessionLoader.LoadOrRebuild(_ => throw new InvalidOperationException("rebuilt a matching cache"), cache.Store);
        Assert.True(session.Host.HasScript("First"));
    }

    [Fact]
    public void LoadOrRebuildRebuildsACacheBuiltForAnotherOpeningQuestSetting()
    {
        using var cache = new TempCache();
        CacheFixture.Build(cache.Store, TestHosts.Stub("First"));
        var refusals = new List<string>();
        void Load(string? setting)
        {
            var load = new GameSessionLoader.LoadOptions { Store = cache.Store, AssetCacheRoot = cache.Dir, ExpectedOpeningQuestSetting = setting };
            using var session = GameSessionLoader.LoadOrRebuild(refusals.Add, new GameSessionLoader.SessionOptions { Load = load });
        }

        Load(null);
        Assert.Empty(refusals);
        Load("0001ABCD");
        Load("0001ABCD");
        Assert.Contains("opening quest setting", Assert.Single(refusals), StringComparison.Ordinal);
        Load("0002ABCD");
        Assert.Equal(2, refusals.Count);
    }

    [Fact]
    public void LoadOrRebuildReportsBothTheRefusalAndTheFailedRebuild()
    {
        using var cache = new TempCache();
        var error = Assert.Throws<InvalidOperationException>(() =>
            GameSessionLoader.LoadOrRebuild(_ => throw new IOException("disk full"), cache.Store));
        Assert.Contains("no script cache", error.Message, StringComparison.Ordinal);
        Assert.Contains("disk full", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACacheLoadedSessionRunsOnTheRadicleHostAndDisposesIt()
    {
        using var cache = new TempCache();
        CacheFixture.Build(cache.Store, TestHosts.Stub("First"));
        using var session = GameSessionLoader.Load(cache.Store);
        Assert.Equal("RadicleScriptHost", session.Host.GetType().Name);
        session.Dispose();
        session.Dispose();
        Assert.Throws<ObjectDisposedException>(() => session.Host.Attach("First"));
    }

}

public sealed class InventoryNativeAdaptersTests : HostFixture
{
    private const string Chest = "000A00:Base.esm";
    private const string Crate = "000A01:Base.esm";
    private const string Caps = "00000F:Base.esm";
    private const string Ammo = "000B02:Base.esm";

    private sealed class Inventories : IReferenceInventoryAccess
    {
        public Dictionary<string, Dictionary<string, int>> Held { get; init; } = new();
        public List<string> Log { get; } = new();

        public bool TryAddItem(string refKey, string itemKey, int count)
        {
            Log.Add($"add {refKey} {itemKey} {count}");
            if (!Held.TryGetValue(refKey, out var items)) return false;
            items[itemKey] = items.GetValueOrDefault(itemKey) + count;
            return true;
        }

        public int Count(string refKey, string? itemKey) =>
            !Held.TryGetValue(refKey, out var items) ? 0 : itemKey is null ? items.Values.Sum() : items.GetValueOrDefault(itemKey);

        IReadOnlyList<(string Item, int Count)> IReferenceInventoryAccess.Held(string refKey) =>
            Held.TryGetValue(refKey, out var items) ? items.Select(pair => (pair.Key, pair.Value)).ToArray() : Array.Empty<(string, int)>();

        public int MoveItems(string refKey, string? toRefKey, string? itemKey, int count)
        {
            Log.Add($"move {refKey} -> {toRefKey ?? "none"} {itemKey ?? "all"} {count}");
            if (!Held.TryGetValue(refKey, out var source) || (toRefKey is not null && !Held.ContainsKey(toRefKey))) return 0;
            var moved = 0;
            foreach (var (item, held) in source.ToArray().Where(pair => itemKey is null || pair.Key == itemKey))
            {
                var take = itemKey is null ? held : Math.Min(count, held);
                moved += take;
                if (toRefKey is not null) Held[toRefKey][item] = Held[toRefKey].GetValueOrDefault(item) + take;
                if (take == held) source.Remove(item);
                else source[item] = held - take;
            }
            return moved;
        }
    }

    private static PapyrusValue Bare(string key) => PapyrusValue.FromObject(new EngineObjectReference(key));

    private static PapyrusValue Unreadable => PapyrusValue.FromObject(new EngineObjectReference("no-colon"));

    private IScriptHost Host(HostKind kind, EvidenceGate gate, PapyrusValue receiver, PapyrusValue item, PapyrusValue other, string body, List<long> reported)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", null,
                "Function AddItem(Form akItemToAdd, int aiCount = 1, bool abSilent = false) native",
                "int Function GetItemCount(Form akItem = None) native",
                "Function RemoveAllItems(ObjectReference akTransferTo = None, bool abKeepOwnership = false) native",
                "Function RemoveItem(Form akItemToRemove, int aiCount = 1, bool abSilent = false, ObjectReference akOtherContainer = None) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Target() global native",
                "ObjectReference Function Other() global native",
                "Form Function Item() global native",
                "Function Report(int value) global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\nFunction Run()\n  ObjectReference target = Probe.Target()\n  ObjectReference other = Probe.Other()\n  Form item = Probe.Item()\n" +
                $"  {body}\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Target"), _ => receiver);
        host.RegisterNative(new NativeId("Probe", "Other"), _ => other);
        host.RegisterNative(new NativeId("Probe", "Item"), _ => item);
        host.RegisterNative(new NativeId("Probe", "Report"), arguments =>
        {
            reported.Add(arguments[0].Integer);
            return PapyrusValue.None;
        });
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private (List<long> Reported, InventoryNativeAdapters Adapters, AdapterReport Report) Play(
        HostKind kind, Inventories access, PapyrusValue receiver, PapyrusValue item, PapyrusValue other, string body)
    {
        var reported = new List<long>();
        var gate = TestHosts.Gate((InventoryNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, receiver, item, other, body, reported);
        var adapters = new InventoryNativeAdapters(host, gate, access);
        var report = adapters.Bind();
        var result = Run(host);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        return (reported, adapters, report);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AddItemThenGetItemCountReadTheSameInventoryWithTheDefaultCountOfOne(HostKind kind)
    {
        var access = new Inventories { Held = { [Chest] = new() { [Caps] = 2 } } };

        var run = Play(kind, access, Bare(Chest), Bare(Ammo), Bare(Crate),
            "target.AddItem(item, 3)\n  target.AddItem(item)\n  Probe.Report(target.GetItemCount(item))\n  Probe.Report(target.GetItemCount())");

        Assert.Equal(4, run.Report.Bound);
        Assert.Equal(new long[] { 4, 6 }, run.Reported.ToArray());
        Assert.Equal(0, run.Adapters.Unapplied);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void RemoveItemTakesAPartialCountAndAnOverCountTakesOnlyWhatIsHeld(HostKind kind)
    {
        var access = new Inventories { Held = { [Chest] = new() { [Ammo] = 5, [Caps] = 9 } } };

        var run = Play(kind, access, Bare(Chest), Bare(Ammo), PapyrusValue.None,
            "target.RemoveItem(item, 2)\n  Probe.Report(target.GetItemCount(item))\n  target.RemoveItem(item, 10)\n  Probe.Report(target.GetItemCount(item))\n  Probe.Report(target.GetItemCount())");

        Assert.Equal(new long[] { 3, 0, 9 }, run.Reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void RemoveItemAndRemoveAllItemsMoveIntoTheNamedContainerAndAnUnreadableDestinationMovesNothing(HostKind kind)
    {
        var moved = Play(kind, new Inventories { Held = { [Chest] = new() { [Ammo] = 5, [Caps] = 9 }, [Crate] = new() } }, Bare(Chest), Bare(Ammo), Bare(Crate),
            "target.RemoveItem(item, 2, False, other)\n  Probe.Report(other.GetItemCount(item))\n  target.RemoveAllItems(other)\n  Probe.Report(other.GetItemCount())\n  Probe.Report(target.GetItemCount())");
        var refused = Play(kind, new Inventories { Held = { [Chest] = new() { [Ammo] = 5 } } }, Bare(Chest), Bare(Ammo), Unreadable,
            "target.RemoveItem(item, 2, False, other)\n  target.RemoveAllItems(other)\n  Probe.Report(target.GetItemCount())");

        Assert.Equal(new long[] { 2, 14, 0 }, moved.Reported.ToArray());
        Assert.Equal(new long[] { 5 }, refused.Reported.ToArray());
        Assert.Equal(2, refused.Adapters.Unapplied);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void RemoveAllItemsWithNoDestinationEmptiesTheInventory(HostKind kind)
    {
        var access = new Inventories { Held = { [Chest] = new() { [Ammo] = 5, [Caps] = 9 } } };

        var run = Play(kind, access, Bare(Chest), Bare(Ammo), PapyrusValue.None, "target.RemoveAllItems()\n  Probe.Report(target.GetItemCount())");

        Assert.Equal(new long[] { 0 }, run.Reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnreadableItemFormOrNoneChangesNothingAndCountsZero(HostKind kind)
    {
        var access = new Inventories { Held = { [Chest] = new() { [Ammo] = 5 } } };

        var run = Play(kind, access, Bare(Chest), Unreadable, PapyrusValue.None,
            "target.AddItem(item, 3)\n  target.RemoveItem(item, 1)\n  target.AddItem(None)\n  Probe.Report(target.GetItemCount(item))\n  Probe.Report(target.GetItemCount())");

        Assert.Equal(new long[] { 0, 5 }, run.Reported.ToArray());
        Assert.Empty(access.Log);
        Assert.Equal(3, run.Adapters.Unapplied);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AReceiverWithNoInventoryOrNoReferenceKeyIsLeftAloneAndCountsZero(HostKind kind)
    {
        var access = new Inventories { Held = { [Chest] = new() { [Ammo] = 5 } } };

        var unopened = Play(kind, access, Bare(Crate), Bare(Ammo), PapyrusValue.None,
            "target.AddItem(item, 3)\n  target.RemoveItem(item, 1)\n  Probe.Report(target.GetItemCount(item))");
        var anonymous = Play(kind, access, Unreadable, Bare(Ammo), PapyrusValue.None,
            "target.AddItem(item, 3)\n  Probe.Report(target.GetItemCount(item))");

        Assert.Equal(new long[] { 0 }, unopened.Reported.ToArray());
        Assert.Equal(new long[] { 0 }, anonymous.Reported.ToArray());
        Assert.Equal(5, access.Held[Chest][Ammo]);
        Assert.Equal(2, unopened.Adapters.Unapplied);
        Assert.Equal(1, anonymous.Adapters.Unapplied);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnprovenGateStillBindsAndTheRecordedRegistryApproximatesIt(HostKind kind)
    {
        var unproven = TestHosts.Gate((InventoryNativeAdapters.SystemKey, "UNPROVEN"));
        var report = new InventoryNativeAdapters(Host(kind, unproven, Bare(Chest), Bare(Ammo), PapyrusValue.None, "", []), unproven, new Inventories()).Bind();
        Assert.Equal(4, report.Bound);

        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var registry = EvidenceRegistry.Load(Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json"))));
        Assert.Equal(EvidenceStatus.Approximated, registry.StatusFor(InventoryNativeAdapters.SystemKey));
        Assert.True(new EvidenceGate(registry).Gate(InventoryNativeAdapters.SystemKey).Allowed);
    }
}

public sealed class LatentNativeTests : HostFixture
{
    private static readonly NativeId Answer = new("External", "Answer");
    private static readonly NativeId MethodAnswer = new("Mailbox", "Answer");
    private static readonly NativeId Observe = new("External", "Observe");

    private static readonly ScriptSpec ExternalSpec = new("External",
        "Scriptname External\n" +
        "Int Function Answer() global native\n" +
        "Function Observe(Int value) global native\n" +
        "Mailbox Function Target() global native\n");

    private static readonly ScriptSpec MailboxSpec = new("Mailbox",
        "Scriptname Mailbox\n" +
        "Int Function Answer() native\n");

    private static ScriptSpec CallerSpec(bool method) => new("Caller",
        "Scriptname Caller\n" +
        "Function Run()\n" +
        (method ? "  Mailbox target = External.Target()\n  Int got = target.Answer()\n" : "  Int got = External.Answer()\n") +
        "  External.Observe(got)\n" +
        "EndFunction\n" +
        "Function Quick()\n" +
        "EndFunction\n" +
        "Function OnQuick()\n" +
        "  External.Observe(99)\n" +
        "EndFunction\n");

    private static readonly ScriptSpec NestedSpec = new("Nested",
        "Scriptname Nested\n" +
        "Function Run()\n" +
        "  Int got = Inner()\n" +
        "  External.Observe(got)\n" +
        "EndFunction\n" +
        "Int Function Inner()\n" +
        "  Int got = External.Answer()\n" +
        "  Return got\n" +
        "EndFunction\n");

    private static EvidenceGate Gate(bool allowWait = true) => allowWait
        ? TestHosts.Gate((PapyrusEventBridge.KeyPrefix + "OnQuick", "ENGINE_POLICY"))
        : TestHosts.GateDenying(NativeWait.Key, PapyrusEventBridge.KeyPrefix + "OnQuick");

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
            foreach (var first in new[] { false, true })
            {
                yield return new object[] { host[0], first, false };
                yield return new object[] { host[0], first, true };
            }
        }
    }

    private IScriptHost Host(HostKind kind, out List<PapyrusValue> observed, Func<long>? token = null,
        bool allowWait = true, bool method = false)
    {
        var host = Track(TestHosts.Create(kind, Gate(allowWait), ExternalSpec, MailboxSpec, CallerSpec(method), NestedSpec));
        host.RegisterNative(method ? MethodAnswer : Answer, _ => throw new NativeWait(token?.Invoke() ?? 1),
            method ? NativeTargetKind.EngineObject : NativeTargetKind.Static);
        host.RegisterNative(new NativeId("External", "Target"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("mailbox")));
        var values = new List<PapyrusValue>();
        host.RegisterNative(Observe, args => { values.Add(args[0]); return PapyrusValue.None; });
        observed = values;
        return host;
    }

    private static ScriptInstance Attach(IScriptHost host, string script = "Caller")
    {
        var instance = host.Attach(script);
        Assert.True(host.Initialize(instance).Completed);
        return instance;
    }

    [Theory]
    [MemberData(nameof(HostAndBool))]
    public void ADirectEventWaitsAndResumesPastTheNativeCall(HostKind kind, bool method)
    {
        var host = Host(kind, out var observed, method: method);
        var result = host.RunEvent(Attach(host), "Run");
        Assert.Equal(VmStopReason.Waiting, result.Reason);
        Assert.Empty(observed);
        Assert.Equal(1, host.WaitingCount);
        Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(7)));
        host.RunStep(32);
        Assert.Equal(PapyrusValue.FromInt(7), Assert.Single(observed));
        Assert.Equal(0, host.WaitingCount);
        Assert.False(host.CompleteLatent(1, PapyrusValue.FromInt(9)));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void WaitingSurvivesMoreThanEightStepsWithoutSpendingOrParking(HostKind kind)
    {
        var host = Host(kind, out var observed);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(Attach(host), "Run").Reason);
        for (var index = 0; index < 12; index++)
        {
            Assert.Equal(0, host.RunStep(16));
            Assert.Equal(1, host.WaitingCount);
        }
        Assert.Equal((0, 0, 1, 0), TestHosts.Counters(host));
        Assert.Empty(observed);
        Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(42)));
        Assert.Equal(1, host.RunStep(16));
        Assert.Equal(PapyrusValue.FromInt(42), Assert.Single(observed));
        Assert.Equal(0, host.WaitingCount);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void UnknownAndDuplicateCompletionsAreRefusedAndCounted(HostKind kind)
    {
        var host = Host(kind, out var observed);
        host.RunEvent(Attach(host), "Run");
        Assert.False(host.CompleteLatent(99, PapyrusValue.None));
        Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(3)));
        Assert.False(host.CompleteLatent(1, PapyrusValue.FromInt(4)));
        host.RunStep(32);
        Assert.False(host.CompleteLatent(1, PapyrusValue.None));
        Assert.Equal(3, TestHosts.Counters(host).RefusedCompletions);
        Assert.Equal(PapyrusValue.FromInt(3), Assert.Single(observed));
    }

    [Theory]
    [MemberData(nameof(HostAndBool))]
    public void ADetachedCompletionIsHeldUntilTheSameInstanceReattaches(HostKind kind, bool completeBeforeDetach)
    {
        var host = Host(kind, out var observed);
        var session = new CellScriptSession(host);
        var instance = session.Bind("cell", "reference", "Caller");
        Assert.True(host.Initialize(instance).Completed);
        Assert.Equal(VmStopReason.Waiting, session.Activate("reference", "Run").Result!.Reason);
        if (completeBeforeDetach) Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(5)));
        Assert.Same(instance, Assert.Single(session.DetachCell("cell")));
        if (!completeBeforeDetach) Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(5)));
        Assert.False(host.CompleteLatent(1, PapyrusValue.None));
        Assert.Equal(1, session.Tick(32));
        Assert.Equal(PapyrusValue.FromInt(5), Assert.Single(observed));
        Assert.Same(instance, Assert.Single(session.ReattachCell("cell")));
        session.Tick(32);
        Assert.Equal(PapyrusValue.FromInt(5), Assert.Single(observed));
        Assert.Equal(0, host.WaitingCount);
    }

    [Theory]
    [MemberData(nameof(HostAndTwoBools))]
    public void DirectEventsRefuseDetachedInstancesWithoutLosingLatentAnswers(HostKind kind, bool completeBeforeDetach,
        bool useOverride)
    {
        var host = Host(kind, out var observed);
        if (useOverride)
        {
            host.Overrides = new ScriptOverrideRegistry(host.Gate);
            host.Overrides.Register("Caller", "OnQuick", 0, _ =>
            {
                observed.Add(PapyrusValue.FromInt(99));
                return OverrideResult.Handled(PapyrusValue.None);
            });
        }
        var session = new CellScriptSession(host);
        var instance = session.Bind("cell", "reference", "Caller");
        Assert.True(host.Initialize(instance).Completed);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Run").Reason);
        if (completeBeforeDetach) Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(5)));
        session.DetachCell("cell");

        foreach (var function in new[] { "OnQuick", "Run" })
        {
            var result = host.RunEvent(instance, function);
            Assert.Equal(VmStopReason.ModelError, result.Reason);
            Assert.Contains("detached", result.Message!);
            Assert.Equal(0, result.Instructions);
        }
        Assert.Equal(2, TestHosts.RefusedEvents(host));
        Assert.Equal(0, host.Overrides?.HandledCount ?? 0);
        if (!completeBeforeDetach) Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(5)));
        Assert.Equal(1, session.Tick(32));
        Assert.Equal(0, host.WaitingCount);
        Assert.Equal((0, 0, 1, 0), TestHosts.Counters(host));

        Assert.Same(instance, Assert.Single(session.ReattachCell("cell")));
        Assert.Equal(PapyrusValue.FromInt(5), Assert.Single(observed));
        Assert.Equal(0, host.WaitingCount);
        Assert.True(host.RunEvent(instance, "OnQuick").Completed);
        Assert.Equal(new[] { PapyrusValue.FromInt(5), PapyrusValue.FromInt(99) }, observed);
        Assert.Equal(2, TestHosts.RefusedEvents(host));
    }

    [Theory]
    [MemberData(nameof(HostAndTwoBools))]
    public void BridgeSkipsDetachedRecipientsAndRetainsTheirLatentAnswers(HostKind kind, bool completeBeforeDetach,
        bool broadcast)
    {
        var host = Host(kind, out var observed);
        var session = new CellScriptSession(host);
        var detached = session.Bind("cell", "reference", "Caller");
        Assert.True(host.Initialize(detached).Completed);
        var active = Attach(host);
        var owner = PapyrusOwnerId.ForPlacedReference("Base", "a");
        var other = PapyrusOwnerId.ForPlacedReference("Base", "b");
        var bridge = new PapyrusEventBridge(host, host.Gate);
        bridge.Register(owner, detached);
        bridge.Register(other, active);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(detached, "Run").Reason);
        if (completeBeforeDetach) Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(5)));
        session.DetachCell("cell");

        var batch = bridge.Send(new EngineEvent("OnQuick", Array.Empty<PapyrusValue>(), broadcast ? null : owner));

        Assert.Equal(EventDelivery.SkippedParked, batch.Outcomes[0].Result);
        Assert.Equal(1, batch.SkippedParked);
        Assert.Equal(broadcast ? 1 : 0, batch.Delivered);
        Assert.Equal(0, batch.Refused);
        Assert.Equal(0, batch.Pending);
        Assert.Equal(0, TestHosts.RefusedEvents(host));
        Assert.Equal(broadcast ? new[] { PapyrusValue.FromInt(99) } : Array.Empty<PapyrusValue>(), observed);
        if (broadcast) Assert.Equal(EventDelivery.Delivered, batch.Outcomes[1].Result);
        if (!completeBeforeDetach) Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(5)));
        session.Tick(32);
        Assert.Equal(0, host.WaitingCount);
        var counters = TestHosts.Counters(host);
        Assert.Equal((0, 1, 0), (counters.Parked, counters.WaitingEvents, counters.RefusedCompletions));

        Assert.Same(detached, Assert.Single(session.ReattachCell("cell")));
        Assert.Equal(PapyrusValue.FromInt(5), observed[^1]);
        Assert.Equal(broadcast ? 2 : 1, observed.Count);
        Assert.Equal(0, host.WaitingCount);
        Assert.Equal(broadcast ? 1 : 0, bridge.Delivered);
        Assert.Equal(1, bridge.SkippedParked);
        Assert.Equal(0, bridge.Pending);
        Assert.Equal(0, bridge.Refused);
        var attachedBatch = bridge.Send(new EngineEvent("OnQuick", Array.Empty<PapyrusValue>(), owner));
        Assert.Equal(1, attachedBatch.Delivered);
        Assert.Equal(0, attachedBatch.SkippedParked);
        Assert.Equal(broadcast ? 2 : 1, bridge.Delivered);
        Assert.Equal(1, bridge.SkippedParked);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void WaitingDoesNotStarveReadyEvents(HostKind kind)
    {
        var host = Host(kind, out var observed);
        var instance = Attach(host);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Run").Reason);
        var quick = host.RunEvent(instance, "Quick");
        Assert.True(quick.Completed, TestHosts.Describe(host, quick));
        Assert.Equal(1, host.WaitingCount);
        Assert.Empty(observed);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AReusedTokenCannotAcquireASecondWaitingEvent(HostKind kind)
    {
        var host = Host(kind, out var observed);
        var instance = Attach(host);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Run").Reason);
        Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(1)));
        host.RunStep(32);
        var reused = host.RunEvent(instance, "Run");
        Assert.Equal(VmStopReason.ModelError, reused.Reason);
        Assert.Equal(0, host.WaitingCount);
        Assert.Single(observed);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void CompletionTargetsOnlyItsOwnWaitingFrame(HostKind kind)
    {
        long next = 0;
        var host = Host(kind, out var observed, () => ++next);
        host.RunEvent(Attach(host), "Run");
        host.RunEvent(Attach(host), "Run");
        Assert.Equal(2, host.WaitingCount);
        Assert.True(host.CompleteLatent(2, PapyrusValue.FromInt(22)));
        host.RunStep(32);
        Assert.Equal(PapyrusValue.FromInt(22), Assert.Single(observed));
        Assert.Equal(1, host.WaitingCount);
        Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(11)));
        host.RunStep(32);
        Assert.Equal(new[] { PapyrusValue.FromInt(22), PapyrusValue.FromInt(11) }, observed);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AWaitInsideAScriptCallRetainsTheCallerAndReturnDestination(HostKind kind)
    {
        var host = Host(kind, out var observed);
        var instance = Attach(host, "Nested");
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Run").Reason);
        Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(8)));
        host.RunStep(32);
        Assert.Equal(PapyrusValue.FromInt(8), Assert.Single(observed));
    }

    private static readonly ScriptSpec Starter = new("Starter",
        "Scriptname Starter\n" +
        "Int Property Seen Auto\n" +
        "Int Property After Auto\n" +
        "Event OnInit()\n" +
        "  Int got = External.Answer()\n" +
        "  Seen = got\n" +
        "  External.Observe(got)\n" +
        "EndEvent\n" +
        "Function Poke()\n" +
        "  After = 7\n" +
        "EndFunction\n");

    private RadicleScriptHost StarterHost(out List<PapyrusValue> observed)
    {
        var seen = new List<PapyrusValue>();
        observed = seen;
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, Gate(), ExternalSpec, MailboxSpec, Starter));
        host.RegisterNative(Answer, _ => throw new NativeWait(5), NativeTargetKind.Static);
        host.RegisterNative(Observe, arguments => { seen.Add(arguments[0]); return PapyrusValue.None; }, NativeTargetKind.Static);
        return host;
    }

    [Fact]
    public void AWaitBegunInOnInitResumesAndTheScriptIsNotReadyUntilItEnds()
    {
        var host = StarterHost(out var observed);
        var instance = host.Attach("Starter");

        var init = host.Initialize(instance);

        Assert.Equal(VmStopReason.Waiting, init.Reason);
        Assert.Equal(ScriptLifecycle.Initializing, instance.Lifecycle);
        Assert.Equal(1, host.WaitingCount);
        Assert.True(host.CompleteLatent(5, PapyrusValue.FromInt(9)));
        host.RunStep(64);

        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
        Assert.Equal(PapyrusValue.FromInt(9), Assert.Single(observed));
        Assert.True(host.TryReadScalarProperty(instance, "Seen", out var seen));
        Assert.Equal(9, Convert.ToInt32(seen));
        Assert.False(host.CompleteLatent(5, PapyrusValue.FromInt(1)));
    }

    [Fact]
    public void AnEventDuringAPendingOnInitIsHeldAndDeliveredOnceReady()
    {
        var host = StarterHost(out _);
        var instance = host.Attach("Starter");
        Assert.Equal(VmStopReason.Waiting, host.Initialize(instance).Reason);

        var held = host.RunEvent(instance, "Poke");

        Assert.Equal(VmStopReason.Waiting, held.Reason);
        Assert.Contains("held until", held.Message, StringComparison.Ordinal);
        Assert.False(host.TryReadScalarProperty(instance, "After", out var before) && Convert.ToInt32(before) == 7);
        Assert.True(host.CompleteLatent(5, PapyrusValue.FromInt(1)));
        host.RunStep(64);
        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
        Assert.True(host.TryReadScalarProperty(instance, "After", out var after));
        Assert.Equal(7, Convert.ToInt32(after));
    }

    [Fact]
    public void AnOnInitThatFailsAfterItsWaitSurfacesTheFailureAndRefusesHeldEvents()
    {
        var host = StarterHost(out _);
        host.RegisterNative(Observe, _ => throw new InvalidOperationException("observer refused"), NativeTargetKind.Static);
        var instance = host.Attach("Starter");
        Assert.Equal(VmStopReason.Waiting, host.Initialize(instance).Reason);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Poke").Reason);

        Assert.True(host.CompleteLatent(5, PapyrusValue.FromInt(1)));
        host.RunStep(64);

        Assert.Equal(ScriptLifecycle.Failed, instance.Lifecycle);
        Assert.True(instance.Failure!.Contains("observer refused", StringComparison.Ordinal), instance.Failure);
        Assert.Equal(1, host.RefusedEvents);
        Assert.False(host.RunEvent(instance, "Poke").Completed);
    }

    [Fact]
    public void AFullHeldQueueRefusesTheNextEventByName()
    {
        var host = StarterHost(out _);
        var instance = host.Attach("Starter");
        Assert.Equal(VmStopReason.Waiting, host.Initialize(instance).Reason);
        for (var i = 0; i < RadicleScriptHost.MaxHeldEvents; ++i) Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Poke").Reason);

        var refused = host.RunEvent(instance, "Poke");

        Assert.False(refused.Completed);
        Assert.Contains("already held", refused.Message, StringComparison.Ordinal);
    }

}

[Trait("Category", "RealData")]
public sealed class MovementTypeRealDataTests
{
    private static readonly string[] SlotRecords =
    {
        "NPC_Default_MT", "NPC_Sneaking", "NPC_Swimming_MT", "NPC_Sighted_MT", "PowerArmor_Player_Default_MT",
    };

    private static readonly string[] Directions = { "Forward", "Back", "Left", "Right" };

    private static readonly string[] Gaits = { "Walk", "Run", "Sprint" };

    [RealDataFact]
    public void EveryPlayerMovementSlotRecordIsReadableFromTheMaster()
    {
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });
        WriteMeasurements(environment);

        foreach (var editorId in SlotRecords)
        {
            var record = environment.FindEditorId(editorId, "MOVT");
            Assert.True(record is not null, $"{editorId} is not a MOVT record in Fallout4.esm");
            foreach (var direction in Directions)
                foreach (var gait in Gaits)
                    Assert.True(Speed(environment, record!.Value, direction, gait) is { } value && float.IsFinite(value) && value >= 0f, $"{editorId} {direction}{gait} is not a finite non-negative float");
        }
    }

    [RealDataFact]
    public void TheDefaultNpcRecordHoldsTheVanillaForwardSpeeds()
    {
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });
        var record = environment.FindEditorId("NPC_Default_MT", "MOVT") ?? throw new InvalidOperationException("NPC_Default_MT is not a MOVT record in Fallout4.esm");

        Assert.Equal(80.10f, Speed(environment, record, "Forward", "Walk")!.Value, 0.01f);
        Assert.Equal(370.00f, Speed(environment, record, "Forward", "Run")!.Value, 0.01f);
        Assert.Equal(500.00f, Speed(environment, record, "Forward", "Sprint")!.Value, 0.01f);
    }

    private static readonly (string EditorId, float[] Speeds)[] HardCodedTable =
    {
        ("NPC_Default_MT", new[] { 80.1f, 370f, 500f, 71.93f, 260f, 0f, 80.09f, 370f, 0f, 79.75f, 370f, 0f }),
        ("NPC_Sneaking", new[] { 90f, 205f, 388.5f, 90f, 205f, 0f, 90f, 205f, 0f, 90f, 205f, 0f }),
        ("NPC_Swimming_MT", new[] { 80.1f, 370f, 500f, 71.93f, 205.25f, 0f, 80.09f, 370f, 0f, 79.75f, 370f, 0f }),
        ("NPC_Sighted_MT", new[] { 100.76f, 200f, 350f, 100.76f, 200f, 0f, 100.76f, 200f, 0f, 100.76f, 200f, 0f }),
        ("PowerArmor_Player_Default_MT", new[] { 112.48f, 311.66f, 497.06f, 112.48f, 311.66f, 0f, 112.48f, 311.66f, 0f, 112.48f, 311.66f, 0f }),
    };

    [RealDataFact]
    public void EveryHardCodedMovementSpeedMatchesTheMaster()
    {
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });

        foreach (var (editorId, speeds) in HardCodedTable)
        {
            var record = environment.FindEditorId(editorId, "MOVT") ?? throw new InvalidOperationException(editorId + " is not a MOVT record in Fallout4.esm");
            var index = 0;
            foreach (var direction in Directions)
                foreach (var gait in Gaits)
                {
                    var expected = speeds[index++];
                    if (expected > 0f)
                        Assert.Equal(expected, Speed(environment, record, direction, gait) ?? float.NaN, 0.01f);
                }
        }
    }

    private static float? Speed(RadicleEnvironment environment, Record record, string direction, string gait) =>
        float.TryParse(environment.GetField(record, "MOVT\\" + direction + gait), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static void WriteMeasurements(RadicleEnvironment environment)
    {
        var output = Environment.GetEnvironmentVariable("MOVT_MEASUREMENTS_OUT");
        if (string.IsNullOrEmpty(output)) output = Path.Combine(AppContext.BaseDirectory, "movt-measurements.txt");
        var report = new StringBuilder();
        foreach (var record in environment.LiveWinnersOf("MOVT").OrderBy(r => environment.Info(r).EditorId, StringComparer.Ordinal))
        {
            report.Append(environment.Info(record).EditorId);
            foreach (var direction in Directions)
                foreach (var gait in Gaits)
                    report.Append(' ').Append(direction).Append(gait).Append('=').Append(environment.GetField(record, "MOVT\\" + direction + gait) ?? "unreadable");
            report.AppendLine();
        }
        if (Path.GetDirectoryName(output) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        File.WriteAllText(output, report.ToString());
    }
}

[Trait("Category", "RealData")]
public sealed class Mq101ProofRealTests
{
    private const int PumpRounds = 64;

    [RealDataFact]
    public void Mq101StartsOnTheRadicleHostWithItsRealScripts()
    {
        var report = new StringBuilder();
        var output = Environment.GetEnvironmentVariable("MQ101_PROOF_OUT");
        if (string.IsNullOrEmpty(output)) output = Path.Combine(AppContext.BaseDirectory, "mq101-proof.txt");
        try
        {
            RunProof(report);
        }
        catch (Exception failure)
        {
            report.AppendLine($"failed before the report was complete: {failure.GetType().Name}: {failure.Message}");
            throw;
        }
        finally
        {
            File.WriteAllText(output, report.ToString());
        }
    }

    private static void RunProof(StringBuilder report)
    {
        var data = RegistryCorpusRealTests.DataDirectory!;
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(data, "Fallout4.esm") });
        var record = environment.FindEditorId("MQ101", "QUST") ?? throw new InvalidOperationException("MQ101 is not in Fallout4.esm");
        var key = environment.Info(record).FormKey.ToString();
        var input = RadicleQuestStartup.Build(environment, new HashSet<string> { key }).SingleOrDefault(row => row.Quest == key)
            ?? throw new InvalidOperationException($"MQ101 ({key}) has no quest startup row");
        input = input with { StartGameEnabled = true };

        var archives = Fo4Data.Archives(data);
        using var scripts = OpenedScriptSet.Open(new[] { data }, archives);
        using var cache = new TempCache();
        ScriptCacheBuilder.Build(scripts, data, cache.Store, new[] { input });
        using var session = GameSessionLoader.Load(cache.Store);
        var questKey = environment.Info(record).FormKey;
        session.QuestStages.LogEntrySelector = (quest, stage) => quest == key ? QuestLogEntries.Passing(RecordEnvironmentAdapter.Of(environment), questKey, stage, global => GlobalValue(environment, global)) : null;
        session.BindQuestNatives(session.QuestStartup.Select(row => row.Quest));
        var globals = new Dictionary<string, double>();
        new FormLookupNativeAdapters(session.Host, session.Gate, form => Resolve(environment, form),
            form => globals.TryGetValue(form, out var set) ? set : Parse(form) is { } global ? GlobalValue(environment, global) : null,
            (form, value) => globals[form] = value).Bind();
        var moves = new List<string>();
        var chargen = new ChargenNativeAdapters(session.Host, session.Gate, (mover, target, _) => { moves.Add($"{mover} -> {target}"); return true; }, _ => { });
        chargen.Bind();
        var result = session.StartNewGame();
        for (var pump = 0; pump < PumpRounds; pump++)
        {
            session.RunQueuedFragments();
            session.Host.RunStep(PapyrusHostDefaults.StepBudget);
            chargen.Tick(1.0);
        }
        var instances = session.Quests.InstancesFor(key).ToList();

        report.AppendLine($"MQ101 proof, Fallout4.esm, quest {key}");
        report.AppendLine($"start game enabled: {input.StartGameEnabled}; fragments: {input.Fragments}; aliases: {input.Aliases}; stages: {input.Stages?.Count ?? 0}");
        report.AppendLine($"scripts on the row ({input.Scripts.Count}): {string.Join(", ", input.Scripts)}");
        report.AppendLine($"unsupported: {string.Join("; ", input.Unsupported ?? Array.Empty<string>())}");
        report.AppendLine($"startup: applied {result.Applied}, started {result.Started}, attached scripts {result.AttachedScripts}");
        foreach (var reason in result.Reasons) report.AppendLine($"reason: {reason}");
        report.AppendLine($"quest state: {session.QuestStages.StateOf(key)}; stage: {session.QuestStages.StageOf(key)}");
        foreach (var instance in instances)
            report.AppendLine($"instance: {instance.ScriptName}, {instance.Lifecycle}, failure {instance.Failure ?? "none"}, {instance.Properties.Count} properties");
        report.AppendLine($"failed initializations: {session.FailedInitializations}; fragments run: {session.FragmentsRun}; fragments refused: {session.FragmentsRefused}");
        foreach (var ran in session.FragmentRuns) report.AppendLine($"ran: stage {ran.Stage} {ran.Function}");
        foreach (var failure in session.FragmentFailures) report.AppendLine($"refused: stage {failure.Stage} {failure.Function}: {failure.Reason}");
        report.AppendLine($"in chargen: {chargen.InCharGen}; pending waits: {chargen.PendingWaits}; moves: {string.Join("; ", moves)}");

        Assert.True(result.Applied, string.Join("; ", result.Reasons));
        Assert.NotEmpty(instances);
        Assert.All(instances, instance => Assert.True(instance.Failure is null, $"{instance.ScriptName}: {instance.Failure}"));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(key));
        Assert.Equal(new[] { "Fragment_Stage_0000_Item_01" },
            session.FragmentRuns.Where(ran => ran.Stage == 0).Select(ran => ran.Function).Concat(session.FragmentFailures.Where(failure => failure.Stage == 0).Select(failure => failure.Function)));
        Assert.True(chargen.InCharGen);
    }

    internal static Radicle.Interop.FormKey? Parse(string form)
    {
        var split = form.Split(':', 2);
        return split.Length == 2 && uint.TryParse(split[0], System.Globalization.NumberStyles.HexNumber, null, out var id) ? new Radicle.Interop.FormKey(split[1], id) : null;
    }

    internal static (string Key, string? Signature)? Resolve(RadicleEnvironment environment, string form) =>
        Parse(form) is { } key && environment.Winner(key) is { } found ? (form, environment.Info(found).Signature) : null;

    internal static double? GlobalValue(RadicleEnvironment environment, Radicle.Interop.FormKey global) =>
        environment.Winner(global) is { } found && environment.Info(found).Signature == "GLOB" ? environment.GlobalValue(found, constantOnly: false).Value : null;
}

public sealed class ActivationEndToEndTests : HostFixture
{
    private static readonly PapyrusOwnerId Door = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Door:Probe.esp");
    private static readonly PapyrusOwnerId Activator = PapyrusOwnerId.ForPlacedReference("Actor:Probe.esp", "Player:Probe.esp");
    private static readonly IReadOnlySet<string> NoGroups = new HashSet<string>();
    private const string Metadata = "[{\"name\":\"DoorProbe\",\"properties\":[]}]";

    private static readonly string[] Keys =
    {
        "vm.session.cell_lifecycle",
        "vm.session.activation_routing",
        "vmad.reference_compiled_attachments",
        "vmad.reference_source",
        "owner.engine_identity",
        "event.OnActivate",
        ActivationNativeAdapters.SystemKey,
    };

    private sealed class Wiring
    {
        public Interaction.ActivationBlocks Blocks { get; } = new();

        public List<string> Order { get; } = new();

        public Interaction.ActivationDispatcher Dispatcher { get; set; } = null!;
    }

    private Wiring Wire(HostKind kind, string body)
    {
        var gate = TestHosts.Gate(Keys.Select(key => (key, "ENGINE_POLICY")).ToArray());
        var host = Track(TestHosts.Create(kind, gate,
            new ScriptSpec("Form", "Scriptname Form\n"),
            new ScriptSpec("ObjectReference",
                "Scriptname ObjectReference\n" +
                "Function BlockActivation(bool abBlocked = true, bool abHideActivateText = false) native\n" +
                "bool Function IsActivationBlocked() native\n"),
            new ScriptSpec("DoorProbe",
                "Scriptname DoorProbe extends ObjectReference\n" +
                "Function OnActivate(ObjectReference akActionRef)\n" +
                $"  {body}\n" +
                "EndFunction\n")));
        var session = new GameSession(host, gate);
        var wiring = new Wiring();
        Assert.Equal(2, new ActivationNativeAdapters(session.Host, gate, wiring.Blocks.Set, wiring.Blocks.IsBlocked).Bind().Bound);
        Assert.Null(session.AttachReference("Cell", Door, Metadata).Refusal);

        var dispatcher = new Interaction.ActivationDispatcher(
            _ =>
            {
                wiring.Order.Add("script");
                return session.Activate(Door, Activator).Delivered > 0;
            },
            wiring.Blocks.IsBlocked);
        dispatcher.Register(new Interaction.DelegateActivationHandler(
            _ => true,
            _ =>
            {
                wiring.Order.Add("handler");
                return new Interaction.ActivationResult(Interaction.ActivationStatus.Handled);
            }));
        wiring.Dispatcher = dispatcher;
        return wiring;
    }

    private static Interaction.ActivationTarget DoorTarget() =>
        new(Door.Discriminator, "Base:Probe.esp", "Door", NoGroups);

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnOnActivateScriptThatBlocksStopsTheDefaultHandlerButRunsFirst(HostKind kind)
    {
        var wiring = Wire(kind, "BlockActivation(True, True)");

        var result = wiring.Dispatcher.Dispatch(DoorTarget());

        Assert.Equal(Interaction.ActivationStatus.Blocked, result.Status);
        Assert.Equal(new[] { "script" }, wiring.Order.ToArray());
        Assert.Equal(1, wiring.Dispatcher.ScriptEventsDelivered);
        Assert.True(wiring.Blocks.IsBlocked(Door.Discriminator));
        Assert.True(wiring.Blocks.HidesText(Door.Discriminator));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void BlockingWithoutHidingTheTextLeavesThePromptVisible(HostKind kind)
    {
        var wiring = Wire(kind, "BlockActivation()");

        var result = wiring.Dispatcher.Dispatch(DoorTarget());

        Assert.Equal(Interaction.ActivationStatus.Blocked, result.Status);
        Assert.True(wiring.Blocks.IsBlocked(Door.Discriminator));
        Assert.False(wiring.Blocks.HidesText(Door.Discriminator));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnOnActivateScriptThatDoesNotBlockRunsBeforeTheFirstHandler(HostKind kind)
    {
        var wiring = Wire(kind, "Int unused = 0");

        var result = wiring.Dispatcher.Dispatch(DoorTarget());

        Assert.Equal(Interaction.ActivationStatus.Handled, result.Status);
        Assert.Equal(new[] { "script", "handler" }, wiring.Order.ToArray());
        Assert.Equal(1, wiring.Dispatcher.ScriptEventsDelivered);
        Assert.False(wiring.Blocks.IsBlocked(Door.Discriminator));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheBlockIsReadAfterTheScriptEventSoTheScriptCanLiftAnEarlierBlock(HostKind kind)
    {
        var wiring = Wire(kind, "BlockActivation(False)");
        wiring.Blocks.Set(Door.Discriminator, true, false);

        var result = wiring.Dispatcher.Dispatch(DoorTarget());

        Assert.Equal(Interaction.ActivationStatus.Handled, result.Status);
        Assert.Equal(new[] { "script", "handler" }, wiring.Order.ToArray());
        Assert.False(wiring.Blocks.IsBlocked(Door.Discriminator));
    }
}

public sealed class ActivationNativeAdaptersTests : HostFixture
{
    private sealed class Blocks : IActivationNativeHost
    {
        public void SetBlocked(string reference, bool blocked, bool defaultProcessingOnly) => Set(reference, blocked, defaultProcessingOnly);
        public bool CanResolveAlias => false;
        public string? ResolveAlias(string quest, int aliasId) => null;
        private readonly Dictionary<string, bool> _hide = new();

        public void Set(string key, bool blocked, bool hide)
        {
            if (blocked) _hide[key] = hide;
            else _hide.Remove(key);
        }

        public bool IsBlocked(string key) => _hide.ContainsKey(key);

        public bool HidesText(string key) => _hide.TryGetValue(key, out var hide) && hide;
    }

    private static readonly PapyrusOwnerId Door = PapyrusOwnerId.ForPlacedReference("000800:Base.esp", "000A00");

    private static PapyrusValue Ref(PapyrusOwnerId owner) => PapyrusValue.FromObject(new EngineObjectReference(owner));

    private IScriptHost Host(HostKind kind, EvidenceGate gate, PapyrusValue receiver, string body)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null,
                "Function BlockActivation(bool abBlocked = true, bool abHideActivateText = false) native\n" +
                "bool Function IsActivationBlocked() native"),
            TestHosts.Stub("ReceiverSource", null, "ObjectReference Function Target() global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\nBool Function Run()\n  ObjectReference target = ReceiverSource.Target()\n" +
                $"  {body}\n  Return target.IsActivationBlocked()\nEndFunction\n")));
        host.RegisterNative(new NativeId("ReceiverSource", "Target"), _ => receiver);
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void BlockActivationWritesTheSharedStateKeyedByTheReference(HostKind kind)
    {
        var blocks = new Blocks();
        var gate = TestHosts.Gate((ActivationNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Host(kind, gate, Ref(Door), "target.BlockActivation(True, True)");
        var report = new ActivationNativeAdapters(host, gate, blocks).Bind();

        var result = Run(host);

        Assert.Equal(2, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(result.Value.Flag);
        Assert.True(blocks.IsBlocked("000A00"));
        Assert.True(blocks.HidesText("000A00"));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void BlockActivationDefaultsToBlockedAndFalseClearsIt(HostKind kind)
    {
        var blocks = new Blocks();
        var gate = TestHosts.Gate((ActivationNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Host(kind, gate, Ref(Door), "target.BlockActivation()\n  target.BlockActivation(False)");
        new ActivationNativeAdapters(host, gate, blocks.Set, blocks.IsBlocked).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.False(result.Value.Flag);
        Assert.False(blocks.IsBlocked("000A00"));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnprovenGateStillBindsTheNatives(HostKind kind)
    {
        var gate = TestHosts.Gate((ActivationNativeAdapters.SystemKey, "UNPROVEN"));
        var host = Host(kind, gate, Ref(Door), "target.BlockActivation()");

        var report = new ActivationNativeAdapters(host, gate, (_, _, _) => { }, _ => false).Bind();

        Assert.Equal(2, report.Bound);
        Assert.All(report.Natives, outcome => Assert.Equal(AdapterState.Bound, outcome.State));
    }

    [Fact]
    public void TheRecordedRegistryApproximatesTheActivationSystemSoTheGateAllowsAndCountsOneApproximation()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var registry = EvidenceRegistry.Load(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json"))));
        var gate = new EvidenceGate(registry);

        var decision = gate.Gate(ActivationNativeAdapters.SystemKey);

        Assert.Equal(EvidenceStatus.Approximated, registry.StatusFor(ActivationNativeAdapters.SystemKey));
        Assert.Equal(GateOutcome.Approximated, decision.Outcome);
        Assert.True(decision.Allowed);
        Assert.Equal(1, gate.ApproximationCount);
        Assert.Equal(0, gate.StopCount);
    }
}

public class ActorDeathEventsTests : HostFixture
{
    private const string Base = "000800:Npcs.esp";

    private static readonly PapyrusOwnerId Dead = PapyrusOwnerId.ForPlacedReference(Base, "000A00");
    private static readonly PapyrusOwnerId Killer = PapyrusOwnerId.ForPlacedReference(Base, "000B00");

    private static EvidenceGate Gate(string dying = "APPROXIMATED", string death = "APPROXIMATED") => TestHosts.Gate(
        (ActorEventFamilies.DirectKey, "ENGINE_POLICY"),
        (PapyrusEventBridge.KeyPrefix + ActorDeathEvents.Dying, dying),
        (PapyrusEventBridge.KeyPrefix + ActorDeathEvents.Death, death));

    private (ActorDeathEvents Deaths, List<string> Seen) Setup(HostKind kind, EvidenceGate gate)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Actor"),
            new ScriptSpec("DeathScript",
                "Scriptname DeathScript extends Actor\n" +
                "Function Report(String tag, Actor killer) global native\n" +
                "Event OnDying(Actor akKiller)\n  Report(\"dying\", akKiller)\nEndEvent\n" +
                "Event OnDeath(Actor akKiller)\n  Report(\"death\", akKiller)\nEndEvent\n")));
        var seen = new List<string>();
        host.RegisterNative(new NativeId("DeathScript", "Report"), arguments =>
        {
            seen.Add($"{arguments[0]}:{(arguments[1].Reference is EngineObjectReference reference ? reference.Identity : "None")}");
            return PapyrusValue.None;
        });
        var bridge = new PapyrusEventBridge(host, gate);
        var instance = host.Attach("DeathScript");
        host.Initialize(instance);
        bridge.Register(Dead, instance);
        return (new ActorDeathEvents(new ActorEventFamilies(bridge, new ScriptRegistrationRegistry(), gate)), seen);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DyingThenDeathAreDeliveredToTheOwnerWithTheKiller(HostKind kind)
    {
        var (deaths, seen) = Setup(kind, Gate());

        var reports = deaths.Died(Dead, Killer);

        Assert.All(reports, report => Assert.Equal(1, report.Delivered));
        Assert.Equal(new[] { $"dying:{Killer.Key}", $"death:{Killer.Key}" }, seen);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANullKillerIsPassedAsNone(HostKind kind)
    {
        var (deaths, seen) = Setup(kind, Gate());

        deaths.Died(Dead, null);

        Assert.Equal(new[] { "dying:None", "death:None" }, seen);
    }
}

public class ActorCombatStateEventsTests : HostFixture
{
    private const string Base = "000800:Npcs.esp";

    private static readonly PapyrusOwnerId Fighter = PapyrusOwnerId.ForPlacedReference(Base, "000A00");
    private static readonly PapyrusOwnerId Foe = PapyrusOwnerId.ForPlacedReference(Base, "000B00");

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheFightersScriptReceivesTheTargetAndTheNewState(HostKind kind)
    {
        var gate = TestHosts.Gate((ActorEventFamilies.DirectKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Actor"),
            new ScriptSpec("CombatScript",
                "Scriptname CombatScript extends Actor\n" +
                "Function Report(Actor akTarget, Int aiValue) global native\n" +
                "Event OnCombatStateChanged(Actor akTarget, Int aeCombatState)\n  Report(akTarget, aeCombatState)\nEndEvent\n")));
        var seen = new List<string>();
        host.RegisterNative(new NativeId("CombatScript", "Report"), arguments =>
        {
            seen.Add($"{(arguments[0].Reference is EngineObjectReference reference ? reference.Identity : "None")}:{arguments[1]}");
            return PapyrusValue.None;
        });
        var bridge = new PapyrusEventBridge(host, gate);
        var instance = host.Attach("CombatScript");
        host.Initialize(instance);
        bridge.Register(Fighter, instance);
        var events = new ActorCombatStateEvents(new ActorEventFamilies(bridge, new ScriptRegistrationRegistry(), gate));

        Assert.Equal(1, events.Send(Fighter, Foe, 1).Delivered);
        Assert.Equal(1, events.Send(Fighter, null, 0).Delivered);
        Assert.Equal(1, events.Relay(Fighter, "foe", 2, key => key == "foe" ? Foe : null)?.Delivered);
        Assert.Null(events.Relay(null, "foe", 1, _ => Foe));

        Assert.Equal(new[] { $"{Foe.Key}:1", "None:0", $"{Foe.Key}:2" }, seen);
    }
}

public class ActorEventFamiliesTests : HostFixture
{
    private const string Base = "000800:Npcs.esp";

    private static readonly (string Key, string Status)[] ExtraRows =
    {
        (ActorEventFamilies.DirectKey, "PROVEN"),
        (ActorEventFamilies.RegisteredKey, "PROVEN"),
        (PapyrusEventBridge.KeyPrefix + "OnDeath", "PROVEN"),
        (PapyrusEventBridge.KeyPrefix + "OnCombatStateChanged", "PROVEN"),
    };

    private static EvidenceGate Gate(params (string Key, string Status)[] overrides) =>
        TestHosts.Gate(ExtraRows.Concat(overrides).ToArray());

    private static PapyrusOwnerId Owner(string reference) => PapyrusOwnerId.ForPlacedReference(Base, reference);

    private (ActorEventFamilies Families, PapyrusEventBridge Bridge,
        ScriptRegistrationRegistry Registrations, List<string> Seen) Setup(HostKind kind, EvidenceGate gate)
    {
        var host = Track(TestHosts.Create(kind, gate, TestHosts.Stub("ActorScript", null,
            "Function OnInit()\nEndFunction",
            "Function OnDeath()\nEndFunction",
            "Function OnCombatStateChanged()\nEndFunction")));
        var seen = new List<string>();
        var overrides = new ScriptOverrideRegistry(gate);
        host.Overrides = overrides;
        foreach (var name in new[] { "OnDeath", "OnCombatStateChanged" })
        {
            overrides.Register("ActorScript", name, ScriptOverrideRegistry.AnyParameterCount, context =>
            {
                seen.Add(context.Function);
                return OverrideResult.Handled(PapyrusValue.None);
            });
        }

        var bridge = new PapyrusEventBridge(host, gate);
        var registrations = new ScriptRegistrationRegistry();
        var instance = host.Attach("ActorScript");
        host.Initialize(instance);
        bridge.Register(Owner("000A00"), instance);
        return (new ActorEventFamilies(bridge, registrations, gate), bridge, registrations, seen);
    }

    private static ActorEvent Direct(string name, string? filter = null) =>
        new(name, ActorEventPath.DirectOwner, filter, Array.Empty<PapyrusValue>());

    private static ActorEvent Registered(string name, string? filter = null) =>
        new(name, ActorEventPath.RegistrationRequired, filter, Array.Empty<PapyrusValue>());

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ADirectOwnerEventIsDeliveredWithoutARegistration(HostKind kind)
    {
        var gate = Gate();
        var (families, bridge, _, seen) = Setup(kind, gate);

        var report = families.Deliver(Owner("000A00"), Direct("OnDeath"));

        Assert.Equal(1, report.Delivered);
        Assert.Equal(new[] { "OnDeath" }, seen);
        Assert.Equal(1, bridge.Delivered);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ARegistrationRequiredEventWithoutARegistrationIsRefused(HostKind kind)
    {
        var gate = Gate();
        var (families, bridge, _, seen) = Setup(kind, gate);

        var report = families.Deliver(Owner("000A00"), Registered("OnCombatStateChanged"));

        Assert.Equal(0, report.Delivered);
        Assert.Equal(1, report.Refused);
        Assert.Empty(seen);
        Assert.Equal(0, bridge.Delivered);
        Assert.Contains("did not register", report.Outcomes[0].Reason, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ARegisteredOwnerReceivesTheEvent(HostKind kind)
    {
        var gate = Gate();
        var (families, bridge, registrations, seen) = Setup(kind, gate);
        registrations.Register(Owner("000A00"), ScriptRegistration.ForCustomEvent("OnCombatStateChanged"));

        var report = families.Deliver(Owner("000A00"), Registered("OnCombatStateChanged"));

        Assert.Equal(1, report.Delivered);
        Assert.Equal(new[] { "OnCombatStateChanged" }, seen);
        Assert.Equal(1, bridge.Delivered);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANonMatchingFilterIsFilteredOut(HostKind kind)
    {
        var gate = Gate();
        var (families, _, registrations, seen) = Setup(kind, gate);
        registrations.Register(Owner("000A00"), ScriptRegistration.ForCustomEvent("OnCombatStateChanged"));
        families.SetFilter(Owner("000A00"), "OnCombatStateChanged", "combat");

        var report = families.Deliver(Owner("000A00"), Registered("OnCombatStateChanged", "peace"));

        Assert.Equal(0, report.Delivered);
        Assert.Equal(1, report.Filtered);
        Assert.Equal(ActorEventState.FilteredOut, report.Outcomes[0].State);
        Assert.Empty(seen);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AMatchingFilterIsDelivered(HostKind kind)
    {
        var gate = Gate();
        var (families, _, registrations, seen) = Setup(kind, gate);
        registrations.Register(Owner("000A00"), ScriptRegistration.ForCustomEvent("OnCombatStateChanged"));
        families.SetFilter(Owner("000A00"), "OnCombatStateChanged", "combat");

        var report = families.Deliver(Owner("000A00"), Registered("OnCombatStateChanged", "combat"));

        Assert.Equal(1, report.Delivered);
        Assert.Equal(new[] { "OnCombatStateChanged" }, seen);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnotherOwnersRegistrationDoesNotDeliverHere(HostKind kind)
    {
        var gate = Gate();
        var (families, _, registrations, _) = Setup(kind, gate);
        registrations.Register(Owner("000A01"), ScriptRegistration.ForCustomEvent("OnCombatStateChanged"));

        var report = families.Deliver(Owner("000A00"), Registered("OnCombatStateChanged"));

        Assert.Equal(1, report.Refused);
        Assert.Equal(0, report.Delivered);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void EachFamilyKeepsItsOwnRouteAndTheReportIsDeterministic(HostKind kind)
    {
        var gate = Gate();
        var (families, _, registrations, _) = Setup(kind, gate);
        registrations.Register(Owner("000A00"), ScriptRegistration.ForCustomEvent("OnCombatStateChanged"));

        var direct = families.Deliver(Owner("000A00"), Direct("OnDeath"));
        var registered = families.Deliver(Owner("000A00"), Registered("OnCombatStateChanged"));

        Assert.Equal(ActorEventPath.DirectOwner, direct.Outcomes[0].Path);
        Assert.Equal(ActorEventPath.RegistrationRequired, registered.Outcomes[0].Path);
        Assert.Equal(direct.ToReport(), families.Deliver(Owner("000A00"), Direct("OnDeath")).ToReport());
        Assert.Equal(64, direct.Digest().Length);
    }
}

public sealed class ActorPackageNativeAdaptersTests : HostFixture
{
    private const string Npc = "000A00:Fallout4.esm";

    private static readonly ScriptSpec ActorSpec = TestHosts.Stub("Actor", null, "Function EvaluatePackage(Bool abResetAI = false) native", "Function MoveToPackageLocation() native");

    private static readonly ScriptSpec MoverSpec = new("PackageMover",
        "Scriptname PackageMover\n" +
        "Actor Property Target Auto\n" +
        "Event OnInit()\n" +
        "  Target.MoveToPackageLocation()\n" +
        "  Target.EvaluatePackage()\n" +
        "EndEvent\n");

    [Fact]
    public void MoveToPackageLocationReRunsThePackageAndLetsTheScriptContinue()
    {
        var asked = new List<string>();
        var log = new List<string>();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), ActorSpec, MoverSpec));
        new ActorPackageNativeAdapters(host, TestHosts.DefaultGate(), key => { asked.Add(key); return true; }, log.Add).Bind();
        var instance = host.Attach("PackageMover", new Dictionary<string, PapyrusValue> { ["Target"] = PapyrusValue.FromObject(new EngineObjectReference(Npc)) });

        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Assert.Equal(new[] { Npc, Npc }, asked);
        Assert.Contains(log, line => line.Contains("MoveToPackageLocation", StringComparison.Ordinal));
    }

    private static readonly ScriptSpec UserSpec = new("PackageUser",
        "Scriptname PackageUser\n" +
        "Actor Property Target Auto\n" +
        "Event OnInit()\n" +
        "  Target.EvaluatePackage()\n" +
        "  Target.EvaluatePackage(true)\n" +
        "EndEvent\n");

    private ScriptInstance Setup(Func<string, bool> reevaluate, List<string> log, out ActorPackageNativeAdapters adapter, out RadicleScriptHost host, EngineObjectReference? target = null)
    {
        host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), ActorSpec, UserSpec));
        adapter = new ActorPackageNativeAdapters(host, TestHosts.DefaultGate(), new TestActorStateHost { Reevaluator = reevaluate, Logger = log.Add });
        Assert.Equal(2, adapter.Bind().Bound);
        return host.Attach("PackageUser", new Dictionary<string, PapyrusValue> { ["Target"] = PapyrusValue.FromObject(target ?? new EngineObjectReference(Npc)) });
    }

    [Fact]
    public void EachCallForwardsTheReferenceKeyToTheRunner()
    {
        var asked = new List<string>();
        var instance = Setup(key => { asked.Add(key); return true; }, new List<string>(), out var adapter, out var host);

        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Assert.Equal(new[] { Npc, Npc }, asked);
        Assert.Equal(2, adapter.Reevaluated);
        Assert.Equal(0, adapter.Unanswered);
    }

    [Fact]
    public void ARequestThatReachesNoRunnerIsCountedAndLoggedWithoutStoppingTheScript()
    {
        var log = new List<string>();
        var instance = Setup(_ => false, log, out var adapter, out var host);

        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Assert.Equal(0, adapter.Reevaluated);
        Assert.Equal(2, adapter.Unanswered);
        Assert.Contains(log, line => line.Contains(Npc, StringComparison.Ordinal));
    }

    [Fact]
    public void AnOwnerBackedReferenceForwardsTheDiscriminatorTheActorRegistryStores()
    {
        var owner = PapyrusOwnerId.ForPlacedReference("000B00:Fallout4.esm", Npc);
        var asked = new List<string>();
        var instance = Setup(key => { asked.Add(key); return true; }, new List<string>(), out _, out var host, new EngineObjectReference(owner));

        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Assert.Equal(new[] { Npc, Npc }, asked);
    }
}

public sealed class ActorStateNativeAdaptersTests : HostFixture
{
    private static readonly PapyrusOwnerId Actor = PapyrusOwnerId.ForPlacedReference("000800:Base.esp", "000A00");

    private sealed class FakeAccess : IActorStateAccess
    {
        public readonly Dictionary<(string, ActorStateFlag), bool> Flags = new();
        public readonly Dictionary<(string, ActorStateQuery), bool> Answers = new();

        public bool TrySet(string refKey, ActorStateFlag flag, bool value)
        {
            Flags[(refKey, flag)] = value;
            return true;
        }

        public bool TryGet(string refKey, ActorStateQuery query, out bool value) => Answers.TryGetValue((refKey, query), out value);
    }

    private static PapyrusValue Ref(PapyrusOwnerId owner) => PapyrusValue.FromObject(new EngineObjectReference(owner));

    private IScriptHost Host(HostKind kind, EvidenceGate gate, PapyrusValue receiver, string body, string result)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null, "Function IgnoreFriendlyHits(bool abIgnore = true) native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Function AllowBleedoutDialogue(bool abCanTalk) native\n" +
                "Function SetNotShowOnStealthMeter(bool abNotShow) native\n" +
                "Function SetNoBleedoutRecovery(bool abAllowed) native\n" +
                "bool Function GetNoBleedoutRecovery() native\n" +
                "Function SetEssential(bool abEssential) native\n" +
                "Function SetProtected(bool abProtected) native\n" +
                "bool Function IsEssential() native\n" +
                "bool Function IsBleedingOut() native\n" +
                "bool Function IsBeingRidden() native\n" +
                "bool Function IsOnMount() native"),
            TestHosts.Stub("ReceiverSource", null, "Actor Function Target() global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\nBool Function Run()\n  Actor target = ReceiverSource.Target()\n" +
                $"  {body}\n  Return {result}\nEndFunction\n")));
        host.RegisterNative(new NativeId("ReceiverSource", "Target"), _ => receiver);
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private static EvidenceGate Approximated() => TestHosts.Gate((ActorStateNativeAdapters.SystemKey, "APPROXIMATED"));

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheWritesReachTheStateKeyedByTheReference(HostKind kind)
    {
        var access = new FakeAccess();
        var gate = Approximated();
        var host = Host(kind, gate, Ref(Actor), "target.AllowBleedoutDialogue(True)\n  target.SetNoBleedoutRecovery(True)\n  target.SetNoBleedoutRecovery(False)\n  target.IgnoreFriendlyHits()\n  target.SetNotShowOnStealthMeter(True)\n  target.SetEssential(True)\n  target.SetProtected(True)", "True");
        var report = new ActorStateNativeAdapters(host, gate, access).Bind();

        var result = Run(host);

        Assert.Equal(11, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(access.Flags[("000A00", ActorStateFlag.CanSpeakWhenDown)]);
        Assert.False(access.Flags[("000A00", ActorStateFlag.NoBleedoutRecovery)]);
        Assert.True(access.Flags[("000A00", ActorStateFlag.IgnoreFriendlyHits)]);
        Assert.True(access.Flags[("000A00", ActorStateFlag.NotShowOnStealthMeter)]);
        Assert.True(access.Flags[("000A00", ActorStateFlag.Essential)]);
        Assert.True(access.Flags[("000A00", ActorStateFlag.Protected)]);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void IgnoreFriendlyHitsFalseClearsTheFlag(HostKind kind)
    {
        var access = new FakeAccess();
        var gate = Approximated();
        var host = Host(kind, gate, Ref(Actor), "target.IgnoreFriendlyHits(True)\n  target.IgnoreFriendlyHits(False)", "True");
        new ActorStateNativeAdapters(host, gate, access).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.False(access.Flags[("000A00", ActorStateFlag.IgnoreFriendlyHits)]);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void EachGetterReadsItsQuery(HostKind kind)
    {
        foreach (var (name, asked) in new[]
        {
            ("IsBleedingOut", ActorStateQuery.BleedingOut), ("IsBeingRidden", ActorStateQuery.BeingRidden),
            ("IsOnMount", ActorStateQuery.OnMount), ("GetNoBleedoutRecovery", ActorStateQuery.NoBleedoutRecovery),
        })
        {
            foreach (var answer in new[] { true, false })
            {
                var access = new FakeAccess();
                access.Answers[("000A00", asked)] = answer;
                var gate = Approximated();
                var host = Host(kind, gate, Ref(Actor), "", $"target.{name}()");
                new ActorStateNativeAdapters(host, gate, access).Bind();

                var result = Run(host);

                Assert.True(result.Completed, TestHosts.Describe(host, result));
                Assert.Equal(answer, result.Value.Flag);
            }
        }
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnsupportedReceiverReadsFalseAndIgnoresWritesWithoutThrowing(HostKind kind)
    {
        var access = new FakeAccess();
        var gate = Approximated();
        var host = Host(kind, gate, PapyrusValue.FromObject(new EngineObjectReference("no-colon")),
            "target.AllowBleedoutDialogue(True)\n  target.SetNoBleedoutRecovery(True)", "target.IsBleedingOut() || target.IsBeingRidden() || target.IsOnMount() || target.GetNoBleedoutRecovery()");
        new ActorStateNativeAdapters(host, gate, access).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.False(result.Value.Flag);
        Assert.Empty(access.Flags);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnActorWithNoStateReadsFalse(HostKind kind)
    {
        var gate = Approximated();
        var host = Host(kind, gate, Ref(Actor), "", "target.IsBleedingOut()");
        new ActorStateNativeAdapters(host, gate, new FakeAccess()).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.False(result.Value.Flag);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnprovenGateStillBindsTheNatives(HostKind kind)
    {
        var unproven = TestHosts.Gate((ActorStateNativeAdapters.SystemKey, "UNPROVEN"));
        var report = new ActorStateNativeAdapters(Host(kind, unproven, Ref(Actor), "", "True"), unproven, new FakeAccess()).Bind();
        Assert.Equal(11, report.Bound);
    }

    [Fact]
    public void TheRecordedRegistryApproximatesTheActorStateSystem()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var registry = EvidenceRegistry.Load(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json"))));
        var gate = new EvidenceGate(registry);

        var decision = gate.Gate(ActorStateNativeAdapters.SystemKey);

        Assert.Equal(EvidenceStatus.Approximated, registry.StatusFor(ActorStateNativeAdapters.SystemKey));
        Assert.True(decision.Allowed);
    }
}

public sealed class ActorValueNativeAdaptersTests : HostFixture
{
    private static readonly ScriptSpec RefSpec = TestHosts.Stub("ObjectReference", null,
        "Function SetValue(ActorValue akValue, Float afValue) native",
        "Float Function GetValue(ActorValue akValue) native",
        "Function ModValue(ActorValue akValue, Float afValue) native");

    private static readonly ScriptSpec AvSpec = TestHosts.Stub("ActorValue");

    private static readonly ScriptSpec UserSpec = new("AvUser",
        "Scriptname AvUser extends ObjectReference\n" +
        "ActorValue Property Av Auto\n" +
        "Float Property Out Auto\n" +
        "Function Put()\n" +
        "  SetValue(Av, 5.0)\n" +
        "  ModValue(Av, 2.5)\n" +
        "  Out = GetValue(Av)\n" +
        "EndFunction\n" +
        "Function ReadUnset()\n" +
        "  Out = GetValue(Av)\n" +
        "EndFunction\n");

    private (RadicleScriptHost Host, ActorValueOverlay Overlay, ScriptInstance User) Setup()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), RefSpec, AvSpec, UserSpec));
        var overlay = new ActorValueOverlay();
        Assert.Equal(8, new ActorValueNativeAdapters(host, TestHosts.DefaultGate(), overlay).Bind().Bound);
        var user = host.Attach("AvUser", new Dictionary<string, PapyrusValue> { ["Av"] = PapyrusValue.FromObject(new EngineObjectReference("0001A:Test.esm")) },
            PapyrusOwnerId.ForPlacedReference("02740E:Test.esm", "02A8A7:Test.esm"));
        return (host, overlay, user);
    }

    [Fact]
    public void ASetValueIsKeptPerReferenceAndModValueAddsToIt()
    {
        var (host, overlay, user) = Setup();

        Assert.True(host.Initialize(user).Completed, user.Failure);
        var run = host.RunEvent(user, "Put");
        Assert.True(run.Completed, run.Message + " / " + host.LastNativeFailure);
        Assert.True(host.TryReadScalarProperty(user, "Out", out var value));
        Assert.Equal(7.5f, value);
        Assert.Equal(7.5, overlay.Get("02A8A7:Test.esm", "0001A:Test.esm"));
    }

    [Fact]
    public void AValueThatWasNeverSetStopsByNameInsteadOfAnsweringZero()
    {
        var (host, _, user) = Setup();

        Assert.True(host.Initialize(user).Completed, user.Failure);
        Assert.False(host.RunEvent(user, "ReadUnset").Completed);
        Assert.Contains("0001A:Test.esm", host.LastNativeFailure);
    }

    private static double? Declared(string reference, string value, out string source)
    {
        source = "the test AVIF default";
        return value == "0001A:Test.esm" ? 45.0 : null;
    }

    [Fact]
    public void AValueThatWasNeverSetStartsFromTheHostBaseAndSaysSoOnce()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), RefSpec, AvSpec, UserSpec));
        var overlay = new ActorValueOverlay();
        var logged = new List<string>();
        new ActorValueNativeAdapters(host, TestHosts.DefaultGate(), overlay, new TestActorStateHost { BaseReader = Declared, Logger = logged.Add }).Bind();
        var user = host.Attach("AvUser", new Dictionary<string, PapyrusValue> { ["Av"] = PapyrusValue.FromObject(new EngineObjectReference("0001A:Test.esm")) },
            PapyrusOwnerId.ForPlacedReference("02740E:Test.esm", "02A8A7:Test.esm"));
        Assert.True(host.Initialize(user).Completed, user.Failure);

        Assert.True(host.RunEvent(user, "ReadUnset").Completed, host.LastNativeFailure);
        Assert.True(host.RunEvent(user, "ReadUnset").Completed, host.LastNativeFailure);

        Assert.True(host.TryReadScalarProperty(user, "Out", out var value));
        Assert.Equal(45f, value);
        Assert.Single(logged);
        Assert.Contains("0001A:Test.esm", logged[0]);
        Assert.Contains("the test AVIF default", logged[0]);
        Assert.Null(overlay.Get("02A8A7:Test.esm", "0001A:Test.esm"));
    }
}

public sealed class AliasNativeAdaptersTests : HostFixture
{
    private const string Quest = "027411:Test.esm";
    private static readonly PapyrusOwnerId Placed = PapyrusOwnerId.ForPlacedReference("000800:Test.esm", "A1:Test.esm");

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void GetReferenceResolvesTheFillAndForceRefToAndClearOverrideIt(HostKind kind)
    {
        var gate = TestHosts.Gate((AliasNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ReferenceAlias", null, "ObjectReference Function GetReference() native", "Function ForceRefTo(ObjectReference akRef) native", "Function Clear() native"),
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("Probe", null, "ReferenceAlias Function Alias() global native", "ObjectReference Function Other() global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\nObjectReference Function Get()\n  Return Probe.Alias().GetReference()\nEndFunction\n" +
                "Function Force()\n  Probe.Alias().ForceRefTo(Probe.Other())\nEndFunction\nFunction Wipe()\n  Probe.Alias().Clear()\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Alias"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(Quest, 1))));
        host.RegisterNative(new NativeId("Probe", "Other"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000801:Test.esm", "B2:Test.esm"))));
        var resolver = new QuestAliasResolver(quest => new[] { new AliasFillDef(quest, 1, false, "000800:Test.esm") },
            fill => fill.Target == "000800:Test.esm" ? "A1:Test.esm" : null);
        var report = new AliasNativeAdapters(host, gate, resolver, refKey => refKey == "A1:Test.esm" ? new EngineObjectReference(Placed) : null).Bind();
        Assert.Equal(4, report.Bound);
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var first = host.RunEvent(instance, "Get");
        Assert.True(first.Completed, TestHosts.Describe(host, first));
        Assert.Equal(Placed.Key, ((EngineObjectReference)first.Value.Reference!).Identity);

        Assert.True(host.RunEvent(instance, "Force").Completed);
        Assert.Equal("B2:Test.esm", resolver.Resolve(Quest, 1));
        Assert.True(host.RunEvent(instance, "Wipe").Completed);
        var cleared = host.RunEvent(instance, "Get");
        Assert.True(cleared.Completed);
        Assert.Null(cleared.Value.Reference);
    }
}

public sealed class AnimationEventRouterTests
{
    private const string Walker = "000A00:Fallout4.esm";

    private sealed class Recorder : IAnimationEventConsumer
    {
        public List<ClassifiedAnimationEvent> Seen { get; } = new();

        public void Handle(ClassifiedAnimationEvent raised) => Seen.Add(raised);
    }

    private sealed class Faulty : IAnimationEventConsumer
    {
        public void Handle(ClassifiedAnimationEvent raised) => throw new InvalidOperationException("boom");
    }

    private sealed class Clips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => new(animation, 1f, Array.Empty<AnimationKey>());
    }

    [Theory]
    [InlineData("FootLeft", AnimationEventKind.Other, "")]
    [InlineData("weaponSwing", AnimationEventKind.AttackSwing, "")]
    [InlineData("weaponLeftSwing", AnimationEventKind.AttackSwing, "")]
    [InlineData("preHitFrame", AnimationEventKind.AttackPreHit, "")]
    [InlineData("HitFrame", AnimationEventKind.AttackHit, "")]
    [InlineData("attackWinStart", AnimationEventKind.AttackWindowStart, "")]
    [InlineData("attackWinEnd", AnimationEventKind.AttackWindowEnd, "")]
    [InlineData("SoundPlay.WPNHandPowerArmorAttackA", AnimationEventKind.SoundPlay, "WPNHandPowerArmorAttackA")]
    [InlineData("soundplay.Some_Id ", AnimationEventKind.SoundPlay, "Some_Id")]
    [InlineData("SoundPlay.", AnimationEventKind.Other, "")]
    [InlineData("SoundPlayAt.DRSVault111LiftDown.SoundNodePlatform", AnimationEventKind.SoundPlay, "DRSVault111LiftDown")]
    [InlineData("SoundPlayAt.DRSVault111GearOpenDoor", AnimationEventKind.SoundPlay, "DRSVault111GearOpenDoor")]
    [InlineData("SoundPlayAt.", AnimationEventKind.Other, "")]
    [InlineData("Latch", AnimationEventKind.Other, "")]
    [InlineData("attackStop", AnimationEventKind.Other, "")]
    public void NamesAreClassifiedCaseInsensitivelyAndSoundPlayCarriesItsEditorId(string name, AnimationEventKind kind, string argument)
    {
        Assert.Equal(kind, AnimationEventNames.Classify(name, out var found));
        Assert.Equal(argument, found);
    }

    [Theory]
    [InlineData("SoundPlayAt.DRSVault111LiftDown.SoundNodePlatform", "SoundNodePlatform")]
    [InlineData("soundplayat.DRSVault111GearCatwalkDrop.SoundNodeWalkWayRamp ", "SoundNodeWalkWayRamp")]
    [InlineData("SoundPlayAt.DRSVault111GearOpenDoor", null)]
    [InlineData("SoundPlay.DRSVault111CryopodClose", null)]
    public void SoundPlayAtNamesTheNodeTheSoundPlaysFrom(string name, string? node) =>
        Assert.Equal(node, AnimationEventNames.SoundNode(name));

    [Fact]
    public void OneEventReachesEveryConsumerInOrderWithItsClassification()
    {
        var first = new Recorder();
        var second = new Recorder();
        var router = new AnimationEventRouter();
        router.Add(first);
        router.Add(second);
        router.Add(first);

        Assert.True(router.Dispatch(Walker, "FootLeft"));

        Assert.Equal(2, router.Consumers);
        var expected = new ClassifiedAnimationEvent(Walker, "FootLeft", AnimationEventKind.Other, "");
        Assert.Equal(new[] { expected }, first.Seen.ToArray());
        Assert.Equal(new[] { expected }, second.Seen.ToArray());
        Assert.Equal(1, router.Dispatched);
    }

    [Fact]
    public void UnknownNamesStillReachEveryConsumerBecausePapyrusListensForAnyName()
    {
        var recorder = new Recorder();
        var router = new AnimationEventRouter();
        router.Add(recorder);

        router.Dispatch(Walker, "Latch");

        Assert.Equal(AnimationEventKind.Other, Assert.Single(recorder.Seen).Kind);
    }

    [Theory]
    [InlineData("", "FootLeft")]
    [InlineData(" ", "FootLeft")]
    [InlineData(Walker, "")]
    [InlineData(Walker, "  ")]
    public void AnEventWithoutASourceOrANameIsNotDispatched(string refKey, string name)
    {
        var recorder = new Recorder();
        var router = new AnimationEventRouter();
        router.Add(recorder);

        Assert.False(router.Dispatch(refKey, name));

        Assert.Empty(recorder.Seen);
        Assert.Equal(0, router.Dispatched);
    }

    [Fact]
    public void AThrowingConsumerIsCountedAndLoggedAndTheOthersStillRun()
    {
        var log = new List<string>();
        var recorder = new Recorder();
        var router = new AnimationEventRouter(log.Add);
        router.Add(new Faulty());
        router.Add(recorder);

        Assert.True(router.Dispatch(Walker, "HitFrame"));

        Assert.Equal(1, router.Faulted);
        Assert.Single(recorder.Seen);
        Assert.Contains("boom", Assert.Single(log));
    }

    [Fact]
    public void ARemovedConsumerHearsNothingMore()
    {
        var recorder = new Recorder();
        var router = new AnimationEventRouter();
        router.Add(recorder);
        router.Dispatch(Walker, "FootLeft");
        router.Remove(recorder);
        router.Dispatch(Walker, "FootRight");

        Assert.Single(recorder.Seen);
    }

    [Fact]
    public void ThePapyrusConsumerPostsOnlyWhatAScriptOrAWaitListensFor()
    {
        var table = new ReferenceAnimations(new Clips());
        long token = ReferenceAnimations.NextToken();
        Assert.True(table.Play(Walker, "Open", "Latch", token));
        var router = new AnimationEventRouter();
        router.Add(new PapyrusAnimationConsumer(table));

        router.Dispatch(Walker, "FootLeft");
        Assert.Empty(table.Advance(0.0).Events);
        router.Dispatch("000B00:Fallout4.esm", "Latch");
        Assert.Empty(table.Advance(0.0).Events);
        router.Dispatch(Walker, "latch");

        var step = table.Advance(0.0);
        Assert.Equal(new[] { new ReferenceAnimationEvent(Walker, "", "latch") }, step.Events.ToArray());
        Assert.Contains(step.Wakes, wake => wake.Token == token && wake.Completed);
    }

    [Fact]
    public void ThePapyrusConsumerWarnsOnceWhenThePostQueueOverflows()
    {
        var table = new ReferenceAnimations(new Clips());
        Assert.True(table.Play(Walker, "Open", "Latch", ReferenceAnimations.NextToken()));
        var warnings = new List<string>();
        var router = new AnimationEventRouter();
        router.Add(new PapyrusAnimationConsumer(table, warnings.Add));

        for (int i = 0; i < ReferenceAnimations.PostCapacity + 3; i++) router.Dispatch(Walker, "Latch");

        Assert.Equal(3, table.Dropped);
        Assert.Contains("post queue is full", Assert.Single(warnings));
    }

    [Fact]
    public void AttackTimingTracksTheOpenWindowPerActorAndRaisesEachPhase()
    {
        var timing = new AttackTiming();
        var phases = new List<(string Ref, AnimationEventKind Kind)>();
        timing.Phase += (refKey, kind) => phases.Add((refKey, kind));
        var router = new AnimationEventRouter();
        router.Add(timing);

        router.Dispatch(Walker, "attackWinStart");
        Assert.True(timing.IsWindowOpen(Walker));
        Assert.False(timing.IsWindowOpen("000B00:Fallout4.esm"));
        router.Dispatch(Walker, "preHitFrame");
        router.Dispatch(Walker, "HitFrame");
        router.Dispatch(Walker, "FootLeft");
        router.Dispatch(Walker, "attackWinEnd");

        Assert.False(timing.IsWindowOpen(Walker));
        Assert.Equal(
            new[] { AnimationEventKind.AttackWindowStart, AnimationEventKind.AttackPreHit, AnimationEventKind.AttackHit, AnimationEventKind.AttackWindowEnd },
            phases.Select(phase => phase.Kind).ToArray());
    }

    [Fact]
    public void ClearingTheAttackTimingClosesEveryWindow()
    {
        var timing = new AttackTiming();
        timing.Handle(new ClassifiedAnimationEvent(Walker, "attackWinStart", AnimationEventKind.AttackWindowStart, ""));

        timing.Clear();

        Assert.False(timing.IsWindowOpen(Walker));
    }

    [Theory]
    [InlineData("FootLeft", true)]
    [InlineData("FootRight", true)]
    [InlineData("FootScuffLeft", true)]
    [InlineData("FootWalkLeft", true)]
    [InlineData("FootRunRight", true)]
    [InlineData("FootSprintLeft", true)]
    [InlineData("FootSneakRight", true)]
    [InlineData("SoundPlay.FSTWalkConcrete", true)]
    [InlineData("SoundPlayAt.FSTRunDirt.Root", true)]
    [InlineData("hitFrame", false)]
    [InlineData("weaponSwing", false)]
    [InlineData("SoundPlay.WPNFire", false)]
    [InlineData("", false)]
    public void IsFootstepRecognizesFootstepEventsWithoutChangingClassification(string eventName, bool expected)
    {
        Assert.Equal(expected, AnimationEventNames.IsFootstep(eventName));
    }

    [Fact]
    public void MeleeHitWindowResolvesOnHitEventAndFallsBackWhenNoEventArrives()
    {
        var timing = new AttackTiming();
        var router = new AnimationEventRouter();
        router.Add(timing);

        using var window = new MeleeHitWindow(Walker);
        window.Bind(timing);

        var hits = 0;
        window.Queue(() => hits++, fallbackSeconds: 0.25);
        Assert.True(window.HasPending);
        Assert.Equal(0, hits);

        // Other actors' events do not release this window.
        router.Dispatch("other", "hitFrame");
        Assert.Equal(0, hits);

        router.Dispatch(Walker, "hitFrame");
        Assert.Equal(1, hits);
        Assert.False(window.HasPending);

        // Fallback fires cleanly when a clip emits no hit events.
        window.Queue(() => hits++, fallbackSeconds: 0.2);
        window.Tick(0.1);
        Assert.Equal(1, hits);
        window.Tick(0.1);
        Assert.Equal(2, hits);
        Assert.False(window.HasPending);

        // Rapid re-swing flushes the prior pending hit before queueing the next.
        window.Queue(() => hits++, fallbackSeconds: 0.5);
        window.Queue(() => hits++, fallbackSeconds: 0.5);
        Assert.Equal(3, hits);
        router.Dispatch(Walker, "attackWinStart");
        Assert.Equal(4, hits);

        // Without AttackTiming bound, Queue resolves immediately.
        window.Bind(null);
        window.Queue(() => hits++, fallbackSeconds: 0.5);
        Assert.Equal(5, hits);
    }
}

public sealed class AttachRetryQueueTests
{
    [Fact]
    public void AReferenceThatAppearsLaterIsAttachedOnTheTickItIsPresent()
    {
        var queue = new AttachRetryQueue();
        var present = false;
        var attached = 0;
        queue.Enqueue("actor", () => { if (!present) return "not spawned yet"; attached++; return null; });

        Assert.Equal(0, queue.Tick(0.016));
        Assert.Equal(0, queue.Tick(0.016));
        Assert.Equal(1, queue.Pending);
        present = true;

        Assert.Equal(1, queue.Tick(0.016));
        Assert.Equal(1, attached);
        Assert.Equal(0, queue.Pending);
        Assert.Equal(0, queue.Tick(0.016));
        Assert.Equal(1, queue.Recovered);
        Assert.Equal(0, queue.Abandoned);
    }

    [Fact]
    public void AReferenceThatNeverAppearsIsAbandonedAfterTheBoundWithItsReason()
    {
        var queue = new AttachRetryQueue();
        var calls = 0;
        queue.Enqueue("ghost", () => { calls++; return "not spawned yet"; });

        for (var seconds = 0.0; seconds < AttachRetryQueue.MaxSeconds - 1; seconds += 0.5) queue.Tick(0.5);
        Assert.Equal(1, queue.Pending);
        Assert.Equal(0, queue.Abandoned);

        queue.Tick(AttachRetryQueue.MaxSeconds);

        Assert.True(calls > 0);
        Assert.Equal(0, queue.Pending);
        Assert.Equal(1, queue.Abandoned);
        Assert.Contains("ghost", queue.LastAbandonReason, StringComparison.Ordinal);
        Assert.Contains("not spawned yet", queue.LastAbandonReason, StringComparison.Ordinal);
    }

    [Fact]
    public void ASlowSpawnSurvivesManyFastFrames()
    {
        var queue = new AttachRetryQueue();
        var present = false;
        queue.Enqueue("slow", () => present ? null : "not spawned yet");

        for (var frame = 0; frame < 600; ++frame) queue.Tick(1.0 / 240);
        present = true;

        Assert.Equal(1, queue.Tick(1.0 / 240));
        Assert.Equal(0, queue.Abandoned);
    }

    [Fact]
    public void AClearInsideAnAttemptDoesNotThrowAndTheClearedEntriesDoNotRun()
    {
        var queue = new AttachRetryQueue();
        var secondRan = false;
        queue.Enqueue("first", () => { queue.Clear(); return "later"; });
        queue.Enqueue("second", () => { secondRan = true; return null; });

        Assert.Equal(0, queue.Tick(0.016));

        Assert.False(secondRan);
        Assert.Equal(0, queue.Pending);
        Assert.Equal(0, queue.Abandoned);
    }

    [Fact]
    public void AnAttemptThatThrowsIsAbandonedByNameAndTheRestStillRun()
    {
        var queue = new AttachRetryQueue();
        var ran = false;
        queue.Enqueue("bad", () => throw new InvalidOperationException("boom"));
        queue.Enqueue("good", () => { ran = true; return null; });

        Assert.Equal(1, queue.Tick(0.016));

        Assert.True(ran);
        Assert.Equal(1, queue.Abandoned);
        Assert.Contains("bad: boom", queue.LastAbandonReason, StringComparison.Ordinal);
    }

    [Fact]
    public void ADuplicateKeyIsQueuedOnceAndAFullQueueRefusesByName()
    {
        var queue = new AttachRetryQueue();
        for (var i = 0; i < AttachRetryQueue.Capacity; ++i) Assert.True(queue.Enqueue("k" + i, () => "later"));
        Assert.True(queue.Enqueue("k0", () => "later"));
        Assert.Equal(AttachRetryQueue.Capacity, queue.Pending);

        Assert.False(queue.Enqueue("overflow", () => "later"));

        Assert.Equal(1, queue.Abandoned);
        Assert.Contains("overflow", queue.LastAbandonReason, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyTickAllocatesZeroBytes()
    {
        var queue = new AttachRetryQueue();
        Assert.Equal(0, queue.Tick(0.016));
        int total = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 60; i++)
            total += queue.Tick(0.016);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, total);
        Assert.Equal(0, allocated);
    }
}

public sealed class BoundedSchedulingRadicleTests : HostFixture
{
    private const string Quick =
        "Scriptname Quick\n" +
        "Function Run()\n" +
        "EndFunction\n";

    private const string Bounded =
        "Scriptname Bounded\n" +
        "Function Run()\n" +
        "  Int n = 0\n" +
        "  n += 1\n" +
        "  n += 1\n" +
        "EndFunction\n";

    private static EvidenceGate Gate() => TestHosts.Gate();

    private RadicleScriptHost Load(int stepBudget, params (string Name, string Source)[] scripts) =>
        (RadicleScriptHost)Track(new RadicleScriptHost(Gate(),
            ConformanceScripts.Compile(scripts).Values, stepBudget: stepBudget));

    private static ScriptInstance Ready(IScriptHost host, string name)
    {
        var instance = host.Attach(name);
        var initialized = host.Initialize(instance);
        Assert.True(initialized.Completed, TestHosts.Describe(host, initialized));
        return instance;
    }

    [Fact]
    public void ARunawayDoesNotBlockOtherEventsFromCompleting()
    {
        var host = Load(16, ("Spin", ConformanceScripts.Spin), ("Quick", Quick));
        var spin = Ready(host, "Spin");
        var quick = Ready(host, "Quick");

        Assert.Equal(VmStopReason.BudgetExhausted, host.RunEvent(spin, "Run").Reason);
        var completed = host.RunEvent(quick, "Run");

        Assert.True(completed.Completed, TestHosts.Describe(host, completed));
        Assert.Equal(0, host.Stats.Ready);
        Assert.Equal(0, host.RunStep(16));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(64)]
    public void ASmallBudgetStillCompletesTheSameWorkOnce(int budget)
    {
        var host = Load(budget, ("Bounded", Bounded));
        var instance = Ready(host, "Bounded");

        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(0, host.Stats.Dropped);
        Assert.Equal(0, host.RunStep(budget));
    }
}

public class CellOwnerScriptsTests : HostFixture
{
    private static readonly (string Key, string Status)[] ExtraRows =
    {
        (PapyrusEventBridge.KeyPrefix + "OnActivate", "ENGINE_POLICY"),
    };

    private static EvidenceGate Gate() => TestHosts.Gate(ExtraRows);

    private IScriptHost Setup(HostKind kind, EvidenceGate gate) => Track(TestHosts.Create(kind, gate,
        TestHosts.Stub("First", null, "Function OnInit()\nEndFunction", "Function OnActivate()\nEndFunction"),
        TestHosts.Stub("Second", null, "Function OnInit()\nEndFunction", "Function OnActivate()\nEndFunction")));

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void EveryScriptOnAReferenceSurvivesDetachAndReattach(HostKind kind)
    {
        var host = Setup(kind, Gate());
        var session = new CellScriptSession(host);
        var first = session.Bind("Cell", "Reference", "First");
        var second = session.Bind("Cell", "Reference", "Second");
        Assert.True(host.Initialize(first).Completed);
        Assert.True(host.Initialize(second).Completed);

        var parked = session.DetachCell("Cell");
        Assert.Equal(new[] { first, second }, parked);
        Assert.Equal(2, session.ParkedInstances);
        Assert.Equal(new[] { first, second }, session.ReattachCell("Cell"));
        Assert.Equal(2, session.BoundInstances);
        Assert.Equal(2, host.Instances.Count);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DuplicateBindingIsRefusedWithoutOrphaningTheExistingInstance(HostKind kind)
    {
        var host = Setup(kind, Gate());
        var session = new CellScriptSession(host);
        var first = session.Bind("Cell", "Reference", "First");
        Assert.Throws<InvalidOperationException>(() => session.Bind("Cell", "Reference", "first"));
        Assert.Same(first, session.InstanceFor("Reference"));
        Assert.Single(host.Instances);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnEventReachesEveryAttachedScriptOnItsOwner(HostKind kind)
    {
        var gate = Gate();
        var host = Setup(kind, gate);
        var bridge = new PapyrusEventBridge(host, gate);
        var owner = PapyrusOwnerId.ForPlacedReference("000900:Probe.esp", "000800:Probe.esp");
        var seen = new List<string>();
        var overrides = new ScriptOverrideRegistry(gate);
        host.Overrides = overrides;
        foreach (var name in new[] { "First", "Second" })
        {
            overrides.Register(name, "OnActivate", 0, _ =>
            {
                seen.Add(name);
                return OverrideResult.Handled(PapyrusValue.None);
            });
            var instance = host.Attach(name);
            Assert.True(host.Initialize(instance).Completed);
            bridge.Register(owner, instance);
        }

        var batch = bridge.Send(new EngineEvent("OnActivate", Array.Empty<PapyrusValue>(), owner));
        Assert.Equal(new[] { "First", "Second" }, seen);
        Assert.Equal(2, batch.Delivered);
        Assert.Equal(2, bridge.Delivered);
        Assert.Equal(1, bridge.RegisteredOwners);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ParkingAnOwnerReportsEveryAttachedScript(HostKind kind)
    {
        var gate = Gate();
        var host = Setup(kind, gate);
        var bridge = new PapyrusEventBridge(host, gate);
        var owner = PapyrusOwnerId.ForPlacedReference("000900:Probe.esp", "000800:Probe.esp");
        foreach (var name in new[] { "First", "Second" })
        {
            var instance = host.Attach(name);
            Assert.True(host.Initialize(instance).Completed);
            bridge.Register(owner, instance);
            bridge.Register(owner, instance);
        }
        bridge.Park(owner);
        var batch = bridge.Send(new EngineEvent("OnActivate", Array.Empty<PapyrusValue>(), owner));
        Assert.Equal(2, batch.SkippedParked);
        Assert.Equal(2, batch.Outcomes.Count);
        Assert.Equal(0, batch.Delivered);
    }
}

public sealed class CellScriptSessionTests : HostFixture
{
    private const string RefScriptSource =
        "Scriptname RefScript\n" +
        "Function OnInit()\n" +
        "EndFunction\n" +
        "Function OnActivate()\n" +
        "  Int n = 0\n" +
        "EndFunction\n";

    private static readonly ScriptSpec RefScript = new("RefScript", RefScriptSource);

    private IScriptHost Host(HostKind kind) => Track(TestHosts.Create(kind, TestHosts.Gate(), RefScript));

    private (CellScriptSession Session, IScriptHost Host) Session(HostKind kind)
    {
        var host = Host(kind);
        return (new CellScriptSession(host), host);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlayedAndStreamedCellsShareOneHost(HostKind kind)
    {
        var (session, host) = Session(kind);
        var played = session.Bind("PlayedCell", "000800:Played.esp", "RefScript");
        var streamed = session.Bind("StreamedCell", "000900:Streamed.esp", "RefScript");

        Assert.Same(host, session.Host);
        Assert.Same(played, session.InstanceFor("000800:Played.esp"));
        Assert.Same(streamed, session.InstanceFor("000900:Streamed.esp"));
        Assert.Equal(2, session.BoundInstances);
        Assert.Equal(2, host.Instances.Count);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DetachParksAndReattachReusesTheInstance(HostKind kind)
    {
        var (session, host) = Session(kind);
        var instance = session.Bind("StreamedCell", "000900:Streamed.esp", "RefScript");
        Assert.True(host.Initialize(instance).Completed);
        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);

        var parked = session.DetachCell("StreamedCell");

        Assert.Same(instance, Assert.Single(parked));
        Assert.Null(session.InstanceFor("000900:Streamed.esp"));
        Assert.Equal(1, session.ParkedInstances);
        Assert.Equal(0, session.BoundInstances);

        var restored = session.ReattachCell("StreamedCell");

        Assert.Same(instance, Assert.Single(restored));
        Assert.Same(instance, session.InstanceFor("000900:Streamed.esp"));
        Assert.Equal(1, session.ReusedInstances);
        Assert.Equal(0, session.ParkedInstances);
        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ActivationReachesTheScript(HostKind kind)
    {
        var (session, host) = Session(kind);
        var instance = session.Bind("PlayedCell", "000800:Played.esp", "RefScript");
        Assert.True(host.Initialize(instance).Completed);

        var activation = session.Activate("000800:Played.esp", "OnActivate");

        Assert.True(activation.Reached);
        Assert.NotNull(activation.Result);
        Assert.True(activation.Result!.Completed, TestHosts.Describe(host, activation.Result));
        Assert.Equal(1, session.Activations);
        Assert.Equal(0, session.RefusedActivations);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ActivationForAParkedReferenceIsRefused(HostKind kind)
    {
        var (session, host) = Session(kind);
        var instance = session.Bind("StreamedCell", "000900:Streamed.esp", "RefScript");
        Assert.True(host.Initialize(instance).Completed);
        session.DetachCell("StreamedCell");

        var activation = session.Activate("000900:Streamed.esp", "OnActivate");

        Assert.False(activation.Reached);
        Assert.Contains("parked", activation.Reason!, StringComparison.Ordinal);
        Assert.Equal(1, session.RefusedActivations);
        Assert.Equal(0, session.Activations);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ActivationForAnUnknownReferenceIsRefused(HostKind kind)
    {
        var (session, _) = Session(kind);

        var activation = session.Activate("000A00:Unknown.esp", "OnActivate");

        Assert.False(activation.Reached);
        Assert.Contains("not bound", activation.Reason!, StringComparison.Ordinal);
        Assert.Equal(1, session.RefusedActivations);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TickOnlyDelegatesToTheHost(HostKind kind)
    {
        var host = Track(TestHosts.Create(kind, TestHosts.Gate(), new ScriptSpec("Waiter",
            "Scriptname Waiter\n" +
            "Int Function Park() global native\n" +
            "Function OnActivate()\n" +
            "  Int got = Park()\n" +
            "  Int n = got\n" +
            "EndFunction\n")));
        host.RegisterNative(new NativeId("Waiter", "Park"), _ => throw new NativeWait(1));
        var session = new CellScriptSession(host);
        var instance = session.Bind("PlayedCell", "000800:Played.esp", "Waiter");
        Assert.True(host.Initialize(instance).Completed);
        Assert.Equal(VmStopReason.Waiting, session.Activate("000800:Played.esp", "OnActivate").Result!.Reason);
        Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(3)));

        var spent = session.Tick(16);

        Assert.Equal(1, spent);
        Assert.Equal(0, host.WaitingCount);
        Assert.Equal(0, TestHosts.Counters(host).Ready);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void CellSessionRunsItsEventThroughTheInterfaceTypedHost(HostKind kind)
    {
        IScriptHost host = Host(kind);
        var session = new CellScriptSession(host);
        var instance = session.Bind("PlayedCell", "000800:Played.esp", "RefScript");
        Assert.True(host.Initialize(instance).Completed);

        var activation = session.Activate("000800:Played.esp", "OnActivate");

        Assert.True(activation.Reached);
        Assert.True(activation.Result!.Completed, TestHosts.Describe(host, activation.Result));
        Assert.Same(host, session.Host);
    }
}

public sealed class CollectionAliasNativeAdaptersTests : HostFixture
{
    private const string Quest = "027411:Test.esm";
    private const string RefA = "A1:Test.esm";
    private const string RefB = "B2:Test.esm";

    private sealed class ReferenceHost : IAliasReferenceHost
    {
        public EngineObjectReference? ResolveReference(string key) => new EngineObjectReference(key);
    }

    private static QuestAliasResolver Resolver() => new(_ => Array.Empty<AliasFillDef>(), _ => null);

    private IScriptHost Host(HostKind kind, EvidenceGate gate, string body)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("RefCollectionAlias", null,
                "int Function Find(ObjectReference akFindRef) native",
                "int Function GetCount() native",
                "ObjectReference Function GetAt(int aiIndex) native",
                "Function AddRef(ObjectReference akNewRef) native",
                "Function RemoveRef(ObjectReference akRemoveRef) native",
                "Function RemoveAll() native"),
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("Probe", null,
                "RefCollectionAlias Function Coll() global native",
                "ObjectReference Function A() global native",
                "ObjectReference Function B() global native",
                "Function Report(int value) global native"),
            new ScriptSpec("Caller", $"Scriptname Caller\nFunction Run()\n  RefCollectionAlias c = Probe.Coll()\n  ObjectReference a = Probe.A()\n  ObjectReference b = Probe.B()\n  {body}\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Coll"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(Quest, 7))));
        host.RegisterNative(new NativeId("Probe", "A"), _ => PapyrusValue.FromObject(new EngineObjectReference(RefA)));
        host.RegisterNative(new NativeId("Probe", "B"), _ => PapyrusValue.FromObject(new EngineObjectReference(RefB)));
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private static void Reports(IScriptHost host, List<int> reported) =>
        host.RegisterNative(new NativeId("Probe", "Report"), arguments =>
        {
            reported.Add((int)arguments[0].Integer);
            return PapyrusValue.None;
        });

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AddFindCountRemoveAndRemoveAllWorkOnTheCollectionAndIgnoreDuplicates(HostKind kind)
    {
        var gate = TestHosts.Gate((AliasNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var reported = new List<int>();
        var host = Host(kind, gate,
            "Probe.Report(c.Find(a))\n  c.AddRef(a)\n  c.AddRef(a)\n  c.AddRef(b)\n  Probe.Report(c.Find(a))\n  Probe.Report(c.Find(b))\n  Probe.Report(c.GetCount())\n" +
            "  c.RemoveRef(a)\n  Probe.Report(c.Find(a))\n  Probe.Report(c.Find(b))\n  Probe.Report(c.GetCount())\n  c.RemoveAll()\n  Probe.Report(c.GetCount())");
        Reports(host, reported);
        var resolver = Resolver();
        var report = new CollectionAliasNativeAdapters(host, gate, resolver, key => new EngineObjectReference(key)).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { -1, 0, 1, 2, -1, 0, 1, 0 }, reported.ToArray());
        Assert.Equal(6, report.Natives.Count(outcome => outcome.State == AdapterState.Bound));
        Assert.DoesNotContain(report.Natives, outcome => outcome.Family.Native.Function is "GetActorAt" or "AddRefCollection");
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void GetAtReturnsTheMemberAndNoneOutOfRangeAndTheMembersBelongToTheirAlias(HostKind kind)
    {
        var gate = TestHosts.Gate((AliasNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var reported = new List<int>();
        var host = Host(kind, gate, "c.AddRef(b)\n  If c.GetAt(0) == b\n    Probe.Report(1)\n  EndIf\n  If c.GetAt(5) == None\n    Probe.Report(2)\n  EndIf\n  If c.GetAt(-1) == None\n    Probe.Report(3)\n  EndIf");
        Reports(host, reported);
        var resolver = Resolver();
        new CollectionAliasNativeAdapters(host, gate, resolver, new ReferenceHost()).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { 1, 2, 3 }, reported.ToArray());
        Assert.Equal(new[] { RefB }, resolver.Members(Quest, 7));
        Assert.Empty(resolver.Members(Quest, 8));
        Assert.Empty(resolver.Members("027412:Test.esm", 7));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANonAliasReceiverIsRefusedAndNothingIsStored(HostKind kind)
    {
        var gate = TestHosts.Gate((AliasNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Host(kind, gate, "c.AddRef(a)");
        host.RegisterNative(new NativeId("Probe", "Coll"), _ => PapyrusValue.FromObject(new EngineObjectReference(RefB)));
        var resolver = Resolver();
        new CollectionAliasNativeAdapters(host, gate, resolver, key => new EngineObjectReference(key)).Bind();

        var result = Run(host);

        Assert.False(result.Completed);
        Assert.Empty(resolver.Members(Quest, 7));
    }

    private const string RealCollection =
        "Scriptname RefCollectionAlias\n" +
        "int Function Find(ObjectReference akFindRef) native\n" +
        "int Function GetCount() native\n" +
        "ObjectReference Function GetAt(int aiIndex) native\n" +
        "Function AddRef(ObjectReference akNewRef) native\n" +
        "Actor Function GetActorAt(int aiIndex)\n" +
        "\treturn GetAt(aiIndex) as Actor\n" +
        "endFunction\n" +
        "Function AddRefCollection(RefCollectionAlias refCollectionAliasToAdd)\n" +
        "\tint CollectionCount = refCollectionAliasToAdd.GetCount() const\n" +
        "\tint index = 0\n" +
        "\twhile index < CollectionCount\n" +
        "\t\taddRef(refCollectionAliasToAdd.getAt(index))\n" +
        "\t\tindex += 1\n" +
        "\tendWhile\n" +
        "endFunction\n";

    [Fact]
    public void TheRealGetActorAtAndAddRefCollectionBodiesRunOnEngineHandlesThroughGetAtGetCountAndAddRef()
    {
        var gate = TestHosts.Gate((AliasNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var reported = new List<int>();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            new ScriptSpec("RefCollectionAlias", RealCollection),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("Probe", null, "RefCollectionAlias Function Source() global native", "RefCollectionAlias Function Target() global native", "ObjectReference Function A() global native", "ObjectReference Function B() global native", "Function Report(int value) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n  RefCollectionAlias source = Probe.Source()\n  RefCollectionAlias target = Probe.Target()\n  source.AddRef(Probe.A())\n  source.AddRef(Probe.B())\n  Probe.Report(source.GetCount())\n  Actor first = source.GetActorAt(0)\n  If first != None\n    Probe.Report(1)\n  EndIf\n  Actor beyond = source.GetActorAt(9)\n  If beyond == None\n    Probe.Report(2)\n  EndIf\n  target.AddRefCollection(source)\n  Probe.Report(target.GetCount())\n  Probe.Report(target.Find(Probe.B()))\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Source"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(Quest, 7)) { ScriptType = "RefCollectionAlias" }));
        host.RegisterNative(new NativeId("Probe", "Target"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(Quest, 8)) { ScriptType = "RefCollectionAlias" }));
        host.RegisterNative(new NativeId("Probe", "A"), _ => PapyrusValue.FromObject(new EngineObjectReference(RefA)));
        host.RegisterNative(new NativeId("Probe", "B"), _ => PapyrusValue.FromObject(new EngineObjectReference(RefB)));
        Reports(host, reported);
        var resolver = Resolver();
        new CollectionAliasNativeAdapters(host, gate, resolver, key => new EngineObjectReference(key) { ScriptType = "Actor" }).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { 2, 1, 2, 2, 1 }, reported.ToArray());
        Assert.Equal(new[] { RefA, RefB }, resolver.Members(Quest, 8));
    }

    [Fact]
    public void TheMembersRoundTripThroughTheSceneStateAndALoadReplacesThem()
    {
        var saved = Resolver();
        saved.AddMember(Quest, 7, RefA);
        saved.AddMember(Quest, 7, RefB);
        saved.AddMember(Quest, 9, RefA);

        var sections = SceneStateSave.Sections([], saved);
        var read = SceneStateSave.Read(sections);
        var loaded = Resolver();
        loaded.AddMember(Quest, 3, "C3:Test.esm");
        SceneStateSave.Restore(read, null, loaded, null);

        Assert.Equal(new[] { RefA, RefB }, loaded.Members(Quest, 7));
        Assert.Equal(new[] { RefA }, loaded.Members(Quest, 9));
        Assert.Empty(loaded.Members(Quest, 3));
    }

    [Fact]
    public void ASaveWithoutCollectionsLeavesNoMembersAndAnEmptyResolverWritesNoSection()
    {
        Assert.Empty(SceneStateSave.Sections([], Resolver()));
        var loaded = Resolver();
        loaded.AddMember(Quest, 7, RefA);

        SceneStateSave.Restore(SceneStateSave.Deserialize("{\"version\":1,\"runs\":[],\"aliases\":[]}"), null, loaded, null);

        Assert.Empty(loaded.Members(Quest, 7));
    }

    [Theory]
    [InlineData("{\"version\":1,\"runs\":[],\"aliases\":[],\"collections\":{}}")]
    [InlineData("{\"version\":1,\"runs\":[],\"aliases\":[],\"collections\":[{\"quest\":\"Q\",\"alias\":1}]}")]
    [InlineData("{\"version\":1,\"runs\":[],\"aliases\":[],\"collections\":[{\"quest\":\"Q\",\"alias\":1,\"refs\":[\"\"]}]}")]
    [InlineData("{\"version\":1,\"runs\":[],\"aliases\":[],\"collections\":[{\"quest\":\"Q\",\"alias\":1,\"refs\":[\"A1:T.esm\",\"a1:t.esm\"]}]}")]
    [InlineData("{\"version\":1,\"runs\":[],\"aliases\":[],\"collections\":[{\"quest\":\"Q\",\"alias\":1,\"refs\":[]},{\"quest\":\"Q\",\"alias\":1,\"refs\":[]}]}")]
    public void AMalformedCollectionSectionIsRefusedBeforeAnythingIsApplied(string json)
    {
        Assert.Throws<FormatException>(() => SceneStateSave.Deserialize(json));
    }
}

public sealed class CombatNativeAdaptersTests : HostFixture
{
    private static readonly PapyrusOwnerId Npc = PapyrusOwnerId.ForPlacedReference("000800:Npcs.esp", "000A00");
    private static readonly NativeId IsDead = new("Actor", "IsDead");

    private sealed class FakeLife : IActorLifeSource
    {
        public Dictionary<PapyrusOwnerId, bool> Dead { get; } = new();

        public bool TryIsDead(PapyrusOwnerId owner, out bool dead) => Dead.TryGetValue(owner, out dead);
    }

    private static EvidenceGate Gate(string status) => TestHosts.Gate((CombatNativeAdapters.SystemKey, status));

    private static PapyrusValue Ref(PapyrusOwnerId owner) => PapyrusValue.FromObject(new EngineObjectReference(owner));

    private IScriptHost Host(HostKind kind, EvidenceGate gate, PapyrusValue receiver, string parameters = "", string arguments = "")
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Actor", null, $"Bool Function IsDead({parameters}) native"),
            TestHosts.Stub("ReceiverSource", null, "Actor Function Target() global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\nBool Function Run()\n  Actor target = ReceiverSource.Target()\n" +
                $"  Return target.IsDead({arguments})\nEndFunction\n")));
        host.RegisterNative(new NativeId("ReceiverSource", "Target"), _ => receiver);
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void IsDeadReadsTheReceiversLifeFromTheGardenSource(HostKind kind)
    {
        var life = new FakeLife();
        life.Dead[Npc] = true;
        var gate = Gate("ENGINE_POLICY");
        var host = Host(kind, gate, Ref(Npc));
        var report = new CombatNativeAdapters(host, gate, life).Bind();

        var result = Run(host);

        Assert.Equal(AdapterState.Bound, Assert.Single(report.Natives).State);
        Assert.Equal(1, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(PapyrusValueKind.Bool, result.Value.Kind);
        Assert.True(result.Value.Flag);

        life.Dead[Npc] = false;
        Assert.False(Run(host).Value.Flag);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnExistingIsDeadHandlerIsPreserved(HostKind kind)
    {
        var gate = Gate("ENGINE_POLICY");
        var host = Host(kind, gate, Ref(Npc));
        host.RegisterNative(IsDead, (_, _) => PapyrusValue.FromBool(true), NativeTargetKind.EngineObject);

        var report = new CombatNativeAdapters(host, gate, new FakeLife()).Bind();

        Assert.Equal(AdapterState.Conflict, Assert.Single(report.Natives).State);
        Assert.True(Run(host).Value.Flag);
    }

    [Theory]
    [MemberData(nameof(RefusalCases))]
    public void IsDeadRefusesWhatGardenCannotAnswer(HostKind kind, string name, string reason)
    {
        var (receiver, parameters, arguments) = name switch
        {
            "unknown-actor" => (Ref(PapyrusOwnerId.ForPlacedReference("000800:Npcs.esp", "000B00")), "", ""),
            "ownerless" => (PapyrusValue.FromObject(new EngineObjectReference("loose")), "", ""),
            "form-owner" => (Ref(PapyrusOwnerId.ForForm("000800:Npcs.esp")), "", ""),
            _ => (Ref(Npc), "Int aiExtra", "1"),
        };
        var life = new FakeLife();
        life.Dead[Npc] = true;
        var gate = Gate("ENGINE_POLICY");
        var host = Host(kind, gate, receiver, parameters, arguments);
        new CombatNativeAdapters(host, gate, life).Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Contains(reason, ((RadicleScriptHost)host).LastNativeFailure ?? string.Empty, StringComparison.Ordinal);
    }

    public static IEnumerable<object[]> RefusalCases()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            yield return new[] { host[0], "unknown-actor", "no actor state" };
            yield return new[] { host[0], "ownerless", "valid Garden owner" };
            yield return new[] { host[0], "form-owner", "owner kind" };
            yield return new[] { host[0], "extra", "extra argument" };
        }
    }
}

public class CompanionNpcScriptTests
{
    static ScriptAttachment Script(string name) => new(name, System.Array.Empty<ScriptValue>());

    [Fact]
    public void A_marker_without_the_companion_script_is_not_a_possible_companion()
    {
        Assert.False(CompanionNpcScript.IsPossibleCompanion(System.Array.Empty<ScriptAttachment>()));
        Assert.False(CompanionNpcScript.IsPossibleCompanion(new[] { Script("WorkshopNPCScript") }));
    }

    [Fact]
    public void The_companion_script_is_matched_by_name_in_any_case_among_other_scripts()
    {
        Assert.True(CompanionNpcScript.IsPossibleCompanion(new[] { Script("WorkshopNPCScript"), Script("companionactorscript") }));
    }
}

public sealed class CoreNativeAdaptersTests : HostFixture
{
    private IScriptHost Host(HostKind kind, EvidenceGate gate, string body) => Track(TestHosts.Create(kind, gate,
        TestHosts.Stub("Utility", null, "float Function GetCurrentGameTime() native global"),
        TestHosts.Stub("Game", null, "Function Warning(string asText) native global\nFunction Error(string asText) native global"),
        new ScriptSpec("Caller", $"Scriptname Caller\nFloat Function Run()\n  {body}\nEndFunction\n")));

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void NoClockStopsTheScriptInsteadOfAnsweringZero(HostKind kind)
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Host(kind, gate, "Return Utility.GetCurrentGameTime()");
        new CoreNativeAdapters(host, gate, () => null, () => null, _ => { }).Bind();

        var result = Run(host);

        Assert.False(result.Completed);
    }

    [Fact]
    public void TheRecordedRegistryHoldsTheCoreAndUnsupportedRows()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var registry = EvidenceRegistry.Load(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json"))));

        Assert.Equal(EvidenceStatus.EnginePolicy, registry.StatusFor(CoreNativeAdapters.SystemKey));
        Assert.Equal(EvidenceStatus.EnginePolicy, registry.StatusFor(UnsupportedNativeAdapters.SystemKey));
    }
}

public sealed class CrimeFactionNativeAdaptersTests : HostFixture
{
    private const string Receiver = "000AAA:Base.esm";
    private const string Faction = "000F01:Base.esm";

    private IScriptHost Host(HostKind kind, EvidenceGate gate, List<string> reported)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Faction"),
            TestHosts.Stub("Actor", null, "Faction Function GetCrimeFaction() native"),
            TestHosts.Stub("Source", null,
                "Actor Function Who() global native",
                "Function Report(Faction value) global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\nFunction Run()\n  Actor who = Source.Who()\n  Faction found = who.GetCrimeFaction()\n  Source.Report(found)\nEndFunction\n")));
        host.RegisterNative(new NativeId("Source", "Who"), _ => PapyrusValue.FromObject(new EngineObjectReference(Receiver)));
        host.RegisterNative(new NativeId("Source", "Report"), arguments =>
        {
            reported.Add(arguments[0].Reference is EngineObjectReference reference ? reference.Identity : "None");
            return PapyrusValue.None;
        });
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheCrimeFactionOfTheReceiverIsReturnedAsAFormKey(HostKind kind)
    {
        var asked = new List<string>();
        var reported = new List<string>();
        var gate = TestHosts.Gate((CrimeFactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, reported);
        var report = new CrimeFactionNativeAdapters(host, gate, (string key, out string? faction) => { asked.Add(key); faction = Faction; return true; }).Bind();

        var result = Run(host);

        Assert.Equal(1, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { Receiver }, asked.ToArray());
        Assert.Equal(new[] { Faction }, reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnActorWithNoCrimeFactionAnswersNone(HostKind kind)
    {
        var reported = new List<string>();
        var gate = TestHosts.Gate((CrimeFactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, reported);
        new CrimeFactionNativeAdapters(host, gate, (string key, out string? faction) => { faction = null; return true; }).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "None" }, reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUndecidableReceiverIsRefusedInsteadOfAnsweredNone(HostKind kind)
    {
        var reported = new List<string>();
        var gate = TestHosts.Gate((CrimeFactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, reported);
        new CrimeFactionNativeAdapters(host, gate, (string key, out string? faction) => { faction = null; return false; }).Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(reported);
    }

    private IScriptHost SetHost(HostKind kind, EvidenceGate gate, string who, string? faction)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Faction"),
            TestHosts.Stub("Actor", null, "Function SetCrimeFaction(Faction akFaction) native"),
            TestHosts.Stub("Source", null,
                "Actor Function Who() global native",
                "Faction Function Fac() global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\nFunction Run()\n  Actor target = Source.Who()\n  target.SetCrimeFaction(Source.Fac())\nEndFunction\n")));
        host.RegisterNative(new NativeId("Source", "Who"), _ => PapyrusValue.FromObject(new EngineObjectReference(who)));
        host.RegisterNative(new NativeId("Source", "Fac"), _ => faction is null ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(faction)));
        return host;
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SetCrimeFactionStoresTheFactionFormKeyForTheReceiver(HostKind kind)
    {
        var written = new List<(string Actor, string? Faction)>();
        var gate = TestHosts.Gate((CrimeFactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = SetHost(kind, gate, Receiver, Faction);
        var report = new CrimeFactionNativeAdapters(host, gate, (string key, out string? faction) => { faction = null; return true; }, (actor, faction) => written.Add((actor, faction))).Bind();

        var result = Run(host);

        Assert.Equal(2, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { (Receiver, (string?)Faction) }, written.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SetCrimeFactionWithNoneStoresReportsToNobody(HostKind kind)
    {
        var written = new List<(string Actor, string? Faction)>();
        var gate = TestHosts.Gate((CrimeFactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = SetHost(kind, gate, Receiver, null);
        new CrimeFactionNativeAdapters(host, gate, (string key, out string? faction) => { faction = null; return true; }, (actor, faction) => written.Add((actor, faction))).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { (Receiver, (string?)null) }, written.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SetCrimeFactionRefusesAReceiverThatIsNotAReferenceKeyAndStoresNothing(HostKind kind)
    {
        var written = new List<(string Actor, string? Faction)>();
        var gate = TestHosts.Gate((CrimeFactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = SetHost(kind, gate, "not-a-key", Faction);
        new CrimeFactionNativeAdapters(host, gate, (string key, out string? faction) => { faction = null; return true; }, (actor, faction) => written.Add((actor, faction))).Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(written);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void WithoutAWriteStoreSetCrimeFactionStaysUnbound(HostKind kind)
    {
        var gate = TestHosts.Gate((CrimeFactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = SetHost(kind, gate, Receiver, Faction);

        var report = new CrimeFactionNativeAdapters(host, gate, (string key, out string? faction) => { faction = null; return true; }).Bind();

        Assert.Equal(1, report.Bound);
        Assert.DoesNotContain(report.Natives, outcome => outcome.Family.Native.Equals(CrimeFactionNativeAdapters.SetFamily.Native));
    }
}

public sealed class CustomEventNativeAdaptersTests : HostFixture
{
    private static readonly ScriptSpec ObjectSpec = TestHosts.Stub("ScriptObject", null,
        "Function RegisterForCustomEvent(ScriptObject akSender, String asEventName) native",
        "Function UnregisterForCustomEvent(ScriptObject akSender, String asEventName) native",
        "Function SendCustomEvent(String asEvent, Var[] akArgs = None) native");

    private static readonly ScriptSpec EmitterSpec = new("Emitter",
        "Scriptname Emitter extends ScriptObject\n" +
        "CustomEvent Tick\n" +
        "Function Fire(Int aiValue)\n" +
        "  Var[] args = new Var[1]\n" +
        "  args[0] = aiValue\n" +
        "  SendCustomEvent(\"emitter_Tick\", args)\n" +
        "EndFunction\n" +
        "Function FireBare()\n" +
        "  SendCustomEvent(\"emitter_Tick\")\n" +
        "EndFunction\n");

    private static readonly ScriptSpec ListenerSpec = new("Listener",
        "Scriptname Listener extends ScriptObject\n" +
        "ScriptObject Property Sender Auto\n" +
        "Int Property Id Auto\n" +
        "Function Record(Int aiWho, Int aiValue) global native\n" +
        "Event OnInit()\n" +
        "  RegisterForCustomEvent(Sender, \"emitter_Tick\")\n" +
        "EndEvent\n" +
        "Event Emitter.Tick(Emitter akSender, Var[] akArgs)\n" +
        "  If akArgs\n" +
        "    Record(Id, akArgs[0] as Int)\n" +
        "  Else\n" +
        "    Record(Id, -1)\n" +
        "  EndIf\n" +
        "EndEvent\n" +
        "Function Quit()\n" +
        "  UnregisterForCustomEvent(Sender, \"emitter_Tick\")\n" +
        "EndFunction\n");

    private const string SenderKey = "Q9:Test.esm";

    private sealed record Rig(RadicleScriptHost Host, CustomEventRegistry Registry, ScriptInstance Emitter, List<(long Who, long Value)> Heard);

    private Rig Setup()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), ObjectSpec, EmitterSpec, ListenerSpec));
        var registry = new CustomEventRegistry();
        Assert.Equal(3, new CustomEventNativeAdapters(host, TestHosts.DefaultGate(), registry).Bind().Bound);
        var heard = new List<(long, long)>();
        host.RegisterNative(new NativeId("Listener", "Record"), arguments =>
        {
            heard.Add((arguments[0].Integer, arguments[1].Integer));
            return PapyrusValue.None;
        });
        var emitter = host.Attach("Emitter", owner: PapyrusOwnerId.ForForm(SenderKey));
        Assert.True(host.Initialize(emitter).Completed, emitter.Failure);
        return new Rig(host, registry, emitter, heard);
    }

    private static ScriptInstance Listen(Rig rig, int id)
    {
        var listener = rig.Host.Attach("Listener", new Dictionary<string, PapyrusValue>
        {
            ["Sender"] = PapyrusValue.FromObject(new EngineObjectReference(SenderKey)),
            ["Id"] = PapyrusValue.FromInt(id),
        });
        Assert.True(rig.Host.Initialize(listener).Completed, listener.Failure);
        return listener;
    }

    [Fact]
    public void RegisteringAddsTheReceiverAndUnregisteringRemovesIt()
    {
        var rig = Setup();
        var listener = Listen(rig, 1);

        Assert.Same(listener, Assert.Single(rig.Registry.ReceiversOf(SenderKey, "emitter_tick")));
        Assert.True(rig.Host.RunEvent(listener, "Quit").Completed);
        Assert.Empty(rig.Registry.ReceiversOf(SenderKey, "emitter_Tick"));
    }

    [Fact]
    public void ASenderIsTheSameFromAFormOwnerAndFromABareIdentity()
    {
        var owner = PapyrusOwnerId.ForForm(SenderKey);

        Assert.Equal(CustomEventNativeAdapters.SenderKey(PapyrusValue.FromObject(new EngineObjectReference(owner))),
            CustomEventNativeAdapters.SenderKey(PapyrusValue.FromObject(new EngineObjectReference(SenderKey))));
    }

    [Fact]
    public void ASentEventIsQueuedInsideTheNativeAndReachesEveryReceiverOnceWithItsArgs()
    {
        var rig = Setup();
        Listen(rig, 1);
        Listen(rig, 2);

        Assert.True(rig.Host.RunEvent(rig.Emitter, "Fire", PapyrusValue.FromInt(7)).Completed);
        Assert.Empty(rig.Heard);
        Assert.Equal(1, rig.Registry.Pending);

        Assert.Equal(2, rig.Registry.Drain(rig.Host));
        Assert.Equal(new[] { (1L, 7L), (2L, 7L) }, rig.Heard);
        Assert.Equal(0, rig.Registry.Pending);
        Assert.Equal(2, rig.Registry.Delivered);

        Assert.Equal(0, rig.Registry.Drain(rig.Host));
        Assert.Equal(2, rig.Heard.Count);
    }

    [Fact]
    public void ASendWithoutAnArgumentArrayStillDelivers()
    {
        var rig = Setup();
        Listen(rig, 1);

        Assert.True(rig.Host.RunEvent(rig.Emitter, "FireBare").Completed);
        Assert.Equal(1, rig.Registry.Drain(rig.Host));
        Assert.Equal(new[] { (1L, -1L) }, rig.Heard);
    }

    [Fact]
    public void AnUnregisteredReceiverGetsNothingEvenWhenItLeftAfterTheSend()
    {
        var rig = Setup();
        var leaver = Listen(rig, 1);
        Listen(rig, 2);

        Assert.True(rig.Host.RunEvent(rig.Emitter, "Fire", PapyrusValue.FromInt(3)).Completed);
        Assert.True(rig.Host.RunEvent(leaver, "Quit").Completed);
        Assert.Equal(1, rig.Registry.Drain(rig.Host));
        Assert.Equal(new[] { (2L, 3L) }, rig.Heard);
    }

    [Fact]
    public void ASendWithNoReceiversIsCountedAndDoesNotThrow()
    {
        var rig = Setup();

        Assert.True(rig.Host.RunEvent(rig.Emitter, "Fire", PapyrusValue.FromInt(1)).Completed);
        Assert.Equal(0, rig.Registry.Drain(rig.Host));
        Assert.Equal(1, rig.Registry.NoReceivers);
        Assert.Empty(rig.Heard);
    }

    [Fact]
    public void ADetachedReceiverIsSkippedAndTheOthersStillHearTheEvent()
    {
        var rig = Setup();
        var gone = Listen(rig, 1);
        Listen(rig, 2);
        Assert.True(rig.Host.RunEvent(rig.Emitter, "Fire", PapyrusValue.FromInt(5)).Completed);

        gone.Detached = true;

        Assert.Equal(1, rig.Registry.Drain(rig.Host));
        Assert.Equal(new[] { (2L, 5L) }, rig.Heard);
    }

    [Fact]
    public void AReceiverThatAReattachedCellBringsBackKeepsItsRegistration()
    {
        var rig = Setup();
        var parked = Listen(rig, 1);

        parked.Detached = true;
        Assert.True(rig.Host.RunEvent(rig.Emitter, "Fire", PapyrusValue.FromInt(1)).Completed);
        Assert.Equal(0, rig.Registry.Drain(rig.Host));
        parked.Detached = false;
        Assert.True(rig.Host.RunEvent(rig.Emitter, "Fire", PapyrusValue.FromInt(2)).Completed);

        Assert.Equal(1, rig.Registry.Drain(rig.Host));
        Assert.Equal(new[] { (1L, 2L) }, rig.Heard);
    }

    [Fact]
    public void ADiscardedReceiverIsPrunedAtTheNextDrain()
    {
        var rig = Setup();
        var discarded = Listen(rig, 1);
        rig.Host.Discard(discarded);
        Assert.True(rig.Host.RunEvent(rig.Emitter, "Fire", PapyrusValue.FromInt(1)).Completed);

        Assert.Equal(0, rig.Registry.Drain(rig.Host));

        Assert.Empty(rig.Registry.ReceiversOf(SenderKey, "emitter_Tick"));
        discarded.Detached = false;
        Assert.Empty(rig.Registry.ReceiversOf(SenderKey, "emitter_Tick"));
    }

    [Fact]
    public void AReceiverThatDoesNotDeclareTheHandlerIsCountedAsFailedNotThrown()
    {
        var rig = Setup();
        var stranger = rig.Host.Attach("Emitter", owner: PapyrusOwnerId.ForForm("Q7:Test.esm"));
        Assert.True(rig.Host.Initialize(stranger).Completed);
        rig.Registry.Register(stranger, SenderKey, "emitter_Tick");

        Assert.True(rig.Host.RunEvent(rig.Emitter, "Fire", PapyrusValue.FromInt(1)).Completed);
        Assert.Equal(1, rig.Registry.Drain(rig.Host));
        Assert.Equal(1, rig.Registry.Failed);
    }

    [Fact]
    public void ClearDropsTheQueuedSends()
    {
        var rig = Setup();
        Listen(rig, 1);
        Assert.True(rig.Host.RunEvent(rig.Emitter, "Fire", PapyrusValue.FromInt(1)).Completed);

        rig.Registry.Clear();

        Assert.Equal(0, rig.Registry.Drain(rig.Host));
        Assert.Empty(rig.Heard);
    }

    [Fact]
    public void ForgetAllDropsEveryReceiver()
    {
        var rig = Setup();
        Listen(rig, 1);

        rig.Registry.ForgetAll();

        Assert.Empty(rig.Registry.ReceiversOf(SenderKey, "emitter_Tick"));
    }

    [Fact]
    public void AliasesAndDynamicReferencesOfOneBaseFormAreDistinctSenders()
    {
        static string Key(PapyrusOwnerId owner) => CustomEventNativeAdapters.SenderKey(PapyrusValue.FromObject(new EngineObjectReference(owner)));

        Assert.NotEqual(Key(PapyrusOwnerId.ForQuestAlias("Q9:Test.esm", 1)), Key(PapyrusOwnerId.ForQuestAlias("Q9:Test.esm", 2)));
        Assert.NotEqual(Key(PapyrusOwnerId.ForDynamicReference("B:Test.esm", "a")), Key(PapyrusOwnerId.ForDynamicReference("B:Test.esm", "b")));
        Assert.NotEqual(Key(PapyrusOwnerId.ForQuestAlias("Q9:Test.esm", 1)), Key(PapyrusOwnerId.ForForm("Q9:Test.esm")));
        Assert.Equal("R:Test.esm", Key(PapyrusOwnerId.ForPlacedReference("B:Test.esm", "R:Test.esm")));
        Assert.Equal("Q9:Test.esm", Key(PapyrusOwnerId.ForForm("Q9:Test.esm")));
    }

    [Fact]
    public void AFullQueueRefusesTheSendByNameInsteadOfDroppingIt()
    {
        var rig = Setup();
        Listen(rig, 1);
        for (var i = 0; i < CustomEventRegistry.Capacity; ++i)
            Assert.True(rig.Registry.SendCustom(PapyrusValue.FromObject(rig.Emitter), "emitter_Tick", PapyrusValue.None));

        var result = rig.Host.RunEvent(rig.Emitter, "Fire", PapyrusValue.FromInt(1));

        Assert.False(result.Completed, result.Message);
        Assert.Contains("emitter_Tick", result.Message + rig.Host.LastNativeFailure, StringComparison.Ordinal);
        Assert.Equal(CustomEventRegistry.Capacity, rig.Registry.Pending);
    }
}

public sealed class EnableNativeAdaptersTests : HostFixture
{
    private sealed class EnableHost(List<(string Key, bool Enabled)> calls) : IEnableNativeHost
    {
        public void SetEnabled(string reference, bool enabled) => calls.Add((reference, enabled));
        public bool CanDelete => false;
        public void DeleteReference(string reference) => throw new InvalidOperationException();
        public bool CanQueryEnabled => false;
        public bool IsEnabled(string reference) => throw new InvalidOperationException();
        public bool CanResolveAlias => false;
        public string? ResolveAlias(string quest, int aliasId) => null;
    }

    private static readonly PapyrusOwnerId Volume = PapyrusOwnerId.ForPlacedReference("000800:Base.esp", "000A00");

    private static PapyrusValue Ref(PapyrusOwnerId owner) => PapyrusValue.FromObject(new EngineObjectReference(owner));

    private IScriptHost Host(HostKind kind, EvidenceGate gate, PapyrusValue receiver, string body)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null,
                "Function Enable(bool abFadeIn = false) native\n" +
                "Function Disable(bool abFadeOut = false) native\n" +
                "Function EnableNoWait(bool abFadeIn = false) native\n" +
                "Function DisableNoWait(bool abFadeOut = false) native\n" +
                "Function Delete() native"),
            TestHosts.Stub("ReceiverSource", null, "ObjectReference Function Target() global native"),
            new ScriptSpec("Caller",
                $"Scriptname Caller\nFunction Run()\n  ObjectReference target = ReceiverSource.Target()\n  {body}\nEndFunction\n")));
        host.RegisterNative(new NativeId("ReceiverSource", "Target"), _ => receiver);
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void EnableAndDisableWriteTheStateKeyedByTheReference(HostKind kind)
    {
        var calls = new List<(string Key, bool Enabled)>();
        var gate = TestHosts.Gate((EnableNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Ref(Volume), "target.Disable()\n  target.EnableNoWait(True)\n  target.Disable(True)\n  target.Enable()");
        var report = new EnableNativeAdapters(host, gate, new EnableHost(calls)).Bind();

        var result = Run(host);

        Assert.Equal(4, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { ("000A00", false), ("000A00", true), ("000A00", false), ("000A00", true) }, calls.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DisableLeavesTheReferenceDisabled(HostKind kind)
    {
        var states = new Dictionary<string, bool>();
        var gate = TestHosts.Gate((EnableNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Ref(Volume), "target.Enable()\n  target.DisableNoWait()");
        new EnableNativeAdapters(host, gate, (key, enabled) => states[key] = enabled).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.False(states["000A00"]);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AScriptPropertyHoldingTheBareReferenceKeyIsTheSameTarget(HostKind kind)
    {
        var calls = new List<(string Key, bool Enabled)>();
        var gate = TestHosts.Gate((EnableNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, PapyrusValue.FromObject(new EngineObjectReference("000A00:Base.esp")), "target.Enable()");
        new EnableNativeAdapters(host, gate, (key, enabled) => calls.Add((key, enabled))).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { ("000A00:Base.esp", true) }, calls.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnIdentityThatIsNotAReferenceKeyIsRefusedAndWritesNothing(HostKind kind)
    {
        var calls = new List<(string Key, bool Enabled)>();
        var gate = TestHosts.Gate((EnableNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, PapyrusValue.FromObject(new EngineObjectReference("no-colon")), "target.Enable()");
        new EnableNativeAdapters(host, gate, (key, enabled) => calls.Add((key, enabled))).Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(calls);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnprovenGateStillBindsTheNatives(HostKind kind)
    {
        var gate = TestHosts.Gate((EnableNativeAdapters.SystemKey, "UNPROVEN"));
        var host = Host(kind, gate, Ref(Volume), "target.Enable()");

        var report = new EnableNativeAdapters(host, gate, (_, _) => { }).Bind();

        Assert.Equal(4, report.Bound);
        Assert.All(report.Natives, outcome => Assert.Equal(AdapterState.Bound, outcome.State));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DeleteRemovesTheReferenceThroughTheDeleteSeam(HostKind kind)
    {
        var deleted = new List<string>();
        var gate = TestHosts.Gate((EnableNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Ref(Volume), "target.Delete()");
        var report = new EnableNativeAdapters(host, gate, (_, _) => { }, deleted.Add).Bind();

        var result = Run(host);

        Assert.Equal(5, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "000A00" }, deleted.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DeleteWithoutASeamIsNotBoundAndTheScriptIsRefused(HostKind kind)
    {
        var gate = TestHosts.Gate((EnableNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Ref(Volume), "target.Delete()");
        var report = new EnableNativeAdapters(host, gate, (_, _) => { }).Bind();

        var result = Run(host);

        Assert.Equal(4, report.Bound);
        Assert.False(result.Completed, TestHosts.Describe(host, result));
    }
}

public sealed class EventRegistrationNativeAdaptersTests : HostFixture
{
    private static readonly ScriptSpec ObjectSpec = TestHosts.Stub("ScriptObject", null,
        "Bool Function RegisterForRemoteEvent(ScriptObject akSender, String asEventName) native",
        "Function UnregisterForRemoteEvent(ScriptObject akSender, String asEventName) native",
        "Function RegisterForPlayerSleep() native",
        "Function UnregisterForPlayerSleep() native");

    private static readonly ScriptSpec ListenerSpec = new("Listener",
        "Scriptname Listener extends ScriptObject\n" +
        "ScriptObject Property Sender Auto\n" +
        "Bool Property Registered Auto\n" +
        "Event OnInit()\n" +
        "  Registered = RegisterForRemoteEvent(Sender, \"OnCripple\")\n" +
        "  RegisterForPlayerSleep()\n" +
        "EndEvent\n" +
        "Function Quit()\n" +
        "  UnregisterForRemoteEvent(Sender, \"OnCripple\")\n" +
        "EndFunction\n");

    [Fact]
    public void RegisteringIsRecordedAndAnsweredAndUnregisteringRemovesIt()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), ObjectSpec, ListenerSpec));
        var registrations = new EventRegistrations();
        Assert.Equal(14, new EventRegistrationNativeAdapters(host, TestHosts.DefaultGate(), registrations).Bind().Bound);
        var listener = host.Attach("Listener", new Dictionary<string, PapyrusValue> { ["Sender"] = PapyrusValue.FromObject(new EngineObjectReference("000014:Fallout4.esm")) });

        Assert.True(host.Initialize(listener).Completed, listener.Failure);
        Assert.True(host.TryReadScalarProperty(listener, "Registered", out var registered));
        Assert.Equal(true, registered);
        Assert.Equal(2, registrations.Count);
        Assert.Equal("000014:Fallout4.esm|OnCripple", Assert.Single(registrations.Of("RemoteEvent")).Filter);

        Assert.True(host.RunEvent(listener, "Quit").Completed);
        Assert.Empty(registrations.Of("RemoteEvent"));
        Assert.Single(registrations.Of("PlayerSleep"));
    }
}

public sealed class EvidenceAndNativeSetTests : HostFixture
{
    private static readonly (string Key, string Status)[] PolicyRows =
    {
        (EvidenceKeys.Frames, "ENGINE_POLICY"),
        (EvidenceKeys.Return, "ENGINE_POLICY"),
        (EvidenceKeys.Parameters, "ENGINE_POLICY"),
        (EvidenceKeys.NativeTarget, "ENGINE_POLICY"),
        (EvidenceKeys.OnInitBarrier, "ENGINE_POLICY"),
        (EvidenceKeys.EventDuringOnInit, "APPROXIMATED"),
        (EvidenceKeys.SchedulerBudget, "ENGINE_POLICY"),
        (EvidenceKeys.Host, "ENGINE_POLICY"),
        (EvidenceKeys.FailClosed, "ENGINE_POLICY"),
        (EvidenceKeys.Assignment, "PROVEN"),
        (EvidenceKeys.Arithmetic, "PROVEN"),
        (EvidenceKeys.Types, "PROVEN"),
        (EvidenceKeys.Dispatch, "PROVEN"),
        (EvidenceKeys.Arrays, "PROVEN"),
        (EvidenceKeys.Structs, "PROVEN"),
        (EvidenceKeys.Waits, "UNPROVEN"),
    };

    private static readonly (string Key, string Status)[] NativeRows =
    {
        (NativeSet.NotificationKey, "ENGINE_POLICY"),
        (NativeSet.MessageBoxKey, "ENGINE_POLICY"),
    };

    private static EvidenceRegistry Registry(params (string Key, string Status)[] rows)
    {
        var entries = rows.Select(row => $"{{\"key\":\"{row.Key}\",\"status\":\"{row.Status}\"}}");
        return EvidenceRegistry.Load($"{{\"schema\":\"{EvidenceRegistry.SchemaName}\",\"rows\":[{string.Join(",", entries)}]}}");
    }

    private static EvidenceGate Synthetic() => new(Registry(PolicyRows));

    private static EvidenceGate NativeGate() => TestHosts.Gate(NativeRows);

    [Fact]
    public void TheRecordedRegistryGatesTheEvidenceRows()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var path = Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json");
        var registry = EvidenceRegistry.Load(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)));

        Assert.Equal(EvidenceStatus.Unproven, registry.StatusFor(EvidenceKeys.Assignment));
        Assert.Equal(EvidenceStatus.Unproven, registry.StatusFor(EvidenceKeys.Arithmetic));
        Assert.Equal(EvidenceStatus.EnginePolicy, registry.StatusFor(EvidenceKeys.Frames));
        Assert.Equal(EvidenceStatus.EnginePolicy, registry.StatusFor(EvidenceKeys.OnInitBarrier));
        Assert.Equal(EvidenceStatus.Approximated, registry.StatusFor(EvidenceKeys.EventDuringOnInit));
        Assert.Equal(EvidenceStatus.Approximated, registry.StatusFor(EvidenceKeys.Waits));
    }

    [Fact]
    public void TheRegistryRejectsAForeignSchema()
    {
        Assert.Throws<FormatException>(() => EvidenceRegistry.Load("{\"schema\":\"other\",\"rows\":[{\"key\":\"a\",\"status\":\"PROVEN\"}]}"));
        Assert.Throws<FormatException>(() => EvidenceRegistry.Load("{\"schema\":\"garden.papyrus.evidence-registry\",\"rows\":[{\"key\":\"a\",\"status\":\"MAYBE\"}]}"));
    }

    [Fact]
    public void TheGateAllowsProvenAndPolicyAndCountsApproximations()
    {
        var gate = Synthetic();

        Assert.Equal(GateOutcome.Allowed, gate.Gate(EvidenceKeys.Frames).Outcome);
        Assert.Equal(GateOutcome.Allowed, gate.Gate(EvidenceKeys.Assignment).Outcome);
        Assert.Equal(GateOutcome.Approximated, gate.Gate(EvidenceKeys.EventDuringOnInit).Outcome);
        Assert.Equal(1, gate.ApproximationCount);
        Assert.Equal(0, gate.StopCount);
    }

    [Fact]
    public void BaseNativesAreBoundAndGated()
    {
        var gate = NativeGate();
        var natives = new NativeSet(gate);
        natives.BindBaseSet();

        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Debug", null,
                "Function Trace(String asMessage) global native",
                "Function Notification(String asMessage) global native",
                "Function MessageBox(String asMessage) global native"),
            TestHosts.Stub("Caller", null, "Function Run()\n  Debug.Notification(\"hello\")\nEndFunction\n")));
        natives.Install(host);
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(2, natives.Count);
        Assert.Equal(new[] { "notification: hello" }, natives.Traces);
        Assert.Equal(new NativeId("Debug", "MessageBox"), natives.Descriptors[0].Native);
        Assert.All(natives.Descriptors, descriptor => Assert.False(string.IsNullOrWhiteSpace(descriptor.EvidenceKey)));
    }

    [Fact]
    public void EveryNativeMustDeclareItsEvidenceKey()
    {
        var natives = new NativeSet(NativeGate());

        Assert.Throws<ArgumentException>(() =>
            natives.Bind(NativeSet.DebugNotification, NativeTargetKind.Static, "",
                _ => PapyrusValue.None));
        Assert.Equal(0, natives.Count);
    }

    [Fact]
    public void AnUnboundNativeIsRefusedAndCounted()
    {
        var natives = new NativeSet(NativeGate());
        natives.BindBaseSet();

        Assert.Throws<InvalidOperationException>(() => natives.Invoke(new NativeId("Game", "GetPlayer"), Array.Empty<PapyrusValue>()));
        Assert.Equal(1, natives.Refusals);
    }

    [Fact]
    public void ValuesKeepTheirKindAndRenderInvariantly()
    {
        Assert.Equal(PapyrusValueKind.None, PapyrusValue.None.Kind);
        Assert.Equal("7", PapyrusValue.FromInt(7).ToString());
        Assert.Equal("1.5", PapyrusValue.FromFloat(1.5).ToString());
        Assert.Equal("True", PapyrusValue.FromBool(true).ToString());
        Assert.Equal("text", PapyrusValue.FromString("text").ToString());
    }
}

public sealed class EvidenceGateDecisionTests
{
    private static EvidenceGate Gate(params (string Key, string Status)[] rows)
    {
        var entries = new List<string>();
        foreach (var (key, status) in rows)
        {
            entries.Add($"{{\"key\":\"{key}\",\"status\":\"{status}\"}}");
        }
        return new EvidenceGate(EvidenceRegistry.Load(
            $"{{\"schema\":\"{EvidenceRegistry.SchemaName}\",\"rows\":[{string.Join(",", entries)}]}}"));
    }

    [Fact]
    public void ProvenAndPolicyKeysAreAllowedWithoutCounting()
    {
        var gate = Gate(("p", "PROVEN"), ("e", "ENGINE_POLICY"));

        Assert.Equal(new GateDecision(GateOutcome.Allowed, "p", EvidenceStatus.Proven, "proven"), gate.Gate("p"));
        Assert.Equal(new GateDecision(GateOutcome.Allowed, "e", EvidenceStatus.EnginePolicy, "a deliberate Garden decision"), gate.Gate("e"));
        Assert.Equal(0, gate.StopCount);
        Assert.Equal(0, gate.ApproximationCount);
    }

    [Fact]
    public void AnUnprovenKeyIsAllowedAndCountedAsAStopPerCall()
    {
        var gate = Gate(("u", "UNPROVEN"));

        var first = gate.Gate("u");
        gate.Gate("u");

        Assert.Equal(new GateDecision(GateOutcome.Allowed, "u", EvidenceStatus.Unproven, "the behavior is unproven; allowed and counted"), first);
        Assert.True(first.Allowed);
        Assert.Equal(2, gate.StopCount);
        Assert.Equal(2, gate.Stops["u"]);
        Assert.Equal(0, gate.ApproximationCount);
    }

    [Fact]
    public void AContradictedKeyIsAllowedAndCountedWithItsOwnReason()
    {
        var gate = Gate(("c", "CONTRADICTED"));

        var decision = gate.Gate("c");

        Assert.Equal(new GateDecision(GateOutcome.Allowed, "c", EvidenceStatus.Contradicted,
            "the measurement contradicts the hypothesis this relies on; allowed and counted"), decision);
        Assert.Equal(1, gate.StopCount);
        Assert.Equal(1, gate.Stops["c"]);
    }

    [Fact]
    public void AKeyWithNoRowIsAllowedAsUnprovenAndCountedUnderItsName()
    {
        var gate = Gate(("p", "PROVEN"));

        var decision = gate.Gate("missing");

        Assert.Equal(new GateDecision(GateOutcome.Allowed, "missing", EvidenceStatus.Unproven,
            "the evidence registry has no row for this key; allowed and counted"), decision);
        Assert.Equal(1, gate.StopCount);
        Assert.Equal(new Dictionary<string, int> { ["missing"] = 1 }, gate.Stops);
    }

    [Fact]
    public void ApproximationsAreCountedPerKeyAndNeverAsStops()
    {
        var gate = Gate(("a", "APPROXIMATED"), ("b", "APPROXIMATED"));

        var decision = gate.Gate("a");
        gate.Gate("a");
        gate.Gate("b");

        Assert.Equal(new GateDecision(GateOutcome.Approximated, "a", EvidenceStatus.Approximated,
            "Garden implements this only in part and reports every reliance"), decision);
        Assert.True(decision.Allowed);
        Assert.Equal(3, gate.ApproximationCount);
        Assert.Equal(2, gate.Approximations["a"]);
        Assert.Equal(1, gate.Approximations["b"]);
        Assert.Equal(0, gate.StopCount);
        Assert.Empty(gate.Stops);
    }

    [Fact]
    public void AnInternalProbeCanReadAnApproximationWithoutCountingIt()
    {
        var gate = Gate(("a", "APPROXIMATED"));

        var decision = gate.Gate("a", countApproximation: false);

        Assert.Equal(GateOutcome.Approximated, decision.Outcome);
        Assert.Equal(0, gate.ApproximationCount);
        Assert.Empty(gate.Approximations);
    }

    [Fact]
    public void OnlyAStoppedDecisionIsNotAllowed()
    {
        Assert.True(new GateDecision(GateOutcome.Allowed, "k", EvidenceStatus.Proven, "r").Allowed);
        Assert.True(new GateDecision(GateOutcome.Approximated, "k", EvidenceStatus.Approximated, "r").Allowed);
        Assert.False(new GateDecision(GateOutcome.Stopped, "k", EvidenceStatus.Contradicted, "r").Allowed);
    }
}

public sealed class EvidenceRegistryLoadTests
{
    private static string Json(string rows) => $"{{\"schema\":\"{EvidenceRegistry.SchemaName}\",\"rows\":{rows}}}";

    private static string Row(string key, string status) => $"{{\"key\":\"{key}\",\"status\":\"{status}\"}}";

    [Theory]
    [InlineData("null", "the evidence registry was empty")]
    [InlineData("[]", "the evidence registry must be a JSON object")]
    [InlineData("\"text\"", "the evidence registry must be a JSON object")]
    [InlineData("{\"rows\":[]}", "the evidence registry schema must be garden.papyrus.evidence-registry")]
    [InlineData("{\"schema\":\"garden.papyrus.evidence-registry\"}", "the evidence registry must carry a rows array")]
    [InlineData("{\"schema\":\"garden.papyrus.evidence-registry\",\"rows\":{}}", "the evidence registry must carry a rows array")]
    [InlineData("{\"schema\":\"garden.papyrus.evidence-registry\",\"rows\":[]}", "the evidence registry has no rows")]
    [InlineData("{\"schema\":\"garden.papyrus.evidence-registry\",\"rows\":[1,\"x\",[]]}", "the evidence registry has no rows")]
    [InlineData("{\"schema\":\"garden.papyrus.evidence-registry\",\"rows\":[{\"status\":\"PROVEN\"}]}", "an evidence row has no key")]
    [InlineData("{\"schema\":\"garden.papyrus.evidence-registry\",\"rows\":[{\"key\":\"a\"}]}", "unknown evidence status ")]
    [InlineData("{\"schema\":\"garden.papyrus.evidence-registry\",\"rows\":[{\"key\":\"a\",\"status\":\"proven\"}]}", "unknown evidence status proven")]
    public void ALoadThatCannotBuildARegistryNamesWhatIsWrong(string json, string message)
    {
        var error = Assert.Throws<FormatException>(() => EvidenceRegistry.Load(json));

        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void TextThatIsNotJsonIsWrappedWithItsParseError()
    {
        var error = Assert.Throws<FormatException>(() => EvidenceRegistry.Load("{"));

        Assert.Equal("the evidence registry is not valid JSON", error.Message);
        Assert.IsAssignableFrom<JsonException>(error.InnerException);
    }

    [Fact]
    public void EveryStatusNameMapsToItsStatus()
    {
        var registry = EvidenceRegistry.Load(Json("[" + string.Join(",",
            Row("p", "PROVEN"), Row("u", "UNPROVEN"), Row("c", "CONTRADICTED"), Row("a", "APPROXIMATED"), Row("e", "ENGINE_POLICY")) + "]"));

        Assert.Equal(5, registry.Count);
        Assert.Equal(EvidenceStatus.Proven, registry.StatusFor("p"));
        Assert.Equal(EvidenceStatus.Unproven, registry.StatusFor("u"));
        Assert.Equal(EvidenceStatus.Contradicted, registry.StatusFor("c"));
        Assert.Equal(EvidenceStatus.Approximated, registry.StatusFor("a"));
        Assert.Equal(EvidenceStatus.EnginePolicy, registry.StatusFor("e"));
    }

    [Fact]
    public void ARowThatIsNotAnObjectIsSkippedAndTheLastDuplicateKeyWins()
    {
        var registry = EvidenceRegistry.Load(Json("[7," + Row("k", "PROVEN") + ",\"x\"," + Row("k", "CONTRADICTED") + "]"));

        Assert.Equal(1, registry.Count);
        Assert.Equal(EvidenceStatus.Contradicted, registry.StatusFor("k"));
    }

    [Fact]
    public void KeysCompareOrdinallyAndAnAbsentKeyHasNoStatus()
    {
        var registry = EvidenceRegistry.Load(Json("[" + Row("Key", "PROVEN") + "]"));

        Assert.True(registry.Has("Key"));
        Assert.False(registry.Has("key"));
        Assert.True(registry.TryStatus("Key", out var status));
        Assert.Equal(EvidenceStatus.Proven, status);
        Assert.False(registry.TryStatus("key", out var absent));
        Assert.Equal(default, absent);
        var error = Assert.Throws<KeyNotFoundException>(() => registry.StatusFor("key"));
        Assert.Equal("the evidence registry has no row for key", error.Message);
    }
}

public sealed class FactionNativeAdaptersTests : HostFixture
{
    private const string Player = "000014:Base.esm";
    private const string Faction = "000F01:Base.esm";

    private IScriptHost Host(HostKind kind, EvidenceGate gate, string receiver, PapyrusValue faction, string body, List<int>? reported = null)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Faction"),
            TestHosts.Stub("Actor", null,
                "int Function GetFactionRank(Faction akFaction) native",
                "bool Function IsInFaction(Faction akFaction) native",
                "Function SetFactionRank(Faction akFaction, int aiRank) native",
                "Function RemoveFromFaction(Faction akFaction) native"),
            TestHosts.Stub("Source", null,
                "Actor Function Who() global native",
                "Faction Function Which() global native",
                "Function Report(int value) global native",
                "Function ReportFlag(bool value) global native"),
            new ScriptSpec("Caller",
                $"Scriptname Caller\nFunction Run()\n  Actor who = Source.Who()\n  Faction f = Source.Which()\n  {body}\nEndFunction\n")));
        host.RegisterNative(new NativeId("Source", "Who"), _ => PapyrusValue.FromObject(new EngineObjectReference(receiver)));
        host.RegisterNative(new NativeId("Source", "Which"), _ => faction);
        host.RegisterNative(new NativeId("Source", "Report"), arguments =>
        {
            reported?.Add((int)arguments[0].Integer);
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Source", "ReportFlag"), arguments =>
        {
            reported?.Add(arguments[0].Flag ? 1 : 0);
            return PapyrusValue.None;
        });
        return host;
    }

    private static PapyrusValue Bare(string key) => PapyrusValue.FromObject(new EngineObjectReference(key));

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private static FactionNativeAdapters Adapters(IScriptHost host, EvidenceGate gate, List<string> log, Dictionary<string, int> ranks, IActorFactions? actors = null) =>
        new(host, gate, key => key == Player, key => ranks.GetValueOrDefault(key, -1),
            (key, rank) => { log.Add($"set {key} {rank}"); ranks[key] = rank; return true; },
            key => { log.Add("leave " + key); ranks[key] = -1; return true; }, actors);

    private const string Npc = "000A00:Base.esm";
    private const string AddToFactionBody = "if (!who.IsInFaction(f))\n    who.SetFactionRank(f, 0)\n  endif";

    private sealed class FakeActors(Dictionary<string, int>? ranks = null) : IActorFactions
    {
        public Dictionary<string, int> Ranks { get; } = ranks ?? [];

        public List<string> Log { get; } = [];

        public bool Unreadable { get; init; }

        public int? Rank(string actor, string faction) => Unreadable ? null : Ranks.GetValueOrDefault($"{actor} {faction}", -1);

        public void SetRank(string actor, string faction, int rank)
        {
            Log.Add($"set {actor} {faction} {rank}");
            Ranks[$"{actor} {faction}"] = rank;
        }

        public void Leave(string actor, string faction)
        {
            Log.Add($"leave {actor} {faction}");
            Ranks[$"{actor} {faction}"] = -1;
        }
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANonPlayerWriteGoesToTheActorStoreAndLeavesThePlayerStoreAlone(HostKind kind)
    {
        var log = new List<string>();
        var actors = new FakeActors();
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Npc, Bare(Faction), AddToFactionBody + "\n  who.SetFactionRank(f, 3)\n  who.RemoveFromFaction(f)");
        var report = Adapters(host, gate, log, [], actors).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { $"set {Npc} {Faction} 0", $"set {Npc} {Faction} 3", $"leave {Npc} {Faction}" }, actors.Log.ToArray());
        Assert.Empty(log);
        Assert.All(report.Natives, outcome => Assert.Contains("saved overlay", outcome.Reason, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANonPlayerReadsRankAndMembershipFromTheActorStore(HostKind kind)
    {
        var reported = new List<int>();
        var actors = new FakeActors(new() { [$"{Npc} {Faction}"] = 4 });
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Npc, Bare(Faction),
            "Source.Report(who.GetFactionRank(f))\n  Source.ReportFlag(who.IsInFaction(f))\n  who.RemoveFromFaction(f)\n  Source.Report(who.GetFactionRank(f))\n  Source.ReportFlag(who.IsInFaction(f))", reported);
        Adapters(host, gate, [], [], actors).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { 4, 1, -1, 0 }, reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void JoiningAFactionTheNonPlayerAlreadyHasKeepsItsRank(HostKind kind)
    {
        var actors = new FakeActors(new() { [$"{Npc} {Faction}"] = 4 });
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Npc, Bare(Faction), AddToFactionBody);
        Adapters(host, gate, [], [], actors).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(actors.Log);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANonPlayerWhoseBaseFactionsAreUnreadableIsRefusedAndNothingIsWritten(HostKind kind)
    {
        var actors = new FakeActors { Unreadable = true };
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Npc, Bare(Faction), AddToFactionBody);
        Adapters(host, gate, [], [], actors).Bind();

        var result = Run(host);

        Assert.False(result.Completed);
        Assert.Empty(actors.Log);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ThePlayerNeverReachesTheActorStoreWhenOneIsBound(HostKind kind)
    {
        var log = new List<string>();
        var actors = new FakeActors();
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Player, Bare(Faction), AddToFactionBody + "\n  who.SetFactionRank(f, 2)");
        Adapters(host, gate, log, [], actors).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { $"set {Faction} 0", $"set {Faction} 2" }, log.ToArray());
        Assert.Empty(actors.Log);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANonPlayerWithoutAnActorStoreIsStillRefused(HostKind kind)
    {
        var log = new List<string>();
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Npc, Bare(Faction), "who.RemoveFromFaction(f)");
        var report = Adapters(host, gate, log, []).Bind();

        var result = Run(host);

        Assert.False(result.Completed);
        Assert.Empty(log);
        Assert.All(report.Natives, outcome => Assert.Contains("other actors are refused", outcome.Reason, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SetRankAndRemoveReachTheStoreForThePlayer(HostKind kind)
    {
        var log = new List<string>();
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Player, Bare(Faction), "who.SetFactionRank(f, 2)\n  who.RemoveFromFaction(f)");
        var report = Adapters(host, gate, log, []).Bind();

        var result = Run(host);

        Assert.Equal(4, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { $"set {Faction} 2", $"leave {Faction}" }, log.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void RankAndMembershipAnswerFromTheStoreAndNonMembersAreMinusOne(HostKind kind)
    {
        var reported = new List<int>();
        var ranks = new Dictionary<string, int> { [Faction] = 3 };
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Player, Bare(Faction),
            "Source.Report(who.GetFactionRank(f))\n  Source.ReportFlag(who.IsInFaction(f))\n  who.RemoveFromFaction(f)\n  Source.Report(who.GetFactionRank(f))\n  Source.ReportFlag(who.IsInFaction(f))", reported);
        Adapters(host, gate, [], ranks).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { 3, 1, -1, 0 }, reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AFormOwnerIsTheSameFactionAsItsBareKey(HostKind kind)
    {
        var log = new List<string>();
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Player, PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Faction))), "who.SetFactionRank(f, 0)");
        Adapters(host, gate, log, []).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { $"set {Faction} 0" }, log.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANonPlayerReceiverIsRefusedAndTheStoreIsUntouched(HostKind kind)
    {
        var log = new List<string>();
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, "000AAA:Base.esm", Bare(Faction), "who.SetFactionRank(f, 1)");
        Adapters(host, gate, log, []).Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(log);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANegativeRankIsRefusedAndTheStoreIsUntouched(HostKind kind)
    {
        var log = new List<string>();
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Player, Bare(Faction), "who.SetFactionRank(f, -1)");
        Adapters(host, gate, log, []).Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(log);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AFactionThatIsNotAFormKeyIsRefusedAndTheStoreIsUntouched(HostKind kind)
    {
        var log = new List<string>();
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Player, Bare("no-colon"), "who.SetFactionRank(f, 1)");
        Adapters(host, gate, log, []).Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(log);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnprovenGateStillBindsTheNatives(HostKind kind)
    {
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "UNPROVEN"));
        var host = Host(kind, gate, Player, Bare(Faction), "who.SetFactionRank(f, 1)");

        var report = Adapters(host, gate, [], []).Bind();

        Assert.Equal(4, report.Bound);
        Assert.All(report.Natives, outcome => Assert.Equal(AdapterState.Bound, outcome.State));
        Assert.DoesNotContain(report.Natives, outcome => outcome.Family.Native.Function == "AddToFaction");
    }

    private const string RealActor =
        "Scriptname Actor\n" +
        "int Function GetFactionRank(Faction akFaction) native\n" +
        "bool Function IsInFaction(Faction akFaction) native\n" +
        "Function SetFactionRank(Faction akFaction, int aiRank) native\n" +
        "Function AddToFaction(Faction akFaction)\n" +
        "\tif (!IsInFaction(akFaction))\n" +
        "\t\tSetFactionRank(akFaction, 0)\n" +
        "\tendif\n" +
        "EndFunction\n";

    [Fact]
    public void TheRealActorAddToFactionBodyRunsOnAnEngineHandleThroughIsInFactionAndSetFactionRank()
    {
        var actors = new FakeActors();
        var reported = new List<int>();
        var gate = TestHosts.Gate((FactionNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Faction"),
            new ScriptSpec("Actor", RealActor),
            TestHosts.Stub("Source", null, "Actor Function Who() global native", "Faction Function Which() global native", "Function Report(int value) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n  Actor who = Source.Who()\n  Faction f = Source.Which()\n  who.AddToFaction(f)\n  Source.Report(who.GetFactionRank(f))\n  who.SetFactionRank(f, 4)\n  who.AddToFaction(f)\n  Source.Report(who.GetFactionRank(f))\nEndFunction\n")));
        host.RegisterNative(new NativeId("Source", "Who"), _ => PapyrusValue.FromObject(new EngineObjectReference(Npc) { ScriptType = FormScriptTypes.For("ACHR") }));
        host.RegisterNative(new NativeId("Source", "Which"), _ => Bare(Faction));
        host.RegisterNative(new NativeId("Source", "Report"), arguments => { reported.Add((int)arguments[0].Integer); return PapyrusValue.None; });
        Adapters(host, gate, [], [], actors).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { $"set {Npc} {Faction} 0", $"set {Npc} {Faction} 4" }, actors.Log.ToArray());
        Assert.Equal(new[] { 0, 4 }, reported.ToArray());
    }
}

public sealed class FormLookupNativeAdaptersTests : HostFixture
{
    private static readonly ScriptSpec FormSpec = TestHosts.Stub("Form");
    private static readonly ScriptSpec GameSpec = TestHosts.Stub("Game", null, "Form Function GetFormFromFile(Int aiFormID, String asFilename) global native");
    private static readonly ScriptSpec GlobalSpec = TestHosts.Stub("GlobalVariable", "Form",
        "Float Function GetValue() native",
        "Function SetValue(Float afNewValue) native",
        "Float Function Mod(Float afHowMuch) native");

    private static readonly ScriptSpec UserSpec = new("FormUser",
        "Scriptname FormUser\n" +
        "Int Property Found = -1 Auto\n" +
        "GlobalVariable Property Gv Auto\n" +
        "Float Property Value Auto\n" +
        "Event OnInit()\n" +
        "  Form f = Game.GetFormFromFile(0x0002058E, \"Fallout4.esm\")\n" +
        "  If f != None\n" +
        "    Found = 1\n" +
        "  Else\n" +
        "    Found = 0\n" +
        "  EndIf\n" +
        "  If Gv != None\n" +
        "    Value = Gv.GetValue()\n" +
        "  EndIf\n" +
        "EndEvent\n");

    private static readonly ScriptSpec CastSpec = new("CastUser",
        "Scriptname CastUser\n" +
        "Float Property Value Auto\n" +
        "Event OnInit()\n" +
        "  GlobalVariable g = Game.GetFormFromFile(0x00000123, \"Fallout4.esm\") as GlobalVariable\n" +
        "  Value = g.GetValue()\n" +
        "EndEvent\n");

    private static readonly ScriptSpec StructUserSpec = new("StructUser",
        "Scriptname StructUser\n" +
        "Struct Row\n" +
        "  GlobalVariable Gv\n" +
        "EndStruct\n" +
        "Row[] Property Rows Auto\n" +
        "Float Property Value Auto\n" +
        "Event OnInit()\n" +
        "  Value = Rows[0].Gv.GetValue()\n" +
        "EndEvent\n");

    [Fact]
    public void AnObjectMemberOfAStructInAnArrayIsTypedSoItsNativesAreFound()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, GameSpec, GlobalSpec, StructUserSpec));
        new FormLookupNativeAdapters(host, TestHosts.DefaultGate(), key => (key, "GLOB"), _ => 3.0).Bind();
        var row = PapyrusValue.FromStruct(new Dictionary<string, PapyrusValue> { ["Gv"] = PapyrusValue.FromObject(new EngineObjectReference("000100:Fallout4.esm")) });
        var instance = host.Attach("StructUser", new Dictionary<string, PapyrusValue> { ["Rows"] = PapyrusValue.FromArray(new[] { row }) });

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Value", out var value));
        Assert.Equal(3f, value);
    }

    private static readonly ScriptSpec SparseStructSpec = new("SparseStructUser",
        "Scriptname SparseStructUser\n" +
        "Struct Row\n" +
        "  Float Given\n" +
        "  Float LeftOut = 0.5\n" +
        "  GlobalVariable Unset\n" +
        "EndStruct\n" +
        "Row[] Property Rows Auto\n" +
        "Float Property Value Auto\n" +
        "Bool Property Empty Auto\n" +
        "Event OnInit()\n" +
        "  Value = Rows[0].Given + Rows[0].LeftOut\n" +
        "  Empty = Rows[0].Unset == None\n" +
        "EndEvent\n");

    [Fact]
    public void AStructMemberTheRecordLeftOutReadsItsScriptDefault()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, GameSpec, GlobalSpec, SparseStructSpec));
        var row = PapyrusValue.FromStruct(new Dictionary<string, PapyrusValue> { ["Given"] = PapyrusValue.FromFloat(2) });
        var instance = host.Attach("SparseStructUser", new Dictionary<string, PapyrusValue> { ["Rows"] = PapyrusValue.FromArray(new[] { row }) });

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Value", out var value));
        Assert.True(host.TryReadScalarProperty(instance, "Empty", out var empty));
        Assert.Equal(2.5f, value);
        Assert.Equal(true, empty);
    }

    [Fact]
    public void GetFormFromFileMasksTheLoadIndexAndReturnsNoneForMissingRecords()
    {
        var caller = new ScriptSpec("LookupCaller", "Scriptname LookupCaller\n" +
            "Bool Property Found Auto\nBool Property Missing Auto\n" +
            "Event OnInit()\n" +
            "  Found = (Game.GetFormFromFile(0x12000123, \"Test.esm\") as GlobalVariable) != None\n" +
            "  Missing = Game.GetFormFromFile(0x00000456, \"Missing.esm\") == None\n" +
            "EndEvent\n");
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, FormSpec, GameSpec, GlobalSpec, caller));
        var requested = new List<string>();
        new FormLookupNativeAdapters(host, gate, key =>
        {
            requested.Add(key);
            return key == "000123:Test.esm" ? (key, "GLOB") : null;
        }, _ => null).Bind();
        var instance = host.Attach("LookupCaller", new Dictionary<string, PapyrusValue>());

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Found", out var found));
        Assert.True(host.TryReadScalarProperty(instance, "Missing", out var missing));
        Assert.Equal(true, found);
        Assert.Equal(true, missing);
        Assert.Equal(new[] { "000123:Test.esm", "000456:Missing.esm" }, requested);
    }

    private static readonly ScriptSpec SetterSpec = new("SetterUser",
        "Scriptname SetterUser\n" +
        "GlobalVariable Property Gv Auto\n" +
        "Float Property Value Auto\n" +
        "Event OnInit()\n" +
        "  Gv.SetValue(6.5)\n" +
        "  Value = Gv.GetValue()\n" +
        "EndEvent\n");

    [Fact]
    public void GlobalVariableSetValueIsKeptAndReadBackByGetValue()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, GameSpec, GlobalSpec, SetterSpec));
        var live = new Dictionary<string, double>();
        new FormLookupNativeAdapters(host, TestHosts.DefaultGate(), key => (key, "GLOB"), key => live.TryGetValue(key, out var held) ? held : 1.0, (key, value) => live[key] = value).Bind();
        var instance = host.Attach("SetterUser", new Dictionary<string, PapyrusValue> { ["Gv"] = PapyrusValue.FromObject(new EngineObjectReference("000100:Fallout4.esm")) });

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Value", out var value));
        Assert.Equal(6.5f, value);
        Assert.Equal(6.5, live["000100:Fallout4.esm"]);
    }

    private static readonly ScriptSpec ModSpec = new("ModUser",
        "Scriptname ModUser\n" +
        "GlobalVariable Property Gv Auto\n" +
        "Float Property First Auto\n" +
        "Float Property Second Auto\n" +
        "Event OnInit()\n" +
        "  Gv.SetValue(2.0)\n" +
        "  First = Gv.Mod(3.5)\n" +
        "  Second = Gv.GetValue()\n" +
        "EndEvent\n");

    [Fact]
    public void GlobalVariableSetValueAndModImmediatelySyncLiveConditionState()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, GameSpec, GlobalSpec, ModSpec));
        var live = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var globKey = new Radicle.Interop.FormKey("Fallout4.esm", 0x000100);
        var store = new OpenCommonwealth.Services.Papyrus.LiveState.LiveStateStore
        {
            GlobalOverlay = key => live.TryGetValue(key.ToString(), out var held) ? held : null,
        };
        store.PrimeGlobals(new[] { globKey }, _ => 1.0);
        var conditionState = new OpenCommonwealth.Services.Papyrus.LiveState.StoreLiveState(store, _ => null);

        Assert.Equal(1.0, conditionState.GlobalValue(globKey));

        new FormLookupNativeAdapters(host, TestHosts.DefaultGate(), key => (key, "GLOB"),
            key => live.TryGetValue(key, out var held) ? held : 1.0,
            (key, value) => live[key] = value).Bind();
        var instance = host.Attach("ModUser", new Dictionary<string, PapyrusValue> { ["Gv"] = PapyrusValue.FromObject(new EngineObjectReference("000100:Fallout4.esm")) });

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "First", out var first));
        Assert.True(host.TryReadScalarProperty(instance, "Second", out var second));
        Assert.Equal(5.5f, first);
        Assert.Equal(5.5f, second);
        Assert.Equal(5.5, conditionState.GlobalValue(globKey));
    }

    private static readonly ScriptSpec QuestSpec = TestHosts.Stub("Quest", "Form");

    private static readonly ScriptSpec FollowersLikeSpec = new("FollowersLike",
        "Scriptname FollowersLike extends Quest\n" +
        "Int Property Marker = 7 Auto\n");

    private static readonly ScriptSpec ScriptCastSpec = new("ScriptCastUser",
        "Scriptname ScriptCastUser\n" +
        "Int Property Got Auto\n" +
        "Event OnInit()\n" +
        "  FollowersLike q = Game.GetFormFromFile(0x0289E4, \"Fallout4.esm\") as FollowersLike\n" +
        "  Got = q.Marker\n" +
        "EndEvent\n");

    [Fact]
    public void AFormCastToTheScriptAttachedToItReadsItsProperties()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, QuestSpec, FollowersLikeSpec, GameSpec, ScriptCastSpec));
        new FormLookupNativeAdapters(host, TestHosts.DefaultGate(), key => (key, "QUST"), _ => null).Bind();
        host.Attach("FollowersLike", owner: PapyrusOwnerId.ForForm("0289E4:Fallout4.esm"));
        var instance = host.Attach("ScriptCastUser");

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Got", out var got));
        Assert.Equal(7, got);
    }

    private static readonly ScriptSpec OtherLikeSpec = new("OtherLike",
        "Scriptname OtherLike extends Quest\n");

    [Fact]
    public void AFormWithSeveralAttachedScriptsCastsToAnyOfThem()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, QuestSpec, OtherLikeSpec, FollowersLikeSpec, GameSpec, ScriptCastSpec));
        new FormLookupNativeAdapters(host, TestHosts.DefaultGate(), key => (key, "QUST"), _ => null).Bind();
        host.Attach("OtherLike", owner: PapyrusOwnerId.ForForm("0289E4:Fallout4.esm"));
        host.Attach("FollowersLike", owner: PapyrusOwnerId.ForForm("0289E4:Fallout4.esm"));
        var instance = host.Attach("ScriptCastUser");

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Got", out var got));
        Assert.Equal(7, got);
    }

    private static readonly ScriptSpec CallingFollowersSpec = new("CallingFollowersLike",
        "Scriptname CallingFollowersLike extends Quest\n" +
        "Int Property Marker = 7 Auto\n" +
        "Int Function Twice(Int n)\n" +
        "  Return n * 2\n" +
        "EndFunction\n");

    private static readonly ScriptSpec CallUserSpec = new("CallUser",
        "Scriptname CallUser\n" +
        "Int Property Got Auto\n" +
        "Event OnInit()\n" +
        "  CallingFollowersLike q = Game.GetFormFromFile(0x0289E4, \"Fallout4.esm\") as CallingFollowersLike\n" +
        "  Got = q.Twice(4)\n" +
        "EndEvent\n");

    [Fact]
    public void AScriptFunctionCalledOnAFormWithOneAttachedScriptRuns()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, QuestSpec, CallingFollowersSpec, GameSpec, CallUserSpec));
        new FormLookupNativeAdapters(host, TestHosts.DefaultGate(), key => (key, "QUST"), _ => null).Bind();
        host.Attach("CallingFollowersLike", owner: PapyrusOwnerId.ForForm("0289E4:Fallout4.esm"));
        var instance = host.Attach("CallUser");

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Got", out var got));
        Assert.Equal(8, got);
    }

    [Fact]
    public void AScriptFunctionCalledOnAFormWithSeveralAttachedScriptsRunsTheCastScript()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, QuestSpec, OtherLikeSpec, CallingFollowersSpec, GameSpec, CallUserSpec));
        new FormLookupNativeAdapters(host, TestHosts.DefaultGate(), key => (key, "QUST"), _ => null).Bind();
        host.Attach("OtherLike", owner: PapyrusOwnerId.ForForm("0289E4:Fallout4.esm"));
        host.Attach("CallingFollowersLike", owner: PapyrusOwnerId.ForForm("0289E4:Fallout4.esm"));
        var instance = host.Attach("CallUser");

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Got", out var got));
        Assert.Equal(8, got);
    }

    [Fact]
    public void AFormCastToItsScriptTypeKeepsTheEngineIdentity()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, GameSpec, GlobalSpec, CastSpec));
        new FormLookupNativeAdapters(host, TestHosts.DefaultGate(), key => (key, "GLOB"), _ => 4.0).Bind();
        var instance = host.Attach("CastUser");

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Value", out var value));
        Assert.Equal(4f, value);
    }

    private static readonly ScriptSpec QuestTwiceSpec = TestHosts.Stub("Quest", "Form", "Int Function Twice(Int n)\n  Return n * 2\nEndFunction");

    private static readonly ScriptSpec QuestLikeSpec = new("QuestLike",
        "Scriptname QuestLike extends Quest\n" +
        "Int Function Twice(Int n)\n" +
        "  Return n * 3\n" +
        "EndFunction\n");

    private static readonly ScriptSpec QuestCastSpec = new("QuestCastUser",
        "Scriptname QuestCastUser\n" +
        "Int Property Got Auto\n" +
        "Event OnInit()\n" +
        "  Quest q = Game.GetFormFromFile(0x0289E4, \"Fallout4.esm\") as Quest\n" +
        "  Got = q.Twice(4)\n" +
        "EndEvent\n");

    [Fact]
    public void ACastToANativeTypeDoesNotSwapForAScriptThatExtendsIt()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, QuestTwiceSpec, QuestLikeSpec, OtherLikeSpec, GameSpec, QuestCastSpec));
        new FormLookupNativeAdapters(host, TestHosts.DefaultGate(), key => (key, "QUST"), _ => null).Bind();
        host.Attach("QuestLike", owner: PapyrusOwnerId.ForForm("0289E4:Fallout4.esm"));
        host.Attach("OtherLike", owner: PapyrusOwnerId.ForForm("0289E4:Fallout4.esm"));
        var instance = host.Attach("QuestCastUser");

        var result = host.Initialize(instance);
        Assert.False(result.Completed);
        Assert.Contains("the VM stopped with status FunctionNotFound (Twice) after the native Game.GetFormFromFile answered 0289E4:Fallout4.esm (untyped handle: the scripts QuestLike, OtherLike are attached", result.Message);
    }

    [Fact]
    public void ACastToADiscardedScriptDoesNotResolveIt()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, QuestSpec, FollowersLikeSpec, GameSpec, ScriptCastSpec));
        new FormLookupNativeAdapters(host, TestHosts.DefaultGate(), key => (key, "QUST"), _ => null).Bind();
        host.Discard(host.Attach("FollowersLike", owner: PapyrusOwnerId.ForForm("0289E4:Fallout4.esm")));
        var instance = host.Attach("ScriptCastUser");

        var result = host.Initialize(instance);
        Assert.True(result.Completed, result.Message);
        Assert.True(host.TryReadScalarProperty(instance, "Got", out var got));
        Assert.Equal(0, got);
        Assert.Contains(host.UnboundNatives, native => native.Script == "None" && native.Function == "Marker");
    }

    private static readonly ScriptSpec UntypedCallSpec = new("UntypedCallUser",
        "Scriptname UntypedCallUser\n" +
        "Int Property Got Auto\n" +
        "Event OnInit()\n" +
        "  CallingFollowersLike q = Game.GetFormFromFile(0x0289E4, \"Fallout4.esm\") as CallingFollowersLike\n" +
        "  Got = q.Twice(4)\n" +
        "EndEvent\n");

    [Fact]
    public void AScriptFunctionCalledOnAFormWithSeveralAttachedScriptsNamesTheUntypedHandle()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, QuestSpec, OtherLikeSpec, FollowersLikeSpec, CallingFollowersSpec, GameSpec, UntypedCallSpec));
        new FormLookupNativeAdapters(host, TestHosts.DefaultGate(), key => (key, "QUST"), _ => null).Bind();
        host.Attach("OtherLike", owner: PapyrusOwnerId.ForForm("0289E4:Fallout4.esm"));
        host.Attach("FollowersLike", owner: PapyrusOwnerId.ForForm("0289E4:Fallout4.esm"));
        var instance = host.Attach("UntypedCallUser");

        var result = host.Initialize(instance);
        Assert.False(result.Completed);
        Assert.Contains("FunctionNotFound", result.Message);
        Assert.Contains("answered 0289E4:Fallout4.esm (untyped handle: the scripts OtherLike, FollowersLike are attached", result.Message);
    }

    private RadicleScriptHost Host(Func<string, (string Key, string? Signature)?> resolve, Func<string, double?> global)
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), FormSpec, GameSpec, GlobalSpec, UserSpec));
        Assert.Equal(2, new FormLookupNativeAdapters(host, TestHosts.DefaultGate(), resolve, global).Bind().Bound);
        return host;
    }

    private static ScriptInstance User(RadicleScriptHost host, bool withGlobal = false) => host.Attach("FormUser",
        withGlobal ? new Dictionary<string, PapyrusValue> { ["Gv"] = PapyrusValue.FromObject(new EngineObjectReference("000100:Fallout4.esm")) } : null);

    [Fact]
    public void AFormTheRecordsHoldComesBackAsAReference()
    {
        string? asked = null;
        var host = Host(key => { asked = key; return (key, "GLOB"); }, _ => 2.5);
        var instance = User(host, withGlobal: true);

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.Equal("02058E:Fallout4.esm", asked);
        Assert.True(host.TryReadScalarProperty(instance, "Found", out var found));
        Assert.Equal(1, found);
        Assert.True(host.TryReadScalarProperty(instance, "Value", out var value));
        Assert.Equal(2.5f, value);
    }

    [Fact]
    public void AFormTheRecordsLackComesBackAsNone()
    {
        var host = Host(_ => null, _ => null);
        var instance = User(host);

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Found", out var found));
        Assert.Equal(0, found);
    }

    [Fact]
    public void AGlobalThatIsNotInTheRecordsStopsInsteadOfAnsweringZero()
    {
        var host = Host(key => (key, "GLOB"), _ => null);
        var instance = User(host, withGlobal: true);

        Assert.False(host.Initialize(instance).Completed);
        Assert.Contains("000100:Fallout4.esm", instance.Failure);
    }
}

public sealed class FreshnessRulesTests
{
    private static ScriptCacheManifest Manifest(IReadOnlyList<string>? stats) =>
        new(ScriptCacheManifest.CurrentFormatVersion, RadiclePin.Repository, RadiclePin.Commit, RadiclePin.AbiVersion, "data", 0, 0, 0, 0,
            Array.Empty<string>(), Array.Empty<ScriptCacheEntry>(), LoadOrderPluginStats: stats);

    [Fact]
    public void TheThreeRulesKeepTheirOwnMissingValueDirections()
    {
        Assert.True(PluginStamp.Mismatch("abc", null));
        Assert.True(PluginStamp.Mismatch("abc", ""));
        Assert.False(PluginStamp.Mismatch(null, "abc"));
        Assert.False(PluginStamp.Mismatch("", "abc"));
        Assert.False(PluginStamp.Mismatch("ABC", "abc"));
        Assert.True(PluginStamp.Mismatch("abd", "abc"));

        var done = new StageProgressData(10, 10, 0, false) { Fingerprint = "fp" };
        Assert.True(StageProgress.IsComplete(done, "fp"));
        Assert.False(StageProgress.IsComplete(done, null));
        Assert.False(StageProgress.IsComplete(done, ""));
        Assert.False(StageProgress.IsComplete(done with { Fingerprint = "" }, "fp"));
        Assert.False(StageProgress.IsComplete(done, "FP"));
        Assert.False(StageProgress.IsComplete(done with { Running = true }, "fp"));
        Assert.False(StageProgress.IsComplete(done with { Failed = 1 }, "fp"));
        Assert.False(StageProgress.IsComplete(done with { Scope = "one" }, "fp"));
        Assert.False(StageProgress.IsComplete(done with { Done = 9 }, "fp"));
        Assert.False(StageProgress.IsComplete(null, "fp"));

        Assert.False(Manifest(null).MatchesPluginStats(Array.Empty<string>()));
        Assert.True(Manifest(Array.Empty<string>()).MatchesPluginStats(Array.Empty<string>()));
    }

    [Fact]
    public void TheScriptManifestStatLineIsThePluginStampLine()
    {
        var dir = Directory.CreateTempSubdirectory("freshness-rules-");
        try
        {
            var present = Path.Combine(dir.FullName, "Mod.ESP");
            File.WriteAllBytes(present, new byte[7]);
            var missing = Path.Combine(dir.FullName, "Gone.esp");
            foreach (var path in new[] { present, missing })
                Assert.Equal(PluginStamp.Line(PluginStamp.Stat(Path.GetFileName(path), path)),
                    Assert.Single(ScriptCacheBuilder.PluginStatLines(new[] { path })));
            Assert.Equal("gone.esp|-1|0", ScriptCacheBuilder.PluginStatLines(new[] { missing })[0]);
        }
        finally { dir.Delete(true); }
    }
}

public sealed class GameTimersSaveTests : HostFixture
{
    private static readonly PapyrusOwnerId OwnerA = PapyrusOwnerId.ForPlacedReference("00002A:Test.esm", "0000A1:Test.esm");
    private static readonly PapyrusOwnerId OwnerB = PapyrusOwnerId.ForPlacedReference("00002A:Test.esm", "0000B2:Test.esm");

    private IScriptHost NewHost() => Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(),
        TestHosts.Stub("ScriptObject", null),
        new ScriptSpec("Plain", "Scriptname Plain extends ScriptObject\n")));

    private static ScriptTimers Table() => new(ScriptTimers.GameTimeHandlerName);

    private static IReadOnlyDictionary<string, byte[]> Section(string json) => new Dictionary<string, byte[]> { [GameTimersSave.SectionName] = Encoding.UTF8.GetBytes(json) };

    [Fact]
    public void AGameTimerSavedBeforeIsRestoredOntoTheLiveInstanceWithItsRemainingHoursAndFiresOnce()
    {
        var host = NewHost();
        var instance = host.Attach("Plain", null, OwnerA);
        var before = Table();
        Assert.True(before.Start(instance, 5, 7));
        before.Advance(2);
        var sections = GameTimersSave.Sections(before);
        var read = OpenCommonwealth.Services.GeSaveContainer.Read(OpenCommonwealth.Services.GeSaveContainer.Write(sections));
        Assert.Equal(OpenCommonwealth.Services.GeSaveStatus.Ok, read.Status);

        var after = Table();
        var dropped = GameTimersSave.Restore(GameTimersSave.Read(read.Sections)!, host.Instances, after);
        Assert.Equal(sections[GameTimersSave.SectionName], GameTimersSave.Sections(after)[GameTimersSave.SectionName]);

        Assert.Equal(0, dropped);
        Assert.Equal(new[] { (instance, 7, 3.0) }, after.Scheduled);
        Assert.Empty(after.Advance(2.9));
        Assert.Equal(new[] { (instance, 7) }, after.Advance(0.2));
        Assert.Empty(after.Advance(10));
    }

    [Fact]
    public void ALoadReplacesTheRunningTimersAndAnEntryWhoseScriptIsNotLiveIsDropped()
    {
        var host = NewHost();
        var live = host.Attach("Plain", null, OwnerA);
        var gone = host.Attach("Plain", null, OwnerB);
        var before = Table();
        before.Start(live, 4, 1);
        before.Start(gone, 6, 2);
        var sections = GameTimersSave.Sections(before);
        host.Discard(gone);
        var running = Table();
        running.Start(live, 1, 9);

        var dropped = GameTimersSave.Restore(GameTimersSave.Read(sections)!, host.Instances, running);

        Assert.Equal(1, dropped);
        Assert.Equal(new[] { (live, 1, 4.0) }, running.Scheduled);
    }

    [Fact]
    public void AnEmptyTableWritesASectionThatClearsTheRunningTimersOnLoad()
    {
        var host = NewHost();
        var running = Table();
        running.Start(host.Attach("Plain", null, OwnerA), 1, 3);

        GameTimersSave.Restore(GameTimersSave.Read(GameTimersSave.Sections(Table()))!, host.Instances, running);

        Assert.Equal(0, running.Count);
    }

    [Fact]
    public void AScriptWithNoOwnerIsNotSaved()
    {
        var host = NewHost();
        var table = Table();
        table.Start(host.Attach("Plain"), 2, 1);

        Assert.Empty(GameTimersSave.Capture(table));
    }

    [Fact]
    public void ASaveWithoutTheSectionReadsAsNothingToRestore()
    {
        Assert.Null(GameTimersSave.Read(new Dictionary<string, byte[]>()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"timers\":[]}")]
    [InlineData("{\"version\":2,\"timers\":[]}")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":1,\"timers\":{}}")]
    [InlineData("{\"version\":1,\"timers\":[1]}")]
    [InlineData("{\"version\":1,\"timers\":[{\"owner\":\"o\",\"script\":\"S\",\"id\":1}]}")]
    [InlineData("{\"version\":1,\"timers\":[{\"owner\":\"o\",\"script\":\"S\",\"id\":1,\"remaining\":-1}]}")]
    [InlineData("{\"version\":1,\"timers\":[{\"owner\":\"\",\"script\":\"S\",\"id\":1,\"remaining\":1}]}")]
    [InlineData("{\"version\":1,\"timers\":[{\"owner\":\"o\",\"script\":\"S\",\"id\":\"x\",\"remaining\":1}]}")]
    [InlineData("{\"version\":1,\"timers\":[{\"owner\":\"o\",\"script\":\"S\",\"id\":1,\"remaining\":1},{\"owner\":\"o\",\"script\":\"S\",\"id\":1,\"remaining\":2}]}")]
    [InlineData("{\"version\":1,\"version\":1,\"timers\":[]}")]
    public void MalformedOrDuplicateDataIsRefusedAsAFormatErrorBeforeAnythingIsApplied(string json)
    {
        Assert.Throws<FormatException>(() => GameTimersSave.Read(Section(json)));
    }

    [Fact]
    public void MoreTimersThanTheTableHoldsIsRefused()
    {
        var entries = string.Join(",", Enumerable.Range(0, ScriptTimers.Capacity + 1).Select(i => $"{{\"owner\":\"o\",\"script\":\"S\",\"id\":{i},\"remaining\":1}}"));

        Assert.Throws<FormatException>(() => GameTimersSave.Read(Section($"{{\"version\":1,\"timers\":[{entries}]}}")));
    }
}

public sealed class HostFailureNamingTests : HostFixture
{
    private static readonly ScriptSpec GoneSpec = TestHosts.Stub("Gone", null, "Function Vanish() global native");

    private static readonly ScriptSpec NeedySpec = new("Needy",
        "Scriptname Needy\n" +
        "Event OnInit()\n" +
        "  Gone.Vanish()\n" +
        "EndEvent\n");

    private static readonly ScriptSpec HolderSpec = new("HolderScript",
        "Scriptname HolderScript\n" +
        "Int Property Counter = 7 Auto\n");

    private static readonly ScriptSpec ReaderSpec = new("Reader",
        "Scriptname Reader\n" +
        "HolderScript Property Holder Auto\n" +
        "Int Property Seen Auto\n" +
        "Event OnInit()\n" +
        "  Seen = Holder.Counter\n" +
        "EndEvent\n");

    private const string HolderKey = "Q1:Test.esm";

    private RadicleScriptHost Host(params ScriptSpec[] specs) =>
        (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), specs));

    private static ScriptInstance Reader(RadicleScriptHost host) => host.Attach("Reader",
        new Dictionary<string, PapyrusValue> { ["Holder"] = PapyrusValue.FromObject(new EngineObjectReference(HolderKey)) });

    [Fact]
    public void AnUnboundNativeNamesItselfInTheInitFailure()
    {
        var host = Host(GoneSpec, NeedySpec);
        var instance = host.Attach("Needy");

        var result = host.Initialize(instance);
        Assert.False(result.Completed);
        Assert.Contains("Needy", result.Message);
        Assert.Contains("Gone.Vanish", result.Message);
        Assert.Equal(ScriptLifecycle.Failed, instance.Lifecycle);
        Assert.Contains("FunctionNotFound (Gone.Vanish)", instance.Failure);
    }

    [Fact]
    public void ARegisteredNativeLetsTheSameScriptInitialize()
    {
        var host = Host(GoneSpec, NeedySpec);
        host.RegisterNative(new NativeId("Gone", "Vanish"), _ => PapyrusValue.None);
        var instance = host.Attach("Needy");

        Assert.True(host.Initialize(instance).Completed);
    }

    [Fact]
    public void AnEngineHandlePropertyReadsTheScriptAttachedToThatForm()
    {
        var host = Host(HolderSpec, ReaderSpec);
        var holder = host.Attach("HolderScript", null, PapyrusOwnerId.ForForm(HolderKey));
        Assert.True(host.Initialize(holder).Completed);
        var reader = Reader(host);

        Assert.True(host.Initialize(reader).Completed, reader.Failure);
        Assert.True(host.TryReadScalarProperty(reader, "Seen", out var seen));
        Assert.Equal(7, seen);
    }

    [Fact]
    public void AnEngineHandlePropertyWithNoAttachedScriptNamesTheProperty()
    {
        var host = Host(HolderSpec, ReaderSpec);
        var reader = Reader(host);

        Assert.False(host.Initialize(reader).Completed);
        Assert.Contains("Counter", reader.Failure);
        Assert.Contains(HolderKey, reader.Failure);
    }
}

public class HostObjectTableIdentityTests
{
    private const string PlayerRef = "000014:Fallout4.esm";

    private sealed class TestTypeMetadata : IHostTypeMetadata
    {
        public bool ScriptInherits(string script, string required) => script == "Actor" && required == "ObjectReference";
        public string? StructMemberType(string structType, string member) => null;
    }

    private static EngineObjectReference Placed() =>
        new(PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", PlayerRef));

    [Fact]
    public void ReferenceIdentitiesIncludeDynamicOwnersButExcludeFormsAndUnknownKeys()
    {
        var table = new HostObjectTable();
        var dynamicOwner = PapyrusOwnerId.ForDynamicReference("000007:Fallout4.esm", "hazard-1");
        table.Describe(new EngineObjectReference(dynamicOwner));
        table.Describe(new EngineObjectReference(PapyrusOwnerId.ForForm("000008:Fallout4.esm")));

        Assert.True(table.ContainsReference("hazard-1", key => key == "hazard-1"));
        Assert.False(table.ContainsReference("hazard-1", _ => false));
        Assert.False(table.ContainsReference("hazard-2", _ => true));
        Assert.False(table.ContainsReference("000008:Fallout4.esm", _ => true));
        Assert.False(table.ContainsReference("", _ => true));
    }

    [Fact]
    public void ThePlacedOwnerAndTheBareReferenceKeyShareOneHandle()
    {
        var table = new HostObjectTable();

        var fromEvent = table.Describe(Placed());
        var fromNative = table.Describe(new EngineObjectReference(PlayerRef));

        Assert.Equal(fromEvent.Handle, fromNative.Handle);
        Assert.NotNull(Assert.IsType<EngineObjectReference>(table.Resolve(fromNative)).Owner);
    }

    [Fact]
    public void AnEventArgumentTakesTheTypeAnEarlierNativeResultGaveTheReference()
    {
        var table = new HostObjectTable { TypeMetadata = new TestTypeMetadata() };

        var native = table.Describe(new EngineObjectReference(PlayerRef), "Actor");

        Assert.Equal("Actor", table.KnownType(Placed()));
        var argument = table.Describe(Placed(), table.KnownType(Placed()));
        Assert.Equal(native.Handle, argument.Handle);
        Assert.Equal(native.Type, argument.Type);
    }

    [Fact]
    public void AMoreDerivedTypeReplacesTheEarlierType()
    {
        var table = new HostObjectTable { TypeMetadata = new TestTypeMetadata() };
        table.Describe(Placed(), "ObjectReference");
        Assert.Equal("Actor", table.Describe(Placed(), "Actor").Type);
    }

    [Fact]
    public void ALessDerivedTypeDoesNotReplaceTheMoreDerivedOne()
    {
        var table = new HostObjectTable { TypeMetadata = new TestTypeMetadata() };

        table.Describe(new EngineObjectReference(PlayerRef), "Actor");

        Assert.Equal("Actor", table.Describe(Placed(), "ObjectReference").Type);
    }

    [Fact]
    public void ABareReferenceFirstIsUpgradedByTheOwnerCarryingOneAndKeepsItsScriptType()
    {
        var table = new HostObjectTable();

        var bare = table.Describe(new EngineObjectReference(PlayerRef) { ScriptType = "Actor" });
        var owned = table.Describe(Placed());

        var resolved = Assert.IsType<EngineObjectReference>(table.Resolve(owned));
        Assert.Equal(bare.Handle, owned.Handle);
        Assert.NotNull(resolved.Owner);
        Assert.Equal("Actor", resolved.ScriptType);
    }
}

public sealed class InfoFragmentSessionTests : HostFixture
{
    const string Script = "TIF_Probe";
    const string Speaker = "000014:Fallout4.esm";

    static readonly ScriptSpec[] Scripts =
    {
        TestHosts.Stub("ScriptObject"),
        TestHosts.Stub("Form"),
        TestHosts.Stub("ObjectReference", "Form"),
        TestHosts.Stub("Recorder", null, "Function Hit(Int tag) global native", "Function Missing() global native", "Function See(ObjectReference target) global native", "Int Function Wait() global native"),
        TestHosts.Stub("TIF_Wait", null,
            "Event OnInit()\n  Int value = Recorder.Wait()\n  Recorder.Hit(value)\nEndEvent",
            "Function Fragment_End(ObjectReference akSpeakerRef)\n  Int value = Recorder.Wait()\n  Recorder.Hit(value)\nEndFunction"),
        TestHosts.Stub(Script, null,
            "Int Property Count Auto",
            "Function Fragment_Begin(ObjectReference akSpeakerRef)\n  Recorder.Hit(Count + 100)\nEndFunction",
            "Function Fragment_End(ObjectReference akSpeakerRef)\n  Recorder.Hit(Count)\nEndFunction",
            "Function Fragment_Bad(ObjectReference akSpeakerRef)\n  Recorder.Missing()\nEndFunction",
            "Function Fragment_Reference(ObjectReference akSpeakerRef)\n  Recorder.See(akSpeakerRef)\nEndFunction"),
    };

    static InfoFragmentRow End(string function = "Fragment_End", string script = Script) => new(true, script, function);

    static InfoVmadParse Parse(params VmadValueShape[] properties) =>
        new(Script, properties, [End(), new InfoFragmentRow(false, Script, "Fragment_Begin")], null);

    GameSession Session(out List<long> hits)
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate, Scripts)), gate);
        var seen = new List<long>();
        session.Host.RegisterNative(new NativeId("Recorder", "Hit"), args =>
        {
            seen.Add(args[0].Integer);
            return PapyrusValue.None;
        });
        hits = seen;
        return session;
    }

    [Fact]
    public void WaitingInfoInitializationAndFragmentRemainAttachedAndResume()
    {
        var session = Session(out var hits);
        var next = 0;
        session.Host.RegisterNative(new NativeId("Recorder", "Wait"), _ => throw new NativeWait(++next));
        var row = End(script: "TIF_Wait");
        var parse = new InfoVmadParse("TIF_Wait", Array.Empty<VmadValueShape>(), [row], null);
        var result = session.RunInfoFragment("000900:Fallout4.esm", parse, row, Speaker);
        Assert.True(result.Completed, result.Detail);
        Assert.Single(session.Host.Instances, i => i.ScriptName == "TIF_Wait");
        Assert.True(session.Host.CompleteLatent(1, PapyrusValue.FromInt(10)));
        session.Host.RunStep(64);
        Assert.True(session.Host.CompleteLatent(2, PapyrusValue.FromInt(20)));
        session.Host.RunStep(64);
        Assert.Equal(new long[] { 10, 20 }, hits.OrderBy(value => value));
        Assert.True(session.RunInfoFragment("000900:Fallout4.esm", parse, row, Speaker).Completed);
        Assert.Single(session.Host.Instances, i => i.ScriptName == "TIF_Wait");
    }

    [Fact]
    public void TheRowRunsWithItsBoundPropertiesAndTheSpeakerArgument()
    {
        var session = Session(out var hits);
        var parse = Parse(new VmadValueShape("Count", "Int", Integer: 7));
        var (completed, detail) = session.RunInfoFragment("000900:Fallout4.esm", parse, End(), Speaker);
        Assert.True(completed, detail);
        Assert.Equal([7L], hits);
    }

    [Fact]
    public void TheScriptIsAttachedOncePerInfoAndEachRowRunsOnce()
    {
        var session = Session(out var hits);
        var parse = Parse(new VmadValueShape("Count", "Int", Integer: 7));
        Assert.True(session.RunInfoFragment("000900:Fallout4.esm", parse, parse.Rows[1], Speaker).Completed);
        Assert.True(session.RunInfoFragment("000900:Fallout4.esm", parse, parse.Rows[0], Speaker).Completed);
        Assert.Equal([107L, 7L], hits);
        Assert.Equal(1, session.Host.Instances.Count(i => i.ScriptName == Script));
        Assert.True(session.RunInfoFragment("000901:Fallout4.esm", parse, parse.Rows[0], Speaker).Completed);
        Assert.Equal(2, session.Host.Instances.Count(i => i.ScriptName == Script));
    }

    [Fact]
    public void TerminalFragmentsBindPropertiesAndKeepInstancesPerPlacedTerminal()
    {
        var session = Session(out var hits);
        var parse = Parse(new VmadValueShape("Count", "Int", Integer: 7));
        Assert.True(session.RunTerminalFragment("000900:Fallout4.esm", "000800:Fallout4.esm", parse, Script, "Fragment_End").Completed);
        Assert.True(session.RunTerminalFragment("000900:Fallout4.esm", "000800:Fallout4.esm", parse, Script, "Fragment_Begin").Completed);
        Assert.Equal([7L, 107L], hits);
        Assert.Single(session.Host.Instances.Where(i => i.ScriptName == Script));
        Assert.True(session.RunTerminalFragment("000901:Fallout4.esm", "000800:Fallout4.esm", parse, Script, "Fragment_End").Completed);
        Assert.True(session.RunTerminalFragment("000900:Fallout4.esm", "000801:Fallout4.esm", parse, Script, "Fragment_End").Completed);
        Assert.Equal(2, session.Host.Instances.Count(i => i.ScriptName == Script));
    }

    [Fact]
    public void TerminalRowDispatchPassesThePlacedReferenceToTheSelectedFragment()
    {
        var session = Session(out _);
        string? delivered = null;
        session.Host.RegisterNative(new NativeId("Recorder", "See"), args =>
        {
            delivered = Assert.IsType<EngineObjectReference>(args[0].Reference).Identity;
            return PapyrusValue.None;
        });
        var typed = new Radicle.Interop.TerminalFragmentsResult(Radicle.Interop.Native.TermFragmentState.Present, null, 3, Script,
            [new Radicle.Interop.TerminalFragment(9, 0, Script, "Fragment_End"), new Radicle.Interop.TerminalFragment(4, 0, Script, "Fragment_Reference")],
            new Radicle.Interop.VmadScriptInfo(Script, 0, []));
        var parse = InfoVmad.Of(typed, _ => null);
        var row = InfoVmad.TerminalRow(typed, 4).Row!;
        var result = session.RunTerminalFragment("000900:Fallout4.esm", "000800:Fallout4.esm", parse, row.Script, row.Function);
        Assert.True(result.Completed, result.Detail);
        Assert.Equal("000900:Fallout4.esm", delivered);
    }

    [Fact]
    public void PackageRowDispatchPassesTheActorAndKeepsOneInstancePerPackage()
    {
        var session = Session(out _);
        string? delivered = null;
        session.Host.RegisterNative(new NativeId("Recorder", "See"), args =>
        {
            delivered = Assert.IsType<EngineObjectReference>(args[0].Reference).Identity;
            return PapyrusValue.None;
        });
        var typed = new Radicle.Interop.PackageFragmentsResult(Radicle.Interop.Native.PackFragmentState.Present, null, 2, 0x06, Script,
            [new Radicle.Interop.PackageFragment(Radicle.Interop.PackageFragmentKind.OnEnd, 0, Script, "Fragment_End"),
             new Radicle.Interop.PackageFragment(Radicle.Interop.PackageFragmentKind.OnChange, 0, Script, "Fragment_Reference")],
            new Radicle.Interop.VmadScriptInfo(Script, 0, []));
        var parse = InfoVmad.Of(typed, _ => null);
        Assert.Null(InfoVmad.PackageRow(typed, Radicle.Interop.PackageFragmentKind.OnBegin).Row);
        var change = InfoVmad.PackageRow(typed, Radicle.Interop.PackageFragmentKind.OnChange).Row!;
        var result = session.RunPackageFragment("000700:Fallout4.esm", "000900:Fallout4.esm", parse, change.Script, change.Function);
        Assert.True(result.Completed, result.Detail);
        Assert.Equal("000900:Fallout4.esm", delivered);
        var end = InfoVmad.PackageRow(typed, Radicle.Interop.PackageFragmentKind.OnEnd).Row!;
        Assert.True(session.RunPackageFragment("000700:Fallout4.esm", "000901:Fallout4.esm", parse, end.Script, end.Function).Completed);
        Assert.Single(session.Host.Instances.Where(i => i.ScriptName == Script));
    }

    [Fact]
    public void TerminalFragmentRejectsUnboundPropertiesBeforeAttaching()
    {
        var session = Session(out var hits);
        var parse = Parse(new VmadValueShape("Count", "Struct", Members: null));
        var result = session.RunTerminalFragment("000900:Fallout4.esm", "000800:Fallout4.esm", parse, Script, "Fragment_End");
        Assert.False(result.Completed);
        Assert.Contains("cannot be bound", result.Detail);
        Assert.Empty(hits);
        Assert.DoesNotContain(session.Host.Instances, i => i.ScriptName == Script);
    }

    [Fact]
    public void AMissingScriptIsRefusedWithoutRunningAnything()
    {
        var session = Session(out var hits);
        var (completed, detail) = session.RunInfoFragment("000900:Fallout4.esm", Parse(), End(script: "TIF_Missing"), Speaker);
        Assert.False(completed);
        Assert.Contains("not available", detail);
        Assert.Empty(hits);
    }

    [Fact]
    public void AFunctionTheScriptLacksIsRefusedAndItsInstanceIsDiscarded()
    {
        var session = Session(out var hits);
        var (completed, detail) = session.RunInfoFragment("000900:Fallout4.esm", Parse(), End("Fragment_Nope"), Speaker);
        Assert.False(completed);
        Assert.Contains("did not complete", detail);
        Assert.Empty(hits);
        Assert.DoesNotContain(session.Host.Instances, i => i.ScriptName == Script);
    }

    [Fact]
    public void AFragmentWhoseBodyFailsIsRefusedWithTheHostReason()
    {
        var session = Session(out _);
        var (completed, detail) = session.RunInfoFragment("000900:Fallout4.esm", Parse(), End("Fragment_Bad"), Speaker);
        Assert.False(completed);
        Assert.Contains("did not complete", detail);
    }

    [Fact]
    public void WithoutTheSpeakerArgumentTheOneParameterFunctionDoesNotRun()
    {
        var session = Session(out var hits);
        var (completed, _) = session.RunInfoFragment("000900:Fallout4.esm", Parse(new VmadValueShape("Count", "Int", Integer: 7)), End(), null);
        Assert.False(completed);
        Assert.Empty(hits);
    }

    [Fact]
    public void APropertyShapeTheBinderCannotCarryIsRefused()
    {
        var session = Session(out var hits);
        var parse = Parse(new VmadValueShape("Count", "Struct", Members: null));
        var (completed, detail) = session.RunInfoFragment("000900:Fallout4.esm", parse, End(), Speaker);
        Assert.False(completed);
        Assert.Contains("cannot be bound", detail);
        Assert.Empty(hits);
    }
}

public sealed class InfoVmadTests
{
    static string? Resolve(uint raw) => raw == 0 ? null : $"{raw:X6}:Quests.esp";

    static VmadPropertyValue Plain => new(VmadValueKind.None, 0, 0, null, 0, 0f, false);

    static VmadPropertyValue Form(uint form, short alias) => Plain with { Kind = VmadValueKind.Object, ObjectFormId = form, Alias = alias };

    static VmadPropertyValue Text(string text) => Plain with { Kind = VmadValueKind.Text, Text = text };

    static VmadPropertyValue Int(int value) => Plain with { Kind = VmadValueKind.Int, Integer = value };

    static VmadPropertyValue Real(float value) => Plain with { Kind = VmadValueKind.Real, Real = value };

    static VmadPropertyValue Bool(bool value) => Plain with { Kind = VmadValueKind.Bool, Boolean = value };

    static VmadPropertyInfo Scalar(string name, byte type, VmadPropertyValue value) => new(name, type, 1, value, 0);

    static VmadElementInfo Item(VmadPropertyValue value, int index) => new(value.Kind, null, 0, index, 0, 0, value);

    static VmadElementInfo Member(string name, byte type, VmadPropertyValue value, int structIndex, int index) =>
        new(value.Kind, name, structIndex, index, type, 1, value);

    static VmadPropertyInfo Many(string name, byte type, VmadValueKind kind, uint declared, params VmadElementInfo[] rows) =>
        new(name, type, 1, Plain, declared) { ElementKind = kind, Elements = rows };

    static DialogueInfoResult Present(VmadScriptInfo? script, params InfoFragment[] rows) =>
        new(null, null, null, InfoFragmentState.Present, null, 3, 3, rows, script);

    static VmadScriptInfo Script(bool unsupported, params VmadPropertyInfo[] properties) =>
        new("F_Info", 0, properties) { Unsupported = unsupported };

    static VmadScriptInfo Script(params VmadPropertyInfo[] properties) => Script(false, properties);

    static DialogueInfoResult State(InfoFragmentState state, string? failure = null) =>
        new(null, null, null, state, failure, 0, 0, [], null);

    [Fact]
    public void TerminalRowsSelectByItemIdAndRejectAmbiguousMatches()
    {
        var rows = new[] { new TerminalFragment(42, 0, "F_Info", "Second"), new TerminalFragment(7, 0, "F_Info", "First") };
        var result = new TerminalFragmentsResult(Radicle.Interop.Native.TermFragmentState.Present, null, 3, "F_Info", rows, Script(Scalar("Count", 3, Int(9))));
        Assert.Equal("First", InfoVmad.TerminalRow(result, 7).Row?.Function);
        Assert.Null(InfoVmad.TerminalRow(result, 8).Row);
        var duplicate = result with { Fragments = [rows[0], rows[0]] };
        Assert.NotNull(InfoVmad.TerminalRow(duplicate, 42).Failure);
        var parsed = InfoVmad.Of(result, Resolve);
        Assert.Null(parsed.Failure);
        Assert.Equal(9, Assert.Single(parsed.Properties).Integer);
    }

    [Fact]
    public void BothRowsAreCarriedInBeginThenEndOrderWithTheirScriptAndFunction()
    {
        var parse = InfoVmad.Of(Present(Script(), new InfoFragment(InfoFragmentKind.OnBegin, 0, "F_Info", "Fragment_Begin"),
            new InfoFragment(InfoFragmentKind.OnEnd, 0, "F_Info", "Fragment_End")), Resolve);
        Assert.Null(parse.Failure);
        Assert.Equal("F_Info", parse.Script);
        Assert.Equal([new InfoFragmentRow(false, "F_Info", "Fragment_Begin"), new InfoFragmentRow(true, "F_Info", "Fragment_End")], parse.Rows);
    }

    [Fact]
    public void AnEndOnlyResultYieldsOneEndRow()
    {
        var parse = InfoVmad.Of(Present(Script(), new InfoFragment(InfoFragmentKind.OnEnd, 0, "F_Info", "Fragment_End")), Resolve);
        Assert.Equal([new InfoFragmentRow(true, "F_Info", "Fragment_End")], parse.Rows);
    }

    [Fact]
    public void ScalarPropertiesKeepTheirValuesAndAnAliasBoundObjectCarriesNoForm()
    {
        var parse = InfoVmad.Of(Present(Script(
            Scalar("pForm", 1, Form(0x00ABCD, -1)),
            Scalar("pAlias", 1, Form(0, 3)),
            Scalar("pNone", 1, Form(0, -1)),
            Scalar("pText", 2, Text("hello")),
            Scalar("pInt", 3, Int(-7)),
            Scalar("pFloat", 4, Real(1.5f)),
            Scalar("pBool", 5, Bool(true)))), Resolve);
        Assert.Null(parse.Failure);
        var byName = parse.Properties.ToDictionary(p => p.Name);
        Assert.Equal("00ABCD:Quests.esp", byName["pForm"].Object);
        Assert.False(byName["pForm"].HasAlias);
        Assert.True(byName["pAlias"].HasAlias);
        Assert.Null(byName["pAlias"].Object);
        Assert.False(byName["pNone"].HasAlias);
        Assert.Null(byName["pNone"].Object);
        Assert.Equal("hello", byName["pText"].Text);
        Assert.Equal(-7, byName["pInt"].Integer);
        Assert.Equal(1.5, byName["pFloat"].Real);
        Assert.True(byName["pBool"].Boolean);
    }

    [Fact]
    public void AnObjectThatDoesNotResolveIsCarriedAsNoObject()
    {
        var parse = InfoVmad.Of(Present(Script(Scalar("pGone", 1, Form(0x123456, -1)))), _ => null);
        Assert.Null(Assert.Single(parse.Properties).Object);
    }

    [Fact]
    public void ArraysCarryTheirElementTypeAndEveryElement()
    {
        var parse = InfoVmad.Of(Present(Script(
            Many("pInts", 13, VmadValueKind.Int, 2, Item(Int(4), 0), Item(Int(5), 1)),
            Many("pForms", 11, VmadValueKind.Object, 2, Item(Form(0x10, -1), 0), Item(Form(0x20, 2), 1)),
            Many("pText", 12, VmadValueKind.Text, 1, Item(Text("a"), 0)),
            Many("pFloats", 14, VmadValueKind.Real, 1, Item(Real(2.5f), 0)),
            Many("pBools", 15, VmadValueKind.Bool, 1, Item(Bool(true), 0)),
            Many("pEmpty", 13, VmadValueKind.None, 0))), Resolve);
        var byName = parse.Properties.ToDictionary(p => p.Name);
        Assert.Equal("Array", byName["pInts"].Type);
        Assert.Equal("Int", byName["pInts"].ElementType);
        Assert.Equal(2, byName["pInts"].ElementCount);
        Assert.Equal([4L, 5L], byName["pInts"].Elements!.Select(e => e.Integer!.Value));
        Assert.Equal("Object", byName["pForms"].ElementType);
        Assert.Equal(["000010:Quests.esp", "000020:Quests.esp"], byName["pForms"].Elements!.Select(e => e.Object!));
        Assert.Equal([false, true], byName["pForms"].Elements!.Select(e => e.HasAlias));
        Assert.Equal("a", Assert.Single(byName["pText"].Elements!).Text);
        Assert.Equal(2.5, Assert.Single(byName["pFloats"].Elements!).Real);
        Assert.True(Assert.Single(byName["pBools"].Elements!).Boolean);
        Assert.Equal(0, byName["pEmpty"].ElementCount);
        Assert.Empty(byName["pEmpty"].Elements!);
    }

    [Fact]
    public void AnArrayWithFewerRowsThanDeclaredIsRefusedInsteadOfBoundShort()
    {
        var parse = InfoVmad.Of(Present(Script(Many("pInts", 13, VmadValueKind.Int, 3, Item(Int(4), 0)))), Resolve);
        Assert.StartsWith("unsupported", Assert.Single(parse.Properties).Type);
    }

    [Fact]
    public void AStructCarriesItsMembersByName()
    {
        var parse = InfoVmad.Of(Present(Script(
            Many("pStruct", 7, VmadValueKind.StructMember, 2, Member("m", 3, Int(9), 0, 0), Member("o", 1, Form(0x30, -1), 0, 1)))), Resolve);
        var shape = Assert.Single(parse.Properties);
        Assert.Equal("Struct", shape.Type);
        Assert.Equal(2, shape.ElementCount);
        Assert.Equal(["m", "o"], shape.Members!.Select(m => m.Name));
        Assert.Equal(9, shape.Members![0].Integer);
        Assert.Equal("000030:Quests.esp", shape.Members![1].Object);
    }

    [Fact]
    public void AStructWhoseMembersWereLostIsRefused()
    {
        var parse = InfoVmad.Of(Present(Script(true, Many("pStruct", 7, VmadValueKind.None, 2))), Resolve);
        Assert.StartsWith("unsupported", Assert.Single(parse.Properties).Type);
    }

    [Fact]
    public void AStructArrayGroupsRowsByStructIndexAndRebuildsAnEmptyStruct()
    {
        var parse = InfoVmad.Of(Present(Script(Many("pStructs", 17, VmadValueKind.StructMember, 3,
            Member("a", 3, Int(1), 0, 0), Member("b", 2, Text("x"), 0, 1), Member("a", 3, Int(2), 2, 2)))), Resolve);
        var shape = Assert.Single(parse.Properties);
        Assert.Equal("Array", shape.Type);
        Assert.Equal("Struct", shape.ElementType);
        Assert.Equal(3, shape.ElementCount);
        Assert.Equal([2, 0, 1], shape.Elements!.Select(e => e.Members!.Count));
        Assert.All(shape.Elements!, e => { Assert.Equal("", e.Name); Assert.Equal("Struct", e.Type); });
        Assert.Equal("x", shape.Elements![0].Members![1].Text);
        Assert.Equal(2, shape.Elements![2].Members![0].Integer);
    }

    [Fact]
    public void AStructArrayWithNoRowsIsEmptyStructsUnlessTheReadWasUnsupported()
    {
        var empty = Assert.Single(InfoVmad.Of(Present(Script(Many("pStructs", 17, VmadValueKind.None, 2))), Resolve).Properties);
        Assert.Equal(2, empty.ElementCount);
        Assert.All(empty.Elements!, e => Assert.Empty(e.Members!));
        var lost = Assert.Single(InfoVmad.Of(Present(Script(true, Many("pStructs", 17, VmadValueKind.None, 2))), Resolve).Properties);
        Assert.StartsWith("unsupported", lost.Type);
    }

    [Fact]
    public void AStructRowOutsideTheDeclaredCountIsRefused()
    {
        var parse = InfoVmad.Of(Present(Script(Many("pStructs", 17, VmadValueKind.StructMember, 1, Member("a", 3, Int(1), 4, 0)))), Resolve);
        Assert.StartsWith("unsupported", Assert.Single(parse.Properties).Type);
    }

    [Fact]
    public void AVariableAndAnArrayOfVariableAreCarriedAsUnsupportedAndOtherPropertiesStayBindable()
    {
        var parse = InfoVmad.Of(Present(Script(
            Scalar("v", 6, Plain), Many("av", 16, VmadValueKind.None, 0), Scalar("keep", 3, Int(2)))), Resolve);
        Assert.Null(parse.Failure);
        Assert.StartsWith("unsupported property type 6", parse.Properties[0].Type);
        Assert.StartsWith("unsupported property type 16", parse.Properties[1].Type);
        Assert.Equal("Int", parse.Properties[2].Type);
    }

    [Fact]
    public void AnUnknownPropertyTypeFailsTheParse()
    {
        var parse = InfoVmad.Of(Present(Script(Scalar("bad", 9, Plain))), Resolve);
        Assert.Contains("unknown property type 9 on bad", parse.Failure);
        Assert.Empty(parse.Rows);
    }

    [Fact]
    public void OnlyTheFragmentScriptPropertiesAreReturned()
    {
        var parse = InfoVmad.Of(Present(Script(Scalar("keep", 3, Int(2)))), Resolve);
        Assert.Equal(["keep"], parse.Properties.Select(p => p.Name));
    }

    [Fact]
    public void AnUnreadableSectionFailsWithRadiclesReasonAndCarriesNoRows()
    {
        var parse = InfoVmad.Of(State(InfoFragmentState.Unreadable, "the VMAD subrecord ends early"), Resolve);
        Assert.Equal("the VMAD subrecord ends early", parse.Failure);
        Assert.Empty(parse.Rows);
        Assert.Contains("unreadable", InfoVmad.Of(State(InfoFragmentState.Unreadable), Resolve).Failure);
    }

    [Fact]
    public void AVmadWithNoFragmentSectionHasNoRowsAndNoFailure()
    {
        foreach (var state in new[] { InfoFragmentState.NoSection, InfoFragmentState.NoVmad })
        {
            var parse = InfoVmad.Of(State(state), Resolve);
            Assert.Null(parse.Failure);
            Assert.Null(parse.Script);
            Assert.Empty(parse.Rows);
            Assert.Empty(parse.Properties);
        }
    }

    [Fact]
    public void APresentStateWithNoScriptFailsInsteadOfThrowing()
    {
        Assert.NotNull(InfoVmad.Of(Present(null), Resolve).Failure);
    }
}

public class IrBoundaryTests
{
    [Fact]
    public void TheVmLayerCannotSeeRadicleOrPex()
    {
        var assembly = typeof(IScriptHost).Assembly;
        var vmNamespace = typeof(IScriptHost).Namespace!;

        var offenders = assembly.GetTypes()
            .Where(type => type.Namespace == vmNamespace)
            .SelectMany(ExposedTypes)
            .Where(exposed => exposed.Assembly.GetName().Name!.StartsWith("Radicle", StringComparison.OrdinalIgnoreCase)
                || exposed.Name.Contains("Pex", StringComparison.Ordinal))
            .Distinct()
            .ToList();

        Assert.Empty(offenders);
        Assert.DoesNotContain(
            assembly.GetTypes().Where(type => type.Namespace == vmNamespace),
            type => type.Name.Contains("Pex", StringComparison.Ordinal));
    }

    private static IEnumerable<Type> ExposedTypes(Type type)
    {
        var seen = new HashSet<Type>();
        var frontier = new Stack<Type>();
        if (type.BaseType is not null) frontier.Push(type.BaseType);
        foreach (var face in type.GetInterfaces()) frontier.Push(face);
        foreach (var attribute in type.GetCustomAttributesData())
        {
            frontier.Push(attribute.AttributeType);
            foreach (var argument in attribute.ConstructorArguments) frontier.Push(argument.ArgumentType);
            foreach (var named in attribute.NamedArguments) frontier.Push(named.TypedValue.ArgumentType);
        }
        foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
        {
            switch (member)
            {
                case FieldInfo field:
                    frontier.Push(field.FieldType);
                    break;
                case PropertyInfo property:
                    frontier.Push(property.PropertyType);
                    break;
                case MethodBase method:
                    if (method is MethodInfo returns) frontier.Push(returns.ReturnType);
                    foreach (var parameter in method.GetParameters()) frontier.Push(parameter.ParameterType);
                    break;
                case EventInfo @event when @event.EventHandlerType is not null:
                    frontier.Push(@event.EventHandlerType);
                    break;
            }
        }
        while (frontier.Count > 0)
        {
            var current = frontier.Pop();
            if (!seen.Add(current)) continue;
            yield return current;
            if (current.HasElementType && current.GetElementType() is { } element) frontier.Push(element);
            foreach (var argument in current.GetGenericArguments()) frontier.Push(argument);
        }
    }

    [Fact]
    public void TwoScriptsCanOwnTheSameNativeFunctionName()
    {
        Assert.NotEqual(new NativeId("Debug", "Notification"), new NativeId("Utility", "Notification"));
        Assert.Equal(new NativeId("debug", "NOTIFICATION"), NativeSet.DebugNotification);
        Assert.Equal("Debug.Notification", NativeSet.DebugNotification.ToString());
    }
}

public sealed class KeywordNativeAdaptersTests : HostFixture
{
    private static readonly ScriptSpec KeywordSpec = TestHosts.Stub("Keyword");
    private static readonly ScriptSpec FormSpec = TestHosts.Stub("Form", null, "Bool Function HasKeywordInFormList(FormList akList) native");
    private static readonly ScriptSpec RefSpec = TestHosts.Stub("ObjectReference", "Form",
        "Function AddKeyword(Keyword akKeyword) native", "Function RemoveKeyword(Keyword akKeyword) native", "Bool Function HasKeyword(Keyword akKeyword) native");

    private static readonly ScriptSpec UserSpec = new("KeywordUser",
        "Scriptname KeywordUser\n" +
        "ObjectReference Property Target Auto\n" +
        "Keyword Property Kw Auto\n" +
        "Int Property Before Auto\n" +
        "Int Property Added Auto\n" +
        "Int Property Removed Auto\n" +
        "Event OnInit()\n" +
        "  If Target.HasKeyword(Kw)\n    Before = 1\n  EndIf\n" +
        "  Target.RemoveKeyword(Kw)\n" +
        "  If Target.HasKeyword(Kw)\n    Removed = 0\n  Else\n    Removed = 1\n  EndIf\n" +
        "  Target.AddKeyword(Kw)\n" +
        "  If Target.HasKeyword(Kw)\n    Added = 1\n  EndIf\n" +
        "EndEvent\n");

    [Fact]
    public void FormListQueriesIncludeOverlayChanges()
    {
        var list = TestHosts.Stub("FormList", "Form");
        var script = new ScriptSpec("ListKeywordUser", "Scriptname ListKeywordUser\nForm Property Target Auto\nFormList Property Keywords Auto\nBool Property Result Auto\nEvent OnInit()\n Result = Target.HasKeywordInFormList(Keywords)\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), KeywordSpec, FormSpec, list, script));
        var overlay = new KeywordOverlay();
        overlay.Set("A:T.esm", "K:T.esm", true);
        new KeywordNativeAdapters(host, TestHosts.DefaultGate(), overlay, _ => Array.Empty<string>(), _ => new[] { "K:T.esm" }).Bind();
        var instance = host.Attach("ListKeywordUser", new Dictionary<string, PapyrusValue>
        {
            ["Target"] = PapyrusValue.FromObject(new EngineObjectReference("A:T.esm")),
            ["Keywords"] = PapyrusValue.FromObject(new EngineObjectReference("L:T.esm"))
        });
        Assert.True(host.Initialize(instance).Completed);
        Assert.True(host.TryReadScalarProperty(instance, "Result", out var result));
        Assert.Equal(true, result);
    }

    [Fact]
    public void AnOwnedReferenceReadsTheKeywordsOfItsPlacedReferenceKey()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), KeywordSpec, FormSpec, TestHosts.Stub("FormList"), RefSpec, UserSpec));
        var overlay = new KeywordOverlay();
        Assert.Equal(4, new KeywordNativeAdapters(host, TestHosts.DefaultGate(), overlay,
            form => form == "R:T.esm" ? new[] { "K:T.esm" } : null).Bind().Bound);
        var instance = host.Attach("KeywordUser", new Dictionary<string, PapyrusValue>
        {
            ["Target"] = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("B:T.esm", "R:T.esm"))),
            ["Kw"] = PapyrusValue.FromObject(new EngineObjectReference("K:T.esm")),
        });

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Before", out var before));
        Assert.Equal(1, before);
        Assert.Null(overlay.Changed("B:T.esm", "K:T.esm"));
    }

    [Fact]
    public void SendStoryEventForwardsKeywordAndPayload()
    {
        var keyword = TestHosts.Stub("Keyword", null,
            "Function SendStoryEvent(Location akLoc, ObjectReference akRef1, ObjectReference akRef2, Int aiValue1, Int aiValue2) native");
        var location = TestHosts.Stub("Location");
        var sender = new ScriptSpec("StorySender", "Scriptname StorySender\n" +
            "Keyword Property Kw Auto\nLocation Property Loc Auto\nObjectReference Property Ref Auto\n" +
            "Event OnInit()\n  Kw.SendStoryEvent(Loc, Ref, None, 17, -3)\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), keyword, location, FormSpec, TestHosts.Stub("FormList"), RefSpec, sender));
        string? sentKeyword = null;
        PapyrusValue[]? sentValues = null;
        var report = new KeywordNativeAdapters(host, TestHosts.DefaultGate(), new KeywordOverlay(), _ => null,
            dispatchStoryEvent: (key, values) => { sentKeyword = key; sentValues = values.ToArray(); }).Bind();
        Assert.Equal(5, report.Bound);
        var instance = host.Attach("StorySender", new Dictionary<string, PapyrusValue>
        {
            ["Kw"] = PapyrusValue.FromObject(new EngineObjectReference("K:T.esm")),
            ["Loc"] = PapyrusValue.FromObject(new EngineObjectReference("L:T.esm")),
            ["Ref"] = PapyrusValue.FromObject(new EngineObjectReference("R:T.esm"))
        });

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.Equal("K:T.esm", sentKeyword);
        Assert.NotNull(sentValues);
        Assert.Equal("L:T.esm", Assert.IsType<EngineObjectReference>(sentValues[0].Reference).Identity);
        Assert.Equal("R:T.esm", Assert.IsType<EngineObjectReference>(sentValues[1].Reference).Identity);
        Assert.Equal(PapyrusValueKind.None, sentValues[2].Kind);
        Assert.Equal(17, sentValues[3].Integer);
        Assert.Equal(-3, sentValues[4].Integer);
    }

    [Fact]
    public void RuntimeChangesWinOverTheRecordKeywordsAndStayPerForm()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), KeywordSpec, FormSpec, TestHosts.Stub("FormList"), RefSpec, UserSpec));
        var overlay = new KeywordOverlay();
        Assert.Equal(4, new KeywordNativeAdapters(host, TestHosts.DefaultGate(), overlay,
            form => form == "A:T.esm" ? new[] { "K:T.esm" } : null).Bind().Bound);
        var instance = host.Attach("KeywordUser", new Dictionary<string, PapyrusValue>
        {
            ["Target"] = PapyrusValue.FromObject(new EngineObjectReference("A:T.esm")),
            ["Kw"] = PapyrusValue.FromObject(new EngineObjectReference("K:T.esm")),
        });

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        foreach (var (name, expected) in new[] { ("Before", 1), ("Removed", 1), ("Added", 1) })
        {
            Assert.True(host.TryReadScalarProperty(instance, name, out var value));
            Assert.Equal(expected, value);
        }
        Assert.Null(overlay.Changed("B:T.esm", "K:T.esm"));
    }
}

public sealed class LoadTransactionTests
{
    [Fact]
    public void StepsRunInStageOrderWhateverTheRegistrationOrder()
    {
        var ran = new List<string>();
        var transaction = new LoadTransaction()
            .Add(LoadStage.Actors, "ledger", () => ran.Add("ledger"))
            .Add(LoadStage.Scripts, "instances", () => ran.Add("instances"))
            .Add(LoadStage.State, "globals", () => ran.Add("globals"))
            .Add(LoadStage.Quests, "stages", () => ran.Add("stages"))
            .Add(LoadStage.State, "perks", () => ran.Add("perks"));

        var result = transaction.Run();

        Assert.Equal(new[] { "stages", "instances", "globals", "perks", "ledger" }, ran);
        Assert.Equal(new[] { "Quests:stages", "Scripts:instances", "State:globals", "State:perks", "Actors:ledger" }, result.Ran);
        Assert.True(result.Succeeded);
        Assert.Empty(result.Skipped);
    }

    [Fact]
    public void AFailingStageIsNamedAndAnIndependentLaterStageStillRuns()
    {
        var ran = new List<string>();
        var transaction = new LoadTransaction()
            .Add(LoadStage.Quests, "stages", () => throw new FormatException("quest 5 is not in its done set"))
            .Add(LoadStage.Scripts, "instances", () => ran.Add("instances"), null, LoadStage.Quests)
            .Add(LoadStage.Actors, "ledger", () => ran.Add("ledger"));

        var result = transaction.Run();

        var failure = Assert.Single(result.Failures);
        Assert.Equal((LoadStage.Quests, "stages", "quest 5 is not in its done set"), (failure.Stage, failure.Owner, failure.Reason));
        Assert.IsType<FormatException>(failure.Error);
        Assert.Equal("quests stage, stages: quest 5 is not in its done set", failure.Line);
        Assert.Equal(new[] { "ledger" }, ran);
        Assert.False(result.Succeeded);
        Assert.True(result.Failed(LoadStage.Quests));
        Assert.False(result.Failed(LoadStage.Actors));
    }

    [Fact]
    public void ADependentStepIsSkippedAndNamesTheStageAndOwnerThatFailed()
    {
        var transaction = new LoadTransaction()
            .Add(LoadStage.Quests, "stages", () => throw new InvalidOperationException("boom"))
            .Add(LoadStage.Scripts, "instances", () => throw new InvalidOperationException("must not run"), null, LoadStage.Quests)
            .Add(LoadStage.Actors, "scenes", () => throw new InvalidOperationException("must not run"), null, LoadStage.Quests, LoadStage.Scripts);

        var result = transaction.Run();

        Assert.Single(result.Failures);
        Assert.Equal(new[] { "instances", "scenes" }, result.Skipped.Select(issue => issue.Owner));
        Assert.All(result.Skipped, issue => Assert.Contains("the quests stage failed at stages", issue.Reason));
        Assert.Equal(new[] { "Quests:stages" }, result.Ran);
    }

    [Fact]
    public void IrreversibleStateAndActorStepsAreSkippedWhenQuestsOrScriptsFailedAndNothingOfTheirsRuns()
    {
        var ran = new List<string>();
        var transaction = new LoadTransaction()
            .Add(LoadStage.State, "globals", () => ran.Add("globals"), null, LoadStage.Quests, LoadStage.Scripts)
            .Add(LoadStage.Actors, "ledger", () => ran.Add("ledger"), null, LoadStage.Quests, LoadStage.Scripts)
            .Add(LoadStage.Scripts, "instances", () => throw new InvalidOperationException("refused"), null, LoadStage.Quests)
            .Add(LoadStage.Quests, "stages", () => ran.Add("stages"));

        var result = transaction.Run();

        Assert.Equal(new[] { "stages" }, ran);
        Assert.Equal(new[] { "globals", "ledger" }, result.Skipped.Select(issue => issue.Owner));
        Assert.All(result.Skipped, issue => Assert.Contains("the scripts stage failed at instances", issue.Reason));
    }

    [Fact]
    public void AStepThatNeedsItsOwnStageIsSkippedAfterAnEarlierStepOfThatStageFailed()
    {
        var ran = new List<string>();
        var transaction = new LoadTransaction()
            .Add(LoadStage.Scripts, "instances", () => throw new InvalidOperationException("refused"))
            .Add(LoadStage.Scripts, "properties", () => ran.Add("properties"), null, LoadStage.Scripts)
            .Add(LoadStage.Scripts, "others", () => ran.Add("others"));

        var result = transaction.Run();

        Assert.Equal(new[] { "others" }, ran);
        Assert.Equal("properties", Assert.Single(result.Skipped).Owner);
    }

    [Fact]
    public void AFailedStepRunsItsUndoWithTheErrorAndAFailingUndoIsRecordedOnTheError()
    {
        Exception? seen = null;
        var transaction = new LoadTransaction()
            .Add(LoadStage.Scripts, "instances", () => throw new FormatException("bad"), error => { seen = error; throw new InvalidOperationException("undo broke"); });

        var result = transaction.Run();

        var failure = Assert.Single(result.Failures);
        Assert.Same(failure.Error, seen);
        Assert.Equal("undo broke", failure.Error!.Data[LoadTransaction.UndoFailureKey]);
        Assert.Equal("bad", failure.Reason);
    }

    [Fact]
    public void ThrowFirstRethrowsTheOriginalExceptionAndDoesNothingOnSuccess()
    {
        var failed = new LoadTransaction().Add(LoadStage.Quests, "stages", () => throw new ArgumentException("bad")).Run();
        Assert.Throws<ArgumentException>(failed.ThrowFirst);

        new LoadTransaction().Add(LoadStage.Quests, "stages", () => { }).Run().ThrowFirst();
    }

    [Fact]
    public void AWarningIsReportedWithoutFailingTheLoad()
    {
        var transaction = new LoadTransaction();
        transaction.Add(LoadStage.Scripts, "references", () => transaction.Warn(LoadStage.Scripts, "references", "left unresolved: A -> B"));

        var result = transaction.Run();

        Assert.True(result.Succeeded);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal("scripts stage, references: left unresolved: A -> B", warning.Line);
    }

    [Fact]
    public void AStepCannotNeedALaterStage() =>
        Assert.Throws<ArgumentException>(() => new LoadTransaction().Add(LoadStage.Quests, "stages", () => { }, null, LoadStage.Scripts));
}

public sealed class NativeFailureNamingTests : HostFixture
{
    private static readonly ScriptSpec Boom = TestHosts.Stub("Boom", null, "Function Explode() global native");

    private static readonly ScriptSpec Caller = new("Caller",
        "Scriptname Caller\n" +
        "Function Go()\n" +
        "  Boom.Explode()\n" +
        "EndFunction\n");

    private static readonly ScriptSpec InitCaller = new("InitCaller",
        "Scriptname InitCaller\n" +
        "Event OnInit()\n" +
        "  Boom.Explode()\n" +
        "EndEvent\n");

    private RadicleScriptHost Create()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), Boom, Caller, InitCaller));
        host.RegisterNative(new NativeId("Boom", "Explode"), _ => throw new InvalidOperationException("kaboom"));
        return host;
    }

    private static int Count(string? text, string part) => text is null ? 0 : text.Split(part).Length - 1;

    [Fact]
    public void AFailedCallNamesTheNativeFailureOnce()
    {
        var host = Create();
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Go");

        Assert.False(result.Completed);
        Assert.Equal(1, Count(result.Message, "kaboom"));
    }

    [Fact]
    public void ALaterFailureOfAnotherCallDoesNotInheritAnEarlierNativeFailure()
    {
        var host = Create();
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        Assert.False(host.RunEvent(instance, "Go").Completed);

        var missing = host.RunEvent(instance, "NotDeclared");

        Assert.False(missing.Completed);
        Assert.Equal(0, Count(missing.Message, "kaboom"));
    }

    [Fact]
    public void ADeferredOnInitFailureNamesTheNativeFailureOnce()
    {
        var host = Create();
        var instance = host.Attach("InitCaller");

        var result = host.Initialize(instance);

        Assert.False(result.Completed);
        Assert.Equal(1, Count(instance.Failure, "kaboom"));
        Assert.Equal(1, Count(result.Message, "kaboom"));
    }
}

public sealed class NativeSetBindingTests
{
    private static EvidenceGate Gate(params (string Key, string Status)[] rows) =>
        new(EvidenceRegistry.Load(
            $"{{\"schema\":\"{EvidenceRegistry.SchemaName}\",\"rows\":[{string.Join(",", rows.Select(row => $"{{\"key\":\"{row.Key}\",\"status\":\"{row.Status}\"}}"))}]}}"));

    private static EvidenceGate PolicyGate() => Gate(
        (NativeSet.NotificationKey, "ENGINE_POLICY"), (NativeSet.MessageBoxKey, "ENGINE_POLICY"));

    private static PapyrusValue[] Args(params string[] texts) => texts.Select(PapyrusValue.FromString).ToArray();

    [Fact]
    public void TheBaseSetListsItsDescriptorsInOrdinalNameOrderWithTheirKeys()
    {
        var natives = new NativeSet(PolicyGate());
        natives.BindBaseSet();

        var rows = natives.Descriptors.Select(d => (d.Native.ToString(), d.Kind, d.EvidenceKey)).ToArray();

        Assert.Equal(new[]
        {
            ("Debug.MessageBox", NativeTargetKind.Static, "vm.native.debug_message_box"),
            ("Debug.Notification", NativeTargetKind.Static, "vm.native.debug_notification"),
        }, rows);
    }

    [Fact]
    public void EachSinkRecordsItsFirstArgumentUnderItsOwnPrefix()
    {
        var natives = new NativeSet(PolicyGate());
        natives.BindBaseSet();

        var results = new[]
        {
            natives.Invoke(NativeSet.DebugNotification, Args("b", "ignored")),
            natives.Invoke(NativeSet.DebugMessageBox, new[] { PapyrusValue.FromInt(7) }),
        };

        Assert.Equal(new[] { "notification: b", "messagebox: 7" }, natives.Traces);
        Assert.All(results, result => Assert.Equal(PapyrusValueKind.None, result.Kind));
    }

    [Fact]
    public void ASinkCalledWithNoArgumentsRecordsAnEmptyText()
    {
        var natives = new NativeSet(PolicyGate());
        natives.BindBaseSet();

        natives.Invoke(NativeSet.DebugNotification, Array.Empty<PapyrusValue>());
        natives.Invoke(NativeSet.DebugMessageBox, Array.Empty<PapyrusValue>());

        Assert.Equal(new[] { "notification: ", "messagebox: " }, natives.Traces);
    }

    [Fact]
    public void ANativeNameMatchesWithoutRegardToCase()
    {
        var natives = new NativeSet(PolicyGate());
        natives.BindBaseSet();

        natives.Invoke(new NativeId("DEBUG", "notification"), Args("x"));

        Assert.Equal(new[] { "notification: x" }, natives.Traces);
        Assert.Equal(0, natives.Refusals);
    }

    [Fact]
    public void BindingTheSameNameAgainReplacesItsBodyAndKeepsOneEntry()
    {
        var natives = new NativeSet(PolicyGate());
        var id = new NativeId("Lib", "Value");
        natives.Bind(id, NativeTargetKind.Static, NativeSet.MessageBoxKey, _ => PapyrusValue.FromInt(1));
        natives.Bind(new NativeId("LIB", "value"), NativeTargetKind.Static, NativeSet.NotificationKey, _ => PapyrusValue.FromInt(2));

        Assert.Equal(1, natives.Count);
        Assert.Equal(2, natives.Invoke(id, Array.Empty<PapyrusValue>()).Integer);
        Assert.Equal(NativeSet.NotificationKey, Assert.Single(natives.Descriptors).EvidenceKey);
    }

    [Fact]
    public void AnUnboundNameIsRefusedWithItsNameAndCountedEachTime()
    {
        var natives = new NativeSet(PolicyGate());

        var first = Assert.Throws<InvalidOperationException>(() => natives.Invoke(new NativeId("Game", "GetPlayer"), Array.Empty<PapyrusValue>()));
        Assert.Throws<InvalidOperationException>(() => natives.Invoke(new NativeId("Game", "GetPlayer"), Array.Empty<PapyrusValue>()));

        Assert.Equal("the native set does not bind Game.GetPlayer", first.Message);
        Assert.Equal(2, natives.Refusals);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankEvidenceKeyIsRejectedAndNothingIsBound(string key)
    {
        var natives = new NativeSet(PolicyGate());

        var error = Assert.Throws<ArgumentException>(() => natives.Bind(NativeSet.DebugNotification, NativeTargetKind.Static, key, _ => PapyrusValue.None));

        Assert.Equal("evidenceKey", error.ParamName);
        Assert.StartsWith("the native Debug.Notification must declare its evidence key", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, natives.Count);
    }

    [Fact]
    public void AnUnprovenKeyStillBindsAndEveryBindAndInvokeCountsAStop()
    {
        var gate = Gate((NativeSet.NotificationKey, "UNPROVEN"));
        var natives = new NativeSet(gate);

        natives.Bind(NativeSet.DebugNotification, NativeTargetKind.Static, NativeSet.NotificationKey, _ => PapyrusValue.None);
        Assert.Equal(1, natives.Count);
        Assert.Equal(1, gate.StopCount);

        natives.Invoke(NativeSet.DebugNotification, Array.Empty<PapyrusValue>());
        Assert.Equal(2, gate.StopCount);
        Assert.Equal(2, gate.Stops[NativeSet.NotificationKey]);
        Assert.Equal(0, natives.Refusals);
    }
}

public sealed class NestedVmadTests
{
    private static readonly PapyrusOwnerId Owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Ref:Probe.esp");

    static string? Resolve(uint raw) => raw == 0 ? null : $"{raw:X6}:Quests.esp";

    static VmadPropertyValue Plain => new(VmadValueKind.None, 0, 0, null, 0, 0f, false);

    static VmadPropertyValue Form(uint form) => Plain with { Kind = VmadValueKind.Object, ObjectFormId = form, Alias = -1 };

    static VmadPropertyValue Text(string text) => Plain with { Kind = VmadValueKind.Text, Text = text };

    static VmadPropertyValue Int(int value) => Plain with { Kind = VmadValueKind.Int, Integer = value };

    static VmadElementInfo Leaf(string name, byte type, VmadPropertyValue value, int structIndex, int index) =>
        new(value.Kind, name, structIndex, index, type, 1, value);

    static VmadElementInfo Node(string name, byte type, int structIndex, int index, params VmadElementInfo[] children) =>
        new(VmadValueKind.None, name, structIndex, index, type, 1, Plain) { Children = children };

    static VmadPropertyInfo Many(string name, byte type, uint declared, params VmadElementInfo[] rows) =>
        new(name, type, 1, Plain, declared) { ElementKind = VmadValueKind.StructMember, Elements = rows };

    static VmadPropertyInfo Scalar(string name, byte type, VmadPropertyValue value) => new(name, type, 1, value, 0);

    static VmadScriptInfo Script(string name, params VmadPropertyInfo[] properties) => new(name, 0, properties);

    static VmadElementInfo Inner() => Node("Inner", 7, 0, 0, Leaf("Depth", 3, Int(2), 0, 0), Leaf("Target", 1, Form(0x30), 0, 1));

    static VmadElementInfo Counts() => Node("Counts", 13, 0, 1, Leaf("", 3, Int(4), 0, 0), Leaf("", 3, Int(9), 0, 1));

    static string Json(BaseScripts.Result result) => JsonSerializer.Serialize(result.Scripts!,
        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });

    static DialogueInfoResult Present(VmadScriptInfo script) =>
        new(null, null, null, InfoFragmentState.Present, null, 3, 3, [], script);

    [Fact]
    public void ABaseStructWithANestedStructAndAScalarArrayBecomesNestedMembers()
    {
        var result = BaseScripts.Map([Script("S", Many("Config", 7, 2, Inner(), Counts()))], Resolve);
        Assert.False(result.Incomplete);
        var config = Assert.Single(Assert.Single(result.Scripts!).Properties);
        Assert.Equal("Struct", config.Type);
        var inner = config.Members![0];
        Assert.Equal(("Inner", "Struct"), (inner.Name, inner.Type));
        Assert.Equal(["2", "000030:Quests.esp"], inner.Members!.Select(member => member.Value!));
        var counts = config.Members[1];
        Assert.Equal(("Array", "Int"), (counts.Type, counts.ElementType));
        Assert.Equal(["4", "9"], counts.Elements!.Select(element => element.Value!));
    }

    [Fact]
    public void ABaseStructArrayCarriesAStructThatHoldsAStructAndAStructArray()
    {
        var items = Node("Items", 17, 1, 1,
            Node("", 7, 0, 0, Leaf("a", 3, Int(1), 0, 0)),
            Node("", 7, 0, 1, Leaf("a", 3, Int(2), 0, 0)));
        var result = BaseScripts.Map([Script("S", Many("List", 17, 2,
            Node("Inner", 7, 0, 0, Leaf("Depth", 3, Int(5), 0, 0)),
            Leaf("Name", 2, Text("t"), 1, 1),
            items))], Resolve);
        var list = Assert.Single(Assert.Single(result.Scripts!).Properties);
        Assert.Equal(("Array", "Struct"), (list.Type, list.ElementType));
        Assert.Equal(2, list.Elements!.Count);
        Assert.Equal("Inner", list.Elements[0].Members![0].Name);
        Assert.Equal("5", list.Elements[0].Members![0].Members![0].Value);
        var nested = list.Elements[1].Members!.Single(member => member.Name == "Items");
        Assert.Equal(("Array", "Struct"), (nested.Type, nested.ElementType));
        Assert.Equal(["1", "2"], nested.Elements!.Select(item => item.Members![0].Value!));
    }

    [Fact]
    public void ANestedMemberWithNoDecodedChildrenIsRefusedByName()
    {
        var result = BaseScripts.Map([Script("S", Many("Config", 7, 2,
            Node("Empty", 7, 0, 0), Node("Missing", 13, 0, 1) with { Children = null }))], Resolve);
        var members = Assert.Single(Assert.Single(result.Scripts!).Properties).Members!;
        Assert.All(members, member => Assert.NotNull(member.Unsupported));
        Assert.Equal(["Empty", "Missing"], members.Select(member => member.Name));
    }

    [Fact]
    public void ANestedValueSurvivesTheMetadataRoundTripAsNestedScriptValues()
    {
        var result = BaseScripts.Map([Script("First", Many("Config", 7, 2, Inner(), Counts()))], Resolve);
        var attachment = Assert.Single(ScriptAttachments.Parse(Json(result)));
        var config = Assert.Single(attachment.Values);
        Assert.True(config.IsSupported);
        Assert.Equal(ScriptValueKind.Struct, config.Kind);
        Assert.Equal(ScriptValueKind.Struct, config.Members![0].Kind);
        Assert.Equal(["4", "9"], config.Members[1].Elements!.Select(element => element.Value!));
    }

    [Fact]
    public void AStopNamesTheScriptAndPropertyInsteadOfMarkingTheOwnerIncomplete()
    {
        var stopped = Script("Second", Scalar("Count", 3, Int(7))) with
        {
            Unsupported = true,
            Stop = new VmadReadStop(1, "Hard", 6, 4),
        };
        var whole = Script("First", Scalar("Count", 3, Int(1))) with { Unsupported = true, Stop = stopped.Stop };
        var result = BaseScripts.Map([whole, stopped], Resolve);
        Assert.False(result.Incomplete);
        Assert.Equal(["First", "Second"], result.Scripts!.Select(script => script.Name));
        Assert.Equal(["Count"], result.Scripts[0].Properties.Select(property => property.Name));
        var hard = result.Scripts[1].Properties[^1];
        Assert.Equal(("Hard", "Unsupported"), (hard.Name, hard.Type));
        Assert.Contains("type 6", hard.Unsupported);
        Assert.Contains("2 later script(s)", hard.Unsupported);
    }

    [Fact]
    public void AnUnsupportedReadWithNoUsableStopStillMakesTheOwnerIncomplete()
    {
        Assert.True(BaseScripts.Map([Script("S") with { Unsupported = true }], Resolve).Incomplete);
        Assert.True(BaseScripts.Map([Script("S") with { Unsupported = true, Stop = new VmadReadStop(3, "Hard", 6, 4) }], Resolve).Incomplete);
        Assert.False(BaseScripts.Map([Script("S")], Resolve).Incomplete);
    }

    [Fact]
    public void AStoppedScriptAttachesWithOnlyTheStoppedPropertyUnboundAndNamed()
    {
        using var session = GameSessionTests.Session();
        var stopped = Script("First", Scalar("Count", 3, Int(7))) with
        {
            Unsupported = true,
            Stop = new VmadReadStop(0, "Hard", 6, 1),
        };
        var read = BaseScripts.Map([stopped], Resolve);
        var result = session.AttachReference("Cell", Owner, Json(read), sourceUnsupported: read.Incomplete);
        Assert.Null(result.Refusal);
        var instance = Assert.Single(result.Instances);
        Assert.Equal(PapyrusValue.FromInt(7), instance.Properties["Count"]);
        Assert.False(instance.Properties.ContainsKey("Hard"));
        var issue = Assert.Single(result.Issues);
        Assert.Equal(("First", "Hard"), (issue.Script, issue.Property));
        Assert.Contains("stopped reading", issue.Reason);
        Assert.Equal((0, 1), (session.RefusedReferences, session.PartialReferences));
    }

    [Fact]
    public void AnInfoStructHoldingAStructAndAnArrayBindsAsOneNestedValue()
    {
        var parse = InfoVmad.Of(Present(Script("F_Info", Many("Config", 7, 2, Inner(), Counts()))), Resolve);
        Assert.Null(parse.Failure);
        var config = Assert.Single(parse.Properties);
        Assert.Equal(2, config.ElementCount);
        Assert.Equal(["Depth", "Target"], config.Members![0].Members!.Select(member => member.Name));
        Assert.Equal("000030:Quests.esp", config.Members[0].Members![1].Object);
        Assert.Equal([4L, 9L], config.Members[1].Elements!.Select(element => element.Integer!.Value));

        var bound = Assert.Single(VmadValueBinder.Bind(Owner, parse.Properties).Properties);
        Assert.Equal(BoundKind.Struct, bound.Kind);
        Assert.Equal(2, bound.Value.Members!["Inner"].Members!["Depth"].Integer);
        Assert.Equal(new long[] { 4, 9 }, bound.Value.Members["Counts"].Elements!.Select(element => element.Integer).ToArray());
    }

    [Fact]
    public void AnInfoStructArrayCarriesANestedStructArrayMember()
    {
        var items = Node("Items", 17, 0, 0, Node("", 7, 0, 0, Leaf("a", 3, Int(1), 0, 0)), Node("", 7, 0, 1, Leaf("a", 3, Int(2), 0, 0)));
        var parse = InfoVmad.Of(Present(Script("F_Info", Many("List", 17, 1, items))), Resolve);
        Assert.Null(parse.Failure);
        var list = Assert.Single(parse.Properties);
        Assert.Equal(("Array", "Struct"), (list.Type, list.ElementType));
        var nested = Assert.Single(Assert.Single(list.Elements!).Members!);
        Assert.Equal(("Items", "Array", "Struct"), (nested.Name, nested.Type, nested.ElementType));
        Assert.Equal(2, nested.ElementCount);
        Assert.Equal([1L, 2L], nested.Elements!.Select(element => element.Members![0].Integer!.Value));
    }

    [Fact]
    public void AnInfoNestedMemberWithoutChildrenRefusesTheWholeProperty()
    {
        var parse = InfoVmad.Of(Present(Script("F_Info", Many("Config", 7, 1, Node("Missing", 13, 0, 0) with { Children = null }))), Resolve);
        Assert.Null(parse.Failure);
        Assert.StartsWith("unsupported", Assert.Single(parse.Properties).Type);
    }

    [Fact]
    public void AnInfoFragmentScriptThatStoppedFailsTheParseWithTheStopNamed()
    {
        var stopped = Script("F_Info") with { Unsupported = true, Stop = new VmadReadStop(0, "Hard", 6, 1) };
        var parse = InfoVmad.Of(Present(stopped), Resolve);
        Assert.Contains("stopped at property Hard", parse.Failure);
    }

    static VmadElementInfo Chain(int levels) => levels == 0
        ? Leaf("leaf", 3, Int(1), 0, 0)
        : Node("n", 7, 0, 0, Chain(levels - 1));

    [Fact]
    public void ABaseStructNestedPastTheBinderCapIsRefusedAtTheDeepestStructByName()
    {
        var fits = Assert.Single(Assert.Single(BaseScripts.Map([Script("S", Many("Config", 7, 1, Chain(15)))], Resolve).Scripts!).Properties);
        var deepest = fits;
        while (deepest.Members is { } members) deepest = members[0];
        Assert.Null(deepest.Unsupported);

        var over = Assert.Single(Assert.Single(BaseScripts.Map([Script("S", Many("Config", 7, 1, Chain(16)))], Resolve).Scripts!).Properties);
        deepest = over;
        while (deepest.Members is { } members) deepest = members[0];
        Assert.Contains("deeper than 16 levels", deepest.Unsupported);
    }

    [Fact]
    public void AnInfoStructNestedPastTheBinderCapRefusesTheProperty()
    {
        var fits = Assert.Single(InfoVmad.Of(Present(Script("F_Info", Many("Config", 7, 1, Chain(15)))), Resolve).Properties);
        Assert.Equal("Struct", fits.Type);
        Assert.Equal(BoundKind.Struct, Assert.Single(VmadValueBinder.Bind(Owner, [fits]).Properties).Kind);

        var over = Assert.Single(InfoVmad.Of(Present(Script("F_Info", Many("Config", 7, 1, Chain(16)))), Resolve).Properties);
        Assert.StartsWith("unsupported", over.Type);
    }
}

public class NpcNativeGateTests
{
    private static JsonElement Load()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        return JsonDocument.Parse(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "npc-native-gate.json")))).RootElement;
    }

    private static string Name(NativeId id) => $"{id.Script}.{id.Function}";

    private static string Classify(string native)
    {
        bool Is(params GameplayNativeFamily[] families) => families.Any(family => Name(family.Native).Equals(native, StringComparison.OrdinalIgnoreCase));
        if (Is(CombatNativeAdapters.IsDeadFamily)) return "bound_gated";
        if (Is(PerkNativeAdapters.AddFamily)) return "player_only";
        if (Is(CoreNativeAdapters.TimeFamily, CoreNativeAdapters.PlayerFamily,
                CoreNativeAdapters.WarningFamily, CoreNativeAdapters.ErrorFamily,
                CrimeFactionNativeAdapters.GetFamily, FactionNativeAdapters.InFamily, InventoryNativeAdapters.AddFamily, ReferenceLinkNativeAdapters.GetFamily,
                ReferenceTimerNativeAdapters.StartFamily, ReferenceTimerNativeAdapters.CancelFamily,
                ReferenceTimerNativeAdapters.StartGameTimeFamily, ReferenceTimerNativeAdapters.CancelGameTimeFamily,
                FormLookupNativeAdapters.FromFileFamily, FormLookupNativeAdapters.GlobalValueFamily,
                CustomEventNativeAdapters.RegisterFamily, CustomEventNativeAdapters.UnregisterFamily,
                KeywordNativeAdapters.AddFamily, KeywordNativeAdapters.RemoveFamily, KeywordNativeAdapters.HasFamily,
                ActorPackageNativeAdapters.EvaluateFamily, ActorValueNativeAdapters.SetFamily, ActorValueNativeAdapters.GetFamily, ActorValueNativeAdapters.ModFamily,
                ActorRuntimeNativeAdapters.AddSpellFamily, ActorRuntimeNativeAdapters.GetAllCombatTargetsFamily,
                ActorRuntimeNativeAdapters.IsDoingFavorFamily, ActorRuntimeNativeAdapters.SetDoingFavorFamily,
                ReferenceLocationAndWorkshopNativeAdapters.ClearFromOldLocationsFamily,
                ReferenceLocationAndWorkshopNativeAdapters.SetLocRefTypeFamily,
                ReferenceLocationAndWorkshopNativeAdapters.IsWithinBuildableAreaFamily)) return "bound";
        var gameSettingFloat = new NativeId("Game", "GetGameSettingFloat");
        if (WorldStateServiceNativeAdapters.Adopted.Contains(gameSettingFloat) && Name(gameSettingFloat).Equals(native, StringComparison.OrdinalIgnoreCase)) return "bound";
        if (new[] { "Debug.Trace", "Math.abs", "Utility.RandomFloat", "Debug.TraceStack", "Form.HasKeyword" }.Contains(native, StringComparer.OrdinalIgnoreCase)) return "bound";
        if (native.Equals("Game.GetRealHoursPassed", StringComparison.OrdinalIgnoreCase)
            && OpenCwPapyrusGeneratedRegistry.PapyrusNatives.Any(entry => entry.PrimaryKey.Equals(native, StringComparison.OrdinalIgnoreCase))) return "bound";
        if (new[] { "FormList.GetAt", "FormList.GetSize" }.Contains(native, StringComparer.OrdinalIgnoreCase)) return "bound";
        if (new[] { "ObjectReference.Is3DLoaded", "ObjectReference.GetBaseObject" }.Contains(native, StringComparer.OrdinalIgnoreCase)) return "bound";
        if (ReferenceWorldServiceNativeAdapters.Adopted.Concat(ReferenceServiceNativeAdapters.Adopted)
            .Select(Name).Contains(native, StringComparer.OrdinalIgnoreCase)) return "bound";
        if (new[] { SceneNativeAdapters.StartNative, SceneNativeAdapters.SayNative, SceneNativeAdapters.SayCustomNative }.Select(Name).Contains(native, StringComparer.OrdinalIgnoreCase)) return "bound";
        if (UnsupportedNativeAdapters.Table.Any(entry => $"{entry.Script}.{entry.Function}".Equals(native, StringComparison.OrdinalIgnoreCase))) return "unsupported";
        return UiServices.Natives.Contains(native, StringComparer.OrdinalIgnoreCase) ? "ui_bound" : "unbound";
    }

    [Fact]
    public void EveryRecordedNativeStateMatchesWhatProductionBinds()
    {
        var natives = Load().GetProperty("natives").EnumerateArray().ToArray();

        Assert.Equal(56, natives.Length);
        Assert.All(natives, entry =>
            Assert.Equal(Classify(entry.GetProperty("native").GetString()!), entry.GetProperty("state").GetString()));
    }

    [Fact]
    public void EveryNativeAScriptCallsIsListedWithThatScript()
    {
        var gate = Load();
        var listed = gate.GetProperty("natives").EnumerateArray().ToDictionary(
            entry => entry.GetProperty("native").GetString()!,
            entry => entry.GetProperty("scripts").EnumerateArray().Select(script => script.GetString()!).ToHashSet());

        foreach (var script in gate.GetProperty("scripts").EnumerateArray())
        {
            var name = script.GetProperty("name").GetString()!;
            foreach (var native in script.GetProperty("natives").EnumerateArray().Select(entry => entry.GetString()!))
                Assert.Contains(name, listed[native]);
        }
        Assert.Equal(listed.Values.SelectMany(scripts => scripts).Distinct().Order(),
            gate.GetProperty("scripts").EnumerateArray().Select(script => script.GetProperty("name").GetString()!).Order());
    }

    [Fact]
    public void EveryScriptAttachedToAnNpcIsAnalysed()
    {
        var gate = Load();
        var analysed = gate.GetProperty("scripts").EnumerateArray().Select(script => script.GetProperty("name").GetString()!).ToHashSet();

        Assert.All(gate.GetProperty("npcs").EnumerateArray().SelectMany(npc => npc.GetProperty("scripts").EnumerateArray()),
            script => Assert.Contains(script.GetString()!, analysed));
    }

    [Fact]
    public void ActorIsDeadIsTheOnlyGatedNativeAndGetCrimeFactionIsBound()
    {
        var natives = Load().GetProperty("natives").EnumerateArray()
            .Select(entry => (Native: entry.GetProperty("native").GetString()!, State: entry.GetProperty("state").GetString()!)).ToArray();

        Assert.Equal(new[] { "Actor.IsDead" }, natives.Where(entry => entry.State == "bound_gated").Select(entry => entry.Native));
        Assert.Contains(natives, entry => entry.Native == "Actor.GetCrimeFaction" && entry.State == "bound");
        Assert.Contains(natives, entry => entry.Native == "Actor.AddSpell" && entry.State == "bound");
    }
}

public sealed class P5ReviewFixTests
{
    private const string Walker = "A2:Test.esm";

    private static SceneDef NonIgnoringPackageDef() => new(SceneSaveLoadTests.SceneKey, SceneSaveLoadTests.Quest,
        new[] { new ScenePhaseDef(0, "p0", null, null), new ScenePhaseDef(1, "p1", null, null), new ScenePhaseDef(2, "p2", null, null) },
        new[]
        {
            new SceneActionDef("Walk", SceneActionKind.Package, 2, 0, 2, false, "Pkg", 0),
            new SceneActionDef("Say1", SceneActionKind.Dialogue, 1, 1, 1, false, "T1", 0),
            new SceneActionDef("Say2", SceneActionKind.Dialogue, 3, 2, 2, false, "T2", 0),
        }, null, 10);

    [Fact]
    public void APackageActionThatDoesNotIgnoreCompletionAndEndsInALaterPhaseIsReleasedNotLeaked()
    {
        var game = new SceneSaveLoadTests.Game(NonIgnoringPackageDef());
        game.Scenes.Start(SceneSaveLoadTests.SceneKey);

        game.Run(30);

        Assert.True(game.Scenes.ReportOf(SceneSaveLoadTests.SceneKey)!.Completed);
        Assert.Null(game.World.Overrides.Of(Walker));
        Assert.Equal(0, game.World.Overrides.Count);
    }

    [Fact]
    public void ACancelledSceneLeavesNoForcedPackageWhateverTheActionFlags()
    {
        var game = new SceneSaveLoadTests.Game(NonIgnoringPackageDef());
        game.Scenes.Start(SceneSaveLoadTests.SceneKey);
        game.Run(0.5);

        game.Scenes.StopAll();

        Assert.Equal(0, game.World.Overrides.Count);
    }

    [Fact]
    public void TwoScenesSharingAPackageOnOneActorEachHoldItUntilTheirOwnEnd()
    {
        var book = new PackageOverrideBook<string>();
        book.Begin("a", "P", "v");
        book.Begin("a", "P", "v");

        Assert.True(book.End("a", "P"));
        Assert.Equal("v", book.Of("a"));
        Assert.True(book.End("a", "P"));
        Assert.Null(book.Of("a"));
        Assert.False(book.End("a", "P"));
    }

    [Fact]
    public void AResumeThatThrowsIsRecordedKeptInTheSaveAndDoesNotStopTheQueue()
    {
        var game = new SceneSaveLoadTests.Game();
        var runtime = new SceneRuntime(key => key == "bad" ? throw new InvalidOperationException("boom") : SceneSaveLoadTests.Def(), game.World);
        var queue = new SceneResumeQueue();
        queue.Enqueue(new[] { new SceneRunState("bad", 1), new SceneRunState(SceneSaveLoadTests.SceneKey, 1) });

        var (resumed, _) = queue.Tick(0.1, runtime);

        Assert.Equal(1, resumed);
        Assert.Equal(0, queue.Pending);
        Assert.Contains(new SceneRunState("bad", 1), queue.States);
        Assert.Contains(queue.Refusals, text => text.Contains("bad") && text.Contains("boom"));
        queue.Clear();
        Assert.Empty(queue.States);
        Assert.Empty(queue.Refusals);
    }

    [Fact]
    public void ALoadClearsTheAliasFillCacheAsWellAsTheForcedOverrides()
    {
        var fills = 0;
        var aliases = new QuestAliasResolver(_ => { fills++; return new[] { new AliasFillDef("q", 1, true, "t") }; }, _ => "live");
        Assert.Equal("live", aliases.Resolve("q", 1));
        Assert.Equal("live", aliases.Resolve("q", 1));
        Assert.Equal(1, fills);

        SceneStateSave.Restore(SceneStateSnapshot.Empty, null, aliases, null);
        aliases.Resolve("q", 1);

        Assert.Equal(2, fills);
    }
}

public sealed class ReferenceAnimationNativeAdaptersTests : HostFixture
{
    private static readonly PapyrusOwnerId Lever = PapyrusOwnerId.ForPlacedReference("000800:Base.esm", "000A00");

    private IScriptHost Host(HostKind kind, EvidenceGate gate, string body, List<bool> answers, PapyrusValue? receiver = null)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null,
                "bool Function PlayAnimation(string asAnimation) native",
                "bool Function PlayAnimationAndWait(string asAnimation, string asEventName) native",
                "bool Function WaitForAnimationEvent(string asEventName) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Self() global native",
                "Function Answer(bool value) global native"),
            new ScriptSpec("Caller", $"Scriptname Caller\nFunction Run()\n  ObjectReference target = Probe.Self()\n  {body}\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Self"), _ => receiver ?? PapyrusValue.FromObject(new EngineObjectReference(Lever)));
        host.RegisterNative(new NativeId("Probe", "Answer"), arguments =>
        {
            answers.Add(arguments[0].Flag);
            return PapyrusValue.None;
        });
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private static EvidenceGate Gate(string status = "APPROXIMATED") => TestHosts.Gate((ReferenceAnimationNativeAdapters.SystemKey, status));

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlayAnimationRecordsTheRequestAndAnswersFalseBecauseNothingPlayed(HostKind kind)
    {
        var answers = new List<bool>();
        var gate = Gate();
        var host = Host(kind, gate, "Probe.Answer(target.PlayAnimation(\"Open\"))", answers);
        var adapters = new ReferenceAnimationNativeAdapters(host, gate);
        var report = adapters.Bind();

        var result = Run(host);

        Assert.Equal(3, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { false }, answers.ToArray());
        Assert.Equal(new[] { new AnimationRequest("000A00", "Open", null) }, adapters.Requests.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlayAnimationAndWaitRecordsBothNamesAndNeverWaitsWhenNoClipIsKnown(HostKind kind)
    {
        var answers = new List<bool>();
        var gate = Gate();
        var host = Host(kind, gate, "Probe.Answer(target.PlayAnimationAndWait(\"Open\", \"Done\"))", answers);
        var adapters = new ReferenceAnimationNativeAdapters(host, gate);
        adapters.Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(0, host.WaitingCount);
        Assert.Equal(new[] { false }, answers.ToArray());
        Assert.Equal(new[] { new AnimationRequest("000A00", "Open", "Done") }, adapters.Requests.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheRecordKeepsTheLastRequestsAndCountsEveryOne(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate,
            "int index = 0\n  While index < 70\n    target.PlayAnimation(\"Open\")\n    index = index + 1\n  EndWhile\n  target.PlayAnimation(\"Last\")",
            new List<bool>());
        var adapters = new ReferenceAnimationNativeAdapters(host, gate);
        adapters.Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(71, adapters.RequestCount);
        Assert.Equal(ReferenceAnimationNativeAdapters.Capacity, adapters.Requests.Count);
        Assert.Equal("Last", adapters.Requests[^1].Animation);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnprovenGateStillBindsEveryNative(HostKind kind)
    {
        var gate = Gate("UNPROVEN");
        var host = Host(kind, gate, "target.PlayAnimation(\"Open\")", new List<bool>());

        var report = new ReferenceAnimationNativeAdapters(host, gate).Bind();

        Assert.Equal(3, report.Bound);
        Assert.All(report.Natives, outcome => Assert.Equal(AdapterState.Bound, outcome.State));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnimationRequestsResolveFilledAliasForEachActivatorState(HostKind kind)
    {
        const string quest = "000123:Base.esm";
        const string mobile = "000A00";
        var receiver = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(quest, 7)));
        var answers = new List<bool>();
        var gate = Gate();
        var host = Host(kind, gate, "Probe.Answer(target.PlayAnimation(\"Spin\"))\n  Probe.Answer(target.PlayAnimation(\"Chime\"))", answers, receiver);
        var clips = new Clips { Known = { [(mobile, "Spin")] = Clip("Spin", 1f), [(mobile, "Chime")] = Clip("Chime", 1f) } };
        var sink = new Sink();
        var playback = new ReferenceAnimations(clips, sink);
        var adapter = new ReferenceAnimationNativeAdapters(host, gate, playback,
            (key, alias) => key == quest && alias == 7 ? mobile : null);
        adapter.Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { true, true }, answers);
        Assert.Equal(new[] { new AnimationRequest(mobile, "Spin", null), new AnimationRequest(mobile, "Chime", null) }, adapter.Requests);
        Assert.Equal(new[] { "start Spin", "end Spin False", "start Chime" }, sink.Log);
    }

    private sealed class Clips : IAnimationClips
    {
        public Dictionary<(string, string), AnimationClip> Known { get; } = new();

        public AnimationClip? Find(string refKey, string animation) => Known.GetValueOrDefault((refKey, animation));
    }

    private sealed class Sink : IAnimationSink
    {
        public List<string> Log { get; } = new();

        public bool Loaded { get; set; } = true;

        public bool Finished { get; set; }

        public bool Completed(string refKey, AnimationClip clip) => Finished;

        public bool Available(string refKey) => Loaded;

        public void Started(string refKey, AnimationClip clip) => Log.Add($"start {clip.Name}");

        public void Ended(string refKey, AnimationClip clip, bool completed) => Log.Add($"end {clip.Name} {completed}");
    }

    private static AnimationClip Clip(string name, float seconds, params (float Time, string Text)[] keys) =>
        new(name, seconds, keys.Select(key => new AnimationKey(key.Time, key.Text)).ToArray());

    private static string[] Names(AnimationStep step) => step.Events.Select(raised => raised.Name).ToArray();

    [Fact]
    public void AClipRaisesItsTextKeysInOrderThenDoneAndMovesTheOpenStateThroughOpeningToOpen()
    {
        var clips = new Clips { Known = { [("A", "Open")] = Clip("Open", 2f, (0.5f, "Hit"), (1f, "Latch")) } };
        var sink = new Sink();
        var table = new ReferenceAnimations(clips, sink);

        Assert.True(table.Play("A", "Open"));
        Assert.Equal(ReferenceOpenNativeAdapters.StateOpening, table.OpenState("A"));
        Assert.Equal(new[] { "Hit" }, Names(table.Advance(0.6)));
        Assert.Equal(new[] { "Latch" }, Names(table.Advance(0.5)));
        Assert.Equal(ReferenceOpenNativeAdapters.StateOpening, table.OpenState("A"));
        Assert.Equal(new[] { "done" }, Names(table.Advance(1.0)));
        Assert.Equal(ReferenceOpenNativeAdapters.StateOpen, table.OpenState("A"));
        Assert.Equal(0, table.Playing);
        Assert.Equal(new[] { "start Open", "end Open True" }, sink.Log.ToArray());
        Assert.Empty(table.Advance(5).Events);
    }

    [Fact]
    public void ACloseClipReadsClosingThenClosedAndAPlainClipLeavesTheStateAlone()
    {
        var clips = new Clips { Known = { [("A", "Close")] = Clip("Close", 1f), [("A", "Play01")] = Clip("Play01", 1f) } };
        var table = new ReferenceAnimations(clips);

        Assert.Null(table.OpenState("A"));
        table.Play("A", "Play01");
        Assert.Null(table.OpenState("A"));
        table.Advance(2);
        table.Play("A", "Close");
        Assert.Equal(ReferenceOpenNativeAdapters.StateClosing, table.OpenState("A"));
        table.Advance(2);
        Assert.Equal(ReferenceOpenNativeAdapters.StateClosed, table.OpenState("A"));
    }

    [Fact]
    public void AWaitIsCompletedOnceByTheNamedEventBeforeTheClipEnds()
    {
        var clips = new Clips { Known = { [("A", "Open")] = Clip("Open", 2f, (1f, "Latch")) } };
        var table = new ReferenceAnimations(clips);

        Assert.True(table.Play("A", "Open", "latch", 5));
        Assert.Empty(table.Advance(0.9).Wakes);
        Assert.Equal(new[] { new AnimationWake(5, true) }, table.Advance(0.2).Wakes.ToArray());
        Assert.Empty(table.Advance(5).Wakes);
    }

    [Fact]
    public void AWaitForAnEventTheClipNeverRaisesIsStillReleasedAtTheClipEnd()
    {
        var clips = new Clips { Known = { [("A", "Open")] = Clip("Open", 1f) } };
        var table = new ReferenceAnimations(clips);

        table.Play("A", "Open", "Never", 9);

        Assert.Empty(table.Advance(0.5).Wakes);
        Assert.Equal(new[] { new AnimationWake(9, true) }, table.Advance(0.6).Wakes.ToArray());
    }

    [Fact]
    public void ANewClipOnTheSameReferenceReleasesTheOldWaitWithFalseAndAnInterruptedOpenSettlesOpen()
    {
        var clips = new Clips { Known = { [("A", "Open")] = Clip("Open", 4f), [("A", "Play01")] = Clip("Play01", 1f) } };
        var sink = new Sink();
        var table = new ReferenceAnimations(clips, sink);
        table.Play("A", "Open", "Done", 7);

        table.Play("A", "Play01");

        Assert.Equal(ReferenceOpenNativeAdapters.StateOpen, table.OpenState("A"));
        Assert.Equal(new[] { new AnimationWake(7, false) }, table.Advance(0.1).Wakes.ToArray());
        Assert.Equal(new[] { "start Open", "end Open False", "start Play01" }, sink.Log.ToArray());
        Assert.Empty(table.Advance(0.1).Wakes);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    public void AClipWithNoUsableLengthOrAnUnknownNameIsNotPlayed(float seconds)
    {
        var clips = new Clips { Known = { [("A", "Open")] = Clip("Open", seconds) } };
        var table = new ReferenceAnimations(clips);

        Assert.False(table.Play("A", "Open", "Done", 3));
        Assert.False(table.Play("A", "Missing"));
        Assert.Equal(0, table.Playing);
        Assert.Empty(table.Advance(1).Wakes);
    }

    [Fact]
    public void ClearDropsTracksAndStatesWithoutCompletingTheirWaits()
    {
        var clips = new Clips { Known = { [("A", "Open")] = Clip("Open", 4f) } };
        var table = new ReferenceAnimations(clips);
        table.Play("A", "Open", "Done", 7);
        table.Play("A", "Open");

        table.Clear();

        Assert.Equal(0, table.Playing);
        Assert.Empty(table.Advance(10).Wakes);
        Assert.Null(table.OpenState("A"));
    }

    private static NifAnimSequenceInfo Sequence(string name, float start, float stop, float frequency = 1f, int textKeys = -1, params string[] controlled) => new()
    {
        Block = 1, Name = name, Weight = 1f, TextKeysRef = textKeys, Cycle = 2, Frequency = frequency, StartTime = start, StopTime = stop,
        ManagerRef = -1, AccumRoot = "",
        Controlled = controlled.Select(node => new NifAnimControlled { NodeName = node, ControllerType = "NiTransformController", InterpolatorId = "", InterpolatorRef = -1, ControllerRef = -1, Priority = 0 }).ToArray(),
    };

    private static NifAnimPoseInfo Pose(string node, Vector3 translation, Vector4 rotation) =>
        new() { NodeName = node, Translation = translation, Rotation = rotation, Scale = 1f };

    private static readonly Vector4 NifIdentity = new(1, 0, 0, 0);

    private static IReadOnlyList<NifAnimPoseInfo> Lift(int block, float time) => [Pose("Lift", new Vector3(0, 0, 5 + 10 * time), NifIdentity)];

    private sealed class SteppedSink : IAnimationSink
    {
        public List<double> Times { get; } = new();

        public void Started(string refKey, AnimationClip clip)
        {
        }

        public void Ended(string refKey, AnimationClip clip, bool completed)
        {
        }

        public void Stepped(string refKey, AnimationClip clip, double seconds) => Times.Add(seconds);
    }

    [Fact]
    public void ARootOnlyClipSamplesTheRootRelativeToItsRestPoseAndClampsAtTheEnds()
    {
        var root = new NifRoot("Lift", new Vector3(0, 0, 5), Quaternion.Identity);
        var clip = NifAnimationClips.From([Sequence("Open", 0f, 2f, 1f, -1, "Lift")], _ => [], "Open", root, Lift)!;

        Assert.Null(clip.PoseBlocked);
        Assert.Equal(Vector3.Zero, clip.Root!.At(0).Translation);
        Assert.Equal(10.0, clip.Root.At(1).Translation.Z, 3);
        Assert.Equal(5.0, clip.Root.At(0.5).Translation.Z, 3);
        Assert.Equal(20.0, clip.Root.At(2).Translation.Z, 3);
        Assert.Equal(20.0, clip.Root.At(9).Translation.Z, 3);
        Assert.Equal(Vector3.Zero, clip.Root.At(-1).Translation);
    }

    [Fact]
    public void ARootRotatingAboutItsRestPivotGivesAQuarterTurnDeltaWithNoTranslationAndAGodotUpAxis()
    {
        var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var root = new NifRoot("Lift", new Vector3(1, 0, 0), quarter);
        IReadOnlyList<NifAnimPoseInfo> Half(int block, float time) => [Pose("Lift", new Vector3(0, 1, 0), new Vector4(0, 0, 0, 1))];

        var clip = NifAnimationClips.From([Sequence("Open", 0f, 1f, 1f, -1, "Lift")], _ => [], "Open", root, Half)!;
        var delta = clip.Root!.At(1);
        var turned = Vector3.Transform(Vector3.UnitX, delta.Rotation);
        var godot = delta.ToGodot(0.01f);

        Assert.Equal(0.0, turned.X, 3);
        Assert.Equal(1.0, turned.Y, 3);
        Assert.Equal(0.0, delta.Translation.Length(), 3);
        Assert.Equal(Math.Sin(Math.PI / 4), godot.Rotation.Y, 3);
        Assert.Equal(0.0, godot.Rotation.Z, 3);
        Assert.Equal(0.2, new RootDelta(new Vector3(0, 0, 20), Quaternion.Identity).ToGodot(0.01f).Translation.Y, 5);
    }

    [Fact]
    public void AClipThatAnimatesASubBlockIsBlockedWithAReasonAndAClipWithNoRootInfoHasNoPoseAtAll()
    {
        var root = new NifRoot("Lift", Vector3.Zero, Quaternion.Identity);

        var blocked = NifAnimationClips.From([Sequence("Open", 0f, 2f, 1f, -1, "Lift", "Door")], _ => [], "Open", root, Lift)!;
        var bare = NifAnimationClips.From([Sequence("Open", 0f, 2f, 1f, -1, "Lift")], _ => [], "Open")!;
        var none = NifAnimationClips.From([Sequence("Open", 0f, 2f)], _ => [], "Open", root, Lift)!;

        Assert.Null(blocked.Root);
        Assert.Contains("1 node(s)", blocked.PoseBlocked);
        Assert.Null(bare.Root);
        Assert.Null(bare.PoseBlocked);
        Assert.Null(none.Root);
        Assert.Null(none.PoseBlocked);
    }

    [Fact]
    public void ARootThatTheSequenceNeverEvaluatesBlocksTheClipInsteadOfGuessingAPose()
    {
        var root = new NifRoot("Lift", Vector3.Zero, Quaternion.Identity);

        var clip = NifAnimationClips.From([Sequence("Open", 0f, 2f, 1f, -1, "Lift")], _ => [], "Open", root, (block, time) => [])!;

        Assert.Null(clip.Root);
        Assert.NotNull(clip.PoseBlocked);
    }

    [Fact]
    public void SinkDispatchFollowsReplacementCompletionAndClearForEachReference()
    {
        var clips = new Clips { Known = { [("A", "First")] = Clip("First", 2f), [("A", "Next")] = Clip("Next", 1f), [("B", "First")] = Clip("First", 2f) } };
        var sink = new DispatchSink();
        var table = new ReferenceAnimations(clips, sink);
        Assert.True(table.Play("A", "First"));
        Assert.True(table.Play("B", "First"));
        table.Advance(0.5);
        Assert.True(table.Play("A", "Next"));
        table.Advance(1);
        table.Clear();
        Assert.Equal(new[] { "start A First", "step A First 0.5", "end A First False", "start A Next", "step A Next 1", "end A Next True" }, sink.Log.Where(entry => entry.Contains(" A ")));
        Assert.Equal(new[] { "start B First", "step B First 0.5", "step B First 1.5", "end B First False" }, sink.Log.Where(entry => entry.Contains(" B ")));
    }

    private sealed class DispatchSink : IAnimationSink
    {
        public List<string> Log { get; } = new();
        public void Started(string key, AnimationClip clip) => Log.Add($"start {key} {clip.Name}");
        public void Stepped(string key, AnimationClip clip, double time) => Log.Add($"step {key} {clip.Name} {time.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        public void Ended(string key, AnimationClip clip, bool completed) => Log.Add($"end {key} {clip.Name} {completed}");
    }

    [Fact]
    public void TheSinkIsSteppedWithTheClampedClipTimeEveryAdvance()
    {
        var clips = new Clips { Known = { [("A", "Open")] = Clip("Open", 2f) } };
        var sink = new SteppedSink();
        var table = new ReferenceAnimations(clips, sink);
        table.Play("A", "Open");

        table.Advance(0.5);
        table.Advance(5);

        Assert.Equal(new[] { 0.5, 2.0 }, sink.Times.ToArray());
    }

    [Fact]
    public void ANifSequenceBecomesAClipWithKeysInClipSecondsDroppingKeysOutsideItAndSortedByTime()
    {
        var sequences = new[] { Sequence("Idle", 0f, 9f), Sequence("Open", 1f, 3f, 2f, textKeys: 5) };
        IReadOnlyList<NifAnimTextKeyInfo> Keys(int block) => block == 5
            ? [new() { Time = 2.5f, Text = "b" }, new() { Time = 1.5f, Text = "a" }, new() { Time = 4f, Text = "late" }, new() { Time = 0f, Text = "early" }]
            : [];

        var clip = NifAnimationClips.From(sequences, Keys, "open")!;

        Assert.Equal("Open", clip.Name);
        Assert.Equal(1f, clip.Seconds);
        Assert.Equal(new[] { new AnimationKey(0.25f, "a"), new AnimationKey(0.75f, "b") }, clip.Keys.ToArray());
    }

    [Fact]
    public void ATextKeyIsOneEventPerLineWithTheLineBreaksAndSpacesRemoved()
    {
        var clip = NifAnimationClips.From([Sequence("Open", 0f, 2f, textKeys: 5)],
            _ => [new() { Time = 1f, Text = "transitionComplete\r\n" }, new() { Time = 2f, Text = " SoundPlay.A\r\n\r\nend" }], "Open")!;

        Assert.Equal(new[] { new AnimationKey(1f, "transitionComplete"), new AnimationKey(2f, "SoundPlay.A"), new AnimationKey(2f, "end") }, clip.Keys.ToArray());
    }

    [Fact]
    public void AClipThePlayerFinishesEarlyStillRaisesItsRemainingKeysBeforeDone()
    {
        var clips = new Clips { Known = { [("A", "Open")] = Clip("Open", 2f, (2f, "TransitionComplete")) } };
        var sink = new Sink();
        var table = new ReferenceAnimations(clips, sink);
        table.Play("A", "Open");
        Assert.Empty(table.Advance(1.9).Events);

        sink.Finished = true;

        Assert.Equal(new[] { "TransitionComplete", "done" }, Names(table.Advance(0)));
        Assert.Equal(new[] { "start Open", "end Open True" }, sink.Log.ToArray());
    }

    [Theory]
    [InlineData(2f, 2f, 1f)]
    [InlineData(3f, 1f, 1f)]
    [InlineData(0f, 2f, 0f)]
    public void ANifSequenceWithNoPositiveFiniteLengthOrAMissingNameIsNoClip(float start, float stop, float frequency)
    {
        var sequences = new[] { Sequence("Open", start, stop, frequency) };

        Assert.Null(NifAnimationClips.From(sequences, _ => [], "Open"));
        Assert.Null(NifAnimationClips.From(new[] { Sequence("Open", 0f, 2f) }, _ => [], "Close"));
    }

    [Fact]
    public void ANifSequenceWithNoTextKeyBlockIsAClipWithoutKeysAndNeverReadsTheBlock()
    {
        var clip = NifAnimationClips.From([Sequence("Open", 0f, 2f)], _ => throw new InvalidOperationException("must not read"), "Open")!;

        Assert.Equal(2f, clip.Seconds);
        Assert.Empty(clip.Keys);
    }

    private IScriptHost ClipHost(HostKind kind, EvidenceGate gate, List<bool> answers, List<string> heard)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ScriptObject", null,
                "bool Function RegisterForAnimationEvent(ObjectReference akSender, string asEventName) native",
                "Function UnregisterForAnimationEvent(ObjectReference akSender, string asEventName) native"),
            TestHosts.Stub("ObjectReference", "ScriptObject",
                "bool Function PlayAnimation(string asAnimation) native",
                "bool Function PlayAnimationAndWait(string asAnimation, string asEventName) native",
                "bool Function WaitForAnimationEvent(string asEventName) native",
                "bool Function PlaySyncedAnimationAndWaitSS(string asAnimation, string asEventName, ObjectReference akOther, string asOtherAnimation, string asOtherEvent) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Self() global native",
                "ObjectReference Function Other() global native",
                "Function Answer(bool value) global native",
                "Function Heard(string value) global native"),
            new ScriptSpec("SyncCaller", "Scriptname SyncCaller\nFunction Run()\n  ObjectReference target = Probe.Self()\n  ObjectReference other = Probe.Other()\n  Probe.Answer(target.PlaySyncedAnimationAndWaitSS(\"Open\", \"Done\", other, \"Open\", \"Done\"))\nEndFunction\n"),
            new ScriptSpec("Waiter", "Scriptname Waiter\nFunction Run()\n  ObjectReference target = Probe.Self()\n  target.PlayAnimation(\"Open\")\n  Probe.Answer(target.WaitForAnimationEvent(\"Latch\"))\nEndFunction\n"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n  ObjectReference target = Probe.Self()\n  Probe.Answer(target.PlayAnimationAndWait(\"Open\", \"Done\"))\nEndFunction\n"),
            new ScriptSpec("InitCaller", "Scriptname InitCaller\nEvent OnInit()\n  ObjectReference target = Probe.Self()\n  Probe.Answer(target.PlayAnimationAndWait(\"Open\", \"Done\"))\nEndEvent\n"),
            new ScriptSpec("Listener", "Scriptname Listener extends ObjectReference\nFunction Listen(ObjectReference akSender)\n  RegisterForAnimationEvent(akSender, \"Latch\")\nEndFunction\nEvent OnAnimationEvent(ObjectReference akSource, string asEventName)\n  Probe.Heard(asEventName)\nEndEvent\n"),
            new ScriptSpec("SelfListener", "Scriptname SelfListener extends ObjectReference\nFunction Listen()\n  RegisterForAnimationEvent(Self, \"Latch\")\nEndFunction\nEvent OnAnimationEvent(ObjectReference akSource, string asEventName)\n  Probe.Heard(asEventName)\nEndEvent\n"),
            new ScriptSpec("ComListener", "Scriptname ComListener extends ObjectReference\nFunction Listen(ObjectReference akSender)\n  RegisterForAnimationEvent(akSender, \"comEnd\")\nEndFunction\nFunction StopListening(ObjectReference akSender)\n  UnregisterForAnimationEvent(akSender, \"comEnd\")\nEndFunction\nEvent OnAnimationEvent(ObjectReference akSource, string asEventName)\n  Probe.Heard(asEventName)\nEndEvent\n"),
            new ScriptSpec("Deaf", "Scriptname Deaf extends ObjectReference\nEvent OnAnimationEvent(ObjectReference akSource, string asEventName)\n  Probe.Heard(asEventName)\nEndEvent\n"),
            new ScriptSpec("Unhooked", "Scriptname Unhooked extends ObjectReference\nEvent OnAnimationEventUnregistered(ObjectReference akSource, string asEventName)\n  Probe.Heard(asEventName)\nEndEvent\n"),
            new ScriptSpec("Shared", "Scriptname Shared\nFunction Hold(ObjectReference akTarget) global\n  Probe.Answer(akTarget.WaitForAnimationEvent(\"Latch\"))\nEndFunction\n"),
            new ScriptSpec("Relay", "Scriptname Relay\nFunction ViaEvent(Waiter akOther)\n  akOther.Run()\n  Probe.Heard(\"back\")\nEndFunction\nFunction ViaPlay(Caller akOther)\n  akOther.Run()\n  Probe.Heard(\"back\")\nEndFunction\nFunction ViaSync(SyncCaller akOther)\n  akOther.Run()\n  Probe.Heard(\"back\")\nEndFunction\nFunction ViaGlobal()\n  ObjectReference target = Probe.Self()\n  target.PlayAnimation(\"Open\")\n  Shared.Hold(target)\n  Probe.Heard(\"back\")\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Self"), _ => PapyrusValue.FromObject(new EngineObjectReference(Lever)));
        host.RegisterNative(new NativeId("Probe", "Answer"), arguments =>
        {
            answers.Add(arguments[0].Flag);
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Heard"), arguments =>
        {
            heard.Add(arguments[0].Text ?? "");
            return PapyrusValue.None;
        });
        return host;
    }

    private static Clips OpenClip() => new() { Known = { [("000A00", "Open")] = Clip("Open", 1f, (0.5f, "Latch")) } };

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlayAnimationAndWaitSuspendsTheScriptUntilTheClipEventAndThenAnswersTrue(HostKind kind)
    {
        var answers = new List<bool>();
        var gate = Gate();
        var host = ClipHost(kind, gate, answers, new List<string>());
        var table = new ReferenceAnimations(OpenClip());
        new ReferenceAnimationNativeAdapters(host, gate, table).Bind();
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Run");

        Assert.Equal(VmStopReason.Waiting, result.Reason);
        Assert.Equal(1, host.WaitingCount);
        Assert.Empty(answers);
        table.Deliver(host, 0.4);
        host.RunStep(32);
        Assert.Empty(answers);
        table.Deliver(host, 0.7);
        host.RunStep(32);
        Assert.Equal(new[] { true }, answers.ToArray());
        Assert.Equal(0, host.WaitingCount);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void WaitForAnimationEventResumesTheScriptOnlyOnTheNamedEvent(HostKind kind)
    {
        var answers = new List<bool>();
        var gate = Gate();
        var host = ClipHost(kind, gate, answers, new List<string>());
        var table = new ReferenceAnimations(OpenClip());
        new ReferenceAnimationNativeAdapters(host, gate, table).Bind();
        var instance = host.Attach("Waiter");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Run");

        Assert.Equal(VmStopReason.Waiting, result.Reason);
        table.Deliver(host, 0.4);
        host.RunStep(32);
        Assert.Empty(answers);
        table.Deliver(host, 0.2);
        host.RunStep(32);
        Assert.Equal(new[] { true }, answers.ToArray());
        Assert.Equal(0, host.WaitingCount);
    }

    private sealed class Unloadable : IAnimationClips
    {
        public bool Loaded { get; set; } = true;

        public AnimationClip? Find(string refKey, string animation) => null;

        public bool Has3D(string refKey) => Loaded;
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void UnloadingAReferenceTellsAScriptOnceThatItsRegistrationIsGone(HostKind kind)
    {
        var heard = new List<string>();
        var host = ClipHost(kind, Gate(), new List<bool>(), heard);
        var clips = new Unloadable();
        var table = new ReferenceAnimations(clips);
        var instance = host.Attach("Unhooked");
        Assert.True(host.Initialize(instance).Completed);
        Assert.True(table.Register(instance, PapyrusValue.FromObject(new EngineObjectReference(Lever)), "000A00", "Latch"));
        table.Deliver(host, 0);

        clips.Loaded = false;
        table.Deliver(host, 0);
        table.Deliver(host, 0);

        Assert.Equal(new[] { "Latch" }, heard);
        Assert.Equal(0, table.Registered);
    }

    private sealed class Graphless : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => null;

        public bool HasGraph(string refKey) => false;
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void WaitForAnimationEventAnswersTrueAtOnceWhenNoGraphCanRaiseIt(HostKind kind)
    {
        var answers = new List<bool>();
        var gate = Gate();
        var host = ClipHost(kind, gate, answers, new List<string>());
        new ReferenceAnimationNativeAdapters(host, gate, new ReferenceAnimations(new Graphless())).Bind();
        var instance = host.Attach("Waiter");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(0, host.WaitingCount);
        Assert.Equal(new[] { true }, answers.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ARefusedSuspendLeavesNoAnimationWaitBehind(HostKind kind)
    {
        var gate = Gate();
        var host = ClipHost(kind, gate, new List<bool>(), new List<string>());
        var table = new ReferenceAnimations(OpenClip());
        new ReferenceAnimationNativeAdapters(host, gate, table).Bind();
        ((RadicleScriptHost)host).Runtime.RegisterNativeEx("ObjectReference", "WaitForAnimationEvent",
            Radicle.Interop.Native.PapyrusNativeKind.EngineObject, "", (uint)Radicle.Interop.Native.PapyrusNativeFlags.AcceptScriptInstance);
        var instance = host.Attach("Waiter");
        Assert.True(host.Initialize(instance).Completed);

        Assert.NotEqual(VmStopReason.Waiting, host.RunEvent(instance, "Run").Reason);

        Assert.Contains("could not begin its latent wait", ((RadicleScriptHost)host).LastNativeFailure);
        Assert.Equal(1, table.Playing);
        Assert.Empty(table.Advance(0.6).Wakes);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ASentNameLeftToACutClipReachesOnlyTheListenersOfTheSend(HostKind kind)
    {
        var heard = new List<string>();
        var host = ClipHost(kind, Gate(), new List<bool>(), heard);
        var table = new ReferenceAnimations(OpenClip());
        var first = host.Attach("Listener");
        var second = host.Attach("SelfListener");
        Assert.True(host.Initialize(first).Completed);
        Assert.True(host.Initialize(second).Completed);
        var sender = PapyrusValue.FromObject(new EngineObjectReference(Lever));
        Assert.True(table.Register(first, sender, "000A00", "Latch"));
        Assert.True(table.Play("000A00", "Open"));
        table.SendRequest("000A00", "Latch");
        table.Unregister(first, "000A00", "Latch");
        Assert.True(table.Register(second, sender, "000A00", "Latch"));
        Assert.True(table.Play("000A00", "Open"));

        table.Deliver(host, 0);

        Assert.Empty(heard);
        table.SendRequest("000A00", "Latch");
        Assert.True(table.Play("000A00", "Open"));
        table.Deliver(host, 0);
        Assert.Equal(new[] { "Latch" }, heard);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ASentNameOnlyAWaitListensForDoesNotReachRaisedConsumers(HostKind kind)
    {
        var host = ClipHost(kind, Gate(), new List<bool>(), new List<string>());
        var table = new ReferenceAnimations(OpenClip());
        var raised = new List<string>();
        table.Raised += sent => raised.Add(sent.Name);
        Assert.True(table.WaitForEvent("000A00", "Latch", ReferenceAnimations.NextToken()));

        Assert.False(table.SendRequest("000A00", "Latch"));
        table.Deliver(host, 0);

        Assert.Empty(raised);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlayAnimationAndWaitFromReadyScriptWaitsEvenWhileAnotherScriptIsInitializing(HostKind kind)
    {
        var answers = new List<bool>();
        var gate = Gate();
        var host = ClipHost(kind, gate, answers, new List<string>());
        var table = new ReferenceAnimations(OpenClip());
        new ReferenceAnimationNativeAdapters(host, gate, table).Bind();
        var stuck = host.Attach("InitCaller");
        stuck.Lifecycle = ScriptLifecycle.Initializing;
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Run");

        Assert.Equal(VmStopReason.Waiting, result.Reason);
        Assert.Equal(1, host.WaitingCount);
        Assert.Empty(answers);
        table.Deliver(host, 1.1);
        host.RunStep(32);
        Assert.Equal(new[] { true }, answers.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlaybackCompletionReleasesTheWaitingScriptWithoutElapsedTime(HostKind kind)
    {
        var answers = new List<bool>();
        var gate = Gate();
        var host = ClipHost(kind, gate, answers, new List<string>());
        var sink = new Sink();
        var table = new ReferenceAnimations(OpenClip(), sink);
        new ReferenceAnimationNativeAdapters(host, gate, table).Bind();
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Run").Reason);

        sink.Finished = true;
        table.Deliver(host, 0);
        host.RunStep(32);

        Assert.Equal(new[] { true }, answers);
        Assert.Equal(0, table.Playing);
        Assert.Equal(new[] { "start Open", "end Open True" }, sink.Log);
        Assert.Empty(table.Advance(2).Wakes);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void UnloadingAReferenceReleasesItsWaitingScriptWithFalse(HostKind kind)
    {
        var answers = new List<bool>();
        var gate = Gate();
        var host = ClipHost(kind, gate, answers, new List<string>());
        var sink = new Sink();
        var table = new ReferenceAnimations(OpenClip(), sink);
        new ReferenceAnimationNativeAdapters(host, gate, table).Bind();
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Run").Reason);

        sink.Loaded = false;
        table.Deliver(host, 0);
        host.RunStep(32);

        Assert.Equal(new[] { false }, answers);
        Assert.Equal(0, host.WaitingCount);
        Assert.Equal(0, table.Playing);
        Assert.Equal(new[] { "start Open", "end Open False" }, sink.Log);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnOnInitCallerGetsTheClipButNeverWaitsSoTheScriptIsNotFailed(HostKind kind)
    {
        var answers = new List<bool>();
        var gate = Gate();
        var host = ClipHost(kind, gate, answers, new List<string>());
        var table = new ReferenceAnimations(OpenClip());
        new ReferenceAnimationNativeAdapters(host, gate, table).Bind();
        var instance = host.Attach("InitCaller");

        var result = host.Initialize(instance);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(0, host.WaitingCount);
        Assert.Equal(new[] { true }, answers.ToArray());
        Assert.Equal(1, table.Playing);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void OnAnimationEventReachesOnlyTheScriptThatRegisteredForThatSenderAndEvent(HostKind kind)
    {
        var heard = new List<string>();
        var gate = Gate();
        var host = ClipHost(kind, gate, new List<bool>(), heard);
        var table = new ReferenceAnimations(OpenClip());
        var report = new ReferenceAnimationEventNativeAdapters(host, gate, table).Bind();
        var listener = host.Attach("Listener");
        var deaf = host.Attach("Deaf");
        Assert.True(host.Initialize(listener).Completed);
        Assert.True(host.Initialize(deaf).Completed);
        var sender = PapyrusValue.FromObject(new EngineObjectReference(Lever));

        var registered = host.RunEvent(listener, "Listen", sender);
        table.Play("000A00", "Open");

        Assert.Equal(2, report.Bound);
        Assert.True(registered.Completed, TestHosts.Describe(host, registered));
        Assert.Equal(1, table.Registered);
        Assert.Equal(1, table.Deliver(host, 0.6));
        Assert.Equal(new[] { "Latch" }, heard.ToArray());
        Assert.Equal(0, table.Deliver(host, 1.0));
        Assert.Equal(new[] { "Latch" }, heard.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ARegistrationWithSelfAsTheSenderIsAcceptedAndDeliveredToThatScript(HostKind kind)
    {
        var heard = new List<string>();
        var gate = Gate();
        var host = ClipHost(kind, gate, new List<bool>(), heard);
        var table = new ReferenceAnimations(OpenClip());
        new ReferenceAnimationEventNativeAdapters(host, gate, table).Bind();
        var listener = host.Attach("SelfListener", owner: Lever);
        Assert.True(host.Initialize(listener).Completed);

        var registered = host.RunEvent(listener, "Listen");
        table.Play("000A00", "Open");

        Assert.True(registered.Completed, TestHosts.Describe(host, registered));
        Assert.Equal(1, table.Registered);
        Assert.Equal(1, table.Deliver(host, 0.6));
        Assert.Equal(new[] { "Latch" }, heard.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnEventPostedByALiveActorClipReachesTheRegisteredScriptOnTheNextDeliver(HostKind kind)
    {
        var heard = new List<string>();
        var gate = Gate();
        var host = ClipHost(kind, gate, new List<bool>(), heard);
        var table = new ReferenceAnimations(new Clips());
        new ReferenceAnimationEventNativeAdapters(host, gate, table).Bind();
        var listener = host.Attach("SelfListener", owner: Lever);
        Assert.True(host.Initialize(listener).Completed);
        Assert.True(host.RunEvent(listener, "Listen").Completed);

        Assert.False(table.Post("000A00", "", "Other"));
        Assert.False(table.Post("000B00", "", "Latch"));
        Assert.True(table.Post("000A00", "", "latch"));
        Assert.Empty(heard);
        Assert.Equal(1, table.Deliver(host, 0.0));
        Assert.Equal(new[] { "Latch" }, heard.ToArray());
        Assert.Equal(0, table.Deliver(host, 0.0));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AliasSenderReceivesNifComEndAndUnregisterStopsDelivery(HostKind kind)
    {
        var heard = new List<string>();
        var gate = Gate();
        var host = ClipHost(kind, gate, new List<bool>(), heard);
        var sequences = new[] { Sequence("Commercial", 0f, 1f, textKeys: 5) };
        var clip = NifAnimationClips.From(sequences, _ => new[] { new NifAnimTextKeyInfo { Time = 0.5f, Text = "comEnd" } }, "Commercial");
        Assert.NotNull(clip);
        var clips = new Clips { Known = { [("000A00", "Commercial")] = clip } };
        var table = new ReferenceAnimations(clips);
        new ReferenceAnimationEventNativeAdapters(host, gate, table, (_, id) => id == 7 ? "000A00" : null).Bind();
        var listener = host.Attach("ComListener");
        Assert.True(host.Initialize(listener).Completed);
        var alias = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias("000100:Test.esm", 7)));

        Assert.True(host.RunEvent(listener, "Listen", alias).Completed);
        Assert.True(table.Play("000A00", "Commercial"));
        Assert.Equal(1, table.Deliver(host, 0.6));
        Assert.Equal(new[] { "comEnd" }, heard);
        Assert.True(host.RunEvent(listener, "StopListening", alias).Completed);
        Assert.Equal(0, table.Registered);
        Assert.True(table.Play("000A00", "Commercial"));
        Assert.Equal(0, table.Deliver(host, 0.6));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DiscardedListenersAreRemovedFromTheRegistrationTable(HostKind kind)
    {
        var gate = Gate();
        var host = ClipHost(kind, gate, new List<bool>(), new List<string>());
        var table = new ReferenceAnimations(OpenClip());
        new ReferenceAnimationEventNativeAdapters(host, gate, table).Bind();
        var listener = host.Attach("SelfListener", owner: Lever);
        Assert.True(host.Initialize(listener).Completed);
        Assert.True(host.RunEvent(listener, "Listen").Completed);
        host.Discard(listener);

        table.Deliver(host, 0);
        Assert.Equal(0, table.Registered);
        Assert.False(table.Post("000A00", "", "Latch"));
    }

    [Theory]
    [InlineData("Waiter", "ViaEvent")]
    [InlineData("Caller", "ViaPlay")]
    public void ADiscardedCalleeLeavesItsCallerResumedWithFalse(string script, string function)
    {
        var answers = new List<bool>();
        var heard = new List<string>();
        var gate = Gate();
        var host = ClipHost(HostKind.Radicle, gate, answers, heard);
        var table = new ReferenceAnimations(OpenClip());
        new ReferenceAnimationNativeAdapters(host, gate, table).Bind();
        var callee = host.Attach(script);
        var relay = host.Attach("Relay");
        Assert.True(host.Initialize(callee).Completed);
        Assert.True(host.Initialize(relay).Completed);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(relay, function, PapyrusValue.FromObject(callee)).Reason);

        host.Discard(callee);
        table.Deliver(host, 0);
        host.RunStep(32);

        Assert.Equal(new[] { false }, answers.ToArray());
        Assert.Equal(new[] { "back" }, heard.ToArray());
        Assert.Equal(0, host.WaitingCount);
        Assert.Equal(1, table.Playing);
    }

    [Fact]
    public void ADiscardedSyncedCalleeLeavesItsCallerResumedWithFalse()
    {
        var answers = new List<bool>();
        var heard = new List<string>();
        var gate = Gate();
        var host = ClipHost(HostKind.Radicle, gate, answers, heard);
        var other = PapyrusOwnerId.ForPlacedReference("000801:Base.esm", "000A01");
        host.RegisterNative(new NativeId("Probe", "Other"), _ => PapyrusValue.FromObject(new EngineObjectReference(other)));
        var clips = OpenClip();
        clips.Known[("000A01", "Open")] = Clip("Open", 1f, (0.5f, "Latch"));
        var table = new ReferenceAnimations(clips);
        var adapters = new ReferenceAnimationNativeAdapters(host, gate, table);
        var state = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(ScriptTimers.GameTimeHandlerName), new EventRegistrations(),
            new CustomEventRegistry(), () => table, () => null, () => null, () => null, () => null)
        {
            ReferenceAnimationsAdapterSource = () => adapters,
        };
        var world = new OpenCommonwealth.Simulation.Services.WorldQueryService();
        var services = new OpenCommonwealth.Simulation.Services.EngineServicesContainer(world,
            new OpenCommonwealth.Simulation.Services.WorldMutationService(world), new OpenCommonwealth.Simulation.Services.ActorStateService(),
            new OpenCommonwealth.Simulation.Services.ActorPresentationService(), new OpenCommonwealth.Simulation.Services.FactionService(),
            new OpenCommonwealth.Simulation.Services.InputLayerService(), new OpenCommonwealth.Simulation.Services.InventoryService(),
            new OpenCommonwealth.Simulation.Services.QuestSceneService(), new OpenCommonwealth.Simulation.Services.AudioVisualService(),
            new OpenCommonwealth.Simulation.Services.UiMenuService()) { ScriptHostState = state };
        Assert.True(((IGeneratedNativeHost)host).TryRegisterGeneratedNative(
            new NativeId("ObjectReference", "PlaySyncedAnimationAndWaitSS"), services, NativeTargetKind.EngineObject));
        var callee = host.Attach("SyncCaller");
        var relay = host.Attach("Relay");
        Assert.True(host.Initialize(callee).Completed);
        Assert.True(host.Initialize(relay).Completed);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(relay, "ViaSync", PapyrusValue.FromObject(callee)).Reason);
        Assert.Equal(2, table.Playing);

        host.Discard(callee);
        table.Deliver(host, 0);
        host.RunStep(32);

        Assert.Equal(new[] { false }, answers.ToArray());
        Assert.Equal(new[] { "back" }, heard.ToArray());
        Assert.Equal(0, host.WaitingCount);
        Assert.Equal(2, table.Playing);

        table.Deliver(host, 1.1);
        host.RunStep(32);

        Assert.Equal(new[] { false }, answers.ToArray());
        Assert.Equal(0, table.Playing);
    }

    [Theory]
    [InlineData("Waiter")]
    [InlineData("Caller")]
    public void ADiscardedScriptsOwnWaitIsDroppedFromTheAnimationTable(string script)
    {
        var gate = Gate();
        var host = ClipHost(HostKind.Radicle, gate, new List<bool>(), new List<string>());
        var table = new ReferenceAnimations(OpenClip());
        new ReferenceAnimationNativeAdapters(host, gate, table).Bind();
        var instance = host.Attach(script);
        Assert.True(host.Initialize(instance).Completed);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Run").Reason);

        host.Discard(instance);
        table.Deliver(host, 0);

        Assert.Empty(table.Advance(1.1).Wakes);
    }

    [Fact]
    public void AWaitMadeByAGlobalFunctionReportsNoCallerAndIsKept()
    {
        var answers = new List<bool>();
        var heard = new List<string>();
        var gate = Gate();
        var host = ClipHost(HostKind.Radicle, gate, answers, heard);
        var table = new ReferenceAnimations(OpenClip());
        new ReferenceAnimationNativeAdapters(host, gate, table).Bind();
        var relay = host.Attach("Relay");
        Assert.True(host.Initialize(relay).Completed);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(relay, "ViaGlobal").Reason);

        table.Deliver(host, 0);
        host.RunStep(32);
        Assert.Empty(answers);
        table.Deliver(host, 0.6);
        host.RunStep(32);

        Assert.Equal(new[] { true }, answers.ToArray());
        Assert.Equal(new[] { "back" }, heard.ToArray());
    }

    [Fact]
    public void APostedEventWakesAWaitOnThatNameAndTheQueueIsBounded()
    {
        var table = new ReferenceAnimations(OpenClip());
        long token = ReferenceAnimations.NextToken();
        Assert.True(table.Play("000A00", "Open", "Latch", token));
        Assert.True(table.Post("000A00", "", "Latch"));
        var step = table.Advance(0.0);
        Assert.Contains(step.Wakes, wake => wake.Token == token && wake.Completed);
        for (int i = 0; i < ReferenceAnimations.PostCapacity; i++) Assert.True(table.Post("000A00", "", "Latch"));
        Assert.False(table.Post("000A00", "", "Latch"));
        Assert.Equal(1, table.Dropped);
        table.Clear();
        Assert.Equal(0, table.Dropped);
        Assert.Empty(table.Advance(0.0).Events);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void QuestScriptsCanRegisterAndUnregisterForAnimationEventsOnPlayer(HostKind kind)
    {
        var heard = new List<string>();
        var gate = Gate();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ScriptObject", null,
                "bool Function RegisterForAnimationEvent(ObjectReference akSender, string asEventName) native",
                "Function UnregisterForAnimationEvent(ObjectReference akSender, string asEventName) native"),
            TestHosts.Stub("Form", "ScriptObject"),
            TestHosts.Stub("Quest", "Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Probe", null, "Function Heard(string value) global native"),
            new ScriptSpec("QuestListener",
                "Scriptname QuestListener extends Quest\n" +
                "Function Listen(ObjectReference akSender)\n" +
                "  RegisterForAnimationEvent(akSender, \"MirrorDone\")\n" +
                "EndFunction\n" +
                "Function StopListening(ObjectReference akSender)\n" +
                "  UnregisterForAnimationEvent(akSender, \"MirrorDone\")\n" +
                "EndFunction\n" +
                "Event OnAnimationEvent(ObjectReference akSource, string asEventName)\n" +
                "  Probe.Heard(asEventName)\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Heard"), arguments =>
        {
            heard.Add(arguments[0].Text ?? "");
            return PapyrusValue.None;
        });
        var table = new ReferenceAnimations(new Clips());
        new ReferenceAnimationEventNativeAdapters(host, gate, table).Bind();
        var listener = host.Attach("QuestListener");
        Assert.True(host.Initialize(listener).Completed);
        var player = PapyrusValue.FromObject(new EngineObjectReference("000014:Fallout4.esm"));

        var registered = host.RunEvent(listener, "Listen", player);
        Assert.True(registered.Completed, TestHosts.Describe(host, registered));
        Assert.True(table.Post("000014:Fallout4.esm", "", "MirrorDone"));
        Assert.Equal(1, table.Deliver(host, 0.0));
        Assert.Equal(new[] { "MirrorDone" }, heard.ToArray());

        var unregistered = host.RunEvent(listener, "StopListening", player);
        Assert.True(unregistered.Completed, TestHosts.Describe(host, unregistered));
        Assert.False(table.Post("000014:Fallout4.esm", "", "MirrorDone"));
    }
}

public sealed class ReferenceActivateNativeAdaptersTests : HostFixture
{
    private const string Activator = "000014:Base.esm";
    private static readonly PapyrusOwnerId Target = PapyrusOwnerId.ForPlacedReference("000800:Base.esm", "000A00");

    private sealed class ActivationHost : IReferenceActivationHost
    {
        public List<(string Key, PapyrusValue Activator, bool DefaultOnly)> Calls { get; } = new();
        public string? ResolveAlias(string quest, int alias) => quest == "000123:Base.esm" && alias == 7 ? "000A00" : null;
        public bool ProcessDefault(string refKey, PapyrusValue activator, bool defaultOnly)
        {
            Calls.Add((refKey, activator, defaultOnly));
            return true;
        }
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ActivationHostResolvesAliasAndReceivesDefaultProcessing(HostKind kind)
    {
        var gate = Gate();
        var alias = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias("000123:Base.esm", 7)));
        var rig = Setup(kind, gate, "Probe.Ran(target.Activate(who))", target: alias);
        var activationHost = new ActivationHost();
        var report = new ReferenceActivateNativeAdapters(rig.Host, gate, activationHost, rig.Queue).Bind();

        Assert.Equal(1, report.Bound);
        Assert.True(rig.Host.RunEvent(rig.Caller, "Run").Completed);
        Assert.Equal(new[] { true }, rig.Ran);
        var call = Assert.Single(activationHost.Calls);
        Assert.Equal("000A00", call.Key);
        Assert.Equal(Activator, ((EngineObjectReference)call.Activator.Reference!).Identity);
        Assert.False(call.DefaultOnly);
        Assert.Equal(1, rig.Queue.Drain());
        Assert.Equal(new[] { Activator }, rig.Seen);
    }

    private sealed record Rig(IScriptHost Host, PapyrusEventBridge Bridge, DeferredActivations Queue, List<string> Seen, List<bool> Ran, ScriptInstance Caller);

    private static EvidenceGate Gate(string status = "APPROXIMATED") => TestHosts.Gate((ReferenceActivateNativeAdapters.SystemKey, status));

    private Rig Setup(HostKind kind, EvidenceGate gate, string body, bool registerTarget = true, Action<DeferredActivations>? onActivate = null, PapyrusValue? target = null)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null, "bool Function Activate(ObjectReference akActivator, bool abDefaultProcessingOnly = false) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Target() global native",
                "ObjectReference Function Who() global native",
                "Function Seen(ObjectReference value) global native",
                "Function Ran(bool value) global native",
                "Function Again() global native"),
            new ScriptSpec("Door",
                "Scriptname Door extends ObjectReference\nEvent OnActivate(ObjectReference akActionRef)\n  Probe.Seen(akActionRef)\n  Probe.Again()\nEndEvent\n"),
            new ScriptSpec("Caller", $"Scriptname Caller\nFunction Run()\n  ObjectReference target = Probe.Target()\n  ObjectReference who = Probe.Who()\n  {body}\nEndFunction\n")));
        var bridge = new PapyrusEventBridge(host, gate);
        var queue = new DeferredActivations(bridge);
        var seen = new List<string>();
        var ran = new List<bool>();
        host.RegisterNative(new NativeId("Probe", "Target"), _ => target ?? PapyrusValue.FromObject(new EngineObjectReference(Target)));
        host.RegisterNative(new NativeId("Probe", "Who"), _ => PapyrusValue.FromObject(new EngineObjectReference(Activator)));
        host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
        {
            seen.Add(arguments[0].Reference is EngineObjectReference reference ? reference.Identity : "None");
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Ran"), arguments =>
        {
            ran.Add(arguments[0].Flag);
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Again"), _ =>
        {
            onActivate?.Invoke(queue);
            return PapyrusValue.None;
        });
        var door = host.Attach("Door", null, Target);
        Assert.True(host.Initialize(door).Completed);
        if (registerTarget) bridge.Register(Target, door);
        var caller = host.Attach("Caller");
        Assert.True(host.Initialize(caller).Completed);
        return new Rig(host, bridge, queue, seen, ran, caller);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ActivateResolvesAQuestAliasToItsFilledReference(HostKind kind)
    {
        var gate = Gate();
        var alias = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias("000123:Base.esm", 7)));
        var rig = Setup(kind, gate, "target.Activate(who)", target: alias);
        new ReferenceActivateNativeAdapters(rig.Host, gate, rig.Queue,
            (quest, id) => quest == "000123:Base.esm" && id == 7 ? "000A00" : null).Bind();

        Assert.True(rig.Host.RunEvent(rig.Caller, "Run").Completed);
        Assert.Equal(1, rig.Queue.Drain());
        Assert.Equal(new[] { Activator }, rig.Seen.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ActivateQueuesOnActivateAndDeliversItOnlyWhenTheQueueIsDrained(HostKind kind)
    {
        var gate = Gate();
        var rig = Setup(kind, gate, "Probe.Ran(target.Activate(who))");
        var report = new ReferenceActivateNativeAdapters(rig.Host, gate, rig.Queue).Bind();

        var result = rig.Host.RunEvent(rig.Caller, "Run");

        Assert.Equal(1, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(rig.Host, result));
        Assert.Equal(new[] { false }, rig.Ran.ToArray());
        Assert.Equal(1, rig.Queue.Pending);
        Assert.Empty(rig.Seen);

        Assert.Equal(1, rig.Queue.Drain());
        Assert.Equal(new[] { Activator }, rig.Seen.ToArray());
        Assert.Equal(0, rig.Queue.Pending);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DefaultProcessingOnlyQueuesNoEvent(HostKind kind)
    {
        var gate = Gate();
        var rig = Setup(kind, gate, "Probe.Ran(target.Activate(who, True))");
        new ReferenceActivateNativeAdapters(rig.Host, gate, rig.Queue).Bind();

        var result = rig.Host.RunEvent(rig.Caller, "Run");

        Assert.True(result.Completed, TestHosts.Describe(rig.Host, result));
        Assert.Equal(new[] { false }, rig.Ran.ToArray());
        Assert.Equal(0, rig.Queue.Pending);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ActivateReturnsDefaultDispatchResultAndPassesActivator(HostKind kind)
    {
        var gate = Gate();
        var rig = Setup(kind, gate, "Probe.Ran(target.Activate(who))");
        var calls = new List<(string, string, bool)>();
        new ReferenceActivateNativeAdapters(rig.Host, gate, rig.Queue, processDefault: (key, who, only) =>
        {
            calls.Add((key, ((EngineObjectReference)who.Reference!).Identity, only));
            return true;
        }).Bind();

        Assert.True(rig.Host.RunEvent(rig.Caller, "Run").Completed);
        Assert.Equal(new[] { true }, rig.Ran);
        Assert.Equal(new[] { ("000A00", Activator, false) }, calls);
        Assert.Equal(1, rig.Queue.Pending);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DefaultOnlyPassesBypassAndDoesNotQueueEvent(HostKind kind)
    {
        var gate = Gate();
        var rig = Setup(kind, gate, "Probe.Ran(target.Activate(who, True))");
        new ReferenceActivateNativeAdapters(rig.Host, gate, rig.Queue, processDefault: (_, _, only) => only).Bind();

        Assert.True(rig.Host.RunEvent(rig.Caller, "Run").Completed);
        Assert.Equal(new[] { true }, rig.Ran);
        Assert.Equal(0, rig.Queue.Pending);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ADrainSendsOnlyTheRequestsQueuedBeforeItStarted(HostKind kind)
    {
        var gate = Gate();
        var rig = Setup(kind, gate, "target.Activate(who)", onActivate: queue => queue.Enqueue("000A00", PapyrusValue.None));
        new ReferenceActivateNativeAdapters(rig.Host, gate, rig.Queue).Bind();
        Assert.True(rig.Host.RunEvent(rig.Caller, "Run").Completed);

        Assert.Equal(1, rig.Queue.Drain());
        Assert.Equal(1, rig.Queue.Pending);
        Assert.Equal(1, rig.Queue.Drain());
        Assert.Equal(new[] { Activator, "None" }, rig.Seen.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ATargetWithNoRegisteredScriptIsCountedAndNothingIsSent(HostKind kind)
    {
        var gate = Gate();
        var rig = Setup(kind, gate, "target.Activate(who)", registerTarget: false);
        new ReferenceActivateNativeAdapters(rig.Host, gate, rig.Queue).Bind();
        Assert.True(rig.Host.RunEvent(rig.Caller, "Run").Completed);

        Assert.Equal(0, rig.Queue.Drain());

        Assert.Equal(1, rig.Queue.Unrouted);
        Assert.Empty(rig.Seen);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheQueueIsBoundedAndClearDropsWhatIsPending(HostKind kind)
    {
        var gate = Gate();
        var rig = Setup(kind, gate, "target.Activate(who)");

        for (var index = 0; index < DeferredActivations.Capacity; index++) Assert.True(rig.Queue.Enqueue("000A00", PapyrusValue.None));
        Assert.False(rig.Queue.Enqueue("000A00", PapyrusValue.None));

        Assert.Equal(DeferredActivations.Capacity, rig.Queue.Pending);
        Assert.Equal(1, rig.Queue.Dropped);
        rig.Queue.Clear();
        Assert.Equal(0, rig.Queue.Pending);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TryFindReferenceAnswersOnlyAPlacedOrDynamicReferenceWithARegisteredScript(HostKind kind)
    {
        var gate = Gate();
        var rig = Setup(kind, gate, "target.Activate(who)");
        var dynamic = PapyrusOwnerId.ForDynamicReference("000801:Base.esm", "Dynamic:0000000A");
        var form = PapyrusOwnerId.ForForm("000802:Base.esm");
        var other = rig.Host.Attach("Door", null, dynamic);
        rig.Bridge.Register(dynamic, other);
        rig.Bridge.Register(form, rig.Host.Attach("Door"));

        Assert.True(rig.Bridge.TryFindReference("000A00", out var placed));
        Assert.Equal(Target, placed);
        Assert.True(rig.Bridge.TryFindReference("Dynamic:0000000A", out var found));
        Assert.Equal(dynamic, found);
        Assert.False(rig.Bridge.TryFindReference("000999", out _));
        Assert.False(rig.Bridge.TryFindReference("", out _));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANoneActivatorIsQueuedAndDeliveredAsNone(HostKind kind)
    {
        var gate = Gate();
        var rig = Setup(kind, gate, "target.Activate(None)");
        new ReferenceActivateNativeAdapters(rig.Host, gate, rig.Queue).Bind();

        Assert.True(rig.Host.RunEvent(rig.Caller, "Run").Completed);

        Assert.Equal(1, rig.Queue.Drain());
        Assert.Equal(new[] { "None" }, rig.Seen.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnprovenGateStillBindsTheNative(HostKind kind)
    {
        var gate = Gate("UNPROVEN");
        var rig = Setup(kind, gate, "target.Activate(who)");

        var report = new ReferenceActivateNativeAdapters(rig.Host, gate, rig.Queue).Bind();

        Assert.Equal(1, report.Bound);
        Assert.All(report.Natives, outcome => Assert.Equal(AdapterState.Bound, outcome.State));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DelayedActivateParentChainFiresChildrenOnlyAfterFloatDelayElapses(HostKind kind)
    {
        var gate = Gate();
        var delivered = new List<string>();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference"),
            new ScriptSpec("Listener",
                "Scriptname Listener\n" +
                "String Property Tag Auto\n" +
                "Event OnActivate(ObjectReference akActionRef)\n" +
                "  Probe.Hit(Tag)\n" +
                "EndEvent\n"),
            TestHosts.Stub("Probe", null, "Function Hit(String tag) global native")));
        host.RegisterNative(new NativeId("Probe", "Hit"), arguments =>
        {
            delivered.Add(arguments[0].Text ?? "");
            return PapyrusValue.None;
        });
        var bridge = new PapyrusEventBridge(host, gate);
        var parentOwner = PapyrusOwnerId.ForPlacedReference("000800:Base.esm", "000A00:Base.esm");
        var childOwner = PapyrusOwnerId.ForPlacedReference("000801:Base.esm", "000B00:Base.esm");
        var grandOwner = PapyrusOwnerId.ForPlacedReference("000802:Base.esm", "000C00:Base.esm");
        foreach (var (owner, tag) in new[] { (parentOwner, "parent"), (childOwner, "child"), (grandOwner, "grand") })
        {
            var instance = host.Attach("Listener", new Dictionary<string, PapyrusValue> { ["Tag"] = PapyrusValue.FromString(tag) }, owner);
            Assert.True(host.Initialize(instance).Completed);
            bridge.Register(owner, instance);
        }
        var queue = new DeferredActivations(bridge, parentKey => parentKey switch
        {
            "000A00:Base.esm" => new[] { ("000B00:Base.esm", 0.5f) },
            "000B00:Base.esm" => new[] { ("000C00:Base.esm", 1.0f) },
            _ => Array.Empty<(string, float)>(),
        });

        Assert.True(queue.Enqueue("000A00:Base.esm", PapyrusValue.None));
        Assert.Equal(1, queue.Drain(0.0));
        Assert.Equal(new[] { "parent" }, delivered);
        Assert.Equal(1, queue.Pending);

        Assert.Equal(0, queue.Drain(0.4));
        Assert.Equal(new[] { "parent" }, delivered);

        Assert.Equal(1, queue.Drain(0.15));
        Assert.Equal(new[] { "parent", "child" }, delivered);
        Assert.Equal(1, queue.Pending);

        Assert.Equal(0, queue.Drain(0.5));
        Assert.Equal(1, queue.Drain(0.5));
        Assert.Equal(new[] { "parent", "child", "grand" }, delivered);
        Assert.Equal(0, queue.Pending);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DeferredActivationsCycleStopsAfterEachNodeFiresOnce(HostKind kind)
    {
        var gate = Gate();
        var delivered = new List<string>();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference"),
            new ScriptSpec("Listener",
                "Scriptname Listener\n" +
                "String Property Tag Auto\n" +
                "Event OnActivate(ObjectReference akActionRef)\n" +
                "  Probe.Hit(Tag)\n" +
                "EndEvent\n"),
            TestHosts.Stub("Probe", null, "Function Hit(String tag) global native")));
        host.RegisterNative(new NativeId("Probe", "Hit"), arguments =>
        {
            delivered.Add(arguments[0].Text ?? "");
            return PapyrusValue.None;
        });
        var bridge = new PapyrusEventBridge(host, gate);
        var ownerA = PapyrusOwnerId.ForPlacedReference("000800:Base.esm", "000A00:Base.esm");
        var ownerB = PapyrusOwnerId.ForPlacedReference("000801:Base.esm", "000B00:Base.esm");
        foreach (var (owner, tag) in new[] { (ownerA, "a"), (ownerB, "b") })
        {
            var instance = host.Attach("Listener", new Dictionary<string, PapyrusValue> { ["Tag"] = PapyrusValue.FromString(tag) }, owner);
            Assert.True(host.Initialize(instance).Completed);
            bridge.Register(owner, instance);
        }
        var queue = new DeferredActivations(bridge, parentKey => parentKey switch
        {
            "000A00:Base.esm" => new[] { ("000B00:Base.esm", 0.1f) },
            "000B00:Base.esm" => new[] { ("000A00:Base.esm", 0.1f) },
            _ => Array.Empty<(string, float)>(),
        });

        Assert.True(queue.Enqueue("000A00:Base.esm", PapyrusValue.None));
        Assert.Equal(1, queue.Drain(0.0));
        Assert.Equal(1, queue.Drain(0.2));
        Assert.Equal(0, queue.Pending);
        Assert.Equal(0, queue.Drain(0.5));
        Assert.Equal(new[] { "a", "b" }, delivered);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void DeferredActivationsParentThatBlocksItselfInOnActivateQueuesNoChildren(HostKind kind)
    {
        var gate = Gate();
        var blocked = false;
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference"),
            new ScriptSpec("Listener",
                "Scriptname Listener\n" +
                "Event OnActivate(ObjectReference akActionRef)\n" +
                "  Probe.Block()\n" +
                "EndEvent\n"),
            TestHosts.Stub("Probe", null, "Function Block() global native")));
        host.RegisterNative(new NativeId("Probe", "Block"), _ =>
        {
            blocked = true;
            return PapyrusValue.None;
        });
        var bridge = new PapyrusEventBridge(host, gate);
        var parentOwner = PapyrusOwnerId.ForPlacedReference("000800:Base.esm", "000A00:Base.esm");
        var instance = host.Attach("Listener", null, parentOwner);
        Assert.True(host.Initialize(instance).Completed);
        bridge.Register(parentOwner, instance);
        var queue = new DeferredActivations(bridge, _ => blocked ? Array.Empty<(string, float)>() : new[] { ("000B00:Base.esm", 0f) });

        Assert.True(queue.Enqueue("000A00:Base.esm", PapyrusValue.None));
        Assert.Equal(1, queue.Drain());

        Assert.True(blocked);
        Assert.Equal(0, queue.Pending);
    }
}

public sealed class ReferenceLinkNativeAdaptersTests : HostFixture
{
    private const string Keyword = "000F00:Base.esm";
    private const string Linked = "000C01:Base.esm";
    private static readonly PapyrusOwnerId Source = PapyrusOwnerId.ForPlacedReference("000800:Base.esm", "000A00");

    private IScriptHost Host(HostKind kind, EvidenceGate gate, string keywordIdentity, string body, List<string> reported)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Keyword"),
            TestHosts.Stub("ObjectReference", null,
                "ObjectReference Function GetLinkedRef(Keyword apKeyword = None) native",
                "ObjectReference[] Function GetLinkedRefChain(Keyword apKeyword = None, Int iMaxExpectedLinkedRefs = 100) native",
                "Int Function CountLinkedRefChain(Keyword apKeyword = None, Int iMaxExpectedLinkedRefs = 100) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Self() global native",
                "Keyword Function Kw() global native",
                "Function Report(ObjectReference value) global native",
                "Function ReportInt(Int value) global native"),
            new ScriptSpec("Caller", $"Scriptname Caller\nFunction Run()\n  ObjectReference target = Probe.Self()\n  {body}\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Self"), _ => PapyrusValue.FromObject(new EngineObjectReference(Source)));
        host.RegisterNative(new NativeId("Probe", "Kw"), _ => PapyrusValue.FromObject(new EngineObjectReference(keywordIdentity)));
        host.RegisterNative(new NativeId("Probe", "Report"), arguments =>
        {
            reported.Add(arguments[0].Reference is EngineObjectReference reference ? reference.Identity : "None");
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "ReportInt"), arguments =>
        {
            reported.Add(arguments[0].Integer.ToString());
            return PapyrusValue.None;
        });
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private static EvidenceGate Gate(string status = "APPROXIMATED") => TestHosts.Gate((ReferenceLinkNativeAdapters.SystemKey, status));

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void CountChainStopsAtCyclesAndHonorsLimit(HostKind kind)
    {
        var reported = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Keyword, "Probe.ReportInt(target.CountLinkedRefChain(Probe.Kw(), 1))", reported);
        new ReferenceLinkNativeAdapters(host, gate, (key, _) => key == "000A00" ? Linked : "000A00").Bind();
        var result = Run(host);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "2" }, reported);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void CountChainIncludesReceiverAndStopsOnCycle(HostKind kind)
    {
        var reported = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Keyword, "Probe.ReportInt(target.CountLinkedRefChain(Probe.Kw()))", reported);
        new ReferenceLinkNativeAdapters(host, gate, (key, _) => key switch { "000A00" => Linked, Linked => "000C02:Base.esm", _ => "000A00" }).Bind();
        var result = Run(host);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "3" }, reported);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ACallWithNoKeywordAsksForTheKeywordlessLink(HostKind kind)
    {
        var asked = new List<string?>();
        var reported = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Keyword, "Probe.Report(target.GetLinkedRef())", reported);
        new ReferenceLinkNativeAdapters(host, gate, (_, keyword) => { asked.Add(keyword); return Linked; }).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new string?[] { null }, asked.ToArray());
        Assert.Equal(new[] { Linked }, reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AReferenceWithNoMatchingLinkAnswersNone(HostKind kind)
    {
        var reported = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Keyword, "Probe.Report(target.GetLinkedRef(Probe.Kw()))", reported);
        new ReferenceLinkNativeAdapters(host, gate, (_, _) => null).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "None" }, reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AKeywordThatIsNotAFormKeyIsRefusedAndNothingIsRead(HostKind kind)
    {
        var asked = 0;
        var reported = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, "no-colon", "Probe.Report(target.GetLinkedRef(Probe.Kw()))", reported);
        new ReferenceLinkNativeAdapters(host, gate, (_, _) => { asked++; return Linked; }).Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(0, asked);
        Assert.Empty(reported);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnreadableReferenceFailsTheScriptInsteadOfAnsweringNone(HostKind kind)
    {
        var reported = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Keyword, "Probe.Report(target.GetLinkedRef(Probe.Kw()))", reported);
        new ReferenceLinkNativeAdapters(host, gate, (_, _) => throw new InvalidOperationException("no load order is loaded")).Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(reported);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void GetLinkedRefChainWalksKeywordChainStopsOnCyclesAndTypesElements(HostKind kind)
    {
        var reported = new List<string>();
        var gate = Gate();
        var body =
            "ObjectReference[] chain = target.GetLinkedRefChain(Probe.Kw(), 10)\n" +
            "  Probe.ReportInt(chain.Length)\n" +
            "  Probe.Report(chain[0])\n" +
            "  Probe.Report(chain[1])\n" +
            "  Probe.Report(chain[0].GetLinkedRef(Probe.Kw()))";
        var host = Host(kind, gate, Keyword, body, reported);
        new ReferenceLinkNativeAdapters(host, gate, (refKey, kw) =>
        {
            if (kw != Keyword) return null;
            return refKey switch
            {
                "000A00" => "000C01:Base.esm",
                "000C01:Base.esm" => "000C02:Base.esm",
                "000C02:Base.esm" => "000C01:Base.esm",
                _ => null,
            };
        }).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "2", "000C01:Base.esm", "000C02:Base.esm", "000C02:Base.esm" }, reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void GetLinkedRefChainRespectsMaxExpectedLimit(HostKind kind)
    {
        var reported = new List<string>();
        var gate = Gate();
        var body =
            "ObjectReference[] chain = target.GetLinkedRefChain(Probe.Kw(), 1)\n" +
            "  Probe.ReportInt(chain.Length)\n" +
            "  Probe.Report(chain[0])";
        var host = Host(kind, gate, Keyword, body, reported);
        new ReferenceLinkNativeAdapters(host, gate, (refKey, kw) =>
        {
            if (kw != Keyword) return null;
            return refKey switch
            {
                "000A00" => "000C01:Base.esm",
                "000C01:Base.esm" => "000C02:Base.esm",
                _ => null,
            };
        }).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "1", "000C01:Base.esm" }, reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void GetLinkedRefChainStopsWhenChainLoopsBackToStartRefWithPluginSuffix(HostKind kind)
    {
        var reported = new List<string>();
        var gate = Gate();
        var body =
            "ObjectReference[] chain = target.GetLinkedRefChain(Probe.Kw(), 10)\n" +
            "  Probe.ReportInt(chain.Length)\n" +
            "  Probe.Report(chain[0])";
        var host = Host(kind, gate, Keyword, body, reported);
        new ReferenceLinkNativeAdapters(host, gate, (refKey, kw) =>
        {
            if (kw != Keyword) return null;
            return refKey switch
            {
                "000A00" => "000C01:Base.esm",
                "000C01:Base.esm" => "000A00:Base.esm",
                _ => null,
            };
        }).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "1", "000C01:Base.esm" }, reported.ToArray());
    }
}

public sealed class ReferenceOpenNativeAdaptersTests : HostFixture
{
    private static readonly PapyrusOwnerId Door = PapyrusOwnerId.ForPlacedReference("000800:Base.esm", "000A00");

    private sealed class Doors : IReferenceOpenAccess
    {
        public Dictionary<string, bool> State { get; } = new();

        public bool TrySetOpen(string refKey, bool open)
        {
            if (!State.ContainsKey(refKey)) return false;
            State[refKey] = open;
            return true;
        }

        public bool TryGetOpen(string refKey, out bool open) => State.TryGetValue(refKey, out open);
    }

    private IScriptHost Host(HostKind kind, EvidenceGate gate, PapyrusValue receiver, string body, List<long> states)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null,
                "Function SetOpen(bool abOpen = true) native",
                "int Function GetOpenState() native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Self() global native",
                "Function ReportState(int value) global native"),
            new ScriptSpec("Caller", $"Scriptname Caller\nFunction Run()\n  ObjectReference target = Probe.Self()\n  {body}\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Self"), _ => receiver);
        host.RegisterNative(new NativeId("Probe", "ReportState"), arguments =>
        {
            states.Add(arguments[0].Integer);
            return PapyrusValue.None;
        });
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private static EvidenceGate Gate(string status = "APPROXIMATED") => TestHosts.Gate((ReferenceOpenNativeAdapters.SystemKey, status));

    private static PapyrusValue Ref(PapyrusOwnerId owner) => PapyrusValue.FromObject(new EngineObjectReference(owner));

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SetOpenWritesTheOpenFlagOfTheReferenceAndDefaultsToOpen(HostKind kind)
    {
        var doors = new Doors { State = { ["000A00"] = false } };
        var states = new List<long>();
        var gate = Gate();
        var host = Host(kind, gate, Ref(Door), "target.SetOpen()\n  Probe.ReportState(target.GetOpenState())\n  target.SetOpen(False)\n  Probe.ReportState(target.GetOpenState())", states);
        var report = new ReferenceOpenNativeAdapters(host, gate, doors).Bind();

        var result = Run(host);

        Assert.Equal(2, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new long[] { ReferenceOpenNativeAdapters.StateOpen, ReferenceOpenNativeAdapters.StateClosed }, states.ToArray());
        Assert.False(doors.State["000A00"]);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AReferenceWithNoOpenStateAnswersNoneAndSetOpenIsCountedNotApplied(HostKind kind)
    {
        var doors = new Doors();
        var states = new List<long>();
        var gate = Gate();
        var host = Host(kind, gate, Ref(Door), "target.SetOpen(True)\n  Probe.ReportState(target.GetOpenState())", states);
        var adapters = new ReferenceOpenNativeAdapters(host, gate, doors);
        adapters.Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new long[] { ReferenceOpenNativeAdapters.StateNone }, states.ToArray());
        Assert.Equal(1, adapters.Unapplied);
        Assert.Empty(doors.State);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void WithNoDoorAnswerAnAnimatedActivatorReadsOpeningThenOpenFromTheClipTable(HostKind kind)
    {
        var clips = new Clips { Known = { [("000A00", "Open")] = new AnimationClip("Open", 1f, []) } };
        var table = new ReferenceAnimations(clips);
        var states = new List<long>();
        var gate = Gate();
        var host = Host(kind, gate, Ref(Door), "Probe.ReportState(target.GetOpenState())", states);
        new ReferenceOpenNativeAdapters(host, gate, new Doors(), table).Bind();
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        Assert.True(host.RunEvent(instance, "Run").Completed);
        table.Play("000A00", "Open");
        Assert.True(host.RunEvent(instance, "Run").Completed);
        table.Advance(2);
        Assert.True(host.RunEvent(instance, "Run").Completed);

        Assert.Equal(new long[]
        {
            ReferenceOpenNativeAdapters.StateNone, ReferenceOpenNativeAdapters.StateOpening, ReferenceOpenNativeAdapters.StateOpen,
        }, states.ToArray());
    }

    private sealed class Clips : IAnimationClips
    {
        public Dictionary<(string, string), AnimationClip> Known { get; } = new();

        public AnimationClip? Find(string refKey, string animation) => Known.GetValueOrDefault((refKey, animation));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AScriptPropertyReferenceIsKeyedByItsBareFormKey(HostKind kind)
    {
        var doors = new Doors { State = { ["000A00:Base.esm"] = true } };
        var states = new List<long>();
        var gate = Gate();
        var host = Host(kind, gate, PapyrusValue.FromObject(new EngineObjectReference("000A00:Base.esm")), "Probe.ReportState(target.GetOpenState())", states);
        new ReferenceOpenNativeAdapters(host, gate, doors).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new long[] { ReferenceOpenNativeAdapters.StateOpen }, states.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnIdentityThatIsNotAReferenceKeyIsRefusedAndWritesNothing(HostKind kind)
    {
        var doors = new Doors { State = { ["no-colon"] = false } };
        var states = new List<long>();
        var gate = Gate();
        var host = Host(kind, gate, PapyrusValue.FromObject(new EngineObjectReference("no-colon")), "target.SetOpen(True)", states);
        new ReferenceOpenNativeAdapters(host, gate, doors).Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.False(doors.State["no-colon"]);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnprovenGateStillBindsEveryNative(HostKind kind)
    {
        var gate = Gate("UNPROVEN");
        var host = Host(kind, gate, Ref(Door), "target.SetOpen()", new List<long>());

        var report = new ReferenceOpenNativeAdapters(host, gate, new Doors()).Bind();

        Assert.Equal(2, report.Bound);
        Assert.All(report.Natives, outcome => Assert.Equal(AdapterState.Bound, outcome.State));
    }
}

public sealed class ReferencePositionNativeAdaptersTests : HostFixture
{
    private static readonly ScriptSpec RefSpec = TestHosts.Stub("ObjectReference", null,
        "Float Function GetPositionX() native", "Float Function GetPositionY() native", "Float Function GetPositionZ() native");

    private static readonly ScriptSpec UserSpec = new("PositionUser",
        "Scriptname PositionUser\n" +
        "ObjectReference Property Target Auto\n" +
        "Float Property Sum Auto\n" +
        "Event OnInit()\n" +
        "  Sum = Target.GetPositionX() + Target.GetPositionY() * 10.0 + Target.GetPositionZ() * 100.0\n" +
        "EndEvent\n");

    private ScriptInstance Setup(Func<string, (double, double, double)?> position, out RadicleScriptHost host)
    {
        host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), RefSpec, UserSpec));
        Assert.Equal(3, new ReferencePositionNativeAdapters(host, TestHosts.DefaultGate(), position).Bind().Bound);
        return host.Attach("PositionUser", new Dictionary<string, PapyrusValue> { ["Target"] = PapyrusValue.FromObject(new EngineObjectReference("R:T.esm")) });
    }

    [Fact]
    public void GeneratedPositionDispatchAndLegacyBindingsShareTheRuntime()
    {
        var gate = TestHosts.DefaultGate();
        var reference = TestHosts.Stub("ObjectReference", null,
            "Float Function GetPositionX() native", "Float Function GetPositionY() native", "Float Function GetPositionZ() native");
        var math = TestHosts.Stub("Math", null, "Float Function Abs(Float value) global native");
        var user = new ScriptSpec("MixedPositionUser", "Scriptname MixedPositionUser\n" +
            "ObjectReference Property Target Auto\nFloat Property Sum Auto\nEvent OnInit()\n" +
            "  Sum = Target.GetPositionX() + Target.GetPositionY() * 10.0 + Target.GetPositionZ() * 100.0 + Math.Abs(-7.0)\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, reference, math, user));
        var report = new ReferencePositionNativeAdapters(host, gate, _ => throw new InvalidOperationException("legacy position called")).Bind();
        var calls = new List<string>();
        var world = new OpenCommonwealth.Simulation.Services.WorldQueryService(key =>
        {
            calls.Add(key);
            return new OpenCommonwealth.Core.EngineVector3(1, 2, 3);
        });
        var services = new OpenCommonwealth.Simulation.Services.EngineServicesContainer(world,
            new OpenCommonwealth.Simulation.Services.WorldMutationService(world), new OpenCommonwealth.Simulation.Services.ActorStateService(),
            new OpenCommonwealth.Simulation.Services.ActorPresentationService(), new OpenCommonwealth.Simulation.Services.FactionService(),
            new OpenCommonwealth.Simulation.Services.InputLayerService(), new OpenCommonwealth.Simulation.Services.InventoryService(),
            new OpenCommonwealth.Simulation.Services.QuestSceneService(), new OpenCommonwealth.Simulation.Services.AudioVisualService(),
            new OpenCommonwealth.Simulation.Services.UiMenuService());
        host.EnableGeneratedDispatch(services, report.Natives.Select(outcome => outcome.Family.Native));
        var instance = host.Attach("MixedPositionUser", new Dictionary<string, PapyrusValue>
        {
            ["Target"] = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("B:T.esm", "R:T.esm"))),
        });

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Sum", out var sum));
        Assert.Equal(328f, sum);
        Assert.Equal(new[] { "R:T.esm", "R:T.esm", "R:T.esm" }, calls);
    }

    [Fact]
    public void EachAxisAnswersItsOwnCoordinate()
    {
        var instance = Setup(_ => (1, 2, 3), out var host);

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Sum", out var sum));
        Assert.Equal(321f, sum);
    }

    [Fact]
    public void AnOwnedReferenceAsksForItsPlacedReferenceKey()
    {
        var asked = new List<string>();
        Setup(key => { asked.Add(key); return (1, 2, 3); }, out var host);
        var instance = host.Attach("PositionUser", new Dictionary<string, PapyrusValue>
        {
            ["Target"] = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("B:T.esm", "R:T.esm"))),
        });

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.Equal(3, asked.Count);
        Assert.All(asked, key => Assert.Equal("R:T.esm", key));
    }

    [Fact]
    public void AReferenceWithNoNodeStopsTheScriptAndNamesIt()
    {
        var instance = Setup(_ => null, out var host);

        Assert.False(host.Initialize(instance).Completed);
        Assert.Contains("R:T.esm", instance.Failure);
    }
}

public sealed class ReferenceTimerNativeAdaptersTests : HostFixture
{
    private sealed record Rig(IScriptHost Host, ScriptTimers Timers, List<long> Fired, AdapterReport Report);

    private static EvidenceGate Gate(string status = "APPROXIMATED") => TestHosts.Gate((ReferenceTimerNativeAdapters.SystemKey, status));

    private Rig Setup(HostKind kind, string status = "APPROXIMATED")
    {
        var gate = Gate(status);
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ScriptObject", null,
                "Function StartTimer(float afInterval, int aiTimerID = 0) native",
                "Function CancelTimer(int aiTimerID = 0) native"),
            TestHosts.Stub("ObjectReference", "ScriptObject"),
            TestHosts.Stub("Probe", null, "Function Fired(int value) global native"),
            new ScriptSpec("Timed",
                "Scriptname Timed extends ObjectReference\n" +
                "Function Run()\n  StartTimer(1.5, 7)\nEndFunction\n" +
                "Function RunDefault()\n  StartTimer(1.0)\nEndFunction\n" +
                "Function RunTwo()\n  StartTimer(2.0, 1)\n  StartTimer(1.0, 2)\nEndFunction\n" +
                "Function Repeat()\n  StartTimer(1.0, 9)\nEndFunction\n" +
                "Function Stop()\n  CancelTimer(7)\nEndFunction\n" +
                "Function RunPair()\n  StartTimer(1.0, 11)\n  StartTimer(1.0, 12)\nEndFunction\n" +
                "Event OnTimer(int aiTimerID)\n  Probe.Fired(aiTimerID)\n  If aiTimerID == 9\n    StartTimer(1.0, 9)\n  EndIf\n  If aiTimerID == 11\n    CancelTimer(12)\n  EndIf\nEndEvent\n"),
            new ScriptSpec("TimedRestart",
                "Scriptname TimedRestart extends ObjectReference\n" +
                "Function RunPair()\n  StartTimer(1.0, 11)\n  StartTimer(1.0, 12)\nEndFunction\n" +
                "Event OnTimer(int aiTimerID)\n  Probe.Fired(aiTimerID)\n  If aiTimerID == 11\n    StartTimer(1.0, 12)\n  EndIf\nEndEvent\n"),
            new ScriptSpec("TimedZero",
                "Scriptname TimedZero extends ObjectReference\n" +
                "Function Run()\n  StartTimer(1.0, 11)\nEndFunction\n" +
                "Event OnTimer(int aiTimerID)\n  Probe.Fired(aiTimerID)\n  StartTimer(0.0, 11)\nEndEvent\n"),
            new ScriptSpec("Plain", "Scriptname Plain extends ScriptObject\nFunction Run()\n  StartTimer(1.0)\nEndFunction\n")));
        var fired = new List<long>();
        host.RegisterNative(new NativeId("Probe", "Fired"), arguments =>
        {
            fired.Add(arguments[0].Integer);
            return PapyrusValue.None;
        });
        var timers = new ScriptTimers();
        var report = new ReferenceTimerNativeAdapters(host, gate, timers).Bind();
        return new Rig(host, timers, fired, report);
    }

    private static ScriptInstance Attach(IScriptHost host, string script)
    {
        var instance = host.Attach(script);
        Assert.True(host.Initialize(instance).Completed);
        return instance;
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void GameTimeAndRealTimeNativesEnforceVanilla33MsMinimum(HostKind kind)
    {
        var gate = Gate();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ScriptObject", null,
                "Function StartTimer(float afInterval, int aiTimerID = 0) native",
                "Function StartTimerGameTime(float afInterval, int aiTimerID = 0) native"),
            new ScriptSpec("MinimumTimer", "Scriptname MinimumTimer extends ScriptObject\n" +
                "Function Run()\n StartTimer(0.0)\n StartTimerGameTime(0.0)\nEndFunction\n")));
        var real = new ScriptTimers();
        var game = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        new ReferenceTimerNativeAdapters(host, gate, real, game).Bind();
        var instance = Attach(host, "MinimumTimer");
        Assert.True(host.RunEvent(instance, "Run").Completed);
        Assert.Empty(real.Advance(0.032));
        Assert.Single(real.Advance(0.0011));
        Assert.Empty(game.Advance(0.033));
        Assert.Single(game.Advance(0.0004));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ATimerFiresOnTimerOnceWithItsIdAfterTheInterval(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "Timed");

        var result = rig.Host.RunEvent(instance, "Run");

        Assert.Equal(2, rig.Report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(rig.Host, result));
        Assert.Equal(1, rig.Timers.Count);
        Assert.Equal(0, rig.Timers.Deliver(rig.Host, 1.0));
        Assert.Empty(rig.Fired);
        Assert.Equal(1, rig.Timers.Deliver(rig.Host, 0.5));
        Assert.Equal(new long[] { 7 }, rig.Fired.ToArray());
        Assert.Equal(0, rig.Timers.Deliver(rig.Host, 10));
        Assert.Equal(1, rig.Fired.Count);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheTimerIdDefaultsToZero(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "Timed");

        Assert.True(rig.Host.RunEvent(instance, "RunDefault").Completed);

        Assert.Equal(1, rig.Timers.Deliver(rig.Host, 1.0));
        Assert.Equal(new long[] { 0 }, rig.Fired.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void CancelTimerStopsAPendingTimer(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "Timed");
        Assert.True(rig.Host.RunEvent(instance, "Run").Completed);

        var result = rig.Host.RunEvent(instance, "Stop");

        Assert.True(result.Completed, TestHosts.Describe(rig.Host, result));
        Assert.Equal(0, rig.Timers.Count);
        Assert.Equal(0, rig.Timers.Deliver(rig.Host, 10));
        Assert.Empty(rig.Fired);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void StartingARunningTimerAgainRestartsIt(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "Timed");
        Assert.True(rig.Host.RunEvent(instance, "Run").Completed);
        Assert.Equal(0, rig.Timers.Deliver(rig.Host, 1.0));

        Assert.True(rig.Host.RunEvent(instance, "Run").Completed);

        Assert.Equal(1, rig.Timers.Count);
        Assert.Equal(0, rig.Timers.Deliver(rig.Host, 1.0));
        Assert.Equal(1, rig.Timers.Deliver(rig.Host, 0.5));
        Assert.Equal(new long[] { 7 }, rig.Fired.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TimersWithDifferentIdsFireInDueOrder(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "Timed");
        Assert.True(rig.Host.RunEvent(instance, "RunTwo").Completed);

        Assert.Equal(2, rig.Timers.Deliver(rig.Host, 3.0));

        Assert.Equal(new long[] { 2, 1 }, rig.Fired.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ACancelInsideAHandlerStopsAnotherTimerDueInTheSameFrame(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "Timed");
        Assert.True(rig.Host.RunEvent(instance, "RunPair").Completed);

        Assert.Equal(1, rig.Timers.Deliver(rig.Host, 1.0));

        Assert.Equal(new long[] { 11 }, rig.Fired.ToArray());
        Assert.Equal(0, rig.Timers.Count);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ARestartInsideAHandlerDoesNotFireTheReplacedTimerInTheSameFrame(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "TimedRestart");
        Assert.True(rig.Host.RunEvent(instance, "RunPair").Completed);

        Assert.Equal(1, rig.Timers.Deliver(rig.Host, 1.0));
        Assert.Equal(new long[] { 11 }, rig.Fired.ToArray());

        Assert.Equal(1, rig.Timers.Deliver(rig.Host, 1.0));
        Assert.Equal(new long[] { 11, 12 }, rig.Fired.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AZeroIntervalStartedByAHandlerFiresOncePerDeliver(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "TimedZero");
        Assert.True(rig.Host.RunEvent(instance, "Run").Completed);

        Assert.Equal(1, rig.Timers.Deliver(rig.Host, 1.0));
        Assert.Equal(1, rig.Timers.Deliver(rig.Host, 1.0));

        Assert.Equal(new long[] { 11, 11 }, rig.Fired.ToArray());
        Assert.Equal(1, rig.Timers.Count);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ATimerBelongsToTheScriptInstanceThatStartedIt(HostKind kind)
    {
        var rig = Setup(kind);
        var starter = Attach(rig.Host, "Timed");
        Attach(rig.Host, "Timed");
        Assert.True(rig.Host.RunEvent(starter, "Run").Completed);

        Assert.Equal(1, rig.Timers.Deliver(rig.Host, 2.0));

        Assert.Equal(new long[] { 7 }, rig.Fired.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AHandlerThatStartsTheTimerAgainFiresAgainOnTheNextInterval(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "Timed");
        Assert.True(rig.Host.RunEvent(instance, "Repeat").Completed);

        Assert.Equal(1, rig.Timers.Deliver(rig.Host, 1.0));
        Assert.Equal(1, rig.Timers.Count);
        Assert.Equal(1, rig.Timers.Deliver(rig.Host, 1.0));

        Assert.Equal(new long[] { 9, 9 }, rig.Fired.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ADiscardedInstanceIsSkippedAndCounted(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "Timed");
        Assert.True(rig.Host.RunEvent(instance, "Run").Completed);
        rig.Host.Discard(instance);

        Assert.Equal(0, rig.Timers.Deliver(rig.Host, 2.0));

        Assert.Equal(1, rig.Timers.Skipped);
        Assert.Empty(rig.Fired);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AScriptThatIsNotAnObjectReferenceStartsItsOwnTimer(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "Plain");

        var result = rig.Host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(rig.Host, result));
        Assert.Equal(1, rig.Timers.Count);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheTableRefusesANonFiniteIntervalAndIsBounded(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "Timed");

        Assert.False(rig.Timers.Start(instance, double.NaN, 1));
        Assert.False(rig.Timers.Start(instance, double.PositiveInfinity, 1));
        for (var id = 0; id < ScriptTimers.Capacity; id++) Assert.True(rig.Timers.Start(instance, 1, id));

        Assert.False(rig.Timers.Start(instance, 1, ScriptTimers.Capacity));
        Assert.True(rig.Timers.Start(instance, 5, 0));
        Assert.Equal(ScriptTimers.Capacity, rig.Timers.Count);
        rig.Timers.Clear();
        Assert.Equal(0, rig.Timers.Count);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AFullTableDropsTheTimersOfDiscardedScripts(HostKind kind)
    {
        var rig = Setup(kind);
        var replaced = Attach(rig.Host, "Timed");
        for (var id = 0; id < ScriptTimers.Capacity; id++) Assert.True(rig.Timers.Start(replaced, 1, id));
        rig.Host.Discard(replaced);

        Assert.True(rig.Timers.Start(Attach(rig.Host, "Timed"), 1, 0));

        Assert.Equal(1, rig.Timers.Count);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AParkedScriptsTimerIsListedForASaveAndADiscardedOrClosedOnesIsNot(HostKind kind)
    {
        var rig = Setup(kind);
        var replaced = Attach(rig.Host, "Timed");
        Assert.True(rig.Timers.Start(replaced, 1, 3));
        rig.Host.Discard(replaced);
        var next = Attach(rig.Host, "Timed");
        Assert.True(rig.Timers.Start(next, 5, 3));
        var cells = new CellScriptSession(rig.Host);
        var parked = cells.Bind("cell", "parked", "Timed");
        var closed = cells.Bind("cell", "closed", "Timed");
        Assert.True(rig.Timers.Start(parked, 7, 3));
        Assert.True(rig.Timers.Start(closed, 9, 3));
        cells.Close("closed", closed);
        cells.DetachCell("cell");

        Assert.True(parked.Detached);
        Assert.Equal(new[] { next, parked }, rig.Timers.Scheduled.Select(entry => entry.Instance));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANonPositiveIntervalClampsTo33MsAndANegativeAdvanceMovesNothing(HostKind kind)
    {
        var rig = Setup(kind);
        var instance = Attach(rig.Host, "Timed");
        Assert.True(rig.Timers.Start(instance, -3, 4));
        Assert.True(rig.Timers.Start(instance, 1, 5));

        Assert.Empty(rig.Timers.Advance(-10));
        Assert.Empty(rig.Timers.Advance(0.032));
        var due = rig.Timers.Advance(0.0011);

        Assert.Equal(new[] { 4 }, due.Select(entry => entry.Id).ToArray());
        Assert.Equal(1, rig.Timers.Count);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnprovenGateStillBindsEveryNative(HostKind kind)
    {
        var rig = Setup(kind, "UNPROVEN");

        Assert.Equal(2, rig.Report.Bound);
        Assert.All(rig.Report.Natives, outcome => Assert.Equal(AdapterState.Bound, outcome.State));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void GameTimeTimersFireOnTimerGameTimeFromTheirOwnTableAndCancel(HostKind kind)
    {
        var host = Track(TestHosts.Create(kind, Gate(),
            TestHosts.Stub("ScriptObject", null,
                "Function StartTimerGameTime(float afInterval, int aiTimerID = 0) native",
                "Function CancelTimerGameTime(int aiTimerID = 0) native"),
            TestHosts.Stub("ReferenceAlias", "ScriptObject"),
            TestHosts.Stub("Probe", null, "Function Fired(int value) global native"),
            new ScriptSpec("Hours",
                "Scriptname Hours extends ScriptObject\n" +
                "Function Run()\n  StartTimerGameTime(2.0, 3)\n  StartTimerGameTime(5.0, 4)\nEndFunction\n" +
                "Function Stop()\n  CancelTimerGameTime(4)\nEndFunction\n" +
                "Event OnTimerGameTime(int aiTimerID)\n  Probe.Fired(aiTimerID)\nEndEvent\n"),
            new ScriptSpec("AliasHours",
                "Scriptname AliasHours extends ReferenceAlias\n" +
                "Function Run()\n  StartTimerGameTime(2.0, 3)\nEndFunction\n" +
                "Event OnTimerGameTime(int aiTimerID)\n  Probe.Fired(aiTimerID)\nEndEvent\n")));
        var fired = new List<long>();
        host.RegisterNative(new NativeId("Probe", "Fired"), arguments =>
        {
            fired.Add(arguments[0].Integer);
            return PapyrusValue.None;
        });
        var timers = new ScriptTimers();
        var gameTimers = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        var report = new ReferenceTimerNativeAdapters(host, Gate(), timers, gameTimers).Bind();
        var instance = Attach(host, "Hours");

        Assert.Equal(4, report.Bound);
        Assert.True(host.RunEvent(instance, "Run").Completed);
        Assert.Equal(0, timers.Count);
        Assert.Equal(2, gameTimers.Count);
        Assert.True(host.RunEvent(instance, "Stop").Completed);
        Assert.Equal(0, gameTimers.Deliver(host, 1.5));
        Assert.Equal(1, gameTimers.Deliver(host, 0.5));
        Assert.Equal(new long[] { 3 }, fired.ToArray());
        Assert.Equal(0, gameTimers.Deliver(host, 10));

        var alias = Attach(host, "AliasHours");
        Assert.True(host.RunEvent(alias, "Run").Completed);
        Assert.Equal(1, gameTimers.Count);
        Assert.Equal(1, gameTimers.Deliver(host, 3));
        Assert.Equal(new long[] { 3, 3 }, fired.ToArray());
    }
}

public sealed class ReferenceNativeRegistryTests
{
    public static IEnumerable<object[]> SystemKeys()
    {
        yield return new object[] { ReferenceLinkNativeAdapters.SystemKey };
        yield return new object[] { ReferenceOpenNativeAdapters.SystemKey };
        yield return new object[] { ReferenceActivateNativeAdapters.SystemKey };
        yield return new object[] { ReferenceAnimationNativeAdapters.SystemKey };
        yield return new object[] { ReferenceTimerNativeAdapters.SystemKey };
        yield return new object[] { PlaceAtMeNativeAdapters.SystemKey };
    }

    [Theory]
    [MemberData(nameof(SystemKeys))]
    public void TheRecordedRegistryApproximatesTheReferenceSystem(string key)
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var registry = EvidenceRegistry.Load(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json"))));
        var gate = new EvidenceGate(registry);

        var decision = gate.Gate(key);

        Assert.True(registry.Has(key));
        Assert.Equal(EvidenceStatus.Approximated, registry.StatusFor(key));
        Assert.True(decision.Allowed);
    }

    [Fact]
    public void EveryReferenceNativeFamilyNamesItsSystemRowAndTheAdapterPackage()
    {
        var families = new[]
        {
            ReferenceLinkNativeAdapters.GetFamily,
            ReferenceOpenNativeAdapters.SetFamily,
            ReferenceOpenNativeAdapters.GetFamily,
            ReferenceActivateNativeAdapters.ActivateFamily,
            ReferenceAnimationNativeAdapters.PlayFamily,
            ReferenceAnimationNativeAdapters.PlayAndWaitFamily,
            ReferenceAnimationEventNativeAdapters.RegisterFamily,
            ReferenceAnimationEventNativeAdapters.UnregisterFamily,
            ReferenceTimerNativeAdapters.StartFamily,
            ReferenceTimerNativeAdapters.CancelFamily,
            PlaceAtMeNativeAdapters.PlaceFamily,
        };

        Assert.Equal(families.Length, families.Select(family => family.Native).Distinct().Count());
        Assert.All(families, family => Assert.StartsWith("system.", family.Key));
    }
}

public sealed class CtdaEvaluatorParityTests
{
    [Fact]
    public void EvaluatorIsProvidedByCore()
    {
        Assert.Equal("OpenCw.Core", typeof(CtdaEvaluator).Assembly.GetName().Name);
    }

    [Fact]
    public void ManagedResultsMatchPinnedRadicleAcrossConditionGroups()
    {
        var random = new Random(7142);
        for (int sample = 0; sample < 5000; sample++)
        {
            int count = random.Next(0, 9);
            var rules = new ConditionRule[count];
            var values = new ConditionInput[count];
            for (int i = 0; i < count; i++)
            {
                byte flags = (byte)((random.Next(8) << 5) | (random.Next(2) == 0 ? 1 : 0) | (random.Next(2) == 0 ? 4 : 0));
                var rhs = (float)random.Next(-2, 3);
                rules[i] = new ConditionRule(flags, unchecked((uint)BitConverter.SingleToInt32Bits(rhs)), (ushort)(100 + i), (uint)random.Next(2), (uint)random.Next(2));
                values[i] = new ConditionInput(random.Next(4) != 0, random.Next(-2, 3), random.Next(4) != 0,
                    random.Next(-2, 3), random.Next(5) == 0 ? 7 : rules[i].RunOn, random.Next(5) == 0 ? 7 : rules[i].Reference);
            }
            Assert.Equal(PackageRules.EvaluateConditions(rules, values), RadicleCtdaAdapter.Evaluate(rules, values));
        }
    }

    [Fact]
    public void PackageSelectionMatchesPinnedRadicleForFalseUnknownAndTrueCandidates()
    {
        var rule = new ConditionRule(0, unchecked((uint)BitConverter.SingleToInt32Bits(1)), 7, 0, 0);
        var inputs = new[] { RadicleCtdaAdapter.Unknown, new ConditionInput(true, 0, false, 0, 0, 0), new ConditionInput(true, 1, false, 0, 0, 0) };
        var clock = new ScheduleClockTime(600, 1, 1, 1, 12, 0, 31);
        foreach (var first in inputs)
        foreach (var second in inputs)
        {
            var candidates = new[] { first, second }.Select(value => new PackageCandidateInput(PackageRules.NoSchedule, new[] { rule }, new[] { value })).ToArray();
            var expected = PackageRules.SelectPackage(candidates, clock);
            var actual = RadicleCtdaAdapter.SelectPackage(candidates, clock);
            Assert.Equal(expected.State, actual.State);
            Assert.Equal(expected.SelectedIndex, actual.SelectedIndex);
            Assert.Equal(expected.BlockingIndex, actual.BlockingIndex);
            Assert.Equal(expected.Reasons, actual.Reasons);
        }
    }

    [Fact]
    public void TheServiceBackedCtdaOverloadsRefuseAMissingContainerInsteadOfAnsweringUnevaluable()
    {
        var arguments = new[] { EngineValue.FromString("MQ101") };
        var function = Radicle.Interop.ConditionFunctions.Id("GetStage");
        Assert.NotNull(function);
        var rule = new ConditionRule(0, 0, function!.Value, 0, 0);
        Assert.Throws<ArgumentNullException>(() => CtdaEvaluator.TryEvaluateFunction("GetStage", null!, arguments, out _));
        Assert.Throws<ArgumentNullException>(() => CtdaEvaluator.TryEvaluateFunction(function.Value, _ => "GetStage", null!, arguments, out _));
        Assert.Throws<ArgumentNullException>(() => RadicleCtdaAdapter.Input(rule, null!, arguments, () => null));
    }

    [Fact]
    public void ProductionCtdaFunctionsDispatchThroughTheGeneratedRegistry()
    {
        var services = new StubEngineServices();
        services.QuestStages["MQ101"] = 110;
        Assert.Contains(OpenCwCoreGeneratedRegistry.CtdaConditions, entry => entry.PrimaryKey == "GetStage");
        Assert.True(OpenCwCoreGeneratedRegistry.TryDispatchCtdaCondition(
            "GetStage", services, new[] { EngineValue.FromString("MQ101") }, out var dispatched));
        Assert.Equal(110.0, dispatched.AsDouble(), 6);
        Assert.True(CtdaEvaluator.TryEvaluateFunction("GetStage", services, new[] { EngineValue.FromString("MQ101") }, out var evaluated));
        Assert.Equal(110.0, evaluated, 6);
        var function = Radicle.Interop.ConditionFunctions.Id("GetStage");
        Assert.NotNull(function);
        var rule = new ConditionRule(0, unchecked((uint)BitConverter.SingleToInt32Bits(110f)), function!.Value, 0, 0);
        var input = RadicleCtdaAdapter.Input(rule, services, new[] { EngineValue.FromString("MQ101") }, () => null);
        Assert.True(input.Known);
        Assert.Equal(110.0, input.Value, 6);
        Assert.Equal(RuleVerdict.True, RadicleCtdaAdapter.Evaluate(new[] { rule }, new[] { input }).Verdict);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;
using FormKey = Radicle.Interop.FormKey;
using DialogueInfo = Radicle.Interop.DialogueInfo;
using DialogueText = Radicle.Interop.DialogueText;
using Xunit;
using NameKind = Radicle.Interop.Native.NameKind;

public sealed class DialogueEffectsTests : HostFixture
{
    static readonly FormKey QuestKey = new("Quests.esp", 0x800);

    static EvidenceGate Gate() => TestHosts.Gate(
        new[] { QuestStateMachine.LifecycleKey, QuestRuntime.FragmentTimingKey }.Select(key => (key, "ENGINE_POLICY")).ToArray());

    static DialogueInfoData Info(InfoResult? result, FormKey? quest) =>
        new(new FormKey("Quests.esp", 0x900),
            new DialogueInfo(null, null, null, null, null, null, null, null, null, new DialogueText(NameKind.Absent, null, 0), [], []),
            [], null, [], quest, false, result);

    static (QuestStateMachine Machine, QuestStageEffects Effects) Setup(bool running = true)
    {
        var machine = new QuestStateMachine(Gate());
        machine.BindFragments(QuestKey.ToString(), [new QuestStartupFragment(30, 0, "QF_Probe", "Fragment_30")]);
        if (running)
            Assert.True(machine.Apply(QuestKey.ToString(), QuestNative.Start));
        return (machine, new QuestStageEffects(machine, new FragmentHost(machine)));
    }

    [Fact]
    public void AnOnEndStageSetsTheQuestStageAndRunsItsQuestFragments()
    {
        var (machine, effects) = Setup();
        var outcome = Assert.Single(effects.RunEffects(Info(new InfoResult(null, 30, false), QuestKey), true));
        Assert.Equal(EffectStatus.Applied, outcome.Status);
        Assert.Contains("1 quest fragment(s) ran", outcome.Detail);
        Assert.Equal(30, machine.StageOf(QuestKey.ToString()));
    }

    [Fact]
    public void AnOnBeginStageIsNotRunAtTheEnd()
    {
        var (machine, effects) = Setup();
        Assert.Empty(effects.RunEffects(Info(new InfoResult(30, null, false), QuestKey), true));
        Assert.Equal(0, machine.StageOf(QuestKey.ToString()));
    }

    [Fact]
    public void ANotRunningQuestRefusesTheStageAndChangesNothing()
    {
        var (machine, effects) = Setup(running: false);
        var outcome = Assert.Single(effects.RunEffects(Info(new InfoResult(null, 30, false), QuestKey), true));
        Assert.Equal(EffectStatus.Refused, outcome.Status);
        Assert.Equal(0, machine.StageOf(QuestKey.ToString()));
    }

    [Fact]
    public void AStageWithoutAParentQuestIsRefused()
    {
        var (_, effects) = Setup();
        Assert.Equal(EffectStatus.Refused, Assert.Single(effects.RunEffects(Info(new InfoResult(null, 30, false), null), true)).Status);
    }

    [Fact]
    public void AThrowingFragmentDrainIsAFailedOutcomeNotAnException()
    {
        var machine = new QuestStateMachine(Gate());
        Assert.True(machine.Apply(QuestKey.ToString(), QuestNative.Start));
        var effects = new QuestStageEffects(machine, new FragmentHost(machine, throws: true));
        var outcome = Assert.Single(effects.RunEffects(Info(new InfoResult(null, 30, false), QuestKey), true));
        Assert.Equal(EffectStatus.Failed, outcome.Status);
        Assert.Contains("drain broke", outcome.Detail);
    }

    static InfoVmadParse Rows(params InfoFragmentRow[] rows) => new("F_Info", [], rows, null);

    sealed class FragmentHost(QuestStateMachine machine, List<string>? calls = null, bool completes = true, bool throws = false) : IDialogueFragmentHost
    {
        public bool CanRunInfoFragments => calls is not null;

        public (int Ran, int Refused) DrainQuestFragments() => throws
            ? throw new System.InvalidOperationException("drain broke")
            : (machine.TakeQueuedFragments().Count, 0);

        public (bool Completed, string Detail) RunInfoFragment(string info, InfoVmadParse parse, InfoFragmentRow row, string? quest = null)
        {
            calls!.Add($"{info} {row.Script}.{row.Function}");
            return (completes, completes ? "completed" : "the host refused it");
        }
    }

    static QuestStageEffects WithRunner(List<string> calls, bool completes = true)
    {
        var machine = new QuestStateMachine(Gate());
        return new QuestStageEffects(machine, new FragmentHost(machine, calls, completes));
    }

    [Fact]
    public void AVmadThatWasNotReadIsRefusedAtTheEndAndNeverCountedAsApplied()
    {
        var (_, effects) = Setup();
        var outcome = Assert.Single(effects.RunEffects(Info(new InfoResult(null, null, true), QuestKey), true));
        Assert.Equal(EffectStatus.Refused, outcome.Status);
        Assert.Equal(QuestStageEffects.FragmentNotRead, outcome.Detail);
    }

    [Fact]
    public void AnUnparseableVmadIsRefusedWithTheParserReason()
    {
        var (_, effects) = Setup();
        var parse = InfoVmadParse.Failed("the VMAD subrecord ends early at offset 9 of 9");
        var outcome = Assert.Single(effects.RunEffects(Info(new InfoResult(null, null, true, null, parse), QuestKey), true));
        Assert.Equal(EffectStatus.Refused, outcome.Status);
        Assert.Contains("ends early", outcome.Detail);
    }

    [Fact]
    public void TheBeginRowRunsAtBeginAndTheEndRowAtEndEachThroughTheHost()
    {
        var calls = new List<string>();
        var effects = WithRunner(calls);
        var result = new InfoResult(null, null, true, null, Rows(new InfoFragmentRow(false, "F_Info", "Fragment_Begin"), new InfoFragmentRow(true, "F_Info", "Fragment_End")));
        Assert.Equal(EffectStatus.Applied, Assert.Single(effects.RunEffects(Info(result, QuestKey), false)).Status);
        Assert.EndsWith("F_Info.Fragment_Begin", Assert.Single(calls));
        Assert.Equal(EffectStatus.Applied, Assert.Single(effects.RunEffects(Info(result, QuestKey), true)).Status);
        Assert.Equal(2, calls.Count);
        Assert.EndsWith("F_Info.Fragment_End", calls[1]);
    }

    [Fact]
    public void AnInfoWithOnlyAnEndRowRunsNothingAtBegin()
    {
        var calls = new List<string>();
        var result = new InfoResult(null, null, true, null, Rows(new InfoFragmentRow(true, "F_Info", "Fragment_End")));
        Assert.Empty(WithRunner(calls).RunEffects(Info(result, QuestKey), false));
        Assert.Empty(calls);
    }

    [Fact]
    public void AFragmentTheHostRefusesIsRefusedWithItsReasonNotApplied()
    {
        var result = new InfoResult(null, null, true, null, Rows(new InfoFragmentRow(true, "F_Info", "Fragment_End")));
        var outcome = Assert.Single(WithRunner([], completes: false).RunEffects(Info(result, QuestKey), true));
        Assert.Equal(EffectStatus.Refused, outcome.Status);
        Assert.Equal("the host refused it", outcome.Detail);
    }

    [Fact]
    public void AnUnreadableVmadIsReportedAtBeginAndNotAgainAtEnd()
    {
        var (_, effects) = Setup();
        var result = new InfoResult(null, null, true, null, InfoVmadParse.Failed("the VMAD subrecord ends early"));
        var begin = Assert.Single(effects.RunEffects(Info(result, QuestKey), false));
        Assert.Equal(EffectStatus.Refused, begin.Status);
        Assert.Contains("ends early", begin.Detail);
        Assert.Empty(effects.RunEffects(Info(result, QuestKey), true));
    }

    [Fact]
    public void AnInfoWithoutAResultDoesNothing()
    {
        var (_, effects) = Setup();
        Assert.Empty(effects.RunEffects(Info(null, QuestKey), true));
        Assert.Empty(effects.RunEffects(Info(InfoResult.None, QuestKey), false));
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;
using OpenCommonwealth.Services.Papyrus.Session;

public sealed class InitializationPreflightTests : HostFixture
{
    private const string Metadata = "[{\"name\":\"First\",\"properties\":[]},{\"name\":\"Second\",\"properties\":[]}]";
    private static readonly PapyrusOwnerId Owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Ref:Probe.esp");
    private static readonly QuestStartupMetadata EmptyMetadata = new(Array.Empty<QuestStartupProperty>(), "",
        Array.Empty<QuestStartupProperty>(), Array.Empty<QuestStartupFragment>(), Array.Empty<int>(),
        Array.Empty<QuestStartupAliasScript>(), Array.Empty<QuestStartupProperty>());
    private static readonly QuestStartupInput[] Startup =
    {
        new("000100:Probe.esp", true, Array.Empty<string>(), 0, 0, Metadata: EmptyMetadata),
        new("000200:Probe.esp", true, new[] { "First", "Second" }, 0, 0, Metadata: EmptyMetadata),
        new("000300:Probe.esp", false, Array.Empty<string>(), 0, 0, Metadata: EmptyMetadata),
    };
    private static readonly ScriptSpec[] Scripts =
    {
        OnInitOnly("First"),
        OnInitOnly("Second"),
    };
    private static readonly (string Key, string Status)[] FileRows =
    {
        (QuestRuntime.StartupOrderingKey, "ENGINE_POLICY"),
        (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
        ("vm.session.cell_lifecycle", "ENGINE_POLICY"),
        ("vmad.reference_compiled_attachments", "ENGINE_POLICY"),
        ("vmad.reference_source", "ENGINE_POLICY"),
        ("owner.engine_identity", "ENGINE_POLICY"),
    };

    private static ScriptSpec OnInitOnly(string name) =>
        new(name, $"Scriptname {name}\nFunction OnInit()\nEndFunction\n");

    private static EvidenceGate Gate(string? status)
    {
        if (status is not null)
        {
            return TestHosts.Gate(FileRows.Append((EvidenceKeys.OnInitBarrier, status)).ToArray());
        }
        var rows = TestHosts.PolicyRows
            .Where(row => row.Key != EvidenceKeys.OnInitBarrier)
            .Concat(FileRows)
            .ToDictionary(row => row.Key, row => row.Status, StringComparer.Ordinal);
        var entries = rows.Select(row => $"{{\"key\":\"{row.Key}\",\"status\":\"{row.Value}\"}}");
        return new EvidenceGate(EvidenceRegistry.Load(
            $"{{\"schema\":\"{EvidenceRegistry.SchemaName}\",\"rows\":[{string.Join(",", entries)}]}}"));
    }

    private IScriptHost Host(HostKind kind, EvidenceGate gate) => Track(TestHosts.Create(kind, gate, Scripts));

    public static IEnumerable<object[]> ClosedHostCases()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            foreach (var status in new string?[] { null, "UNPROVEN", "CONTRADICTED" })
            {
                foreach (var separateHost in new[] { false, true })
                {
                    yield return new object[] { host[0], status!, separateHost };
                }
            }
        }
    }

    public static IEnumerable<object[]> ClosedInitializationCases()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            foreach (var status in new string?[] { null, "UNPROVEN", "CONTRADICTED" })
            {
                yield return new object[] { host[0], status! };
            }
        }
    }

    public static IEnumerable<object[]> AllowedInitializationCases()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            foreach (var status in new[] { "PROVEN", "ENGINE_POLICY", "APPROXIMATED" })
            {
                yield return new object[] { host[0], status };
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllowedInitializationCases))]
    public void AllowedInitializationKeepsOneApproximationPerInitializedScript(HostKind kind, string status)
    {
        var gate = Gate(status);
        var per = kind == HostKind.Radicle ? 2 : 1;
        var session = new GameSession(Host(kind, gate), gate, Startup);
        var attached = session.AttachReference("Cell", Owner, Metadata);
        Assert.Null(attached.Refusal);
        Assert.All(attached.Initialization, result => Assert.True(result.Completed));
        Assert.Equal(2, attached.Instances.Count);
        Assert.Equal(status == "APPROXIMATED" ? 2 * per : 0, gate.ApproximationCount);
        Assert.True(session.StartNewGame().Applied);
        Assert.Equal(2, session.Quests.StartedQuests);
        Assert.Equal(2, session.Quests.AttachedScripts);
        Assert.Equal(status == "APPROXIMATED" ? 4 * per : 0, gate.ApproximationCount);
        Assert.All(session.Host.Instances, instance => Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AClosedInitializationGateDoesNotRefuseScriptFreeStartupOrReferences(HostKind kind)
    {
        var gate = Gate("UNPROVEN");
        var session = new GameSession(Host(kind, gate), gate, new[] { Startup[0] });
        Assert.True(session.StartNewGame().Applied);
        Assert.Null(session.AttachReference("Cell", Owner, "[]").Refusal);
        Assert.Empty(session.Host.Instances);
        Assert.Equal(0, gate.StopCount);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System.Text.Json;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Xunit;

public sealed class VanillaNativeGapRatchetTests
{
    private sealed class NoRelations : IActorRelations
    {
        public int? ReactionOf(string actorKey, string otherKey) => null;
    }

    private sealed class NoForms : IActorValueFormLookup
    {
        public string? FormKeyOf(string editorId) => null;
    }

    private sealed class NoLife : IActorLifeSource
    {
        public bool TryIsDead(PapyrusOwnerId owner, out bool dead)
        {
            dead = false;
            return false;
        }
    }

    private sealed class NoWorld : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.Spoken, 1, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "x");
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => true;
    }

    private sealed class NoLists : IFormListSource
    {
        public IReadOnlyList<string>? BaseForms(string listKey) => null;
    }

    private sealed class NoClips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => null;
    }

    private sealed class NoOpen : IReferenceOpenAccess
    {
        public bool TrySetOpen(string refKey, bool open) => false;
        public bool TryGetOpen(string refKey, out bool open)
        {
            open = false;
            return false;
        }
    }

    private sealed class NoTrap : ITrapNativeHost
    {
        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) { }
        public void TrapHit(string victimKey, TrapHit hit) { }
        public void KnockArea(string sourceKey, double magnitude, double radius) { }
        public bool FireWeapon(string weaponKey, string sourceKey, string? ammoKey) => false;
    }

    private sealed class NoPlacer : IFormPlacer
    {
        public bool Supports(string baseFormKey) => false;
        public string? Place(string receiverRefKey, string baseFormKey) => null;
    }

    private sealed class NoActorState : IActorStateAccess
    {
        public bool TrySet(string refKey, ActorStateFlag flag, bool value) => false;
        public bool TryGet(string refKey, ActorStateQuery query, out bool value)
        {
            value = false;
            return false;
        }
    }

    private sealed class NoActorFactions : IActorFactions
    {
        public int? Rank(string actor, string faction) => null;
        public void SetRank(string actor, string faction, int rank) { }
        public void Leave(string actor, string faction) { }
    }

    private sealed class NoTransforms : IReferenceTransformHost
    {
        public bool SetPosition(string refKey, double x, double y, double z) => false;
        public bool SetAngle(string refKey, double x, double y, double z) => false;
        public bool SetScale(string refKey, double scale) => false;
        public double? ScaleOf(string refKey) => null;
        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) { }
    }

    private static StartupHostCallbacks ProductionStartup() => new()
    {
        IsPluginInstalled = _ => true,
        RequestAutoSave = () => { },
        RequestSave = () => { },
        IsInMenuMode = () => false,
        StopSoundInstance = _ => { },
        SetCamSwitch = (_, _) => { },
        ChangeImageSpace = (_, _, _) => { },
        PopImageSpace = (_, _, _) => { },
        SetRadioOn = (_, _) => { },
        IsRadioOn = _ => false,
    };

    private static ObjectStateHostCallbacks ProductionObjectState() => new()
    {
        IsLocked = _ => false,
        GetLockLevel = _ => 0,
        SetLocked = (_, _, _) => { },
    };

    internal sealed record Production(RadicleScriptHost Host, HashSet<string> Adapters) : IDisposable
    {
        public void Dispose() => Host.Dispose();
    }

    private static readonly string[] QuestKeys = [QuestStateMachine.LifecycleKey, QuestStateMachine.SetActiveKey, QuestRuntime.FragmentTimingKey, "owner.engine_identity"];

    private static readonly Dictionary<string, string> Unwired = new(StringComparer.Ordinal);

    internal static Production BindProduction()
    {
        var keys = typeof(CoreNativeAdapters).Assembly.GetTypes()
            .Where(type => type.IsPublic && !type.IsAbstract && type.Name.EndsWith("NativeAdapters", StringComparison.Ordinal))
            .SelectMany(type => type.GetFields().Where(field => field.IsLiteral && field.Name.EndsWith("SystemKey", StringComparison.Ordinal))
                .Select(field => (string)field.GetRawConstantValue()!)).Distinct()
            .Select(key => (key, "ENGINE_POLICY"))
            .Concat(QuestKeys.Select(key => (key, "ENGINE_POLICY")))
            .Concat(new[]
            {
                (NativeSet.NotificationKey, "ENGINE_POLICY"), (NativeSet.MessageBoxKey, "ENGINE_POLICY"),
                (UiServices.BindingKey, "PROVEN"), (UiServices.LatentKey, "PROVEN"), (UiServices.MenuKey, "PROVEN"),
            }).ToArray();
        var gate = TestHosts.Gate(keys);
        var host = (RadicleScriptHost)TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Debug"), TestHosts.Stub("Message"), TestHosts.Stub("UI"));
        var sinks = new NativeSet(gate);
        sinks.BindBaseSet();
        sinks.Install(host);
        var adapters = new HashSet<string>();
        void Add<T>(AdapterReport report) => adapters.Add(typeof(T).Name);
        var world = new NoWorld();
        var registrations = new EventRegistrations();
        var held = new HeldItems();
        var mods = new ObjectModStack(_ => null, _ => false, (_, _) => false);
        var equipment = new ActorEquipment();
        var itemEvents = new ReferenceItemEvents(registrations, (_, _) => false);
        var animations = new ReferenceAnimations(new NoClips());
        var activations = new DeferredActivations(new PapyrusEventBridge(host, gate));
        var formLists = new FormListRuntime(new NoLists());
        Func<string, int, string?> alias = (_, _) => null;
        Func<string, IReadOnlyCollection<string>?> recordKeywords = _ => null;

        Add<FastTravelNativeAdapters>(new FastTravelNativeAdapters(host, gate, new FastTravelState(_ => null), _ => true, () => true, alias).Bind());
        Add<ReferenceLinkNativeAdapters>(new ReferenceLinkNativeAdapters(host, gate, (_, _) => null).Bind());
        Add<ReferenceOpenNativeAdapters>(new ReferenceOpenNativeAdapters(host, gate, new NoOpen(), animations).Bind());
        Add<ReferenceActivateNativeAdapters>(new ReferenceActivateNativeAdapters(host, gate, activations, alias, (_, _, _) => true).Bind());
        Add<ReferenceAnimationNativeAdapters>(new ReferenceAnimationNativeAdapters(host, gate, animations, alias).Bind());
        Add<ReferenceAnimationEventNativeAdapters>(new ReferenceAnimationEventNativeAdapters(host, gate, animations, alias).Bind());
        Add<ReferenceTimerNativeAdapters>(new ReferenceTimerNativeAdapters(host, gate, new ScriptTimers(), new ScriptTimers(ScriptTimers.GameTimeHandlerName)).Bind());
        Add<ObjectModNativeAdapters>(new ObjectModNativeAdapters(host, gate, mods, held).Bind());
        Add<InventoryNativeAdapters>(new InventoryNativeAdapters(host, gate, held, itemEvents, equipment, mods).Bind());
        Add<EquipmentNativeAdapters>(new EquipmentNativeAdapters(host, gate, new EquipmentNativeState(equipment, held, null, itemEvents), new EquipmentNativeCombat(_ => new EquipSlot(1, false), recordKeywords, (_, _) => { })).Bind());
        Add<PlaceAtMeNativeAdapters>(new PlaceAtMeNativeAdapters(host, gate, new NoPlacer()).Bind());
        new TrapNativeAdapters(host, new NoTrap()).Bind();
        adapters.Add(nameof(TrapNativeAdapters));

        Add<GameTimeNativeAdapters>(GameTimeNativeAdapters.BindPassTime(host, gate, _ => { }));
        Add<CoreNativeAdapters>(new CoreNativeAdapters(host, gate, () => 3.0, () => null, _ => { }).Bind());
        Add<FormLookupNativeAdapters>(new FormLookupNativeAdapters(host, gate, _ => null, _ => null, (_, _) => { }).Bind());
        Add<CustomEventNativeAdapters>(new CustomEventNativeAdapters(host, gate, new CustomEventRegistry()).Bind());
        Add<EventRegistrationNativeAdapters>(new EventRegistrationNativeAdapters(host, gate, registrations).Bind());
        Add<FormListNativeAdapters>(new FormListNativeAdapters(host, gate, formLists, null!, _ => { }, _ => null).Bind(includeLeveled: false));
        Add<StartupNativeAdapters>(new StartupNativeAdapters(host, gate, ProductionStartup()).Bind(presentationOwnsImageSpace: true));
        Add<ScriptEventNativeAdapters>(new ScriptEventNativeAdapters(host, gate, registrations).Bind());
        Add<ObjectStateNativeAdapters>(new ObjectStateNativeAdapters(host, gate, ProductionObjectState(), _ => { }).Bind());
        Add<ActorValueNativeAdapters>(new ActorValueNativeAdapters(host, gate, new ActorValueOverlay(),
            (string _, string _, out string source) => { source = ""; return null; }, _ => { }, new ActiveMagicEffects()).Bind());
        Add<KeywordNativeAdapters>(new KeywordNativeAdapters(host, gate, new KeywordOverlay(), recordKeywords, _ => Array.Empty<string>(), (_, _) => { }).Bind());
        Add<ReferencePositionNativeAdapters>(new ReferencePositionNativeAdapters(host, gate, _ => null).Bind());
        new ReferenceOverrideNativeAdapters(host, new OpenCommonwealth.Services.Interaction.ReferenceOverrides(), new NoOwners()).Bind();
        adapters.Add(nameof(ReferenceOverrideNativeAdapters));
        Add<ActorPackageNativeAdapters>(new ActorPackageNativeAdapters(host, gate, _ => false, _ => { }).Bind());
        Add<ChargenNativeAdapters>(new ChargenNativeAdapters(host, gate, (_, _, _) => false, _ => { }, is3DLoaded: _ => false, baseObject: _ => null).Bind(
            new HashSet<NativeId> { EquipmentNativeAdapters.EquipFamily.Native }));
        Add<ActorBaseNativeAdapters>(new ActorBaseNativeAdapters(host, gate, new OpenCommonwealth.ActorBaseFlagStore(_ => null, _ => [])).Bind());
        Add<ActorRecordNativeAdapters>(new ActorRecordNativeAdapters(host, gate, new ActorNativeGapTests.Facts()).Bind());
        Add<ActorMovementNativeAdapters>(new ActorMovementNativeAdapters(host, gate, new ActorNativeGapTests.Movement()).Bind());
        Add<ActorCombatControlNativeAdapters>(new ActorCombatControlNativeAdapters(host, gate, new OpenCommonwealth.ActorCombatAccess(_ => null, _ => null, _ => null, _ => { }, () => [], _ => { }, key => key, key => key, "player")).Bind());
        Add<GameCombatValueNativeAdapters>(new GameCombatValueNativeAdapters(host, gate, new NoForms()).Bind());
        Add<ActorRelationNativeAdapters>(new ActorRelationNativeAdapters(host, gate, new NoRelations(), new OpenCommonwealth.PlayerEnemyFactions()).Bind());
        Add<ActorRuntimeNativeAdapters>(new ActorRuntimeNativeAdapters(host, gate, new ActorRuntimeOverlay(), _ => Array.Empty<EngineObjectReference>(), _ => { }).Bind());
        Add<ReferenceLocationAndWorkshopNativeAdapters>(new ReferenceLocationAndWorkshopNativeAdapters(host, gate, new LocationRefTypeOverlay(), (_, _) => false, _ => { }).Bind());

        Add<CombatNativeAdapters>(new CombatNativeAdapters(host, gate, new NoLife()).Bind());
        Add<ActivationNativeAdapters>(new ActivationNativeAdapters(host, gate, (_, _, _) => { }, _ => false, alias).Bind());
        Add<EnableNativeAdapters>(new EnableNativeAdapters(host, gate, (_, _) => { }, _ => { }, _ => true, alias).Bind());
        Add<TeammateNativeAdapters>(new TeammateNativeAdapters(host, gate, (_, _) => { }, _ => false, (_, _) => { }).Bind());
        Add<XpNativeAdapters>(new XpNativeAdapters(host, gate, (_, _) => { }, _ => 0L).Bind());
        Add<ActorStateNativeAdapters>(new ActorStateNativeAdapters(host, gate, new NoActorState()).Bind());
        Add<CrimeFactionNativeAdapters>(new CrimeFactionNativeAdapters(host, gate, (string _, out string? faction) => { faction = null; return true; }, (_, _) => { }).Bind());
        Add<FactionNativeAdapters>(new FactionNativeAdapters(host, gate, _ => false, _ => -1, (_, _) => true, _ => true, new NoActorFactions()).Bind());
        Add<PerkNativeAdapters>(new PerkNativeAdapters(host, gate, _ => true, _ => false, _ => true, _ => true).Bind());
        Add<SceneNativeAdapters>(new SceneNativeAdapters(host, gate, new SceneRuntime(_ => null, world), world, _ => { }, alias).Bind());
        Add<DialogueNativeAdapters>(new DialogueNativeAdapters(host, gate, new OpenCommonwealth.Services.Papyrus.Session.GameSession(host, gate), null, new SceneRuntime(_ => null, world)).Bind());
        var resolver = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), _ => null);
        Add<AliasNativeAdapters>(new AliasNativeAdapters(host, gate, resolver, _ => null).Bind());
        Add<CollectionAliasNativeAdapters>(new CollectionAliasNativeAdapters(host, gate, resolver, _ => null).Bind());
        Add<LooksMenuNativeAdapters>(new LooksMenuNativeAdapters(host, gate, registrations, (_, _) => false).Bind());
        Add<WorkshopNativeAdapters>(new WorkshopNativeAdapters(host, gate, new WorkshopNativeGapTests.BenchHost(null!, new(), []), new InventoryService()).Bind());

        new QuestStateMachine(gate).Bind(host, ["quest"]);

        Add<UnsupportedNativeAdapters>(new UnsupportedNativeAdapters(host, gate, _ => { }).Bind());
        Add<SupplementNativeAdapters>(new SupplementNativeAdapters(host, _ => { }).Bind());
        new QueryNativeAdapters(host, new QueryNativeTests.Queries(), new NativeWorldState()).Bind();
        adapters.Add(nameof(QueryNativeAdapters));
        new SenseNativeAdapters(host, new ScriptActionNativeTests.Senses()).Bind();
        adapters.Add(nameof(SenseNativeAdapters));
        new FindNativeAdapters(host, new ScriptActionNativeTests.Finder()).Bind();
        adapters.Add(nameof(FindNativeAdapters));
        new MagicScriptNativeAdapters(host, new ScriptActionNativeTests.Magic(), new ActiveMagicEffects(), new ActiveEffectBindings()).Bind();
        adapters.Add(nameof(MagicScriptNativeAdapters));
        new WorldSwitchNativeAdapters(host, new ScriptActionNativeTests.Finder(), new InputLayerService(), new NativeWorldState(), new ReferenceOverrides()).Bind();
        adapters.Add(nameof(WorldSwitchNativeAdapters));
        new VisualEffectNativeAdapters(host, new ScriptActionNativeTests.Effects()).Bind();
        adapters.Add(nameof(VisualEffectNativeAdapters));
        new PlacementNativeAdapters(host, new ScriptActionNativeTests.Placements(), new NativeWorldState()).Bind();
        adapters.Add(nameof(PlacementNativeAdapters));
        new ActorBodyNativeAdapters(host, new ScriptActionNativeTests.Body(), new NativeWorldState()).Bind();
        adapters.Add(nameof(ActorBodyNativeAdapters));
        new ReferenceTransformNativeAdapters(host, new NoTransforms()).Bind();
        adapters.Add(nameof(ReferenceTransformNativeAdapters));
        new UiServices(host, new RecordingUiService(), gate).Attach();
        var engineWorld = new WorldQueryService();
        CoreServiceAdoption.Enable(host, new EngineServicesContainer(engineWorld, new WorldMutationService(engineWorld), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService()));
        return new Production(host, adapters);
    }

    [Fact]
    public void EveryNativeAdapterTypeIsBoundByTheProductionSetOrExcludedWithAReason()
    {
        var adapters = typeof(CoreNativeAdapters).Assembly.GetTypes()
            .Where(type => type.IsPublic && !type.IsAbstract && type.Name.EndsWith("NativeAdapters", StringComparison.Ordinal)).Select(type => type.Name).ToHashSet();
        using var production = BindProduction();
        Assert.Empty(adapters.Except(production.Adapters).Except(Unwired.Keys));
        Assert.Empty(Unwired.Keys.Where(production.Adapters.Contains));
        Assert.Empty(Unwired.Keys.Where(name => !adapters.Contains(name)));
        Assert.All(Unwired.Values, reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }
}
}
