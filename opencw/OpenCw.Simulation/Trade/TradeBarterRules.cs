namespace OpenCommonwealth.Services.Ui.Trade
{
using System;
using OpenCommonwealth.Services.Ui.Records;

public sealed record BarterSettings(
    float Max = 3.5f,
    float Min = 2.0f,
    float BuyMax = 1.2f,
    float SellMax = 0.8f,
    float BuyMin = 1.05f)
{
    public const string MaxSetting = "fBarterMax";
    public const string MinSetting = "fBarterMin";
    public const string BuyMaxSetting = "fBarterBuyMax";
    public const string SellMaxSetting = "fBarterSellMax";
    public const string BuyMinSetting = "fMinBuyMult";

    public const string RespawnDaysSetting = "iDaysToRespawnVendor";
    public const int DefaultRespawnDays = 2;

    public static BarterSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = new BarterSettings();
        return new BarterSettings(
            PickpocketSettings.Value(reader, MaxSetting, d.Max),
            PickpocketSettings.Value(reader, MinSetting, d.Min),
            PickpocketSettings.Value(reader, BuyMaxSetting, d.BuyMax),
            PickpocketSettings.Value(reader, SellMaxSetting, d.SellMax),
            PickpocketSettings.Value(reader, BuyMinSetting, d.BuyMin));
    }

    public static int RespawnDays(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return GmstSettings.Int(reader, RespawnDaysSetting) is { } days && days > 0 ? days : DefaultRespawnDays;
    }
}

public static class BarterFormula
{
    public static float Multiplier(BarterSettings s, float charisma, bool selling, float perk = 1f)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (!float.IsFinite(charisma) || !float.IsFinite(perk)) return 1f;
        var m = s.Max - (s.Max - s.Min) * charisma * 0.1f;
        if (!selling)
        {
            var buy = MathF.Max(m, 1f) * perk;
            return MathF.Max(buy, s.BuyMax);
        }
        var sell = m > 0f ? 1f / m : 1f;
        if (sell < 0f || sell > 1f) sell = 1f;
        sell *= perk;
        return MathF.Min(sell, s.SellMax);
    }
}
}

namespace OpenCommonwealth.Services.Ui.Trade
{
using OpenCommonwealth.Services.Ui.Dialogs;

public enum TradeRoute
{
    NotTrade,
    NoVendorChest,
    Barter,
}

public interface IVendorChests
{
    string? ChestKey(string npcRefKey, string npcBaseKey);
}

public sealed class NoVendorChests : IVendorChests
{
    public string? ChestKey(string npcRefKey, string npcBaseKey) => null;
}

public sealed record NpcTradeDecision(TradeRoute Route, string? ChestKey = null);

public static class NpcTradeRoute
{
    public static NpcTradeDecision Decide(DialogueOutcome outcome, IVendorChests chests, string npcRefKey, string npcBaseKey)
    {
        if (outcome != DialogueOutcome.Trade) return new NpcTradeDecision(TradeRoute.NotTrade);
        return chests.ChestKey(npcRefKey, npcBaseKey) is { Length: > 0 } chest
            ? new NpcTradeDecision(TradeRoute.Barter, chest)
            : new NpcTradeDecision(TradeRoute.NoVendorChest);
    }
}
}

namespace OpenCommonwealth.Services.Ui.Trade
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;

public interface IBarterRules
{
    string VendorName { get; }

    string PlayerListHeader { get; }

    string VendorListHeader { get; }

    int Revision { get; }

    int PlayerCaps { get; }

    int VendorCaps { get; }

    IReadOnlyList<BarterStack> PlayerStacks { get; }

    IReadOnlyList<BarterStack> VendorStacks { get; }

    bool CanInvest { get; }

    int InvestAmount { get; }

    string InvestPrompt => string.Empty;

    double CarryLimit => double.PositiveInfinity;

    double PlayerWeight => 0;

    int UnitPrice(BarterSide side, string itemId);

    string Refusal(BarterSide side, string itemId);

    BarterQuote Quote(IReadOnlyList<BarterLine> basket);

    ActionResult Commit(IReadOnlyList<BarterLine> basket);

    ActionResult Invest();
}

public sealed record VendorTradePolicy(
    IReadOnlySet<string>? BuySellFormIds = null,
    bool NotBuySellList = false,
    bool BuysStolen = false,
    bool OnlyBuysStolen = false,
    bool AcceptsAllItems = false)
{
    public static VendorTradePolicy Unrestricted { get; } = new(BuysStolen: true, AcceptsAllItems: true);

    public bool AllowsStolen(bool isStolen)
    {
        if (OnlyBuysStolen) return isStolen;
        return !isStolen || BuysStolen;
    }

    public bool AllowsItem(string itemId, IReadOnlyCollection<string>? itemKeywords = null)
    {
        if (AcceptsAllItems || BuySellFormIds is null || BuySellFormIds.Count == 0)
            return true;
        bool matched = BuySellFormIds.Contains(itemId);
        if (!matched && itemKeywords is not null)
        {
            foreach (var keyword in itemKeywords)
            {
                if (BuySellFormIds.Contains(keyword)) { matched = true; break; }
            }
        }
        return NotBuySellList ? !matched : matched;
    }
}

public sealed class RecordBarterRules : IBarterRules
{
    public const string NoPriceText = "No price is known for this item.";
    public const string BadCountText = "Each line needs at least one item.";
    public const string NotBoughtText = "The vendor doesn't buy that type of item.";
    public const string StolenRefusalText = "The vendor won't buy stolen goods.";
    public const string TooLargeText = ActorBarterCommit.TooLargeText;
    public const string MissingHeader = "";
    public const int MaxUnitPrice = 10_000_000;

    private readonly IBarterLedger _ledger;
    private readonly IItemRecords _items;
    private readonly Func<string?>? _playerListHeader;
    private readonly Func<string?>? _vendorListHeader;
    private readonly Func<string?>? _investPrompt;
    private readonly VendorTradePolicy? _policy;
    private readonly Func<string, IReadOnlyCollection<string>?>? _itemKeywords;

    public RecordBarterRules(IBarterLedger ledger, IItemRecords items, Func<string?>? playerListHeader = null,
        Func<string?>? vendorListHeader = null, Func<string?>? investPrompt = null,
        VendorTradePolicy? vendorPolicy = null, Func<string, IReadOnlyCollection<string>?>? itemKeywords = null)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(items);
        _ledger = ledger;
        _items = items;
        _playerListHeader = playerListHeader;
        _vendorListHeader = vendorListHeader;
        _investPrompt = investPrompt;
        _policy = vendorPolicy;
        _itemKeywords = itemKeywords;
    }

    public string VendorName => _ledger.VendorName;

    public string PlayerListHeader => _playerListHeader?.Invoke() is { Length: > 0 } header ? header : MissingHeader;

    public string VendorListHeader => _vendorListHeader?.Invoke() is { Length: > 0 } header ? header : MissingHeader;

    public int Revision => _ledger.Revision;

    public int PlayerCaps => _ledger.PlayerCaps;

    public int VendorCaps => _ledger.VendorCaps;

    public IReadOnlyList<BarterStack> PlayerStacks => DescribeAll(_ledger.PlayerEntries);

    public IReadOnlyList<BarterStack> VendorStacks => DescribeAll(_ledger.VendorEntries);

    public bool CanInvest => _ledger.CanInvest;

    public int InvestAmount => _ledger.InvestAmount;

    public double CarryLimit => _ledger.CarryLimit;

    public double PlayerWeight => _ledger.PlayerStacks.Sum(stack => _items.Find(stack.Id)?.CarryWeight is { } weight && double.IsFinite(weight) && weight > 0 ? weight * Math.Max(0, stack.Count) : 0);

    public string InvestPrompt => _investPrompt?.Invoke() is { Length: > 0 } template
        ? template.Replace("%u", InvestAmount.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        : string.Empty;

    public int UnitPrice(BarterSide side, string itemId)
    {
        var value = _items.Find(itemId)?.Value ?? 0;
        var factor = _ledger.PriceFactor(side);
        if (value <= 0 || !double.IsFinite(factor) || factor <= 0)
            return 0;
        return (int)Math.Clamp(Math.Round(value * factor, MidpointRounding.AwayFromZero), 1, MaxUnitPrice);
    }

    public string Refusal(BarterSide side, string itemId)
    {
        var reason = _ledger.Refusal(side, itemId);
        if (reason.Length > 0)
            return reason;
        if (side == BarterSide.Player && _policy is { } policy)
        {
            bool isStolen = _ledger.PlayerEntries.Any(e => string.Equals(e.Id, itemId, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(e.State?.StolenOwner));
            if (!policy.AllowsStolen(isStolen))
                return StolenRefusalText;
            if (!policy.AllowsItem(itemId, _itemKeywords?.Invoke(itemId)))
                return NotBoughtText;
        }
        return _items.Find(itemId)?.Value is > 0 ? string.Empty : NoPriceText;
    }

    public BarterQuote Quote(IReadOnlyList<BarterLine> basket)
    {
        if (basket.Any(line => line.Count <= 0))
            return new BarterQuote(0, false, BadCountText);
        long total;
        try
        {
            total = basket.Sum(line => checked((long)UnitPrice(line.Side, line.ItemId) * line.Count * (line.Side == BarterSide.Player ? 1 : -1)));
        }
        catch (OverflowException)
        {
            return new BarterQuote(0, false, TooLargeText);
        }
        if (Math.Abs(total) > int.MaxValue)
            return new BarterQuote(0, false, TooLargeText);
        var net = (int)total;
        if (net < 0 && PlayerCaps < -net)
            return new BarterQuote(net, false, "Not enough caps.");
        return new BarterQuote(net, true);
    }

    public ActionResult Commit(IReadOnlyList<BarterLine> basket)
    {
        foreach (var line in basket)
            if (Refusal(line.Side, line.ItemId) is { Length: > 0 } reason)
                return new ActionResult(false, reason);
        var quote = Quote(basket);
        if (!quote.CanCommit)
            return new ActionResult(false, quote.Refusal);
        var transferNet = quote.PlayerNet > 0 ? Math.Min(quote.PlayerNet, VendorCaps) : quote.PlayerNet;
        return _ledger.Commit(basket, transferNet);
    }

    public ActionResult Invest() => _ledger.Invest();

    private IReadOnlyList<BarterStack> DescribeAll(IReadOnlyList<ItemEntry> entries)
    {
        var result = new List<BarterStack>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            if (Describe(entries[i]) is { } described)
                result.Add(described);
        }
        return result;
    }

    private BarterStack? Describe(ItemEntry entry)
    {
        var custom = !string.IsNullOrWhiteSpace(entry.State.CustomName) ? entry.State.CustomName : null;
        var state = entry.State.IsPlain ? null : entry.State;
        if (_items.Find(entry.Id) is { } item)
            return item.IsPlayable ? new BarterStack(entry.Id, custom ?? item.Name, entry.Count, state) { Category = TradeCategories.FromItemCategory(_items.CategoryOf(item)) } : null;
        return new BarterStack(entry.Id, custom ?? entry.Id, entry.Count, state);
    }
}
}

namespace OpenCommonwealth.Services.Ui.Trade
{
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

public sealed class VendorChests(IVendorRecords records) : IVendorChests
{
    public string? ChestKey(string npcRefKey, string npcBaseKey) => Resolve(npcRefKey, npcBaseKey).FirstOrDefault();

    public IReadOnlyList<string> Resolve(string npcRefKey, string npcBaseKey)
    {
        var chests = new List<string>();
        foreach (var (keyword, reference) in records.LinkedRefs(npcRefKey))
            if (records.VendorKeywords.Contains(keyword)) Add(chests, reference);
        foreach (var chest in records.FactionChests(npcBaseKey)) Add(chests, chest);
        return chests;
    }

    private static void Add(List<string> chests, string? reference)
    {
        if (!string.IsNullOrEmpty(reference) && !chests.Contains(reference)) chests.Add(reference);
    }
}
}
