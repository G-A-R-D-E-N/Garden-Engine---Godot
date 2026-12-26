using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Bootstrap;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.PipBoy;

internal interface ISwfPipBoyHost
{
    void Apply(SwfStageView view, SwfBindings bindings);
}

internal readonly record struct PipBoyTabSyncState(
    PipBoyTab Tab,
    PipBoyTabView? TabView,
    IListMenuView? Listing,
    bool Usable,
    bool MenuModal);

internal readonly record struct PipBoyTabSyncLayout(
    Transform2D LayerGlobalInverse,
    Vector2 LayerSize,
    float HintGap);

internal sealed class SwfPipBoyPages
{
    private const ulong ConditionRetryCooldownMsec = 1000UL;
    private readonly Dictionary<PipBoyTab, SwfScroll> _scrolls = new();
    private Dictionary<string, Node2D>? _figures;
    private Node2D? _conditionFigure;
    private ConditionFigureState? _conditionShown;
    private ConditionFigureState? _conditionFailedState;
    private ulong _conditionRetryAfterMsec;
    private bool _mapArt;
    private Sprite2D? _terrain;
    private MapTerrainTexture? _terrainShown;
    private ComparisonThresholds? _compareThresholds;
    private bool _compareThresholdsLoaded;
    private PipBoyRadioOscilloscope? _oscilloscope;
    private PipBoyItemPreview3D? _itemPreview;

    public void PreparePage(string movie, SwfStageView view, Control layer)
    {
        PipBoyCrtOverlay.EnsureAttached(layer);
        if (movie == PipboyArt.StatsMovie)
        {
            var initial = new ConditionFigureState(PipboyArt.ConditionBodyFlags, false);
            var mounted = SwfConditionFigure.Mount(view, initial);
            _conditionFigure = mounted.Figure;
            _conditionShown = mounted.Complete ? initial : null;
            _figures = SwfSpecialFigures.Mount(view);
        }
        if (movie == PipboyPages.RadioMovie)
        {
            var osc = new PipBoyRadioOscilloscope();
            if (view.Mount(PipboyRadioWave.WaveNode, osc))
                _oscilloscope = osc;
            else
                osc.Free();
        }
        if (movie == PipboyInvArt.Movie && _itemPreview is null)
        {
            _itemPreview = new PipBoyItemPreview3D();
            layer.AddChild(_itemPreview);
        }
        if (movie == PipboyMapArt.Movie)
        {
            var clip = new Control { Name = "MapClip", ClipContents = true, MouseFilter = Control.MouseFilterEnum.Ignore };
            layer.AddChild(clip);
            layer.MoveChild(clip, 0);
            view.Reparent(clip);
            view.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        }
    }

    public PipboyPlan? PlanFor(PipBoyTab tab, PipBoyTabView? tabView, object? listing)
    {
        if (tabView is MapTab)
            return PipboyPages.Plan(tab, StatusSubTab.Status, DataPage.Quests);
        if (tabView is not ListTabView)
            return null;
        return tab switch
        {
            PipBoyTab.Stats when listing is StatusListView status => PipboyPages.Plan(tab, status.Status.SubTab, DataPage.Quests),
            PipBoyTab.Data => listing switch
            {
                QuestListView => PipboyPages.Plan(tab, StatusSubTab.Status, DataPage.Quests),
                NoteListView => PipboyPages.Plan(tab, StatusSubTab.Status, DataPage.Notes),
                StatisticsListView => PipboyPages.Plan(tab, StatusSubTab.Status, DataPage.Statistics),
                WorkshopListView => PipboyPages.Plan(tab, StatusSubTab.Status, DataPage.Workshops),
                _ => null,
            },
            PipBoyTab.Inventory => PipboyPages.Plan(tab, StatusSubTab.Status, DataPage.Quests, listing is InventoryListView { ComponentView: true }),
            PipBoyTab.Radio => PipboyPages.Plan(tab, StatusSubTab.Status, DataPage.Quests),
            _ => null,
        };
    }

    public SwfScroll Scroll(PipBoyTab tab)
    {
        if (!_scrolls.TryGetValue(tab, out var scroll))
            _scrolls[tab] = scroll = new SwfScroll();
        return scroll;
    }

    public void SyncTab(
        SwfStageView shell,
        SwfStageView? page,
        in PipBoyTabSyncState state,
        SwfTranslations words,
        in PipBoyTabSyncLayout layout,
        ISwfPipBoyHost host)
    {
        if (state.Usable && PageBindings(state.Tab, state.Listing, words) is { } bindings)
            host.Apply(page!, bindings);
        if (_oscilloscope is not null && GodotObject.IsInstanceValid(_oscilloscope))
            _oscilloscope.SetActive(state.Usable && state.Tab == PipBoyTab.Radio && state.Listing is RadioListView radioView && PipboyRadioWave.IsLive(radioView.Radio));
        var map = state.TabView as MapTab;
        if (map is not null && _mapArt != state.Usable)
            map.SetArt(_mapArt = state.Usable);
        if (state.Usable && map is not null)
            SyncMap(shell, page!, map, layout, host);
        if (state.Usable && state.Tab == PipBoyTab.Stats && state.Listing is StatusListView status)
            SyncConditionFigure(page!, status);
        SyncItemPreview(shell, state);
        ShowFigure(state.Tab, state.Listing);
    }

    public void ResetMapArt(IEnumerable<PipBoyTabView> views)
    {
        foreach (var map in views.OfType<MapTab>())
            map.SetArt(false);
        _itemPreview?.Reset();
    }

    private void SyncItemPreview(SwfStageView shell, in PipBoyTabSyncState state)
    {
        if (_itemPreview is null || !GodotObject.IsInstanceValid(_itemPreview))
            return;
        var itemId = state.Listing is InventoryListView inv ? inv.Selected?.Id : null;
        var modal = state.MenuModal || state.TabView is ListTabView { Modal: true };
        var show = PipBoyItemPreviewLogic.ShouldShow(state.Tab, state.Usable, itemId, modal);
        var stageRect = new Rect2(
            (float)PipBoyItemPreviewLogic.SlotX,
            (float)PipBoyItemPreviewLogic.SlotY,
            (float)PipBoyItemPreviewLogic.SlotWidth,
            (float)PipBoyItemPreviewLogic.SlotHeight);
        var viewRect = shell.StageToView * stageRect;
        viewRect.Position += shell.Position;
        _itemPreview.Sync(show, itemId, viewRect);
    }

    private void SyncMap(
        SwfStageView shell,
        SwfStageView page,
        MapTab tab,
        in PipBoyTabSyncLayout layout,
        ISwfPipBoyHost host)
    {
        var flow = tab.Flow;
        if (flow.Map is not { } model)
        {
            host.Apply(page, PipboyMapArt.Unavailable(flow.UnavailableText ?? string.Empty));
            return;
        }
        var clip = (Control)page.GetParent();
        var area = shell.StageToView * new Rect2((float)PipboyMapArt.MaskX, (float)PipboyMapArt.MaskY, (float)PipboyMapArt.MaskWidth, (float)PipboyMapArt.MaskHeight);
        var room = shell.TryNodeToView(PipboyShell.HintBar, out var bar) ? (float)Math.Max(0, area.End.Y - bar.Origin.Y + layout.HintGap) : 0f;
        tab.BottomRoom = room;
        var seen = new Rect2(shell.Position + area.Position, area.Size.X, area.Size.Y - room).Intersection(layout.LayerGlobalInverse * tab.MapRect);
        clip.Position = seen.Position;
        clip.Size = seen.Size;
        page.Position = -clip.Position;
        page.Size = layout.LayerSize;
        var canvas = new Transform2D(0f, tab.MapRect.Position);
        var toView = page.GetGlobalTransform().AffineInverse() * canvas;
        var toStage = page.StageToView.AffineInverse() * toView;
        host.Apply(page, PipboyMapArt.Page(model, flow.View, toStage.Origin.X, toStage.Origin.Y, toStage.X.X, flow.Waypoint is { } waypoint && waypoint.ContextId == flow.ContextId ? waypoint : null));
        if (tab.Terrain != _terrainShown)
        {
            _terrain?.QueueFree();
            _terrain = null;
            _terrainShown = tab.Terrain;
            if (_terrainShown is not null)
            {
                _terrain = MapTerrainArt.NewSprite(_terrainShown);
                page.Mount(PipboyMapArt.Terrain, _terrain);
            }
        }
        if (_terrain is not null && page.TryNodeToView(PipboyMapArt.Terrain, out var holder))
            MapTerrainArt.Place(_terrain, _terrainShown!, model, holder.AffineInverse() * toView);
    }

    private void SyncConditionFigure(SwfStageView page, StatusListView status)
    {
        var wanted = PipboyConditionClips.StateOf(status.Status.Condition);
        if (_conditionShown == wanted && _conditionFigure is not null && GodotObject.IsInstanceValid(_conditionFigure))
            return;
        var now = Time.GetTicksMsec();
        if (_conditionFailedState == wanted && now < _conditionRetryAfterMsec)
            return;
        var mounted = SwfConditionFigure.Mount(page, wanted);
        SwfConditionFigure.Unmount(_conditionFigure);
        _conditionFigure = mounted.Figure;
        if (mounted.Complete)
        {
            _conditionShown = wanted;
            _conditionFailedState = null;
            _conditionRetryAfterMsec = 0;
            return;
        }
        _conditionShown = null;
        _conditionFailedState = wanted;
        _conditionRetryAfterMsec = now + ConditionRetryCooldownMsec;
    }

    private void ShowFigure(PipBoyTab tab, IListMenuView? listing)
    {
        if (_figures is null)
            return;
        var wanted = tab == PipBoyTab.Stats && listing is StatusListView status ? PipboyArt.SpecialFigureFor(status.Status.SubTab, status.Status.CurrentKey) : null;
        foreach (var (name, figure) in _figures)
            figure.Visible = name == wanted;
    }

    private ComparisonThresholds? CompareThresholds()
    {
        if (_compareThresholdsLoaded)
            return _compareThresholds;
        if (PlayRecordAccess.TryReadActiveRecords(records => ComparisonThresholds.Read(new RadicleRecordReader(records)), out var read))
        {
            _compareThresholds = read;
            _compareThresholdsLoaded = true;
            if (read is null)
                GD.PushWarning("[UI] Pip-Boy item compare ratios are missing; rating by sign only.");
            return read;
        }
        return ComparisonThresholds.Read(null);
    }

    private SwfBindings? PageBindings(PipBoyTab tab, object? listing, SwfTranslations words) => listing switch
    {
        StatusListView status => PipboyDataArt.Stats(status, Scroll(tab)),
        InventoryListView inventory => PipboyInvArt.Page(inventory, Scroll(tab), words, CompareThresholds()),
        QuestListView quests => PipboyDataArt.Quests(quests, Scroll(tab)),
        NoteListView notes => PipboyDataArt.Notes(notes, Scroll(tab)),
        StatisticsListView statistics => PipboyDataArt.Statistics(statistics, Scroll(tab)),
        WorkshopListView workshops => PipboyDataArt.Workshops(workshops, Scroll(tab), words),
        RadioListView radio => PipboyDataArt.Radio(radio, Scroll(tab)),
        _ => null,
    };
}
