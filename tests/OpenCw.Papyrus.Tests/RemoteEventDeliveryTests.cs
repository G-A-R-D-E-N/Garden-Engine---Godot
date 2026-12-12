using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class RemoteEventDeliveryTests : HostFixture
{
    [Fact]
    public void AnObjectEventReachesAScriptRegisteredForItOnThatObject()
    {
        const string playerRef = "000014:Fallout4.esm";
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form", "Event OnActivate(ObjectReference akActionRef)\nEndEvent"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Probe", null, "Function Ping(ObjectReference akSender, ObjectReference akOther) global native"),
            new ScriptSpec("ListenerScript",
                "Scriptname ListenerScript extends ObjectReference\n" +
                "Event ObjectReference.OnActivate(ObjectReference akSender, ObjectReference akActionRef)\n" +
                "  Probe.Ping(akSender, akActionRef)\n" +
                "EndEvent\n")));
        var pings = new List<(string? Sender, string? Other)>();
        host.RegisterNative(new NativeId("Probe", "Ping"), args =>
        {
            pings.Add(((args[0].Reference as EngineObjectReference)?.Identity, (args[1].Reference as EngineObjectReference)?.Identity));
            return PapyrusValue.None;
        });
        var registrations = new EventRegistrations();
        var session = new GameSession(host, gate) { RemoteEventRegistrations = registrations };
        var player = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", playerRef);
        var listener = PapyrusOwnerId.ForPlacedReference("000001:Test.esm", "000002:Test.esm");
        var other = PapyrusOwnerId.ForPlacedReference("000003:Test.esm", "000004:Test.esm");
        Assert.True(session.AttachReference("Town", listener, "[{\"name\":\"ListenerScript\",\"properties\":[]}]").Ready);
        var script = Assert.Single(host.Instances);

        session.Activate(player, other);
        registrations.Add(script, "RemoteEvent", player.Key + "|OnActivate");
        session.Activate(other, player);
        session.Activate(player, other);
        session.DetachCell("Town");
        session.Activate(player, other);

        Assert.Equal(new (string?, string?)[] { (player.Key, other.Key) }, pings);
    }
}
