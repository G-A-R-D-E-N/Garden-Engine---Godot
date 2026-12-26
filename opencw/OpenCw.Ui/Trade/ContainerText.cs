using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;

namespace OpenCommonwealth.Services.Ui.Trade;

public enum ContainerSortOrder { Name, Weight, Value, ValuePerWeight }

public readonly record struct ContainerStateKey(
    int Revision,
    ContainerSide Side,
    ContainerMode Mode,
    ContainerSortOrder SortOrder);

public readonly record struct ContainerFilterKey(
    TradeCategory ContainerCategory,
    TradeCategory PlayerCategory,
    int SelectedIndex,
    int PickQuantity);

public readonly record struct ContainerViewportKey(
    int ContainerScroll,
    int PlayerScroll,
    int Width,
    int Height,
    bool UsingController);

public readonly record struct ContainerRefreshKey(
    ContainerStateKey State,
    ContainerFilterKey Filter,
    ContainerViewportKey Viewport);

public sealed record ContainerRow(ContainerSide Side, string Id, string Name, int Count, double Weight = 0, int Value = 0, bool Stolen = false, ItemState? State = null, bool Tagged = false)
{
    public string RowKey => ItemStateRow.KeyOf(Id, State);
}

public static class ContainerText
{
    public const string Empty = "Empty";
    public const string Owned = "Owned";
    public const string Theft = "Owned. Taking is theft.";
    public const string OverEncumbered = "Over-encumbered";
    public const string Changed = "Inventory changed.";
    public const string Unavailable = "unavailable";
    public const string Failed = "That didn't work.";
    public const string Accept = "$ACCEPT";
    public const string Cancel = "$CANCEL";
    public const string Close = "$EXIT";
    public const string Take = "$TAKE";
    public const string Store = "$STORE";
    public const string Steal = "$STEAL";
    public const string Place = "$PLACE";
    public const string Unload = "$UNLOAD";
    public const string Load = "$LOAD";
    public const string TakeAll = "$TAKE ALL";
    public const string UnloadAll = "$UNLOAD ALL";

    private static readonly Dictionary<ContainerMode, string> ModeByContainerMode = new()
    {
        [ContainerMode.Steal] = "Steal",
        [ContainerMode.Pickpocket] = "Pickpocket",
        [ContainerMode.Teammate] = "Teammate",
        [ContainerMode.PowerArmor] = "Power armor",
        [ContainerMode.Reload] = "Reload",
        [ContainerMode.Workbench] = "Workbench",
    };

    public const string StolenMark = "$ ";

    public static string Marked(ContainerRow row, string text)
    {
        var marked = row.Stolen ? StolenMark + text : text;
        return row.Tagged ? marked + ComponentSearchTags.TagGlyph : marked;
    }

    public static string Label(SwfTranslations? words, string key, string fallback) =>
        words is not null && words.Has(key) ? words.Resolve(key) : fallback;

    public static string Mode(ContainerMode mode) =>
        ModeByContainerMode.GetValueOrDefault(mode, "Loot");

    public static string Verb(ContainerMode mode, bool fromContainer)
    {
        if (mode == ContainerMode.Reload) return fromContainer ? Unload : Load;
        if (mode == ContainerMode.Pickpocket) return fromContainer ? Steal : Place;
        if (mode == ContainerMode.Steal && fromContainer) return Steal;
        return fromContainer ? Take : Store;
    }

    private static readonly Dictionary<ContainerMode, string> TakeAllLabelByContainerMode = new()
    {
        [ContainerMode.Reload] = UnloadAll,
    };

    public static string TakeAllLabel(ContainerMode mode) =>
        TakeAllLabelByContainerMode.GetValueOrDefault(mode, TakeAll);

    public static string Header(ContainerMode mode, double weight, double limit)
    {
        var text = "Weight " + NumberText.Format(weight) + (double.IsFinite(limit) ? " / " + NumberText.Format(limit) : string.Empty);
        var owned = mode == ContainerMode.Steal ? " (" + Owned + ")" : string.Empty;
        return Mode(mode) + owned + " | " + text;
    }

    public static string Count(int count, double weight, int value) =>
        FormattableString.Invariant($"Count {count}, weight {NumberText.Format(weight)}, value {value}");

    public static string ValuePerWeight(double value) => "Value per weight " + NumberText.Format(value);

    public static string Chance(int chance, bool fromContainer) =>
        FormattableString.Invariant($"{chance}% to {(fromContainer ? "steal" : "place")}");

    public static string Quantity(int count, int available) => FormattableString.Invariant($"Quantity {count} of {available}");

    public static string Total(double weight, int value, int count) =>
        "Total weight " + NumberText.Format(weight * count) + ", value " + (value * (long)count).ToString(CultureInfo.InvariantCulture);
}

internal static class ContainerViewProjection
{
    public static IReadOnlyList<MenuHint> BuildHints(bool picking, int rowCount, int containerRowCount, string verb, string takeAllLabel)
    {
        if (picking)
            return new[] { new MenuHint(MenuInputAction.Accept, ContainerText.Accept), new MenuHint(MenuInputAction.Back, ContainerText.Cancel) };
        var hints = new List<MenuHint>();
        if (rowCount > 0) hints.Add(new MenuHint(MenuInputAction.Accept, verb));
        if (containerRowCount > 0) hints.Add(new MenuHint(MenuInputAction.Favourite, takeAllLabel));
        hints.Add(new MenuHint(MenuInputAction.Back, ContainerText.Close));
        return hints;
    }

    public static IReadOnlyList<CardEntry> BuildCardEntries(ContainerStack? stack) =>
        stack is null
            ? Array.Empty<CardEntry>()
            : new CardEntry[] { new(CardEntry.ValueKey, stack.Value.ToString(CultureInfo.InvariantCulture)), new(CardEntry.WeightKey, NumberText.Format(stack.Weight)) };

    public static List<MenuTextLine> BuildDetail(
        ContainerMode mode,
        ContainerSide side,
        string playerListHeader,
        ContainerSide? shownSide,
        ContainerStack? stack,
        (int Percent, bool Steal)? pickpocketInfo,
        bool picking,
        int clampedQuantity,
        bool isOverEncumbered)
    {
        var lines = new List<MenuTextLine>
        {
            new(side == ContainerSide.Container ? ContainerText.Mode(mode) : playerListHeader, LineTone.Heading),
        };
        if (mode == ContainerMode.Steal && side == ContainerSide.Container)
            lines.Add(new MenuTextLine(ContainerText.Theft, LineTone.Bad));
        if (shownSide is not { } activeSide || stack is null)
        {
            lines.Add(new MenuTextLine(ContainerText.Empty, LineTone.Muted));
        }
        else
        {
            lines.Add(new MenuTextLine(stack.Name, LineTone.Heading));
            lines.Add(new MenuTextLine(ContainerText.Count(stack.Count, stack.Weight, stack.Value)));
            var perWeight = stack.Weight > 0 ? stack.Value / stack.Weight : stack.Value;
            lines.Add(new MenuTextLine(ContainerText.ValuePerWeight(perWeight)));
            if (pickpocketInfo is { } info)
                lines.Add(new MenuTextLine(ContainerText.Chance(info.Percent, activeSide == ContainerSide.Container), LineTone.Bad));
            if (picking)
            {
                lines.Add(new MenuTextLine(ContainerText.Quantity(clampedQuantity, stack.Count), LineTone.Heading));
                lines.Add(new MenuTextLine(ContainerText.Total(stack.Weight, stack.Value, clampedQuantity)));
            }
        }
        if (isOverEncumbered) lines.Add(new MenuTextLine(ContainerText.OverEncumbered, LineTone.Bad));
        return lines;
    }
}

internal sealed class ContainerQuantityPicker
{
    public const int StepDivisor = 20;

    private static readonly Dictionary<MenuInputAction, int> QuantityDeltas = new()
    {
        [MenuInputAction.Up] = 1,
        [MenuInputAction.Right] = 1,
        [MenuInputAction.Down] = -1,
        [MenuInputAction.Left] = -1,
    };

    private int _quantity = 1;

    public bool Active { get; private set; }

    public ContainerSide Side { get; private set; }

    public string Id { get; private set; } = string.Empty;

    public ItemState? State { get; private set; }

    public static int StepOf(int max) => Math.Max(max / StepDivisor, 1);

    public void Begin(ContainerSide side, string id, int count, ItemState? state = null)
    {
        Side = side;
        Id = id;
        State = state;
        _quantity = count;
        Active = true;
    }

    public void Close() => Active = false;

    public int Clamp(ContainerStack? stack) => stack is not null ? Math.Clamp(_quantity, 1, stack.Count) : 1;

    public bool TryAdjust(MenuInputAction action, int max)
    {
        var current = Math.Clamp(_quantity, 1, max);
        if (QuantityDeltas.TryGetValue(action, out var delta))
        {
            _quantity = Math.Clamp(current + delta, 1, max);
            return true;
        }
        if (action is MenuInputAction.TabPrev or MenuInputAction.TabNext)
        {
            _quantity = Math.Clamp(current + (action == MenuInputAction.TabNext ? 1 : -1) * StepOf(max), 1, max);
            return true;
        }
        return false;
    }
}
