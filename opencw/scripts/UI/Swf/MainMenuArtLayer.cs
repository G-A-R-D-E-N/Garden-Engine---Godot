using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Swf;

public sealed class MainMenuArtLayer
{
    private static readonly string[] ButtonStyles = ["normal", "hover", "pressed", "disabled", "focus"];

    private readonly Control _host;
    private readonly Control _drawn;
    private readonly Control _home;
    private readonly List<Button> _buttons;
    private readonly SwfStageView _view;
    private readonly bool _pause;
    private readonly SwfScroll _scroll = new();
    private int _first;
    private int _count;

    private MainMenuArtLayer(Control host, Control drawn, Control home, List<Button> buttons, SwfStageView view, bool pause)
    {
        _host = host;
        _drawn = drawn;
        _home = home;
        _buttons = buttons;
        _view = view;
        _pause = pause;
    }

    public bool HasHintBar => _view.HasNode(MainMenuArt.HintBar);

    public static MainMenuArtLayer? TryCreate(Control host, Control drawn, Control home, List<Button> buttons, bool pause)
    {
        if (SwfArtLayer.TryCreate(host, MainMenuArt.Movie, "MainMenuArt", true, MainMenuArt.List) is not { } view)
            return null;
        var layer = new MainMenuArtLayer(host, drawn, home, buttons, view, pause);
        drawn.Visible = false;
        foreach (var button in buttons)
            layer.Adopt(button);
        view.Resized += layer.Place;
        return layer;
    }

    public void Adopt(Button button)
    {
        button.GetParent()?.RemoveChild(button);
        _host.AddChild(button);
        button.Flat = true;
        button.Text = "";
        button.CustomMinimumSize = Vector2.Zero;
        button.AddThemeFontSizeOverride("font_size", 1);
        foreach (var style in ButtonStyles)
            button.AddThemeStyleboxOverride(style, new StyleBoxEmpty());
    }

    public bool Apply(IReadOnlyList<MainMenuRow> rows, string notice, IReadOnlyList<MenuHint> hints, bool controller, SwfTranslations words)
    {
        try
        {
            var bindings = MainMenuArt.Build(rows, _pause, notice, _scroll, words);
            bindings.Show.Remove(MainMenuArt.Root + MainMenuArt.Logo);
            bindings.Hide.Add(MainMenuArt.Root + MainMenuArt.Logo);
            SwfHintBars.Add(bindings, MainMenuArt.HintBar, hints, controller);
            _view.Apply(bindings);
            var window = MainMenuArt.Window(_scroll, rows);
            _first = window.First;
            _count = window.Rows.Count;
            Place();
            return true;
        }
        catch (Exception e)
        {
            GD.PushWarning($"Main menu art failed, using the drawn menu: {e.Message}");
            SwfArtLayer.Fail(MainMenuArt.Movie);
            Drop();
            return false;
        }
    }

    private void Place()
    {
        var map = _view.StageToView;
        for (var i = 0; i < _buttons.Count; i++)
        {
            var row = i - _first;
            var shown = row >= 0 && row < _count;
            _buttons[i].Visible = shown;
            if (!shown)
                continue;
            var (x, y, w, h) = MainMenuArt.RowRect(row);
            var rect = map * new Rect2((float)x, (float)y, (float)w, (float)h);
            _buttons[i].Position = rect.Position;
            _buttons[i].Size = rect.Size;
        }
    }

    public void Drop()
    {
        _view.QueueFree();
        _drawn.Visible = true;
        foreach (var button in _buttons)
        {
            button.Flat = false;
            button.Visible = true;
            button.CustomMinimumSize = new Vector2(0f, 48f);
            button.AddThemeFontSizeOverride("font_size", 30);
            foreach (var style in ButtonStyles)
                button.RemoveThemeStyleboxOverride(style);
            button.GetParent()?.RemoveChild(button);
            _home.AddChild(button);
        }
    }
}
