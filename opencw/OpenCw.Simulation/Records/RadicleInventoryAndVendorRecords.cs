using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using LevelReason = Radicle.Interop.Native.LevelReason;
using LockKind = Radicle.Interop.Native.LockKind;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;

namespace OpenCommonwealth.Services.Ui.Records;

public sealed class RadicleContainerRecords : IContainerRecords
{
    public const int MaxItemRuns = NpcLootPlan.MaxItemRuns;

    private readonly IRecordReader _reader;
    private readonly uint _playerLevel;
    private readonly Func<FormKey, int, bool>? _ownerAllows;
    private readonly ILeveledSpawnService? _leveled;
    private readonly Func<double>? _gameHours;
    private string? _activeRefKey;

    public RadicleContainerRecords(IRecordReader reader, uint playerLevel, Func<FormKey, int, bool>? ownerAllows = null)
        : this(reader, playerLevel, ownerAllows, null, null)
    {
    }

    public RadicleContainerRecords(IRecordReader reader, uint playerLevel, Func<FormKey, int, bool>? ownerAllows, ILeveledSpawnService? leveled, Func<double>? gameHours)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
        _playerLevel = Math.Max(1u, playerLevel);
        _ownerAllows = ownerAllows;
        _leveled = leveled;
        _gameHours = gameHours;
    }

    public RadicleContainerRecords(IRecordSource source, uint playerLevel, Func<FormKey, int, bool>? ownerAllows = null)
        : this(ReaderOf(source), playerLevel, ownerAllows, null, null)
    {
    }

    public RadicleContainerRecords(IRecordSource source, uint playerLevel, Func<FormKey, int, bool>? ownerAllows, ILeveledSpawnService? leveled, Func<double>? gameHours)
        : this(ReaderOf(source), playerLevel, ownerAllows, leveled, gameHours)
    {
    }

    private static IRecordReader ReaderOf(IRecordSource? source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new RadicleRecordReader(source);
    }

    public ContainerSetup? Read(string refKey, string baseKey)
    {
        try
        {
            if (_reader.Signature(refKey) is null || _reader.Signature(baseKey) != "CONT") return null;
            if (_reader.Ownership(refKey) is not { } reference) return null;
            var (owner, rank) = EffectiveOwner(reference.OwnerKey, reference.Rank, refKey);
            var owned = ContainerOwnership.IsTheft(OwnerOf(owner), reference.NoCrime, rank, OwnerAllows);
            var lockData = _reader.Lock(refKey);
            var locked = lockData is { HasLockData: true } data && data.Kind != LockKind.None;
            var title = _reader.Name(baseKey);
            if (_reader.ContainerItems(baseKey) is not { } items) return null;
            var stacks = Expand(Runs(items), refKey);
            return new ContainerSetup(string.IsNullOrWhiteSpace(title) ? _reader.EditorId(baseKey) ?? baseKey : title, owned, locked, stacks, owned && owner is { } who ? who : null);
        }
        catch (Exception e) when (e is RadicleException or InvalidOperationException)
        {
            return null;
        }
    }

    internal IReadOnlyList<InventoryStack> Expand(IEnumerable<InventoryStack> runs, string refKey)
    {
        _activeRefKey = refKey;
        try { return ContainerContents.Expand(runs, refKey, IsLeveled, Pick); }
        finally { _activeRefKey = null; }
    }

    internal static List<InventoryStack> Runs(IEnumerable<ItemAmount> rows)
    {
        var result = new List<InventoryStack>();
        foreach (var row in rows)
        {
            if (result.Count >= MaxItemRuns) break;
            result.Add(new InventoryStack(RecordKey.Format(row.Item), row.Count));
        }
        return result;
    }

    internal static List<InventoryStack> Runs(IEnumerable<InventoryStack> rows) =>
        rows.Take(MaxItemRuns).ToList();

    private bool IsLeveled(string id) => _reader.Signature(id) is "LVLI" or "LVLN";

    private IReadOnlyList<InventoryStack> PickThroughService(string listId, int count, ulong seed)
    {
        var bare = StripDeathSuffix(_activeRefKey ?? string.Empty);
        var entries = _leveled!.ResolveItems(listId, count, seed, (int)_playerLevel, bare, _gameHours?.Invoke() ?? 0);
        return entries.Select(entry => new InventoryStack(entry.FormKey, entry.Count)).ToList();
    }

    private static string StripDeathSuffix(string refKey) =>
        refKey.EndsWith(RadicleNpcInventoryRecords.DeathSeedSuffix, StringComparison.OrdinalIgnoreCase)
            ? refKey[..^RadicleNpcInventoryRecords.DeathSeedSuffix.Length]
            : refKey;

    private IReadOnlyList<InventoryStack> Pick(string listId, int count, ulong seed) =>
        _leveled is not null
            ? PickThroughService(listId, count, seed)
            : _reader.LeveledPick(listId, _playerLevel, seed, count) ?? [];

    private static FormKey? OwnerOf(string? ownerKey) =>
        ownerKey is { } key && RecordKey.TryParse(key, out var plugin, out var local) ? new FormKey(plugin, local) : null;

    private (string? Owner, int? Rank) EffectiveOwner(string? ownerKey, int? rank, string refKey) =>
        ownerKey is not null ? (ownerKey, rank) : CellOwnerOf(refKey);

    private (string? Owner, int? Rank) CellOwnerOf(string refKey)
    {
        try
        {
            if (_reader.CellOf(refKey) is not { } cell || _reader.CellOwner(cell) is not { } owner) return ((string?)null, (int?)null);
            return (owner.OwnerKey, owner.Rank);
        }
        catch (RadicleException) { return ((string?)null, (int?)null); }
    }

    private bool OwnerAllows(FormKey owner, int rank)
    {
        try { return _ownerAllows?.Invoke(owner, rank) == true; }
        catch (RadicleException) { return false; }
    }
}

public static class ContainerOwnership
{
    public static (FormKey? Owner, int? Rank) Effective(FormKey? owner, int? rank, Func<CellOwner?> cell) =>
        owner is not null ? (owner, rank) : cell() is { } inherited ? (inherited.Owner, inherited.Rank) : (null, rank);

    public static bool IsTheft(FormKey? owner, bool? noCrime, int? factionRank, Func<FormKey, int, bool>? ownerAllows) =>
        owner is { } who && noCrime != true && ownerAllows?.Invoke(who, factionRank ?? 0) != true;
}

public sealed class RadicleNpcInventoryRecords : IActorRecords
{
    public const string DeathSeedSuffix = "|death";

    private readonly IRecordReader _reader;
    private readonly RadicleContainerRecords _containers;
    private readonly uint _playerLevel;
    private readonly bool _dead;
    private readonly ILeveledSpawnService? _leveled;
    private readonly Func<double>? _gameHours;

    public RadicleNpcInventoryRecords(IRecordReader reader, uint playerLevel, bool dead = false)
        : this(reader, playerLevel, dead, null, null)
    {
    }

    public RadicleNpcInventoryRecords(IRecordReader reader, uint playerLevel, bool dead, ILeveledSpawnService? leveled, Func<double>? gameHours)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
        _playerLevel = Math.Max(1u, playerLevel);
        _dead = dead;
        _leveled = leveled;
        _gameHours = gameHours;
        _containers = new RadicleContainerRecords(reader, playerLevel, null, leveled, gameHours);
    }

    public RadicleNpcInventoryRecords(IRecordSource source, uint playerLevel, bool dead = false)
        : this(ReaderOf(source), playerLevel, dead, null, null)
    {
    }

    public RadicleNpcInventoryRecords(IRecordSource source, uint playerLevel, bool dead, ILeveledSpawnService? leveled, Func<double>? gameHours)
        : this(ReaderOf(source), playerLevel, dead, leveled, gameHours)
    {
    }

    private static IRecordReader ReaderOf(IRecordSource? source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new RadicleRecordReader(source);
    }

    public ActorSetup? Read(string refKey, string baseKey)
    {
        try
        {
            if (_reader.Signature(baseKey) != "NPC_") return null;
            var name = _reader.Name(baseKey);
            var title = string.IsNullOrWhiteSpace(name) ? _reader.EditorId(baseKey) ?? baseKey : name;
            NpcLootRuns? plan;
            try { plan = NpcLootPlan.Plan(baseKey, _reader, InventorySource, OwnRows); }
            catch (Exception e) when (e is RadicleException or InvalidOperationException) { plan = null; }
            if (plan is null) return new ActorSetup(title, false, Array.Empty<InventoryStack>(), false);
            var carried = _containers.Expand(plan.Carried, refKey);
            if (!_dead) return new ActorSetup(title, false, carried);
            var worn = _containers.Expand(plan.Worn, refKey);
            var death = plan.DeathItem is { } list ? new RadicleContainerRecords(_reader, DeathRollLevel(baseKey), null, _leveled, _gameHours).Expand([new InventoryStack(list, 1)], refKey + DeathSeedSuffix) : Array.Empty<InventoryStack>();
            return new ActorSetup(title, false, carried, true, NpcLootPlan.Merge(worn, death));
        }
        catch (RadicleException)
        {
            return null;
        }
    }

    private string? InventorySource(string npcKey)
    {
        if (_reader.NpcTemplateSource(npcKey) is not { } source) return null;
        return ChooseSource(npcKey, source.Reason, source.SourceKey);
    }

    internal static string? ChooseSource(string npcKey, NpcTemplateReason reason, string? sourceKey) =>
        reason is NpcTemplateReason.Own or NpcTemplateReason.TemplateNpc or NpcTemplateReason.NoLink ? sourceKey :
        reason is NpcTemplateReason.LeveledList or NpcTemplateReason.NotNpc ? npcKey :
        null;

    private IReadOnlyList<InventoryStack>? OwnRows(string npcKey) =>
        RecordRows.NpcItems(_reader, npcKey) is { } rows ? Runs(rows) : null;

    private uint DeathRollLevel(string npcKey)
    {
        try
        {
            if (_reader.ActorLevel(npcKey, _playerLevel) is not { } level) return _playerLevel;
            return DeathRollLevel(level.Level, level.Reason, _playerLevel);
        }
        catch (RadicleException) { return _playerLevel; }
    }

    internal static uint DeathRollLevel(uint level, LevelReason reason, uint playerLevel) =>
        reason == LevelReason.Fixed && level > 0 ? level : Math.Max(1u, playerLevel);

    internal static List<InventoryStack> Runs(IEnumerable<InventoryStack> rows)
    {
        var result = new List<InventoryStack>();
        foreach (var row in rows)
        {
            if (row.Count <= 0) continue;
            result.Add(row);
            if (result.Count >= RadicleContainerRecords.MaxItemRuns) break;
        }
        return result;
    }
}

public sealed class RadicleVendorLookup : IVendorRecords
{
    public const string Master = "Fallout4.esm";
    public const string MerchantContainerPath = "FACT\\MerchantContainer";

    public static readonly IReadOnlyList<string> KeywordEditorIds =
        ["VendorContainerKeyword01", "VendorContainerKeyword02", "VendorContainerKeyword03", "VendorContainerKeyword04", "VendorContainerKeyword05", "VendorContainerKeyword06"];

    public static readonly IReadOnlyList<uint> VendorKeywordIds = [0x10FCD1, 0x1102EE, 0x1102EF, 0x1102FD, 0x1BBC94, 0x2269A0];

    public static readonly IReadOnlySet<string> Keywords = BuildKeywords();

    private static HashSet<string> BuildKeywords()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < VendorKeywordIds.Count; i++)
            set.Add(RecordKey.Format(Master, VendorKeywordIds[i]));
        return set;
    }

    private readonly IRecordReader _reader;
    private IReadOnlySet<string>? _keywords;

    public RadicleVendorLookup(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public RadicleVendorLookup(IRecordSource source)
        : this(ReaderOf(source))
    {
    }

    private static IRecordReader ReaderOf(IRecordSource? source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new RadicleRecordReader(source);
    }

    public IReadOnlySet<string> VendorKeywords => _keywords ??= ResolveKeywords(_reader);

    internal static IReadOnlySet<string> ResolveKeywords(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var editorId in KeywordEditorIds)
                if (reader.FindEditorId(editorId, "KYWD") is { } key) found.Add(key);
        }
        catch (RadicleException) { return Keywords; }
        return found.Count == KeywordEditorIds.Count ? found : Keywords;
    }

    public IEnumerable<(string Keyword, string Reference)> LinkedRefs(string npcRefKey) => RecordRows.LinkedRefs(_reader, npcRefKey);

    public IEnumerable<string?> FactionChests(string npcBaseKey) => Chests(_reader, npcBaseKey);

    internal static List<string> Chests(IRecordReader reader, string npcBaseKey)
    {
        var chests = new List<string>();
        if (reader.List(npcBaseKey, "NPC_\\Faction") is not { } factions) return chests;
        foreach (var text in factions)
        {
            if (RecordRows.Format(text) is not { } faction) return [];
            if (RecordRows.Link(reader, faction, MerchantContainerPath) is { } chest) chests.Add(chest);
        }
        return chests;
    }
}

public sealed class RadicleVendorRecords : IActorRecords
{
    private const string PlacedBasePath = "REFR\\Base";

    private readonly IRecordReader _reader;

    public RadicleVendorRecords(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public RadicleVendorRecords(IRecordSource source)
        : this(ReaderOf(source))
    {
    }

    private static IRecordReader ReaderOf(IRecordSource? source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new RadicleRecordReader(source);
    }

    public ActorSetup? Read(string refKey, string baseKey)
    {
        try
        {
            if (_reader.Signature(baseKey) is null) return null;
            var name = _reader.Name(baseKey);
            return new ActorSetup(string.IsNullOrWhiteSpace(name) ? _reader.EditorId(baseKey) ?? baseKey : name, true, []);
        }
        catch (RadicleException)
        {
            return null;
        }
    }

    public string? ChestBaseKey(string chestRefKey) => RecordRows.Link(_reader, chestRefKey, PlacedBasePath);
}

public interface IVendorRecords
{
    IReadOnlySet<string> VendorKeywords { get; }
    IEnumerable<(string Keyword, string Reference)> LinkedRefs(string npcRefKey);
    IEnumerable<string?> FactionChests(string npcBaseKey);
}
