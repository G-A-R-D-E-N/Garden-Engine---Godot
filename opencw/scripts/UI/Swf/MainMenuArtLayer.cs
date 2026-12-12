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
    private readonly List<Button> _buttons;
    private readonly SwfStageView _view;
    private readonly bool _pause;
    private readonly SwfScroll _scroll = new();
    private int _first;
    private int _count;

    private MainMenuArtLayer(Control host, List<Button> buttons, SwfStageView view, bool pause)
    {
        _host = host;
        _buttons = buttons;
        _view = view;
        _pause = pause;
    }

    public bool HasHintBar => _view.HasNode(MainMenuArt.HintBar);

    public static MainMenuArtLayer? TryCreate(Control host, List<Button> buttons, bool pause)
    {
        if (SwfArtLayer.TryCreate(host, MainMenuArt.Movie, "MainMenuArt", true, MainMenuArt.List) is not { } view)
            return null;
        var layer = new MainMenuArtLayer(host, buttons, view, pause);
        foreach (var button in buttons)
            layer.Adopt(button);
        view.Resized += layer.PlaceButtons;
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

    public bool ApplyRows(IReadOnlyList<MainMenuRow> rows, string notice, IReadOnlyList<MenuHint> hints, bool controller, SwfTranslations words)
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
            PlaceButtons();
            return true;
        }
        catch (Exception e)
        {
            GD.PushWarning($"Main menu art failed: {e.Message}");
            SwfArtLayer.Fail(MainMenuArt.Movie);
            SwfMovieSource.ReportArtFailure(_host, MainMenuArt.Movie);
            foreach (var button in _buttons)
            {
                button.Visible = false;
                button.MouseFilter = Control.MouseFilterEnum.Ignore;
            }
            _view.QueueFree();
            return false;
        }
    }

    private void PlaceButtons()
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
}
