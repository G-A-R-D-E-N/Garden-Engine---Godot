using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Ui.Trade
{

public sealed record ActorSetup(string Name, bool Alive, IReadOnlyList<InventoryStack> Stacks, bool Complete = true, IReadOnlyList<InventoryStack>? DeathStacks = null);

public interface IActorRecords
{
    ActorSetup? Read(string refKey, string baseKey);
}

public static class ContainerContents
{
    public static ulong SeedOf(string refKey)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in refKey)
            hash = (hash ^ char.ToUpperInvariant(c)) * 1099511628211UL;
        return hash;
    }

    public static IReadOnlyList<InventoryStack> Expand(
        IEnumerable<InventoryStack> items, string refKey, Func<string, bool> isLeveled,
        Func<string, int, ulong, IReadOnlyList<InventoryStack>> pick)
    {
        var seed = SeedOf(refKey);
        var order = new List<string>();
        var totals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Add(InventoryStack stack)
        {
            if (stack.Count <= 0 || string.IsNullOrWhiteSpace(stack.Id)) return;
            if (!totals.TryAdd(stack.Id, stack.Count)) totals[stack.Id] += stack.Count;
            else order.Add(stack.Id);
        }
        foreach (var item in items)
        {
            if (item.Count <= 0) continue;
            if (!isLeveled(item.Id)) Add(item);
            else foreach (var rolled in pick(item.Id, item.Count, seed)) Add(rolled);
        }
        return order.ConvertAll(id => new InventoryStack(id, totals[id]));
    }

    public static IReadOnlyList<InventoryStack> Stacks(IReadOnlyList<(string Key, int Row)> entries, uint multiplier)
    {
        var stacks = new List<InventoryStack>(entries.Count);
        foreach (var (key, row) in entries)
            if (row > 0) stacks.Add(new InventoryStack(key, (int)Math.Min((long)row * multiplier, int.MaxValue)));
        return stacks;
    }
}

public sealed record WeaponSave(string Key, int Clip, bool Drawn, ItemState Item);

public sealed class ItemState : IEquatable<ItemState>
{
    public const double FullCondition = 1;

    public static ItemState Plain { get; } = new([]);

    public ItemState(IEnumerable<string> mods, double condition = FullCondition, int rank = 0)
    {
        Mods = mods.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (Mods.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Mods.Count) throw new ArgumentException("duplicate mod", nameof(mods));
        if (!double.IsFinite(condition) || condition < 0 || condition > FullCondition) throw new ArgumentOutOfRangeException(nameof(condition));
        if (rank < 0) throw new ArgumentOutOfRangeException(nameof(rank));
        Condition = condition;
        Rank = rank;
    }

    public IReadOnlyList<string> Mods { get; }

    public double Condition { get; }

    public int Rank { get; }

    public bool IsPlain => Mods.Count == 0 && Condition == FullCondition && Rank == 0;

    public bool Has(string mod) => Mods.Contains(mod, StringComparer.OrdinalIgnoreCase);

    public ItemState With(string mod) => new(Mods.Append(mod), Condition, Rank);

    public ItemState Without(string mod) => new(Mods.Where(held => !string.Equals(held, mod, StringComparison.OrdinalIgnoreCase)), Condition, Rank);

    public ItemState WithCondition(double condition) => new(Mods, condition, Rank);

    public ItemState WithRank(int rank) => new(Mods, Condition, rank);

    public bool Equals(ItemState? other) =>
        other is not null && Condition == other.Condition && Rank == other.Rank
        && Mods.SequenceEqual(other.Mods, StringComparer.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => Equals(obj as ItemState);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Condition);
        hash.Add(Rank);
        foreach (var mod in Mods) hash.Add(mod, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }
}

public sealed record ItemEntry(string Id, ItemState State, int Count);

public sealed record NpcLootRuns(IReadOnlyList<InventoryStack> Carried, IReadOnlyList<InventoryStack> Worn, string? DeathItem);

public static class NpcLootPlan
{
    public const int MaxItemRuns = 4096;
    public const string DefaultOutfitLink = "DOFT";
    public const string DeathItemLink = "INAM";
    public const string OutfitItemsLink = "INAM";

    public static NpcLootRuns? Plan(
        string npc, IRecordReader reader, Func<string, string?> inventorySource, Func<string, IReadOnlyList<InventoryStack>?> ownRows)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(inventorySource);
        ArgumentNullException.ThrowIfNull(ownRows);
        if (inventorySource(npc) is not { } source || ownRows(source) is not { } carried) return null;
        return new NpcLootRuns(carried, Outfit(reader, source), First(reader, npc, DeathItemLink));
    }

    internal static IReadOnlyList<InventoryStack> Outfit(IRecordReader reader, string source)
    {
        if (First(reader, source, DefaultOutfitLink) is not { } outfit || reader.Signature(outfit) != "OTFT") return [];
        return reader.FormLinks(outfit, OutfitItemsLink).Take(MaxItemRuns).Select(item => new InventoryStack(item, 1)).ToList();
    }

    private static string? First(IRecordReader reader, string id, string subrecord) => reader.FormLinks(id, subrecord) is { Count: > 0 } links ? links[0] : null;

    public static IReadOnlyList<InventoryStack> Merge(params IEnumerable<InventoryStack>[] parts) =>
        ContainerContents.Expand(parts.SelectMany(part => part), string.Empty, _ => false, (_, _, _) => []);
}

public sealed record ContainerSetup(string Title, bool Owned, bool Locked, IReadOnlyList<InventoryStack> Stacks, string? Owner = null);

public interface IContainerRecords
{
    ContainerSetup? Read(string refKey, string baseKey);
}

public sealed class PlayerItems
{
    private readonly List<ItemEntry> _entries = new();

    public static PlayerItems Current { get; } = new();

    public IReadOnlyList<ItemEntry> Entries => _entries;

    public int Revision { get; private set; }

    public IReadOnlyList<InventoryStack> Stacks =>
        _entries.GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => new InventoryStack(g.First().Id, (int)Math.Min(g.Sum(e => (long)e.Count), int.MaxValue))).ToArray();

    public int CountOf(string id) => (int)Math.Min(CountAll(id), int.MaxValue);

    public int CountOf(string id, ItemState state) => _entries.FirstOrDefault(e => Same(e.Id, id) && e.State.Equals(state))?.Count ?? 0;

    private long CountAll(string id) => _entries.Where(e => Same(e.Id, id)).Sum(e => (long)e.Count);

    public Func<string, ItemState>? DefaultState { get; set; }

    public ItemState NewState(string id) => DefaultState?.Invoke(id) ?? ItemState.Plain;

    public bool CanAdd(string id, ItemState state, long count) => count >= 0 && count <= int.MaxValue - CountAll(id);

    public void Add(string id, int count) => Add(id, count > 0 ? NewState(id) : ItemState.Plain, count);

    public void Add(string id, ItemState state, int count)
    {
        if (count <= 0) return;
        var at = _entries.FindIndex(e => Same(e.Id, id) && e.State.Equals(state));
        if (at < 0) _entries.Add(new ItemEntry(id, state, count));
        else _entries[at] = _entries[at] with { Count = (int)Math.Min((long)_entries[at].Count + count, int.MaxValue) };
        Revision++;
    }

    public bool Remove(string id, int count) => MoveTo(null, id, count);

    public bool Remove(string id, long count) => MoveEntries(null, id, count);

    public bool MoveTo(PlayerItems? target, string id, int count) => MoveEntries(target, id, count);

    private bool MoveEntries(PlayerItems? target, string id, long count)
    {
        var owned = _entries.Where(e => Same(e.Id, id)).Sum(e => (long)e.Count);
        if (count <= 0 || owned < count) return false;
        if (target is not null && count > int.MaxValue - target.CountAll(id)) return false;
        var entries = _entries.Where(e => Same(e.Id, id)).OrderBy(e => e.State.IsPlain ? 0 : 1).ToArray();
        foreach (var entry in entries)
        {
            var take = (int)Math.Min(count, entry.Count);
            Remove(id, entry.State, take);
            target?.Add(id, entry.State, take);
            if ((count -= take) == 0) break;
        }
        return true;
    }

    public bool Remove(string id, ItemState state, int count)
    {
        var at = _entries.FindIndex(e => Same(e.Id, id) && e.State.Equals(state));
        if (count <= 0 || at < 0 || _entries[at].Count < count) return false;
        if (_entries[at].Count == count) _entries.RemoveAt(at);
        else _entries[at] = _entries[at] with { Count = _entries[at].Count - count };
        Revision++;
        return true;
    }

    public bool Transform(string id, ItemState from, ItemState to)
    {
        var at = _entries.FindIndex(e => Same(e.Id, id) && e.State.Equals(from));
        if (at < 0) return false;
        Remove(id, from, 1);
        Add(id, to, 1);
        return true;
    }

    public void Clear()
    {
        _entries.Clear();
        Revision++;
    }

    public void Replace(IEnumerable<InventoryStack> stacks) =>
        ReplaceEntries(stacks.Select(stack => new ItemEntry(stack.Id, ItemState.Plain, stack.Count)));

    public void ReplaceEntries(IEnumerable<ItemEntry> entries)
    {
        Clear();
        foreach (var entry in entries) Add(entry.Id, entry.State, entry.Count);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using OpenCommonwealth.Services.Ui.Trade;

public sealed record EquippedArmor(string Id, ItemState State, uint Mask);
}
