using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class PlayerLocationEventTests : HostFixture
{
    [Fact]
    public void OnLocationChangeFiresOnlyWhenThePlayersLocationChanges()
    {
        const string playerRef = "000014:Fallout4.esm";
        const string town = "000A00:Test.esm";
        const string vault = "000B00:Test.esm";
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Location", "Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Probe", null, "Function Ping(Location akOld, Location akNew) global native"),
            new ScriptSpec("LocationProbeScript",
                "Scriptname LocationProbeScript extends Actor\n" +
                "Event OnLocationChange(Location akOldLoc, Location akNewLoc)\n" +
                "  Probe.Ping(akOldLoc, akNewLoc)\n" +
                "EndEvent\n")));
        var pings = new List<(string? Old, string? New)>();
        host.RegisterNative(new NativeId("Probe", "Ping"), args =>
        {
            pings.Add(((args[0].Reference as EngineObjectReference)?.Identity, (args[1].Reference as EngineObjectReference)?.Identity));
            return PapyrusValue.None;
        });
        var session = new GameSession(host, gate);
        var player = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", playerRef);
        Assert.True(session.AttachReference("Town", player, "[{\"name\":\"LocationProbeScript\",\"properties\":[]}]").Ready);
        var locations = new Dictionary<string, string> { ["house"] = town, ["yard"] = town, ["lift"] = vault, ["wild"] = "" };
        string? cell = null;
        var lookups = 0;
        var events = new PlayerLocationEvents(() => cell, key => { lookups++; return locations.GetValueOrDefault(key); });

        foreach (var quiet in new[] { null, "house", "yard", null, "yard" })
        {
            cell = quiet;
            Assert.Null(events.Deliver(session, player));
        }
        cell = "lift";
        Assert.Equal(1, events.Deliver(session, player)?.Delivered);
        cell = "wild";
        Assert.Equal(1, events.Deliver(session, player)?.Delivered);

        cell = "unreadable";
        var before = lookups;
        Assert.Null(events.Deliver(session, player));
        Assert.Null(events.Deliver(session, player));
        Assert.Equal(before + 1, lookups);

        locations["unreadable"] = vault;
        EventBatch? late = null;
        for (var i = 0; i < PlayerLocationEvents.RetryCalls && late is null; i++) late = events.Deliver(session, player);
        Assert.Equal(1, late?.Delivered);

        Assert.Equal(new (string?, string?)[]
        {
            (PapyrusOwnerId.ForForm(town).Key, PapyrusOwnerId.ForForm(vault).Key),
            (PapyrusOwnerId.ForForm(vault).Key, null),
            (null, PapyrusOwnerId.ForForm(vault).Key),
        }, pings);
    }
}
