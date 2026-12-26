using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Trade;

public readonly record struct TradeParty(PlayerItems Player, string CapsId, Func<BarterSide, double> PriceFactor, double? CarryLimit = null);

public readonly record struct VendorStock(string ChestKey, string ChestBaseKey, IActorRecords Actors, IContainerRecords Chests);

public readonly record struct VendorClock(double NowGameHours, int RespawnDays = BarterSettings.DefaultRespawnDays);

public sealed class ActorInventory : IBarterLedger, IContainerInventory
{
    public const string NotEnoughText = "Not enough.";
    public const string MissingText = "That actor could not be read.";
    public const string PartialText = "That actor's items could not be fully read.";
    public const string NoStockText = "The vendor's stock could not be read.";
    public const string AliveText = "Not dead.";
    public const string CapsLineText = "Caps are not an item.";
    public const string NoInvestText = "Not available.";
    public const string ShortCapsText = "Not enough caps.";
    public const string CaughtText = "You've been caught pickpocketing.";
    public const string AlreadyCaughtSuffix = " has already caught you.";
    public const string NotOfferedText = "Not available.";
    public const string InvestedPrefix = "invested:";

    private readonly string _name;
    private readonly bool _alive;
    private readonly PlayerItems _items;
    private readonly PlayerItems _player;
    private readonly string _capsId;
    private readonly Func<BarterSide, double> _priceFactor;
    private readonly PickpocketContext? _pick;
    private readonly ContainerLedger? _ledger;
    private readonly string _refKey;
    private readonly InventoryRevision _revision;

    private ActorInventory(string name, bool alive, PlayerItems items, TradeParty party, PickpocketContext? pick = null, ContainerLedger? ledger = null, string refKey = "")
    {
        _pick = pick;
        _ledger = ledger;
        _refKey = refKey;
        _name = name;
        _alive = alive;
        _items = items;
        _player = party.Player;
        _revision = new InventoryRevision(party.Player, items);
        _capsId = party.CapsId;
        _priceFactor = party.PriceFactor;
        _carryLimit = party.CarryLimit is { } limit && limit >= 0 ? limit : double.PositiveInfinity;
    }

    public string VendorName => _name;

    public string Title => _name;

    public ContainerMode Mode => _pick is null ? ContainerMode.Loot : ContainerMode.Pickpocket;

    public bool WasCaught { get; private set; }

    public bool PlantedExplosive { get; private set; }

    private double _carryLimit;

    public double CarryLimit
    {
        get => _carryLimit;
        set => _carryLimit = value >= 0 ? value : double.PositiveInfinity;
    }

    public int Revision => _revision.Value;

    public int PlayerCaps => _player.CountOf(_capsId);

    public int VendorCaps => _items.CountOf(_capsId);

    public IReadOnlyList<InventoryStack> PlayerStacks => _player.Stacks;

    public IReadOnlyList<InventoryStack> ContainerStacks =>
        _pick is null ? _items.Stacks : FilterPickpocketable(_items.Stacks, _pick);

    public IReadOnlyList<ItemEntry> PlayerEntries => _player.Entries;

    public IReadOnlyList<ItemEntry> ContainerEntries =>
        _pick is null ? _items.Entries : FilterPickpocketable(_items.Entries, _pick);

    public string? CustomNameOf(ContainerSide side, string itemId) =>
        (side == ContainerSide.Container ? _items : _player).CustomNameOf(itemId);

    IReadOnlyList<InventoryStack> IBarterLedger.PlayerStacks => FilterNotCaps(_player.Stacks);

    IReadOnlyList<InventoryStack> IBarterLedger.VendorStacks => FilterNotCaps(_items.Stacks);

    IReadOnlyList<ItemEntry> IBarterLedger.PlayerEntries => FilterNotCaps(_player.Entries);

    IReadOnlyList<ItemEntry> IBarterLedger.VendorEntries => FilterNotCaps(_items.Entries);

    public double InvestTotal { get; set; }

    public VendorTradePolicy? TradePolicy { get; set; }

    public Func<string, IReadOnlyCollection<string>?>? ItemKeywords { get; set; }

    public Action<ContainerSide, string, int>? Traded { get; set; }

    public bool CanInvest => InvestAmount > 0;

    public int InvestAmount
    {
        get
        {
            var remaining = InvestTotal - (_ledger?.Find(InvestedPrefix + _refKey)?.CountOf(_capsId) ?? 0);
            return remaining > 0 && remaining <= PlayerCaps ? (int)remaining : 0;
        }
    }

    public static ActorInventory? Open(string refKey, string baseKey, IActorRecords records, ContainerLedger ledger, TradeParty party, out string refusal)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(party.Player);
        ArgumentNullException.ThrowIfNull(party.PriceFactor);
        refusal = string.Empty;
        if (records.Read(refKey, baseKey) is not { } setup)
        {
            refusal = MissingText;
            return null;
        }
        var held = ledger.Find(refKey);
        if (held is null)
        {
            held = Seed(ledger, refKey, setup);
            if (held is null) { refusal = PartialText; return null; }
        }
        ApplyDeathStacks(ledger, refKey, held, setup);
        return new ActorInventory(setup.Name, setup.Alive, held, party);
    }

    internal static PlayerItems? Seed(ContainerLedger ledger, string refKey, ActorSetup setup)
    {
        if (!setup.Complete) return ledger.Find(refKey);
        var held = ledger.Find(refKey) ?? ledger.Freeze(refKey, setup.Stacks);
        ApplyDeathStacks(ledger, refKey, held, setup);
        return held;
    }

    public static void ApplyDeathStacks(ContainerLedger ledger, string refKey, PlayerItems held, ActorSetup setup)
    {
        if (setup is not { Complete: true } || ledger.HasDeathLoot(refKey)) return;
        if (setup.DeathStacks is null && setup.DeathEntries is null) return;
        if (setup.DeathStacks is { } death)
            foreach (var stack in death) held.Add(stack.Id, stack.Count);
        if (setup.DeathEntries is { } entries)
            foreach (var entry in entries) held.Add(entry.Id, entry.State, entry.Count);
        ledger.MarkDeathLoot(refKey);
    }

    public static IReadOnlyList<InventoryStack>? BaseStacks(ActorSetup? actor, Func<IReadOnlyList<InventoryStack>?> container) =>
        actor is { Complete: true } ? actor.Stacks : container();

    public static void ApplyDeathStacksIfDead(ContainerLedger ledger, string refKey, PlayerItems held, Func<bool> isDead, Func<ActorSetup?> read)
    {
        if (ledger.HasDeathLoot(refKey) || !isDead()) return;
        if (read() is { Complete: true } setup) ApplyDeathStacks(ledger, refKey, held, setup);
    }

    public static ActorInventory? OpenPickpocket(
        string refKey, string baseKey, IActorRecords records, ContainerLedger ledger, TradeParty party, PickpocketContext pick, out string refusal)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(party.Player);
        ArgumentNullException.ThrowIfNull(party.PriceFactor);
        ArgumentNullException.ThrowIfNull(pick);
        refusal = string.Empty;
        var offer = PickpocketRules.Offer(pick.Target, pick.PlayerSneaking);
        if (offer == PickpocketOffer.NotOffered) { refusal = NotOfferedText; return null; }
        if (records.Read(refKey, baseKey) is not { } setup) { refusal = MissingText; return null; }
        if (offer == PickpocketOffer.AlreadyCaught) { refusal = setup.Name + AlreadyCaughtSuffix; return null; }
        var held = ledger.Find(refKey);
        if (held is null)
        {
            if (!setup.Complete) { refusal = PartialText; return null; }
            held = ledger.Freeze(refKey, setup.Stacks);
        }
        if (setup.Complete && !ledger.HasOutfitSeeded(refKey) && setup.OutfitStacks is { } outfit)
        {
            foreach (var stack in outfit)
                if (stack.Count > 0) held.Add(stack.Id, stack.Count);
            ledger.MarkOutfitSeeded(refKey);
        }
        return new ActorInventory(setup.Name, true, held, party, pick, ledger, refKey);
    }

    public static ActorInventory? OpenVendor(
        string npcRefKey, string npcBaseKey, VendorStock stock, ContainerLedger ledger, TradeParty party, out string refusal,
        VendorClock? clock = null)
    {
        var (chestKey, chestBaseKey, actors, chests) = stock;
        var (player, capsId, priceFactor, _) = party;
        var (nowGameHours, respawnDays) = clock ?? new VendorClock(double.NaN);
        ArgumentNullException.ThrowIfNull(actors);
        ArgumentNullException.ThrowIfNull(chests);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(priceFactor);
        if (string.IsNullOrEmpty(capsId)) throw new ArgumentException("A caps item id is required; resolve it from Radicle (MISC Caps001) instead of trusting the caller.", nameof(capsId));
        refusal = string.Empty;
        if (actors.Read(npcRefKey, npcBaseKey) is not { } actor) { refusal = MissingText; return null; }
        var held = ledger.Find(chestKey);
        var restockDue = held is not null && double.IsFinite(nowGameHours) && ledger.VendorRestockDue(chestKey, nowGameHours, respawnDays);
        if (held is null || restockDue)
        {
            if (chests.Read(chestKey, chestBaseKey) is not { } chest) { refusal = held is null ? NoStockText : string.Empty; if (held is not null) return new ActorInventory(actor.Name, true, held, new TradeParty(player, capsId, priceFactor), null, ledger, chestKey); return null; }
            if (held is null) held = ledger.Freeze(chestKey, chest.Stacks);
            else held = ledger.Restock(chestKey, chest.Stacks);
            held.Add(capsId, ledger.Find(InvestedPrefix + chestKey)?.CountOf(capsId) ?? 0);
            if (double.IsFinite(nowGameHours)) ledger.MarkVendorSeeded(chestKey, nowGameHours);
        }
        return new ActorInventory(actor.Name, true, held, new TradeParty(player, capsId, priceFactor), null, ledger, chestKey);
    }

    public void Add(string id, int count)
    {
        if (count <= 0) return;
        var mark = _revision.Mark();
        _items.Add(id, count);
        _revision.Bump(mark);
    }

    public bool Remove(string id, int count)
    {
        var mark = _revision.Mark();
        if (!_items.Remove(id, count)) return false;
        _revision.Bump(mark);
        return true;
    }

    public double PriceFactor(BarterSide side) => _priceFactor(side);

    string IBarterLedger.Refusal(BarterSide side, string itemId)
    {
        if (string.Equals(itemId, _capsId, StringComparison.OrdinalIgnoreCase))
            return CapsLineText;
        if (side == BarterSide.Player && TradePolicy is { } policy)
        {
            bool isStolen = _player.Entries.Any(e => string.Equals(e.Id, itemId, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(e.State?.StolenOwner));
            if (!policy.AllowsStolen(isStolen))
                return RecordBarterRules.StolenRefusalText;
            if (!policy.AllowsItem(itemId, ItemKeywords?.Invoke(itemId)))
                return RecordBarterRules.NotBoughtText;
        }
        return string.Empty;
    }

    public ActionResult Commit(IReadOnlyList<BarterLine> basket, int playerNet)
    {
        var caps = PlayerCaps;
        var result = ActorBarterCommit.Commit(_player, _items, _capsId, _revision, basket, playerNet);
        if (!result.Ok || Traded is not { } traded) return result;
        foreach (var line in basket)
            traded(line.Side == BarterSide.Player ? ContainerSide.Player : ContainerSide.Container, line.ItemId, line.Count);
        var gained = PlayerCaps - caps;
        if (gained != 0) traded(gained > 0 ? ContainerSide.Container : ContainerSide.Player, _capsId, Math.Abs(gained));
        return result;
    }

    public ActionResult Invest()
    {
        var amount = InvestAmount;
        var mark = _revision.Mark();
        if (amount <= 0 || !_player.MoveTo(_items, _capsId, amount)) return new(false, NoInvestText);
        _ledger!.Freeze(InvestedPrefix + _refKey, Array.Empty<InventoryStack>()).Add(_capsId, amount);
        _revision.Bump(mark);
        Traded?.Invoke(ContainerSide.Player, _capsId, amount);
        return new(true, GameText.Of("sInvestedInStore", string.Empty));
    }

    string IContainerInventory.Refusal(ContainerSide from, string itemId, int count) =>
        ContainerRefusal(from, itemId, null, count);

    string IContainerInventory.Refusal(ContainerSide from, string itemId, ItemState? state, int count) =>
        ContainerRefusal(from, itemId, state, count);

    private string ContainerRefusal(ContainerSide from, string itemId, ItemState? state, int count)
    {
        if (_pick is not null)
        {
            if (from == ContainerSide.Container && !ActorBarterCommit.CanTakeItem(_pick, itemId))
                return NotOfferedText;
            var src = from == ContainerSide.Player ? _player : _items;
            var available = state is null ? src.CountOf(itemId) : src.CountOf(itemId, state);
            return count <= 0 || available < count ? NotEnoughText : string.Empty;
        }
        if (_alive) return AliveText;
        var source = from == ContainerSide.Container ? _items : _player;
        var held = state is null ? source.CountOf(itemId) : source.CountOf(itemId, state);
        return count <= 0 || held < count ? NotEnoughText : string.Empty;
    }

    public int Chance(ContainerSide from, string itemId) => Chance(from, itemId, 1);

    public int Chance(ContainerSide from, string itemId, int count) =>
        ActorBarterCommit.PickpocketChance(_pick, from, itemId, count, PlantedExplosive);

    public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count) =>
        Transfer(from, itemId, null, count);

    public ContainerTransferResult Transfer(ContainerSide from, string itemId, ItemState? state, int count)
    {
        var result = ActorBarterCommit.Transfer(
            _pick, _ledger, _refKey, _alive, _items, _player, _revision,
            (side, id, qty) => ContainerRefusal(side, id, state, qty), from, itemId, state, count, PlantedExplosive, out var caught, out var planted);
        if (caught) WasCaught = true;
        if (planted) PlantedExplosive = true;
        return result;
    }

    private static List<InventoryStack> FilterPickpocketable(IReadOnlyList<InventoryStack> stacks, PickpocketContext pick)
    {
        var result = new List<InventoryStack>(stacks.Count);
        for (var i = 0; i < stacks.Count; i++)
            if (ActorBarterCommit.CanTakeItem(pick, stacks[i].Id)) result.Add(stacks[i]);
        return result;
    }

    private static List<ItemEntry> FilterPickpocketable(IReadOnlyList<ItemEntry> entries, PickpocketContext pick)
    {
        var result = new List<ItemEntry>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
            if (ActorBarterCommit.CanTakeItem(pick, entries[i].Id)) result.Add(entries[i]);
        return result;
    }

    private List<ItemEntry> FilterNotCaps(IReadOnlyList<ItemEntry> entries)
    {
        var result = new List<ItemEntry>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
            if (!string.Equals(entries[i].Id, _capsId, StringComparison.OrdinalIgnoreCase)) result.Add(entries[i]);
        return result;
    }

    private List<InventoryStack> FilterNotCaps(IReadOnlyList<InventoryStack> stacks)
    {
        var result = new List<InventoryStack>(stacks.Count);
        for (var i = 0; i < stacks.Count; i++)
            if (NotCaps(stacks[i])) result.Add(stacks[i]);
        return result;
    }

    private bool NotCaps(InventoryStack stack) => !string.Equals(stack.Id, _capsId, StringComparison.OrdinalIgnoreCase);
}
