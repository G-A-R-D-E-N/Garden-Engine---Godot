using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;

namespace OpenCommonwealth.UI.Character;

public sealed partial class FavouritesCrossMenu : SwfArtMenu
{
    private static readonly Key[] QuickSlotKeys =
        [Key.Key1, Key.Key2, Key.Key3, Key.Key4, Key.Key5, Key.Key6, Key.Key7, Key.Key8, Key.Key9, Key.Key0, Key.Minus, Key.Equal];

    private FavouritesCrossModel? _model;
    private SwfTranslations? _words;
    private bool _controller;

    public FavouritesCrossMenu()
    {
        FocusMode = FocusModeEnum.None;
        ProcessMode = ProcessModeEnum.Always;
    }

    public override string Id => "favourites_cross_menu";

    public override bool IsModal => true;

    public FavouritesCrossModel? Model => _model;

    protected override string Entry => FavoritesArt.Movie;

    protected override bool Tinted => true;

    protected override bool HideHud => false;

    public static FavouritesCrossMenu Create(FavouritesCrossModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var menu = new FavouritesCrossMenu { Name = "FavouritesCrossMenu" };
        menu._model = model;
        model.Changed += menu.OnModelChanged;
        model.Closed += menu.OnModelClosed;
        model.SoundRequested += menu.OnModelSoundRequested;
        return menu;
    }

    public override void _Ready()
    {
        base._Ready();
        MouseFilter = MouseFilterEnum.Stop;
    }

    protected override SwfBindings Bindings() =>
        _model is { } model
            ? FavoritesArt.Build(model, UsingController, _words ??= SwfMovieSource.Translations())
            : new SwfBindings();

    public override bool HandleAction(MenuInputAction action) => _model?.Handle(action) ?? false;

    public override void _Process(double delta)
    {
        if (_model is not { } model)
            return;
        model.Tick(delta);
        if (UsingController != _controller)
        {
            _controller = UsingController;
            Refresh();
        }
        var pads = Input.GetConnectedJoypads();
        if (pads.Count == 0)
            return;
        var device = pads[0];
        model.Stick(Input.GetJoyAxis(device, JoyAxis.RightX), -Input.GetJoyAxis(device, JoyAxis.RightY));
    }

    public override void OnOpened()
    {
        base.OnOpened();
        MenuSounds.PlayEditorId(this, "UIPipBoyFavoriteMenuUp");
    }

    public override void OnClosed()
    {
        MenuSounds.PlayEditorId(this, "UIPipBoyFavoriteMenuDown");
        _model?.Cancel();
        DetachFavouritesModel();
        base.OnClosed();
    }

    public override void _Input(InputEvent @event)
    {
        if (_model is not { } model || @event is not InputEventKey { Pressed: true, Echo: false, CtrlPressed: false, AltPressed: false, MetaPressed: false } key)
            return;
        var code = key.Keycode == Key.None ? key.PhysicalKeycode : key.Keycode;
        if (code is Key.F or Key.Tab)
        {
            if (model.Handle(MenuInputAction.Back))
                GetViewport().SetInputAsHandled();
            return;
        }
        var slot = Array.IndexOf(QuickSlotKeys, code) + 1;
        if (slot <= 0)
            return;
        if (model.SelectAndActivate(slot))
            GetViewport().SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (_model is not { } model)
            return;
        if (@event is InputEventMouseMotion motion)
        {
            if (SlotAt(motion.Position) is { } hovered)
                model.Select(hovered);
            return;
        }
        if (@event is not InputEventMouseButton { Pressed: true } click)
            return;
        switch (click.ButtonIndex)
        {
            case MouseButton.WheelUp:
                model.Wheel(-1);
                AcceptEvent();
                break;
            case MouseButton.WheelDown:
                model.Wheel(1);
                AcceptEvent();
                break;
            case MouseButton.Left:
                if (SlotAt(click.Position) is { } slot)
                    model.SelectAndActivate(slot);
                else if (model.Highlighted is not null)
                    model.Activate();
                AcceptEvent();
                break;
        }
    }

    private int? SlotAt(Vector2 point)
    {
        if (_model is not { } model || Shell is null)
            return null;
        for (var slot = 1; slot <= FavouritesCrossModel.SlotCount; slot++)
        {
            if (model.IsVisible(slot) && Shell.TryNodeToView(FavoritesArt.Entry(slot), out var map)
                && (map * new Rect2(0f, 0f, (float)FavoritesArt.Cell, (float)FavoritesArt.Cell)).HasPoint(point))
                return slot;
        }
        return null;
    }

    private void OnModelChanged()
    {
        if (IsInstanceValid(this))
            Refresh();
    }

    private void OnModelClosed()
    {
        if (GetParent() is MenuHost host && host.Stack.Contains(this))
            host.Stack.Remove(this);
    }

    private void OnModelSoundRequested(string cue)
    {
        if (IsInstanceValid(this))
            MenuSounds.Play(this, cue);
    }

    private void DetachFavouritesModel()
    {
        if (_model is null)
            return;
        _model.Changed -= OnModelChanged;
        _model.Closed -= OnModelClosed;
        _model.SoundRequested -= OnModelSoundRequested;
        _model = null;
    }
}
