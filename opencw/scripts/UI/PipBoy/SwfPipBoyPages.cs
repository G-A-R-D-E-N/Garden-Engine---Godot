using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.PipBoy;

internal interface ISwfPipBoyHost
{
    void Apply(SwfStageView view, SwfBindings bindings);
}

internal sealed class SwfPipBoyPages
{
    private readonly Dictionary<PipBoyTab, SwfScroll> _scrolls = new();
    private Dictionary<string, Node2D>? _figures;
    private bool _mapArt;
    private Sprite2D? _terrain;
    private MapTerrainTexture? _terrainShown;

    public void PreparePage(string movie, SwfStageView view, Control layer)
    {
        if (movie == PipboyArt.StatsMovie)
        {
            SwfConditionFigure.Mount(view);
            _figures = SwfSpecialFigures.Mount(view);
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
            PipBoyTab.Inventory or PipBoyTab.Radio => PipboyPages.Plan(tab, StatusSubTab.Status, DataPage.Quests),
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
        PipBoyTab tab,
        PipBoyTabView? tabView,
        IListMenuView? listing,
        bool usable,
        SwfTranslations words,
        Transform2D layerGlobalInverse,
        Vector2 layerSize,
        float hintGap,
        ISwfPipBoyHost host)
    {
        if (usable && PageBindings(tab, listing, words) is { } bindings)
            host.Apply(page!, bindings);
        var map = tabView as MapTab;
        if (map is not null && _mapArt != usable)
            map.SetArt(_mapArt = usable);
        if (usable && map is not null)
            SyncMap(shell, page!, map, layerGlobalInverse, layerSize, hintGap, host);
        ShowFigure(tab, listing);
    }

    public void ResetMapArt(IEnumerable<PipBoyTabView> views)
    {
        foreach (var map in views.OfType<MapTab>())
            map.SetArt(false);
    }

    private void SyncMap(
        SwfStageView shell,
        SwfStageView page,
        MapTab tab,
        Transform2D layerGlobalInverse,
        Vector2 layerSize,
        float hintGap,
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
        var room = shell.TryNodeToView(PipboyShell.HintBar, out var bar) ? (float)Math.Max(0, area.End.Y - bar.Origin.Y + hintGap) : 0f;
        tab.BottomRoom = room;
        var seen = new Rect2(shell.Position + area.Position, area.Size.X, area.Size.Y - room).Intersection(layerGlobalInverse * tab.MapRect);
        clip.Position = seen.Position;
        clip.Size = seen.Size;
        page.Position = -clip.Position;
        page.Size = layerSize;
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

    private void ShowFigure(PipBoyTab tab, IListMenuView? listing)
    {
        if (_figures is null)
            return;
        var wanted = tab == PipBoyTab.Stats && listing is StatusListView status ? PipboyArt.SpecialFigureFor(status.Status.SubTab, status.Status.CurrentKey) : null;
        foreach (var (name, figure) in _figures)
            figure.Visible = name == wanted;
    }

    private SwfBindings? PageBindings(PipBoyTab tab, object? listing, SwfTranslations words) => listing switch
    {
        StatusListView status => PipboyDataArt.Stats(status, Scroll(tab)),
        InventoryListView inventory => PipboyInvArt.Page(inventory, Scroll(tab), words),
        QuestListView quests => PipboyDataArt.Quests(quests, Scroll(tab)),
        NoteListView notes => PipboyDataArt.Notes(notes, Scroll(tab)),
        StatisticsListView statistics => PipboyDataArt.Statistics(statistics, Scroll(tab)),
        WorkshopListView workshops => PipboyDataArt.Workshops(workshops, Scroll(tab)),
        RadioListView radio => PipboyDataArt.Radio(radio, Scroll(tab)),
        _ => null,
    };
}
