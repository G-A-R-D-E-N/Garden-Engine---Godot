using Godot;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.UI.Menus;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Swf;

public readonly record struct SwfListTarget(string Anchor, int First, int Count, Action<int> Select, Action<int> Activate);

public abstract partial class SwfListArtMenu : ListDetailMenu
{
    private SwfStageView? _art;
    private string _signature = "";

    public bool ArtActive => _art is not null;

    protected bool CardArt => _art is { } art && art.HasTemplate(ItemCardArt.Entry);

    public override double? HintStageTop => _art is null ? null : Movie == ContainerArt.Movie ? ContainerArt.HintTop : Movie == BarterArt.Movie ? BarterArt.HintTop : null;

    protected SwfScroll Scroll { get; } = new();

    protected SwfTranslations Words { get; private set; } = SwfTranslations.Empty;

    protected virtual IReadOnlyList<KeyBinding>? HintKeys => KeyOverrides;

    protected abstract string Movie { get; }

    protected abstract string HintBar { get; }

    protected virtual bool ArtHidden => false;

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

    // Constraint: the drawn children stay in the tree, hidden, so any art failure restores the unchanged drawn menu.
    private void TryAddArt()
    {
        SwfStageView? view = null;
        try
        {
            var scene = SwfSceneConverter.LoadOrConvert(Movie, SwfMovieSource.Stamp(), () => SwfMovieSource.Open(Movie));
            if (scene is null)
                return;
            view = new SwfStageView { Name = "ListArt" };
            AddChild(view);
            view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            view.Load(scene);
            if (!ArtComplete(view))
            {
                GD.PushWarning($"{Movie} lacks required art, using the drawn menu");
                DropArt(view);
                return;
            }
            var tint = HudPrefs.Load();
            view.SetTint(tint);
            foreach (var child in GetChildren())
                if (child is CanvasItem item && item != view)
                    item.Visible = false;
            _art = view;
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
        view?.QueueFree();
        foreach (var child in GetChildren())
            if (child is CanvasItem item && item != view)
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
            var bindings = Build();
            SwfHintBars.Add(bindings, HintBar, Hints, UsingController, HintKeys);
            var signature = bindings.Signature() + "|" + _art.Size;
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
            if (child is CanvasItem item && item != _art)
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

public sealed partial class SwfWorkshopMenu : SwfListArtMenu
{
    private readonly HashSet<string> _warned = [];
    private WorkshopBuildController _controller = null!;
    private WorkshopArtView _view = null!;

    public static SwfWorkshopMenu Create(WorkshopBuildController controller, IWorkshopWorld world, IWorkshopCatalog catalog, IRecordReader records)
    {
        var view = new WorkshopArtView(controller, world, catalog, GmstSettings.Text(records, WorkshopArt.HeaderSetting));
        var menu = new SwfWorkshopMenu { Name = "ListDetailMenu", MenuId = "workshop_build_menu", _controller = controller, _view = view };
        controller.Changed += view.Invalidate;
        menu.Attach(controller);
        return menu;
    }

    private bool Confirming => _controller.IsConfirming;

    protected override string Movie => WorkshopArt.Movie;

    protected override string HintBar => WorkshopArt.HintBar;

    protected override bool ArtHidden => Confirming;

    protected override bool ArtComplete(SwfStageView view) =>
        view.HasTemplate(WorkshopArt.EntryTemplate) && WorkshopArt.Required.All(view.HasNode);

    public override bool HintsInArt => base.HintsInArt && !Confirming;

    public override IReadOnlyList<MenuHint> Hints => !ArtActive || Confirming ? base.Hints : TradeMenuArt.Resolve(_view.Hints(), Words);

    public override IReadOnlyList<KeyBinding>? KeyOverrides => ArtActive ? WorkshopArt.KeyOverrides : null;

    public override bool HandleAction(MenuInputAction action)
    {
        if (!ArtActive)
            return base.HandleAction(action);
        var mapped = Confirming ? (action == MenuInputAction.Search ? MenuInputAction.Back : action) : _view.Translate(action);
        return mapped is { } resolved ? base.HandleAction(resolved) : true;
    }

    protected override SwfBindings Build()
    {
        var bindings = _view.Build(Words);
        if (_view.Cut > 0 && _controller.Rows.Selected is { } node && _warned.Add(node.Id))
            Godot.GD.PushWarning($"Workshop requirements for {node.Name} show {WorkshopArt.MaxRows} rows; {_view.Cut} more are not scrollable yet.");
        return bindings;
    }

    protected override bool PointerActive => false;

    protected override IEnumerable<SwfListTarget> Targets() => [];
}
