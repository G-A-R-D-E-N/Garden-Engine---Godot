using Godot;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.UI.Menus;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Character;

public partial class LevelUpHost : Node
{
    private readonly GameUI? _ui;
    private readonly IProgressionService? _service;
    private readonly LevelUpWatcher _watcher;
    private LevelUpSession? _session;
    private LevelUpSessionMenu? _menu;
    private int _lastLevel;
    private bool _gainedXp;
    private bool _subscribed;
    private bool _requested;

    public LevelUpHost()
    {
        _watcher = new LevelUpWatcher(() => false);
        ProcessMode = ProcessModeEnum.Always;
    }

    public LevelUpHost(GameUI ui, IProgressionService service, Func<bool>? canInterrupt = null)
    {
        _ui = ui;
        _service = service;
        _watcher = new LevelUpWatcher(canInterrupt ?? DefaultCanInterrupt);
        var snapshot = service.Snapshot;
        _lastLevel = snapshot.Level;
        _watcher.PerkPoints = snapshot.PerkPoints;
        _watcher.ReminderDelaySeconds = PlayerExperience.Current.Curve.ReminderSeconds;
        EnsureSubscribed();
        ProcessMode = ProcessModeEnum.Always;
    }

    public event Action<int, IReadOnlyList<LevelUpChoice>>? SessionClosed;

    public bool IsSessionOpen => _session is not null;

    public override void _EnterTree()
    {
        base._EnterTree();
        EnsureSubscribed();
        SetProcess(true);
    }

    public override void _ExitTree()
    {
        SetProcess(false);
        Unsubscribe();
        CloseOpenMenu();
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            Unsubscribe();
            CloseOpenMenu();
            SessionClosed = null;
        }
        base._Notification(what);
    }

    private void EnsureSubscribed()
    {
        if (_subscribed || _service is null)
            return;
        _subscribed = true;
        _watcher.OpenRequested += OnOpenRequested;
        _watcher.ReminderDue += OnReminder;
        _service.Changed += OnServiceChanged;
        PlayerExperience.Current.Gained += OnExperienceGained;
        PlayerStatusModel.PerkChartRequested += OnChartRequested;
    }

    private void Unsubscribe()
    {
        if (!_subscribed)
            return;
        _subscribed = false;
        if (_service is not null)
            _service.Changed -= OnServiceChanged;
        PlayerExperience.Current.Gained -= OnExperienceGained;
        PlayerStatusModel.PerkChartRequested -= OnChartRequested;
        _watcher.OpenRequested -= OnOpenRequested;
        _watcher.ReminderDue -= OnReminder;
    }

    private void CloseOpenMenu()
    {
        var menu = _menu;
        _menu = null;
        if (menu is not null && IsInstanceValid(menu) && menu.GetParent() is MenuHost host && IsInstanceValid(host) && host.Stack.Contains(menu))
            host.Stack.Remove(menu);
        else if (menu is not null && IsInstanceValid(menu) && !menu.IsQueuedForDeletion())
            menu.QueueFree();
        var openSession = DetachSession();
        openSession?.Discard();
    }

    // Ordering: opens on a later frame, once the requesting menu has left the stack and the tree is unpaused.
    public void Request() => _requested = true;

    public override void _Process(double delta)
    {
        _watcher.ReminderDelaySeconds = PlayerExperience.Current.Curve.ReminderSeconds;
        if (_requested && DefaultCanInterrupt())
        {
            _requested = false;
            Open();
        }
        _watcher.Tick(delta);
    }

    public bool Open()
    {
        if (_ui is null || !IsInstanceValid(_ui) || !_ui.IsInsideTree() || _ui.GetTree() is not { } tree || _service is null || _session is not null)
            return false;
        var session = LevelUpSession.TryOpen(_service, _ui.IsAnyMenuOpen || _ui.IsModalOverlayOpen, tree.Paused);
        if (session is null)
            return false;
        var menu = LevelUpSessionMenu.Create(session);
        if (!_ui.OpenMenu(menu))
        {
            session.Discard();
            menu.QueueFree();
            return false;
        }
        _session = session;
        _menu = menu;
        _watcher.MenuOpen = true;
        session.Closed += OnSessionClosed;
        session.Discarded += OnSessionDiscarded;
        return true;
    }

    private void OnChartRequested() => Callable.From(ReplaceMenuWithChart).CallDeferred();

    private void ReplaceMenuWithChart()
    {
        if (!IsInstanceValid(this) || _session is not null || _ui is null || !IsInstanceValid(_ui))
            return;
        _ui.CloseMenu();
        Open();
    }

    private LevelUpSession? DetachSession()
    {
        var session = _session;
        _session = null;
        _menu = null;
        _watcher.MenuOpen = false;
        if (session is not null)
        {
            session.Closed -= OnSessionClosed;
            session.Discarded -= OnSessionDiscarded;
        }
        return session;
    }

    private void OnSessionDiscarded()
    {
        DetachSession();
        if (_service is not null)
            _watcher.PerkPoints = _service.Snapshot.PerkPoints;
    }

    private bool DefaultCanInterrupt() =>
        _ui is not null && IsInstanceValid(_ui) && _ui.IsInsideTree() && _ui.GetTree() is { } tree
        && !_ui.IsAnyMenuOpen && !_ui.IsModalOverlayOpen && !tree.Paused;

    private void OnExperienceGained(long _) => _gainedXp = true;

    private void OnServiceChanged()
    {
        if (_service is null)
            return;
        var snapshot = _service.Snapshot;
        _watcher.PerkPoints = snapshot.PerkPoints;
        _watcher.ReminderDelaySeconds = PlayerExperience.Current.Curve.ReminderSeconds;
        var announce = LevelUpWatcher.ShouldAnnounce(_lastLevel, _gainedXp, snapshot.Level);
        _lastLevel = snapshot.Level;
        _gainedXp = false;
        if (!announce)
            return;
        if (_ui is not null && IsInstanceValid(_ui))
            _ui.Hud.Toasts.Post(LevelUpWatcher.GainedNotice(snapshot.Level, snapshot.PerkPoints), ToastKind.Success);
        _watcher.LevelGained(snapshot.PerkPoints);
    }

    private void OnOpenRequested() => Open();

    private void OnReminder(int points)
    {
        if (_ui is not null && IsInstanceValid(_ui))
            _ui.Hud.Toasts.Post(LevelUpWatcher.ReminderText, ToastKind.Info);
    }

    private void OnSessionClosed(int points, IReadOnlyList<LevelUpChoice> choices)
    {
        DetachSession();
        _watcher.PerkPoints = points;
        if (choices.Count > 0 && _ui is not null && IsInstanceValid(_ui))
            _ui.Hud.Toasts.Post("Chosen: " + string.Join(", ", choices.Select(choice => choice.Line)), ToastKind.Info);
        SessionClosed?.Invoke(points, choices);
    }
}
