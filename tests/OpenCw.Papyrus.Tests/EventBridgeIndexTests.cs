using System;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class EventBridgeIndexTests
{
    private static readonly ScriptSpec PingScript = new(
        "PingScript",
        "Scriptname PingScript extends ObjectReference\n" +
        "Int Property Hits Auto\n" +
        "Event OnActivate(ObjectReference akActionRef)\n  Hits = Hits + 1\nEndEvent\n");

    private static (IScriptHost Host, PapyrusEventBridge Bridge) CreateBridge()
    {
        var gate = TestHosts.DefaultGate();
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("ObjectReference", "Form"), PingScript);
        return (host, new PapyrusEventBridge(host, gate));
    }

    [Fact]
    public void TryFindReferenceIndexesPlacedAndDynamicOwnersWithUnregisterAndReregister()
    {
        var (host, bridge) = CreateBridge();
        var placed = PapyrusOwnerId.ForPlacedReference("000010:Test.esm", "000100:Test.esm");
        var dynamicOwner = PapyrusOwnerId.ForDynamicReference("000010:Test.esm", "000200:Test.esm");
        var formOwner = PapyrusOwnerId.ForForm("000300:Test.esm");
        var instA = host.Attach("PingScript", owner: placed);
        var instA2 = host.Attach("PingScript", owner: placed);
        var instB = host.Attach("PingScript", owner: dynamicOwner);
        var instForm = host.Attach("PingScript", owner: formOwner);

        bridge.Register(placed, instA);
        bridge.Register(placed, instA2);
        bridge.Register(dynamicOwner, instB);
        bridge.Register(formOwner, instForm);

        Assert.True(bridge.TryFindReference("000100:Test.esm", out var foundPlaced));
        Assert.Equal(placed, foundPlaced);
        Assert.True(bridge.TryFindReference("000200:Test.esm", out var foundDynamic));
        Assert.Equal(dynamicOwner, foundDynamic);
        Assert.False(bridge.TryFindReference("000300:Test.esm", out _));

        bridge.Unregister(placed, instA);
        Assert.True(bridge.TryFindReference("000100:Test.esm", out var stillFound));
        Assert.Equal(placed, stillFound);

        bridge.Unregister(placed, instA2);
        Assert.False(bridge.TryFindReference("000100:Test.esm", out _));

        var reInst = host.Attach("PingScript", owner: placed);
        bridge.Register(placed, reInst);
        Assert.True(bridge.TryFindReference("000100:Test.esm", out var refound));
        Assert.Equal(placed, refound);
    }

    [Fact]
    public void TryFindReferencePreservesRemainingOwnerWhenPlacedAndDynamicShareKey()
    {
        var (host, bridge) = CreateBridge();
        const string sharedKey = "000400:Test.esm";
        var placed = PapyrusOwnerId.ForPlacedReference("000010:Test.esm", sharedKey);
        var dynamicOwner = PapyrusOwnerId.ForDynamicReference("000010:Test.esm", sharedKey);
        var instPlaced = host.Attach("PingScript", owner: placed);
        var instDynamic = host.Attach("PingScript", owner: dynamicOwner);

        bridge.Register(placed, instPlaced);
        bridge.Register(dynamicOwner, instDynamic);

        Assert.True(bridge.TryFindReference(sharedKey, out var first));
        Assert.Equal(placed, first);

        bridge.Unregister(placed, instPlaced);
        Assert.True(bridge.TryFindReference(sharedKey, out var remaining));
        Assert.Equal(dynamicOwner, remaining);

        bridge.Unregister(dynamicOwner, instDynamic);
        Assert.False(bridge.TryFindReference(sharedKey, out _));
    }

    [Fact]
    public void SendTargetedAndBroadcastDeliverWithExactOutcomeCounts()
    {
        var (host, bridge) = CreateBridge();
        var ownerA = PapyrusOwnerId.ForPlacedReference("000010:Test.esm", "000501:Test.esm");
        var ownerB = PapyrusOwnerId.ForPlacedReference("000010:Test.esm", "000502:Test.esm");
        var missing = PapyrusOwnerId.ForPlacedReference("000010:Test.esm", "000503:Test.esm");
        var instA = host.Attach("PingScript", owner: ownerA);
        var instB = host.Attach("PingScript", owner: ownerB);
        Assert.True(host.Initialize(instA).Completed);
        Assert.True(host.Initialize(instB).Completed);

        bridge.Register(ownerA, instA);
        bridge.Register(ownerB, instB);
        bridge.Park(ownerB);

        var targeted = bridge.Send(new EngineEvent("OnActivate", new[] { PapyrusValue.None }, ownerA));
        Assert.Equal(1, targeted.Delivered);
        Assert.Equal(0, targeted.SkippedParked);
        Assert.Equal(0, targeted.UnknownOwner);

        var unknown = bridge.Send(new EngineEvent("OnActivate", new[] { PapyrusValue.None }, missing));
        Assert.Equal(0, unknown.Delivered);
        Assert.Equal(1, unknown.UnknownOwner);

        var broadcast = bridge.Send(new EngineEvent("OnActivate", new[] { PapyrusValue.None }));
        Assert.Equal(1, broadcast.Delivered);
        Assert.Equal(1, broadcast.SkippedParked);
        Assert.Equal(2, broadcast.Outcomes.Count);
        Assert.Equal(2, bridge.Delivered);
        Assert.Equal(1, bridge.SkippedParked);
        Assert.Equal(1, bridge.UnknownOwner);
    }

    private static List<string> MakeKeys(string prefix, int count)
    {
        var keys = new List<string>(count);
        for (int i = 0; i < count; i++)
            keys.Add($"{prefix}{i:X6}:Test.esm");
        return keys;
    }

    [Fact]
    public void ActivateParentBatchLoaderAsyncVisibleAfterFlushAndPerKeyIsolated()
    {
        var graph = new OpenCommonwealth.Services.Interaction.ActivateParentGraph();
        var loader = new OpenCommonwealth.Services.Interaction.ActivateParentBatchLoader(graph);
        var cellA = new object();
        var cellB = new object();
        var keysA = MakeKeys("A0", 40);
        var keysB = MakeKeys("B0", 40);
        using var unblockB = new System.Threading.ManualResetEventSlim(false);
        try
        {
            loader.Register(
                cellB,
                keysB,
                sessionId: 1,
                ks =>
                {
                    unblockB.Wait();
                    return [(ks[0], (byte)1, [("P000001:Test.esm", 0f)])];
                },
                () => 1,
                _ => { });

            loader.Register(
                cellA,
                keysA,
                sessionId: 1,
                ks => [(ks[0], (byte)1, [("P000002:Test.esm", 0f)])],
                () => 1,
                _ => { });

            loader.Flush(1, static _ => true, keysA[0]);
            Assert.True(graph.IsParentActivateOnly(keysA[0]));
            Assert.False(graph.IsParentActivateOnly(keysB[0]));

            unblockB.Set();
            loader.Flush(1, static _ => true, keysB[0]);
            Assert.True(graph.IsParentActivateOnly(keysB[0]));
        }
        finally
        {
            unblockB.Set();
        }
    }

    [Fact]
    public void ActivateParentBatchLoaderUnregisterBeforeDrainLeavesNothingRegistered()
    {
        var graph = new OpenCommonwealth.Services.Interaction.ActivateParentGraph();
        var loader = new OpenCommonwealth.Services.Interaction.ActivateParentBatchLoader(graph);
        var cell = new object();
        var keys = MakeKeys("C0", 40);
        using var gate = new System.Threading.ManualResetEventSlim(false);
        using var done = new System.Threading.ManualResetEventSlim(false);

        loader.Register(
            cell,
            keys,
            sessionId: 1,
            ks =>
            {
                gate.Wait(TimeSpan.FromSeconds(5));
                try { return [(ks[0], (byte)1, [("P000003:Test.esm", 0f)])]; }
                finally { done.Set(); }
            },
            () => 1,
            _ => { });

        Assert.True(loader.Unregister(cell));
        loader.Flush(1, static _ => true);
        gate.Set();
        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(System.Threading.SpinWait.SpinUntil(() => loader.HasPending, TimeSpan.FromSeconds(5)));
        loader.Drain(1, static _ => true);
        Assert.False(graph.IsParentActivateOnly(keys[0]));
    }

    [Fact]
    public void ActivateParentBatchLoaderDiscardsStaleSessionAndLogsErrorsWithoutThrow()
    {
        var graph = new OpenCommonwealth.Services.Interaction.ActivateParentGraph();
        var loader = new OpenCommonwealth.Services.Interaction.ActivateParentBatchLoader(graph);
        var cellStale = new object();
        var cellErr = new object();
        var keysStale = MakeKeys("D0", 40);
        var keysErr = MakeKeys("E0", 40);
        int session = 1;
        using var gate = new System.Threading.ManualResetEventSlim(false);
        Exception? logged = null;

        loader.Register(
            cellStale,
            keysStale,
            sessionId: 1,
            ks =>
            {
                gate.Wait(TimeSpan.FromSeconds(5));
                return [(ks[0], (byte)1, [("P000004:Test.esm", 0f)])];
            },
            () => session,
            _ => { });

        session = 2;
        gate.Set();
        loader.Flush(session, static _ => true);
        Assert.False(graph.IsParentActivateOnly(keysStale[0]));

        loader.Register(
            cellErr,
            keysErr,
            sessionId: session,
            _ => throw new InvalidOperationException("boom"),
            () => session,
            ex => logged = ex);

        loader.Flush(session, static _ => true);
        Assert.IsType<InvalidOperationException>(logged);
        Assert.False(graph.IsParentActivateOnly(keysErr[0]));
    }

    [Fact]
    public void EventRegistrationsOfReturnsEmptyWithoutMatchesAndFiltersDetached()
    {
        var regs = new OpenCommonwealth.Services.Papyrus.Natives.EventRegistrations();
        Assert.Empty(regs.Of("RemoteEvent"));

        var (host, _) = CreateBridge();
        var live = host.Attach("PingScript", owner: PapyrusOwnerId.ForForm("0001:Test.esm"));
        var gone = host.Attach("PingScript", owner: PapyrusOwnerId.ForForm("0002:Test.esm"));
        regs.Add(live, "RemoteEvent", "a");
        regs.Add(gone, "RemoteEvent", "b");
        gone.Detached = true;

        Assert.Empty(regs.Of("OtherKind"));
        var found = regs.Of("RemoteEvent");
        var single = Assert.Single(found);
        Assert.Same(live, single.Receiver);
        Assert.Equal("a", single.Filter);
    }

    [Fact]
    public void ActiveMagicEffectsAdvanceEmptyAndLazyExpiryPath()
    {
        var effects = new OpenCommonwealth.Services.Papyrus.Natives.ActiveMagicEffects();
        var notified = 0;
        effects.Changed += (_, _) => notified++;
        effects.Advance(1.0);
        Assert.Equal(0, notified);

        effects.Apply("0001:Test.esm", "0002:Test.esm", "0003:Test.esm", "Health", 5.0, 5.0);
        notified = 0;
        effects.Advance(2.0);
        Assert.Equal(0, notified);
        effects.Advance(3.5);
        Assert.Equal(1, notified);
    }
}
