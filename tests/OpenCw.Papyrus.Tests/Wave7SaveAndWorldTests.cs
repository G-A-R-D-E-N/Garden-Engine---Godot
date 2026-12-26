namespace OpenCw.Papyrus.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Simulation;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;

public sealed class Wave7SaveAndWorldTests
{
    private const string ZoneNormal = "000A00:Test.esm";
    private const string ZoneNever = "000A01:Test.esm";
    private const string ZoneWorkshop = "000A02:Test.esm";
    private const string CellA = "000B00:Test.esm";
    private const string CellB = "000B01:Test.esm";
    private const string CellExt = "000B02:Test.esm";
    private const string ListLoot = "000C00:Test.esm";
    private const string ListNested = "000C01:Test.esm";
    private const string ItemA = "000D01:Test.esm";
    private const string ItemB = "000D02:Test.esm";
    private const string KwOne = "000E01:Test.esm";
    private const string KwTwo = "000E02:Test.esm";
    private const string KwEpic = "000E03:Test.esm";
    private const string GlobZero = "000F01:Test.esm";
    private const string GlobHundred = "000F02:Test.esm";
    private const string PerkA = "001001:Test.esm";

    [Fact]
    public void DynamicFormIdAllocatorRoundTripsAndNormalizesDynamicTokens()
    {
        var alloc = new DynamicFormIdAllocator();
        var id1 = alloc.Bind("Dynamic:00000001");
        var id2 = alloc.Bind("Built:000042");
        var id3 = alloc.Bind("Dropped:00000007");

        Assert.True(DynamicFormIdAllocator.IsDynamicFormId(id1));
        Assert.NotEqual(id1, id2);
        Assert.NotEqual(id2, id3);

        var sections = alloc.Sections();
        var restored = new DynamicFormIdAllocator();
        restored.Apply(sections);

        Assert.Equal(id1, restored.FormIdOf("Dynamic:00000001"));
        Assert.Equal(id2, restored.FormIdOf("Built:000042"));
        Assert.Equal("Dropped:00000007", restored.TokenOf(id3));
        Assert.True(restored.Allocate() > id3);

        Assert.Equal("Dynamic:000000AA", RuntimeFormKey.Normalize("dynamic:000000aa"));
        Assert.Equal("Built:123456", RuntimeFormKey.Normalize("built:123456"));
        Assert.Equal("Dropped:0000CAFE", RuntimeFormKey.Normalize("dropped:0000cafe"));
        Assert.Equal("FF000012:Dynamic", RuntimeFormKey.Normalize("ff000012"));
        Assert.Equal("FF000012:Dynamic", RuntimeFormKey.Normalize("ff000012:Dynamic"));
        Assert.Equal("000A00:Test.esm", RuntimeFormKey.Normalize("a00:Test.esm"));
    }

    [Fact]
    public void PlacedObjectsLedgerRoundTripsDynamicFurnitureAndActivators()
    {
        var store = PlacedRows.NewObjects();
        store.Add(new SpawnedObjectRow("Dynamic:00000010", CellA, ItemA, "FURN", 1, 2, 3, 0, 0, 0, 1, 0xFF000010u));
        var sections = store.Sections();
        var restored = PlacedRows.NewObjects();
        restored.Validate(sections);
        restored.Apply(sections);

        var row = restored.Find("Dynamic:00000010");
        Assert.NotNull(row);
        Assert.Equal("FURN", row!.Signature);
        Assert.Equal(0xFF000010u, row.DynamicFormId);
    }

    [Fact]
    public void NeverResetsAndWorkshopZonesBlockCellResetAndMineSweepRespectsWorkshop()
    {
        var reader = new StubResetReader(new Dictionary<string, string>
        {
            [CellA] = ZoneNever,
            [CellB] = ZoneWorkshop,
            [CellExt] = ZoneNormal,
        }, new Dictionary<string, string>
        {
            [ZoneNever] = "1",
            [ZoneWorkshop] = "8",
            [ZoneNormal] = "0",
        });

        var service = new AutosaveCellResetService(reader, setting: _ => null);
        service.RecordCellDeparted(CellA, 10, ZoneNever, cleared: false);
        service.RecordCellDeparted(CellB, 10, ZoneWorkshop, cleared: false);
        service.RecordCellDeparted(CellExt, 10, ZoneNormal, cleared: false);

        var evalNever = service.EvaluateCellReset(CellA, 5000);
        var evalWorkshop = service.EvaluateCellReset(CellB, 5000);
        var evalNormal = service.EvaluateCellReset(CellExt, 5000);

        Assert.False(evalNever.ShouldReset);
        Assert.True(evalNever.NeverResets);
        Assert.False(evalWorkshop.ShouldReset);
        Assert.True(evalWorkshop.NeverResets);
        Assert.True(evalNormal.ShouldReset);

        Assert.False(service.RecordCellEntered(CellA, 5000));
        Assert.False(service.RecordCellEntered(CellB, 5000));
        Assert.True(service.RecordCellEntered(CellExt, 5000));

        PlacedRows.Mines.Clear();
        PlacedRows.Mines.Add(new PlacedMineRow("m1", CellB, "player", ItemA, ItemB, [], 1, 0, null, 0, 0, 0));
        PlacedRows.Mines.Add(new PlacedMineRow("m2", CellExt, "player", ItemA, ItemB, [], 1, 0, null, 0, 0, 0));
        var ledger = new ContainerLedger();
        service.ResetCellObjects(CellB, ledger);
        service.ResetCellObjects(CellExt, ledger);
        Assert.NotNull(PlacedRows.Mines.Find("m1"));
        Assert.Null(PlacedRows.Mines.Find("m2"));
        PlacedRows.Mines.Clear();
    }

    [Fact]
    public void EncounterZoneRespawnClearsLockRespectsFlagsAndUsesSeparateMultipliers()
    {
        var source = new FakeLeveledSource();
        var zones = new EncounterZoneRuntime(source);
        Assert.Equal(24 * 5, zones.RespawnHours(cleared: false));
        Assert.Equal(48 * 4, zones.RespawnHours(cleared: true));

        zones.Determine(ZoneNormal, 10, 1.0);
        zones.CellDetached(CellA, 10.0, ZoneNormal, cleared: false);
        Assert.Equal(10, zones.LockOf(ZoneNormal)?.Level);
        Assert.False(zones.CellAttached(CellA, 10.0 + 120));
        Assert.True(zones.CellAttached(CellA, 10.0 + 121));
        Assert.Equal(10, zones.LockOf(ZoneNormal)?.Level);
        Assert.Equal(10, zones.LevelFor(ZoneNormal, 30));
        Assert.True(zones.Reset(ZoneNormal));
        Assert.Null(zones.LockOf(ZoneNormal));
        Assert.Equal(30, zones.LevelFor(ZoneNormal, 30));

        zones.Determine(ZoneNever, 5, 1.0);
        zones.CellDetached(CellB, 1.0, ZoneNever, cleared: false);
        Assert.False(zones.CellAttached(CellB, 10000.0));
        Assert.NotNull(zones.LockOf(ZoneNever));

        zones.Determine(ZoneWorkshop, 5, 1.0);
        zones.CellDetached(CellExt, 1.0, ZoneWorkshop, cleared: false);
        Assert.False(zones.CellAttached(CellExt, 10000.0));
        Assert.NotNull(zones.LockOf(ZoneWorkshop));

        var placements = new EncounterZonePlacements();
        placements.EnterExteriorCell(CellExt);
        Assert.True(placements.HasPending);
        var lookup = new StubZoneLookup(new Dictionary<string, string> { [CellExt] = ZoneNormal });
        placements.Determine(zones, lookup, 22, 5.0);
        Assert.Equal(22, zones.LockOf(ZoneNormal)?.Level);

        Assert.Equal(15, EncounterZoneRuntime.ApplyDifficultyModifier(10, EncounterDifficultyModifier.Hard, 1.5f));
    }

    [Fact]
    public void LeveledListFixesForEachGlobalChanceEpicKeywordsMaxDiffMaxCountAndCoed()
    {
        var source = new FakeLeveledSource();
        source.Globals[GlobZero] = 0.0;
        source.Globals[GlobHundred] = 100.0;
        source.Lists[ListLoot] = new LeveledListInfo(
            LeveledListKind.Item,
            LeveledListFlags.CalculateForEach | LeveledListFlags.CalculateFromAllLevels,
            ChanceNone: 100,
            EntryLevels: new[] { 1, 10 },
            MaxCount: 0,
            ChanceNoneGlobal: GlobZero,
            EpicLootGlobal: GlobHundred,
            FilterKeywordChances: new[] { new LeveledKeywordChance(KwOne, 100), new LeveledKeywordChance(KwTwo, 100) },
            EntryExtraData: new[] { new LeveledEntryExtraData("000111:Test.esm", 2, 0.5), new LeveledEntryExtraData("000222:Test.esm", 1, 0.75) },
            EntryForms: new[] { ItemA, ItemB },
            MaxLevelDifference: 5,
            OverrideName: "Legendary Widget",
            EpicKeyword: KwEpic);

        var zones = new EncounterZoneRuntime(source);
        var runtime = new LeveledListRuntime(source, zones);
        var adapter = new EncounterZoneSpawnAdapter(runtime, new StubZoneLookup(new Dictionary<string, string>()));

        var drawn = adapter.ResolveItems(ListLoot, 4, 42UL, 12, null, 0.0);
        Assert.Equal(4, drawn.Count);
        Assert.All(drawn, entry =>
        {
            Assert.Equal(ItemB, entry.FormKey);
            Assert.Equal("000222:Test.esm", entry.Owner);
            Assert.Equal(1, entry.Rank);
            Assert.Equal(0.75, entry.Condition);
            Assert.Equal("Legendary Widget", entry.OverrideName);
            Assert.NotNull(entry.FilterKeywords);
            Assert.Contains(KwEpic, entry.FilterKeywords!);
            Assert.Contains(KwOne, entry.FilterKeywords!);
            Assert.Contains(KwTwo, entry.FilterKeywords!);
        });

        source.Lists[ListNested] = new LeveledListInfo(
            LeveledListKind.Item,
            LeveledListFlags.UseAll,
            ChanceNone: 0,
            EntryLevels: new[] { 1, 1, 1 },
            MaxCount: 2,
            EntryForms: new[] { ItemA, ItemB, ItemA });
        var capped = runtime.Resolve(ListNested, 5, 7UL);
        Assert.Equal(2, capped.Entries.Count);
    }

    [Fact]
    public void CorpseCleanupOrphanPilesAndActorExtendedStateRoundTrip()
    {
        var service = new AutosaveCellResetService(new StubResetReader(new(), new(), clearCorpseHours: 24));
        Assert.False(service.ShouldClearCorpse(10.0, 33.9));
        Assert.True(service.ShouldClearCorpse(10.0, 34.0));
        Assert.False(service.ShouldClearCorpse(10.0, 100.0, isPersistentOrAlias: true));

        var orphans = AutosaveCellResetService.CleanupOrphanPiles(
            new[] { ("pile1", (string?)"deadGone"), ("pile2", "stillHere"), ("pile3", null) },
            actor => actor == "stillHere");
        Assert.Equal(new[] { "pile1", "pile3" }, orphans);

        var json = NpcActorStateFile.Serialize(new[]
        {
            new NpcActorState(CellA, ItemA, 1, 2, 3, 0, 0, 0, 1, true, false, 0f, NpcLife.Dead)
            {
                DeathTime = 12.5,
                Scale = 1.25f,
                ActorLevel = 18,
                Looted = true,
                PackageId = "000333:Test.esm",
                PackageProcedure = 2,
                PackageElapsed = 4.5,
            }
        });
        var restored = Assert.Single(NpcActorStateFile.Deserialize(json));
        Assert.Equal(12.5, restored.DeathTime);
        Assert.Equal(1.25f, restored.Scale);
        Assert.Equal(18, restored.ActorLevel);
        Assert.True(restored.Looted);
        Assert.Equal("000333:Test.esm", restored.PackageId);
        Assert.Equal(2, restored.PackageProcedure);
        Assert.Equal(4.5, restored.PackageElapsed);
    }

    [Fact]
    public void NonPlayerActorPerksFavouritesExtraDataMagicEffectsAndQuestScriptSaveRoundTrip()
    {
        var perks = new ActorPerks();
        Assert.True(perks.Add(CellA, PerkA));
        Assert.True(perks.Has(CellA, PerkA));
        var perkSections = perks.Sections();
        var perksRestored = new ActorPerks();
        perksRestored.Apply(perkSections);
        Assert.True(perksRestored.Has(CellA, PerkA));
        Assert.True(perksRestored.Remove(CellA, PerkA));
        Assert.False(perksRestored.Has(CellA, PerkA));

        var favState = new ItemState(new[] { ItemB }, 0.8, 2, "My Gun", "000999:Test.esm", 0.65, ItemA, true, "AliasA", 12, "Boss");
        var fav = new PlayerFavourites();
        Assert.True(fav.Assign(1, ItemA, favState));
        var favRestored = new PlayerFavourites();
        favRestored.Apply(fav.Sections());
        Assert.Equal(1, favRestored.SlotOf(ItemA, favState));

        var effects = new ActiveMagicEffects();
        effects.Restore(new[]
        {
            new ActiveMagicEffect(CellA, ItemA, ItemB, "Agility", -2.0, 120.0)
            {
                IsDisease = true,
                AddictionChemId = "000777:Test.esm",
                AddictionGroup = "Psycho",
                AddictionPhase = "Withdrawal",
            }
        });
        var effRestored = Assert.Single(ActiveMagicEffectsSave.Read(ActiveMagicEffectsSave.Sections(effects)));
        Assert.True(effRestored.IsDisease);
        Assert.Equal("000777:Test.esm", effRestored.AddictionChemId);
        Assert.Equal("Psycho", effRestored.AddictionGroup);
        Assert.Equal("Withdrawal", effRestored.AddictionPhase);

        var qs = new QuestScriptSnapshot(new[]
        {
            new QuestScriptEntry("000100:Test.esm", new[]
            {
                new QuestScriptInstance("MyQuestScript", new[]
                {
                    new QuestScriptProperty("TargetRef", "ObjectRef", "Dynamic:00000021"),
                    new QuestScriptProperty("Items", "Array", JsonSerializer.Serialize(new[] { ItemA, ItemB })),
                    new QuestScriptProperty("Meta", "Struct", "{\"step\":3,\"ok\":true}"),
                })
            })
        });
        var qsRestored = QuestScriptSave.Deserialize(QuestScriptSave.Serialize(qs));
        var props = qsRestored.Quests[0].Scripts[0].Properties.ToDictionary(p => p.Name);
        Assert.Equal("Dynamic:00000021", props["TargetRef"].Value);
        Assert.Equal("Array", props["Items"].Type);
        var restoredItems = JsonSerializer.Deserialize<string[]>(Assert.IsType<string>(props["Items"].Value));
        Assert.Equal(new[] { ItemA, ItemB }, restoredItems);
        Assert.Equal("Struct", props["Meta"].Type);
        using var metaDoc = JsonDocument.Parse(Assert.IsType<string>(props["Meta"].Value));
        Assert.Equal(3, metaDoc.RootElement.GetProperty("step").GetInt32());
        Assert.True(metaDoc.RootElement.GetProperty("ok").GetBoolean());
    }

    private sealed class FakeLeveledSource : ILeveledListSource
    {
        public Dictionary<string, LeveledListInfo> Lists { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, double> Globals { get; } = new(StringComparer.OrdinalIgnoreCase);

        public LeveledListInfo? List(string listKey) => Lists.GetValueOrDefault(listKey);
        public LeveledPickCountOutcome Pick(string listKey, uint level, ulong seed, LeveledFlagsOverride flags) =>
            new(LeveledPickReason.ChanceNone, 1, 1, 1, Array.Empty<FormKey>(), Array.Empty<ushort>());
        public EncounterZoneInfo? Zone(string zoneKey)
        {
            if (zoneKey == ZoneNever) return new(zoneKey, 1, 50, EncounterZoneFlags.NeverResets);
            if (zoneKey == ZoneWorkshop) return new(zoneKey, 1, 50, EncounterZoneFlags.Workshop);
            return new(zoneKey, 1, 50, EncounterZoneFlags.None);
        }
        public int? HoursToRespawnCell => 24;
        public int? HoursToRespawnCellCleared => 48;
        public float? RespawnHoursMult => 5f;
        public float? RespawnHoursMultCleared => 4f;
        public double? GlobalValue(string globalKey) => Globals.TryGetValue(globalKey, out var value) ? value : null;
    }

    private sealed class StubZoneLookup(Dictionary<string, string> cells) : IEncounterZoneLookup
    {
        public string? ZoneOfPlaced(string? placedRefKey) => null;
        public string? ZoneOfCell(string? cellKey) => cellKey is not null ? cells.GetValueOrDefault(cellKey) : null;
        public string? ZoneOfWorldspace(string? worldKey) => null;
    }

    private sealed class StubResetReader(Dictionary<string, string> cellZones, Dictionary<string, string> zoneFlags, int clearCorpseHours = 24) : IRecordReader
    {
        public long FailureCount => 0;
        public string? Signature(string id) => null;
        public string? EditorId(string id) => null;
        public string? Name(string id) => null;
        public string? Text(string id, string path) => null;
        public string? Description(string id) => null;
        public IReadOnlyList<string>? List(string id, string path) => null;
        public string? ResolveFormId(string id, uint rawFormId) => null;
        public IReadOnlyList<RecordCondition>? RecipeConditions(string id) => null;
        public IReadOnlyList<RecordCondition>? Conditions(string id) => null;
        public int? ConditionCount(string id) => null;
        public LockData? Lock(string id) => null;
        public IReadOnlyList<string> Winners(string signature) => Array.Empty<string>();
        public string? FindEditorId(string editorId, string? signature = null) =>
            editorId is "iHoursToRespawnCell" or "iHoursToRespawnCellCleared" or "iHoursToClearCorpses" ? editorId : null;
        public IReadOnlyList<AliasDisplay> AliasDisplays(string questId) => Array.Empty<AliasDisplay>();
        public IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId) => Array.Empty<string>();
        public int? BenchTypeOf(string id) => null;
        public bool IsPowerArmorFrame(string id) => false;
        public IReadOnlyList<string> KeywordsOf(string id) => Array.Empty<string>();
        public RadioReceiverFacts? RadioReceiver(string transmitterId) => null;
        public IReadOnlyList<RadioBroadcastFacts>? RadioBroadcasts(string questId) => null;
        public IReadOnlyList<OmodPropertyEntry>? OmodProperties(string id) => null;
        public string? Scalar(string id, string path)
        {
            if (id == "iHoursToRespawnCell") return "24";
            if (id == "iHoursToRespawnCellCleared") return "48";
            if (id == "iHoursToClearCorpses") return clearCorpseHours.ToString();
            if (path == "ECZN\\Flags") return zoneFlags.GetValueOrDefault(id);
            return null;
        }
        public string? EncounterZoneOf(string id) => cellZones.GetValueOrDefault(id);
        public string? CellOf(string id) => null;
        public uint? RecordFlags(string id) => null;
        public IReadOnlyList<string> FormLinks(string id, string subrecord) => Array.Empty<string>();
        public (string? OwnerKey, int? Rank)? CellOwner(string cellId) => null;
        public IReadOnlyList<InventoryStack>? ContainerItems(string id) => Array.Empty<InventoryStack>();
        public IReadOnlyList<InventoryStack>? LeveledPick(string id, uint level, ulong seed, int count) => null;
        public PerkEntryPointsRecord? PerkEntryPoints(FormKey perk) => null;
        public IReadOnlyList<HeldPerk>? NpcPerks(string npcBaseKey) => null;
    }
}
