using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class PackageEventTests : HostFixture
{
    [Fact]
    public void AnActorScriptHearsItsPackagesEndChangeAndStart()
    {
        const string first = "000010:Test.esm";
        const string second = "000011:Test.esm";
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Package", "Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Event OnPackageStart(Package akNewPackage)\nEndEvent",
                "Event OnPackageChange(Package akOldPackage)\nEndEvent",
                "Event OnPackageEnd(Package akOldPackage)\nEndEvent"),
            TestHosts.Stub("Probe", null, "Function Ping(String asEvent, Package akPackage) global native"),
            new ScriptSpec("PackageListenerScript",
                "Scriptname PackageListenerScript extends Actor\n" +
                "Event OnPackageStart(Package akNewPackage)\n  Probe.Ping(\"start\", akNewPackage)\nEndEvent\n" +
                "Event OnPackageChange(Package akOldPackage)\n  Probe.Ping(\"change\", akOldPackage)\nEndEvent\n" +
                "Event OnPackageEnd(Package akOldPackage)\n  Probe.Ping(\"end\", akOldPackage)\nEndEvent\n")));
        var pings = new List<(string? Event, string? Package)>();
        host.RegisterNative(new NativeId("Probe", "Ping"), args =>
        {
            pings.Add((args[0].Text, (args[1].Reference as EngineObjectReference)?.Identity));
            return PapyrusValue.None;
        });
        var session = new GameSession(host, gate);
        var actor = PapyrusOwnerId.ForPlacedReference("000001:Test.esm", "000002:Test.esm");
        Assert.True(session.AttachReference("Town", actor, "[{\"name\":\"PackageListenerScript\",\"properties\":[]}]").Ready);

        session.PackageChanged(actor, null, first);
        session.PackageChanged(actor, first, second);
        session.PackageChanged(actor, "assigned-bed", "assigned-work");

        var one = PapyrusOwnerId.ForForm(first).Key;
        var two = PapyrusOwnerId.ForForm(second).Key;
        Assert.Equal(new (string?, string?)[] { ("start", one), ("end", one), ("change", one), ("start", two) }, pings);
    }
}
