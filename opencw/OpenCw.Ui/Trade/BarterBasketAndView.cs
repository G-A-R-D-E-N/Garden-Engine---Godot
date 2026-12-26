using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;

namespace OpenCommonwealth.Services.Ui.Trade;

public sealed record BarterRow(BarterSide Side, string Id, string Name, int Available, int Staged, int Price, ItemState? State = null, bool Tagged = false)
{
    public string RowKey => ItemStateRow.KeyOf(Id, State);
}

internal enum BarterConfirming
{
    None,
    Discard,
    Invest,
    Trade,
}

internal sealed class BarterBasket
{
    private readonly Dictionary<(BarterSide Side, string Id, ItemState? State), int> _items = new();

    public bool IsEmpty => _items.Count == 0;

    public int StagedOf(BarterSide side, string id, ItemState? state = null) =>
        _items.TryGetValue((side, id, state), out var count) ? count : 0;

    public void AddOne(BarterSide side, string id, int currentStaged, ItemState? state = null) =>
        _items[(side, id, state)] = currentStaged + 1;

    public void AddCount(BarterSide side, string id, int currentStaged, int count, ItemState? state = null)
    {
        if (count <= 0) return;
        _items[(side, id, state)] = currentStaged + count;
    }

    public void RemoveOne(BarterSide side, string id, int currentStaged, ItemState? state = null)
    {
        if (currentStaged <= 1) _items.Remove((side, id, state));
        else _items[(side, id, state)] = currentStaged - 1;
    }

    public void Clear() => _items.Clear();

    public IReadOnlyList<BarterLine> Lines() =>
        _items.OrderBy(pair => pair.Key.Side)
            .ThenBy(pair => pair.Key.Id, StringComparer.Ordinal)
            .ThenBy(pair => ItemStateRow.KeyOf(pair.Key.Id, pair.Key.State), StringComparer.Ordinal)
            .Select(pair => new BarterLine(pair.Key.Side, pair.Key.Id, pair.Value, pair.Key.State)).ToList();

    public bool Prune(IBarterRules rules)
    {
        var changed = false;
        foreach (var pair in _items.ToList())
        {
            var stacks = pair.Key.Side == BarterSide.Player ? rules.PlayerStacks : rules.VendorStacks;
            var stack = stacks.FirstOrDefault(s => s.Id == pair.Key.Id && Equals(s.State, pair.Key.State));
            if (stack is null || stack.Count <= 0)
            {
                _items.Remove(pair.Key);
                changed = true;
            }
            else if (pair.Value > stack.Count)
            {
                _items[pair.Key] = stack.Count;
                changed = true;
            }
        }
        return changed;
    }
}

internal static class BarterViewProjection
{
    public const string NoPrice = "--";
    public const string NotAvailableText = "Not available.";
    public const string BuyWord = "$BUY";
    public const string SellWord = "$SELL";
    public const string AcceptWord = "$ACCEPT";
    public const string CancelWord = "$CANCEL";
    public const string ResetWord = "$RESET";
    public const string InvestWord = "$INVEST";
    public const string ExitWord = "$EXIT";

    public static string PriceText(int price) => price < 0 ? NoPrice : price.ToString(CultureInfo.InvariantCulture) + " caps";

    public static string TextOf(BarterRow row)
    {
        var text = row.Name + " x " + row.Available.ToString(CultureInfo.InvariantCulture);
        if (row.Tagged) text += ComponentSearchTags.TagGlyph;
        if (row.Staged > 0) text += " (" + row.Staged.ToString(CultureInfo.InvariantCulture) + " staged)";
        return text + " - " + PriceText(row.Price);
    }

    public static IReadOnlyList<BarterRow> BuildRows(IBarterRules rules, BarterSide side, BarterBasket basket, TradeCategory category = TradeCategory.All)
    {
        var stacks = side == BarterSide.Player ? rules.PlayerStacks : rules.VendorStacks;
        return stacks
            .Where(stack => !string.IsNullOrWhiteSpace(stack.Id) && stack.Count > 0 && TradeCategories.Matches(category, stack.Category))
            .Select(stack =>
            {
                var staged = basket.StagedOf(side, stack.Id, stack.State);
                return new BarterRow(side, stack.Id, stack.Name, Math.Max(0, stack.Count - staged), staged, rules.UnitPrice(side, stack.Id), stack.State, ComponentSearchTags.ItemContainsTaggedComponent(stack.Id));
            })
            .ToList();
    }

    public static IReadOnlyList<MenuHint> BuildHints(bool isConfirming, BarterSide side, bool isPickingQuantity = false)
    {
        if (isConfirming || isPickingQuantity)
            return new[] { new MenuHint(MenuInputAction.Accept, AcceptWord), new MenuHint(MenuInputAction.Back, CancelWord) };
        return new List<MenuHint>
        {
            new(MenuInputAction.Accept, side == BarterSide.Player ? SellWord : BuyWord),
            new(MenuInputAction.Favourite, AcceptWord),
            new(MenuInputAction.Compare, ResetWord),
            new(MenuInputAction.TabNext, InvestWord),
            new(MenuInputAction.Back, ExitWord),
        };
    }

    public static IReadOnlyList<MenuTextLine> BuildDetailLines(
        IBarterRules rules,
        BarterConfirming confirming,
        string listHeader,
        BarterRow? selected,
        BarterBasket basket,
        BarterQuote? quote,
        bool isPickingQuantity = false,
        BarterRow? pickingRow = null,
        int pickingQuantity = 0)
    {
        if (confirming == BarterConfirming.Discard)
            return new[] { new MenuTextLine("Drop the staged items and leave?", LineTone.Heading) };
        if (confirming == BarterConfirming.Invest)
            return new[]
            {
                new MenuTextLine("Invest " + rules.InvestAmount.ToString(CultureInfo.InvariantCulture) + " caps in this vendor?",
                    LineTone.Heading),
            };
        if (isPickingQuantity && pickingRow is not null)
            return new[]
            {
                new MenuTextLine("How many " + pickingRow.Name + "?", LineTone.Heading),
                new MenuTextLine(pickingQuantity.ToString(CultureInfo.InvariantCulture) + " / " + pickingRow.Available.ToString(CultureInfo.InvariantCulture)),
            };
        var lines = new List<MenuTextLine>
        {
            new(listHeader, LineTone.Heading),
        };
        if (selected is { } row)
            lines.Add(new MenuTextLine(row.Name + ": " + PriceText(row.Price) + " each"));
        if (basket.IsEmpty) return lines;
        lines.Add(new MenuTextLine("Basket", LineTone.Heading));
        foreach (var line in basket.Lines())
            lines.Add(new MenuTextLine((line.Side == BarterSide.Player ? "Sell " : "Buy ") + NameOf(rules, line) + " x "
                + line.Count.ToString(CultureInfo.InvariantCulture)));
        if (quote is not null)
        {
            var payout = quote.PlayerNet >= 0 ? Math.Min(quote.PlayerNet, rules.VendorCaps) : quote.PlayerNet;
            lines.Add(quote.PlayerNet >= 0
                ? new MenuTextLine("You receive " + payout.ToString(CultureInfo.InvariantCulture) + " caps")
                : new MenuTextLine("You pay " + (-(long)quote.PlayerNet).ToString(CultureInfo.InvariantCulture) + " caps"));
            if (!quote.CanCommit)
                lines.Add(new MenuTextLine(quote.Refusal.Length > 0 ? quote.Refusal : NotAvailableText, LineTone.Bad));
            else if (quote.PlayerNet > 0 && rules.VendorCaps < quote.PlayerNet)
                lines.Add(new MenuTextLine("Vendor only has " + rules.VendorCaps.ToString(CultureInfo.InvariantCulture) + " caps.", LineTone.Bad));
        }
        return lines;
    }

    public static IReadOnlyList<CardEntry> BuildCardEntries(bool isConfirming, BarterRow? selected) =>
        !isConfirming && selected is { Price: >= 0 } row
            ? new CardEntry[] { new(CardEntry.ValueKey, row.Price.ToString(CultureInfo.InvariantCulture)) }
            : Array.Empty<CardEntry>();

    private static string NameOf(IBarterRules rules, BarterLine line)
    {
        var stacks = line.Side == BarterSide.Player ? rules.PlayerStacks : rules.VendorStacks;
        return stacks.FirstOrDefault(stack => stack.Id == line.ItemId && Equals(stack.State, line.State))?.Name
            ?? stacks.FirstOrDefault(stack => stack.Id == line.ItemId)?.Name
            ?? line.ItemId;
    }
}
