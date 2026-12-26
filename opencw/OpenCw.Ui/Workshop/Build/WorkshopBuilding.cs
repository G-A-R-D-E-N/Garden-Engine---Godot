namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;

public enum WorkshopBuildFilter
{
    All,
    Buildable,
    Favorites,
    Recent,
    Power,
    Defense,
    Resources,
}

public static class WorkshopMenuMemory
{
    public const int MaxRecent = 24;

    private static readonly HashSet<string> _favorites = new(StringComparer.Ordinal);
    private static readonly List<string> _recent = [];

    public static IReadOnlySet<string> Favorites => _favorites;

    public static IReadOnlyList<string> Recent => _recent;

    public static bool ToggleFavorite(string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return false;
        if (!_favorites.Add(itemId))
        {
            _favorites.Remove(itemId);
            return false;
        }
        return true;
    }

    public static void RecordBuilt(string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return;
        _recent.RemoveAll(id => string.Equals(id, itemId, StringComparison.Ordinal));
        _recent.Insert(0, itemId);
        if (_recent.Count > MaxRecent) _recent.RemoveRange(MaxRecent, _recent.Count - MaxRecent);
    }

    public static void Clear()
    {
        _favorites.Clear();
        _recent.Clear();
    }
}

public sealed class WorkshopBuildController : ListDetailController<WorkshopNode>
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
    private readonly Dictionary<string, HashSet<string>> _trackedMaterials = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _taggedMaterialRefs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _favorites;
    private readonly List<string> _recent;
    private readonly List<(WorkshopNode Node, string CategoryPath)> _allLeaves;
    private string _searchQuery = string.Empty;
    private WorkshopBuildFilter _filter = WorkshopBuildFilter.All;
    private WorkshopBuildPanelKind _panel;
    private string _panelTargetId = string.Empty;
    private string? _ghostItemId;

    public WorkshopBuildController(IWorkshopCatalog catalog, IWorkshopWorld world, ISettlementProvider? settlers = null,
                                   string? lastNodeId = null, IEnumerable<string>? favorites = null, IEnumerable<string>? recent = null)
        : base(new PlainListModel<WorkshopNode>(node => node.Id, node => WorkshopBuildText.TextOf(catalog, node)))
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(world);
        _catalog = catalog;
        _world = world;
        _settlers = settlers;
        _favorites = favorites is not null ? new HashSet<string>(favorites, StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
        _recent = recent is not null ? [.. recent] : [];
        _allLeaves = CollectLeaves(catalog.Roots, string.Empty);
        _actions = new WorkshopBuildActions(new WorkshopBuildActionCallbacks(
            _world,
            _settlers,
            () => IsFinished,
            Intent,
            Say,
            Sound,
            Raise,
            OpenPanel,
            picker => PickerRequested?.Invoke(picker),
            ClearGhost,
            GoUp,
            TrackSelected));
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
    public string SearchQuery => _searchQuery;
    public WorkshopBuildFilter Filter => _filter;
    public bool IsFlatBrowse => _searchQuery.Length > 0 || _filter != WorkshopBuildFilter.All;
    public IReadOnlySet<string> Favorites => _favorites;
    public IReadOnlyList<string> Recent => _recent;
    public bool IsConfirming => _panel != WorkshopBuildPanelKind.None;
    public bool IsTagged(string materialId) => _taggedMaterialRefs.ContainsKey(materialId) || _catalog.IsTagged(materialId);
    public override string Title => "Build";
    public override string Header => Breadcrumb;
    public string Breadcrumb => _searchQuery.Length > 0
        ? $"Search: \"{_searchQuery}\" ({Rows.RowCount})"
        : _filter != WorkshopBuildFilter.All
            ? $"Build > {_filter} ({Rows.RowCount})"
            : _path.Count == 0 ? "Build" : "Build > " + string.Join(" > ", _path.Select(node => node.Name));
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
            if (_world.Options?.FormatStatus(_world.GhostTransform) is { Length: > 0 } modes)
                lines.Add(new MenuTextLine(modes, LineTone.Muted));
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

    public void SetSearch(string? query)
    {
        var normalized = (query ?? string.Empty).Trim();
        if (string.Equals(_searchQuery, normalized, StringComparison.Ordinal)) return;
        _searchQuery = normalized;
        ClearGhost();
        Rebuild();
        Raise();
    }

    public void ClearSearch() => SetSearch(string.Empty);

    public void SetFilter(WorkshopBuildFilter filter)
    {
        if (_filter == filter) return;
        _filter = filter;
        ClearGhost();
        Rebuild();
        Raise();
    }

    public bool IsFavorite(string itemId) => _favorites.Contains(itemId);

    public bool ToggleFavorite(string? itemId = null)
    {
        var targetId = itemId ?? Rows.Selected?.Item?.Id;
        if (string.IsNullOrWhiteSpace(targetId)) return false;
        var added = _favorites.Add(targetId);
        if (!added) _favorites.Remove(targetId);
        if (_filter == WorkshopBuildFilter.Favorites) Rebuild();
        Raise();
        return added;
    }

    public void RecordBuilt(string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return;
        _recent.RemoveAll(id => string.Equals(id, itemId, StringComparison.Ordinal));
        _recent.Insert(0, itemId);
        if (_recent.Count > WorkshopMenuMemory.MaxRecent)
            _recent.RemoveRange(WorkshopMenuMemory.MaxRecent, _recent.Count - WorkshopMenuMemory.MaxRecent);
        if (_filter == WorkshopBuildFilter.Recent) Rebuild(Rows.Selected?.Id);
    }

    public bool SelectAndGhost(string itemId)
    {
        if (!Rows.SelectKey(itemId)) return false;
        if (Rows.Selected is { } node) OpenNode(node);
        Raise();
        return true;
    }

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

    private string BackLabel => IsFlatBrowse ? "Clear" : _path.Count > 0 ? "Up" : "Exit";

    private void Rebuild(string? selectKey = null)
    {
        if (IsFlatBrowse)
        {
            Rows.ShowRows(QueryLeaves(), selectKey);
            Rows.Summary = Breadcrumb;
            return;
        }
        var level = _catalog.Roots;
        for (var depth = 0; depth < _path.Count; depth++)
        {
            if (level.FirstOrDefault(node => node.Id == _path[depth].Id) is not { } open)
            {
                _path.RemoveRange(depth, _path.Count - depth);
                break;
            }
            _path[depth] = open;
            level = open.Children;
        }
        Rows.ShowRows(level.Where(WorkshopBuildText.Valid).ToList(), selectKey);
        Rows.Summary = Breadcrumb;
    }

    private List<WorkshopNode> QueryLeaves()
    {
        IEnumerable<(WorkshopNode Node, string CategoryPath)> source = _allLeaves;
        if (_filter == WorkshopBuildFilter.Recent)
        {
            var byId = _allLeaves.ToDictionary(entry => entry.Node.Id, StringComparer.Ordinal);
            source = _recent.Where(byId.ContainsKey).Select(id => byId[id]);
        }
        else if (_filter != WorkshopBuildFilter.All)
        {
            source = source.Where(entry => MatchesFilter(entry.Node.Item!));
        }
        if (_searchQuery.Length == 0)
            return source.Select(entry => entry.Node).ToList();
        var query = _searchQuery;
        return source
            .Select(entry => (entry.Node, Score: SearchScore(entry.Node.Item!, entry.CategoryPath, query)))
            .Where(scored => scored.Score > 0)
            .OrderByDescending(scored => scored.Score)
            .ThenBy(scored => scored.Node.Name, StringComparer.OrdinalIgnoreCase)
            .Select(scored => scored.Node)
            .ToList();
    }

    private bool MatchesFilter(WorkshopItem item) => _filter switch
    {
        WorkshopBuildFilter.Buildable => WorkshopPlacementPolicy.EffectiveItemStatus(_catalog.StatusOf(item.Id), _world.Options) == WorkshopItemStatus.Available,
        WorkshopBuildFilter.Favorites => _favorites.Contains(item.Id),
        WorkshopBuildFilter.Power => item.Produces.Power > 0 || item.PowerRequired > 0,
        WorkshopBuildFilter.Defense => item.Produces.Safety > 0,
        WorkshopBuildFilter.Resources => item.Produces.Food > 0 || item.Produces.Water > 0 || item.Produces.Happiness > 0,
        _ => true,
    };

    private static int SearchScore(WorkshopItem item, string categoryPath, string query)
    {
        if (item.Name.Equals(query, StringComparison.OrdinalIgnoreCase)) return 100;
        if (item.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 80;
        if (item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) return 60;
        if (categoryPath.Contains(query, StringComparison.OrdinalIgnoreCase)) return 40;
        if (item.Description.Contains(query, StringComparison.OrdinalIgnoreCase)) return 30;
        if (item.Materials.Any(m => m.Name.Contains(query, StringComparison.OrdinalIgnoreCase))) return 20;
        return 0;
    }

    private static List<(WorkshopNode Node, string CategoryPath)> CollectLeaves(IReadOnlyList<WorkshopNode> nodes, string prefix)
    {
        var results = new List<(WorkshopNode, string)>();
        foreach (var node in nodes)
        {
            if (!WorkshopBuildText.Valid(node)) continue;
            if (node.Item is not null)
            {
                results.Add((node, prefix));
                continue;
            }
            var nextPrefix = prefix.Length == 0 ? node.Name : prefix + " > " + node.Name;
            results.AddRange(CollectLeaves(node.Children, nextPrefix));
        }
        return results;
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
        if (_searchQuery.Length > 0) ClearSearch();
        else if (_filter != WorkshopBuildFilter.All) SetFilter(WorkshopBuildFilter.All);
        else if (_path.Count > 0) GoUp();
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
        if (!_tracked.Contains(item.Id) && !WorkshopBuildText.IsShort(_catalog, item)) return Blocked("Nothing is short.");
        var on = _tracked.Add(item.Id);
        if (!on) _tracked.Remove(item.Id);
        UpdateTaggedMaterials(item, on);
        Intent(new TrackRequested(item.Id, on));
        Say(on ? "Tracking materials." : "Stopped tracking.");
        return true;
    }

    private void UpdateTaggedMaterials(WorkshopItem item, bool on)
    {
        if (on)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var material in item.Materials)
            {
                if (_catalog.FreeBuild || _catalog.AvailableCount(material.Id) >= material.Needed || !ids.Add(material.Id))
                    continue;
                _taggedMaterialRefs[material.Id] = _taggedMaterialRefs.GetValueOrDefault(material.Id) + 1;
                _catalog.SetTagged(material.Id, true);
            }
            _trackedMaterials[item.Id] = ids;
            return;
        }
        if (!_trackedMaterials.Remove(item.Id, out var removed))
            return;
        foreach (var materialId in removed)
        {
            var next = _taggedMaterialRefs.GetValueOrDefault(materialId) - 1;
            if (next > 0)
            {
                _taggedMaterialRefs[materialId] = next;
                continue;
            }
            _taggedMaterialRefs.Remove(materialId);
            _catalog.SetTagged(materialId, false);
        }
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
        var status = WorkshopPlacementPolicy.EffectiveItemStatus(_catalog.StatusOf(node.Id), _world.Options);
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
        if (Rows.Selected is { Item: not null } node
            && WorkshopPlacementPolicy.EffectiveItemStatus(_catalog.StatusOf(node.Id), _world.Options) == WorkshopItemStatus.Available)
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
