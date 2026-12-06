using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using LevelReason = Radicle.Interop.Native.LevelReason;
using LockKind = Radicle.Interop.Native.LockKind;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCommonwealth.Services.Ui.Records;

public sealed class RadicleContainerRecords : IContainerRecords
{
    public const int MaxItemRuns = NpcLootPlan.MaxItemRuns;

    private readonly IRecordSource _source;
    private readonly uint _playerLevel;
    private readonly Func<FormKey, int, bool>? _ownerAllows;

    public RadicleContainerRecords(IRecordSource source, uint playerLevel, Func<FormKey, int, bool>? ownerAllows = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _playerLevel = Math.Max(1u, playerLevel);
        _ownerAllows = ownerAllows;
    }

    public RadicleContainerRecords(RadicleEnvironment env, StringTables strings, uint playerLevel, Func<FormKey, int, bool>? ownerAllows = null)
        : this(new PairRecordSource(env, strings), playerLevel, ownerAllows)
    {
    }

    private RadicleEnvironment _env => _source.Environment;

    private StringTables _strings => _source.Strings;

    public ContainerSetup? Read(string refKey, string baseKey)
    {
        try
        {
            if (Find(refKey) is not { } placed || Find(baseKey) is not { } cont || _env.Info(cont).Signature != "CONT") return null;
            var reference = _env.PlacedReference(placed);
            var (owner, rank) = ContainerOwnership.Effective(reference.Owner, reference.FactionRank, () => CellOwnerOf(placed));
            var owned = ContainerOwnership.IsTheft(owner, reference.NoCrime, rank, OwnerAllows);
            var lockData = _env.Lock(placed);
            var locked = lockData.HasLockData && lockData.Kind != LockKind.None;
            var info = _env.Info(cont);
            var definition = _env.ContainerDefinition(cont, _strings);
            var title = definition.FullName.Text is { Length: > 0 } name ? name : info.NameText;
            var stacks = Expand(Runs(definition.Items), refKey);
            return new ContainerSetup(string.IsNullOrWhiteSpace(title) ? info.EditorId ?? baseKey : title, owned, locked, stacks, owned && owner is { } who ? RecordKey.Format(who) : null);
        }
        catch (Exception e) when (e is RadicleException or InvalidOperationException)
        {
            return null;
        }
    }

    internal IReadOnlyList<InventoryStack> Expand(IEnumerable<InventoryStack> runs, string refKey) =>
        ContainerContents.Expand(runs, refKey, IsLeveled, Pick);

    internal static List<InventoryStack> Runs(IEnumerable<ItemAmount> rows) =>
        rows.Take(MaxItemRuns).Select(row => new InventoryStack(RecordKey.Format(row.Item), row.Count)).ToList();

    private bool IsLeveled(string id) => Find(id) is { } record && _env.Info(record).Signature == "LVLI";

    private IReadOnlyList<InventoryStack> Pick(string listId, int count, ulong seed)
    {
        if (!RecordKey.TryParse(listId, out var plugin, out var local)) return [];
        var outcome = _env.LeveledPickCount(new FormKey(plugin, local), _playerLevel, seed, (uint)Math.Clamp(count, 1, 32767));
        if (outcome.Reason != LeveledPickReason.Picked) return [];
        var rows = outcome.EntryCounts.Count == outcome.Entries.Count;
        var entries = new List<(string Key, int Row)>(outcome.Entries.Count);
        for (var i = 0; i < outcome.Entries.Count; i++) entries.Add((RecordKey.Format(outcome.Entries[i]), rows ? outcome.EntryCounts[i] : 1));
        return ContainerContents.Stacks(entries, outcome.Multiplier);
    }

    private CellOwner? CellOwnerOf(Record placed)
    {
        try { return _env.Container(placed).Cell is { } cell && _env.Winner(cell) is { } record ? CellOwnership.Read(_env, record) : null; }
        catch (RadicleException) { return null; }
    }

    private bool OwnerAllows(FormKey owner, int rank)
    {
        try { return _ownerAllows?.Invoke(owner, rank) == true; }
        catch (RadicleException) { return false; }
    }

    private Record? Find(string id) =>
        RecordKey.TryParse(id, out var plugin, out var local) ? _env.Winner(new FormKey(plugin, local)) : null;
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

    private readonly IRecordSource _source;
    private readonly IRecordReader _reader;
    private readonly RadicleContainerRecords _containers;
    private readonly uint _playerLevel;
    private readonly bool _dead;

    public RadicleNpcInventoryRecords(IRecordSource source, uint playerLevel, bool dead = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _reader = new RadicleRecordReader(source);
        _playerLevel = Math.Max(1u, playerLevel);
        _dead = dead;
        _containers = new RadicleContainerRecords(source, playerLevel);
    }

    public RadicleNpcInventoryRecords(RadicleEnvironment env, StringTables strings, uint playerLevel, bool dead = false)
        : this(new PairRecordSource(env, strings), playerLevel, dead)
    {
    }

    private RadicleEnvironment _env => _source.Environment;

    private StringTables _strings => _source.Strings;

    public ActorSetup? Read(string refKey, string baseKey)
    {
        try
        {
            if (!RecordKey.TryParse(baseKey, out var plugin, out var local) || _env.Winner(new FormKey(plugin, local)) is not { } npc) return null;
            var info = _env.Info(npc);
            if (info.Signature != "NPC_") return null;
            var name = _strings.ResolveName(npc) is { } bytes ? RadicleRecordReader.DecodeName(bytes) : info.NameText;
            var title = string.IsNullOrWhiteSpace(name) ? info.EditorId ?? baseKey : name;
            NpcLootRuns? plan;
            try { plan = NpcLootPlan.Plan(baseKey, _reader, InventorySource, OwnRows); }
            catch (Exception e) when (e is RadicleException or InvalidOperationException) { plan = null; }
            if (plan is null) return new ActorSetup(title, false, Array.Empty<InventoryStack>(), false);
            var carried = _containers.Expand(plan.Carried, refKey);
            if (!_dead) return new ActorSetup(title, false, carried);
            var worn = _containers.Expand(plan.Worn, refKey);
            var death = plan.DeathItem is { } list ? new RadicleContainerRecords(_source, DeathRollLevel(npc)).Expand([new InventoryStack(list, 1)], refKey + DeathSeedSuffix) : Array.Empty<InventoryStack>();
            return new ActorSetup(title, false, carried, true, NpcLootPlan.Merge(worn, death));
        }
        catch (RadicleException)
        {
            return null;
        }
    }

    private string? InventorySource(string npcKey)
    {
        if (!RecordKey.TryParse(npcKey, out var plugin, out var local) || _env.Winner(new FormKey(plugin, local)) is not { } record) return null;
        var source = _env.NpcTemplateSource(record, NpcTemplateSlot.Inventory);
        return ChooseSource(npcKey, source.Reason, RecordKey.Format(source.Source));
    }

    internal static string? ChooseSource(string npcKey, NpcTemplateReason reason, string? sourceKey) => reason switch
    {
        NpcTemplateReason.Own or NpcTemplateReason.TemplateNpc or NpcTemplateReason.NoLink => sourceKey,
        NpcTemplateReason.LeveledList or NpcTemplateReason.NotNpc => npcKey,
        _ => null,
    };

    private IReadOnlyList<InventoryStack>? OwnRows(string npcKey) =>
        RecordRows.NpcItems(_reader, npcKey) is { } rows ? Runs(rows) : null;

    private uint DeathRollLevel(Record npc)
    {
        try
        {
            var level = _env.ActorLevelForSpawn(npc, _playerLevel, 0);
            return DeathRollLevel(level.Level, level.Reason, _playerLevel);
        }
        catch (RadicleException) { return _playerLevel; }
    }

    internal static uint DeathRollLevel(uint level, LevelReason reason, uint playerLevel) =>
        reason == LevelReason.Fixed && level > 0 ? level : Math.Max(1u, playerLevel);

    internal static List<InventoryStack> Runs(IEnumerable<InventoryStack> rows) =>
        rows.Where(row => row.Count > 0).Take(RadicleContainerRecords.MaxItemRuns).ToList();
}

public sealed class RadicleVendorLookup : IVendorRecords
{
    public const string Master = "Fallout4.esm";
    public const string MerchantContainerPath = "FACT\\MerchantContainer";

    public static readonly IReadOnlyList<string> KeywordEditorIds =
        ["VendorContainerKeyword01", "VendorContainerKeyword02", "VendorContainerKeyword03", "VendorContainerKeyword04", "VendorContainerKeyword05", "VendorContainerKeyword06"];

    public static readonly IReadOnlyList<uint> VendorKeywordIds = [0x10FCD1, 0x1102EE, 0x1102EF, 0x1102FD, 0x1BBC94, 0x2269A0];

    public static readonly IReadOnlySet<string> Keywords =
        VendorKeywordIds.Select(id => RecordKey.Format(Master, id)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private readonly IRecordReader _reader;
    private readonly IRecordSource _source;
    private IReadOnlySet<string>? _keywords;

    public RadicleVendorLookup(IRecordSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _reader = new RadicleRecordReader(source);
    }

    public IReadOnlySet<string> VendorKeywords => _keywords ??= ResolveKeywords(_source.Environment);

    internal static IReadOnlySet<string> ResolveKeywords(RadicleEnvironment env)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var editorId in KeywordEditorIds)
                if (env.FindEditorId(editorId, "KYWD") is { } record) found.Add(RecordKey.Format(env.Info(record).FormKey));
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

    private readonly IRecordSource _source;
    private readonly IRecordReader _reader;

    public RadicleVendorRecords(IRecordSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _reader = new RadicleRecordReader(source);
    }

    public RadicleVendorRecords(RadicleEnvironment env, StringTables strings)
        : this(new PairRecordSource(env, strings))
    {
    }

    private RadicleEnvironment _env => _source.Environment;

    private StringTables _strings => _source.Strings;

    public ActorSetup? Read(string refKey, string baseKey)
    {
        try
        {
            if (Find(baseKey) is not { } npc) return null;
            var info = _env.Info(npc);
            var name = _strings.ResolveName(npc) is { } bytes ? RadicleRecordReader.DecodeName(bytes) : info.NameText;
            return new ActorSetup(string.IsNullOrWhiteSpace(name) ? info.EditorId ?? baseKey : name, true, []);
        }
        catch (RadicleException)
        {
            return null;
        }
    }

    public string? ChestBaseKey(string chestRefKey) => RecordRows.Link(_reader, chestRefKey, PlacedBasePath);

    private Record? Find(string id) =>
        RecordKey.TryParse(id, out var plugin, out var local) ? _env.Winner(new FormKey(plugin, local)) : null;
}

public interface IVendorRecords
{
    IReadOnlySet<string> VendorKeywords { get; }
    IEnumerable<(string Keyword, string Reference)> LinkedRefs(string npcRefKey);
    IEnumerable<string?> FactionChests(string npcBaseKey);
}
