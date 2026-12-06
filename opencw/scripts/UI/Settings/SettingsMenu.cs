using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Settings;

public partial class SettingsMenu : MenuView
{
    private const string CancelCode = "Escape";

    private static readonly Dictionary<MouseButton, string> MouseCodes = new()
    {
        [MouseButton.Right] = "Mouse Right",
        [MouseButton.Middle] = "Mouse Middle",
        [MouseButton.Xbutton1] = "Mouse 4",
        [MouseButton.Xbutton2] = "Mouse 5",
    };

    private readonly GameUI _ui;
    private readonly SettingsPanelModel _panel;
    private SwfStageView? _art;
    private SwfTranslations _words = SwfTranslations.Empty;
    private string _artSignature = "";
    private int _hideToken;

    public SettingsMenu(GameUI ui, SettingsPageModel page, bool pause = false)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(page);
        _ui = ui;
        _panel = new SettingsPanelModel(page.Settings, pause, page.Keys);
        Name = "SettingsMenu";
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        ProcessMode = ProcessModeEnum.Always;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
    }

    public override string Id => "settings";

    public override bool IsModal => true;

    public override bool RouteMouseToGui => true;

    public override IReadOnlyList<MenuHint> Hints => SettingsPanelsArt.Hints(_panel.Level, _words);

    public override bool HintsInArt => SwfHintBars.ArtDrawsBar(_art is not null, _art?.HasNode(SettingsPanelsArt.HintBar) ?? false);

    public override void SyncArtHints() => Sync();

    public override void _Ready()
    {
        _art = SwfArtLayer.TryCreate(this, SettingsPanelsArt.Movie, "SettingsArt", true);
        if (_art is not null && SettingsPanelsArt.Required.FirstOrDefault(path => !_art.Has(path)) is { } missing)
        {
            GD.PushWarning($"[Settings] MainMenu.swf art lacks {missing}");
            _art.QueueFree();
            _art = null;
        }
        if (_art is not null)
            _words = SwfMovieSource.Translations();
    }

    public override void OnOpened()
    {
        _hideToken = _ui.Hud.State.PushHidden();
        if (_art is null)
        {
            GD.PushWarning("[Settings] MainMenu.swf art is unavailable, closing the settings menu");
            var dialog = new AcceptDialog { DialogText = "The settings menu could not be opened.", Title = "Unable to continue", ProcessMode = ProcessModeEnum.Always };
            _ui.AddChild(dialog);
            dialog.Confirmed += dialog.QueueFree;
            dialog.Canceled += dialog.QueueFree;
            dialog.PopupCentered();
            Callable.From(() => { _ui.CloseMenu(); }).CallDeferred();
            return;
        }
        Sync();
    }

    public override void _Process(double delta)
    {
        if (_panel.Tick(delta))
            Sync();
    }

    public override void _Input(InputEvent input)
    {
        if (!_panel.Remapping)
            return;
        var code = input switch
        {
            InputEventKey { Pressed: true, Echo: false } key => KeyCode(key) is { } named && (_panel.Device == InputDevice.Keyboard || named == CancelCode) ? named : null,
            InputEventJoypadButton { Pressed: true } pad when _panel.Device == InputDevice.Controller && pad.ButtonIndex != JoyButton.Invalid => "Pad " + pad.ButtonIndex,
            InputEventMouseButton { Pressed: true } mouse when _panel.Device == InputDevice.Keyboard => MouseCodes.GetValueOrDefault(mouse.ButtonIndex),
            _ => null,
        };
        if (code is null)
            return;
        GetViewport().SetInputAsHandled();
        if (code == CancelCode)
            _panel.Back();
        else if (_panel.Capture(code) == CaptureOutcome.Bound)
            MenuSounds.Play(this, MainMenuArt.OkSound);
        Sync();
    }

    public override void OnClosed()
    {
        if (_panel.Remapping)
            _panel.Back();
        if (_hideToken != 0)
        {
            _ui.Hud.State.PopHidden(_hideToken);
            _hideToken = 0;
        }
        base.OnClosed();
    }

    public override bool HandleAction(MenuInputAction action)
    {
        SyncDevice();
        if (_panel.Remapping)
        {
            if (action == MenuInputAction.Back)
            {
                _panel.Back();
                Sync();
            }
            return true;
        }
        if (action is MenuInputAction.Up or MenuInputAction.Down)
        {
            if (action == MenuInputAction.Up ? _panel.Up() : _panel.Down())
                MenuSounds.Play(this, MainMenuArt.FocusSound);
        }
        else if (action == MenuInputAction.Left)
            _panel.Left();
        else if (action == MenuInputAction.Right)
            _panel.Right();
        else if (action == MenuInputAction.Accept)
            Press();
        else if (action == MenuInputAction.Compare)
            _panel.Defaults();
        else if (action == MenuInputAction.Back)
        {
            MenuSounds.Play(this, MainMenuArt.CancelSound);
            if (!_panel.Back())
                return false;
        }
        else
            return false;
        Sync();
        return true;
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (_art is null || @event is not InputEventMouseButton { Pressed: true } click)
            return;
        AcceptEvent();
        if (click.ButtonIndex == MouseButton.WheelUp)
            HandleAction(MenuInputAction.Up);
        else if (click.ButtonIndex == MouseButton.WheelDown)
            HandleAction(MenuInputAction.Down);
        else if (click.ButtonIndex == MouseButton.Right)
        {
            if (!HandleAction(MenuInputAction.Back))
                _ui.CloseMenu();
        }
        else if (click.ButtonIndex == MouseButton.Left)
            Click(_art.StageToView.AffineInverse() * click.Position);
    }

    private void Click(Vector2 stage)
    {
        SyncDevice();
        var level = _panel.Level;
        var first = level == PanelLevel.Categories ? 0 : _panel.First;
        var total = level switch
        {
            PanelLevel.Categories => SettingsPanelRows.Categories.Count,
            PanelLevel.Controls => ControlRows.All.Count,
            _ => _panel.Rows.Count,
        };
        var last = Math.Min(total, first + SettingsPanelModel.VisibleRows);
        for (var index = first; index < last; index++)
        {
            var (x, y, w, h) = level switch
            {
                PanelLevel.Categories => SettingsPanelsArt.CategoryRect(index),
                PanelLevel.Controls => SettingsPanelsArt.ControlRect(index, last),
                _ => SettingsPanelsArt.OptionRect(index - first),
            };
            if (!new Rect2((float)x, (float)y, (float)w, (float)h).HasPoint(stage))
                continue;
            _panel.Select(index);
            Press();
            Sync();
            return;
        }
    }

    private void SyncDevice()
    {
        if (!_panel.Remapping)
            _panel.Device = UsingController ? InputDevice.Controller : InputDevice.Keyboard;
    }

    private static string? KeyCode(InputEventKey key)
    {
        var code = key.Keycode == Key.None ? key.PhysicalKeycode : key.Keycode;
        if (code == Key.Escape)
            return CancelCode;
        return code == Key.None ? null : OS.GetKeycodeString(code);
    }

    private void Press()
    {
        if (_panel.Accept())
            MenuSounds.Play(this, MainMenuArt.OkSound);
    }

    private void Sync()
    {
        if (_art is null)
            return;
        SyncDevice();
        var bindings = SettingsPanelsArt.Build(_panel, _words, UsingController);
        var signature = bindings.Signature();
        if (signature == _artSignature)
            return;
        _artSignature = signature;
        _art.Apply(bindings);
    }
}
