using System.Threading;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Ui.Records;

namespace Godot
{
    public static class GD
    {
        public static void Print(string message)
        {
        }
    }
}

namespace OpenCommonwealth.Services
{
    public static class GameLoader
    {
        public static bool HasLoadOrder { get; set; }

        public static int SessionId { get; set; }

        public static ReaderWriterLockSlim EnvLifetime { get; } = new();

        public static IRecordSource Records { get; set; } = null!;
    }
}

namespace OpenCommonwealth
{
    internal static class PlayRecordAccess
    {
        public static bool HasRecords => Services.GameLoader.HasLoadOrder;

        public static int RecordSessionId => Services.GameLoader.SessionId;

        public static bool IsRecordLockHeld =>
            Services.GameLoader.EnvLifetime.IsReadLockHeld || Services.GameLoader.EnvLifetime.IsWriteLockHeld;
    }

    public sealed class RecordReadScope : IDisposable
    {
        private bool _ownsLock = !PlayRecordAccess.IsRecordLockHeld;

        public RecordReadScope()
        {
            if (_ownsLock) Services.GameLoader.EnvLifetime.EnterReadLock();
        }

        public IRecordSource Records => Services.GameLoader.Records;

        public void Dispose()
        {
            if (!_ownsLock) return;
            _ownsLock = false;
            Services.GameLoader.EnvLifetime.ExitReadLock();
        }
    }
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using FormKey = Radicle.Interop.FormKey;


sealed class FakeRecord
{
    public string Signature { get; init; } = string.Empty;

    public string? EditorId { get; init; }

    public string? Name { get; init; }

    public Dictionary<string, string> Scalars { get; } = new();

    public Dictionary<string, string[]> Links { get; } = new();

    public Dictionary<string, string[]> Lists { get; } = new();

    public Dictionary<uint, string> RawForms { get; } = new();

    public int? BenchType { get; set; }

    public bool PowerArmorFrame { get; set; }

    public RecipeRecord? Recipe { get; set; }

    public int? Conditions { get; set; } = 0;

    public IReadOnlyList<RecordCondition>? Rows { get; set; }

    public FakeRecord Parts(params (string Id, uint Count)[] parts)
    {
        Lists[ScrapYield.ObjectPath] = parts.Select(part => part.Id).ToArray();
        Lists[ScrapYield.CountPath] = parts.Select(part => part.Count.ToString()).ToArray();
        return this;
    }

    public LockData? Lock { get; set; }

    public List<AliasDisplay> Aliases { get; } = new();

    public List<QuestAliasRef> QuestAliasRows { get; } = new();

    public List<string> MapMarkers { get; } = new();

    public RadioReceiverFacts? Receiver { get; set; }

    public IReadOnlyList<RadioBroadcastFacts>? Broadcasts { get; set; }

    public IdleMarkerRecordInfo? IdleMarker { get; set; }

    public FurnitureRecordInfo? Furniture { get; set; }

    public IReadOnlyList<OmodPropertyEntry>? OmodRows { get; set; }

    public PerkEntryPointsRecord? PerkEntries { get; set; }

    public List<HeldPerk> Perks { get; } = new();

    public bool HasPerks { get; set; }

    public string? PlacedBase { get; set; }
    public RecordBounds? Bounds { get; set; }

    public string? TypedQuest { get; set; }

    public List<(float X, float Y, string Region)> RegionPoints { get; } = new();

    public IReadOnlyList<RegionWeatherFacts>? WeatherRows { get; set; }

    public RecordWeatherFacts? WeatherFacts { get; set; }

    public double? GlobalConstantValue { get; set; }
}

sealed class FakeRecordReader : IRecordReader
{
    public Dictionary<string, FakeRecord> Records { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int SignatureCalls { get; private set; }

    public int PerkEntryPointCalls { get; private set; }

    public long FailureCount { get; private set; }

    public HashSet<string> Failing { get; } = new(StringComparer.OrdinalIgnoreCase);

    private bool Fails(string id, string? path = null)
    {
        if (!Failing.Contains(id) && (path is null || !Failing.Contains(id + "|" + path))) return false;
        FailureCount++;
        return true;
    }

    public static FormKey Key(string id)
    {
        RecordKey.TryParse(id, out var plugin, out var local);
        return new FormKey(plugin, local);
    }

    public FakeRecord Add(string id, string signature, string? editorId = null, string? name = null)
    {
        var record = new FakeRecord { Signature = signature, EditorId = editorId, Name = name };
        Records[id] = record;
        return record;
    }

    public FakeRecord AddRecipe(string id, string created, string bench, string[] categories, params (string Part, uint Count)[] parts)
    {
        var record = Add(id, "COBJ", "co_" + id);
        record.Recipe = new RecipeRecord(bench, created, categories, parts.Select(part => new ComponentPart(part.Part, part.Count)).ToArray(), 1, [], string.Empty);
        return record;
    }

    public string? Signature(string id)
    {
        SignatureCalls++;
        return Fails(id) ? null : Records.GetValueOrDefault(id)?.Signature;
    }

    public RecordBounds? BoundsOf(string id) =>
        Fails(id) ? null : Records.GetValueOrDefault(id)?.Bounds;

    public string? EditorId(string id) => Records.GetValueOrDefault(id)?.EditorId;

    public string? Name(string id) => Records.GetValueOrDefault(id)?.Name;

    public string? Scalar(string id, string path) =>
        !Fails(id, path) && Records.GetValueOrDefault(id) is { } record ? record.Scalars.GetValueOrDefault(path) ?? RecipeScalar(record.Recipe, path) : null;

    static string? RecipeScalar(RecipeRecord? recipe, string path) =>
        path == RecordRows.RecipeBenchPath ? recipe?.Bench
        : path == RecordRows.RecipeCreatedPath ? recipe?.Created
        : path == RecordRows.RecipeCountPath ? recipe?.CreatedCount.ToString()
        : path == RecordRows.RecipeDescriptionPath ? recipe?.Description
        : null;

    static string[]? RecipeList(RecipeRecord? recipe, string path) => recipe is null ? null
        : path == RecordRows.RecipeCategoryPath ? recipe.Categories.ToArray()
        : path == RecordRows.RecipeComponentObjectPath ? recipe.Components.Select(part => part.Id).ToArray()
        : path == RecordRows.RecipeComponentCountPath ? recipe.Components.Select(part => part.Count.ToString()).ToArray()
        : null;

    public string? Text(string id, string path) => Scalar(id, path);

    public string? Description(string id) => Scalar(id, "DESC") ?? Scalar(id, "NOTE\\Description");

    public IReadOnlyList<string>? List(string id, string path) =>
        !Fails(id, path) && Records.GetValueOrDefault(id) is { } record ? record.Lists.GetValueOrDefault(path) ?? RecipeList(record.Recipe, path) : null;

    public string? ResolveFormId(string id, uint rawFormId) =>
        Records.GetValueOrDefault(id)?.RawForms.GetValueOrDefault(rawFormId);

    public IReadOnlyList<string> FormLinks(string id, string subrecord) =>
        Fails(id, subrecord) ? [] : Records.GetValueOrDefault(id)?.Links.GetValueOrDefault(subrecord) ?? [];

    public IReadOnlyList<RecordCondition>? RecipeConditions(string id) => Records.GetValueOrDefault(id)?.Recipe?.Conditions;

    public IReadOnlyList<RecordCondition>? Conditions(string id) => Records.GetValueOrDefault(id)?.Rows;

    public int? ConditionCount(string id) => Records.GetValueOrDefault(id)?.Conditions;

    public LockData? Lock(string id) => Fails(id) ? null : Records.GetValueOrDefault(id)?.Lock;

    public int? BenchTypeOf(string id) => Records.GetValueOrDefault(id)?.BenchType;

    public bool IsPowerArmorFrame(string id) => Records.GetValueOrDefault(id)?.PowerArmorFrame ?? false;

    public IReadOnlyList<string> KeywordsOf(string id) => Records.GetValueOrDefault(id)?.Links.GetValueOrDefault("KWDA") ?? [];

    public IReadOnlyList<AliasDisplay> AliasDisplays(string questId) =>
        Records.GetValueOrDefault(questId)?.Aliases ?? [];

    public IReadOnlyList<QuestAliasRef> QuestAliases(string questId) =>
        Records.GetValueOrDefault(questId)?.QuestAliasRows ?? [];

    public IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId) =>
        Records.GetValueOrDefault(worldspaceId)?.MapMarkers ?? [];

    public IReadOnlyList<string> Winners(string signature) =>
        Records.Where(pair => pair.Value.Signature == signature).Select(pair => pair.Key).ToArray();

    public string? FindEditorId(string editorId, string? signature = null) =>
        Records.FirstOrDefault(pair => pair.Value.EditorId == editorId && (signature is null || pair.Value.Signature == signature)).Key;

    public RadioReceiverFacts? RadioReceiver(string transmitterId) =>
        Fails(transmitterId) ? null : Records.GetValueOrDefault(transmitterId)?.Receiver;

    public IReadOnlyList<RadioBroadcastFacts>? RadioBroadcasts(string questId) =>
        Fails(questId) ? null : Records.GetValueOrDefault(questId)?.Broadcasts;

    public IdleMarkerRecordInfo? IdleMarkerInfoOf(string id) => Records.GetValueOrDefault(id)?.IdleMarker;

    public FurnitureRecordInfo? FurnitureInfoOf(string id) => Records.GetValueOrDefault(id)?.Furniture;

    public List<string> OmodCalls { get; } = new();

    public IReadOnlyList<OmodPropertyEntry>? OmodProperties(string id)
    {
        OmodCalls.Add(id);
        if (OmodFailing.Contains(id)) throw new RadicleException(default, "truncated DATA");
        return Fails(id) ? null : Records.GetValueOrDefault(id)?.OmodRows;
    }

    public HashSet<string> OmodFailing { get; } = new(StringComparer.OrdinalIgnoreCase);

    public PerkEntryPointsRecord? PerkEntryPoints(FormKey perk)
    {
        PerkEntryPointCalls++;
        var id = RecordKey.Format(perk);
        if (Fails(id)) return null;
        return Records.GetValueOrDefault(id)?.PerkEntries;
    }

    public IReadOnlyList<HeldPerk>? NpcPerks(string npcBaseKey) =>
        Fails(npcBaseKey) || Records.GetValueOrDefault(npcBaseKey) is not { HasPerks: true } record ? null : record.Perks.ToArray();

    public string? PlacedBase(string id) => Records.GetValueOrDefault(id)?.PlacedBase;

    public IReadOnlyList<QuestAliasBulkFact>? QuestAliasBulkResult { get; set; }

    public IReadOnlyList<QuestAliasBulkFact>? QuestAliasBulk() => QuestAliasBulkResult;
    public string? TopicQuest(string topicId) =>
        Fails(topicId) || Records.GetValueOrDefault(topicId) is not { } record || record.Signature != "DIAL" ? null : record.TypedQuest;

    public IReadOnlyList<string> RegionsAt(string worldspaceId, float x, float y) =>
        Fails(worldspaceId) || Records.GetValueOrDefault(worldspaceId) is not { } record || record.Signature != "WRLD"
            ? []
            : record.RegionPoints.Where(point => point.X == x && point.Y == y).Select(point => point.Region).ToArray();

    public IReadOnlyList<RegionWeatherFacts> RegionWeathers(string regionId) =>
        Fails(regionId) || Records.GetValueOrDefault(regionId) is not { } record || record.Signature != "REGN"
            ? []
            : record.WeatherRows ?? [];

    public RecordWeatherFacts? WeatherFactsOf(string weatherId) =>
        Fails(weatherId) || Records.GetValueOrDefault(weatherId) is not { } record || record.Signature != "WTHR" ? null : record.WeatherFacts;

    public float? WeatherVolatilityMult(string weatherId) => WeatherFactsOf(weatherId)?.VolatilityMult;

    public double? GlobalConstant(string globalId) =>
        Fails(globalId) || Records.GetValueOrDefault(globalId) is not { } record || record.Signature != "GLOB" ? null : record.GlobalConstantValue;
}

sealed class FakeStock : IItemStock
{
    public Dictionary<string, int> Counts { get; } = new();

    public int CountOf(string itemId) => Counts.GetValueOrDefault(itemId);
}
}



namespace OpenCommonwealth.Services.Ui.Gallery
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Character;
using global::OpenCommonwealth.Services.Ui.Hud;
using global::OpenCommonwealth.Services.Ui.MainMenuFlow;
using global::OpenCommonwealth.Services.Ui.PipBoy;

public sealed record SampleSubtitle(string Speaker, string Text);

public sealed record SampleToast(string Text, ToastKind Kind);

public sealed class SampleSaves : ISaveSource
{
    private readonly List<SaveSlotInfo> _slots = new()
    {
        Slot("save_1", "Save 1", "Character A", 14, 22, "Town B", 20, SaveKind.Manual),
        Slot("save_2", "Quick save", "Character A", 14, 22, "Site C", 21, SaveKind.Quick),
        Slot("save_3", "Autosave", "Character A", 13, 20, "Town B", 19, SaveKind.Auto),
        Slot("save_4", "Save 4", "Character B", 3, 4, "Camp E", 12, SaveKind.Manual),
    };

    public IReadOnlyList<SaveSlotInfo> List() => _slots.ToList();

    public bool Delete(string id) => _slots.RemoveAll(slot => slot.Id == id) > 0;

    private static SaveSlotInfo Slot(string id, string name, string character, int level, int hours, string location,
                                     int day, SaveKind kind) =>
        new(id, name, character, level, TimeSpan.FromHours(hours), location,
            new DateTimeOffset(2026, 1, day, 12, 0, 0, TimeSpan.Zero), "", kind);
}

public static class GallerySamples
{
    public const double SampleWeightCapacity = 100;

    public static MapBounds WorldBounds { get; } = new(0, 0, 1000, 1000);

    public static MapBounds LocalBounds { get; } = new(0, 0, 100, 100);

    public static IReadOnlyList<string> LoadingTips { get; } = new[]
    {
        "Tip 1: sample text shown while loading.",
        "Tip 2: another sample line.",
        "Tip 3: a third sample line.",
    };

    public static IReadOnlyList<SampleSubtitle> Subtitles { get; } = new[]
    {
        new SampleSubtitle("Speaker A", "Sample line one."),
        new SampleSubtitle("Speaker B", "Sample line two, a little longer so the wrapping can be seen."),
        new SampleSubtitle("Speaker A", "Sample line three."),
    };

    public static IReadOnlyList<SampleToast> Toasts { get; } = new[]
    {
        new SampleToast("Sample info toast.", ToastKind.Info),
        new SampleToast("Sample success toast.", ToastKind.Success),
        new SampleToast("Sample discovery toast.", ToastKind.Discovery),
        new SampleToast("Sample quest toast.", ToastKind.Quest),
        new SampleToast("Sample warning toast.", ToastKind.Warning),
        new SampleToast("Sample error toast.", ToastKind.Error),
    };

    public static IReadOnlyList<InventoryItem> Inventory() => new[]
    {
        new InventoryItem("item_a", "Item A", "Category 1", 3.0, 40, 1, Equipped: true, Recent: 6, EquipSlot: "Slot 1",
            Equippable: true, Stats: new[] { new ItemStat("Stat 1", 10), new ItemStat("Stat 2", 4, false) }),
        new InventoryItem("item_b", "Item B", "Category 1", 4.5, 65, 1, Recent: 5, EquipSlot: "Slot 1",
            Equippable: true, Stats: new[] { new ItemStat("Stat 1", 14), new ItemStat("Stat 2", 6, false) }),
        new InventoryItem("item_c", "Item C", "Category 1", 1.0, 25, 1, Recent: 4, EquipSlot: "Slot 2",
            Equippable: true, Stats: new[] { new ItemStat("Stat 1", 3) }),
        new InventoryItem("item_d", "Item D", "Category 2", 0.5, 12, 5, Recent: 3, Usable: true),
        new InventoryItem("item_e", "Item E", "Category 2", 0.2, 8, 3, Recent: 2, Usable: true),
        new InventoryItem("item_f", "Item F", "Category 3", 0.1, 1, 24, Recent: 1),
        new InventoryItem("item_g", "Item G", "Category 3", 6.0, 90, 1),
        new InventoryItem("item_h", "Item H", "Category 2", 0.3, 15, 2, Usable: true),
    };

    public static IReadOnlyList<Quest> Quests() => new[]
    {
        new Quest("quest_a", "Quest A", "Group 1", "Sample quest with a finished step and an optional step.",
            new[]
            {
                new QuestObjective("a1", "Objective 1", true),
                new QuestObjective("a2", "Objective 2"),
                new QuestObjective("a3", "Objective 3", Optional: true),
            }, Recent: 3, MapTarget: "marker_a"),
        new Quest("quest_b", "Quest B", "Group 1", "Sample quest with one open step.",
            new[] { new QuestObjective("b1", "Objective 1") }, Recent: 2, MapTarget: "marker_c"),
        new Quest("quest_c", "Quest C", "Group 2", "Sample quest that is finished.",
            new[] { new QuestObjective("c1", "Objective 1", true) }, Completed: true, Recent: 1),
        new Quest("quest_d", "Quest D", "Group 2", "Sample quest with two steps.",
            new[] { new QuestObjective("d1", "Objective 1"), new QuestObjective("d2", "Objective 2") }, MapTarget: "marker_f"),
    };

    public static IReadOnlyList<Note> Notes() => new[]
    {
        new Note("note_1", "Note 1", "Sample note text.", 2),
        new Note("note_2", "Note 2", "Another sample note.", 1),
    };

    public static IReadOnlyList<MapMarker> Markers() => new[]
    {
        new MapMarker("marker_a", "Town A", "Type 1", 200, 300, true, true),
        new MapMarker("marker_b", "Town B", "Type 1", 700, 250, true, true),
        new MapMarker("marker_c", "Site C", "Type 2", 450, 600),
        new MapMarker("marker_d", "Site D", "Type 2", 800, 800, false),
        new MapMarker("marker_e", "Camp E", "Type 3", 150, 850, true, true),
    };

    public static IReadOnlyList<MapMarker> LocalMarkers() => new[]
    {
        new MapMarker("marker_f", "Cache F", "Type 2", 30, 60),
    };

    public static IReadOnlyList<RadioStation> Stations() => new[]
    {
        new RadioStation("station_1", "Station 1", "Sample station one.", Frequency: 91.5),
        new RadioStation("station_2", "Station 2", "Sample station two.", Frequency: 98.1),
        new RadioStation("station_3", "Station 3", "Sample station three.", Frequency: 104.7),
        new RadioStation("station_4", "Station 4", "Sample station that is not available yet.", Enabled: false),
    };

    public static IReadOnlyList<PipBoy.Workshop> Workshops() => new[]
    {
        new PipBoy.Workshop("workshop_1", "Site F", SampleMetrics(1), Rating: 1, MapTarget: "marker_b"),
        new PipBoy.Workshop("workshop_2", "Site G", SampleMetrics(-1), Rating: -1, MapTarget: "marker_e"),
        new PipBoy.Workshop("workshop_3", "Site H", Raiders: true),
    };

    public static IReadOnlyList<StatEntry> Statistics() => new[]
    {
        new StatEntry("count_1", "Count 1", "12", "Group 1"),
        new StatEntry("count_2", "Count 2", "3.5", "Group 1"),
        new StatEntry("count_3", "Count 3", "208", "Group 2"),
        new StatEntry("count_4", "Count 4", "0", "Group 3"),
    };

    public static InventoryModel NewInventory() =>
        new(Inventory(), 8, null, SampleWeightCapacity);

    public static QuestLogModel NewQuestLog() =>
        new(Quests(), Notes(), new WorkshopLog(Workshops()), new StatisticsLog(Statistics()));

    public static MapModel NewMap() => new(WorldBounds, 800, 500, Markers());

    public static MapModel NewLocalMap() => new(LocalBounds, 800, 500, LocalMarkers(), 0.75, 2.0);

    public static RadioModel NewRadio() => new(Stations());

    public static PlayerStatusModel NewStatus(IPlayerStatusSource source) => new(source);

    private static WorkshopMetric[] SampleMetrics(int rating) =>
    [
        new WorkshopMetric("People", 6, rating),
        new WorkshopMetric("Food", 4.25),
        new WorkshopMetric("Water", null),
        new WorkshopMetric("Power", 12, -rating),
    ];
}

public static class GalleryCharacter
{
    public static StatAllocationModel Allocation(ICharacterDataProvider data) =>
        new(data.Stats, data.StatPoints, data.RequireAllStatPointsSpent, data.StatPresets);

    public static CharacterSheetModel Sheet(ICharacterDataProvider data) =>
        new(data.DerivedStats, data.Stats.ToDictionary(stat => stat.Id, stat => (double)stat.Min));

    public static LevelUpModel LevelUp(ICharacterDataProvider data) =>
        new(data.Perks, new Dictionary<string, int>(), 2, data.PerkRequirements);

    private static int Icon(string signature, params ItemIconId[] marks) =>
        (int)ItemIconMap.Of(signature, marks.ToHashSet());

    public static IReadOnlyList<FavoriteEntry?> FavouriteSlots() => new FavoriteEntry?[]
    {
        new("Item A", 1, KeyLabel: "1", Equipped: true, FavIconType: Icon("ARMO")),
        new("Item B", 3, "Ammo A", 24, "2", FavIconType: Icon("WEAP", ItemIconId.ExplosiveMine)),
        null,
        new("Item C", 12, KeyLabel: "4", FavIconType: Icon("ALCH", ItemIconId.Food)),
        null,
        new("Item D", 1, KeyLabel: "6", Available: false, FavIconType: Icon("BOOK")),
        new("Item E", 2, KeyLabel: "7", FavIconType: Icon("AMMO")),
        null,
        new("Item F", 5, "Ammo B", 8, "9", FavIconType: Icon("WEAP", ItemIconId.ThrownWeapon)),
        new("Item G", 1, KeyLabel: "0", FavIconType: Icon("ALCH", ItemIconId.Chems)),
        null,
        new("Item H", 7, KeyLabel: "=", FavIconType: Icon("ARMO", ItemIconId.Clothes)),
    };
}
}





namespace OpenCommonwealth.Services.Ui.Gallery
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.PipBoy;

public sealed class SamplePlayerStatus : IPlayerStatusSource, IPipBoyStatusSource
{
    private static readonly string[] SpecialNames =
        ["Stat A", "Stat B", "Stat C", "Stat D", "Stat E", "Stat F", "Stat G"];

    public string? PlayerName => "Character A";

    public double? Health => 62;

    public double? MaxHealth => 100;

    public double? PendingHealthGain => 20;

    public double? Radiation => 0.25;

    public IReadOnlyList<DamageTotal>? DamageTotals { get; } = [new DamageTotal("Kind 1", 18), new DamageTotal("Kind 2", 4)];

    public IReadOnlyList<DamageTotal>? ResistTotals { get; } = [new DamageTotal("Kind 1", 12)];

    public AidSupply? Stimpak => new("Item A", 3);

    public AidSupply? RadAway => new("Item B", 0);

    public IReadOnlyList<EffectSource> Effects { get; } =
    [
        new EffectSource(1, "Source A", [new EffectLine("Effect 1", 2), new EffectLine("Effect 2", -10, true)]),
        new EffectSource(2, "Source B", [new EffectLine("Effect 3", 1, false, 60)]),
    ];

    public IReadOnlyList<SpecialEntry> Special { get; } = BuildSpecial();

    public IReadOnlyList<OwnedPerk> Perks { get; } =
    [
        new OwnedPerk("perk_a", "Perk A", 2, ["Sample rank one text.", "Sample rank two text.", "Sample rank three text."]),
        new OwnedPerk("perk_b", "Perk B", 1, ["Sample single rank text."]),
    ];

    public bool ReadOnly => false;

    public int? Level => 7;

    public double? LevelProgress => 0.5;

    public double? ActionPoints => 70;

    public double? MaxActionPoints => 90;

    public double? CarryWeight => 64.5;

    public double? CarryCapacity => GallerySamples.SampleWeightCapacity;

    public long? Caps => 215;

    public DateTime? WorldTime => new(2026, 3, 14, 15, 9, 0);

    public string? Location => "Town B";

    public LimbCondition? Limb(LimbKind limb) =>
        limb == LimbKind.LeftLeg ? new LimbCondition(0, true)
        : limb == LimbKind.RightArm ? new LimbCondition(0.55)
        : new LimbCondition(1);

    private static SpecialEntry[] BuildSpecial()
    {
        var entries = new SpecialEntry[SpecialNames.Length];
        for (var i = 0; i < entries.Length; i++)
            entries[i] = new SpecialEntry("special_" + i, SpecialNames[i], 3 + i, i == 2 ? 1 : 0, "Sample description " + (i + 1) + ".");
        return entries;
    }
}
}
