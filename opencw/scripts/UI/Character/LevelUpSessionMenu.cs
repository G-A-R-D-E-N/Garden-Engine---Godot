using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.PipBoy;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Character;

public partial class LevelUpSessionMenu : MenuView
{
    private readonly Label _banner = PipBoyStyle.Line(string.Empty, PipBoyStyle.Accent, 20);
    private readonly Label _header = PipBoyStyle.Line(string.Empty, PipBoyStyle.Text, 18);
    private readonly HBoxContainer _special = new() { Name = "Special", MouseFilter = MouseFilterEnum.Ignore };
    private readonly ProgressBar _xp = new() { Name = "Xp", MinValue = 0, MaxValue = 1, Step = 0.001, ShowPercentage = false, CustomMinimumSize = new Vector2(0, 14) };
    private readonly Label _xpText = PipBoyStyle.Line(string.Empty, PipBoyStyle.Muted, 14);
    private readonly Label _summary = PipBoyStyle.Line(string.Empty, PipBoyStyle.Muted, 14, true);
    private readonly Label _status = PipBoyStyle.Line(string.Empty, PipBoyStyle.Accent, 16);
    private LevelUpSession? _session;
    private Panel? _panel;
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
        menu.Build(session);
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
        Detach();
        base.OnClosed();
    }

    private void Build(LevelUpSession session)
    {
        _session = session;
        var panel = _panel = new Panel { Name = "Panel", MouseFilter = MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", PipBoyStyle.Flat(PipBoyStyle.PanelFill, PipBoyStyle.PanelBorder));
        AddChild(panel);
        panel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 48);
        var column = new VBoxContainer { Name = "Column", MouseFilter = MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 8);
        panel.AddChild(column);
        column.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 18);
        var title = PipBoyStyle.Line("Level up", PipBoyStyle.Accent, 26);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        _special.AddThemeConstantOverride("separation", 16);
        column.AddChild(title);
        column.AddChild(_banner);
        column.AddChild(_header);
        column.AddChild(_special);
        column.AddChild(_xp);
        column.AddChild(_xpText);
        column.AddChild(new PerkChartView(session.Chart) { Name = "Chart" });
        column.AddChild(_summary);
        column.AddChild(_status);
        session.Changed += Sync;
        session.Chart.Changed += Sync;
        session.SoundRequested += OnSound;
        session.Closed += OnSessionClosed;
        Sync();
    }

    private void TryAddArt()
    {
        if (_session is null || !LevelUpArt.CanPlace(LevelUpArt.From(_session).Entries))
            return;
        SwfStageView? art = null;
        try
        {
            art = SwfArtLayer.TryCreate(this, LevelUpArt.Movie, "LevelUpMenuArt", LevelUpArt.Templates(), true, LevelUpArt.Required);
            if (art is null)
                return;
            _art = art;
            _words = SwfMovieSource.Translations();
            if (_panel is not null)
                _panel.Visible = false;
            Sync();
        }
        catch (Exception e)
        {
            GD.PushWarning($"Level-up art unavailable, using the drawn menu: {e.Message}");
            _art = null;
            _artSignature = string.Empty;
            if (_panel is not null)
                _panel.Visible = true;
            art?.QueueFree();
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

    private void Detach()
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
        _banner.Text = string.Join("   ", session.BannerLines);
        _banner.Visible = session.BannerLines.Count > 0;
        _header.Text = session.LevelLine + "    " + session.PointsLine;
        SyncSpecial(session.SpecialStrip);
        _xp.Visible = session.ShowXpBar;
        _xp.Value = session.XpFraction;
        _xpText.Text = session.XpText;
        _summary.Text = string.Join("\n", session.Summary);
        _summary.Visible = session.Summary.Count > 0;
        _status.Text = session.StatusLine;
        if (_art is not null)
            SyncArt(_art, session);
        RaiseHintsChanged();
    }

    private void SyncSpecial(IReadOnlyList<string> strip)
    {
        if (_special.GetChildCount() != strip.Count)
        {
            PipBoyStyle.Clear(_special);
            foreach (var _ in strip)
                _special.AddChild(PipBoyStyle.Line(string.Empty, PipBoyStyle.Text, 15));
        }
        for (var i = 0; i < strip.Count; i++)
        {
            if (_special.GetChild(i) is Label label)
                label.Text = strip[i];
        }
    }
}
