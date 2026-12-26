using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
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

internal sealed record ReadInventoryAction() : InventoryAction("Read")
{
    public override InventoryEvent? Execute(InventoryModel inventory) => inventory.Read();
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
    public const string ComponentViewHint = "Component view";
    public const string ItemViewHint = "Item view";
    public const string TagForSearchHint = "Tag for search";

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
    private bool _componentView;
    private IReadOnlyList<JunkComponentEntry> _components = [];
    private int _componentCursor = -1;
    private int _componentScroll;
    private int _componentRevision;
    private int _componentJumps;

    public InventoryItem? RowAt(int index) => index >= 0 && index < Source.Visible.Count ? Source.Visible[index] : null;

    public string ArtRowText(int index) =>
        RowAt(index) is { } item
            ? item.Name + (item.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $" ({item.Count})") : string.Empty)
            : string.Empty;

    public InventoryListView(InventoryModel inventory, PipBoyHolotapeService? holotapes = null)
        : base(inventory.View)
    {
        _inventory = inventory;
        _holotapes = holotapes;
        if (inventory.Category is null)
            inventory.SetCategory(ItemRecordTypes.InventoryTabs[0]);
        ConfigureHooks(new PipBoyListHooks<InventoryItem>
        {
            Tabs = () => ItemRecordTypes.InventoryTabs,
            TabIndex = () => Math.Max(0, Array.IndexOf(ItemRecordTypes.InventoryTabs, _inventory.Category)),
            SortNames = () => Sorts,
            SortIndex = () => (int)_inventory.Sort,
            SortDescending = () => _inventory.SortDescending,
            Summary = () =>
            {
                var burden = _inventory.Burden;
                var text = FormattableString.Invariant($"{RowCount} shown, carrying {burden.Carried:0.##}");
                if (double.IsFinite(burden.Capacity))
                    text += FormattableString.Invariant($" of {burden.Capacity:0.##}");
                return burden.IsOverEncumbered ? text + " (overburdened)" : text;
            },
            Hints = BuildHints,
            Locked = () => Quantity is not null,
            HasCompare = () => !IsJunkCategory && !ComponentView,
            AcceptLabel = () => ComponentView ? (SelectedComponent is not null ? TagForSearchHint : string.Empty) : PrimaryActionLabel(Selected),
            FavouriteLabel = () => ComponentView ? null : Selected is { } item && _inventory.SlotOf(item.RowKey) > 0 ? "Remove favourite" : "Favourite",
            ExtraHints = InventoryExtraHints,
            Compare = () =>
                !ComponentView && _inventory.EquippedCounterpart() is { } worn && _inventory.CompareWithEquipped() is { } view && Selected is { } item
                    ? new PipBoyCompare(worn.Name + " (equipped)  vs  " + item.Name, view.Rows)
                    : null,
            Handle = HandleAction,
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
                if (Selected is not { } item || PrimaryAction(item) is not { } action)
                    return false;
                return Run(action);
            },
            ApplyTab = index =>
            {
                _componentView = false;
                _inventory.SetCategory(ItemRecordTypes.InventoryTabs[index]);
            },
            ApplySort = (index, descending) => _inventory.SetSort((InventorySort)index, descending),
        });
    }

    public event Action<InventoryEvent>? Command;

    public event Action<ComponentFavoriteEvent>? ComponentFavouriteChanged;

    public InventoryModel Inventory => _inventory;

    public bool IsJunkCategory => string.Equals(_inventory.Category, InventoryCategories.Junk, StringComparison.OrdinalIgnoreCase);

    public bool ComponentView => _componentView && IsJunkCategory && _componentJumps == _inventory.Jumps;

    public IReadOnlyList<JunkComponentEntry> Components => ComponentView ? _components : [];

    public JunkComponentEntry? SelectedComponent =>
        ComponentView && _componentCursor >= 0 && _componentCursor < _components.Count ? _components[_componentCursor] : null;

    public IReadOnlyList<ComponentOwner> SelectedComponentOwners => SelectedComponent?.Owners ?? [];

    public override bool HasSelection => ComponentView ? SelectedComponent is not null : base.HasSelection;

    public override int RowCount => ComponentView ? _components.Count : base.RowCount;

    public override int SelectedIndex => ComponentView ? _componentCursor : base.SelectedIndex;

    public override int ScrollTop => ComponentView ? _componentScroll : base.ScrollTop;

    public override string RowText(int index) =>
        ComponentView
            ? (index >= 0 && index < _components.Count
                ? string.Create(CultureInfo.InvariantCulture, $"{_components[index].Name} ({_components[index].Count})")
                : string.Empty)
            : base.RowText(index);

    public override string RowDetail(int index) =>
        ComponentView
            ? (index >= 0 && index < _components.Count && _components[index].Tagged ? "Tagged" : string.Empty)
            : base.RowDetail(index);

    public override bool RowIsFavourite(int index) =>
        ComponentView
            ? index >= 0 && index < _components.Count && _components[index].Tagged
            : base.RowIsFavourite(index);

    public override bool Select(int index)
    {
        if (!ComponentView)
            return base.Select(index);
        if (Locked || index < 0 || index >= _components.Count)
            return false;
        if (index != _componentCursor)
        {
            _componentCursor = index;
            Notify();
        }
        return true;
    }

    public override bool Activate(int index) =>
        ComponentView ? Select(index) && ToggleSelectedComponentTag() : base.Activate(index);

    public override bool ToggleFavouriteAt(int index) =>
        ComponentView ? Select(index) && ToggleSelectedComponentTag() : base.ToggleFavouriteAt(index);

    public bool ToggleComponentView() => SetComponentView(!ComponentView);

    public bool SetComponentView(bool on)
    {
        if (Quantity is not null || (on && !IsJunkCategory))
            return false;
        if (ComponentView == on)
            return false;
        _componentView = on;
        _componentJumps = _inventory.Jumps;
        if (_componentView)
            RebuildComponents(null);
        Notify();
        return true;
    }

    public bool ToggleSelectedComponentTag()
    {
        if (SelectedComponent is not { } component)
            return false;
        var raised = _inventory.ToggleComponentTag(component.Id, component.Name);
        if (raised is null)
            return false;
        RebuildComponents(component.Id);
        ComponentFavouriteChanged?.Invoke(raised);
        Notify();
        return true;
    }

    public void RefreshComponents()
    {
        if (!ComponentView)
            return;
        RebuildComponents(SelectedComponent?.Id);
        Notify();
    }

    public PipBoyHolotapeService? Holotapes
    {
        get => _holotapes;
        set => _holotapes = value;
    }

    public QuantitySelector? Quantity => _inventory.Quantity;

    public string? Message => _inventory.Message;

    private IEnumerable<InventoryAction> OpenActions(InventoryItem item)
    {
        if (item.Equippable)
            yield return new EquipInventoryAction(item.Equipped);
        if (item.Usable)
            yield return new UseInventoryAction();
        if (item.Readable)
            yield return new ReadInventoryAction();
        if (InventoryModel.IsNote(item))
        {
            if (_holotapes?.Resolve(item.Id) is { IsPlayableAudio: false, IsGameProgram: false })
                yield return new InspectNoteInventoryAction();
            else
                yield return new PlayHolotapeInventoryAction(_holotapes?.IsPlaying(item.Id) == true);
        }
    }

    private InventoryAction? PrimaryAction(InventoryItem item) => OpenActions(item).FirstOrDefault();

    private string PrimaryActionLabel(InventoryItem? item) =>
        item is not null && PrimaryAction(item) is { } action ? action.Label : string.Empty;

    internal IReadOnlyList<InventoryAction> CurrentActions()
    {
        var actions = new List<InventoryAction>();
        if (Selected is not { } item)
            return actions;
        actions.AddRange(OpenActions(item));
        if (InventoryModel.IsNote(item) && !actions.Any(action => action is InspectNoteInventoryAction))
            actions.Add(new InspectNoteInventoryAction());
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

    private IReadOnlyList<MenuHint> BuildHints(IReadOnlyList<MenuHint> baseHints)
    {
        if (Quantity is not null)
            return [new MenuHint(MenuInputAction.Accept, "Accept"), new MenuHint(MenuInputAction.Back, "Cancel")];
        if (!ComponentView)
            return baseHints;
        var hints = new List<MenuHint>();
        if (SelectedComponent is not null)
            hints.Add(new MenuHint(MenuInputAction.Accept, TagForSearchHint));
        hints.Add(new MenuHint(MenuInputAction.Compare, ItemViewHint));
        hints.Add(new MenuHint(MenuInputAction.Back, "Back"));
        return hints;
    }

    private IEnumerable<MenuHint> InventoryExtraHints()
    {
        if (IsJunkCategory)
            yield return new MenuHint(MenuInputAction.Compare, ComponentViewHint);
        if (Selected is { Equipped: false })
            yield return new MenuHint(MenuInputAction.SwitchView, "Drop");
    }

    private bool HandleAction(MenuInputAction action, Func<MenuInputAction, bool> baseHandle)
    {
        if (Quantity is not null)
            return HandleQuantity(action);
        if (ComponentView)
            return HandleComponentAction(action);
        if (action == MenuInputAction.Compare && IsJunkCategory)
            return ToggleComponentView();
        if (action == MenuInputAction.SwitchView)
            return BeginDrop();
        return baseHandle(action);
    }

    private bool HandleComponentAction(MenuInputAction action)
    {
        switch (action)
        {
            case MenuInputAction.Up: return StepComponent(-1);
            case MenuInputAction.Down: return StepComponent(1);
            case MenuInputAction.PageUp: return StepComponent(-Math.Max(1, ViewRows - 1));
            case MenuInputAction.PageDown: return StepComponent(Math.Max(1, ViewRows - 1));
            case MenuInputAction.Left: CycleTab(-1); return true;
            case MenuInputAction.Right: CycleTab(1); return true;
            case MenuInputAction.Compare: return ToggleComponentView();
            case MenuInputAction.Accept or MenuInputAction.Favourite: return ToggleSelectedComponentTag();
            default: return false;
        }
    }

    private bool StepComponent(int delta)
    {
        if (_components.Count == 0)
            return true;
        var next = Math.Clamp((_componentCursor < 0 ? 0 : _componentCursor) + delta, 0, _components.Count - 1);
        if (next != _componentCursor)
        {
            _componentCursor = next;
            Notify();
        }
        return true;
    }

    private void RebuildComponents(string? preserveId)
    {
        _components = _inventory.JunkComponents();
        _componentRevision = _inventory.Revision;
        if (_components.Count == 0)
        {
            _componentCursor = -1;
            _componentScroll = 0;
            return;
        }
        var found = preserveId is null ? -1 : FindComponentIndex(preserveId);
        _componentCursor = found >= 0 ? found : Math.Clamp(_componentCursor < 0 ? 0 : _componentCursor, 0, _components.Count - 1);
    }

    private int FindComponentIndex(string id)
    {
        for (var i = 0; i < _components.Count; i++)
            if (string.Equals(_components[i].Id, id, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    protected override void SyncScroll()
    {
        base.SyncScroll();
        if (!ComponentView)
            return;
        if (_componentRevision != _inventory.Revision)
            RebuildComponents(SelectedComponent?.Id);
        if (_componentCursor >= 0)
        {
            if (_componentCursor < _componentScroll) _componentScroll = _componentCursor;
            else if (_componentCursor >= _componentScroll + ViewRows) _componentScroll = _componentCursor - ViewRows + 1;
        }
        _componentScroll = Math.Clamp(_componentScroll, 0, Math.Max(0, _components.Count - ViewRows));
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
