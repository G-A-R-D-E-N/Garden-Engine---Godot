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

    public InventoryListView(InventoryModel inventory)
        : base(inventory.View)
    {
        _inventory = inventory;
    }

    public event Action<InventoryEvent>? Command;

    public event Action<IReadOnlyList<InventoryAction>>? ActionsRequested;

    public InventoryModel Inventory => _inventory;

    public override IReadOnlyList<string> Tabs => ["All", .. _inventory.Categories, "Favourites"];

    public override int TabIndex
    {
        get
        {
            if (_inventory.FavouritesOnly)
                return _inventory.Categories.Count + 1;
            var index = _inventory.Category is null ? -1 : _inventory.Categories.ToList().IndexOf(_inventory.Category);
            return index + 1;
        }
    }

    public override IReadOnlyList<string> SortNames => Sorts;

    public override int SortIndex => (int)_inventory.Sort;

    public override bool SortDescending => _inventory.SortDescending;

    public override string Summary
    {
        get
        {
            var burden = _inventory.Burden;
            var text = FormattableString.Invariant($"{RowCount} shown, carrying {burden.Carried:0.##}");
            if (burden.Capacity > 0)
                text += FormattableString.Invariant($" of {burden.Capacity:0.##}");
            return burden.IsOverEncumbered ? text + " (overburdened)" : text;
        }
    }

    public QuantitySelector? Quantity => _inventory.Quantity;

    public string? Message => _inventory.Message;

    public override IReadOnlyList<MenuHint> Hints =>
        Quantity is null
            ? base.Hints
            : new[] { new MenuHint(MenuInputAction.Accept, "Accept"), new MenuHint(MenuInputAction.Back, "Cancel") };

    protected override bool Locked => Quantity is not null;

    protected override bool HasCompare => true;

    protected override string AcceptLabel => "Actions";

    protected override string? FavouriteLabel =>
        Selected is { } item && _inventory.SlotOf(item.Id) > 0 ? "Remove favourite" : "Favourite";

    protected override PipBoyCompare? Compare =>
        _inventory.EquippedCounterpart() is { } worn && _inventory.CompareWithEquipped() is { } view && Selected is { } item
            ? new PipBoyCompare(worn.Name + " (equipped)  vs  " + item.Name, view.Rows)
            : null;

    public IReadOnlyList<InventoryAction> CurrentActions()
    {
        var actions = new List<InventoryAction>();
        if (Selected is not { } item)
            return actions;
        if (item.Equippable)
            actions.Add(new EquipInventoryAction(item.Equipped));
        if (item.Usable)
            actions.Add(new UseInventoryAction());
        if (!item.Equipped)
        {
            actions.Add(new DropInventoryAction("Drop one", 1));
            if (item.Count > InventoryModel.SingleDropLimit)
                actions.Add(new BeginDropInventoryAction());
            if (item.Count > 1)
                actions.Add(new DropInventoryAction(string.Create(CultureInfo.InvariantCulture, $"Drop all ({item.Count})"), item.Count));
        }
        actions.Add(new FavouriteInventoryAction(_inventory.SlotOf(item.Id) > 0));
        return actions;
    }

    public override bool Handle(MenuInputAction action) =>
        Quantity is null ? base.Handle(action) : HandleQuantity(action);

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

    protected override string TextOf(InventoryItem item) =>
        item.Name
        + (item.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $" ({item.Count})") : string.Empty)
        + (item.Equipped ? " (equipped)" : string.Empty);

    protected override string DetailOf(InventoryItem item) => _inventory.Sort switch
    {
        InventorySort.Value => NumberText.Format(item.Value),
        InventorySort.ValuePerWeight => double.IsInfinity(item.ValuePerWeight) ? "-" : NumberText.Format(item.ValuePerWeight),
        _ => NumberText.Format(item.Weight) + " wt",
    };

    protected override bool IsFavourite(InventoryItem item) => _inventory.SlotOf(item.Id) > 0;

    protected override bool ToggleFavourite()
    {
        var result = _inventory.ToggleFavouriteCurrent();
        Emit(result);
        return result is not null;
    }

    protected override bool OnAccept(InventoryItem item)
    {
        var actions = CurrentActions();
        if (actions.Count == 0)
            return false;
        ActionsRequested?.Invoke(actions);
        return true;
    }

    protected override void ApplyTab(int index)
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
    }

    protected override void ApplySort(int index, bool descending) =>
        _inventory.SetSort((InventorySort)index, descending);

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
