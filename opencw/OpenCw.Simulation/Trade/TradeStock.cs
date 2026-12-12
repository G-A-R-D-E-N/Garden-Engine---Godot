using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Trade;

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
    public const string VendorShortText = "The vendor is short of caps.";
    public const string PlaceText = "You cannot place items in a container while pickpocketing.";
    public const string CaughtText = "You've been caught pickpocketing.";
    public const string AlreadyCaughtSuffix = " has already caught you.";
    public const string NotOfferedText = "Not available.";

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

    private ActorInventory(string name, bool alive, PlayerItems items, PlayerItems player, string capsId, Func<BarterSide, double> priceFactor, double carryLimit,
        PickpocketContext? pick = null, ContainerLedger? ledger = null, string refKey = "")
    {
        _pick = pick;
        _ledger = ledger;
        _refKey = refKey;
        _name = name;
        _alive = alive;
        _items = items;
        _player = player;
        _revision = new InventoryRevision(player, items);
        _capsId = capsId;
        _priceFactor = priceFactor;
        CarryLimit = carryLimit;
    }

    public string VendorName => _name;

    public string Title => _name;

    public ContainerMode Mode => _pick is null ? ContainerMode.Loot : ContainerMode.Pickpocket;

    public bool WasCaught { get; private set; }

    public double CarryLimit { get; }

    public int Revision => _revision.Value;

    public int PlayerCaps => _player.CountOf(_capsId);

    public int VendorCaps => _items.CountOf(_capsId);

    public IReadOnlyList<InventoryStack> PlayerStacks => _player.Stacks;

    public IReadOnlyList<InventoryStack> ContainerStacks => _items.Stacks;

    IReadOnlyList<InventoryStack> IBarterLedger.PlayerStacks => FilterNotCaps(_player.Stacks);

    IReadOnlyList<InventoryStack> IBarterLedger.VendorStacks => FilterNotCaps(_items.Stacks);

    public bool CanInvest => false;

    public int InvestAmount => 0;

    public static ActorInventory? Open(
        string refKey, string baseKey, IActorRecords records, ContainerLedger ledger, PlayerItems player,
        string capsId, Func<BarterSide, double> priceFactor, out string refusal, double carryLimit = 0)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(priceFactor);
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
        return new ActorInventory(setup.Name, setup.Alive, held, player, capsId, priceFactor, carryLimit);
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
        if (setup is not { Complete: true, DeathStacks: { } death } || ledger.HasDeathLoot(refKey)) return;
        foreach (var stack in death) held.Add(stack.Id, stack.Count);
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
        string refKey, string baseKey, IActorRecords records, ContainerLedger ledger, PlayerItems player,
        string capsId, Func<BarterSide, double> priceFactor, PickpocketContext pick, out string refusal, double carryLimit = 0)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(priceFactor);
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
        return new ActorInventory(setup.Name, true, held, player, capsId, priceFactor, carryLimit, pick, ledger, refKey);
    }

    public static ActorInventory? OpenVendor(
        string npcRefKey, string npcBaseKey, string chestKey, string chestBaseKey, IActorRecords actors, IContainerRecords chests,
        ContainerLedger ledger, PlayerItems player, string capsId, Func<BarterSide, double> priceFactor, out string refusal,
        double nowGameHours = double.NaN, int respawnDays = BarterSettings.DefaultRespawnDays)
    {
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
            if (chests.Read(chestKey, chestBaseKey) is not { } chest) { refusal = held is null ? NoStockText : string.Empty; if (held is not null) return new ActorInventory(actor.Name, true, held, player, capsId, priceFactor, 0); return null; }
            if (held is null) held = ledger.Freeze(chestKey, chest.Stacks);
            else held = ledger.Restock(chestKey, chest.Stacks);
            if (double.IsFinite(nowGameHours)) ledger.MarkVendorSeeded(chestKey, nowGameHours);
        }
        return new ActorInventory(actor.Name, true, held, player, capsId, priceFactor, 0);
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

    string IBarterLedger.Refusal(BarterSide side, string itemId) =>
        string.Equals(itemId, _capsId, StringComparison.OrdinalIgnoreCase) ? CapsLineText : string.Empty;

    public ActionResult Commit(IReadOnlyList<BarterLine> basket, int playerNet) =>
        ActorBarterCommit.Commit(_player, _items, _capsId, _revision, basket, playerNet);

    public ActionResult Invest() => new(false, NoInvestText);

    string IContainerInventory.Refusal(ContainerSide from, string itemId, int count) =>
        ContainerRefusal(from, itemId, count);

    private string ContainerRefusal(ContainerSide from, string itemId, int count)
    {
        if (_pick is not null)
            return from == ContainerSide.Player ? PlaceText : count <= 0 || _items.CountOf(itemId) < count ? NotEnoughText : string.Empty;
        if (_alive) return AliveText;
        var source = from == ContainerSide.Container ? _items : _player;
        return count <= 0 || source.CountOf(itemId) < count ? NotEnoughText : string.Empty;
    }

    public int Chance(ContainerSide from, string itemId) => Chance(from, itemId, 1);

    public int Chance(ContainerSide from, string itemId, int count) =>
        ActorBarterCommit.PickpocketChance(_pick, from, itemId, count);

    public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count)
    {
        var result = ActorBarterCommit.Transfer(
            _pick, _ledger, _refKey, _alive, _items, _player, _revision,
            ContainerRefusal, from, itemId, count, out var caught);
        if (caught) WasCaught = true;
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
