using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Character;

public partial class LevelUpSessionMenu : MenuView
{
    private LevelUpSession? _session;
    private SwfStageView? _art;
    private SwfTranslations _words = SwfTranslations.Empty;
    private string _artSignature = string.Empty;
    private string? _panFor;
    private bool _artController;
    private double _panY = LevelUpArt.MaxY;
    private AudioStreamPlayer? _perkSoundPlayer;

    public LevelUpSessionMenu()
    {
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
    }

    public override string Id => "level_up_session_menu";

    public override bool IsModal => true;

    public event Action<string>? SoundRequested;

    public LevelUpSession? Session => _session;

    public bool ArtActive => _art is not null;

    public override bool RouteMouseToGui => _art is not null;

    public override IReadOnlyList<MenuHint> Hints =>
        _session is null ? base.Hints : _art is null ? _session.Hints : LevelUpArt.Hints(LevelUpArt.From(_session), _words);

    public override bool HintsInArt => SwfHintBars.ArtDrawsBar(_art is not null, _art?.HasNode(LevelUpArt.HintBar) ?? false);

    public override void SyncArtHints()
    {
        if (_art is not null && _session is not null && UsingController != _artController)
            SyncArt(_art, _session);
    }

    public static LevelUpSessionMenu Create(LevelUpSession session)
    {
        var menu = new LevelUpSessionMenu { Name = "LevelUpSessionMenu" };
        menu.BuildLevelUp(session);
        return menu;
    }

    public override bool HandleAction(MenuInputAction action)
    {
        if (_session is null)
            return false;
        if (_art is null)
            return _session.Handle(action);
        if (action is MenuInputAction.Compare or MenuInputAction.Favourite)
            return true;
        if (action == MenuInputAction.SwitchView)
        {
            _session.Chart.ToggleZoom();
            return true;
        }
        if (action is MenuInputAction.Up or MenuInputAction.Down or MenuInputAction.Left or MenuInputAction.Right)
        {
            if (LevelUpArt.Neighbour(LevelUpArt.From(_session).Entries, _session.Chart.SelectedId, action) is { } id)
                _session.Chart.Select(id);
            return true;
        }
        return _session.Handle(action);
    }

    public override void _Ready() => TryAddArt();

    public override void _Process(double delta) => _session?.Tick(delta);

    private OpenCommonwealth.Services.Ui.Hud.HudState? _hiddenHud;
    private int _hudHideToken;

    public override void _GuiInput(InputEvent input)
    {
        if (_session is null || _art is null)
            return;
        if (input is InputEventMouseMotion motion)
        {
            HandleMouseMotion(motion);
            return;
        }
        if (input is InputEventMouseButton { Pressed: true } button)
            HandleMouseButton(button);
    }

    public override void OnOpened()
    {
        _hiddenHud = GameUI.Current?.Hud.State;
        _hudHideToken = _hiddenHud?.PushHidden() ?? 0;
        if (_session is null)
            return;
        foreach (var name in _session.OpenSounds)
            OnSound(name);
        OnPerkSoundChanged(_session.Chart.SelectedPerkSoundId);
        Sync();
    }

    public override void OnClosed()
    {
        StopPerkSound();
        _hiddenHud?.PopHidden(_hudHideToken);
        _hiddenHud = null;
        _hudHideToken = 0;
        if (_session is { IsClosed: false })
            _session.Discard();
        DetachLevelUpModel();
        base.OnClosed();
    }

    private void BuildLevelUp(LevelUpSession session)
    {
        _session = session;
        session.Changed += Sync;
        session.Chart.Changed += Sync;
        session.Chart.PerkSoundChanged += OnPerkSoundChanged;
        session.SoundRequested += OnSound;
        session.Closed += OnSessionClosed;
        Sync();
    }

    private void TryAddArt()
    {
        if (_session is null || !LevelUpArt.CanPlace(LevelUpArt.From(_session).Entries))
        {
            if (_session is not null)
            {
                GD.PushWarning("Level-up art could not place perk chart entries");
                SwfMovieSource.ReportArtFailure(this, LevelUpArt.Movie);
            }
            return;
        }
        SwfStageView? art = null;
        try
        {
            art = SwfArtLayer.TryCreate(this, LevelUpArt.Movie, "LevelUpMenuArt", LevelUpArt.Templates(), true, LevelUpArt.Required);
            if (art is null)
            {
                SwfMovieSource.ReportArtFailure(this, LevelUpArt.Movie);
                return;
            }
            if (GetNodeOrNull<ColorRect>("Backdrop") is null)
            {
                var backdrop = new ColorRect
                {
                    Name = "Backdrop",
                    Color = new Color(0.01f, 0.025f, 0.015f, 0.88f),
                    MouseFilter = MouseFilterEnum.Ignore,
                };
                backdrop.SetAnchorsPreset(LayoutPreset.FullRect);
                AddChild(backdrop);
                MoveChild(backdrop, 0);
            }
            _art = art;
            if (GetParent() is MenuHost host && host.TopView == this && IsInstanceValid(host.Router))
                host.Router.RouteMouseToGui = RouteMouseToGui;
            _words = SwfMovieSource.Translations();
            Sync();
        }
        catch (Exception e)
        {
            GD.PushWarning($"Level-up art unavailable: {e.Message}");
            _art = null;
            _artSignature = string.Empty;
            art?.QueueFree();
            SwfMovieSource.ReportArtFailure(this, LevelUpArt.Movie);
        }
    }

    private bool BorderLocal(SwfStageView art, LevelUpCell cell, out Vector2 local)
    {
        local = default;
        if (!art.TryNodeToView(LevelUpArt.Grid, out var grid) || !art.TryNodeToView(LevelUpArt.CellPath(cell.Row, cell.Col) + "/border", out var border))
            return false;
        local = grid.AffineInverse() * border.Origin;
        return true;
    }

    private void SyncArt(SwfStageView art, LevelUpSession session)
    {
        var state = LevelUpArt.From(session);
        var selected = LevelUpArt.Find(state);
        var cell = selected is null ? null : LevelUpArt.CellOf(selected);
        var border = default(Vector2);
        var located = cell is { } c && BorderLocal(art, c, out border);
        if (!session.Chart.IsZoomedOut && state.SelectedId != _panFor && cell is { } at && located)
        {
            _panFor = state.SelectedId;
            _panY = LevelUpArt.Pan(_panY, border.Y, at.Row);
        }
        _artController = UsingController;
        var bindings = LevelUpArt.Build(state, _panY, _words, _artController, session.Chart.IsZoomedOut);
        if (located)
        {
            if (art.Metrics.Origin(LevelUpArt.Selection, out var rx, out var ry))
                bindings.Place[LevelUpArt.Selection] = LevelUpArt.SelectionPlace(border.X, border.Y, rx, ry);
            bindings.Place[LevelUpArt.Info] = LevelUpArt.InfoPlace(_panY, border.Y);
        }
        var signature = bindings.Signature();
        if (signature == _artSignature)
            return;
        _artSignature = signature;
        art.Apply(bindings);
    }

    private void DetachLevelUpModel()
    {
        StopPerkSound();
        if (_session is null)
            return;
        _session.Changed -= Sync;
        _session.Chart.Changed -= Sync;
        _session.Chart.PerkSoundChanged -= OnPerkSoundChanged;
        _session.SoundRequested -= OnSound;
        _session.Closed -= OnSessionClosed;
        _session = null;
    }

    private void HandleMouseMotion(InputEventMouseMotion motion)
    {
        if (_session is null || _session.Chart.IsConfirming)
            return;
        if (EntryAtViewport(motion.Position) is { } entry && entry.Id != _session.Chart.SelectedId)
            _session.Chart.Select(entry.Id);
    }

    private void HandleMouseButton(InputEventMouseButton button)
    {
        if (_session is null)
            return;
        switch (button.ButtonIndex)
        {
            case MouseButton.Left:
                HandleLeftClick(button.Position);
                AcceptEvent();
                break;
            case MouseButton.Right:
                if (_session.Chart.IsConfirming)
                    _session.Chart.CancelConfirm();
                else
                    _session.Chart.ToggleZoom();
                AcceptEvent();
                break;
            case MouseButton.WheelUp:
                _session.Chart.SetZoomedOut(false);
                AcceptEvent();
                break;
            case MouseButton.WheelDown:
                _session.Chart.SetZoomedOut(true);
                AcceptEvent();
                break;
        }
    }

    private void HandleLeftClick(Vector2 position)
    {
        if (_session is null || EntryAtViewport(position) is not { } entry)
            return;
        if (_session.Chart.IsConfirming)
        {
            if (entry.Id == _session.Chart.SelectedId)
                _session.Chart.Confirm();
            else
                _session.Chart.CancelConfirm();
            return;
        }
        if (entry.Id == _session.Chart.SelectedId)
            _session.Chart.Accept();
        else
            _session.Chart.Select(entry.Id);
    }

    private PerkChartEntry? EntryAtViewport(Vector2 viewportPoint)
    {
        if (_art is null || _session is null)
            return null;
        var stage = _art.StageToView.AffineInverse() * viewportPoint;
        var cell = LevelUpArt.CellAtStage(stage.X, stage.Y, _panY, _session.Chart.IsZoomedOut);
        return cell is { } hit ? LevelUpArt.EntryAtCell(LevelUpArt.From(_session).Entries, hit) : null;
    }

    private void OnPerkSoundChanged(string? soundId)
    {
        StopPerkSound();
        if (soundId is { Length: > 0 } && IsInsideTree())
            _perkSoundPlayer = MenuSounds.PlayFormKey(this, soundId);
    }

    private void StopPerkSound()
    {
        if (_perkSoundPlayer is not null && IsInstanceValid(_perkSoundPlayer))
        {
            _perkSoundPlayer.Stop();
            _perkSoundPlayer.QueueFree();
        }
        _perkSoundPlayer = null;
    }

    private void OnSound(string name)
    {
        MenuSounds.Play(this, name);
        SoundRequested?.Invoke(name);
    }

    private void OnSessionClosed(int points, IReadOnlyList<LevelUpChoice> choices)
    {
        if (GetParent() is MenuHost host && host.Stack.Contains(this))
            host.Stack.Remove(this);
    }

    private void Sync()
    {
        var session = _session;
        if (session is null || !IsInstanceValid(this))
            return;
        if (_art is not null)
            SyncArt(_art, session);
        RaiseHintsChanged();
    }
}
