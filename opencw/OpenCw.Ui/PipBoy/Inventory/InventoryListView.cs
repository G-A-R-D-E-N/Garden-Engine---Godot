using OpenCommonwealth.Services.Ui.Menus;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public abstract record InventoryAction(string Label)
{
    public abstract InventoryEvent? Execute(InventoryModel inventory);
}

internal sealed record EquipInventoryAction(bool Equipped) : InventoryAction(Equipped ? "Unequip" : "Equip")
{
    public override InventoryEvent? Execute(InventoryModel inventory) => Equipped ? inventory.Unequip() : inventory.Equip();
}

internal sealed record UseInventoryAction() : InventoryAction("Use")
{
    public override InventoryEvent? Execute(InventoryModel inventory) => inventory.Use();
}

internal sealed record DropInventoryAction(string Text, int Count) : InventoryAction(Text)
{
    public override InventoryEvent? Execute(InventoryModel inventory) => inventory.Drop(Count);
}

internal sealed record BeginDropInventoryAction() : InventoryAction("Drop...")
{
    public override InventoryEvent? Execute(InventoryModel inventory) => inventory.BeginDrop();
}

internal sealed record PlayHolotapeInventoryAction(bool Playing) : InventoryAction(Playing ? "Stop tape" : "Play tape")
{
    public override InventoryEvent? Execute(InventoryModel inventory) =>
        Playing ? inventory.StopHolotape() : inventory.PlayHolotape();
}

internal sealed record InspectNoteInventoryAction() : InventoryAction("View note")
{
    public override InventoryEvent? Execute(InventoryModel inventory) => inventory.InspectNote();
}

internal sealed record FavouriteInventoryAction(bool IsFavourite) : InventoryAction(IsFavourite ? "Remove favourite" : "Add favourite")
{
    public override InventoryEvent? Execute(InventoryModel inventory) => inventory.ToggleFavouriteCurrent();
}

public sealed class InventoryListView : PipBoyListView<InventoryItem>, IFavouriteListView
{
    private static readonly string[] Sorts = ["Name", "Weight", "Value", "Value per weight", "Recent"];

    private static readonly Dictionary<MenuInputAction, (int Direction, QuantityStep Step)> QuantitySteps = new()
    {
        [MenuInputAction.Left] = (-1, QuantityStep.Fine),
        [MenuInputAction.Right] = (1, QuantityStep.Fine),
        [MenuInputAction.Down] = (-1, QuantityStep.Medium),
        [MenuInputAction.Up] = (1, QuantityStep.Medium),
        [MenuInputAction.TabPrev] = (-1, QuantityStep.Medium),
        [MenuInputAction.TabNext] = (1, QuantityStep.Medium),
        [MenuInputAction.PageDown] = (-1, QuantityStep.Coarse),
        [MenuInputAction.PageUp] = (1, QuantityStep.Coarse),
    };

    private readonly InventoryModel _inventory;
    private PipBoyHolotapeService? _holotapes;

    public InventoryListView(InventoryModel inventory, PipBoyHolotapeService? holotapes = null)
        : base(inventory.View)
    {
        _inventory = inventory;
        _holotapes = holotapes;
        ConfigureHooks(new PipBoyListHooks<InventoryItem>
        {
            Tabs = () => ["All", .. _inventory.Categories, "Favourites"],
            TabIndex = () =>
            {
                if (_inventory.FavouritesOnly)
                    return _inventory.Categories.Count + 1;
                var index = _inventory.Category is null ? -1 : _inventory.Categories.ToList().IndexOf(_inventory.Category);
                return index + 1;
            },
            SortNames = () => Sorts,
            SortIndex = () => (int)_inventory.Sort,
            SortDescending = () => _inventory.SortDescending,
            Summary = () =>
            {
                var burden = _inventory.Burden;
                var text = FormattableString.Invariant($"{RowCount} shown, carrying {burden.Carried:0.##}");
                if (burden.Capacity > 0)
                    text += FormattableString.Invariant($" of {burden.Capacity:0.##}");
                return burden.IsOverEncumbered ? text + " (overburdened)" : text;
            },
            Hints = baseHints =>
                Quantity is null
                    ? baseHints
                    : new[] { new MenuHint(MenuInputAction.Accept, "Accept"), new MenuHint(MenuInputAction.Back, "Cancel") },
            Locked = () => Quantity is not null,
            HasCompare = () => true,
            AcceptLabel = () => "Actions",
            FavouriteLabel = () => Selected is { } item && _inventory.SlotOf(item.RowKey) > 0 ? "Remove favourite" : "Favourite",
            Compare = () =>
                _inventory.EquippedCounterpart() is { } worn && _inventory.CompareWithEquipped() is { } view && Selected is { } item
                    ? new PipBoyCompare(worn.Name + " (equipped)  vs  " + item.Name, view.Rows)
                    : null,
            Handle = (action, baseHandle) => Quantity is null ? baseHandle(action) : HandleQuantity(action),
            TextOf = item =>
                item.Name
                + (item.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $" ({item.Count})") : string.Empty)
                + (item.Equipped ? " (equipped)" : string.Empty),
            DetailOf = item => _inventory.Sort switch
            {
                InventorySort.Value => NumberText.Format(item.Value),
                InventorySort.ValuePerWeight => double.IsInfinity(item.ValuePerWeight) ? "-" : NumberText.Format(item.ValuePerWeight),
                _ => NumberText.Format(item.Weight) + " wt",
            },
            IsFavourite = item => _inventory.SlotOf(item.RowKey) > 0,
            ToggleFavourite = () =>
            {
                var result = _inventory.ToggleFavouriteCurrent();
                Emit(result);
                return result is not null;
            },
            OnAccept = _ =>
            {
                var actions = CurrentActions();
                if (actions.Count == 0)
                    return false;
                ActionsRequested?.Invoke(actions);
                return true;
            },
            ApplyTab = index =>
            {
                var categories = _inventory.Categories;
                if (index > categories.Count)
                {
                    _inventory.SetCategory(null);
                    _inventory.SetFavouritesOnly(true);
                    return;
                }
                _inventory.SetFavouritesOnly(false);
                _inventory.SetCategory(index == 0 ? null : categories[index - 1]);
            },
            ApplySort = (index, descending) => _inventory.SetSort((InventorySort)index, descending),
        });
    }

    public event Action<InventoryEvent>? Command;

    public event Action<IReadOnlyList<InventoryAction>>? ActionsRequested;

    public InventoryModel Inventory => _inventory;

    public PipBoyHolotapeService? Holotapes
    {
        get => _holotapes;
        set => _holotapes = value;
    }

    public QuantitySelector? Quantity => _inventory.Quantity;

    public string? Message => _inventory.Message;

    public IReadOnlyList<InventoryAction> CurrentActions()
    {
        var actions = new List<InventoryAction>();
        if (Selected is not { } item)
            return actions;
        if (item.Equippable)
            actions.Add(new EquipInventoryAction(item.Equipped));
        if (item.Usable)
            actions.Add(new UseInventoryAction());
        if (InventoryModel.IsNote(item))
        {
            actions.Add(new PlayHolotapeInventoryAction(_holotapes?.IsPlaying(item.Id) == true));
            actions.Add(new InspectNoteInventoryAction());
        }
        if (!item.Equipped)
        {
            actions.Add(new DropInventoryAction("Drop one", 1));
            if (item.Count > InventoryModel.SingleDropLimit)
                actions.Add(new BeginDropInventoryAction());
            if (item.Count > 1)
                actions.Add(new DropInventoryAction(string.Create(CultureInfo.InvariantCulture, $"Drop all ({item.Count})"), item.Count));
        }
        actions.Add(new FavouriteInventoryAction(_inventory.SlotOf(item.RowKey) > 0));
        return actions;
    }

    public bool BeginDrop()
    {
        var result = _inventory.BeginDrop();
        Emit(result);
        return result is not null || Quantity is not null;
    }

    public bool StepQuantity(int direction, QuantityStep step)
    {
        var changed = _inventory.StepQuantity(direction, step);
        if (changed)
            Notify();
        return changed;
    }

    public bool ConfirmDrop()
    {
        var result = _inventory.ConfirmDrop();
        Emit(result);
        return result is not null;
    }

    public bool CancelDrop()
    {
        var closed = _inventory.CancelDrop();
        if (closed)
            Notify();
        return closed;
    }

    public bool Run(InventoryAction action)
    {
        var result = action.Execute(_inventory);
        Emit(result);
        return result is not null;
    }

    public bool QuickEquip(int slot)
    {
        var result = _inventory.QuickEquip(slot);
        Emit(result);
        return result is not null;
    }

    public bool AssignSlot(int slot)
    {
        var result = _inventory.AssignFavourite(slot);
        Emit(result);
        return result is not null;
    }

    private bool HandleQuantity(MenuInputAction action)
    {
        if (QuantitySteps.TryGetValue(action, out var step)) StepQuantity(step.Direction, step.Step);
        else if (action == MenuInputAction.Accept) ConfirmDrop();
        else if (action == MenuInputAction.Back) CancelDrop();
        return true;
    }

    private void Emit(InventoryEvent? result)
    {
        if (result is not null)
            Command?.Invoke(result);
        Refresh();
    }
}
