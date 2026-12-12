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

namespace OpenCommonwealth.Launcher;

internal sealed class DevLoggerWindow : Window
{
    const int MaxRows = 3000;

    static readonly (LogFilter Filter, string Label)[] Chips =
    [
        (LogFilter.All, "All"), (LogFilter.Errors, "Errors"), (LogFilter.Warnings, "Warnings"), (LogFilter.Papyrus, "Papyrus"),
        (LogFilter.Scene, "Scene"), (LogFilter.Renderer, "Renderer / TLAS"), (LogFilter.Audio, "Audio"),
        (LogFilter.Streaming, "Streaming"), (LogFilter.Npc, "NPC"),
    ];

    readonly LogBuffer _buffer;
    readonly ListBox _list;
    readonly TextBox _search;
    readonly CheckBox _autoScroll, _tailFile;
    readonly TextBlock _status, _shown;
    readonly TextBlock _errors, _warnings, _info, _debug;
    readonly Dictionary<LogFilter, Button> _chipButtons = new();
    readonly DispatcherTimer _timer;
    LogFilter _filter = LogFilter.All;
    long _renderedVersion = -1;
    bool _dirty = true;
    LogFileTailer? _tailer;

    public DevLoggerWindow(LogBuffer buffer)
    {
        _buffer = buffer;
        Title = "Garden Engine · Dev Logger";
        Width = 1180;
        Height = 760;
        MinWidth = 760;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI, Ubuntu, Cantarell, sans-serif");
        LauncherUi.ApplyChrome(this);

        _errors = CountText(LauncherUi.Red);
        _warnings = CountText(LauncherUi.Amber);
        _info = CountText(LauncherUi.Text);
        _debug = CountText(LauncherUi.Blue);
        _shown = new TextBlock { Foreground = LauncherUi.Muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        _status = new TextBlock { Text = "No game running.", Foreground = LauncherUi.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

        var counts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        counts.Children.Add(CountPill("Errors", _errors, LauncherUi.Red));
        counts.Children.Add(CountPill("Warnings", _warnings, LauncherUi.Amber));
        counts.Children.Add(CountPill("Info", _info, LauncherUi.Text));
        counts.Children.Add(CountPill("Shader / Debug", _debug, LauncherUi.Blue));
        var headerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_status, Dock.Right);
        headerDock.Children.Add(_status);
        headerDock.Children.Add(counts);

        var chipRow = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (filter, label) in Chips)
        {
            var chip = new Button
            {
                Content = label, FontSize = 12, Padding = new Thickness(12, 4), Margin = new Thickness(0, 0, 6, 4),
                CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1),
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            var f = filter;
            chip.Click += (_, _) => { _filter = f; _dirty = true; StyleChips(); Refresh(); };
            _chipButtons[filter] = chip;
            chipRow.Children.Add(chip);
        }
        StyleChips();

        _search = new TextBox
        {
            PlaceholderText = "Search the log…", MinWidth = 220, Background = LauncherUi.Surface, Foreground = LauncherUi.Text,
            BorderBrush = LauncherUi.Border, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4),
        };
        _search.TextChanged += (_, _) => { _dirty = true; };
        _autoScroll = new CheckBox { Content = "Auto-scroll", IsChecked = true, Foreground = LauncherUi.Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4) };
        _autoScroll.IsCheckedChanged += (_, _) => { _dirty = true; };
        _tailFile = new CheckBox { Content = "Also tail godot.log", Foreground = LauncherUi.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4) };
        ToolTip.SetTip(_tailFile, "Follows Godot's own log file as well. The game's console output is already captured, so lines can appear twice.");
        _tailFile.IsCheckedChanged += (_, _) => ToggleTail();

        var clear = Tool("Clear", ClearLog);
        var copy = Tool("Copy filtered", async () => await CopyAsync());
        var save = Tool("Save filtered…", async () => await SaveAsync());
        clear.Margin = new Thickness(0, 0, 8, 4);
        copy.Margin = new Thickness(0, 0, 8, 4);
        save.Margin = new Thickness(0, 0, 0, 4);

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        toolbar.Children.Add(_search);
        toolbar.Children.Add(_autoScroll);
        toolbar.Children.Add(_tailFile);
        toolbar.Children.Add(clear);
        toolbar.Children.Add(copy);
        toolbar.Children.Add(save);
        _shown.Margin = new Thickness(12, 0, 0, 4);
        var toolbarDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_shown, Dock.Right);
        toolbarDock.Children.Add(_shown);
        toolbarDock.Children.Add(toolbar);

        _list = new ListBox
        {
            Background = new SolidColorBrush(Color.FromRgb(9, 12, 16)),
            BorderBrush = LauncherUi.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            ItemTemplate = new FuncDataTemplate<LogEntry>((e, _) => RowFor(e), true),
            FontFamily = new FontFamily("Consolas, Liberation Mono, monospace"),
            FontSize = 12,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty, new Thickness(0)), new Setter(MinHeightProperty, 0d) },
        });

        var top = new StackPanel { Spacing = 8, Margin = new Thickness(16, 12, 16, 8) };
        top.Children.Add(headerDock);
        top.Children.Add(chipRow);
        top.Children.Add(toolbarDock);
        var root = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(new Border { Child = _list, Padding = new Thickness(16, 0, 16, 16) });
        Content = root;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Closed += (_, _) => { _timer.Stop(); _tailer?.Dispose(); _tailer = null; };
        Refresh();
    }

    public void SetStatus(string text) => Dispatcher.UIThread.Post(() => _status.Text = text);

    static TextBlock CountText(IBrush color) => new() { Foreground = color, FontWeight = FontWeight.Bold, FontSize = 14, Text = "0" };

    static Border CountPill(string label, TextBlock value, IBrush color) => new()
    {
        Background = LauncherUi.Surface, BorderBrush = LauncherUi.Border, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 4),
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { new TextBlock { Text = label, Foreground = color, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, value },
        },
    };

    static Button Tool(string text, Action onClick)
    {
        var b = LauncherUi.PillButton(text, false, double.NaN, 30);
        b.Margin = new Thickness(0);
        b.Padding = new Thickness(12, 0);
        b.FontSize = 12;
        b.Click += (_, _) => onClick();
        return b;
    }

    static Control RowFor(LogEntry? e)
    {
        if (e is null) return new TextBlock();
        var (fg, bg) = e.Severity switch
        {
            LogSeverity.Error => (LauncherUi.Red, ErrorBg),
            LogSeverity.Warning => (LauncherUi.Amber, WarnBg),
            LogSeverity.Debug => (LauncherUi.Blue, (IBrush)Brushes.Transparent),
            _ => (LauncherUi.Text, (IBrush)Brushes.Transparent),
        };
        return new Border
        {
            Background = bg,
            Padding = new Thickness(8, 1),
            Child = new TextBlock { Text = LogBuffer.Format(e), Foreground = fg, TextWrapping = TextWrapping.NoWrap },
        };
    }

    static readonly IBrush ErrorBg = new SolidColorBrush(Color.FromArgb(48, 248, 81, 73));
    static readonly IBrush WarnBg = new SolidColorBrush(Color.FromArgb(34, 210, 153, 34));

    void StyleChips()
    {
        foreach (var (filter, button) in _chipButtons)
        {
            bool on = filter == _filter;
            button.Background = on ? LauncherUi.Accent : LauncherUi.SurfaceAlt;
            button.Foreground = on ? Brushes.White : LauncherUi.Text;
            button.BorderBrush = on ? LauncherUi.AccentHi : LauncherUi.Border;
        }
    }

    void ToggleTail()
    {
        _tailer?.Dispose();
        _tailer = null;
        if (_tailFile.IsChecked != true) return;
        string? path = LauncherDiagnostics.FindLatestGodotLog();
        if (path is null) { _status.Text = "No godot.log found yet."; _tailFile.IsChecked = false; return; }
        _tailer = new LogFileTailer(path, line => _buffer.Add(line));
    }

    void ClearLog()
    {
        _buffer.Clear();
        _dirty = true;
        Refresh();
    }

    void Refresh()
    {
        _errors.Text = _buffer.SeverityCount(LogSeverity.Error).ToString("N0");
        _warnings.Text = _buffer.SeverityCount(LogSeverity.Warning).ToString("N0");
        _info.Text = _buffer.SeverityCount(LogSeverity.Info).ToString("N0");
        _debug.Text = _buffer.SeverityCount(LogSeverity.Debug).ToString("N0");

        long version = _buffer.Version;
        bool follow = _autoScroll.IsChecked == true;
        bool changed = version != _renderedVersion;
        if (!_dirty && !(changed && follow))
        {
            if (changed) _shown.Text = "Paused — turn Auto-scroll on for new lines";
            return;
        }
        var rows = _buffer.Query(_filter, _search.Text, MaxRows);
        var selected = _list.SelectedItem;
        _list.ItemsSource = rows;
        if (selected is LogEntry kept && rows.Contains(kept)) _list.SelectedItem = kept;
        _renderedVersion = version;
        _dirty = false;
        _shown.Text = rows.Count >= MaxRows ? $"Showing newest {MaxRows:N0} matches" : $"{rows.Count:N0} lines";
        if (follow && rows.Count > 0) _list.ScrollIntoView(rows.Count - 1);
    }

    async Task CopyAsync()
    {
        try
        {
            if (Clipboard is null) { _status.Text = "Clipboard unavailable."; return; }
            var rows = _buffer.Query(_filter, _search.Text);
            string text = await Task.Run(() => LogBuffer.FormatAll(rows));
            await Clipboard.SetTextAsync(text);
            _status.Text = $"Copied {rows.Count:N0} lines.";
        }
        catch (Exception ex) { _status.Text = "Copy failed: " + ex.Message; }
    }

    async Task SaveAsync()
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save filtered log",
                SuggestedFileName = $"garden-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                DefaultExtension = "txt",
                FileTypeChoices = [new FilePickerFileType("Text log") { Patterns = ["*.txt", "*.log"] }],
            });
            if (file?.TryGetLocalPath() is not { } path) return;
            var rows = _buffer.Query(_filter, _search.Text);
            await Task.Run(() => File.WriteAllText(path, LogBuffer.FormatAll(rows)));
            _status.Text = $"Saved {rows.Count:N0} lines to {Path.GetFileName(path)}.";
        }
        catch (Exception ex) { _status.Text = "Save failed: " + ex.Message; }
    }
}
