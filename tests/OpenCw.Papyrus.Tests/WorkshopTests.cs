namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Radicle.Interop;
using Xunit;

public sealed class WorkshopAdoptionPortTests : HostFixture
{
    private const string Bench = "000D01:Ws.esm";
    private const string Crate = "000D02:Ws.esm";
    private const string Ghost = "000D03:Ws.esm";
    private const string Shelf = "000D04:Ws.esm";
    private const string Stash = "000D09:Ws.esm";
    private const string NoStash = "000D0A:Ws.esm";
    private const string Steel = "000E01:Ws.esm";
    private const string Wood = "000E02:Ws.esm";
    private const string Junk = "000F01:Ws.esm";
    private const string Gear = "000F02:Ws.esm";
    private const string Soup = "000F03:Ws.esm";
    private const string Broken = "000F05:Ws.esm";
    private const string Settler = "000A01:Ws.esm";

    private static readonly string[] Refs = { Bench, Crate, Ghost, Shelf };
    private static readonly string[] Forms = { Steel, Wood, Junk, Gear, Soup, Broken };
    private static readonly Dictionary<string, Dictionary<string, int>> Yields = new()
    {
        [Junk] = new() { [Steel] = 3, [Wood] = 2 },
        [Gear] = new() { [Steel] = 1 },
    };

    private sealed class Benches : IWorkshopNativeHost
    {
        public int Calls { get; private set; }

        public string? WorkshopKey(string refKey)
        {
            Calls++;
            return refKey == Bench ? Stash : refKey == Ghost ? NoStash : null;
        }

        public IReadOnlyDictionary<string, int>? ComponentYield(string itemKey)
        {
            Calls++;
            if (itemKey == Broken) throw new InvalidOperationException("the components of " + Broken + " cannot be read");
            return Yields.GetValueOrDefault(itemKey);
        }

        public IReadOnlyList<string> ObjectsOwnedBy(string workshopKey, string actorKey)
        {
            Calls++;
            return new[] { Crate };
        }
    }

    private sealed class Side
    {
        public Side()
        {
            Inventory = new LiveInventoryService(Held, new ActorEquipment(), new ObjectModStack(_ => null, _ => false, (_, _) => false), Events,
                _ => null, _ => null, _ => null, (_, _) => { }) { Workshop = Hosted };
        }

        public Benches Hosted { get; } = new();
        public HeldItems Held { get; } = new HeldItems().With(Bench).With(Stash, (Junk, 2), (Soup, 4)).With(Crate, (Gear, 3)).With(Shelf, (Broken, 1));
        public ReferenceItemEvents Events { get; } = new(new EventRegistrations());
        public LiveInventoryService Inventory { get; }

        public string[] EventNames => Events.Queued.Select(queued => queued.Name).ToArray();
        public string[] Stock => Held.Stock.OrderBy(holder => holder.Key, StringComparer.Ordinal)
            .Select(holder => holder.Key + "=" + string.Join(",", holder.Value.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => item.Key + "x" + item.Value)))
            .ToArray();
    }

    private sealed record Run(long[] Reported, bool Completed, string? Failure, Side Ran, Side Idle, int Adopted);

    private Run Play(bool adopt, string body, bool enableBeforeBind = false)
    {
        var reported = new List<long>();
        var gate = TestHosts.Gate((WorkshopNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Component", "Form"),
            TestHosts.Stub("MiscObject", "Form", "int Function GetObjectComponentCount(Component akComponent) native"),
            TestHosts.Stub("ObjectReference", "Form",
                "Function StoreInWorkshop(Form akBaseItem, int aiCount = 1) native",
                "ObjectReference[] Function GetWorkshopOwnedObjects(Actor akActor) native",
                "int Function GetComponentCount(Form akItem = None) native"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Ref(int i) global native",
                "ObjectReference Function Alias() global native",
                "Form Function F(int i) global native",
                "Component Function Part(int i) global native",
                "MiscObject Function Misc(int i) global native",
                "Actor Function Who() global native",
                "Function Report(int value) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n" + body + "\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Ref"), arguments => PapyrusValue.FromObject(new EngineObjectReference(Refs[arguments[0].Integer]) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Alias"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForQuestAlias("000123:Base.esm", 1)) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "F"), arguments => PapyrusValue.FromObject(new EngineObjectReference(Forms[arguments[0].Integer])));
        host.RegisterNative(new NativeId("Probe", "Part"), arguments => PapyrusValue.FromObject(new EngineObjectReference(Forms[arguments[0].Integer]) { ScriptType = "Component" }));
        host.RegisterNative(new NativeId("Probe", "Misc"), arguments => PapyrusValue.FromObject(new EngineObjectReference(Forms[arguments[0].Integer]) { ScriptType = "MiscObject" }));
        host.RegisterNative(new NativeId("Probe", "Who"), _ => PapyrusValue.FromObject(new EngineObjectReference(Settler) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Report"), arguments => { reported.Add(arguments[0].Integer); return PapyrusValue.None; });

        var legacy = new Side();
        var service = new Side();
        var services = new EngineServicesContainer(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), service.Inventory,
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());

        var adopted = enableBeforeBind ? WorkshopServiceAdoption.Enable(host, services) : 0;
        var report = new WorkshopNativeAdapters(host, gate, legacy.Hosted, legacy.Inventory).Bind();
        Assert.All(report.Natives, outcome => Assert.Equal(AdapterState.Bound, outcome.State));
        if (adopt) adopted = WorkshopServiceAdoption.Enable(host, services);

        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        return adopt
            ? new Run(reported.ToArray(), result.Completed, host.LastNativeFailure, service, legacy, adopted)
            : new Run(reported.ToArray(), result.Completed, host.LastNativeFailure, legacy, service, adopted);
    }

    private (Run Generated, Run Legacy) Both(string body)
    {
        var generated = Play(true, body);
        var legacy = Play(false, body);
        Assert.Equal(4, generated.Adopted);
        Assert.Equal(0, legacy.Adopted);
        Assert.Equal(legacy.Completed, generated.Completed);
        Assert.Equal(legacy.Failure, generated.Failure);
        Assert.Equal(legacy.Reported, generated.Reported);
        Assert.Equal(legacy.Ran.Stock, generated.Ran.Stock);
        Assert.Equal(legacy.Ran.EventNames, generated.Ran.EventNames);
        Assert.Equal(legacy.Ran.Hosted.Calls, generated.Ran.Hosted.Calls);
        Assert.Equal(legacy.Idle.Stock, generated.Idle.Stock);
        Assert.Equal(0, generated.Idle.Hosted.Calls);
        Assert.Empty(generated.Idle.EventNames);
        return (generated, legacy);
    }

    [Fact]
    public void StoreInWorkshopAddsToTheStashTheWorkshopKeyNamesThroughTheInventoryService()
    {
        var (generated, _) = Both("  Probe.Ref(0).StoreInWorkshop(Probe.F(2), 2)\n  Probe.Ref(0).StoreInWorkshop(Probe.F(3))");

        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal(4, generated.Ran.Held.Stock[Stash][Junk]);
        Assert.Equal(1, generated.Ran.Held.Stock[Stash][Gear]);
        Assert.Empty(generated.Ran.Held.Stock[Bench]);
        Assert.Equal(new[] { ReferenceItemEvents.Added, ReferenceItemEvents.Added }, generated.Ran.EventNames);
        Assert.Equal(2, generated.Idle.Held.Stock[Stash][Junk]);
    }

    [Theory]
    [InlineData("  Probe.Ref(1).StoreInWorkshop(Probe.F(2), 1)", "is not a workshop")]
    [InlineData("  Probe.Ref(0).StoreInWorkshop(Probe.F(2), 0)", "count 0 is outside")]
    [InlineData("  Probe.Ref(0).StoreInWorkshop(Probe.F(2), -3)", "count -3 is outside")]
    [InlineData("  Probe.Ref(2).StoreInWorkshop(Probe.F(2), 1)", "could not store")]
    [InlineData("  Probe.Ref(0).StoreInWorkshop(None, 1)", "takes an item form")]
    [InlineData("  Probe.Ref(1).StoreInWorkshop(Probe.F(2), 0)", "is not a workshop")]
    public void StoreInWorkshopStopsTheScriptWithTheLegacyTextThroughTheInventoryService(string body, string reason)
    {
        var (generated, legacy) = Both(body);

        Assert.False(generated.Completed);
        Assert.Contains(reason, generated.Failure);
        Assert.Equal(new Side().Stock, generated.Ran.Stock);
        Assert.Equal(new Side().Stock, legacy.Ran.Stock);
        Assert.Empty(generated.Ran.EventNames);
    }

    [Fact]
    public void GetComponentCountReadsTheStashOfAWorkshopAndTheHolderOtherwiseThroughTheInventoryService()
    {
        var (generated, _) = Both(
            "  Probe.Report(Probe.Ref(0).GetComponentCount(Probe.F(0)))\n" +
            "  Probe.Report(Probe.Ref(0).GetComponentCount(Probe.F(1)))\n" +
            "  Probe.Report(Probe.Ref(0).GetComponentCount())\n" +
            "  Probe.Report(Probe.Ref(0).GetComponentCount(None))\n" +
            "  Probe.Report(Probe.Ref(1).GetComponentCount(Probe.F(0)))\n" +
            "  Probe.Report(Probe.Ref(1).GetComponentCount(Probe.F(1)))\n" +
            "  Probe.Report(Probe.Ref(2).GetComponentCount())");

        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal(new long[] { 6, 4, 10, 10, 3, 0, 0 }, generated.Reported);
        Assert.True(generated.Ran.Hosted.Calls > 0);
    }

    [Fact]
    public void GetComponentCountStopsTheScriptWhenAComponentListCannotBeReadThroughTheInventoryService()
    {
        var (generated, _) = Both("  Probe.Report(Probe.Ref(3).GetComponentCount(Probe.F(0)))");

        Assert.False(generated.Completed);
        Assert.Contains("components of " + Broken + " cannot be read", generated.Failure);
        Assert.Empty(generated.Reported);
    }

    [Fact]
    public void GetObjectComponentCountReadsOneFormComponentListThroughTheInventoryService()
    {
        var (generated, _) = Both(
            "  Probe.Report(Probe.Misc(2).GetObjectComponentCount(Probe.Part(0)))\n" +
            "  Probe.Report(Probe.Misc(2).GetObjectComponentCount(Probe.Part(1)))\n" +
            "  Probe.Report(Probe.Misc(3).GetObjectComponentCount(Probe.Part(1)))\n" +
            "  Probe.Report(Probe.Misc(4).GetObjectComponentCount(Probe.Part(0)))");

        Assert.True(generated.Completed, generated.Failure);
        Assert.Equal(new long[] { 3, 2, 0, 0 }, generated.Reported);
        Assert.Equal(4, generated.Ran.Hosted.Calls);
    }

    [Theory]
    [InlineData("  Probe.Report(Probe.Misc(2).GetObjectComponentCount(None))", "takes one component form")]
    [InlineData("  Probe.Report(Probe.Misc(5).GetObjectComponentCount(Probe.Part(0)))", "cannot be read")]
    public void GetObjectComponentCountStopsTheScriptWithTheLegacyTextThroughTheInventoryService(string body, string reason)
    {
        var (generated, _) = Both(body);

        Assert.False(generated.Completed);
        Assert.Contains(reason, generated.Failure);
        Assert.Empty(generated.Reported);
    }

    [Theory]
    [InlineData("  Probe.Alias().StoreInWorkshop(Probe.F(2), 1)")]
    [InlineData("  Probe.Ref(0).StoreInWorkshop(Probe.Alias(), 1)")]
    [InlineData("  Probe.Report(Probe.Alias().GetComponentCount())")]
    public void AQuestAliasReceiverStaysOnTheLegacyBodyOnceAdopted(string body)
    {
        var adopted = Play(true, body);
        var legacy = Play(false, body);

        Assert.Equal(4, adopted.Adopted);
        Assert.False(adopted.Completed);
        Assert.Contains("has no reference key", adopted.Failure);
        Assert.Equal(legacy.Failure, adopted.Failure);
        Assert.Equal(0, adopted.Idle.Hosted.Calls);
        Assert.Equal(legacy.Ran.Hosted.Calls, adopted.Ran.Hosted.Calls);
        foreach (var side in new[] { adopted.Ran, adopted.Idle })
        {
            Assert.Equal(new Side().Stock, side.Stock);
            Assert.Empty(side.EventNames);
        }
    }

    [Fact]
    public void GetWorkshopOwnedObjectsReadsTheAssignedRefsThroughTheInventoryServiceOnceAdopted()
    {
        var (ok, _) = Both("  ObjectReference[] owned = Probe.Ref(0).GetWorkshopOwnedObjects(Probe.Who())\n  Probe.Report(owned.Length)\n  Probe.Report(owned[0].GetComponentCount())");

        Assert.True(ok.Completed, ok.Failure);
        Assert.Equal(new long[] { 1, 3 }, ok.Reported);
        Assert.Equal(4, ok.Ran.Hosted.Calls);
        Assert.Equal(0, ok.Idle.Hosted.Calls);

        var (missing, _) = Both("  Probe.Report(Probe.Ref(1).GetWorkshopOwnedObjects(Probe.Who()).Length)");

        Assert.False(missing.Completed);
        Assert.Contains("not a workshop", missing.Failure);
        Assert.Equal(1, missing.Ran.Hosted.Calls);
        Assert.Equal(0, missing.Idle.Hosted.Calls);
    }

    [Fact]
    public void EnablingBeforeTheLegacyBinderAdoptsNothing()
    {
        var run = Play(false, "  Probe.Ref(0).StoreInWorkshop(Probe.F(2), 2)\n  Probe.Report(Probe.Ref(0).GetComponentCount())", enableBeforeBind: true);

        Assert.Equal(0, run.Adopted);
        Assert.True(run.Completed, run.Failure);
        Assert.Equal(new long[] { 20 }, run.Reported);
        Assert.Equal(4, run.Ran.Held.Stock[Stash][Junk]);
        Assert.Equal(0, run.Idle.Hosted.Calls);
        Assert.Equal(new Side().Stock, run.Idle.Stock);
    }

    [Fact]
    public void TheLiveInventoryServiceRefusesWorkshopLookupsWithoutAnAttachedHost()
    {
        var bare = new Side().Inventory;
        bare.Workshop = null;

        Assert.ThrowsAny<Exception>(() => bare.WorkshopKeyOf(Bench));
        Assert.ThrowsAny<Exception>(() => bare.ComponentYieldOf(Junk));
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Tests;
using Radicle.Interop;
using Xunit;

public sealed class WorkshopNativeGapTests : HostFixture
{
    private const string Player = "000014:Fallout4.esm";
    private const string Bench = "000D01:Ws.esm";
    private const string Crate = "000D02:Ws.esm";
    private const string Steel = "000E01:Ws.esm";
    private const string Wood = "000E02:Ws.esm";
    private const string Junk = "000F01:Ws.esm";
    private const string Gear = "000F02:Ws.esm";
    private const string Soup = "000F03:Ws.esm";
    private const string Empty = "000F04:Ws.esm";
    private const string Broken = "000F05:Ws.esm";
    private const string Settler = "000A01:Ws.esm";
    private const string Rival = "000A02:Ws.esm";
    private const string Bed = "000B01:Ws.esm";
    private const string Terminal = "000B02:Ws.esm";
    private const string Plain = "000B03:Ws.esm";
    private const string Elsewhere = "000B04:Ws.esm";

    private static readonly string[] Forms = [Steel, Wood, Junk, Gear, Soup, Empty, Broken];

    private sealed class ScrapRecords : IRecordReader
    {
        private readonly Dictionary<string, (string Signature, (string Part, int Count)[] Parts)> _records = new(StringComparer.OrdinalIgnoreCase);

        public ScrapRecords With(string id, string signature, params (string Part, int Count)[] parts)
        {
            _records[id] = (signature, parts);
            return this;
        }

        public long FailureCount => 0;
        public string? Signature(string id) => _records.TryGetValue(id, out var record) ? record.Signature : null;
        public string? EditorId(string id) => null;
        public string? Name(string id) => null;
        public string? Scalar(string id, string path) => null;
        public string? Text(string id, string path) => null;
        public string? Description(string id) => null;

        public IReadOnlyList<string>? List(string id, string path)
        {
            if (!_records.TryGetValue(id, out var record)) return null;
            if (id == Broken) return path == ScrapYield.ObjectPath ? [Steel] : [];
            return path == ScrapYield.ObjectPath ? record.Parts.Select(part => part.Part).ToArray()
                : path == ScrapYield.CountPath ? record.Parts.Select(part => part.Count.ToString()).ToArray() : null;
        }

        public string? ResolveFormId(string id, uint rawFormId) => null;
        public IReadOnlyList<string> FormLinks(string id, string subrecord) => [];
        public IReadOnlyList<OpenCommonwealth.Services.Ui.Records.RecordSpellEffect>? SpellEffects(string id) => null;
        public IReadOnlyList<RecordCondition>? RecipeConditions(string id) => null;
        public IReadOnlyList<RecordCondition>? Conditions(string id) => null;
        public int? ConditionCount(string id) => null;
        public LockData? Lock(string id) => null;
        public IReadOnlyList<string> Winners(string signature) => [];
        public string? FindEditorId(string editorId, string? signature = null) => null;
        public int? BenchTypeOf(string id) => null;
        public bool IsPowerArmorFrame(string id) => false;
        public IReadOnlyList<string> KeywordsOf(string id) => [];
        public IReadOnlyList<AliasDisplay> AliasDisplays(string questId) => [];
        public IReadOnlyList<string> AliasPackages(string questId, int aliasId) => [];
        public IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId) => [];
        public RadioReceiverFacts? RadioReceiver(string transmitterId) => null;
        public IReadOnlyList<RadioBroadcastFacts>? RadioBroadcasts(string questId) => null;
        public IReadOnlyList<MagicEffectRow>? MagicEffectRows(string id) => null;
        public string? ReferenceDisplayName(string id) => Name(id) is { Length: > 0 } name ? name : null;
        public IReadOnlyList<string> BaseScriptNames(string id) => [];
        public IReadOnlyList<OmodPropertyEntry>? OmodProperties(string id) => null;
    }

    internal sealed class BenchHost(IRecordReader records, SettlerAssignments assignments, string[] inArea, params string[] workshops) : IWorkshopNativeHost
    {
        public IReadOnlyList<string> ObjectsOwnedBy(string workshopKey, string actorKey) =>
            assignments.OwnedBy(inArea.Select(id => new WorkObject(id, id, true, false)), owner => owner == actorKey);

        public string? WorkshopKey(string refKey) => workshops.FirstOrDefault(key => string.Equals(key, refKey, StringComparison.OrdinalIgnoreCase));
        public IReadOnlyDictionary<string, int>? ComponentYield(string itemKey) => ScrapYield.PerComponent(records, itemKey);
    }

    private sealed class World
    {
        public ScrapRecords Records { get; } = new ScrapRecords()
            .With(Steel, "CMPO").With(Wood, "CMPO")
            .With(Junk, "MISC", (Steel, 3), (Wood, 2)).With(Gear, "MISC", (Steel, 1))
            .With(Soup, "ALCH").With(Empty, "MISC").With(Broken, "MISC");
        public ContainerLedger Ledger { get; } = new();
        public SettlerAssignments Assignments { get; } = new();
        public PlayerItems Hands { get; } = new();
        public IInventoryService Inventory { get; }
        public ComponentPool Pool => new(Records, Hands, [Ledger.Find(Bench)!]);

        public World()
        {
            Ledger.Freeze(Bench, Array.Empty<InventoryStack>());
            Ledger.Freeze(Crate, Array.Empty<InventoryStack>());
            var access = new LedgerInventoryAccess(Ledger, Hands, key => key == Player, _ => Array.Empty<InventoryStack>());
            var stack = new ObjectModStack(_ => null, _ => false, (_, _) => false);
            Inventory = new LiveInventoryService(access, new ActorEquipment(), stack, new ReferenceItemEvents(new EventRegistrations()),
                _ => null, _ => null, _ => null, (_, _) => { });
        }
    }

    private RadicleScriptHost Play(World world, string body, List<long> reported)
    {
        var gate = TestHosts.Gate((WorkshopNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Component", "Form"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("MiscObject", "Form", "int Function GetObjectComponentCount(Component akComponent) native"),
            TestHosts.Stub("ObjectReference", "Form",
                "Function StoreInWorkshop(Form akBaseItem, int aiCount = 1) native",
                "ObjectReference[] Function GetWorkshopOwnedObjects(Actor akActor) native",
                "int Function GetComponentCount(Form akItem = None) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Ref(int i) global native",
                "Form Function F(int i) global native",
                "Component Function Part(int i) global native",
                "Actor Function Who(int i) global native",
                "MiscObject Function Misc(int i) global native",
                "Function Report(int value) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n" + body + "\nEndFunction\n")));
        var refs = new[] { Bench, Crate, Player };
        host.RegisterNative(new NativeId("Probe", "Ref"), arguments => PapyrusValue.FromObject(new EngineObjectReference(refs[arguments[0].Integer]) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "F"), arguments => PapyrusValue.FromObject(new EngineObjectReference(Forms[arguments[0].Integer])));
        host.RegisterNative(new NativeId("Probe", "Part"), arguments => PapyrusValue.FromObject(new EngineObjectReference(Forms[arguments[0].Integer]) { ScriptType = "Component" }));
        var actors = new[] { Settler, Rival };
        host.RegisterNative(new NativeId("Probe", "Who"), arguments => PapyrusValue.FromObject(new EngineObjectReference(actors[arguments[0].Integer]) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Misc"), arguments => PapyrusValue.FromObject(new EngineObjectReference(Forms[arguments[0].Integer]) { ScriptType = "MiscObject" }));
        host.RegisterNative(new NativeId("Probe", "Report"), arguments => { reported.Add(arguments[0].Integer); return PapyrusValue.None; });
        var report = new WorkshopNativeAdapters(host, gate, new BenchHost(world.Records, world.Assignments, [Bed, Terminal, Plain], Bench), world.Inventory).Bind();
        Assert.All(report.Natives, outcome => Assert.Equal(AdapterState.Bound, outcome.State));
        return host;
    }

    private static bool Run(RadicleScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run").Completed;
    }

    private static string Refusal(RadicleScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        Assert.False(result.Completed);
        return TestHosts.Describe(host, result);
    }

    private const int SteelPart = 0, WoodPart = 1, JunkForm = 2, GearForm = 3, SoupForm = 4, EmptyForm = 5, BrokenForm = 6;
    private const int BenchRef = 0, CrateRef = 1, PlayerRef = 2;

    [Fact]
    public void StoreInWorkshopFillsTheStashTheBuildMenuSpendsFrom()
    {
        var world = new World();
        Assert.Equal(0, world.Pool.CountOf(Steel));
        var host = Play(world, "  ObjectReference ws = Probe.Ref(0)\n  ws.StoreInWorkshop(Probe.F(2), 2)\n  ws.StoreInWorkshop(Probe.F(3))", []);

        Assert.True(Run(host));

        Assert.Equal(2, world.Ledger.Find(Bench)!.CountOf(Junk));
        Assert.Equal(1, world.Ledger.Find(Bench)!.CountOf(Gear));
        Assert.Equal(0, world.Hands.CountOf(Junk));
        Assert.Equal(7, world.Pool.CountOf(Steel));
        Assert.Equal(4, world.Pool.CountOf(Wood));
    }

    [Theory]
    [InlineData(CrateRef, 1, "is not a workshop")]
    [InlineData(BenchRef, 0, "count 0 is outside")]
    [InlineData(BenchRef, -3, "count -3 is outside")]
    public void StoreInWorkshopRefusesWhatIsNotAWorkshopOrACount(int receiver, int count, string reason)
    {
        var world = new World();
        var host = Play(world, $"  Probe.Ref({receiver}).StoreInWorkshop(Probe.F(2), {count})", []);

        Assert.Contains(reason, Refusal(host));

        Assert.Equal(0, world.Ledger.Find(Bench)!.CountOf(Junk));
        Assert.Equal(0, world.Ledger.Find(Crate)!.CountOf(Junk));
    }

    [Fact]
    public void GetComponentCountAddsTheComponentsOfEveryHeldItemAndAgreesWithTheBuildMenuPool()
    {
        var world = new World();
        world.Hands.Add(Junk, 2);
        world.Hands.Add(Gear, 1);
        world.Hands.Add(Soup, 5);
        world.Hands.Add(Empty, 4);
        var reported = new List<long>();
        var host = Play(world,
            "  ObjectReference me = Probe.Ref(2)\n" +
            "  Probe.Report(me.GetComponentCount(Probe.F(0)))\n" +
            "  Probe.Report(me.GetComponentCount(Probe.F(1)))\n" +
            "  Probe.Report(me.GetComponentCount())\n" +
            "  Probe.Report(me.GetComponentCount(None))\n" +
            "  Probe.Report(Probe.Ref(0).GetComponentCount())", reported);

        Assert.True(Run(host));

        Assert.Equal([7L, 4L, 11L, 11L, 0L], reported);
        Assert.Equal(7, world.Pool.CountOf(Steel));
        Assert.Equal(4, world.Pool.CountOf(Wood));
    }

    [Fact]
    public void GetComponentCountReadsAWorkshopStashThroughTheSameInventory()
    {
        var world = new World();
        world.Ledger.Find(Bench)!.Add(Junk, 3);
        var reported = new List<long>();
        var host = Play(world, "  Probe.Report(Probe.Ref(0).GetComponentCount(Probe.F(0)))\n  Probe.Report(Probe.Ref(1).GetComponentCount(Probe.F(0)))", reported);

        Assert.True(Run(host));

        Assert.Equal([9L, 0L], reported);
    }

    [Fact]
    public void GetComponentCountStopsTheScriptWhenAHeldItemComponentListCannotBeRead()
    {
        var world = new World();
        world.Hands.Add(Broken, 1);
        var host = Play(world, "  Probe.Report(Probe.Ref(2).GetComponentCount(Probe.F(0)))", []);

        Assert.Contains("components of " + Broken + " cannot be read", Refusal(host));
    }

    [Fact]
    public void GetObjectComponentCountAnswersTheRecordComponentCountOfTheForm()
    {
        var reported = new List<long>();
        var host = Play(new World(),
            "  Probe.Report(Probe.Misc(2).GetObjectComponentCount(Probe.Part(0)))\n" +
            "  Probe.Report(Probe.Misc(2).GetObjectComponentCount(Probe.Part(1)))\n" +
            "  Probe.Report(Probe.Misc(3).GetObjectComponentCount(Probe.Part(1)))\n" +
            "  Probe.Report(Probe.Misc(5).GetObjectComponentCount(Probe.Part(0)))\n" +
            "  Probe.Report(Probe.Misc(4).GetObjectComponentCount(Probe.Part(0)))", reported);

        Assert.True(Run(host));

        Assert.Equal([3L, 2L, 0L, 0L, 0L], reported);
    }

    [Fact]
    public void GetObjectComponentCountStopsTheScriptForAnUnreadableComponentList()
    {
        var host = Play(new World(), "  Probe.Report(Probe.Misc(6).GetObjectComponentCount(Probe.Part(0)))", []);

        Assert.Contains("components of " + Broken + " cannot be read", Refusal(host));
    }

    [Fact]
    public void GetWorkshopOwnedObjectsAnswersTheObjectsTheSettlerIsAssignedToAndTheyWorkAsReferences()
    {
        var world = new World();
        world.Assignments.Assign(Settler, Bed, bed: true);
        world.Assignments.Assign(Settler, Elsewhere, bed: false);
        world.Assignments.Assign(Rival, Plain, bed: false);
        world.Ledger.Freeze(Bed, [new InventoryStack(Junk, 1)]);
        var reported = new List<long>();
        var host = Play(world,
            "  ObjectReference[] mine = Probe.Ref(0).GetWorkshopOwnedObjects(Probe.Who(0))\n" +
            "  Probe.Report(mine.Length)\n" +
            "  Probe.Report(Probe.Ref(0).GetWorkshopOwnedObjects(Probe.Who(1)).Length)\n" +
            "  Probe.Report(mine[0].GetComponentCount())", reported);

        Assert.True(Run(host));

        Assert.Equal([1L, 1L, 5L], reported);
    }

    [Fact]
    public void GetWorkshopOwnedObjectsRefusesAReceiverThatIsNotAWorkshop()
    {
        var host = Play(new World(), "  Probe.Report(Probe.Ref(1).GetWorkshopOwnedObjects(Probe.Who(0)).Length)", []);

        Assert.Contains("is not a workshop", Refusal(host));
    }
}
}
