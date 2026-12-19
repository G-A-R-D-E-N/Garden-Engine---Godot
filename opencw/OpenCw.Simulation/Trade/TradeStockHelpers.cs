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
    CrimeLedger? Crimes = null);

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
        return !ledger.HasDeathLoot(refKey) && setup.DeathStacks is { } death && HasPositive(death);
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

    private readonly ObjectModRules? _rules;
    private readonly Dictionary<string, ItemState> _cache = new(StringComparer.OrdinalIgnoreCase);

    public DefaultItemMods(ObjectModRules? rules = null)
    {
        _rules = rules;
    }

    public ItemState For(IRecordReader reader, string id)
    {
        if (!(_rules ?? ObjectModRules.Current).ApplyDefaultMods) return ItemState.Plain;
        if (!_cache.TryGetValue(id, out var state)) _cache[id] = state = Read(reader, id);
        return state;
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
    private const string VendorShortText = "The vendor is short of caps.";
    private const string AliveText = "Not dead.";
    private const string CaughtText = "You've been caught pickpocketing.";

    internal static ActionResult Commit(
        PlayerItems player, PlayerItems items, string capsId, InventoryRevision revision, IReadOnlyList<BarterLine> basket, int playerNet)
    {
        var need = new Dictionary<(BarterSide Side, string Id), int>(new LineKeyComparer());
        foreach (var line in basket)
        {
            if (line.Count <= 0) return new ActionResult(false, NotEnoughText);
            if (string.Equals(line.ItemId, capsId, StringComparison.OrdinalIgnoreCase)) return new ActionResult(false, CapsLineText);
            var key = (line.Side, line.ItemId);
            var total = (long)need.GetValueOrDefault(key) + line.Count;
            if (total > int.MaxValue) return new ActionResult(false, NotEnoughText);
            need[key] = (int)total;
        }
        var mark = revision.Mark();
        foreach (var ((side, id), count) in need)
            if ((side == BarterSide.Player ? player : items).CountOf(id) < count)
                return new ActionResult(false, NotEnoughText);
        var playerCaps = player.CountOf(capsId);
        var vendorCaps = items.CountOf(capsId);
        if (playerNet < 0 && playerCaps < -(long)playerNet) return new ActionResult(false, ShortCapsText);
        if (playerNet > 0 && vendorCaps < playerNet) return new ActionResult(false, VendorShortText);
        foreach (var ((side, id), count) in need)
        {
            var target = side == BarterSide.Player ? items : player;
            var opposite = side == BarterSide.Player ? BarterSide.Vendor : BarterSide.Player;
            if ((long)target.CountOf(id) - need.GetValueOrDefault((opposite, id)) + count > int.MaxValue)
                return new ActionResult(false, TooLargeText);
        }
        if ((long)playerCaps + playerNet > int.MaxValue || (long)vendorCaps - playerNet > int.MaxValue)
            return new ActionResult(false, TooLargeText);
        var outgoingPlayer = new PlayerItems();
        var outgoingVendor = new PlayerItems();
        foreach (var ((side, id), count) in need)
            (side == BarterSide.Player ? player : items).MoveTo(side == BarterSide.Player ? outgoingPlayer : outgoingVendor, id, count);
        foreach (var entry in outgoingPlayer.Entries) items.Add(entry.Id, entry.State, entry.Count);
        foreach (var entry in outgoingVendor.Entries) player.Add(entry.Id, entry.State, entry.Count);
        if (playerNet > 0) { items.Remove(capsId, playerNet); player.Add(capsId, playerNet); }
        else if (playerNet < 0) { player.Remove(capsId, -playerNet); items.Add(capsId, -playerNet); }
        revision.Bump(mark);
        return new ActionResult(true);
    }

    internal static int PickpocketChance(PickpocketContext? pick, ContainerSide from, string itemId, int count)
    {
        if (pick is null) return 0;
        var item = pick.Items.Find(itemId);
        return PickpocketFormula.Chance(
            pick.Settings, pick.ThiefAgility, pick.TargetPerception,
            PickpocketFormula.StolenValue(item?.Value ?? 0, count), PickpocketFormula.StolenWeight(item?.Weight ?? 0, count),
            from == ContainerSide.Player, pick.Perk);
    }

    internal static ContainerTransferResult Transfer(
        PickpocketContext? pick, ContainerLedger? ledger, string refKey, bool alive,
        PlayerItems items, PlayerItems player, InventoryRevision revision,
        Func<ContainerSide, string, int, string> refusal, ContainerSide from, string itemId, int count, out bool caught)
    {
        caught = false;
        if (pick is not null)
        {
            var reason = refusal(from, itemId, count);
            if (reason.Length > 0) return new ContainerTransferResult(TransferStatus.Refused, reason);
            var roll = pick.Roll is { } next ? next() : Random.Shared.Next(0, PickpocketFormula.RollCount);
            if (!PickpocketRules.KnockedOut(pick.Target) && !PickpocketFormula.Succeeds(PickpocketChance(pick, from, itemId, count), roll))
            {
                caught = true;
                ledger?.MarkCaught(refKey);
                if (refKey.Length > 0) pick.Crimes?.Report(CrimeKind.Pickpocket, refKey, itemId, count, refKey, witnessed: true);
                return new ContainerTransferResult(TransferStatus.Caught, GameText.Of("sPickpocketFail", CaughtText));
            }
        }
        else if (alive) return new ContainerTransferResult(TransferStatus.Refused, AliveText);
        var (source, target) = from == ContainerSide.Container ? (items, player) : (player, items);
        var mark = revision.Mark();
        if (!source.MoveTo(target, itemId, count)) return new ContainerTransferResult(TransferStatus.Refused, NotEnoughText);
        revision.Bump(mark);
        return new ContainerTransferResult(TransferStatus.Done);
    }

    private sealed class LineKeyComparer : IEqualityComparer<(BarterSide Side, string Id)>
    {
        public bool Equals((BarterSide Side, string Id) a, (BarterSide Side, string Id) b) =>
            a.Side == b.Side && string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((BarterSide Side, string Id) key) =>
            HashCode.Combine(key.Side, StringComparer.OrdinalIgnoreCase.GetHashCode(key.Id));
    }
}
