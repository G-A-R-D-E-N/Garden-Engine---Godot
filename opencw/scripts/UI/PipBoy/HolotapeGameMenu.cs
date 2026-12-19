using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy.Games;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.UI.Menus;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.PipBoy;

public partial class HolotapeGameMenu : MenuView
{
    private const string EmbeddedMovieId = "holotape_movie";

    private readonly int _index;
    private readonly Label _screen;
    private HolotapeGame _game;
    private bool _shownOver;

    public HolotapeGameMenu(int index)
    {
        _index = index;
        _game = CreateGame(index);
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;

        var background = new Panel { Name = "Background", MouseFilter = MouseFilterEnum.Ignore };
        background.AddThemeStyleboxOverride("panel", PipBoyStyle.Screen());
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var center = new CenterContainer { Name = "Center", MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _screen = new Label { Name = "Screen", MouseFilter = MouseFilterEnum.Ignore };
        _screen.AddThemeFontOverride("font", new SystemFont { FontNames = new[] { "Consolas", "Courier New", "monospace" } });
        _screen.AddThemeFontSizeOverride("font_size", 22);
        _screen.AddThemeColorOverride("font_color", PipBoyStyle.Accent);
        center.AddChild(_screen);
        Paint();
    }

    public override string Id => "holotape_game";

    public override bool IsModal => true;

    public override IReadOnlyList<MenuHint> Hints => _game.Over
        ? [new MenuHint(MenuInputAction.Accept, "Play again"), new MenuHint(MenuInputAction.Back, "Close")]
        : [new MenuHint(MenuInputAction.Back, "Close")];

    public static bool Open(GameUI? ui, IRecordReader? records, string? program)
    {
        if (ui is null || !IsInstanceValid(ui))
            return false;
        var menu = new HolotapeGameMenu(HolotapeGames.IndexFor(records, program));
        if (ui.OpenMenu(menu))
            return true;
        if (IsInstanceValid(menu))
            menu.QueueFree();
        return false;
    }

    public override bool HandleAction(MenuInputAction action)
    {
        if (action == MenuInputAction.Back)
            return false;
        if (_game.Over && action == MenuInputAction.Accept)
        {
            _game.Movies.DestroyMovie(EmbeddedMovieId);
            _game = CreateGame(_index);
        }
        else
            _game.Press(action);
        Paint();
        return true;
    }

    public override void _ExitTree()
    {
        _game.Movies.DestroyMovie(EmbeddedMovieId);
        base._ExitTree();
    }

    private static HolotapeGame CreateGame(int index)
    {
        var game = HolotapeGames.Create(index, Random.Shared);
        game.Movies.RegisterMovie(EmbeddedMovieId, game.Title);
        game.Movies.SetScreenInfo(EmbeddedMovieId, 1280, 720);
        return game;
    }

    public override void _Process(double delta)
    {
        _game.Tick(delta);
        Paint();
    }

    private void Paint()
    {
        var foot = !_game.Over ? _game.Help : _game.Won ? "YOU WIN" : "GAME OVER";
        var text = $"{_game.Title}\nScore {_game.Score}\n\n{_game.Render()}\n\n{foot}";
        if (_screen.Text != text)
            _screen.Text = text;
        if (_shownOver == _game.Over)
            return;
        _shownOver = _game.Over;
        RaiseHintsChanged();
    }
}
