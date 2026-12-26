using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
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
        : this(new RadicleRecordReader(source), playerLevel, ownerAllows, null, null)
    {
    }

    public RadicleContainerRecords(IRecordSource source, uint playerLevel, Func<FormKey, int, bool>? ownerAllows, ILeveledSpawnService? leveled, Func<double>? gameHours)
        : this(new RadicleRecordReader(source), playerLevel, ownerAllows, leveled, gameHours)
    {
    }

    public ContainerSetup? Read(string refKey, string baseKey)
    {
        try
        {
            if (_reader.Signature(refKey) is null || _reader.Signature(baseKey) != "CONT") return null;
            if (OwnershipOf(refKey) is not var (owned, owner)) return null;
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

    public bool? IsOwned(string refKey)
    {
        try { return OwnershipOf(refKey) is var (owned, _) ? owned : null; }
        catch (Exception e) when (e is RadicleException or InvalidOperationException) { return null; }
    }

    private (bool Owned, string? Owner)? OwnershipOf(string refKey)
    {
        if (_reader.Ownership(refKey) is not { } reference) return null;
        var (owner, rank) = EffectiveOwner(reference.OwnerKey, reference.Rank, refKey);
        var noCrime = reference.NoCrime;
        if (ReferenceOverrides.Current.TryGetOwner(refKey, out var held)) (owner, rank, noCrime) = (held.Owner, 0, held.NoCrime);
        return (ContainerOwnership.IsTheft(OwnerOf(owner), noCrime, rank, OwnerAllows), owner);
    }

    internal bool IgnoreZone { get; init; }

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
        var bare = IgnoreZone ? null : StripDeathSuffix(_activeRefKey ?? string.Empty);
        var entries = _leveled!.ResolveItems(listId, count, seed, (int)_playerLevel, bare, _gameHours?.Invoke() ?? 0);
        return entries.Select(entry => new InventoryStack(
            entry.FormKey,
            entry.Count,
            entry.Owner,
            entry.Rank,
            entry.Condition,
            entry.FilterKeyword,
            entry.FilterKeywords,
            entry.OverrideName)).ToList();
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
    private const int MaxTemplateHops = 8;

    /* (LVLN key, placed ref key) to the NPC_ that reference rolled; null leaves a leveled template on the NPC_ own rows. */
    public static Func<string, string, string?>? LeveledTemplatePick { get; set; }

    public static Func<string, IReadOnlyList<string>?>? AliasDeathItems { get; set; }

    public static Func<IRecordReader, string, IReadOnlyList<string>>? LegendaryModTable { get; set; }

    public bool IncludeOutfitInLive { get; init; }

    public Func<string, bool>? SkipWornOnDeath { get; init; }

    public Func<string, string, bool>? IsOutfitWithheld { get; init; }

    private static readonly ConditionalWeakTable<IRecordReader, IReadOnlyList<string>> LegendaryModsCache = new();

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
        : this(new RadicleRecordReader(source), playerLevel, dead, null, null)
    {
    }

    public RadicleNpcInventoryRecords(IRecordSource source, uint playerLevel, bool dead, ILeveledSpawnService? leveled, Func<double>? gameHours)
        : this(new RadicleRecordReader(source), playerLevel, dead, leveled, gameHours)
    {
    }

    public DamageResistanceProfile? WornResistance(string refKey, string npcKey) =>
        InventorySource(npcKey, refKey) is { } source
            ? DamageResistanceRecords.OfArmors(_reader, _containers.Expand(NpcLootPlan.Outfit(_reader, source), refKey).Select(stack => stack.Id))
            : null;

    public (IReadOnlyList<InventoryStack> Carried, IReadOnlyList<InventoryStack> Outfit)? Loadout(string refKey, string baseKey)
    {
        try
        {
            if (_reader.Signature(baseKey) != "NPC_") return null;
            var failures = _reader.FailureCount;
            if (NpcLootPlan.Plan(baseKey, _reader, npc => InventorySource(npc, refKey), OwnRows) is not { } plan) return null;
            var carried = _containers.Expand(plan.Carried, refKey);
            var outfit = _containers.Expand(plan.Worn, refKey);
            return _reader.FailureCount == failures ? (carried, outfit) : null;
        }
        catch (Exception e) when (e is RadicleException or InvalidOperationException)
        {
            return null;
        }
    }

    public ActorSetup? Read(string refKey, string baseKey)
    {
        try
        {
            if (_reader.Signature(baseKey) != "NPC_") return null;
            var name = _reader.Name(baseKey);
            var title = string.IsNullOrWhiteSpace(name) ? _reader.EditorId(baseKey) ?? baseKey : name;
            NpcLootRuns? plan;
            try { plan = NpcLootPlan.Plan(baseKey, _reader, npc => InventorySource(npc, refKey), OwnRows); }
            catch (Exception e) when (e is RadicleException or InvalidOperationException) { plan = null; }
            var failures = _reader.FailureCount;
            if (plan is not null && ActorTemplateChoices.Current.Root(baseKey, refKey, NpcTemplateSlot.Traits) != baseKey)
                plan = plan with { DeathItem = TemplateOwner(_reader, baseKey, refKey, NpcTemplateSlot.Traits) is { } traits ? _reader.FormLinks(traits, NpcLootPlan.DeathItemLink).FirstOrDefault() : null };
            if (plan is null) return new ActorSetup(title, false, Array.Empty<InventoryStack>(), false);
            var carried = _containers.Expand(plan.Carried, refKey);
            if (!_dead)
            {
                if (!IncludeOutfitInLive) return new ActorSetup(title, false, carried);
                var liveWorn = FilterWithheldOutfit(_containers.Expand(plan.Worn, refKey), refKey);
                if (_reader.FailureCount != failures) return new ActorSetup(title, false, carried, false);
                return new ActorSetup(title, false, carried) { OutfitStacks = liveWorn };
            }
            var worn = _containers.Expand(plan.Worn, refKey);
            var deathWorn = SkipWornOnDeath?.Invoke(refKey) == true
                ? Array.Empty<InventoryStack>()
                : FilterWithheldOutfit(worn, refKey);
            var aliasLists = AliasDeathItems is { } aliasItems ? aliasItems(refKey) : Array.Empty<string>();
            if (aliasLists is null) return new ActorSetup(title, false, carried, false);
            var lists = new List<string>(aliasLists);
            if (plan.DeathItem is { } list) lists.Insert(0, list);
            var death = lists.Count > 0 ? DeathItems(baseKey, lists, refKey) : Array.Empty<InventoryStack>();
            var kit = CombatKit(baseKey, refKey, carried, worn, death);
            if (kit is null || _reader.FailureCount != failures) return new ActorSetup(title, false, carried, false);
            var merged = NpcLootPlan.Merge(deathWorn, death, kit);
            var (deathStacks, deathEntries) = ApplyLegendaryLoot(baseKey, refKey, merged);
            if (_reader.FailureCount != failures) return new ActorSetup(title, false, carried, false);
            return new ActorSetup(title, false, carried, true, deathStacks, deathEntries);
        }
        catch (RadicleException)
        {
            return null;
        }
    }

    private IReadOnlyList<InventoryStack> FilterWithheldOutfit(IReadOnlyList<InventoryStack> worn, string refKey)
    {
        if (IsOutfitWithheld is not { } withheld || worn.Count == 0) return worn;
        var filtered = new List<InventoryStack>(worn.Count);
        for (var i = 0; i < worn.Count; i++)
            if (!withheld(refKey, worn[i].Id)) filtered.Add(worn[i]);
        return filtered;
    }

    private static IReadOnlyList<string> DefaultLegendaryMods(IRecordReader reader)
    {
        if (LegendaryModsCache.TryGetValue(reader, out var cached)) return cached;
        var failuresBefore = reader.FailureCount;
        var winners = reader.Winners("OMOD");
        var found = new List<string>();
        for (var i = 0; i < winners.Count; i++)
        {
            var mod = winners[i];
            if (reader.RecordFlags(mod) is { } flags && (flags & DefaultItemMods.LegendaryModFlag) != 0)
                found.Add(mod);
        }
        var result = found.Count == 0 ? Array.Empty<string>() : found.ToArray();
        if (reader.FailureCount == failuresBefore)
            LegendaryModsCache.TryAdd(reader, result);
        return result;
    }

    private (IReadOnlyList<InventoryStack> Stacks, IReadOnlyList<ItemEntry>? Entries) ApplyLegendaryLoot(
        string baseKey, string refKey, IReadOnlyList<InventoryStack> merged)
    {
        if (!LegendaryTemplates.IsLegendary(_reader, baseKey, refKey)) return (merged, null);
        var candidates = LegendaryModTable is { } table ? table(_reader, refKey) : DefaultLegendaryMods(_reader);
        if (candidates is null || candidates.Count == 0) return (merged, null);
        var defaultMods = new DefaultItemMods();
        for (var i = 0; i < merged.Count; i++)
        {
            var stack = merged[i];
            if (stack.Count <= 0 || _reader.Signature(stack.Id) is not ("WEAP" or "ARMO")) continue;
            if (!defaultMods.TryForLegendary(_reader, stack.Id, candidates, out var modded)) continue;
            var remaining = new List<InventoryStack>(merged.Count);
            for (var j = 0; j < merged.Count; j++)
            {
                if (j == i)
                {
                    if (stack.Count > 1) remaining.Add(new InventoryStack(stack.Id, stack.Count - 1));
                }
                else remaining.Add(merged[j]);
            }
            return (remaining, [new ItemEntry(stack.Id, modded, 1)]);
        }
        return (merged, null);
    }

    private IReadOnlyList<InventoryStack>? CombatKit(string npcKey, string refKey, params IEnumerable<InventoryStack>[] present)
    {
        try { return ObjectTemplateWeapons.CorpseKit(_reader, npcKey, refKey, present.SelectMany(part => part)); }
        catch (Exception e) when (e is RadicleException or InvalidOperationException)
        {
            Trace.TraceWarning($"RadicleInventoryLookup corpse kit for {npcKey} unavailable: {e.Message}");
            return null;
        }
    }

    private string? InventorySource(string npcKey, string refKey) => TemplateOwner(_reader, npcKey, refKey, NpcTemplateSlot.Inventory);

    internal static string? TemplateOwner(IRecordReader reader, string npcKey, string refKey, NpcTemplateSlot slot)
    {
        var current = ActorTemplateChoices.Current.Root(npcKey, refKey, slot);
        for (var hop = 0; hop < MaxTemplateHops; hop++)
        {
            if (reader.NpcTemplateSource(current, slot) is not { } source) return null;
            if (source.Reason != NpcTemplateReason.LeveledList
                || reader.NpcTemplateList(current, slot.ToString()) is not { } list
                || LeveledTemplatePick?.Invoke(list, refKey) is not { } picked || picked == current)
                return ChooseSource(current, source.Reason, source.SourceKey);
            current = picked;
        }
        return npcKey;
    }

    internal static string? ChooseSource(string npcKey, NpcTemplateReason reason, string? sourceKey) =>
        reason is NpcTemplateReason.Own or NpcTemplateReason.TemplateNpc or NpcTemplateReason.NoLink ? sourceKey :
        reason is NpcTemplateReason.LeveledList or NpcTemplateReason.NotNpc ? npcKey :
        null;

    private IReadOnlyList<InventoryStack>? OwnRows(string npcKey) =>
        RecordRows.NpcItems(_reader, npcKey) is { } rows ? Runs(rows) : null;

    private IReadOnlyList<InventoryStack> DeathItems(string npcKey, IReadOnlyList<string> lists, string refKey)
    {
        var (level, isFixed) = DeathLevel(npcKey);
        return new RadicleContainerRecords(_reader, level, null, _leveled, _gameHours) { IgnoreZone = isFixed }
            .Expand(lists.Select(item => new InventoryStack(item, 1)), refKey + DeathSeedSuffix);
    }

    private (uint Level, bool Fixed) DeathLevel(string npcKey)
    {
        try
        {
            return _reader.ActorLevel(npcKey, _playerLevel) is { } actor
                ? (DeathRollLevel(actor.Level, actor.Reason, _playerLevel), actor.Reason == LevelReason.Fixed && actor.Level > 0)
                : (_playerLevel, false);
        }
        catch (RadicleException)
        {
            return (_playerLevel, false);
        }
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
    public const string MerchantContainerPath = "FACT\\MerchantContainer";

    public static readonly IReadOnlyList<string> KeywordEditorIds =
        ["VendorContainerKeyword01", "VendorContainerKeyword02", "VendorContainerKeyword03", "VendorContainerKeyword04", "VendorContainerKeyword05", "VendorContainerKeyword06"];

    private readonly IRecordReader _reader;
    private IReadOnlySet<string>? _keywords;

    public RadicleVendorLookup(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public RadicleVendorLookup(IRecordSource source)
        : this(new RadicleRecordReader(source))
    {
    }

    public IReadOnlySet<string> VendorKeywords
    {
        get
        {
            if (_keywords is { } cached && cached.Count > 0) return cached;
            var resolved = ResolveKeywords(_reader);
            if (resolved.Count > 0) _keywords = resolved;
            return resolved;
        }
    }
    internal static IReadOnlySet<string> ResolveKeywords(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var editorId in KeywordEditorIds)
            {
                if (RecordKey.FormatNonZero(reader.FindEditorId(editorId, "KYWD")) is { } key) found.Add(key);
            }
        }
        catch (Exception e) when (e is RadicleException or InvalidOperationException)
        {
            Trace.TraceWarning($"RadicleVendorLookup vendor keywords failed to resolve ({e.GetType().Name}: {e.Message}); vendor chests unavailable until records load.");
            return EmptyKeywords();
        }
        if (found.Count == KeywordEditorIds.Count) return found;
        Trace.TraceWarning($"RadicleVendorLookup vendor keywords failed to resolve: {found.Count}/{KeywordEditorIds.Count} editor IDs found; vendor chests unavailable until records load.");
        return EmptyKeywords();
    }

    private static IReadOnlySet<string> EmptyKeywords() => new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
        : this(new RadicleRecordReader(source))
    {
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
