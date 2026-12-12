using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Net.Http.Headers;
using System.Net;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Platform.Storage;
using System.ComponentModel;
using System.IO.Compression;
using System.Runtime.Versioning;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace OpenCommonwealth.Launcher;

internal sealed class OnboardingWindow : Window
{
    const string WikiUrl = "https://github.com/G-A-R-D-E-N/Garden-Engine/wiki/Contributor-Onboarding";
    const string LinearUrl = "https://linear.app/gardenengine";

    readonly TextBlock _summary = new() { Foreground = LauncherUi.Muted, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _saveStatus = new() { Foreground = LauncherUi.Muted, FontSize = 12 };
    readonly StackPanel _stepsHost = new() { Orientation = Orientation.Vertical, Spacing = 8 };
    readonly StackPanel _goalsHost = new() { Orientation = Orientation.Vertical, Spacing = 8 };
    readonly TextBox _newGoalBox = new()
    {
        PlaceholderText = "Add a task or goal (e.g. GARDEN-137: CellLightSet)...",
        Background = LauncherUi.SurfaceAlt,
        Foreground = LauncherUi.Text,
        BorderBrush = LauncherUi.Border,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 8),
        FontSize = 13,
    };

    OnboardingState _state;

    public OnboardingWindow()
    {
        Title = "Garden Engine - Onboarding & Goals";
        Width = 760;
        Height = 720;
        MinWidth = 600;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI, Ubuntu, Cantarell, sans-serif");
        LauncherUi.ApplyChrome(this);

        _state = OnboardingStore.Load();
        if (_state.LoadFailed)
        {
            _saveStatus.Text = "Could not read saved onboarding data; changes will not be written until you use Reset defaults.";
            _saveStatus.Foreground = LauncherUi.Red;
        }

        var h1 = new TextBlock { Text = "Onboarding & Goals", Foreground = LauncherUi.Text, FontWeight = FontWeight.Bold, FontSize = 20 };
        var headerText = new StackPanel { Orientation = Orientation.Vertical, Spacing = 4 };
        headerText.Children.Add(h1);
        headerText.Children.Add(_summary);

        var btnWiki = LauncherUi.PillButton("Open Wiki", false, 110, 34);
        var btnLinear = LauncherUi.PillButton("Open Linear", false, 115, 34);
        btnLinear.Margin = new Thickness(0);
        btnWiki.Click += async (_, _) => await OpenUrlAsync(WikiUrl);
        btnLinear.Click += async (_, _) => await OpenUrlAsync(LinearUrl);

        var links = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        links.Children.Add(btnWiki);
        links.Children.Add(btnLinear);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(24, 18, 24, 10) };
        Grid.SetColumn(headerText, 0);
        Grid.SetColumn(links, 1);
        header.Children.Add(headerText);
        header.Children.Add(links);

        var stepsHeading = new TextBlock { Text = "Getting Started Checklist", Foreground = LauncherUi.Text, FontWeight = FontWeight.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 8) };
        var goalsHeading = new TextBlock { Text = "My Tasks & Goals", Foreground = LauncherUi.Text, FontWeight = FontWeight.SemiBold, FontSize = 15, Margin = new Thickness(0, 18, 0, 8) };

        var btnAddGoal = LauncherUi.PillButton("Add", true, 80, 36);
        btnAddGoal.Margin = new Thickness(8, 0, 0, 0);
        btnAddGoal.Click += (_, _) => AddGoalFromInput();
        _newGoalBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) AddGoalFromInput();
        };

        var addRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(btnAddGoal, Dock.Right);
        addRow.Children.Add(btnAddGoal);
        addRow.Children.Add(_newGoalBox);

        var bodyStack = new StackPanel { Orientation = Orientation.Vertical };
        bodyStack.Children.Add(stepsHeading);
        bodyStack.Children.Add(_stepsHost);
        bodyStack.Children.Add(goalsHeading);
        bodyStack.Children.Add(addRow);
        bodyStack.Children.Add(_goalsHost);

        var scroll = new ScrollViewer
        {
            Content = bodyStack,
            Padding = new Thickness(24, 6, 24, 12),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };

        var btnClearDone = LauncherUi.PillButton("Clear completed goals", false, 175, 34);
        btnClearDone.Click += (_, _) =>
        {
            OnboardingStore.ClearCompletedGoals(_state);
            PersistAndRefresh();
        };
        var btnReset = LauncherUi.PillButton("Reset defaults", false, 130, 34);
        btnReset.Click += async (_, _) =>
        {
            if (!await ConfirmDestructiveAsync(
                    "Reset the checklist and default goals? Your custom goals and progress will be lost.",
                    "Reset defaults"))
                return;
            _state = OnboardingStore.CreateDefault();
            PersistAndRefresh();
        };
        var btnClose = LauncherUi.PillButton("Close", false, 90, 34);
        btnClose.Margin = new Thickness(0);
        btnClose.Click += (_, _) => Close();

        var footerButtons = new StackPanel { Orientation = Orientation.Horizontal };
        footerButtons.Children.Add(btnClearDone);
        footerButtons.Children.Add(btnReset);

        var footer = new DockPanel { Margin = new Thickness(24, 8, 24, 16) };
        DockPanel.SetDock(btnClose, Dock.Right);
        DockPanel.SetDock(footerButtons, Dock.Left);
        footer.Children.Add(btnClose);
        footer.Children.Add(footerButtons);
        footer.Children.Add(_saveStatus);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(header, 0);
        Grid.SetRow(scroll, 1);
        Grid.SetRow(footer, 2);
        root.Children.Add(header);
        root.Children.Add(scroll);
        root.Children.Add(footer);
        Content = root;

        Render();
    }

    void AddGoalFromInput()
    {
        string text = _newGoalBox.Text ?? "";
        if (string.IsNullOrWhiteSpace(text)) return;
        OnboardingStore.AddGoal(_state, text);
        _newGoalBox.Text = "";
        PersistAndRefresh();
    }

    void PersistAndRefresh()
    {
        string? err = OnboardingStore.Save(_state);
        _saveStatus.Text = err is null ? "Saved" : $"Save failed: {err}";
        _saveStatus.Foreground = err is null ? LauncherUi.Muted : LauncherUi.Red;
        Render();
    }

    void Render()
    {
        int stepsDone = _state.Steps.Count(s => s.Done);
        int goalsDone = _state.Goals.Count(g => g.Done);
        _summary.Text = $"Onboarding: {stepsDone}/{_state.Steps.Count} done  ·  Tasks & Goals: {goalsDone}/{_state.Goals.Count} done";

        _stepsHost.Children.Clear();
        foreach (var step in _state.Steps)
        {
            var s = step;
            var cb = new CheckBox
            {
                IsChecked = s.Done,
                Foreground = LauncherUi.Text,
                FontWeight = FontWeight.SemiBold,
                FontSize = 13,
                Content = s.Title,
            };
            cb.IsCheckedChanged += (_, _) =>
            {
                OnboardingStore.ToggleStep(_state, s.Id, cb.IsChecked == true);
                PersistAndRefresh();
            };

            var detail = new TextBlock
            {
                Text = s.Detail,
                Foreground = LauncherUi.Muted,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(28, 2, 0, 0),
            };

            var cardInner = new StackPanel { Orientation = Orientation.Vertical };
            cardInner.Children.Add(cb);
            cardInner.Children.Add(detail);

            _stepsHost.Children.Add(new Border
            {
                Background = LauncherUi.Surface,
                BorderBrush = s.Done ? LauncherUi.Accent : LauncherUi.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10),
                Child = cardInner,
            });
        }

        _goalsHost.Children.Clear();
        if (_state.Goals.Count == 0)
        {
            _goalsHost.Children.Add(new TextBlock
            {
                Text = "No tasks yet - add a goal or a Linear ticket from Nomad above.",
                Foreground = LauncherUi.Muted,
                FontSize = 12,
                Margin = new Thickness(0, 4, 0, 0),
            });
            return;
        }

        foreach (var goal in _state.Goals)
        {
            var g = goal;
            var cb = new CheckBox
            {
                IsChecked = g.Done,
                Foreground = g.Done ? LauncherUi.Muted : LauncherUi.Text,
                FontSize = 13,
                Content = g.Title,
                VerticalAlignment = VerticalAlignment.Center,
            };
            cb.IsCheckedChanged += (_, _) =>
            {
                OnboardingStore.ToggleGoal(_state, g.Id, cb.IsChecked == true);
                PersistAndRefresh();
            };

            var btnRemove = new Button
            {
                Content = "✕",
                Background = Brushes.Transparent,
                Foreground = LauncherUi.Muted,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 2),
                Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center,
            };
            btnRemove.Click += (_, _) =>
            {
                OnboardingStore.RemoveGoal(_state, g.Id);
                PersistAndRefresh();
            };

            var row = new DockPanel();
            DockPanel.SetDock(btnRemove, Dock.Right);
            row.Children.Add(btnRemove);
            row.Children.Add(cb);

            _goalsHost.Children.Add(new Border
            {
                Background = LauncherUi.Surface,
                BorderBrush = g.Done ? LauncherUi.Accent : LauncherUi.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8),
                Child = row,
            });
        }
    }

    async Task OpenUrlAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            _saveStatus.Text = "Could not open link: invalid URL.";
            _saveStatus.Foreground = LauncherUi.Red;
            await LauncherDialogs.ShowMessageAsync(this, "Could not open link: invalid URL.", "Open link");
            return;
        }
        if (LauncherProcess.TryOpenUrl(url, out string? error))
        {
            _saveStatus.Text = "Opened in browser: " + url;
            _saveStatus.Foreground = LauncherUi.Green;
            return;
        }
        _saveStatus.Text = "Could not open link: " + (error ?? "no browser handler succeeded.");
        _saveStatus.Foreground = LauncherUi.Red;
        await LauncherDialogs.ShowMessageAsync(this, "Could not open link: " + (error ?? "no browser handler succeeded."), "Open link");
    }

    async Task<bool> ConfirmDestructiveAsync(string message, string title)
    {
        bool confirmed = false;
        var dlg = new Window
        {
            Title = title,
            Width = 440,
            Height = 200,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = LauncherUi.Bg,
        };
        LauncherUi.ApplyChrome(dlg);
        var body = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(20) };
        body.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = LauncherUi.Text,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16),
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = LauncherUi.PillButton("Cancel", false, 88, 34);
        var reset = LauncherUi.PillButton("Reset", true, 88, 34);
        cancel.Click += (_, _) => dlg.Close();
        reset.Click += (_, _) => { confirmed = true; dlg.Close(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(reset);
        body.Children.Add(buttons);
        dlg.Content = body;
        await dlg.ShowDialog(this);
        return confirmed;
    }
}
