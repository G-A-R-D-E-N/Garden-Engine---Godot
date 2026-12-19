using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class BuiltReferenceScriptsTests : HostFixture
{
    private const string Token = "Built:000001";
    private const string Scripts = "[{\"name\":\"GadgetScript\",\"properties\":[]}]";

    private static readonly PapyrusOwnerId Gadget = PapyrusOwnerId.ForDynamicReference("000001:Test.esm", Token);
    private static readonly PapyrusOwnerId Bench = PapyrusOwnerId.ForPlacedReference("000002:Test.esm", "000003:Test.esm");

    private readonly List<string?> _got = [];

    private (GameSession Session, BuiltReferenceScripts Built, List<string> Seen) Setup()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form",
                "Event OnWorkshopObjectPlaced(ObjectReference akReference)\nEndEvent\n" +
                "Event OnWorkshopObjectMoved(ObjectReference akReference)\nEndEvent\n" +
                "Event OnWorkshopObjectGrabbed(ObjectReference akReference)\nEndEvent\n" +
                "Event OnWorkshopObjectDestroyed(ObjectReference akReference)\nEndEvent\n" +
                "Event OnWorkshopMode(bool aStart)\nEndEvent\n" +
                "Event OnPowerOn(ObjectReference akPowerGenerator)\nEndEvent\n" +
                "Event OnPowerOff()\nEndEvent"),
            TestHosts.Stub("Probe", null, "Function Ping(string asWhat) global native\n" +
                "Function Got(ObjectReference akRef) global native\nFunction Boom() global native"),
            new ScriptSpec("BrokenScript", "Scriptname BrokenScript extends ObjectReference\nEvent OnInit()\n  Probe.Boom()\nEndEvent\n"),
            new ScriptSpec("GadgetScript",
                "Scriptname GadgetScript extends ObjectReference\n" +
                "Event OnWorkshopObjectPlaced(ObjectReference akReference)\n  Probe.Ping(\"placed\")\n  Probe.Got(akReference)\nEndEvent\n" +
                "Event OnWorkshopObjectMoved(ObjectReference akReference)\n  Probe.Ping(\"moved\")\nEndEvent\n" +
                "Event OnWorkshopObjectGrabbed(ObjectReference akReference)\n  Probe.Ping(\"grabbed\")\nEndEvent\n" +
                "Event OnWorkshopObjectDestroyed(ObjectReference akReference)\n  Probe.Ping(\"destroyed\")\nEndEvent\n" +
                "Event OnWorkshopMode(bool aStart)\n  Probe.Ping(\"mode\")\nEndEvent\n" +
                "Event OnPowerOn(ObjectReference akPowerGenerator)\n  Probe.Ping(\"on\")\nEndEvent\n" +
                "Event OnPowerOff()\n  Probe.Ping(\"off\")\nEndEvent\n"),
            new ScriptSpec("BenchScript",
                "Scriptname BenchScript extends ObjectReference\n" +
                "Event OnWorkshopObjectPlaced(ObjectReference akReference)\n  Probe.Ping(\"bench placed\")\n  Probe.Got(akReference)\nEndEvent\n" +
                "Event OnWorkshopObjectDestroyed(ObjectReference akReference)\n  Probe.Ping(\"bench destroyed\")\nEndEvent\n")));
        var seen = new List<string>();
        host.RegisterNative(new NativeId("Probe", "Ping"), args =>
        {
            seen.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Got"), args =>
        {
            _got.Add(args[0].Reference is EngineObjectReference reference ? reference.Owner?.Key : null);
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Boom"), _ => throw new InvalidOperationException("boom"));
        var session = new GameSession(host, gate);
        Assert.True(session.AttachReference("Town", Bench, "[{\"name\":\"BenchScript\",\"properties\":[]}]").Ready);
        return (session, new BuiltReferenceScripts(session), seen);
    }

    private static BuiltReference Built(string? scripts = Scripts) => new(Gadget, "000004:Test.esm", scripts, false, Bench);

    [Fact]
    public void ABuiltObjectRunsItsBaseScriptsThroughItsWorkshopLife()
    {
        var (_, built, seen) = Setup();

        Assert.Null(built.Load(Built()));
        built.Placed(Token);
        built.Powered(Token, true);
        built.Powered(Token, true);
        built.Powered(Token, false);
        built.Grabbed(Token);
        built.Moved(Token);
        built.WorkshopMode(Bench, true);
        built.Destroyed(Token);
        built.Powered(Token, true);
        built.Placed(Token);

        Assert.Equal(new[] { "placed", "bench placed", "on", "off", "grabbed", "moved", "mode", "destroyed", "bench destroyed" }, seen);
    }

    [Fact]
    public void AnObjectReadLateDuringWorkshopModeStillHearsIt()
    {
        var (_, built, seen) = Setup();
        built.WorkshopMode(Bench, true);

        built.Load(Built(), late: true);

        Assert.Equal(new[] { "mode" }, seen);
    }

    [Fact]
    public void ARestreamedObjectStaysSilentUntilItsPowerChanges()
    {
        var (_, built, seen) = Setup();

        built.Load(Built());
        built.Powered(Token, true);
        built.Unload(Token);
        built.Moved(Token);
        built.Powered(Token, false);
        built.Load(Built());
        built.Powered(Token, true);
        Assert.Empty(seen);

        built.Powered(Token, false);
        Assert.Equal(new[] { "off" }, seen);
    }

    [Fact]
    public void PlacingTellsTheObjectItsWorkshopAndTheWorkshopTheObject()
    {
        var (_, built, _) = Setup();

        built.Load(Built());
        built.Placed(Token);

        Assert.Equal(new[] { Bench.Key, Gadget.Key }, _got);
    }

    [Fact]
    public void AScrappedObjectLetsGoOfItsScripts()
    {
        var (session, built, _) = Setup();

        built.Load(Built());
        built.Destroyed(Token);

        Assert.True(session.AttachReference("000005:Test.esm", Gadget, Scripts).Ready);
    }

    [Fact]
    public void ALoadWithoutThePlacementLetsGoOfItsScripts()
    {
        var (session, built, _) = Setup();

        built.Load(Built());
        built.Reset(_ => false);

        Assert.True(session.AttachReference("000005:Test.esm", Gadget, Scripts).Ready);
    }

    [Fact]
    public void ALoadThatKeepsThePlacementKeepsItsScripts()
    {
        var (session, built, _) = Setup();

        built.Load(Built());
        built.Reset(_ => true);

        Assert.False(session.AttachReference("000005:Test.esm", Gadget, Scripts).Ready);
    }

    [Fact]
    public void AnObjectScrappedWhileItsCellIsAwayLeavesNothingParked()
    {
        var (session, built, _) = Setup();

        built.Load(Built());
        session.DetachCell("000004:Test.esm");
        Assert.Equal(1, session.Cells.ParkedInstances);
        built.Destroyed(Token);

        Assert.Equal(0, session.Cells.ParkedInstances);
    }

    [Fact]
    public void APlacementNowInAnotherCellTakesItsScriptsThere()
    {
        var (session, built, _) = Setup();

        built.Load(Built());
        built.Reset(_ => true);

        Assert.Null(built.Load(Built() with { Cell = "000005:Test.esm" }));
        Assert.True(session.AttachReference("000005:Test.esm", Gadget, Scripts).Ready);
    }

    [Fact]
    public void AScriptThatFailsToStartIsReported()
    {
        var (_, built, _) = Setup();

        Assert.NotNull(built.Load(Built("[{\"name\":\"BrokenScript\",\"properties\":[]}]")));
    }

    [Fact]
    public void AnObjectWithoutScriptsStillTellsItsWorkshop()
    {
        var (_, built, seen) = Setup();

        Assert.Null(built.Load(Built(null)));
        built.Placed(Token);

        Assert.Equal(new[] { "bench placed" }, seen);
    }
}
