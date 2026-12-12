using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using LevelReason = Radicle.Interop.Native.LevelReason;
using LockKind = Radicle.Interop.Native.LockKind;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;

namespace OpenCw.Ui.Tests
{

public sealed class RadicleInventoryDoorwayTests
{
    private const string Ref = "000100:T.esp";
    private const string Base = "000200:T.esp";
    private const string Item = "000300:T.esp";
    private const string OtherItem = "000301:T.esp";
    private const string Cell = "000400:T.esp";
    private const string Owner = "000500:T.esp";
    private const string List = "000600:T.esp";
    private const string Picked = "000700:T.esp";
    private const string Npc = "000800:T.esp";
    private const string Template = "000900:T.esp";
    private const string Outfit = "000A00:T.esp";
    private const string Faction = "000A01:T.esp";
    private const string ChestRef = "000A02:T.esp";
    private const string ChestBase = "000A03:T.esp";
    private const string Chest = "000A04:T.esp";
    private const string Keyword = "000A05:T.esp";

    private static FakeRecordReader ContainerWorld()
    {
        var reader = new FakeRecordReader();
        reader.Add(Ref, "REFR");
        reader.Add(Base, "CONT", "Footlocker", "Footlocker");
        reader.Add(Item, "MISC");
        reader.Add(OtherItem, "MISC");
        reader.Add(List, "LVLI");
        reader.Add(Picked, "MISC");
        return reader;
    }

    private sealed class DoorwayReader : IRecordReader
    {
        private readonly FakeRecordReader _inner = ContainerWorld();

        public FakeRecord AddForTest(string id, string signature, string? editorId = null, string? name = null)
        {
            if (_inner.Records.ContainsKey(id)) return _inner.Records[id];
            return _inner.Add(id, signature, editorId, name);
        }

        public long FailureCount => 0;

        public IReadOnlyList<Radicle.Interop.OmodPropertyEntry>? OmodProperties(string id) => _inner.OmodProperties(id);

        public IReadOnlyList<string>? AliasPackages(string questId, int aliasId) => _inner.AliasPackages(questId, aliasId);

        public (string? OwnerKey, bool? NoCrime, int? Rank)? Ownership(string id)
        {
            return id == Ref ? (Owner, (bool?)null, (int?)2) : null;
        }

        public string? CellOf(string id) => id == Ref ? Cell : null;

        public (string? OwnerKey, int? Rank)? CellOwner(string cellId)
        {
            return cellId == Cell ? (Owner, (int?)1) : ((string?)null, (int?)null);
        }

        public IReadOnlyList<InventoryStack>? ContainerItems(string id)
        {
            return id == Base ? new[] { new InventoryStack(Item, 2), new InventoryStack(RadicleInventoryDoorwayTests.List, 9) } : null;
        }

        public IReadOnlyList<InventoryStack>? LeveledPick(string id, uint level, ulong seed, int count)
        {
            return id == RadicleInventoryDoorwayTests.List ? new[] { new InventoryStack(Picked, 3) } : [];
        }

        public (NpcTemplateReason Reason, string? SourceKey)? NpcTemplateSource(string id) =>
            id == Npc ? (NpcTemplateReason.Own, Template) : null;

        public (uint Level, LevelReason Reason)? ActorLevel(string id, uint playerLevel) =>
            id == Npc ? (17u, LevelReason.Fixed) : (playerLevel, LevelReason.TemplateStatsUnproven);

        public string? Signature(string id) => _inner.Signature(id);

        public string? EditorId(string id) => _inner.EditorId(id);

        public string? Name(string id) => id == Npc ? "Vendor" : _inner.Name(id);

        public string? Scalar(string id, string path) =>
            id == ChestRef && path == "REFR\\Base" ? ChestBase : _inner.Scalar(id, path);

        public string? Text(string id, string path) => _inner.Text(id, path);

        public string? Description(string id) => _inner.Description(id);

        public IReadOnlyList<string>? List(string id, string path)
        {
            if (id == Npc && path == "NPC_\\Faction") return new[] { Faction };
            if (id == Template && path == "NPC_\\ItemObject") return new[] { Item, OtherItem };
            if (id == Template && path == "NPC_\\ItemCount") return new[] { "1", "4" };
            return _inner.List(id, path);
        }

        public string? ResolveFormId(string id, uint rawFormId) => _inner.ResolveFormId(id, rawFormId);

        public IReadOnlyList<string> FormLinks(string id, string subrecord)
        {
            if (id == Template && subrecord == "DOFT") return new[] { Outfit };
            if (id == Outfit && subrecord == "INAM") return new[] { OtherItem };
            if (id == Npc && subrecord == "INAM") return new[] { RadicleInventoryDoorwayTests.List };
            return _inner.FormLinks(id, subrecord);
        }

        public IReadOnlyList<RecordCondition>? RecipeConditions(string id) => _inner.RecipeConditions(id);

        public IReadOnlyList<RecordCondition>? Conditions(string id) => _inner.Conditions(id);

        public int? ConditionCount(string id) => _inner.ConditionCount(id);

        public LockData? Lock(string id) => id == Ref ? new LockData(true, 25, LockKind.Advanced, null, 0, false) : null;

        public IReadOnlyList<string> Winners(string signature) => _inner.Winners(signature);

        public string? FindEditorId(string editorId, string? signature = null) => _inner.FindEditorId(editorId, signature);

        public IReadOnlyList<AliasDisplay> AliasDisplays(string questId) => _inner.AliasDisplays(questId);

        public IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId) => _inner.WorldspaceMapMarkers(worldspaceId);

        public int? BenchTypeOf(string id) => _inner.BenchTypeOf(id);

        public bool IsPowerArmorFrame(string id) => _inner.IsPowerArmorFrame(id);

        public IReadOnlyList<string> KeywordsOf(string id) => _inner.KeywordsOf(id);

        public RadioReceiverFacts? RadioReceiver(string transmitterId) => _inner.RadioReceiver(transmitterId);

        public IReadOnlyList<RadioBroadcastFacts>? RadioBroadcasts(string questId) => _inner.RadioBroadcasts(questId);
    }

    [Fact]
    public void AContainerReadThroughTheDoorwayExpandsLeveledRunsAndReportsTheftAndLock()
    {
        var records = new RadicleContainerRecords(new DoorwayReader(), 5);

        var setup = records.Read(Ref, Base);

        Assert.NotNull(setup);
        Assert.Equal("Footlocker", setup.Title);
        Assert.True(setup.Owned);
        Assert.Equal(Owner, setup.Owner);
        Assert.True(setup.Locked);
        Assert.Equal(new[] { new InventoryStack(Item, 2), new InventoryStack(Picked, 3) }, setup.Stacks);
    }

    [Fact]
    public void AContainerReadThroughTheDoorwayRejectsANonContainerBase()
    {
        var reader = new DoorwayReader();
        var records = new RadicleContainerRecords(reader, 5);
        reader.AddForTest(Item, "MISC");

        Assert.Null(records.Read(Ref, Item));
    }

    [Fact]
    public void ANpcReadThroughTheDoorwayUsesTheTemplateRowsAndOutfit()
    {
        var reader = new DoorwayReader();
        reader.AddForTest(Npc, "NPC_");
        reader.AddForTest(Template, "NPC_");
        reader.AddForTest(Outfit, "OTFT");
        var records = new RadicleNpcInventoryRecords(reader, 5);

        var setup = records.Read(Ref, Npc);

        Assert.NotNull(setup);
        Assert.Equal("Vendor", setup.Name);
        Assert.False(setup.Alive);
        Assert.Equal(new[] { new InventoryStack(Item, 1), new InventoryStack(OtherItem, 4) }, setup.Stacks);
    }

    [Fact]
    public void ADeadNpcReadThroughTheDoorwayMergesOutfitAndDeathRoll()
    {
        var reader = new DoorwayReader();
        reader.AddForTest(Npc, "NPC_");
        reader.AddForTest(Template, "NPC_");
        reader.AddForTest(Outfit, "OTFT");
        var records = new RadicleNpcInventoryRecords(reader, 5, dead: true);

        var setup = records.Read(Ref, Npc);

        Assert.NotNull(setup);
        Assert.True(setup.Complete);
        Assert.Equal(new[] { new InventoryStack(OtherItem, 1), new InventoryStack(Picked, 3) }, setup.DeathStacks);
    }

    [Fact]
    public void AVendorReadThroughTheDoorwayResolvesItsNameAndChestBase()
    {
        var reader = new DoorwayReader();
        reader.AddForTest(Npc, "NPC_");
        var records = new RadicleVendorRecords(reader);

        var setup = records.Read(Ref, Npc);

        Assert.NotNull(setup);
        Assert.Equal("Vendor", setup.Name);
        Assert.True(setup.Alive);
        Assert.Equal(ChestBase, records.ChestBaseKey(ChestRef));
    }

    [Fact]
    public void AVendorLookupThroughTheDoorwayFallsBackWhenKeywordsAreMissing()
    {
        var reader = new DoorwayReader();
        var lookup = new RadicleVendorLookup(reader);

        Assert.Equal(RadicleVendorLookup.Keywords, lookup.VendorKeywords);
        Assert.Contains("10FCD1:Fallout4.esm", lookup.VendorKeywords);
    }

    [Fact]
    public void AVendorLookupThroughTheDoorwayResolvesKeywordsFoundByEditorId()
    {
        var reader = new DoorwayReader();
        for (var i = 1; i <= 6; i++) reader.AddForTest("000A1" + i + ":T.esp", "KYWD", "VendorContainerKeyword0" + i);
        var lookup = new RadicleVendorLookup(reader);

        Assert.Equal(6, lookup.VendorKeywords.Count);
        Assert.Contains("000A11:T.esp", lookup.VendorKeywords);
        Assert.DoesNotContain(Keyword, lookup.VendorKeywords);
    }

    [Fact]
    public void AFactionChestThroughTheDoorwayComesFromTheFactionLink()
    {
        var reader = new DoorwayReader();
        reader.AddForTest(Faction, "FACT").Scalars["FACT\\MerchantContainer"] = Chest;
        var lookup = new RadicleVendorLookup(reader);

        Assert.Equal(new[] { Chest }, lookup.FactionChests(Npc));
    }

    [Fact]
    public void NullReadersAreRejectedByEveryDoorwayConstructor()
    {
        Assert.Throws<ArgumentNullException>(() => new RadicleContainerRecords((IRecordReader)null!, 1));
        Assert.Throws<ArgumentNullException>(() => new RadicleNpcInventoryRecords((IRecordReader)null!, 1));
        Assert.Throws<ArgumentNullException>(() => new RadicleVendorRecords((IRecordReader)null!));
        Assert.Throws<ArgumentNullException>(() => new RadicleVendorLookup((IRecordReader)null!));
    }
}
}
