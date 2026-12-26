using Godot;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Swf;

public readonly record struct SwfListTarget(string Anchor, int First, int Count, Action<int> Select, Action<int> Activate);

public abstract partial class SwfListArtMenu : ListDetailMenu
{
    private SwfStageView? _art;
    private ulong? _signature;
    private HudState? _hiddenHud;
    private int _hudHideToken;

    public bool ArtActive => _art is not null;

    protected bool CardArt => _art is { } art && art.HasTemplate(ItemCardArt.Entry);

    protected ISwfMetrics? Metrics => _art?.Metrics;

    public override double? HintStageTop => _art is null ? null : Movie == ContainerArt.Movie ? ContainerArt.HintTop : Movie == BarterArt.Movie ? BarterArt.HintTop : null;

    protected SwfScroll Scroll { get; } = new();

    protected SwfTranslations Words { get; private set; } = SwfTranslations.Empty;

    protected virtual IReadOnlyList<KeyBinding>? HintKeys => KeyOverrides;

    protected abstract string Movie { get; }

    protected abstract string HintBar { get; }

    protected virtual bool ArtHidden => false;

    protected virtual bool IsOverlay(Node node) => false;

    protected virtual bool NeedsRefresh(Vector2 artSize) => true;

    protected virtual void Refreshed() { }

    protected virtual void ArtChanged() { }

    protected virtual bool ArtComplete(SwfStageView view) => true;

    public override bool HintsInArt => SwfHintBars.ArtDrawsBar(_art is not null, _art?.HasNode(HintBar) ?? false);

    protected abstract SwfBindings Build();

    protected abstract bool PointerActive { get; }

    protected abstract IEnumerable<SwfListTarget> Targets();

    public override void _Ready()
    {
        Words = SwfMovieSource.Translations();
        TryAddArt();
    }

    public override void OnOpened()
    {
        base.OnOpened();
        if (Movie != WorkshopArt.Movie)
        {
            _hiddenHud = GameUI.Current?.Hud.State;
            _hudHideToken = _hiddenHud?.PushHidden() ?? 0;
        }
    }

    public override void OnClosed()
    {
        _hiddenHud?.PopHidden(_hudHideToken);
        _hiddenHud = null;
        _hudHideToken = 0;
        base.OnClosed();
    }

    // Constraint: the drawn children stay in the tree, hidden, so any art failure restores the unchanged drawn menu.
    private void TryAddArt()
    {
        SwfStageView? view = null;
        try
        {
            var scene = SwfSceneConverter.LoadOrConvert(Movie, SwfMovieSource.Stamp(), () => SwfMovieSource.OpenStage(Movie));
            if (scene is null)
                return;
            view = new SwfStageView { Name = "ListArt" };
            AddChild(view);
            view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            view.LoadScene(scene);
            if (!ArtComplete(view))
            {
                GD.PushWarning($"{Movie} lacks required art, using the drawn menu");
                DropArt(view);
                return;
            }
            var tint = HudPrefs.LoadLayered();
            view.SetTint(tint);
            foreach (var child in GetChildren())
                if (child is CanvasItem item && item != view && !IsOverlay(item))
                    item.Visible = false;
            _art = view;
            ArtChanged();
            Refresh();
        }
        catch (Exception e)
        {
            GD.PushWarning($"List art unavailable, using the drawn menu: {e.Message}");
            DropArt(view);
        }
    }

    private void DropArt(SwfStageView? view)
    {
        _art = null;
        ArtChanged();
        view?.QueueFree();
        foreach (var child in GetChildren())
            if (child is CanvasItem item && item != view && !IsOverlay(item))
                item.Visible = true;
        RaiseHintsChanged();
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        Refresh();
    }

    private void Refresh()
    {
        if (_art is null)
            return;
        try
        {
            SyncVisibility();
            if (!NeedsRefresh(_art.Size))
                return;
            var bindings = Build();
            Refreshed();
            SwfHintBars.Add(bindings, HintBar, Hints, UsingController, HintKeys);
            var signature = bindings.ContentFingerprint(_art.Size.X, _art.Size.Y);
            if (signature == _signature)
                return;
            _signature = signature;
            _art.Apply(bindings);
        }
        catch (Exception e)
        {
            GD.PushWarning($"List art failed, using the drawn menu: {e.Message}");
            DropArt(_art);
        }
    }

    private void SyncVisibility()
    {
        var hidden = ArtHidden;
        if (_art!.Visible != hidden)
            return;
        _art.Visible = !hidden;
        foreach (var child in GetChildren())
            if (child is CanvasItem item && item != _art && !IsOverlay(item))
                item.Visible = hidden;
        RaiseHintsChanged();
    }

    public override void _GuiInput(InputEvent input)
    {
        if (_art is null || !PointerActive)
            return;
        switch (input)
        {
            case InputEventMouseMotion motion when Hit(motion.Position, out var target, out var index):
                target.Select(index);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click when Hit(click.Position, out var target, out var index):
                target.Activate(index);
                AcceptEvent();
                break;
        }
    }

    private bool Hit(Vector2 point, out SwfListTarget target, out int index)
    {
        foreach (var candidate in Targets())
        {
            var rect = _art!.ListRect(candidate.Anchor, SwfBindings.ListRows);
            if (!rect.HasPoint(point - _art.Position))
                continue;
            var absolute = candidate.First + (int)((point.Y - _art.Position.Y - rect.Position.Y) / (rect.Size.Y / SwfBindings.ListRows));
            if (absolute < candidate.Count)
            {
                target = candidate;
                index = absolute;
                return true;
            }
        }
        target = default;
        index = -1;
        return false;
    }
}
