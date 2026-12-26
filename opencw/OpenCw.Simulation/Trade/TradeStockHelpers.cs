using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;

namespace OpenCommonwealth.Services.Ui.Trade;

public sealed record PickpocketContext(
    PickpocketSettings Settings,
    float ThiefAgility,
    float TargetPerception,
    IItemRecords Items,
    PickpocketTarget Target,
    bool PlayerSneaking,
    Func<int>? Roll = null,
    Func<float, float>? Perk = null,
    CrimeLedger? Crimes = null,
    int DetectionLevel = 0,
    IReadOnlySet<string>? EquippedItems = null,
    Func<string, bool>? CanPickpocketEquipped = null,
    Func<string, bool>? ItemForbiddenByAlias = null,
    Func<string, bool>? CanPlantExplosive = null,
    Func<string, bool>? PlantExplosive = null,
    Func<string, string?>? ActiveExplosiveLabel = null,
    Func<string, float, float>? PerkForItem = null,
    Action<string>? ItemTaken = null);

public static class ActorLoot
{
    public static bool HasItems(IActorRecords records, ContainerLedger ledger, string refKey, string baseKey)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(ledger);
        var held = ledger.Find(refKey);
        if (held is { Stacks.Count: > 0 }) return true;
        if (held is not null && ledger.HasDeathLoot(refKey)) return false;
        if (records.Read(refKey, baseKey) is not { Complete: true } setup) return true;
        if (held is null && HasPositive(setup.Stacks)) return true;
        if (!ledger.HasDeathLoot(refKey) && setup.DeathStacks is { } death && HasPositive(death)) return true;
        return !ledger.HasDeathLoot(refKey) && setup.DeathEntries is { } entries && HasPositiveEntries(entries);
    }

    private static bool HasPositiveEntries(IReadOnlyList<ItemEntry> entries)
    {
        for (var i = 0; i < entries.Count; i++)
            if (entries[i].Count > 0) return true;
        return false;
    }

    private static bool HasPositive(IReadOnlyList<InventoryStack> stacks)
    {
        for (var i = 0; i < stacks.Count; i++)
            if (stacks[i].Count > 0) return true;
        return false;
    }
}

public sealed class DefaultItemMods
{
    private const string Prefix = "ObjectTemplate";
    private const string ModSignature = "OMOD";
    public const uint LegendaryModFlag = 1u << 4;

    private readonly ObjectModRules? _rules;
    private readonly Dictionary<string, ItemState> _cache = new(StringComparer.OrdinalIgnoreCase);

    public DefaultItemMods(ObjectModRules? rules = null)
    {
        _rules = rules;
    }

    public ItemState For(IRecordReader reader, string id)
    {
        if (!(_rules ?? ObjectModRules.Current).ApplyDefaultMods) return ItemState.Plain;
        if (_cache.TryGetValue(id, out var state)) return state;
        var failuresBefore = reader.FailureCount;
        state = Read(reader, id);
        if (reader.FailureCount == failuresBefore) _cache[id] = state;
        return state;
    }

    public ItemState ForLegendary(IRecordReader reader, string id, IReadOnlyList<string> legendaryMods, Func<int, int>? roll = null)
    {
        TryForLegendary(reader, id, legendaryMods, out var state, roll);
        return state;
    }

    public bool TryForLegendary(IRecordReader reader, string id, IReadOnlyList<string> legendaryMods, out ItemState state, Func<int, int>? roll = null)
    {
        var baseState = For(reader, id);
        var picked = LegendaryLootMods.PickMod(reader, id, legendaryMods, roll);
        if (picked is null || baseState.Mods.Contains(picked, StringComparer.OrdinalIgnoreCase))
        {
            state = baseState;
            return false;
        }
        var combined = new HashSet<string>(baseState.Mods, StringComparer.OrdinalIgnoreCase) { picked };
        state = new ItemState(combined, baseState.Condition, baseState.Rank, baseState.CustomName);
        return true;
    }

    private static ItemState Read(IRecordReader reader, string id)
    {
        var signature = reader.Signature(id);
        var prefix = signature is "ARMO" or "WEAP" ? signature + "\\" : null;
        if (prefix is null
            || reader.List(id, prefix + Prefix + "Default") is not { } flags
            || reader.List(id, prefix + Prefix + "IncludeCount") is not { } counts || counts.Count != flags.Count
            || reader.List(id, prefix + Prefix + "IncludeMod") is not { } words) return ItemState.Plain;
        var first = FindFirstSet(flags);
        if (first < 0 || !TryCount(counts[first], out var take)) return ItemState.Plain;
        var skip = 0;
        for (var i = 0; i < first; i++)
        {
            if (!TryCount(counts[i], out var before)) return ItemState.Plain;
            skip += before;
        }
        if (skip + take > words.Count) return ItemState.Plain;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < take; i++)
        {
            if (uint.TryParse(words[skip + i], NumberStyles.None, CultureInfo.InvariantCulture, out var raw)
                && reader.ResolveFormId(id, raw) is { } mod
                && reader.Signature(mod) == ModSignature)
                seen.Add(mod);
        }
        return new ItemState(seen);
    }

    private static int FindFirstSet(IReadOnlyList<string> flags)
    {
        for (var i = 0; i < flags.Count; i++)
            if (IsSet(flags[i])) return i;
        return -1;
    }

    private static bool IsSet(string text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value != 0 : string.Equals(text, "True", StringComparison.OrdinalIgnoreCase);

    private static bool TryCount(string text, out int count) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out count);
}

public static class LegendaryLootMods
{
    public const string FormTypePath = "OMOD\\FormType";

    public static string? PickMod(IRecordReader reader, string itemId, IReadOnlyList<string> candidateMods, Func<int, int>? roll = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (candidateMods is null || candidateMods.Count == 0) return null;
        var itemSignature = reader.Signature(itemId);
        if (itemSignature is not ("WEAP" or "ARMO")) return null;
        var itemFormType = ItemRecordTypes.FormType(itemSignature);
        var eligible = new List<string>();
        for (var i = 0; i < candidateMods.Count; i++)
        {
            var mod = candidateMods[i];
            if (string.IsNullOrWhiteSpace(mod) || reader.Signature(mod) != "OMOD") continue;
            var formType = reader.Scalar(mod, FormTypePath);
            if (!string.IsNullOrWhiteSpace(formType) && !string.Equals(formType, itemFormType, StringComparison.Ordinal)) continue;
            if (reader.RecordFlags(mod) is { } flags && flags != 0 && (flags & DefaultItemMods.LegendaryModFlag) == 0) continue;
            eligible.Add(mod);
        }
        if (eligible.Count == 0) return null;
        var index = roll is not null
            ? Math.Clamp(roll(eligible.Count), 0, eligible.Count - 1)
            : (int)(ContainerContents.SeedOf(itemId) % (ulong)eligible.Count);
        return eligible[index];
    }
}

internal sealed class InventoryRevision(PlayerItems first, PlayerItems second)
{
    private int _own;
    private int _seen = first.Revision + second.Revision;

    private int Shared => unchecked(first.Revision + second.Revision);
    public int Value => unchecked(_own + Shared - _seen);
    public int Mark() => Shared;

    public void Bump(int mark)
    {
        unchecked
        {
            _seen += Shared - mark;
            _own++;
        }
    }
}

internal static class ActorBarterCommit
{
    internal const string TooLargeText = "The total is too large.";
    private const string NotEnoughText = "Not enough.";
    private const string CapsLineText = "Caps are not an item.";
    private const string ShortCapsText = "Not enough caps.";
    private const string AliveText = "Not dead.";
    private const string CaughtText = "You've been caught pickpocketing.";

    internal static ActionResult Commit(
        PlayerItems player, PlayerItems items, string capsId, InventoryRevision revision, IReadOnlyList<BarterLine> basket, int playerNet)
    {
        if (!TryBuildNeeds(basket, capsId, out var need, out var error))
            return new ActionResult(false, error);
        var mark = revision.Mark();
        if (ValidateStockAndOverflow(player, items, need) is { } stockError)
            return new ActionResult(false, stockError);
        var playerCaps = player.CountOf(capsId);
        var vendorCaps = items.CountOf(capsId);
        if (playerNet < 0 && playerCaps < -(long)playerNet)
            return new ActionResult(false, ShortCapsText);
        var transferNet = playerNet > 0 ? Math.Min(playerNet, vendorCaps) : playerNet;
        if ((long)playerCaps + transferNet > int.MaxValue || (long)vendorCaps - transferNet > int.MaxValue)
            return new ActionResult(false, TooLargeText);
        ApplyTransfers(player, items, need, capsId, transferNet);
        revision.Bump(mark);
        return new ActionResult(true);
    }

    private static bool TryBuildNeeds(
        IReadOnlyList<BarterLine> basket, string capsId, out Dictionary<(BarterSide Side, string Id, ItemState? State), int> need, out string error)
    {
        need = new Dictionary<(BarterSide Side, string Id, ItemState? State), int>(new LineKeyComparer());
        foreach (var line in basket)
        {
            if (line.Count <= 0) { error = NotEnoughText; return false; }
            if (string.Equals(line.ItemId, capsId, StringComparison.OrdinalIgnoreCase)) { error = CapsLineText; return false; }
            var key = (line.Side, line.ItemId, line.State);
            var total = (long)need.GetValueOrDefault(key) + line.Count;
            if (total > int.MaxValue) { error = NotEnoughText; return false; }
            need[key] = (int)total;
        }
        error = string.Empty;
        return true;
    }

    private static string? ValidateStockAndOverflow(
        PlayerItems player, PlayerItems items, Dictionary<(BarterSide Side, string Id, ItemState? State), int> need)
    {
        var bySideId = new Dictionary<(BarterSide Side, string Id), long>(new SideIdComparer());
        foreach (var ((side, id, state), count) in need)
        {
            var src = side == BarterSide.Player ? player : items;
            if (state is not null && src.CountOf(id, state) < count)
                return NotEnoughText;
            var key = (side, id);
            bySideId[key] = bySideId.GetValueOrDefault(key) + count;
        }
        foreach (var ((side, id), totalCount) in bySideId)
            if ((side == BarterSide.Player ? player : items).CountOf(id) < totalCount)
                return NotEnoughText;
        foreach (var ((side, id), totalCount) in bySideId)
        {
            var target = side == BarterSide.Player ? items : player;
            var opposite = side == BarterSide.Player ? BarterSide.Vendor : BarterSide.Player;
            if ((long)target.CountOf(id) - bySideId.GetValueOrDefault((opposite, id)) + totalCount > int.MaxValue)
                return TooLargeText;
        }
        return null;
    }

    private static ItemState ClearTradeExtra(ItemState state)
    {
        var next = state.FromAlias is not null ? state.WithFromAlias(null) : state;
        if (next.StolenOwner is not null) next = next.WithStolenOwner(null);
        return next;
    }

    private static void ApplyTransfers(
        PlayerItems player, PlayerItems items, Dictionary<(BarterSide Side, string Id, ItemState? State), int> need, string capsId, int transferNet)
    {
        var outgoingPlayer = new PlayerItems();
        var outgoingVendor = new PlayerItems();
        foreach (var ((side, id, state), count) in need)
        {
            if (state is null) continue;
            var src = side == BarterSide.Player ? player : items;
            var dst = side == BarterSide.Player ? outgoingPlayer : outgoingVendor;
            src.MoveTo(dst, id, state, count, ClearTradeExtra);
        }
        foreach (var ((side, id, state), count) in need)
        {
            if (state is not null) continue;
            var src = side == BarterSide.Player ? player : items;
            var dst = side == BarterSide.Player ? outgoingPlayer : outgoingVendor;
            if (src.CountOf(id, ItemState.Plain) >= count) src.MoveTo(dst, id, ItemState.Plain, count, ClearTradeExtra);
            else src.MoveTo(dst, id, count, ClearTradeExtra);
        }
        foreach (var entry in outgoingPlayer.Entries) items.Add(entry.Id, entry.State, entry.Count);
        foreach (var entry in outgoingVendor.Entries) player.Add(entry.Id, entry.State, entry.Count);
        if (transferNet > 0) { items.Remove(capsId, transferNet); player.Add(capsId, transferNet); }
        else if (transferNet < 0) { player.Remove(capsId, -transferNet); items.Add(capsId, -transferNet); }
    }

    internal static bool CanTakeItem(PickpocketContext pick, string itemId)
    {
        if (pick.ItemForbiddenByAlias?.Invoke(itemId) == true) return false;
        if (pick.EquippedItems is { } equipped && equipped.Contains(itemId))
            return pick.DetectionLevel <= 0 && pick.CanPickpocketEquipped?.Invoke(itemId) == true;
        return true;
    }

    internal static bool ShouldPlantExplosive(PickpocketContext pick, bool alreadyPlanted, ContainerSide from, string itemId) =>
        from == ContainerSide.Player
        && !alreadyPlanted
        && !pick.Target.IsInvulnerable
        && pick.CanPlantExplosive?.Invoke(itemId) == true;

    internal static int PickpocketChance(PickpocketContext? pick, ContainerSide from, string itemId, int count, bool alreadyPlanted = false)
    {
        if (pick is null) return 0;
        if (from == ContainerSide.Container && !CanTakeItem(pick, itemId)) return 0;
        var effectiveCount = ShouldPlantExplosive(pick, alreadyPlanted, from, itemId) ? 1 : count;
        var item = pick.Items.Find(itemId);
        Func<float, float>? perk = pick.PerkForItem is { } perItem ? chance => perItem(itemId, chance) : pick.Perk;
        return PickpocketFormula.Chance(
            pick.Settings, pick.ThiefAgility, pick.TargetPerception,
            PickpocketFormula.StolenValue(item?.Value ?? 0, effectiveCount), PickpocketFormula.StolenWeight(item?.Weight ?? 0, effectiveCount),
            from == ContainerSide.Player, perk);
    }

    internal static ContainerTransferResult Transfer(
        PickpocketContext? pick, ContainerLedger? ledger, string refKey, bool alive,
        PlayerItems items, PlayerItems player, InventoryRevision revision,
        Func<ContainerSide, string, int, string> refusal, ContainerSide from, string itemId, ItemState? state, int count,
        bool alreadyPlanted, out bool caught, out bool planted)
    {
        caught = false;
        planted = false;
        var planting = count > 0 && pick is not null && ShouldPlantExplosive(pick, alreadyPlanted, from, itemId);
        var effectiveCount = planting ? 1 : count;
        if (pick is not null)
        {
            var reason = refusal(from, itemId, effectiveCount);
            if (reason.Length > 0) return new ContainerTransferResult(TransferStatus.Refused, reason);
            var roll = pick.Roll is { } next ? next() : Random.Shared.Next(0, PickpocketFormula.RollCount);
            if (!PickpocketRules.KnockedOut(pick.Target) && !PickpocketFormula.Succeeds(PickpocketChance(pick, from, itemId, effectiveCount, alreadyPlanted), roll))
            {
                caught = true;
                ledger?.MarkCaught(refKey);
                if (refKey.Length > 0) pick.Crimes?.Report(CrimeKind.Pickpocket, refKey, itemId, effectiveCount, refKey, witnessed: true);
                return new ContainerTransferResult(TransferStatus.Caught, GameText.Of("sPickpocketFail", CaughtText));
            }
            if (planting && (pick.PlantExplosive is null || pick.PlantExplosive(itemId)))
            {
                var plantMark = revision.Mark();
                var removed = state is not null ? player.Remove(itemId, state, 1) : player.Remove(itemId, 1);
                if (!removed) return new ContainerTransferResult(TransferStatus.Refused, NotEnoughText);
                var label = pick.ActiveExplosiveLabel?.Invoke(itemId);
                if (string.IsNullOrWhiteSpace(label))
                {
                    var prefix = GameText.Of("sActiveExplosiveDescription", "Live");
                    var name = pick.Items.Find(itemId)?.Name ?? itemId;
                    label = $"{prefix} {name}";
                }
                items.Add(itemId, new ItemState(Array.Empty<string>(), customName: label), 1);
                revision.Bump(plantMark);
                planted = true;
                return new ContainerTransferResult(TransferStatus.Done, MovedCount: 1);
            }
        }
        else if (alive) return new ContainerTransferResult(TransferStatus.Refused, AliveText);
        var (source, target) = from == ContainerSide.Container ? (items, player) : (player, items);
        var stolen = pick is not null && from == ContainerSide.Container && !string.IsNullOrWhiteSpace(refKey);
        ItemState Transform(ItemState incoming)
        {
            var next = incoming.FromAlias is not null ? incoming.WithFromAlias(null) : incoming;
            if (stolen) next = next.WithStolenOwner(refKey);
            return next;
        }
        var mark = revision.Mark();
        var moved = state is not null
            ? source.MoveTo(target, itemId, state, effectiveCount, Transform)
            : source.MoveTo(target, itemId, effectiveCount, Transform);
        if (!moved) return new ContainerTransferResult(TransferStatus.Refused, NotEnoughText);
        if (pick is not null && from == ContainerSide.Container) pick.ItemTaken?.Invoke(itemId);
        revision.Bump(mark);
        return new ContainerTransferResult(TransferStatus.Done, Stolen: stolen);
    }

    private sealed class LineKeyComparer : IEqualityComparer<(BarterSide Side, string Id, ItemState? State)>
    {
        public bool Equals((BarterSide Side, string Id, ItemState? State) a, (BarterSide Side, string Id, ItemState? State) b) =>
            a.Side == b.Side
            && string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase)
            && Equals(a.State, b.State);

        public int GetHashCode((BarterSide Side, string Id, ItemState? State) key) =>
            HashCode.Combine(key.Side, StringComparer.OrdinalIgnoreCase.GetHashCode(key.Id), key.State);
    }

    private sealed class SideIdComparer : IEqualityComparer<(BarterSide Side, string Id)>
    {
        public bool Equals((BarterSide Side, string Id) a, (BarterSide Side, string Id) b) =>
            a.Side == b.Side && string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((BarterSide Side, string Id) key) =>
            HashCode.Combine(key.Side, StringComparer.OrdinalIgnoreCase.GetHashCode(key.Id));
    }
}
