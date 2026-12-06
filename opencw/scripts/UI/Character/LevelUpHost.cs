using Godot;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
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
    private int _lastLevel;
    private bool _gainedXp;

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
        _watcher.OpenRequested += OnOpenRequested;
        _watcher.ReminderDue += OnReminder;
        service.Changed += OnServiceChanged;
        PlayerExperience.Current.Gained += OnExperienceGained;
        ProcessMode = ProcessModeEnum.Always;
    }

    public event Action<int, IReadOnlyList<LevelUpChoice>>? SessionClosed;

    public bool IsSessionOpen => _session is not null;

    public override void _ExitTree()
    {
        if (_service is not null)
            _service.Changed -= OnServiceChanged;
        PlayerExperience.Current.Gained -= OnExperienceGained;
        _watcher.OpenRequested -= OnOpenRequested;
        _watcher.ReminderDue -= OnReminder;
    }

    public override void _Process(double delta) => _watcher.Tick(delta);

    public bool Open()
    {
        if (_ui is null || _service is null || _session is not null)
            return false;
        var session = LevelUpSession.TryOpen(_service, _ui.IsAnyMenuOpen || _ui.IsModalOverlayOpen, _ui.GetTree().Paused);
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
        _watcher.MenuOpen = true;
        session.Closed += OnSessionClosed;
        session.Discarded += OnSessionDiscarded;
        return true;
    }

    private void OnSessionDiscarded()
    {
        _session = null;
        _watcher.MenuOpen = false;
        _watcher.PerkPoints = _service!.Snapshot.PerkPoints;
    }

    private bool DefaultCanInterrupt() => _ui is not null && !_ui.IsAnyMenuOpen && !_ui.IsModalOverlayOpen && !_ui.GetTree().Paused;

    private void OnExperienceGained(long _) => _gainedXp = true;

    private void OnServiceChanged()
    {
        var snapshot = _service!.Snapshot;
        _watcher.PerkPoints = snapshot.PerkPoints;
        var announce = LevelUpWatcher.ShouldAnnounce(_lastLevel, _gainedXp, snapshot.Level);
        _lastLevel = snapshot.Level;
        _gainedXp = false;
        if (!announce)
            return;
        _ui?.Hud.Toasts.Post(LevelUpWatcher.GainedNotice(snapshot.Level, snapshot.PerkPoints), ToastKind.Success);
        _watcher.LevelGained(snapshot.PerkPoints);
    }

    private void OnOpenRequested() => Open();

    private void OnReminder(int points) => _ui?.Hud.Toasts.Post(LevelUpWatcher.ReminderText, ToastKind.Info);

    private void OnSessionClosed(int points, IReadOnlyList<LevelUpChoice> choices)
    {
        _session = null;
        _watcher.MenuOpen = false;
        _watcher.PerkPoints = points;
        if (choices.Count > 0)
            _ui?.Hud.Toasts.Post("Chosen: " + string.Join(", ", choices.Select(choice => choice.Line)), ToastKind.Info);
        SessionClosed?.Invoke(points, choices);
    }
}
