using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.UI.PipBoy;

public partial class InventoryTab : ListTabView
{
    private readonly InventoryListView _inventory;
    private readonly PipBoyActionPopup _popup;
    private readonly HBoxContainer _slots;
    private readonly Button _drop;
    private readonly Button _tape;
    private IReadOnlyList<InventoryAction> _offered = Array.Empty<InventoryAction>();

    public InventoryTab(InventoryModel inventory, PipBoyHolotapeService? holotapes = null)
    {
        _inventory = new InventoryListView(inventory, holotapes);
        _inventory.Command += OnCommand;
        _inventory.ActionsRequested += OnActionsRequested;
        _slots = new HBoxContainer { Name = "Slots", MouseFilter = MouseFilterEnum.Ignore };
        DetailExtras.AddChild(_slots);
        _drop = new Button { Name = "Drop", Text = "Drop", FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
        _drop.Pressed += () => _inventory.BeginDrop();
        DetailExtras.AddChild(_drop);
        _tape = new Button { Name = "Tape", Text = "Play tape", FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
        _tape.Pressed += OnTapePressed;
        DetailExtras.AddChild(_tape);
        _popup = new PipBoyActionPopup { Name = "Actions" };
        AddChild(_popup);
        _popup.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _popup.Chosen += OnActionChosen;
        _popup.Closed += RaiseHintsChanged;
        Bind(_inventory);
    }

    public InventoryTab()
        : this(new InventoryModel(Array.Empty<InventoryItem>()))
    {
    }

    public event Action<InventoryEvent>? Command;

    public InventoryModel Inventory => _inventory.Inventory;

    public PipBoyHolotapeService? Holotapes => _inventory.Holotapes;

    public override PipBoyTab Tab => PipBoyTab.Inventory;

    public override IPipBoyTabSource Source => _inventory.Inventory;

    public override IReadOnlyList<MenuHint> Hints =>
        _popup.IsOpen
            ? [new MenuHint(MenuInputAction.Accept, "Choose"), new MenuHint(MenuInputAction.Back, "Cancel")]
            : base.Hints;

    protected override bool KeepDetail => _inventory.Quantity is not null;

    public override bool CapturesBack => _popup.IsOpen || _inventory.Quantity is not null;

    public override bool Modal => CapturesBack;

    public override bool HandleAction(MenuInputAction action) =>
        _popup.IsOpen ? _popup.HandleAction(action) : base.HandleAction(action);

    public override void OnHidden()
    {
        _popup.Close();
        _inventory.CancelDrop();
    }

    protected override void RefreshModel() => _inventory.Refresh();

    protected override void FillDetail(VBoxContainer box)
    {
        if (_inventory.Message is { } message)
            box.AddChild(PipBoyStyle.Line(message, PipBoyStyle.Bad, 15, true));
        if (_inventory.Quantity is { } quantity)
        {
            FillQuantity(box, quantity);
            return;
        }
        if (_inventory.Selected is not { } item)
        {
            box.AddChild(PipBoyStyle.Line("No items", PipBoyStyle.Muted));
            return;
        }
        box.AddChild(PipBoyStyle.Line(item.Name, PipBoyStyle.Accent, 22, true));
        box.AddChild(PipBoyStyle.Line(item.Category + (item.Equipped ? ", equipped" : string.Empty), PipBoyStyle.Muted));
        box.AddChild(PipBoyStyle.Line(string.Create(CultureInfo.InvariantCulture,
            $"Weight {item.Weight:0.##}   Value {item.Value:0.##}   Count {item.Count}"), PipBoyStyle.TextColor));
        foreach (var stat in item.StatList)
            box.AddChild(PipBoyStyle.Line(string.Create(CultureInfo.InvariantCulture, $"{stat.Name}: {stat.Value:0.##}"), PipBoyStyle.TextColor));
    }

    protected override void OnSynced()
    {
        SyncSlots();
        _drop.Disabled = _inventory.Quantity is not null || _inventory.Selected is not { Equipped: false };
        SyncTape();
    }

    private void SyncTape()
    {
        var isNote = _inventory.Selected is { } item && InventoryModel.IsNote(item);
        var playing = _inventory.Holotapes?.IsPlaying(_inventory.Selected?.Id ?? string.Empty) == true;
        _tape.Visible = isNote || _inventory.Holotapes?.Playing is not null;
        _tape.Text = playing ? "Stop tape" : "Play tape";
        _tape.Disabled = _inventory.Holotapes is null;
    }

    private void OnTapePressed()
    {
        if (_inventory.Selected is not { } item)
            return;
        var service = _inventory.Holotapes;
        if (service is null)
        {
            _inventory.Run(new InspectNoteInventoryAction());
            return;
        }
        if (service.IsPlaying(item.Id))
            service.Stop();
        else
            service.Play(item.Id);
        _inventory.Refresh();
    }

    private void FillQuantity(VBoxContainer box, QuantitySelector quantity)
    {
        box.AddChild(PipBoyStyle.Line(QuantitySelector.Title, PipBoyStyle.Accent, 22, true));
        if (_inventory.Inventory.Items.FirstOrDefault(item => item.Id == quantity.ItemId) is { } dropped)
            box.AddChild(PipBoyStyle.Line(dropped.Name, PipBoyStyle.TextColor, 18, true));
        box.AddChild(PipBoyStyle.Line(string.Create(CultureInfo.InvariantCulture, $"{quantity.Value} of {quantity.Max}"),
                                      PipBoyStyle.TextColor, 26, true));
        var buttons = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        buttons.AddChild(QuantityButton("Less", () => _inventory.StepQuantity(-1, QuantityStep.Fine)));
        buttons.AddChild(QuantityButton("More", () => _inventory.StepQuantity(1, QuantityStep.Fine)));
        buttons.AddChild(QuantityButton("Accept", () => _inventory.ConfirmDrop()));
        buttons.AddChild(QuantityButton("Cancel", () => _inventory.CancelDrop()));
        box.AddChild(buttons);
    }

    private static Button QuantityButton(string text, Action press)
    {
        var button = new Button { Text = text, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
        button.Pressed += () => press();
        return button;
    }

    private void SyncSlots()
    {
        var inventory = _inventory.Inventory;
        if (_slots.GetChildCount() != inventory.SlotCount)
        {
            PipBoyStyle.Clear(_slots);
            for (var i = 1; i <= inventory.SlotCount; i++)
            {
                var slot = i;
                var button = new Button { Flat = true, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
                button.CustomMinimumSize = new Vector2(34, 0);
                button.Pressed += () => OnSlotPressed(slot);
                _slots.AddChild(button);
            }
        }
        for (var i = 1; i <= inventory.SlotCount; i++)
        {
            if (_slots.GetChild(i - 1) is not Button button)
                continue;
            var item = inventory.ItemInSlot(i);
            button.Text = i.ToString(CultureInfo.InvariantCulture);
            button.TooltipText = item is null ? "Empty favourite slot " + i.ToString(CultureInfo.InvariantCulture) : item.Name;
            if (item is null)
                button.RemoveThemeColorOverride("font_color");
            else
                button.AddThemeColorOverride("font_color", item.Equipped ? PipBoyStyle.Good : PipBoyStyle.Accent);
        }
    }

    private void OnSlotPressed(int slot)
    {
        if (_inventory.Inventory.ItemInSlot(slot) is null)
            _inventory.AssignSlot(slot);
        else
            _inventory.QuickEquip(slot);
    }

    private void OnActionsRequested(IReadOnlyList<InventoryAction> actions)
    {
        _offered = actions;
        _popup.Open(actions.Select(action => action.Label).ToList());
        RaiseHintsChanged();
    }

    private void OnActionChosen(int index)
    {
        if (index >= 0 && index < _offered.Count)
            _inventory.Run(_offered[index]);
        RaiseHintsChanged();
    }

    private void OnCommand(InventoryEvent command) => Command?.Invoke(command);
}
