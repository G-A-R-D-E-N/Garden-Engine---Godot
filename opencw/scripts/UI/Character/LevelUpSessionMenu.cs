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

    public override void OnOpened()
    {
        if (_session is null)
            return;
        foreach (var name in _session.OpenSounds)
            OnSound(name);
        Sync();
    }

    public override void OnClosed()
    {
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
            _art = art;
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
        if (state.SelectedId != _panFor && cell is { } at && located)
        {
            _panFor = state.SelectedId;
            _panY = LevelUpArt.Pan(_panY, border.Y, at.Row);
        }
        _artController = UsingController;
        var bindings = LevelUpArt.Build(state, _panY, _words, _artController);
        if (located && art.Metrics.Origin(LevelUpArt.Selection, out var rx, out var ry))
            bindings.Place[LevelUpArt.Selection] = LevelUpArt.SelectionPlace(border.X, border.Y, rx, ry);
        var signature = bindings.Signature();
        if (signature == _artSignature)
            return;
        _artSignature = signature;
        art.Apply(bindings);
    }

    private void DetachLevelUpModel()
    {
        if (_session is null)
            return;
        _session.Changed -= Sync;
        _session.Chart.Changed -= Sync;
        _session.SoundRequested -= OnSound;
        _session.Closed -= OnSessionClosed;
        _session = null;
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
