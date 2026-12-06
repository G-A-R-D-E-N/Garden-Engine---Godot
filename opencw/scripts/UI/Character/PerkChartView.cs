using Godot;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using System;

namespace OpenCommonwealth.UI.Character;

public partial class PerkChartView : VBoxContainer
{
    private readonly PerkChartController _chart;
    private readonly PerkChartCanvas _canvas;
    private readonly Button _choose;
    private readonly Button _cancel;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Button _filter;
    private readonly Button _close;

    public PerkChartView(PerkChartController chart)
    {
        _chart = chart;
        MouseFilter = MouseFilterEnum.Ignore;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", 8);
        _canvas = new PerkChartCanvas(chart) { Name = "Canvas" };
        var buttons = new HBoxContainer { Name = "Buttons", MouseFilter = MouseFilterEnum.Ignore };
        buttons.AddThemeConstantOverride("separation", 8);
        _choose = Add(buttons, "Choose", MenuInputAction.Accept);
        _cancel = Add(buttons, "Cancel", MenuInputAction.Back);
        _previous = Add(buttons, "Previous rank", MenuInputAction.TabPrev);
        _next = Add(buttons, "Next rank", MenuInputAction.TabNext);
        _filter = Add(buttons, "Show only available", MenuInputAction.Compare);
        _close = Add(buttons, "Close", MenuInputAction.Back);
        AddChild(_canvas);
        AddChild(buttons);
        Sync();
    }

    public PerkChartView()
        : this(new PerkChartController())
    {
    }

    public override void _EnterTree()
    {
        _chart.Changed += Sync;
        Sync();
    }

    public override void _ExitTree() => _chart.Changed -= Sync;

    private Button Add(HBoxContainer row, string text, MenuInputAction action)
    {
        var button = new Button { Text = text, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
        button.Pressed += () => _chart.Handle(action);
        row.AddChild(button);
        return button;
    }

    private void Sync()
    {
        if (!IsInstanceValid(this))
            return;
        var confirming = _chart.IsConfirming;
        _choose.Text = confirming ? "Confirm" : "Choose";
        _choose.Visible = confirming || _chart.Mode == PerkChartMode.Spend;
        _cancel.Visible = confirming;
        _previous.Visible = !confirming;
        _next.Visible = !confirming;
        _filter.Visible = !confirming;
        _filter.Text = _chart.AvailableOnly ? "Show all" : "Show only available";
        _close.Visible = !confirming;
    }
}
