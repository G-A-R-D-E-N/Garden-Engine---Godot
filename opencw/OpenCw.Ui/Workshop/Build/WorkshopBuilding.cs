namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;

public sealed class WorkshopBuildController : ListDetailController<WorkshopNode>, IWorkshopBuildActionHost
{
    public const double AutoExitSeconds = WorkshopBuildText.AutoExitSeconds;
    public const double NearlyFull = WorkshopBuildText.NearlyFull;
    public const int MaxStat = WorkshopBuildText.MaxStat;
    public const string EmptyText = WorkshopBuildText.EmptyText;
    public const string PoolText = WorkshopBuildText.PoolText;
    public const string LimitText = WorkshopBuildText.LimitText;
    public const string ScrapFailedText = WorkshopBuildText.ScrapFailedText;
    public const string PlaceFailedText = WorkshopBuildText.PlaceFailedText;

    private readonly Dictionary<MenuInputAction, Func<MenuInputAction, bool>> _handleBrowse;
    private readonly IWorkshopCatalog _catalog;
    private readonly IWorkshopWorld _world;
    private readonly ISettlementProvider? _settlers;
    private readonly WorkshopBuildActions _actions;
    private readonly WorkshopBuildMonitor _monitor;
    private readonly List<WorkshopNode> _path = new();
    private readonly HashSet<string> _tracked = new(StringComparer.Ordinal);
    private WorkshopBuildPanelKind _panel;
    private string _panelTargetId = string.Empty;
    private string? _ghostItemId;

    public WorkshopBuildController(IWorkshopCatalog catalog, IWorkshopWorld world, ISettlementProvider? settlers = null,
                                   string? lastNodeId = null)
        : base(new PlainListModel<WorkshopNode>(node => node.Id, node => WorkshopBuildText.TextOf(catalog, node)))
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(world);
        _catalog = catalog;
        _world = world;
        _settlers = settlers;
        _actions = new WorkshopBuildActions(this);
        _monitor = new WorkshopBuildMonitor(world);
        _handleBrowse = new()
        {
            [MenuInputAction.Up] = HandleBrowseNavigation,
            [MenuInputAction.Down] = HandleBrowseNavigation,
            [MenuInputAction.PageUp] = HandleBrowseNavigation,
            [MenuInputAction.PageDown] = HandleBrowseNavigation,
            [MenuInputAction.Accept] = action => Rows.Handle(action),
            [MenuInputAction.Right] = HandleBrowseRight,
            [MenuInputAction.Left] = HandleBrowseLeft,
            [MenuInputAction.Back] = HandleBrowseBack,
        };
        Rows.Accepted += OnRowAccepted;
        if (lastNodeId is not null && !WorkshopBuildText.FindPath(catalog.Roots, lastNodeId, _path)) _path.Clear();
        Rebuild(lastNodeId);
    }

    public event Action<WorkshopIntent>? IntentRaised;
    public event Action<DestinationPickerController>? PickerRequested;

    public string? LastNodeId => Rows.Selected?.Id;
    public IReadOnlyList<WorkshopNode> Path => _path;
    public bool IsConfirming => _panel != WorkshopBuildPanelKind.None;
    public override string Title => "Build";
    public override string Header => Breadcrumb;
    public string Breadcrumb => _path.Count == 0 ? "Build" : "Build > " + string.Join(" > ", _path.Select(node => node.Name));
    public override string Message => _monitor.CountdownMessage ?? base.Message;

    public static string StatusWord(WorkshopItemStatus status) => WorkshopBuildText.StatusWord(status);

    public static string PlacementText(PlacementStatus status) => WorkshopBuildText.PlacementText(status);

    public override IReadOnlyList<MenuHint> Hints =>
        WorkshopBuildHints.Build(_panel, _world, _catalog, Rows.Selected, _tracked, BackLabel);

    public override IReadOnlyList<MenuTextLine> DetailLines
    {
        get
        {
            var lines = new List<MenuTextLine>();
            var target = _world.Target;
            if (_panel != WorkshopBuildPanelKind.None) WorkshopBuildDetails.AddPanel(lines, _panel, target, _catalog);
            else if (_world.Aim == WorkshopAim.TargetObject && target is not null) WorkshopBuildDetails.AddTarget(lines, target);
            else if (_world.Aim == WorkshopAim.TargetSettler && _world.Settler is { } settler) WorkshopBuildDetails.AddSettler(lines, settler);
            else if (Rows.RowCount == 0) lines.Add(new MenuTextLine(EmptyText, LineTone.Muted));
            else if (Rows.Selected is { } node) WorkshopBuildDetails.AddNode(lines, node, _catalog);
            if (_world.Aim is WorkshopAim.Ghost or WorkshopAim.Holding or WorkshopAim.WireHeld
                && _world.Placement != PlacementStatus.Valid)
                lines.Add(new MenuTextLine(PlacementText(_world.Placement), LineTone.Bad));
            WorkshopBuildDetails.AddStrip(lines, _world);
            return lines;
        }
    }

    public override bool Handle(MenuInputAction action)
    {
        if (IsFinished) return false;
        if (_panel != WorkshopBuildPanelKind.None) return _actions.HandlePanel(action, ref _panel, _panelTargetId);
        if (action == MenuInputAction.Sort)
        {
            Exit();
            return true;
        }
        return _actions.HandleAim(_world.Aim, action)
            || (_handleBrowse.TryGetValue(action, out var handler) && handler(action));
    }

    public override void Tick(double deltaSeconds)
    {
        base.Tick(deltaSeconds);
        if (IsFinished) return;
        var changed = _monitor.SyncWorld(ref _panel, _panelTargetId, ClearGhost, Say, Sound);
        changed |= _monitor.TickCountdown(deltaSeconds, Say, Exit);
        if (changed && !IsFinished) Raise();
    }

    public void Refresh() => Rebuild(Rows.Selected?.Id);

    public void Exit()
    {
        if (IsFinished) return;
        if (_world.Aim is WorkshopAim.Holding or WorkshopAim.WireHeld) Intent(new CancelRequested());
        ClearGhost();
        _panel = WorkshopBuildPanelKind.None;
        Sound("build.exit");
        Finish(false);
    }

    internal static bool Valid(WorkshopNode? node) => WorkshopBuildText.Valid(node);

    IWorkshopWorld IWorkshopBuildActionHost.World => _world;
    ISettlementProvider? IWorkshopBuildActionHost.Settlers => _settlers;
    bool IWorkshopBuildActionHost.IsFinished => IsFinished;
    void IWorkshopBuildActionHost.Intent(WorkshopIntent intent) => Intent(intent);
    void IWorkshopBuildActionHost.Say(string text) => Say(text);
    void IWorkshopBuildActionHost.Sound(string name) => Sound(name);
    void IWorkshopBuildActionHost.NotifyChanged() => Raise();
    bool IWorkshopBuildActionHost.OpenPanel(WorkshopBuildPanelKind kind, WorkshopTarget target) => OpenPanel(kind, target);
    void IWorkshopBuildActionHost.RequestPicker(DestinationPickerController picker) => PickerRequested?.Invoke(picker);
    void IWorkshopBuildActionHost.ClearGhost() => ClearGhost();
    void IWorkshopBuildActionHost.GoUp() => GoUp();
    bool IWorkshopBuildActionHost.TrackSelected() => TrackSelected();

    private string BackLabel => _path.Count > 0 ? "Up" : "Exit";

    private void Rebuild(string? selectKey = null)
    {
        var level = _path.Count == 0 ? _catalog.Roots : _path[^1].Children;
        Rows.ShowRows(level.Where(WorkshopBuildText.Valid).ToList(), selectKey);
        Rows.Summary = Breadcrumb;
    }

    private void Intent(WorkshopIntent intent) => IntentRaised?.Invoke(intent);

    private bool Blocked(string text)
    {
        Say(text);
        Sound("menu.blocked");
        return true;
    }

    private bool HandleBrowseNavigation(MenuInputAction action)
    {
        Rows.Handle(action);
        OnCursorMoved();
        return true;
    }

    private bool HandleBrowseRight(MenuInputAction action)
    {
        if (Rows.Selected is { } node) OpenNode(node);
        return true;
    }

    private bool HandleBrowseLeft(MenuInputAction action)
    {
        GoUp();
        return true;
    }

    private bool HandleBrowseBack(MenuInputAction action)
    {
        if (_path.Count > 0) GoUp();
        else Exit();
        return true;
    }

    private bool OpenPanel(WorkshopBuildPanelKind kind, WorkshopTarget target)
    {
        _panel = kind;
        _panelTargetId = target.Id;
        Raise();
        return true;
    }

    private bool TrackSelected()
    {
        if (Rows.Selected?.Item is not { } item) return false;
        if (!WorkshopBuildText.IsShort(_catalog, item)) return Blocked("Nothing is short.");
        var on = _tracked.Add(item.Id);
        if (!on) _tracked.Remove(item.Id);
        Intent(new TrackRequested(item.Id, on));
        Say(on ? "Tracking materials." : "Stopped tracking.");
        return true;
    }

    private void OnRowAccepted(WorkshopNode node)
    {
        if (IsFinished || _panel != WorkshopBuildPanelKind.None) return;
        OpenNode(node);
    }

    private void OpenNode(WorkshopNode node)
    {
        if (node.Item is null)
        {
            ClearGhost();
            _path.Add(node);
            Rebuild();
            Sound("menu.forward");
            return;
        }
        var status = _catalog.StatusOf(node.Id);
        if (status != WorkshopItemStatus.Available)
        {
            Blocked(WorkshopBuildText.StatusSentence(status));
            return;
        }
        if (_ghostItemId == node.Id) return;
        _ghostItemId = node.Id;
        Intent(new GhostRequested(node.Id));
        Sound("menu.forward");
    }

    private void GoUp()
    {
        if (_path.Count == 0) return;
        ClearGhost();
        var left = _path[^1];
        _path.RemoveAt(_path.Count - 1);
        Rebuild(left.Id);
        Sound("menu.back");
    }

    private void OnCursorMoved()
    {
        if (_ghostItemId is null) return;
        if (Rows.Selected is { Item: not null } node && _catalog.StatusOf(node.Id) == WorkshopItemStatus.Available)
        {
            if (_ghostItemId == node.Id) return;
            _ghostItemId = node.Id;
            Intent(new GhostRequested(node.Id));
            return;
        }
        ClearGhost();
    }

    private void ClearGhost()
    {
        if (_ghostItemId is null) return;
        _ghostItemId = null;
        Intent(new GhostCleared());
    }
}
}
