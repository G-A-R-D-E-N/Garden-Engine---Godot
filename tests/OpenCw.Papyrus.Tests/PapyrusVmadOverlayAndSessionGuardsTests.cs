using System.Collections.Generic;
using OpenCommonwealth;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class PapyrusVmadOverlayAndSessionGuardsTests : HostFixture
{
    [Fact]
    public void StoreLiveState_QuestCleanupLedger_and_ActorRuntimeOverlay_guard_factions_ledger_and_keys()
    {
        var faction = new FormKey("Fallout4.esm", 0x10);
        var actor = new FormKey("Fallout4.esm", 0x14);
        var facts = new ActorFacts(actor, null, new Dictionary<FormKey, int> { [faction] = -1 }, null, null, null, null, null, null, null, null, null, null);
        var backing = new LiveStateStore();
        backing.PutActor("a1", facts);
        var store = new StoreLiveState(backing, _ => "a1");
        var subject = new LiveSubject(0, null, 0, 0);
        Assert.Equal(-1, store.FactionRank(subject, faction));
        Assert.Equal(false, store.InFaction(subject, faction));

        var ledger = new QuestCleanupLedger();
        ledger.RecordFailure("q1", "first");
        ledger.RecordFailure("q1", "second");
        Assert.True(ledger.TryGetFailure("q1", out var failed));
        Assert.Equal("second", failed);

        var overlay = new ActorRuntimeOverlay();
        Assert.True(overlay.AddSpell("000014:Fallout4.esm", "000100:Fallout4.esm"));
        Assert.True(overlay.HasSpell("00000014:fallout4.esm", "00000100:FALLOUT4.ESM"));
        overlay.SetDontMove("000014:Fallout4.esm", true);
        Assert.True(overlay.IsDontMove("00000014:Fallout4.esm"));
        overlay.SetRestrained("000014:Fallout4.esm", true);
        Assert.True(overlay.IsRestrained("00000014:Fallout4.esm"));
        overlay.SetAllowPcDialogue("000014:Fallout4.esm", false);
        Assert.False(overlay.AllowsPcDialogue("00000014:Fallout4.esm"));
        overlay.SetGhost("000014:Fallout4.esm", true);
        Assert.True(overlay.IsGhost("00000014:Fallout4.esm"));
        overlay.SetDoingFavor("000014:Fallout4.esm", true);
        Assert.True(overlay.IsDoingFavor("00000014:Fallout4.esm"));
        overlay.SetDoingFavor("00000014:Fallout4.esm", false);
        Assert.False(overlay.IsDoingFavor("000014:Fallout4.esm"));
    }

    [Fact]
    public void VmadValueBinder_binds_object_arrays_containing_concrete_aliases()
    {
        var owner = PapyrusOwnerId.ForForm("000010:Fallout4.esm");
        var shape = new VmadValueShape(
            "Targets",
            "Array",
            ElementType: "Object",
            Elements: new[]
            {
                new VmadValueShape("", "Object", HasAlias: true, Object: "000010:Fallout4.esm", Alias: 3),
                new VmadValueShape("", "Object", HasAlias: false, Object: "000014:Fallout4.esm"),
            });
        var result = VmadValueBinder.Bind(owner, new[] { shape });
        var prop = Assert.Single(result.Properties);
        Assert.Equal(BoundKind.Array, prop.Kind);
        Assert.Equal(2, prop.Value.Elements!.Count);
        Assert.Equal(PapyrusOwnerId.ForQuestAlias("000010:Fallout4.esm", 3).Key,
            Assert.IsType<EngineObjectReference>(prop.Value.Elements[0].Reference).Identity);
        Assert.Equal("000014:Fallout4.esm",
            Assert.IsType<EngineObjectReference>(prop.Value.Elements[1].Reference).Identity);
        var ownerQuest = new VmadValueShape("OwnerQuest", "Array", ElementType: "Object",
            Elements: new[] { new VmadValueShape("", "Object", HasAlias: true, Object: null, Alias: 3) });
        var scalar = new VmadValueShape("OwnerQuestScalar", "Object", HasAlias: true, Object: null, Alias: 3);
        var bound = VmadValueBinder.Bind(owner, new[] { ownerQuest, scalar }).Properties;
        Assert.Equal(PapyrusOwnerId.ForQuestAlias("000010:Fallout4.esm", 3).Key,
            Assert.IsType<EngineObjectReference>(Assert.Single(bound, p => p.Name == "OwnerQuest").Value.Elements![0].Reference).Identity);
        Assert.Equal(PapyrusOwnerId.ForQuestAlias("000010:Fallout4.esm", 3).Key,
            Assert.IsType<EngineObjectReference>(Assert.Single(bound, p => p.Name == "OwnerQuestScalar").Value.Reference).Identity);
        var blank = new VmadValueShape("Bad", "Array", ElementType: "Object",
            Elements: new[] { new VmadValueShape("", "Object", HasAlias: true, Object: " ", Alias: 3) });
        Assert.Equal(BoundKind.Unsupported, Assert.Single(VmadValueBinder.Bind(owner, new[] { blank }).Properties).Kind);
        var placed = PapyrusOwnerId.ForPlacedReference("000020:Fallout4.esm", "000021:Fallout4.esm");
        Assert.All(VmadValueBinder.Bind(placed, new[] { ownerQuest, scalar }).Properties,
            property => Assert.Equal(BoundKind.Unsupported, property.Kind));
    }

    [Fact]
    public void QuestStartup_binds_mixed_alias_and_object_arrays_through_the_alias_path()
    {
        var input = QuestStartupArrayTests.With(QuestStartupArrayTests.Array("Links", 11,
            QuestStartupArrayTests.Scalar(key: "000123:QuestProbe.esp", alias: 3),
            QuestStartupArrayTests.Scalar(key: "000124:QuestProbe.esp"),
            QuestStartupArrayTests.Scalar(alias: 1)));
        Assert.Null(QuestStartupBinding.Prepare(input, out var scripts));
        var elements = scripts["QuestScript"]["Links"].Elements!;
        Assert.Equal(3, elements.Count);
        Assert.Equal(PapyrusOwnerId.ForQuestAlias("000123:QuestProbe.esp", 3).Key, Assert.IsType<EngineObjectReference>(elements[0].Reference).Identity);
        Assert.Equal("000124:QuestProbe.esp", Assert.IsType<EngineObjectReference>(elements[1].Reference).Identity);
        Assert.Equal(PapyrusOwnerId.ForQuestAlias(input.Quest, 1).Key, Assert.IsType<EngineObjectReference>(elements[2].Reference).Identity);
    }

    [Fact]
    public void ScriptUpdateQueue_keeps_parked_entries_and_prunes_unhosted_ones()
    {
        var host = Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY")),
            TestHosts.Stub("Form", null),
            new ScriptSpec("TickProbe", "Scriptname TickProbe extends Form\nEvent OnUpdate()\nEndEvent\n")));
        var queue = new ScriptUpdateQueue();
        var parked = host.Attach("TickProbe", null, PapyrusOwnerId.ForForm("000001:Test.esm"));
        var gone = host.Attach("TickProbe", null, PapyrusOwnerId.ForForm("000002:Test.esm"));
        Assert.True(host.Initialize(parked).Completed, parked.Failure);
        Assert.True(queue.Register(parked, 1.0));
        Assert.True(queue.Register(gone, 1.0));
        parked.Detached = true;
        gone.Detached = true;
        host.Discard(gone);

        Assert.Equal(0, queue.Drain(host, 2.0));
        parked.Detached = false;
        gone.Detached = false;
        Assert.Same(parked, Assert.Single(queue.Pending));
        Assert.Equal(1, queue.Drain(host, 0.1));
        Assert.Empty(queue.Pending);
    }

    [Fact]
    public void SessionReferenceRegistry_and_ScriptUpdateQueue_guard_case_null_and_detached_capacity()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Location", "Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference"),
            new ScriptSpec("LocProbe", "Scriptname LocProbe extends Actor\nEvent OnLocationChange(Location a, Location b)\nEndEvent\n"),
            new ScriptSpec("TickProbe", "Scriptname TickProbe extends Form\nEvent OnUpdate()\nEndEvent\n")));
        var session = new GameSession(host, gate);
        var owner = PapyrusOwnerId.ForPlacedReference("000007:Test.esm", "000014:Test.esm");
        Assert.True(session.AttachReference("0000AA:Test.esm", owner, "[{\"name\":\"LocProbe\",\"properties\":[]}]").Ready);
        Assert.True(session.AttachReference("0000aa:Test.esm", owner, "[{\"name\":\"LocProbe\",\"properties\":[]}]").Ready);
        Assert.Equal(1, session.LocationChanged(owner, null!, "0000BB:Test.esm").Delivered);
        session.DetachCell("0000aa:Test.esm");
        Assert.Equal(0, session.LocationChanged(owner, null!, "0000BB:Test.esm").Delivered);
        session.ReattachCell("0000AA:Test.esm");
        Assert.Equal(1, session.LocationChanged(owner, null!, "0000BB:Test.esm").Delivered);
        var direct = PapyrusOwnerId.ForPlacedReference("000008:Test.esm", "000015:Test.esm");
        session.Cells.Bind("0000CC:Test.esm", direct.Key, "TickProbe", owner: direct);
        session.DetachCell("0000cc:Test.esm");
        Assert.Null(session.Cells.InstanceFor(direct.Key));
        session.ReattachCell("0000Cc:Test.esm");
        Assert.NotNull(session.Cells.InstanceFor(direct.Key));

        var queue = new ScriptUpdateQueue();
        ScriptInstance? first = null;
        ScriptInstance? parked = null;
        for (int i = 0; i < ScriptUpdateQueue.Capacity; i++)
        {
            var inst = host.Attach("TickProbe", null, PapyrusOwnerId.ForForm($"{i + 1:X6}:Test.esm"));
            if (i == 0) first = inst;
            else if (i == 1) parked = inst;
            Assert.True(queue.Register(inst, i == 1 ? 1.0 : 60.0));
        }
        Assert.True(host.Initialize(parked!).Completed, parked.Failure);
        parked.Detached = true;
        host.Discard(first!);
        Assert.Equal(0, queue.Drain(host, 2.0));
        Assert.True(queue.Register(host.Attach("TickProbe", null, PapyrusOwnerId.ForForm("00FFFF:Test.esm")), 60.0));
        parked.Detached = false;
        Assert.Equal(1, queue.Drain(host, 0.1));
    }

    [Fact]
    public void DetachCell_under_another_cell_spelling_parks_the_cell_reference_and_keeps_the_persistent_one()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Location", "Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference"),
            new ScriptSpec("LocProbe", "Scriptname LocProbe extends Actor\nEvent OnLocationChange(Location a, Location b)\nEndEvent\n")));
        var session = new GameSession(host, gate);
        const string scripts = "[{\"name\":\"LocProbe\",\"properties\":[]}]";
        var local = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", "000014:Fallout4.esm");
        var persistent = PapyrusOwnerId.ForPlacedReference("000008:Fallout4.esm", "000015:Fallout4.esm");
        Assert.True(session.AttachReference("0001A2:Fallout4.esm", local, scripts).Ready);
        Assert.True(session.AttachReference("0001A2:Fallout4.esm", persistent, scripts).Ready);
        Assert.True(session.PromoteToPersistent("000015:Fallout4.esm"));
        session.DetachCell("0001a2:FALLOUT4.ESM");
        Assert.Null(session.Cells.InstanceFor(local.Key));
        Assert.Equal(0, session.LocationChanged(local, null!, "0000BB:Fallout4.esm").Delivered);
        Assert.NotNull(session.Cells.InstanceFor(persistent.Key));
        Assert.Equal(1, session.LocationChanged(persistent, null!, "0000BB:Fallout4.esm").Delivered);
        session.ReattachCell("0001A2:Fallout4.esm");
        Assert.NotNull(session.Cells.InstanceFor(local.Key));
        Assert.Equal(1, session.LocationChanged(local, null!, "0000BB:Fallout4.esm").Delivered);
    }
}
