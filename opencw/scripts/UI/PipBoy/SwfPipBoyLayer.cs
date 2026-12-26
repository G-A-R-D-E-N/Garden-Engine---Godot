using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.PipBoy;

public sealed partial class SwfPipBoyLayer : Control, ISwfPipBoyHost
{
    private const float HintGap = 6f;
    private readonly PipBoyMenu _menu;
    private readonly Dictionary<string, SwfStageView?> _pages = new();
    private readonly Dictionary<SwfStageView, ulong> _signatures = new();
    private readonly Dictionary<PipBoyTab, (bool Shell, bool List, bool Detail)> _art = new();
    private readonly List<Button> _spots = new();
    private readonly List<Action?> _spotActions = new();
    private readonly SwfPipBoyPages _pagesHost = new();
    private Control? _marks;
    private readonly Color _ink;
    private enum RowMarkKind { None, Square, Heart }
    private List<(Vector2 Centre, float Radius, RowMarkKind Kind)> _marksList = new();
    private List<(Vector2 Centre, float Radius, RowMarkKind Kind)> _marksNext = new();
    private readonly List<(Rect2, Action)> _wanted = new();
    private readonly ChangeGate<HotspotLayout> _layoutGate = new();

    private readonly record struct ListGeometry(IListMenuView? Listing, SwfStageView? Page, string? Anchor, int First, int RowCount, Rect2 Rect);

    private readonly record struct ShellGeometry(SwfStageView? Shell, Vector2 ShellPosition, Vector2 Size, int TabIndex, int TabCount, int HeaderCount);

    private readonly record struct HotspotLayout(PipBoyTab Tab, ListGeometry List, ShellGeometry Shell);

    private readonly record struct StarGrid(Rect2 Rect, int First, int Count, Vector2 PagePosition)
    {
        public Rect2 Cell(int slot)
        {
            var (x, y, w, h) = PipboyPages.StarRect(Rect.Position.X, Rect.Position.Y, Rect.Size.Y, SwfBindings.ListRows, slot);
            return new Rect2((float)x + PagePosition.X, (float)y + PagePosition.Y, (float)w, (float)h);
        }
    }
    private SwfStageView? _shell;
    private SwfStageView? _hitPage;
    private IListMenuView? _hitList;
    private string? _hitAnchor;
    private SwfScroll? _hitScroll;
    private SwfTranslations? _words;
    private bool _dropped;

    public bool Live => !_dropped;

    internal Vector2? StageSize
    {
        get
        {
            if (_dropped || _shell is not { } shell || !IsInstanceValid(shell) || shell.CornerFit)
                return null;
            var fit = shell.StageToView;
            var scale = fit.Scale.X;
            return scale > 0 ? (shell.Size - fit.Origin * 2f) / scale : null;
        }
    }

    private SwfPipBoyLayer(PipBoyMenu menu)
    {
        _menu = menu;
        var tint = PipboyPrefs.Load();
        _ink = new Color((float)tint.R, (float)tint.G, (float)tint.B);
        Name = "VanillaArt";
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public static void Attach(PipBoyMenu menu)
    {
        if (TryAttach(menu) is { } layer)
            menu.UseArt(layer.Pointer, () => layer.Live, () => layer.StageSize);
    }

    private static SwfPipBoyLayer? TryAttach(PipBoyMenu menu)
    {
        SwfPipBoyLayer? layer = null;
        try
        {
            layer = new SwfPipBoyLayer(menu);
            menu.AddChild(layer);
            menu.MoveChild(layer, 0);
            layer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            layer._shell = layer.AddView(PipboyArt.ShellMovie);
            if (layer._shell is null || !PipboyShell.Required.All(layer._shell.HasNode))
            {
                layer.ReleasePipBoy();
                return null;
            }
            menu.SetArtChrome(true);
            layer._shell!.RegisterGfx("PipboyMenu", PipboyArt.ShellMovie);
            layer._marks = new Control { Name = "Marks", MouseFilter = MouseFilterEnum.Ignore, ZIndex = 1 };
            layer.AddChild(layer._marks);
            layer._marks.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            layer._marks.Draw += layer.DrawMarks;
            layer.Sync();
            return layer;
        }
        catch (Exception error)
        {
            GD.PushWarning($"[UI] Pip-Boy art unavailable, using the drawn menu: {error.Message}");
            layer?.ReleasePipBoy();
            return null;
        }
    }

    public override void _Process(double delta)
    {
        if (_dropped)
            return;
        try
        {
            Sync();
        }
        catch (Exception error)
        {
            GD.PushWarning($"[UI] Pip-Boy art failed, using the drawn menu: {error.Message}");
            ReleasePipBoy();
        }
    }

    private void Spots(List<(Rect2 Rect, Action Press)> wanted)
    {
        while (_spots.Count < wanted.Count)
        {
            var index = _spots.Count;
            var button = new Button { Name = "Hotspot" + index, Flat = true, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
            foreach (var name in new[] { "normal", "hover", "pressed", "focus", "disabled" })
                button.AddThemeStyleboxOverride(name, new StyleBoxEmpty());
            button.Pressed += () =>
            {
                if (!Blocked)
                    _spotActions[index]?.Invoke();
            };
            AddChild(button);
            _spots.Add(button);
            _spotActions.Add(null);
        }
        for (var i = 0; i < _spots.Count; i++)
        {
            var on = i < wanted.Count;
            _spots[i].Visible = on;
            _spotActions[i] = on ? wanted[i].Press : null;
            if (!on)
                continue;
            _spots[i].Position = wanted[i].Rect.Position;
            _spots[i].Size = wanted[i].Rect.Size;
        }
    }

    private bool Blocked => _menu.Views.GetValueOrDefault(_menu.Model.Tab) is { Modal: true };

    public bool Pointer(InputEvent input)
    {
        if (_dropped || Blocked || _hitList is not { } list || _hitPage is not { } page || _hitAnchor is not { } anchor)
            return false;
        var first = _hitScroll?.First(anchor) ?? 0;
        switch (input)
        {
            case InputEventMouseMotion motion when PickRow(list, page, anchor, first, motion.Position) is var hover and >= 0:
                if (hover != list.SelectedIndex)
                    list.Select(hover);
                return false;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel
                when list is InventoryListView { ComponentView: true } junk
                    && OverList(page, PipboyComponentArt.ComponentOwnersPath, junk.SelectedComponentOwners.Count, wheel.Position):
                _hitScroll?.Wheel(PipboyComponentArt.OwnersScrollKey(junk), junk.SelectedComponentOwners.Count, wheel.ButtonIndex == MouseButton.WheelUp ? -1 : 1);
                return true;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel when OverList(page, anchor, list.RowCount, wheel.Position):
                Wheel(list, anchor, wheel.ButtonIndex == MouseButton.WheelUp ? -1 : 1);
                return true;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click when PickRow(list, page, anchor, first, click.Position) is var row and >= 0:
                list.Activate(row);
                return true;
            default:
                return false;
        }
    }

    private bool OverList(SwfStageView page, string anchor, int count, Vector2 point)
    {
        var rect = page.ListRect(anchor, SwfBindings.ListRows);
        if (!PipboyPages.CanScroll(count, SwfBindings.ListRows))
            return false;
        var (x, y, width, _) = PipboyPages.StarRect(rect.Position.X, rect.Position.Y, rect.Size.Y, SwfBindings.ListRows, 0);
        return rect.Size.Y > 0 && new Rect2((float)x, (float)y, rect.Size.X + (float)width, rect.Size.Y).HasPoint(point - page.Position);
    }

    private void Wheel(IListMenuView list, string anchor, int notches)
    {
        if (_hitScroll is not { } scroll)
            return;
        var first = scroll.Wheel(anchor, list.RowCount, notches);
        var keep = PipboyPages.ClampSelection(list.SelectedIndex, first, list.RowCount, SwfBindings.ListRows);
        if (keep != list.SelectedIndex)
            list.Select(keep);
    }

    private static int PickRow(IListMenuView list, SwfStageView page, string anchor, int first, Vector2 point)
    {
        var rect = page.ListRect(anchor, SwfBindings.ListRows);
        if (!rect.HasPoint(point - page.Position))
            return -1;
        return PipboyPages.HitRow(first, list.RowCount, rect.Position.Y, rect.Size.Y, point.Y - page.Position.Y, SwfBindings.ListRows);
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        if (!_dropped)
            RegisterBridges();
    }

    public override void _ExitTree()
    {
        UnregisterBridges();
        base._ExitTree();
    }

    private void RegisterBridges()
    {
        if (_shell is { } shell && IsInstanceValid(shell))
        {
            shell.RegisterGfx(SwfGfxRegistry.BaseName(PipboyArt.ShellMovie), PipboyArt.ShellMovie);
            shell.RegisterGfx("PipboyMenu", PipboyArt.ShellMovie);
        }
        foreach (var (movie, page) in _pages)
        {
            if (page is not null && IsInstanceValid(page))
                page.RegisterGfx(SwfGfxRegistry.BaseName(movie), movie);
        }
    }

    private void UnregisterBridges()
    {
        SwfGfxLive.Unregister(_shell?.GfxBridge);
        foreach (var page in _pages.Values)
            SwfGfxLive.Unregister(page?.GfxBridge);
    }

    private void ReleasePipBoy()
    {
        _dropped = true;
        _shell?.ClearGfxRegistrations();
        foreach (var page in _pages.Values)
            page?.ClearGfxRegistrations();
        UnregisterBridges();
        _menu.SetArtChrome(false);
        foreach (var tab in _menu.Views.Values.OfType<ListTabView>())
            tab.SetArt(false, false, false);
        _pagesHost.ResetMapArt(_menu.Views.Values);
        QueueFree();
    }

    private SwfStageView? AddView(string movie)
    {
        var scene = SwfSceneConverter.LoadOrConvert(movie, SwfMovieSource.Stamp(), () => SwfMovieSource.OpenStage(movie));
        if (scene is null)
            return null;
        var view = new SwfStageView { Name = System.IO.Path.GetFileNameWithoutExtension(movie) };
        try
        {
            AddChild(view);
            view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            view.LoadScene(scene);
            view.RegisterGfx(SwfGfxRegistry.BaseName(movie), movie);
            view.SetTint(PipboyPrefs.Load());
            return view;
        }
        catch
        {
            view.ClearGfxRegistrations();
            SwfGfxLive.Unregister(view.GfxBridge);
            view.QueueFree();
            throw;
        }
    }

    private SwfStageView? Page(string movie)
    {
        if (_pages.TryGetValue(movie, out var cached))
            return cached;
        SwfStageView? view = null;
        try
        {
            view = AddView(movie);
            if (view is not null)
                _pagesHost.PreparePage(movie, view, this);
        }
        catch (Exception error)
        {
            GD.PushWarning($"[UI] Pip-Boy page art unavailable ({movie}): {error.Message}");
            view?.QueueFree();
            view = null;
        }
        _pages[movie] = view;
        return view;
    }

    private void Sync()
    {
        var shell = _shell!;
        var tab = _menu.Model.Tab;
        var tabView = _menu.Views.GetValueOrDefault(tab);
        var view = tabView as ListTabView;
        var listing = view?.Listing;
        var plan = _pagesHost.PlanFor(tab, tabView, listing);
        var page = plan is null ? null : Page(plan.Movie);
        var usable = page is not null && PipboyPages.Usable(plan, page.HasNode);
        foreach (var other in _pages.Values)
            if (other is not null)
                other.Visible = usable && other == page;
        var wanted = (true, usable && plan!.ArtList, usable && plan!.ArtDetail);
        if (view is not null && (!_art.TryGetValue(tab, out var last) || last != wanted))
        {
            _art[tab] = wanted;
            view.SetArt(wanted.Item1, wanted.Item2, wanted.Item3);
        }
        var words = _words ??= SwfMovieSource.Translations();
        Apply(shell, PipboyShell.Bind(tab, PipBoyTabPlan.Header(_menu.Views.Keys), listing, _menu.Status, shell.Metrics, PipboyHints.Real(tab, _menu.Hints, words), _menu.UsingController));
        var syncState = new PipBoyTabSyncState(tab, tabView, listing, usable, _menu.IsSearching || _menu.IsCovered);
        var syncLayout = new PipBoyTabSyncLayout(GetGlobalTransform().AffineInverse(), Size, HintGap);
        _pagesHost.SyncTab(shell, page, syncState, words, syncLayout, this);
        var (cx, cy, cw, ch) = PipboyPages.Content(usable ? plan : null);
        var rect = shell.StageToView * new Rect2((float)cx, (float)cy, (float)cw, (float)ch);
        _menu.Content.Position = shell.Position + rect.Position;
        _menu.Content.Size = rect.Size;
        _hitPage = usable && plan!.ArtList ? page : null;
        _hitAnchor = plan?.ListAnchor;
        _hitScroll = _pagesHost.Scroll(tab);
        _hitList = listing;
        Hotspots(shell, tab, listing);
    }

    private void Hotspots(SwfStageView shell, PipBoyTab current, IListMenuView? listing)
    {
        var rect = _hitPage is { } hitPage && _hitAnchor is { } hitAnchor ? hitPage.ListRect(hitAnchor, SwfBindings.ListRows) : default;
        var layout = new HotspotLayout(current,
            new ListGeometry(listing, _hitPage, _hitAnchor, _hitAnchor is { } scrollAnchor ? _hitScroll?.First(scrollAnchor) ?? 0 : 0, listing?.RowCount ?? 0, rect),
            new ShellGeometry(shell, shell.Position, Size, listing?.TabIndex ?? 0, listing?.Tabs.Count ?? 0, _menu.Views.Count));
        if (_layoutGate.Changed(layout))
            RebuildHotspots(shell, listing);
        RefreshMarks(listing);
    }

    private void RebuildHotspots(SwfStageView shell, IListMenuView? listing)
    {
        var wanted = _wanted;
        wanted.Clear();
        foreach (var page in PipBoyTabPlan.Header(_menu.Views.Keys))
        {
            var target = page;
            wanted.Add((shell.TextRect(PipboyShell.PagePath(page)), () => _menu.PickTab(target)));
        }
        if (listing is { Tabs.Count: > 1 })
            foreach (var (slot, offset) in PipboyShell.Slots)
            {
                var index = listing.TabIndex + offset;
                if (offset != 0 && index >= 0 && index < listing.Tabs.Count)
                    wanted.Add((shell.TextRect(PipboyShell.SlotPath(slot)), () => listing.SelectTab(index)));
            }
        AddFavouriteSpots(wanted, listing);
        Spots(wanted);
    }

    private void AddFavouriteSpots(List<(Rect2, Action)> wanted, IListMenuView? listing)
    {
        if (listing is not IFavouriteListView || !TryMarkGrid(listing, out var grid))
            return;
        for (var slot = 0; slot < grid.Count; slot++)
        {
            var index = grid.First + slot;
            wanted.Add((grid.Cell(slot), () => listing.ToggleFavouriteAt(index)));
        }
    }

    private bool TryMarkGrid(IListMenuView? listing, out StarGrid grid)
    {
        grid = default;
        if (listing is null || _hitPage is not { } page || _hitAnchor is not { } anchor)
            return false;
        var rect = page.ListRect(anchor, SwfBindings.ListRows);
        var first = _hitScroll?.First(anchor) ?? 0;
        var count = rect.Size.Y > 0 ? Math.Clamp(listing.RowCount - first, 0, SwfBindings.ListRows) : 0;
        grid = new StarGrid(rect, first, count, page.Position);
        return true;
    }

    private void RefreshMarks(IListMenuView? listing)
    {
        var marks = _marksNext;
        marks.Clear();
        if (TryMarkGrid(listing, out var grid))
        {
            for (var slot = 0; slot < grid.Count; slot++)
                AddRowMarks(marks, listing!, grid.First + slot, grid.Cell(slot));
        }
        if (ListContent.SameItems(marks, _marksList))
            return;
        (_marksList, _marksNext) = (_marksNext, _marksList);
        _marks?.QueueRedraw();
    }

    private static void AddRowMarks(List<(Vector2 Centre, float Radius, RowMarkKind Kind)> marks, IListMenuView listing, int index, Rect2 cell)
    {
        var radius = (float)Math.Min(7.0, cell.Size.Y * 0.28);
        var centre = cell.GetCenter();
        if (listing is InventoryListView inv)
        {
            var items = inv.Inventory.View.Visible;
            var equipped = index < items.Count && items[index].Equipped;
            var favourite = listing.RowIsFavourite(index);
            if (equipped && favourite)
            {
                marks.Add((centre + new Vector2(-radius * 0.65f, 0f), radius * 0.72f, RowMarkKind.Square));
                marks.Add((centre + new Vector2(radius * 0.65f, 0f), radius * 0.78f, RowMarkKind.Heart));
            }
            else if (equipped)
                marks.Add((centre, radius * 0.78f, RowMarkKind.Square));
            else if (favourite)
                marks.Add((centre, radius * 0.85f, RowMarkKind.Heart));
        }
        else if (listing is QuestListView && listing.RowIsFavourite(index))
            marks.Add((centre, radius * 0.78f, RowMarkKind.Square));
        else if (listing is RadioListView radio)
        {
            var stations = radio.Radio.View.Visible;
            if (index < stations.Count && (radio.Radio.IsTapeRow(stations[index]) || stations[index].Id == radio.Radio.PlayingId))
                marks.Add((centre, radius * 0.78f, RowMarkKind.Square));
        }
    }

    private void DrawMarks()
    {
        foreach (var (centre, radius, kind) in _marksList)
        {
            if (kind == RowMarkKind.Square)
            {
                var side = radius * 1.35f;
                _marks!.DrawRect(new Rect2(centre.X - side * 0.5f, centre.Y - side * 0.5f, side, side), _ink);
            }
            else if (kind == RowMarkKind.Heart)
            {
                DrawHeart(centre, radius);
            }
        }
    }

    private void DrawHeart(Vector2 centre, float size)
    {
        const int segments = 16;
        var points = new Vector2[segments];
        var scale = size / 16f;
        for (var i = 0; i < segments; i++)
        {
            var t = i * Mathf.Tau / segments;
            var sin = Mathf.Sin(t);
            var hx = 16f * sin * sin * sin;
            var hy = -(13f * Mathf.Cos(t) - 5f * Mathf.Cos(2f * t) - 2f * Mathf.Cos(3f * t) - Mathf.Cos(4f * t));
            points[i] = centre + new Vector2(hx * scale, hy * scale);
        }
        _marks!.DrawColoredPolygon(points, _ink);
    }

    public void Apply(SwfStageView view, SwfBindings bindings)
    {
        var signature = bindings.ContentFingerprint(view.Size.X, view.Size.Y);
        if (_signatures.TryGetValue(view, out var last) && last == signature)
            return;
        _signatures[view] = signature;
        view.Apply(bindings);
    }
}
