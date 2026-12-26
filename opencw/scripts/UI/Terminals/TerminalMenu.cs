using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Terminals;

public partial class TerminalMenu : MenuView
{
    private readonly TerminalFlowModel _flow;
    private TerminalArtLayer? _art;
    private OpenCommonwealth.Services.Ui.Hud.HudState? _hiddenHud;
    private int _hudHideToken;
    private bool _barInArt;
    private bool _closing;
    private bool _hacking;
    private bool _lockedOut;
    private PlayerSessionEvents? _sessionEvents;

    public TerminalMenu(TerminalFlowModel flow)
    {
        ArgumentNullException.ThrowIfNull(flow);
        _flow = flow;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
    }

    public event Action? Finished;

    public override string Id => "terminal_menu";

    public override bool IsModal => true;

    public TerminalFlowModel Flow => _flow;

    public override IReadOnlyList<MenuHint> Hints => _flow.Hints;

    public override IReadOnlyList<KeyBinding>? KeyOverrides => TerminalArt.KeyOverrides;

    public override bool HintsInArt => _art?.DrawsBar ?? false;

    public override bool HandleAction(MenuInputAction action) => _flow.Handle(action);

    public override void SyncArtHints() => _art?.Sync(UsingController);

    public override void _Ready()
    {
        try
        {
            _art = TerminalArtLayer.TryCreate(this, _flow);
        }
        catch (Exception e)
        {
            GD.PushWarning($"Terminal art unavailable: {e.Message}");
            _art = null;
        }
        if (_art is not null)
            Sync();
        else
            SwfMovieSource.ReportArtFailure(this, TerminalArt.Movie);
    }

    public override void _GuiInput(InputEvent input)
    {
        if (_art is not { Shown: true })
            return;
        if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } btnClick
            && _art.ButtonHintAt(btnClick.Position) >= 0)
        {
            _flow.Handle(MenuInputAction.Back);
            AcceptEvent();
            return;
        }
        if (_flow.Phase == TerminalFlowPhase.Login)
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
            {
                _flow.Handle(MenuInputAction.Accept);
                AcceptEvent();
            }
            return;
        }
        if (_flow.Phase == TerminalFlowPhase.Hacking && _flow.Hack is { } hack)
        {
            GuiInputHack(hack, input);
            return;
        }
        if (_flow.Menu is not { } menu)
            return;
        if (input is InputEventMouseMotion motion)
        {
            if (_art.RowAt(motion.Position) is >= 0 and var hover)
                menu.Select(hover);
        }
        else if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click)
        {
            if (menu.IsTyping)
            {
                menu.Handle(MenuInputAction.Accept);
                AcceptEvent();
            }
            else if (_art.RowAt(click.Position) is >= 0 and var row)
            {
                menu.Activate(row);
                AcceptEvent();
            }
        }
    }

    public override void _EnterTree() => SetProcess(_flow.Phase != TerminalFlowPhase.Closed);

    public override void _ExitTree() => SetProcess(false);

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
            DetachFlow();
    }

    public override void OnOpened()
    {
        _hiddenHud = GameUI.Current?.Hud.State;
        _hudHideToken = _hiddenHud?.PushHidden() ?? 0;
        DetachFlow();
        _flow.Changed += Sync;
        _flow.Closed += OnFlowClosed;
        _flow.SoundRequested += OnSound;
        SetProcess(_flow.Phase != TerminalFlowPhase.Closed);
        Sync();
    }

    public override void OnClosed()
    {
        _hiddenHud?.PopHidden(_hudHideToken);
        _hiddenHud = null;
        _hudHideToken = 0;
        DetachFlow();
        SetProcess(false);
        _flow.Close();
        ReportHacking();
        base.OnClosed();
    }

    public override void _Process(double delta)
    {
        if (_flow.Phase == TerminalFlowPhase.Closed)
        {
            SetProcess(false);
            return;
        }
        _flow.Tick(delta);
        ReportHacking();
        _art?.Tick(UsingController);
    }

    private void GuiInputHack(HackingMenuModel hack, InputEvent input)
    {
        if (input is InputEventMouseMotion motion)
            hack.Hover(_art!.CellAt(motion.Position));
        else if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click)
        {
            if (hack.Phase == HackingPhase.Playing && !hack.Hover(_art!.CellAt(click.Position)))
                return;
            hack.Handle(MenuInputAction.Accept);
            AcceptEvent();
        }
    }

    private void OnSound(string name)
    {
        if (IsInstanceValid(this))
            MenuSounds.Play(this, name);
    }

    private void DetachFlow()
    {
        _flow.Changed -= Sync;
        _flow.Closed -= OnFlowClosed;
        _flow.SoundRequested -= OnSound;
    }

    private void ReportHacking()
    {
        _sessionEvents ??= PapyrusRuntime.Find(this)?.PlayerSession;
        if (!_lockedOut && _flow.Hack is { Phase: HackingPhase.LockedOut })
        {
            _lockedOut = true;
            _sessionEvents?.Raise(TutorialEvents.TerminalLockout);
        }
        var hacking = _flow.Phase == TerminalFlowPhase.Hacking;
        if (hacking == _hacking)
            return;
        _hacking = hacking;
        _sessionEvents?.Raise(hacking ? TutorialEvents.HackingEntered : TutorialEvents.HackingExited);
    }

    private void OnFlowClosed()
    {
        if (_closing)
            return;
        _closing = true;
        SetProcess(false);
        var host = GetParent() as MenuHost;
        if (host is not null && IsInstanceValid(host) && host.Stack.Contains(this))
            host.Stack.Remove(this);
        Finished?.Invoke();
    }

    private void Sync()
    {
        if (!IsInstanceValid(this))
            return;
        _art?.Sync(UsingController);
        if (HintsInArt != _barInArt)
        {
            _barInArt = HintsInArt;
            RaiseHintsChanged();
        }
    }
}
