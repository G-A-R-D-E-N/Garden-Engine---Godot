using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class HeldReferenceScriptsTests : HostFixture
{
    private const string Metadata = "[{\"name\":\"BenchScript\",\"properties\":[]}]";
    private static readonly PapyrusOwnerId Bench = PapyrusOwnerId.ForPlacedReference("000002:Test.esm", "000003:Test.esm");

    [Fact]
    public void AHeldReferenceRunsItsScriptsBeforeItsCellLoadsAndKeepsThemAfterwards()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form", "Event OnWorkshopObjectPlaced(ObjectReference akReference)\nEndEvent"),
            TestHosts.Stub("Probe", null, "Function Ping(string asWhat) global native"),
            new ScriptSpec("BenchScript",
                "Scriptname BenchScript extends ObjectReference\n" +
                "Event OnInit()\n  Probe.Ping(\"init\")\nEndEvent\n" +
                "Event OnWorkshopObjectPlaced(ObjectReference akReference)\n  Probe.Ping(\"placed\")\nEndEvent\n")));
        var seen = new List<string>();
        host.RegisterNative(new NativeId("Probe", "Ping"), args =>
        {
            seen.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });
        var session = new GameSession(host, gate);
        var reads = 0;
        session.ReadHeldScripts = key =>
        {
            reads++;
            return key == Bench.Discriminator ? new ReferenceScriptSource(Bench, Metadata, false) : null;
        };

        session.HoldReference(Bench.Discriminator);
        session.AttachHeldReferences();
        session.HoldReference(Bench.Discriminator);
        session.AttachHeldReferences();
        Assert.True(session.AttachReference("CellA", Bench, Metadata).Ready);
        session.DetachCell("CellA");
        session.SendToReferenceAndAliases("OnWorkshopObjectPlaced", Bench, [PapyrusValue.None]);

        Assert.Equal(1, reads);
        Assert.Equal(new[] { "init", "placed" }, seen);
        Assert.Equal(0, session.Cells.ParkedInstances);
    }

    [Fact]
    public void APlacedScriptedActorResumesItsCallerOnceItsScriptsAreAttached()
    {
        var actor = PapyrusOwnerId.ForDynamicReference("000009:Test.esm", "Dynamic:00000001");
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"), (NativeWait.Key, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form", "Event OnWorkshopObjectPlaced(ObjectReference akReference)\nEndEvent"),
            TestHosts.Stub("Probe", null, "Function Ping(string asWhat) global native\nForm Function Place() global native"),
            new ScriptSpec("SettlerScript",
                "Scriptname SettlerScript extends ObjectReference\n" +
                "Function Poke()\n  Probe.Ping(\"poked\")\nEndFunction\n"),
            new ScriptSpec("BenchScript",
                "Scriptname BenchScript extends ObjectReference\n" +
                "Event OnWorkshopObjectPlaced(ObjectReference akReference)\n" +
                "  Form placed = Probe.Place()\n  (placed as SettlerScript).Poke()\nEndEvent\n")));
        var seen = new List<string>();
        var session = new GameSession(host, gate);
        session.ReadHeldScripts = key => key == actor.Discriminator
            ? new ReferenceScriptSource(actor, "[{\"name\":\"SettlerScript\",\"properties\":[]}]", false)
            : null;
        host.RegisterNative(new NativeId("Probe", "Ping"), args =>
        {
            seen.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Place"), _ => throw new NativeWait(session.HoldPlacedReference(actor.Discriminator)!.Value));
        Assert.True(session.AttachReference("CellA", Bench, Metadata).Ready);

        session.SendToReferenceAndAliases("OnWorkshopObjectPlaced", Bench, [PapyrusValue.None]);
        session.AttachHeldReferences();
        session.Host.RunStep(1000);

        Assert.Equal(new[] { "poked" }, seen);
    }

    [Fact]
    public void ARemoteListenerHearsAClearedLocationOnTheNextStep()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Location", "Form", "Event OnLocationCleared()\nEndEvent"),
            TestHosts.Stub("Probe", null, "Function Ping(string asWhat) global native"),
            new ScriptSpec("WatcherScript",
                "Scriptname WatcherScript extends ObjectReference\n" +
                "Event Location.OnLocationCleared(Location akSender)\n  Probe.Ping(\"cleared\")\nEndEvent\n")));
        var seen = new List<string>();
        host.RegisterNative(new NativeId("Probe", "Ping"), args =>
        {
            seen.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });
        var session = new GameSession(host, gate);
        var registrations = new EventRegistrations();
        session.RemoteEventRegistrations = registrations;
        Assert.True(session.AttachReference("CellA", Bench, "[{\"name\":\"WatcherScript\",\"properties\":[]}]").Ready);
        registrations.Add(Assert.Single(((RadicleScriptHost)session.Host).Instances), "RemoteEvent", "form:00000A:Test.esm#|OnLocationCleared");

        session.AnnounceRemote("OnLocationCleared", PapyrusOwnerId.ForForm("00000A:Test.esm"));
        Assert.Empty(seen);
        session.AttachHeldReferences();
        session.AttachHeldReferences();

        Assert.Equal(new[] { "cleared" }, seen);
    }
}
