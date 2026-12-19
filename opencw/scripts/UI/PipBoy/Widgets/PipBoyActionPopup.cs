using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.PipBoy;

public partial class PipBoyActionPopup : Control
{
    private readonly VBoxContainer _box;
    private readonly PanelContainer _panel;
    private int _count;
    private int _index;

    public PipBoyActionPopup()
    {
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        var center = new CenterContainer { Name = "Center", MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _panel = new PanelContainer { Name = "Panel", MouseFilter = MouseFilterEnum.Stop };
        _panel.AddThemeStyleboxOverride("panel", PipBoyStyle.Flat(PipBoyStyle.PanelFill, PipBoyStyle.PanelBorder));
        center.AddChild(_panel);
        _box = new VBoxContainer { Name = "Actions", CustomMinimumSize = new Vector2(220, 0) };
        _box.AddThemeConstantOverride("separation", 4);
        _panel.AddChild(_box);
    }

    public event Action<int>? Chosen;

    public event Action? Closed;

    public bool IsOpen => Visible;

    public void Open(IReadOnlyList<string> labels)
    {
        PipBoyStyle.Clear(_box);
        _count = labels.Count;
        _index = 0;
        for (var i = 0; i < labels.Count; i++)
        {
            var index = i;
            var button = new Button { Text = labels[i], Flat = true, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
            button.Pressed += () => Choose(index);
            button.MouseEntered += () => Highlight(index);
            _box.AddChild(button);
        }
        Highlight(0);
        Visible = _count > 0;
    }

    public void Close()
    {
        if (!Visible)
            return;
        Visible = false;
        Closed?.Invoke();
    }

    public bool HandleAction(MenuInputAction action)
    {
        if (!Visible)
            return false;
        switch (action)
        {
            case MenuInputAction.Up: Highlight((_index + _count - 1) % _count); break;
            case MenuInputAction.Down: Highlight((_index + 1) % _count); break;
            case MenuInputAction.Accept: Choose(_index); break;
            case MenuInputAction.Back: Close(); break;
        }
        return true;
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click && !_panel.GetGlobalRect().HasPoint(click.GlobalPosition))
        {
            Close();
            AcceptEvent();
        }
    }

    private void Highlight(int index)
    {
        _index = index;
        for (var i = 0; i < _box.GetChildCount(); i++)
        {
            if (_box.GetChild(i) is not Button button)
                continue;
            if (i == index)
                button.AddThemeColorOverride("font_color", PipBoyStyle.Accent);
            else
                button.RemoveThemeColorOverride("font_color");
        }
    }

    private void Choose(int index)
    {
        Close();
        Chosen?.Invoke(index);
    }
}
