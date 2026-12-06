using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.UI.Menus;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Terminals;

public partial class TerminalMenu : MenuView
{
    public const string TypingLoopSound = "UITerminalCharScrollLP";
    private const int WheelLines = 3;

    private readonly TerminalFlowModel _flow;
    private readonly TerminalScreenView _view;
    private AudioStreamPlayer? _typingLoop;
    private bool _typingOn;
    private bool _closing;

    public TerminalMenu(TerminalFlowModel flow)
    {
        ArgumentNullException.ThrowIfNull(flow);
        _flow = flow;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        _view = new TerminalScreenView(this, flow, () => GameUI.Current?.Hud?.State.Settings.Tint ?? HudColor.Default);
    }

    public event Action? Finished;

    public override string Id => "terminal_menu";

    public override bool IsModal => true;

    public TerminalFlowModel Flow => _flow;

    public override IReadOnlyList<MenuHint> Hints => _flow.Hints;

    public override bool HandleAction(MenuInputAction action)
    {
        if (!_view.Boot.Done)
        {
            _view.Boot.Skip();
            _view.Invalidate();
            return action is not (MenuInputAction.Accept or MenuInputAction.Back) || _flow.Handle(action);
        }
        if (action is MenuInputAction.Up or MenuInputAction.Down && _flow.Phase == TerminalFlowPhase.Menu
            && _flow.Menu is { EntriesVisible: false, IsBusy: false })
        {
            _view.Scroll(action == MenuInputAction.Up ? -WheelLines : WheelLines);
            return true;
        }
        return _flow.Handle(action);
    }

    public override void _Draw() => _view.Draw();

    public override void _GuiInput(InputEvent input)
    {
        if (!_view.Boot.Done || input is not InputEventMouse mouse)
            return;
        var (column, row) = _view.CellAt(mouse.Position);
        bool click = input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left };
        if (_flow.Phase == TerminalFlowPhase.Hacking && _flow.Hack is { } hack)
        {
            int cell = _view.Screen.HackCellAt(column, row);
            if (input is InputEventMouseMotion)
                hack.Hover(cell);
            else if (click && (hack.Phase != HackingPhase.Playing || hack.Hover(cell)))
            {
                hack.Handle(MenuInputAction.Accept);
                AcceptEvent();
            }
        }
        else if (_flow.Phase == TerminalFlowPhase.Menu && _flow.Menu is { } menu)
        {
            int entry = _view.Screen.EntryAt(column, row);
            bool ran = click && entry >= 0 && menu.Activate(entry);
            if (click && !ran && (menu.IsTyping || !menu.EntriesVisible))
                menu.Handle(MenuInputAction.Accept);
            else if (entry >= 0 && input is InputEventMouseMotion)
                menu.Select(entry);
            if (click)
                AcceptEvent();
        }
    }

    public override void OnOpened()
    {
        _flow.Changed -= Sync;
        _flow.Changed += Sync;
        _flow.Closed -= OnFlowClosed;
        _flow.Closed += OnFlowClosed;
        _flow.SoundRequested -= OnSound;
        _flow.SoundRequested += OnSound;
        Sync();
    }

    public override void OnClosed()
    {
        _flow.Changed -= Sync;
        _flow.Closed -= OnFlowClosed;
        _flow.SoundRequested -= OnSound;
        _flow.Close();
        SetTypingLoop(false);
        base.OnClosed();
    }

    public override void _Process(double delta)
    {
        if (_flow.Phase == TerminalFlowPhase.Closed)
            return;
        if (_view.Boot.Done)
            _flow.Tick(delta);
        else
        {
            _view.Boot.Tick(delta);
            _view.Invalidate();
        }
        SetTypingLoop(IsTyping());
        _view.Tick(delta);
    }

    private bool IsTyping() => !_view.Boot.Done || _flow.Phase switch
    {
        TerminalFlowPhase.Login => true,
        TerminalFlowPhase.Hacking => _flow.Hack is { Phase: HackingPhase.Typing },
        TerminalFlowPhase.Menu => _flow.Menu is { IsTyping: true },
        _ => false,
    };

    private void SetTypingLoop(bool on)
    {
        if (on == _typingOn)
            return;
        _typingOn = on;
        if (on)
        {
            _typingLoop = MenuSounds.PlayEditorId(this, TypingLoopSound, loop: true);
            return;
        }
        if (IsInstanceValid(_typingLoop))
        {
            _typingLoop!.Stop();
            _typingLoop.QueueFree();
        }
        _typingLoop = null;
    }

    private void OnSound(string name) => MenuSounds.Play(this, name);

    private void OnFlowClosed()
    {
        if (_closing)
            return;
        _closing = true;
        var host = GetParent() as MenuHost;
        if (host is not null && host.Stack.Contains(this))
            host.Stack.Remove(this);
        Finished?.Invoke();
    }

    private void Sync()
    {
        if (!IsInstanceValid(this))
            return;
        _view.Invalidate();
        if (_flow.TakeHintsChanged())
            RaiseHintsChanged();
    }
}
