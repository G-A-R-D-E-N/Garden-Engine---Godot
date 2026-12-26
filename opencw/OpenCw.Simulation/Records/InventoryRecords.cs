using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Ui.Trade
{

public sealed record ActorSetup(string Name, bool Alive, IReadOnlyList<InventoryStack> Stacks, bool Complete = true, IReadOnlyList<InventoryStack>? DeathStacks = null, IReadOnlyList<ItemEntry>? DeathEntries = null)
{
    public IReadOnlyList<InventoryStack>? OutfitStacks { get; init; }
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
        var totals = new Dictionary<string, InventoryStack>(StringComparer.OrdinalIgnoreCase);
        static string GroupKey(InventoryStack s)
        {
            if (s.Owner is null && s.Rank == 0 && s.Condition == 1.0 && s.FilterKeyword is null
                && (s.FilterKeywords is null || s.FilterKeywords.Count == 0) && s.OverrideName is null)
                return s.Id;
            var kws = s.FilterKeywords is { Count: > 0 } ? string.Join(",", s.FilterKeywords) : string.Empty;
            return $"{s.Id}|{s.Owner}|{s.Rank}|{s.Condition:R}|{s.FilterKeyword}|{kws}|{s.OverrideName}";
        }
        void Add(InventoryStack stack)
        {
            if (stack.Count <= 0 || string.IsNullOrWhiteSpace(stack.Id)) return;
            var key = GroupKey(stack);
            if (!totals.TryGetValue(key, out var existing))
            {
                totals[key] = stack;
                order.Add(key);
            }
            else
            {
                totals[key] = existing with { Count = existing.Count + stack.Count };
            }
        }
        foreach (var item in items)
        {
            if (item.Count <= 0) continue;
            if (!isLeveled(item.Id)) Add(item);
            else foreach (var rolled in pick(item.Id, item.Count, seed)) Add(rolled);
        }
        return order.ConvertAll(key => totals[key]);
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

    private readonly string[] _mods;

    public static ItemState Plain { get; } = new(Array.Empty<string>(), FullCondition, 0, null);

    public ItemState(
        IEnumerable<string> mods,
        double condition = FullCondition,
        int rank = 0,
        string? customName = null,
        string? stolenOwner = null,
        double? charge = null,
        string? enchantment = null,
        bool isQuestItem = false,
        string? fromAlias = null,
        int? extraAmmo = null,
        string? textDisplayTokens = null)
    {
        var sorted = CopyMods(mods);
        Array.Sort(sorted, StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < sorted.Length; i++)
        {
            if (string.Equals(sorted[i - 1], sorted[i], StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("duplicate mod", nameof(mods));
        }
        ValidateState(condition, rank, charge, extraAmmo);
        _mods = sorted;
        Condition = condition;
        Rank = rank;
        CustomName = NormalizeText(customName);
        StolenOwner = NormalizeText(stolenOwner);
        Charge = charge;
        Enchantment = NormalizeText(enchantment);
        IsQuestItem = isQuestItem;
        FromAlias = NormalizeText(fromAlias);
        ExtraAmmo = extraAmmo;
        TextDisplayTokens = NormalizeText(textDisplayTokens);
    }

    private ItemState(
        string[] sortedMods,
        double condition,
        int rank,
        string? customName,
        string? stolenOwner,
        double? charge,
        string? enchantment,
        bool isQuestItem,
        string? fromAlias,
        int? extraAmmo = null,
        string? textDisplayTokens = null)
    {
        ValidateState(condition, rank, charge, extraAmmo);
        _mods = sortedMods;
        Condition = condition;
        Rank = rank;
        CustomName = NormalizeText(customName);
        StolenOwner = NormalizeText(stolenOwner);
        Charge = charge;
        Enchantment = NormalizeText(enchantment);
        IsQuestItem = isQuestItem;
        FromAlias = NormalizeText(fromAlias);
        ExtraAmmo = extraAmmo;
        TextDisplayTokens = NormalizeText(textDisplayTokens);
    }

    private static string? NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string[] CopyMods(IEnumerable<string> mods)
    {
        if (mods is ICollection<string> col)
        {
            if (col.Count == 0) return Array.Empty<string>();
            var copy = new string[col.Count];
            col.CopyTo(copy, 0);
            return copy;
        }
        var list = new List<string>();
        foreach (var mod in mods) list.Add(mod);
        return list.Count == 0 ? Array.Empty<string>() : list.ToArray();
    }

    private static void ValidateState(double condition, int rank, double? charge, int? extraAmmo)
    {
        if (!double.IsFinite(condition) || condition < 0 || condition > FullCondition) throw new ArgumentOutOfRangeException(nameof(condition));
        ArgumentOutOfRangeException.ThrowIfNegative(rank);
        if (charge is { } c && (!double.IsFinite(c) || c < 0)) throw new ArgumentOutOfRangeException(nameof(charge));
        if (extraAmmo is { } ammo && ammo < 0) throw new ArgumentOutOfRangeException(nameof(extraAmmo));
    }

    public IReadOnlyList<string> Mods => _mods;

    public double Condition { get; }

    public int Rank { get; }

    public string? CustomName { get; }

    public string? StolenOwner { get; }

    public double? Charge { get; }

    public string? Enchantment { get; }

    public bool IsQuestItem { get; }

    public string? FromAlias { get; }

    public int? ExtraAmmo { get; }

    public string? TextDisplayTokens { get; }

    public bool IsPlain =>
        _mods.Length == 0
        && Condition == FullCondition
        && Rank == 0
        && CustomName is null
        && StolenOwner is null
        && Charge is null
        && Enchantment is null
        && !IsQuestItem
        && FromAlias is null
        && ExtraAmmo is null
        && TextDisplayTokens is null;

    public bool Has(string mod) => Array.BinarySearch(_mods, mod, StringComparer.OrdinalIgnoreCase) >= 0;

    public ItemState With(string mod)
    {
        var index = Array.BinarySearch(_mods, mod, StringComparer.OrdinalIgnoreCase);
        if (index >= 0) throw new ArgumentException("duplicate mod", nameof(mod));
        var insertAt = ~index;
        var next = new string[_mods.Length + 1];
        if (insertAt > 0) Array.Copy(_mods, 0, next, 0, insertAt);
        next[insertAt] = mod;
        if (insertAt < _mods.Length) Array.Copy(_mods, insertAt, next, insertAt + 1, _mods.Length - insertAt);
        return new ItemState(next, Condition, Rank, CustomName, StolenOwner, Charge, Enchantment, IsQuestItem, FromAlias, ExtraAmmo, TextDisplayTokens);
    }

    public ItemState Without(string mod)
    {
        var index = Array.BinarySearch(_mods, mod, StringComparer.OrdinalIgnoreCase);
        if (index < 0) return this;
        if (_mods.Length == 1) return new ItemState(Array.Empty<string>(), Condition, Rank, CustomName, StolenOwner, Charge, Enchantment, IsQuestItem, FromAlias, ExtraAmmo, TextDisplayTokens);
        var next = new string[_mods.Length - 1];
        if (index > 0) Array.Copy(_mods, 0, next, 0, index);
        if (index + 1 < _mods.Length) Array.Copy(_mods, index + 1, next, index, _mods.Length - index - 1);
        return new ItemState(next, Condition, Rank, CustomName, StolenOwner, Charge, Enchantment, IsQuestItem, FromAlias, ExtraAmmo, TextDisplayTokens);
    }

    public ItemState WithCondition(double condition) => new(_mods, condition, Rank, CustomName, StolenOwner, Charge, Enchantment, IsQuestItem, FromAlias, ExtraAmmo, TextDisplayTokens);

    public ItemState WithRank(int rank) => new(_mods, Condition, rank, CustomName, StolenOwner, Charge, Enchantment, IsQuestItem, FromAlias, ExtraAmmo, TextDisplayTokens);

    public ItemState WithCustomName(string? name) => new(_mods, Condition, Rank, name, StolenOwner, Charge, Enchantment, IsQuestItem, FromAlias, ExtraAmmo, TextDisplayTokens);

    public ItemState WithStolenOwner(string? owner) => new(_mods, Condition, Rank, CustomName, owner, Charge, Enchantment, IsQuestItem, FromAlias, ExtraAmmo, TextDisplayTokens);

    public ItemState WithCharge(double? charge) => new(_mods, Condition, Rank, CustomName, StolenOwner, charge, Enchantment, IsQuestItem, FromAlias, ExtraAmmo, TextDisplayTokens);

    public ItemState WithEnchantment(string? enchantment) => new(_mods, Condition, Rank, CustomName, StolenOwner, Charge, enchantment, IsQuestItem, FromAlias, ExtraAmmo, TextDisplayTokens);

    public ItemState WithQuestItem(bool isQuestItem, string? fromAlias = null) =>
        new(_mods, Condition, Rank, CustomName, StolenOwner, Charge, Enchantment, isQuestItem, fromAlias ?? FromAlias, ExtraAmmo, TextDisplayTokens);

    public ItemState WithFromAlias(string? fromAlias) =>
        new(_mods, Condition, Rank, CustomName, StolenOwner, Charge, Enchantment, IsQuestItem, fromAlias, ExtraAmmo, TextDisplayTokens);

    public ItemState WithExtraAmmo(int? extraAmmo) =>
        new(_mods, Condition, Rank, CustomName, StolenOwner, Charge, Enchantment, IsQuestItem, FromAlias, extraAmmo, TextDisplayTokens);

    public ItemState WithTextDisplayTokens(string? tokens) =>
        new(_mods, Condition, Rank, CustomName, StolenOwner, Charge, Enchantment, IsQuestItem, FromAlias, ExtraAmmo, tokens);

    public bool Equals(ItemState? other)
    {
        if (other is null || Condition != other.Condition || Rank != other.Rank
            || !string.Equals(CustomName, other.CustomName, StringComparison.Ordinal)
            || !string.Equals(StolenOwner, other.StolenOwner, StringComparison.OrdinalIgnoreCase)
            || Charge != other.Charge
            || !string.Equals(Enchantment, other.Enchantment, StringComparison.OrdinalIgnoreCase)
            || IsQuestItem != other.IsQuestItem
            || !string.Equals(FromAlias, other.FromAlias, StringComparison.OrdinalIgnoreCase)
            || ExtraAmmo != other.ExtraAmmo
            || !string.Equals(TextDisplayTokens, other.TextDisplayTokens, StringComparison.Ordinal)
            || Mods.Count != other.Mods.Count) return false;
        for (var i = 0; i < Mods.Count; i++)
            if (!string.Equals(Mods[i], other.Mods[i], StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as ItemState);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Condition);
        hash.Add(Rank);
        hash.Add(CustomName, StringComparer.Ordinal);
        hash.Add(StolenOwner, StringComparer.OrdinalIgnoreCase);
        hash.Add(Charge);
        hash.Add(Enchantment, StringComparer.OrdinalIgnoreCase);
        hash.Add(IsQuestItem);
        hash.Add(FromAlias, StringComparer.OrdinalIgnoreCase);
        hash.Add(ExtraAmmo);
        hash.Add(TextDisplayTokens, StringComparer.Ordinal);
        foreach (var mod in Mods) hash.Add(mod, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }
}

public sealed record ItemEntry(string Id, ItemState State, int Count);

public sealed record ContainerSetup(string Title, bool Owned, bool Locked, IReadOnlyList<InventoryStack> Stacks, string? Owner = null);

public sealed class PlayerItems
{
    private readonly List<ItemEntry> _entries = new();

    public static PlayerItems Current { get; } = new();

    public IReadOnlyList<ItemEntry> Entries => _entries;

    public string? CustomNameOf(string id)
    {
        for (var i = 0; i < _entries.Count; i++)
            if (string.Equals(_entries[i].Id, id, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(_entries[i].State.CustomName))
                return _entries[i].State.CustomName!.Trim();
        return null;
    }

    public int Revision { get; private set; }

    public IReadOnlyList<InventoryStack> Stacks
    {
        get
        {
            var order = new List<string>();
            var totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (totals.TryGetValue(entry.Id, out var total)) totals[entry.Id] = total + entry.Count;
                else
                {
                    totals.Add(entry.Id, entry.Count);
                    order.Add(entry.Id);
                }
            }
            var stacks = new InventoryStack[order.Count];
            for (var i = 0; i < order.Count; i++)
                stacks[i] = new InventoryStack(order[i], (int)Math.Min(totals[order[i]], int.MaxValue));
            return stacks;
        }
    }

    public int CountOf(string id) => (int)Math.Min(CountAll(id), int.MaxValue);

    public int CountOf(string id, ItemState state)
    {
        var at = FindEntryIndex(id, state);
        return at >= 0 ? _entries[at].Count : 0;
    }

    private long CountAll(string id)
    {
        long total = 0;
        for (var i = 0; i < _entries.Count; i++)
            if (Same(_entries[i].Id, id)) total += _entries[i].Count;
        return total;
    }

    private int FindEntryIndex(string id, ItemState state)
    {
        for (var i = 0; i < _entries.Count; i++)
            if (Same(_entries[i].Id, id) && _entries[i].State.Equals(state)) return i;
        return -1;
    }

    public Func<string, ItemState>? DefaultState { get; set; }

    public ItemState NewState(string id) => DefaultState?.Invoke(id) ?? ItemState.Plain;

    public bool CanAdd(string id, ItemState state, long count) => count >= 0 && count <= int.MaxValue - CountAll(id);

    public void Add(string id, int count) => Add(id, count > 0 ? NewState(id) : ItemState.Plain, count);

    public Action<string, int>? BeforeAdd { get; set; }

    public void Add(string id, ItemState state, int count)
    {
        if (count <= 0) return;
        BeforeAdd?.Invoke(id, CountOf(id));
        Put(id, state, count);
    }

    private void Put(string id, ItemState state, int count)
    {
        var at = FindEntryIndex(id, state);
        if (at < 0) _entries.Add(new ItemEntry(id, state, count));
        else _entries[at] = _entries[at] with { Count = (int)Math.Min((long)_entries[at].Count + count, int.MaxValue) };
        Revision++;
    }

    public Action<string, int>? Reported { get; set; }

    public void Report(string id, int change)
    {
        if (change != 0) Reported?.Invoke(id, change);
    }

    public bool Spend(string id, int count)
    {
        if (!Remove(id, count)) return false;
        Report(id, -count);
        return true;
    }

    public T Reporting<T>(Func<T> action)
    {
        if (Reported is null) return action();
        var before = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var stack in Stacks) before[stack.Id] = stack.Count;
        try { return action(); }
        finally
        {
            foreach (var (id, count) in before) Report(id, Math.Min(0, CountOf(id) - count));
            foreach (var stack in Stacks) Report(stack.Id, Math.Max(0, stack.Count - before.GetValueOrDefault(stack.Id)));
        }
    }

    public bool Remove(string id, int count) => MoveTo(null, id, count);

    public bool Remove(string id, long count) => MoveEntries(null, id, count);

    public bool MoveTo(PlayerItems? target, string id, int count) => MoveEntries(target, id, count, null);

    public bool MoveTo(PlayerItems? target, string id, int count, Func<ItemState, ItemState>? transform) =>
        MoveEntries(target, id, count, transform);

    public bool MoveTo(PlayerItems? target, string id, ItemState state, int count, Func<ItemState, ItemState>? transform = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (count <= 0) return false;
        var at = FindEntryIndex(id, state);
        if (at < 0 || _entries[at].Count < count) return false;
        if (target is not null && count > int.MaxValue - target.CountAll(id)) return false;
        Remove(id, state, count);
        if (target is not null)
        {
            var moved = transform is not null ? transform(state) : state;
            target.Add(id, moved, count);
        }
        return true;
    }

    private bool MoveEntries(PlayerItems? target, string id, long count, Func<ItemState, ItemState>? transform = null)
    {
        var owned = CountAll(id);
        if (count <= 0 || owned < count) return false;
        if (target is not null && count > int.MaxValue - target.CountAll(id)) return false;
        var plain = new List<ItemEntry>();
        var modded = new List<ItemEntry>();
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (!Same(entry.Id, id)) continue;
            if (entry.State.IsPlain) plain.Add(entry);
            else modded.Add(entry);
        }
        plain.AddRange(modded);
        for (var i = 0; i < plain.Count; i++)
        {
            var entry = plain[i];
            var take = (int)Math.Min(count, entry.Count);
            Remove(id, entry.State, take);
            if (target is not null)
            {
                var moved = transform is not null ? transform(entry.State) : entry.State;
                target.Add(id, moved, take);
            }
            if ((count -= take) == 0) break;
        }
        return true;
    }

    public bool Remove(string id, ItemState state, int count)
    {
        var at = FindEntryIndex(id, state);
        if (count <= 0 || at < 0 || _entries[at].Count < count) return false;
        if (_entries[at].Count == count) _entries.RemoveAt(at);
        else _entries[at] = _entries[at] with { Count = _entries[at].Count - count };
        Revision++;
        return true;
    }

    public bool Transform(string id, ItemState from, ItemState to)
    {
        var at = FindEntryIndex(id, from);
        if (at < 0) return false;
        Remove(id, from, 1);
        Put(id, to, 1);
        return true;
    }

    public void Clear()
    {
        _entries.Clear();
        Revision++;
    }

    public void Replace(IEnumerable<InventoryStack> stacks)
    {
        Clear();
        foreach (var stack in stacks)
            if (stack.Count > 0) Put(stack.Id, ItemState.Plain, stack.Count);
    }

    public void ReplaceEntries(IEnumerable<ItemEntry> entries)
    {
        Clear();
        foreach (var entry in entries)
            if (entry.Count > 0) Put(entry.Id, entry.State, entry.Count);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

public interface IActorRecords
{
    ActorSetup? Read(string refKey, string baseKey);
}

public interface IContainerRecords
{
    ContainerSetup? Read(string refKey, string baseKey);
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using OpenCommonwealth.Services.Ui.Trade;

public sealed record EquippedArmor(string Id, ItemState State, uint Mask);
}
