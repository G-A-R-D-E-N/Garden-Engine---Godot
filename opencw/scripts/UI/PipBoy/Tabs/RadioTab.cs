using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.PipBoy;

public partial class RadioTab : ListTabView
{
    private readonly RadioListView _radio;
    private readonly Button _playStop;
    private readonly Button _mute;
    private readonly Button _stopTape;

    public RadioTab(RadioModel radio)
    {
        _radio = new RadioListView(radio);
        _radio.Command += command => Command?.Invoke(command);
        var transport = new HBoxContainer { Name = "Transport", MouseFilter = MouseFilterEnum.Ignore };
        transport.AddChild(Make("Prev", () => _radio.Prev()));
        _playStop = Make("Play", () => _radio.Handle(MenuInputAction.Accept));
        transport.AddChild(_playStop);
        transport.AddChild(Make("Next", () => _radio.Next()));
        _mute = Make("Mute", () => _radio.ToggleMute());
        transport.AddChild(_mute);
        _stopTape = Make("Stop tape", () => _radio.StopTape());
        transport.AddChild(_stopTape);
        DetailExtras.AddChild(transport);
        Bind(_radio);
    }

    public RadioTab()
        : this(new RadioModel(Array.Empty<RadioStation>()))
    {
    }

    public event Action<RadioEvent>? Command;

    public override PipBoyTab Tab => PipBoyTab.Radio;

    public override IPipBoyTabSource Source => _radio.Radio;

    public override IReadOnlyList<MenuHint> Hints =>
        [.. base.Hints, new MenuHint(MenuInputAction.Favourite, _radio.Radio.Muted ? "Unmute" : "Mute")];

    public override bool HandleAction(MenuInputAction action)
    {
        switch (action)
        {
            case MenuInputAction.Left: _radio.Prev(); return true;
            case MenuInputAction.Right: _radio.Next(); return true;
            case MenuInputAction.Favourite: _radio.ToggleMute(); return true;
            default: return base.HandleAction(action);
        }
    }

    protected override void RefreshModel() => _radio.Refresh();

    protected override void FillDetail(VBoxContainer box)
    {
        var radio = _radio.Radio;
        if (_radio.Selected is { } selected)
        {
            box.AddChild(PipBoyStyle.Line(selected.Name, PipBoyStyle.Accent, 22, true));
            box.AddChild(PipBoyStyle.Line(selected.Description, PipBoyStyle.Muted, 15, true));
            if (radio.IsTapeRow(selected))
                box.AddChild(PipBoyStyle.Line("Holotape", PipBoyStyle.Muted));
            if (!selected.Enabled)
                box.AddChild(PipBoyStyle.Line("NO SIGNAL", PipBoyStyle.Muted));
        }
        else
        {
            box.AddChild(PipBoyStyle.Line("NO SIGNAL", PipBoyStyle.Muted));
        }
        var lines = radio.NowPlayingLines;
        for (var i = 0; i < lines.Count; i++)
            box.AddChild(PipBoyStyle.Line(lines[i], i == 0 ? PipBoyStyle.Accent : PipBoyStyle.TextColor, 15, true));
        if (radio.Error is { Length: > 0 } error)
            box.AddChild(PipBoyStyle.Line(error, PipBoyStyle.Bad, 15, true));
    }

    protected override void OnSynced()
    {
        var radio = _radio.Radio;
        _playStop.Text = _radio.Selected is { } selected
            ? radio.IsTapeRow(selected) ? "Stop tape" : selected.Id == radio.PlayingId ? "Stop" : "Play"
            : "Play";
        _mute.Text = radio.Muted ? "Unmute" : "Mute";
        _stopTape.Visible = radio.Tape is not null;
    }

    private static Button Make(string text, Action press)
    {
        var button = new Button { Text = text, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
        button.Pressed += () => press();
        return button;
    }
}
