using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using static OpenCommonwealth.Launcher.GraphInspection;
using static OpenCommonwealth.Launcher.GraphWindowUi;

namespace OpenCommonwealth.Launcher;

internal sealed class GraphWindow : Window
{
    string? _activeLocalRoot;
    string? LoadRoot => _useGitHubMain ? null : _activeLocalRoot;
    string? _loadedLocalRoot;
    string? LocalRoot => _graph is null ? null : _loadedLocalRoot;
    readonly string? _localWorkspaceRoot;
    bool _useGitHubMain;
    int _repoScope;

    readonly GraphCanvas _canvas = new();
    readonly TextBlock _status = new() { Text = "Connecting…", Foreground = TextMuted, FontSize = 11.5 };
    readonly TextBlock _summaryLine = new() { Text = "Indexing…", Foreground = TextMuted, FontSize = 11 };

    readonly ComboBox _cmbRepo;
    readonly ComboBox _cmbSource;
    readonly TextBox _searchBox = new()
    {
        PlaceholderText = "Search files, symbols, paths…",
        Background = Brushes.Transparent,
        Foreground = TextMain,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(6, 4),
        FontSize = 12,
    };
    readonly Border _searchPopup;
    readonly ListBox _searchResults = new() { Background = Brushes.Transparent, Foreground = TextMain, BorderThickness = new Thickness(0), MaxHeight = 280 };
    readonly Button _files, _symbols;
    readonly ComboBox _cmbExport;

    readonly FilterRow _chkCalls = new("Calls", "#38BDF8", true);
    readonly FilterRow _chkPossible = new("Possible calls", "#D29922", true);
    readonly FilterRow _chkResources = new("Resource loads", "#A78BFA", true);
    readonly FilterRow _chkOtherEdges = new("Inherits / Signals", "#60A5FA", true);
    readonly FilterRow _chkCs = new("C# (.cs)", "#60A5FA", true);
    readonly FilterRow _chkGd = new("GDScript (.gd)", "#3FB950", true);
    readonly FilterRow _chkOtherLang = new("Godot / Other", "#A78BFA", true);
    readonly FilterRow _chkConnectedOnly = new("Connected only", "#94A3B8", false);

    readonly Button _anaExplore, _anaCycles, _anaOrphans, _anaDiff;
    readonly Button _reloadBanner;
    FileSystemWatcher? _watcher;
    readonly ListBox _moduleList = CompactListBox();

    readonly Button _isoAll, _iso1, _iso2, _btnMinimap;

    readonly TextBlock _inspName = new() { Text = "Project Hotspots", Foreground = TextMain, FontSize = 14, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _inspMeta = new() { Text = "Most connected nodes in the current view.", Foreground = TextMuted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _inspPath = new() { Text = "", Foreground = AccentSky, FontSize = 11, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    readonly Button _btnCopyPath, _btnOpenFile, _btnTracePath;
    readonly TextBlock _degIn = new() { Text = "0", Foreground = TextMuted, FontSize = 13.5, FontWeight = FontWeight.SemiBold };
    readonly TextBlock _degOut = new() { Text = "0", Foreground = TextMuted, FontSize = 13.5, FontWeight = FontWeight.SemiBold };
    readonly TextBlock _degTotal = new() { Text = "0", Foreground = TextMuted, FontSize = 13.5, FontWeight = FontWeight.SemiBold };
    readonly Grid _degGrid;
    readonly Button _tabAll, _tabIn, _tabOut;
    readonly Border _tabBar;
    readonly ListBox _connections = CompactListBox();
    readonly TextBlock _emptyConnectionsHint = new()
    {
        Text = "No relationships match the active filter.",
        Foreground = TextMuted,
        FontSize = 11.5,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(4, 12),
        IsVisible = false
    };
    readonly TextBox _codePreview = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap,
        Background = InputBg,
        Foreground = TextMain,
        BorderBrush = LineBorder,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        FontFamily = new FontFamily("Consolas, Liberation Mono, monospace"),
        FontSize = 11,
        Height = 155,
        IsVisible = false
    };

    CancellationTokenSource? _loading;
    GraphSnapshot? _graph;
    GraphNode? _selectedNode;
    ConnectionItem[] _allNodeConnections = Array.Empty<ConnectionItem>();
    HotspotItem[] _hotspots = Array.Empty<HotspotItem>();
    int _connectionTab;
    int _displayedConnections;
    bool _showSymbols;
    bool _changingSelection;
    bool _suppressSourceChange;
    GraphNode? _traceSource;

    internal GraphCanvas Canvas => _canvas;
    internal GraphSnapshot? Graph => _graph;
    internal int ConnectionCount => _displayedConnections;

    public GraphWindow(string? previewRoot = null, string? localWorkspaceRoot = null)
    {
        _activeLocalRoot = previewRoot;
        _localWorkspaceRoot = localWorkspaceRoot ?? previewRoot;
        _useGitHubMain = previewRoot is null;

        Title = "Garden Engine · Code Graph";
        Width = 1480;
        Height = 920;
        MinWidth = 1024;
        MinHeight = 640;
        LauncherUi.ApplyChrome(this);
        Background = WinBg;

        var titleBlock = new TextBlock { Text = "Code Graph", Foreground = TextMain, FontSize = 14.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };

        _cmbRepo = new ComboBox
        {
            ItemsSource = new[] { "Garden Engine", "GardenTools", "Ecosystem" },
            SelectedIndex = 0,
            Height = 28,
            FontSize = 11.5,
            Background = InputBg,
            Foreground = TextMain,
            BorderBrush = LineBorder,
            CornerRadius = new CornerRadius(6)
        };
        _cmbRepo.SelectionChanged += async (_, _) =>
        {
            if (_suppressSourceChange || _cmbRepo.SelectedIndex < 0) return;
            _repoScope = _cmbRepo.SelectedIndex;
            SyncSourceChoices();
            await LoadAsync();
        };

        var sourceOptions = SourceChoices();
        _cmbSource = new ComboBox
        {
            ItemsSource = sourceOptions,
            SelectedIndex = _useGitHubMain ? (_localWorkspaceRoot is not null ? 1 : 0) : 0,
            Height = 28,
            FontSize = 11.5,
            Background = InputBg,
            Foreground = TextMain,
            BorderBrush = LineBorder,
            CornerRadius = new CornerRadius(6)
        };
        _cmbSource.SelectionChanged += async (_, _) =>
        {
            if (_suppressSourceChange || _cmbSource.SelectedItem is not string choice) return;
            if (choice == "Open folder…")
            {
                await PickFolderAsync();
                return;
            }
            _useGitHubMain = choice == "GitHub main";
            _activeLocalRoot = _useGitHubMain ? null : _localWorkspaceRoot;
            await LoadAsync();
        };

        var leftBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { titleBlock, _cmbRepo, _cmbSource } };

        var searchIcon = Icons.Svg(Icons.Search, TextMuted, 13);
        searchIcon.Margin = new Thickness(9, 0, 2, 0);
        var kbdBadge = new Border
        {
            Child = new TextBlock { Text = "Ctrl+K", Foreground = TextMuted, FontSize = 10 },
            Background = HoverBg,
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 6, 0)
        };
        var searchInner = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(searchIcon, 0);
        Grid.SetColumn(_searchBox, 1);
        Grid.SetColumn(kbdBadge, 2);
        searchInner.Children.Add(searchIcon);
        searchInner.Children.Add(_searchBox);
        searchInner.Children.Add(kbdBadge);

        var searchContainer = new Border
        {
            Child = searchInner,
            Background = InputBg,
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            MinWidth = 220,
            MaxWidth = 380,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0)
        };

        _files = SegmentedButton("Files", true);
        _symbols = SegmentedButton("Symbols", false);
        _files.Click += (_, _) => SetMode(false);
        _symbols.Click += (_, _) => SetMode(true);
        var modeSwitch = new Border
        {
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _files, _symbols } },
            Background = InputBg,
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Center
        };

        _cmbExport = new ComboBox
        {
            PlaceholderText = "Export",
            ItemsSource = new[] { "Copy Mermaid", "Copy JSON", "Save PNG…" },
            Height = 28,
            Width = 104,
            FontSize = 11.5,
            Background = InputBg,
            Foreground = TextMain,
            BorderBrush = LineBorder,
            CornerRadius = new CornerRadius(6)
        };
        _cmbExport.SelectionChanged += async (_, _) =>
        {
            if (_cmbExport.SelectedItem is not string opt) return;
            _cmbExport.SelectedIndex = -1;
            if (_graph is null) { _status.Text = "Nothing to export yet."; return; }
            try
            {
                if (opt == "Copy Mermaid") await CopyTextAsync(_canvas.ExportMermaid(), "Copied Mermaid diagram.");
                else if (opt == "Copy JSON") await CopyTextAsync(_canvas.ExportJson(), "Copied visible graph JSON.");
                else if (opt == "Save PNG…") await ExportPngAsync();
            }
            catch (Exception ex) { _status.Text = "Export failed: " + ex.Message; }
        };

        var refresh = new Button
        {
            Content = Icons.LabelWithIcon(Icons.Refresh, "Refresh", TextMuted, TextMain, 13, 11.5),
            Height = 26,
            Padding = new Thickness(9, 0),
            CornerRadius = new CornerRadius(5),
            Background = InputBg,
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        refresh.Click += async (_, _) => await LoadAsync(bypassCache: true);

        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        rightActions.Children.Add(modeSwitch);
        rightActions.Children.Add(_cmbExport);
        rightActions.Children.Add(refresh);

        var topBarGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(leftBar, 0);
        Grid.SetColumn(searchContainer, 1);
        Grid.SetColumn(rightActions, 2);
        topBarGrid.Children.Add(leftBar);
        topBarGrid.Children.Add(searchContainer);
        topBarGrid.Children.Add(rightActions);

        var headerBorder = new Border
        {
            Child = topBarGrid,
            Padding = new Thickness(16, 8),
            Background = PanelBg,
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(0, 0, 0, 1)
        };

        var edgeFilters = new StackPanel { Spacing = 1, Children = { _chkCalls, _chkPossible, _chkResources, _chkOtherEdges } };
        var langFilters = new StackPanel { Spacing = 1, Children = { _chkCs, _chkGd, _chkOtherLang, _chkConnectedOnly } };
        foreach (var chk in new[] { _chkCalls, _chkPossible, _chkResources, _chkOtherEdges, _chkCs, _chkGd, _chkOtherLang, _chkConnectedOnly })
            chk.Toggled += ApplyFilters;

        _anaExplore = SegmentedButton("Explore", true);
        _anaCycles = SegmentedButton("Cycles", false);
        _anaOrphans = SegmentedButton("Orphans", false);
        _anaDiff = SegmentedButton("Git Diff", false);
        _anaExplore.HorizontalAlignment = _anaCycles.HorizontalAlignment = _anaOrphans.HorizontalAlignment = _anaDiff.HorizontalAlignment = HorizontalAlignment.Stretch;
        _anaExplore.HorizontalContentAlignment = _anaCycles.HorizontalContentAlignment = _anaOrphans.HorizontalContentAlignment = _anaDiff.HorizontalContentAlignment = HorizontalAlignment.Center;
        _anaExplore.Click += (_, _) => RunAnalysisMode(0);
        _anaCycles.Click += (_, _) => RunAnalysisMode(1);
        _anaOrphans.Click += (_, _) => RunAnalysisMode(2);
        _anaDiff.Click += (_, _) => RunAnalysisMode(3);

        var anaGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        Grid.SetRow(_anaExplore, 0); Grid.SetColumn(_anaExplore, 0);
        Grid.SetRow(_anaCycles, 0); Grid.SetColumn(_anaCycles, 1);
        Grid.SetRow(_anaOrphans, 1); Grid.SetColumn(_anaOrphans, 0);
        Grid.SetRow(_anaDiff, 1); Grid.SetColumn(_anaDiff, 1);
        anaGrid.Children.Add(_anaExplore); anaGrid.Children.Add(_anaCycles); anaGrid.Children.Add(_anaOrphans); anaGrid.Children.Add(_anaDiff);
        var anaBox = new Border
        {
            Background = InputBg,
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            Child = anaGrid
        };

        _moduleList.ItemTemplate = GraphWindowUi.ModuleTemplate();

        var sidebarTop = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                _summaryLine,
                new Border { Height = 1, Background = LineBorder, Margin = new Thickness(0, 2) },
                SectionLabel("Analysis"),
                anaBox,
                new Border { Height = 1, Background = LineBorder, Margin = new Thickness(0, 4, 0, 2) },
                SectionLabel("Relationships"),
                edgeFilters,
                new Border { Height = 1, Background = LineBorder, Margin = new Thickness(0, 4, 0, 2) },
                SectionLabel("Languages & Scope"),
                langFilters,
                new Border { Height = 1, Background = LineBorder, Margin = new Thickness(0, 4, 0, 2) },
                SectionLabel("Modules")
            }
        };

        var sidebarGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(sidebarTop, 0);
        Grid.SetRow(_moduleList, 1);
        sidebarGrid.Children.Add(sidebarTop);
        sidebarGrid.Children.Add(_moduleList);
        var left = new Border { Child = sidebarGrid, Padding = new Thickness(12, 10), Background = PanelBg, BorderBrush = LineBorder, BorderThickness = new Thickness(0, 0, 1, 0) };

        var statusPill = new Border
        {
            Child = _status,
            Background = new SolidColorBrush(Color.FromArgb(228, 16, 19, 24)),
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 5),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(14, 12)
        };

        _reloadBanner = new Button
        {
            Content = "● Files changed · Reload",
            Height = 26,
            Padding = new Thickness(10, 0),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.Parse("#29200D")),
            Foreground = AccentAmber,
            BorderBrush = AccentAmber,
            BorderThickness = new Thickness(1),
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(14, 12),
            IsVisible = false,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        _reloadBanner.Click += async (_, _) => { _reloadBanner.IsVisible = false; await LoadAsync(); };

        _isoAll = SegmentedButton("All", true);
        _iso1 = SegmentedButton("1-Hop", false);
        _iso2 = SegmentedButton("2-Hop", false);
        _isoAll.Click += (_, _) => SetIsolation(0);
        _iso1.Click += (_, _) => SetIsolation(1);
        _iso2.Click += (_, _) => SetIsolation(2);
        var isoGroup = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(232, 16, 19, 24)),
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _isoAll, _iso1, _iso2 } }
        };

        var minus = ActionButton("−");
        var plus = ActionButton("+");
        var fit = ActionButton("Fit");
        minus.MinWidth = plus.MinWidth = 28;
        minus.Click += (_, _) => _canvas.Zoom(1 / 1.3);
        plus.Click += (_, _) => _canvas.Zoom(1.3);
        fit.Click += (_, _) => _canvas.Fit();
        var zoomGroup = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(232, 16, 19, 24)),
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { minus, plus, fit } }
        };

        _btnMinimap = SegmentedButton("Map", true);
        var mapWrap = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(232, 16, 19, 24)),
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            Child = _btnMinimap
        };
        _btnMinimap.Click += (_, _) =>
        {
            _canvas.ShowMinimap = !_canvas.ShowMinimap;
            SetSegmentedState(_btnMinimap, _canvas.ShowMinimap);
        };

        var canvasToolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(14),
            Children = { isoGroup, zoomGroup, mapWrap }
        };

        _searchPopup = new Border
        {
            Child = _searchResults,
            Background = PanelBg,
            BorderBrush = ActiveBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4),
            Width = 440,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 0, 0),
            IsVisible = false
        };

        var canvasHost = new Grid();
        canvasHost.Children.Add(_canvas);
        canvasHost.Children.Add(statusPill);
        canvasHost.Children.Add(_reloadBanner);
        canvasHost.Children.Add(canvasToolbar);
        canvasHost.Children.Add(_searchPopup);

        _btnCopyPath = ActionButton("Copy path");
        _btnOpenFile = ActionButton("Open");
        _btnTracePath = ActionButton("Trace path…");
        _btnCopyPath.IsVisible = _btnOpenFile.IsVisible = _btnTracePath.IsVisible = false;
        _btnCopyPath.Click += async (_, _) => { if (_selectedNode is not null) await CopyTextAsync(_selectedNode.Path, "Copied path."); };
        _btnOpenFile.Click += (_, _) => OpenSelectedFile();
        _btnTracePath.Click += (_, _) =>
        {
            if (_selectedNode is null) return;
            _traceSource = _selectedNode;
            _status.Text = $"Trace path: click any target node from {_traceSource.Name} (Esc to cancel)";
        };

        var inspActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0), Children = { _btnCopyPath, _btnOpenFile, _btnTracePath } };
        var inspHeader = new StackPanel { Spacing = 3, Margin = new Thickness(0, 0, 0, 8), Children = { _inspName, _inspMeta, _inspPath, inspActions } };

        _degGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), Margin = new Thickness(0, 2, 0, 8), IsVisible = false };
        var dIn = DegreeCell("Inbound", _degIn);
        var dOut = DegreeCell("Outbound", _degOut);
        var dTot = DegreeCell("Total", _degTotal);
        Grid.SetColumn(dIn, 0); Grid.SetColumn(dOut, 1); Grid.SetColumn(dTot, 2);
        _degGrid.Children.Add(dIn); _degGrid.Children.Add(dOut); _degGrid.Children.Add(dTot);

        _tabAll = SegmentedButton("All", true);
        _tabIn = SegmentedButton("In", false);
        _tabOut = SegmentedButton("Out", false);
        _tabAll.HorizontalAlignment = _tabIn.HorizontalAlignment = _tabOut.HorizontalAlignment = HorizontalAlignment.Stretch;
        _tabAll.HorizontalContentAlignment = _tabIn.HorizontalContentAlignment = _tabOut.HorizontalContentAlignment = HorizontalAlignment.Center;
        _tabAll.Click += (_, _) => SetConnectionTab(0);
        _tabIn.Click += (_, _) => SetConnectionTab(1);
        _tabOut.Click += (_, _) => SetConnectionTab(2);

        var tabGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        Grid.SetColumn(_tabAll, 0); Grid.SetColumn(_tabIn, 1); Grid.SetColumn(_tabOut, 2);
        tabGrid.Children.Add(_tabAll); tabGrid.Children.Add(_tabIn); tabGrid.Children.Add(_tabOut);
        _tabBar = new Border
        {
            Background = InputBg,
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            Margin = new Thickness(0, 0, 0, 6),
            IsVisible = false,
            Child = tabGrid
        };

        _connections.ItemTemplate = GraphWindowUi.ConnectionTemplate();

        var connectionsPanel = new Grid();
        connectionsPanel.Children.Add(_connections);
        connectionsPanel.Children.Add(_emptyConnectionsHint);

        var inspector = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto") };
        Grid.SetRow(inspHeader, 0);
        Grid.SetRow(_degGrid, 1);
        Grid.SetRow(_tabBar, 2);
        Grid.SetRow(connectionsPanel, 3);
        Grid.SetRow(_codePreview, 4);
        inspector.Children.Add(inspHeader);
        inspector.Children.Add(_degGrid);
        inspector.Children.Add(_tabBar);
        inspector.Children.Add(connectionsPanel);
        inspector.Children.Add(_codePreview);

        var right = new Border { Child = inspector, Padding = new Thickness(12, 10), Background = PanelBg, BorderBrush = LineBorder, BorderThickness = new Thickness(1, 0, 0, 0) };

        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("248,*,320") };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(canvasHost, 1);
        Grid.SetColumn(right, 2);
        content.Children.Add(left);
        content.Children.Add(canvasHost);
        content.Children.Add(right);

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(headerBorder, 0);
        Grid.SetRow(content, 1);
        layout.Children.Add(headerBorder);
        layout.Children.Add(content);
        Content = layout;

        _canvas.NodeSelected += SelectNode;
        _canvas.ViewChanged += UpdateStatusText;

        _connections.SelectionChanged += (_, _) =>
        {
            if (_changingSelection) return;
            if (_connections.SelectedItem is ConnectionItem connection)
            {
                bool symbols = connection.Node.Kind == "method";
                if (symbols != _showSymbols) SetMode(symbols);
                _canvas.FocusNode(connection.Node.Id);
            }
            else if (_connections.SelectedItem is HotspotItem hotspot)
            {
                bool symbols = hotspot.Node.Kind == "method";
                if (symbols != _showSymbols) SetMode(symbols);
                _canvas.FocusNode(hotspot.Node.Id);
            }
        };

        _moduleList.SelectionChanged += (_, _) =>
        {
            if (_moduleList.SelectedItem is ModuleItem mod)
                _canvas.FocusGroup(mod.Name);
        };

        _searchBox.TextChanged += (_, _) => UpdateSearchPopup();
        _searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { _searchPopup.IsVisible = false; _canvas.Focus(); e.Handled = true; }
            else if (e.Key == Key.Enter && _searchResults.ItemsSource is SearchHit[] hits && hits.Length > 0)
            {
                JumpToSearchHit(hits[0]);
                e.Handled = true;
            }
        };
        _searchResults.SelectionChanged += (_, _) =>
        {
            if (_searchResults.SelectedItem is SearchHit hit) JumpToSearchHit(hit);
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.K && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { _searchBox.Focus(); _searchBox.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape) { _searchPopup.IsVisible = false; _traceSource = null; _canvas.ClearSelection(); _canvas.SetOverlay(null, null, null); ShowHotspotsInInspector(); e.Handled = true; }
            else if (e.Key == Key.F && !_searchBox.IsFocused) { _canvas.Fit(); e.Handled = true; }
        };

        Opened += async (_, _) => await LoadAsync();
        Closed += (_, _) => { _loading?.Cancel(); StopWatcher(); };
    }

    string[] SourceChoices() => GraphInspection.SourceChoices(_repoScope, _localWorkspaceRoot is not null);

    void SyncSourceChoices()
    {
        string[] choices = SourceChoices();
        _suppressSourceChange = true;
        _cmbSource.ItemsSource = choices;
        if (_repoScope == 1 || choices.Length == 2)
            _useGitHubMain = true;
        _cmbSource.SelectedIndex = _useGitHubMain ? (_localWorkspaceRoot is not null && _repoScope != 1 ? 1 : 0) : 0;
        if (!_useGitHubMain && _repoScope != 1)
            _activeLocalRoot = _localWorkspaceRoot;
        _suppressSourceChange = false;
    }

    async Task PickFolderAsync()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Select repository or project folder", AllowMultiple = false });
        if (picked.Count == 0)
        {
            _suppressSourceChange = true;
            _cmbSource.SelectedIndex = _useGitHubMain ? (_localWorkspaceRoot is not null ? 1 : 0) : 0;
            _suppressSourceChange = false;
            return;
        }
        string? path = picked[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        _activeLocalRoot = path;
        _useGitHubMain = false;
        await LoadAsync();
    }

    async Task LoadAsync(bool bypassCache = false)
    {
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        _loadedLocalRoot = null;
        StopWatcher();
        _graph = null;
        _selectedNode = null;
        _canvas.Clear();
        _moduleList.ItemsSource = null;
        _summaryLine.Text = "Indexing…";
        _status.Text = LoadRoot is null ? "Checking GitHub main…" : "Indexing local workspace…";

        try
        {
            var localRoot = LoadRoot;
            int scope = _repoScope;
            Action<string> progress = message => Dispatcher.UIThread.Post(() => { if (!loading.IsCancellationRequested && _graph is null) _status.Text = message; });
            var graph = await Task.Run(() => GraphInspection.LoadGraph(scope, localRoot, progress, loading.Token, bypassCache), loading.Token);

            if (loading.IsCancellationRequested) return;
            _graph = graph;
            _loadedLocalRoot = scope != 2 ? localRoot : null;
            _reloadBanner.IsVisible = false;
            SetMode(_showSymbols);
            StartWatcher(localRoot);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!loading.IsCancellationRequested)
            {
                _graph = null;
                _canvas.Clear();
                _moduleList.ItemsSource = null;
                _summaryLine.Text = "Indexing failed";
                _status.Text = "Load failed: " + ex.Message;
                _inspName.Text = "Load failed";
                _inspMeta.Text = ex.Message;
            }
        }
    }

    void SetMode(bool symbols)
    {
        if (_graph is null) return;
        _showSymbols = symbols;
        SetSegmentedState(_files, !symbols);
        SetSegmentedState(_symbols, symbols);

        _canvas.ShowGraph(_graph, symbols);
        _moduleList.ItemsSource = GraphInspection.Modules(_canvas.Groups);
        _hotspots = GraphInspection.Hotspots(_canvas.PlacedNodes);

        _summaryLine.Text = $"{_graph.Nodes.Count:N0} nodes · {_graph.Edges.Count:N0} edges · {_graph.Errors.Count:N0} notices";

        ShowHotspotsInInspector();
        UpdateStatusText();
    }

    void ApplyFilters()
    {
        var (hiddenEdges, hiddenLangs) = GraphInspection.HiddenFilters(_chkCalls.IsChecked, _chkPossible.IsChecked, _chkResources.IsChecked, _chkOtherEdges.IsChecked, _chkCs.IsChecked, _chkGd.IsChecked, _chkOtherLang.IsChecked);
        _canvas.SetFilters(hiddenEdges, hiddenLangs, _chkConnectedOnly.IsChecked);
    }

    void SetIsolation(int hops)
    {
        _canvas.SetIsolation(hops);
        SetSegmentedState(_isoAll, hops == 0);
        SetSegmentedState(_iso1, hops == 1);
        SetSegmentedState(_iso2, hops == 2);
    }

    void UpdateStatusText()
    {
        if (_graph is null) return;
        string mode = _showSymbols ? "Symbols" : "Files";
        string iso = _canvas.IsolationHops > 0 ? $" · {_canvas.IsolationHops}-hop" : "";
        _status.Text = $"{mode}{iso} · {_canvas.DisplayedNodes:N0} visible · {_canvas.DisplayedConnections:N0} links";
    }

    void ShowHotspotsInInspector()
    {
        _selectedNode = null;
        _allNodeConnections = Array.Empty<ConnectionItem>();
        _displayedConnections = 0;
        _inspName.Text = "Project Hotspots";
        _inspMeta.Text = _hotspots.Length > 0
            ? "Most connected nodes in this view."
            : "Select a node on the canvas or press Ctrl+K.";
        _inspPath.IsVisible = false;
        _btnCopyPath.IsVisible = _btnOpenFile.IsVisible = _btnTracePath.IsVisible = false;
        _degGrid.IsVisible = false;
        _tabBar.IsVisible = false;
        _codePreview.IsVisible = false;
        _changingSelection = true;
        _connections.ItemsSource = _hotspots;
        _changingSelection = false;
        _emptyConnectionsHint.IsVisible = _hotspots.Length == 0;
        _emptyConnectionsHint.Text = "No connected nodes in the current view.";
    }

    void SelectNode(GraphNode node)
    {
        if (_graph is null) return;
        _selectedNode = node;
        string lang = GraphCanvas.DetectLanguage(node.Path);
        _inspName.Text = node.Name;
        _inspMeta.Text = $"{node.Kind.ToUpperInvariant()} · {lang}";
        _inspPath.Text = node.Line > 0 ? $"{node.Path}:{node.Line}" : node.Path;
        _inspPath.IsVisible = true;
        _btnCopyPath.IsVisible = true;
        _btnOpenFile.IsVisible = LocalRoot is not null && !string.IsNullOrEmpty(node.Path) && node.Kind != "folder";
        _btnTracePath.IsVisible = true;
        _degGrid.IsVisible = true;
        _tabBar.IsVisible = true;

        if (_traceSource is not null && _traceSource.Id != node.Id)
        {
            var source = _traceSource;
            _traceSource = null;
            var pathResult = GraphAnalysis.FindShortestPath(_graph, source.Id, node.Id);
            if (pathResult is null)
            {
                _status.Text = $"No path found between {source.Name} and {node.Name}.";
            }
            else
            {
                var pNodes = pathResult.NodeIds.ToHashSet(StringComparer.Ordinal);
                var pEdges = pathResult.Edges.Select(e => (e.Source, e.Target)).ToHashSet();
                _canvas.SetOverlay(pNodes, pEdges, "#38BDF8");
                _status.Text = $"Path ({pathResult.Edges.Count} hops): {source.Name} → {node.Name}";
            }
        }

        var (inbound, outbound) = GraphInspection.Connections(_graph, node);

        _degIn.Text = inbound.Length.ToString("N0");
        _degOut.Text = outbound.Length.ToString("N0");
        _degTotal.Text = (inbound.Length + outbound.Length).ToString("N0");
        _degIn.Foreground = inbound.Length > 0 ? AccentBlue : TextMuted;
        _degOut.Foreground = outbound.Length > 0 ? AccentSky : TextMuted;
        _degTotal.Foreground = (inbound.Length + outbound.Length) > 0 ? TextMain : TextMuted;

        _tabAll.Content = $"All ({inbound.Length + outbound.Length})";
        _tabIn.Content = $"In ({inbound.Length})";
        _tabOut.Content = $"Out ({outbound.Length})";

        _allNodeConnections = inbound.Concat(outbound)
            .Distinct()
            .OrderBy(c => c.Arrow)
            .ThenBy(c => c.Node.Path)
            .ThenBy(c => c.Node.Line)
            .ToArray();

        ApplyConnectionTab();
        LoadCodePreview(node);
    }

    void SetConnectionTab(int tab)
    {
        _connectionTab = tab;
        SetSegmentedState(_tabAll, tab == 0);
        SetSegmentedState(_tabIn, tab == 1);
        SetSegmentedState(_tabOut, tab == 2);
        ApplyConnectionTab();
    }

    void ApplyConnectionTab()
    {
        var filtered = _connectionTab switch
        {
            1 => _allNodeConnections.Where(c => c.Arrow == "←").ToArray(),
            2 => _allNodeConnections.Where(c => c.Arrow == "→").ToArray(),
            _ => _allNodeConnections
        };
        _displayedConnections = filtered.Length;
        _changingSelection = true;
        _connections.ItemsSource = filtered;
        _changingSelection = false;
        _emptyConnectionsHint.IsVisible = filtered.Length == 0;
        _emptyConnectionsHint.Text = "No relationships in this tab.";
    }

    void LoadCodePreview(GraphNode node)
    {
        string? text = LocalRoot is string root && !string.IsNullOrEmpty(node.Path) ? GraphInspection.CodePreview(root, node) : null;
        if (text is not null) _codePreview.Text = text;
        _codePreview.IsVisible = text is not null;
    }

    void UpdateSearchPopup()
    {
        if (_graph is null) { _searchPopup.IsVisible = false; return; }
        string q = (_searchBox.Text ?? "").Trim();
        if (q.Length < 1) { _searchPopup.IsVisible = false; return; }

        var hits = GraphInspection.SearchHits(_graph, q);

        _searchResults.ItemsSource = hits;
        _searchPopup.IsVisible = hits.Length > 0;
    }

    void JumpToSearchHit(SearchHit hit)
    {
        _searchPopup.IsVisible = false;
        bool symbols = hit.Node.Kind == "method";
        if (symbols != _showSymbols) SetMode(symbols);
        _canvas.FocusNode(hit.Node.Id);
        _canvas.Focus();
    }

    async Task CopyTextAsync(string text, string message)
    {
        try
        {
            if (Clipboard is null) { _status.Text = "Clipboard unavailable."; return; }
            await Clipboard.SetTextAsync(text);
            _status.Text = message;
        }
        catch (Exception ex) { _status.Text = "Copy failed: " + ex.Message; }
    }

    void OpenSelectedFile()
    {
        if (_selectedNode is not null && LocalRoot is string root && GraphInspection.OpenInEditor(root, _selectedNode) is string error) _status.Text = error;
    }

    void RunAnalysisMode(int mode)
    {
        SetSegmentedState(_anaExplore, mode == 0);
        SetSegmentedState(_anaCycles, mode == 1);
        SetSegmentedState(_anaOrphans, mode == 2);
        SetSegmentedState(_anaDiff, mode == 3);
        _traceSource = null;
        if (_graph is null) return;

        if (mode == 0)
        {
            _canvas.SetOverlay(null, null, null);
            ShowHotspotsInInspector();
            UpdateStatusText();
            return;
        }

        AnalysisView view;
        if (mode == 1) view = GraphInspection.Cycles(_graph, _showSymbols);
        else if (mode == 2) view = GraphInspection.Orphans(_graph, _showSymbols);
        else if (mode == 3)
        {
            if (LocalRoot is not string root)
            {
                _canvas.SetOverlay(null, null, null);
                _status.Text = "Git Diff · Available for the Engine scope with a Local workspace.";
                return;
            }
            if (_showSymbols) SetMode(false);
            view = GraphInspection.GitDiff(_graph, root);
        }
        else return;

        _canvas.SetOverlay(view.Nodes, view.Edges, view.Color);
        _status.Text = view.Status;
        _inspName.Text = view.Title;
        _inspMeta.Text = view.Meta;
        _inspPath.IsVisible = false;
        _btnCopyPath.IsVisible = _btnOpenFile.IsVisible = _btnTracePath.IsVisible = false;
        _degGrid.IsVisible = _tabBar.IsVisible = _codePreview.IsVisible = false;
        _changingSelection = true;
        _connections.ItemsSource = view.Items;
        _changingSelection = false;
        _emptyConnectionsHint.IsVisible = view.Empty;
        _emptyConnectionsHint.Text = view.EmptyHint;
    }

    async Task ExportPngAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Code Graph PNG",
            SuggestedFileName = "garden-code-graph.png",
            DefaultExtension = "png"
        });
        if (file is null) return;
        string? path = file.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            _canvas.ExportPng(path);
            _status.Text = "Exported PNG snapshot: " + Path.GetFileName(path);
        }
        catch (Exception ex) { _status.Text = "Export failed: " + ex.Message; }
    }

    void StartWatcher(string? localRoot)
    {
        StopWatcher();
        _watcher = GraphInspection.Watch(localRoot, () => Dispatcher.UIThread.Post(() => { if (_graph is not null) _reloadBanner.IsVisible = true; }), out string? error);
        if (error is not null) _status.Text = "Not watching for file changes: " + error;
    }

    void StopWatcher()
    {
        try { _watcher?.Dispose(); } catch (Exception ex) { System.Diagnostics.Trace.WriteLine("GardenLauncher: couldn't stop the file watcher: " + ex.Message); }
        _watcher = null;
    }
}
