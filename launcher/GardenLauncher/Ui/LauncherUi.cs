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

internal static class LauncherDialogs
{
    public static async Task<bool> ShowMessageAsync(Window owner, string message, string title)
    {
        var dlg = SmallDialog(title, 420, 160, out var body);
        body.Children.Add(new TextBlock { Text = message, Foreground = LauncherUi.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        var ok = LauncherUi.PillButton("OK", true, 88, 34);
        ok.Margin = new Thickness(0);
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        ok.Click += (_, _) => dlg.Close();
        body.Children.Add(ok);
        await dlg.ShowDialog(owner);
        return true;
    }

    public static async Task<string?> PromptTextAsync(Window owner, string message, string title)
    {
        string? result = null;
        var dlg = SmallDialog(title, 460, 220, out var body);
        body.Children.Add(new TextBlock { Text = message, Foreground = LauncherUi.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        var box = new TextBox { PasswordChar = '●', Background = LauncherUi.Surface, Foreground = LauncherUi.Text, BorderBrush = LauncherUi.Border, Margin = new Thickness(0, 0, 0, 16) };
        body.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = LauncherUi.PillButton("Cancel", false, 80, 34);
        var save = LauncherUi.PillButton("Save", true, 80, 34);
        cancel.Click += (_, _) => dlg.Close();
        save.Click += (_, _) => { result = box.Text; dlg.Close(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        body.Children.Add(buttons);
        await dlg.ShowDialog(owner);
        return result;
    }

    public static async Task<int> ChooseAsync(Window owner, string message, string title, string opt1, string opt2, string opt3)
    {
        int result = 0;
        var dlg = SmallDialog(title, 480, 280, out var body);
        body.Children.Add(new TextBlock { Text = message, Foreground = LauncherUi.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        void AddOpt(string text, int val)
        {
            var b = new Button
            {
                Content = text, HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center,
                Background = LauncherUi.Surface, Foreground = LauncherUi.Text, BorderBrush = LauncherUi.Border, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12), Margin = new Thickness(0, 0, 0, 10),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            b.Click += (_, _) => { result = val; dlg.Close(); };
            body.Children.Add(b);
        }
        AddOpt(opt1, 1);
        AddOpt(opt2, 2);
        AddOpt(opt3, 3);
        await dlg.ShowDialog(owner);
        return result;
    }

    public static async Task<bool> ConfirmActionAsync(Window owner, string message, string title, string primaryLabel, string cancelLabel = "Cancel")
    {
        bool accepted = false;
        var dlg = SmallDialog(title, 500, 230, out var body);
        body.Children.Add(new TextBlock { Text = message, Foreground = LauncherUi.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = LauncherUi.PillButton(cancelLabel, false, double.NaN, 34);
        cancel.Padding = new Thickness(14, 0);
        var confirm = LauncherUi.PillButton(primaryLabel, true, double.NaN, 34);
        confirm.Padding = new Thickness(16, 0);
        cancel.Click += (_, _) => dlg.Close();
        confirm.Click += (_, _) => { accepted = true; dlg.Close(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        body.Children.Add(buttons);
        await dlg.ShowDialog(owner);
        return accepted;
    }

    public static async Task<string?> PromptOpenFileAsync(Window owner, string title, string[] patterns)
    {
        var top = TopLevel.GetTopLevel(owner);
        if (top?.StorageProvider is not { } sp) return null;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType(title) { Patterns = patterns } },
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public static async Task<string?> PromptFolderAsync(Window owner, string desc)
    {
        var top = TopLevel.GetTopLevel(owner);
        if (top?.StorageProvider is not { } sp) return null;
        var folders = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = desc, AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    static Window SmallDialog(string title, double width, double height, out StackPanel body)
    {
        var dlg = new Window
        {
            Title = title, Width = width, Height = height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = LauncherUi.Bg,
        };
        LauncherUi.ApplyChrome(dlg);
        body = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(20) };
        dlg.Content = body;
        return dlg;
    }
}

public enum CardState { Idle, Busy, Ok, Warn, Error }

public sealed class StatusCard : Border
{
    static readonly IBrush CardBg = new SolidColorBrush(Color.Parse("#111824"));
    static readonly IBrush CardBorder = new SolidColorBrush(Color.Parse("#222E40"));
    static readonly IBrush BtnBg = new SolidColorBrush(Color.Parse("#1A2433"));
    static readonly IBrush BtnBorder = new SolidColorBrush(Color.Parse("#2E3E54"));
    static readonly IBrush ActiveBg = new SolidColorBrush(Color.Parse("#166534"));
    static readonly IBrush ActiveBorder = new SolidColorBrush(Color.Parse("#22C55E"));

    readonly Border _accentBar;
    readonly Border _statusPill;
    readonly TextBlock _statusLabel;
    readonly TextBlock _title;
    readonly TextBlock _detail;
    readonly TextBlock _extra;
    readonly Button _action;
    Action? _onAction;

    public CardState State { get; private set; } = CardState.Idle;
    public string Detail => _detail.Text ?? "";

    public StatusCard(string title)
    {
        MinHeight = 76;
        Background = CardBg;
        BorderBrush = CardBorder;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(10);
        ClipToBounds = true;

        _accentBar = new Border
        {
            Width = 3,
            Background = LauncherUi.Muted,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        _title = new TextBlock
        {
            Text = title,
            FontWeight = FontWeight.SemiBold,
            FontSize = 13.5,
            Foreground = LauncherUi.Text,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(_title, title);

        _statusLabel = new TextBlock
        {
            Text = "CHECKING",
            FontSize = 9.5,
            FontWeight = FontWeight.Bold,
            Foreground = LauncherUi.Muted
        };

        _statusPill = new Border
        {
            Child = _statusLabel,
            Background = new SolidColorBrush(Color.Parse("#182232")),
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };

        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_title, 0);
        Grid.SetColumn(_statusPill, 1);
        titleRow.Children.Add(_title);
        titleRow.Children.Add(_statusPill);

        _detail = new TextBlock
        {
            Text = "Waiting…",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#94A3B8")),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };
        _extra = new TextBlock
        {
            FontSize = 11,
            Foreground = LauncherUi.Muted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsVisible = false,
            Margin = new Thickness(0, 3, 0, 0),
        };

        var textStack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 10, 8, 10),
        };
        textStack.Children.Add(titleRow);
        textStack.Children.Add(_detail);
        textStack.Children.Add(_extra);

        _action = new Button
        {
            Content = "",
            MinWidth = 96,
            Height = 30,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(7),
            IsVisible = false,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Cursor = new Cursor(StandardCursorType.Hand),
            Margin = new Thickness(8, 0, 12, 0),
        };
        _action.Click += (_, _) => _onAction?.Invoke();

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(_accentBar, 0);
        Grid.SetColumn(textStack, 1);
        Grid.SetColumn(_action, 2);
        grid.Children.Add(_accentBar);
        grid.Children.Add(textStack);
        grid.Children.Add(_action);

        Child = grid;
    }

    public void Set(CardState state, string detail, string? actionText = null, Action? onAction = null, string? extra = null)
    {
        void Apply()
        {
            var color = state switch
            {
                CardState.Ok => LauncherUi.Green,
                CardState.Warn => LauncherUi.Amber,
                CardState.Error => LauncherUi.Red,
                CardState.Busy => LauncherUi.Blue,
                _ => LauncherUi.Muted,
            };
            _accentBar.Background = color;
            _statusLabel.Foreground = color;
            _statusLabel.Text = state switch
            {
                CardState.Ok => "READY",
                CardState.Warn => "ACTION",
                CardState.Error => "ISSUE",
                CardState.Busy => "WORKING",
                _ => "IDLE",
            };
            State = state;
            _detail.Text = detail;
            _extra.Text = extra ?? "";
            _extra.IsVisible = !string.IsNullOrEmpty(extra);
            if (!string.IsNullOrEmpty(extra)) ToolTip.SetTip(_extra, extra);
            _onAction = onAction;
            _action.Content = actionText ?? "";
            bool primary = state == CardState.Warn && actionText == "Pull latest";
            _action.Background = primary ? ActiveBg : BtnBg;
            _action.Foreground = primary ? Brushes.White : LauncherUi.Text;
            _action.BorderBrush = primary ? ActiveBorder : BtnBorder;
            _action.BorderThickness = new Thickness(1);
            _action.IsVisible = actionText is not null && onAction is not null;
        }
        if (Dispatcher.UIThread.CheckAccess()) Apply(); else Dispatcher.UIThread.Post(Apply);
    }
}

internal static class LauncherUi
{
    public static readonly IBrush Bg = new SolidColorBrush(Color.FromRgb(13, 17, 23));
    public static readonly IBrush Surface = new SolidColorBrush(Color.FromRgb(22, 27, 34));
    public static readonly IBrush SurfaceAlt = new SolidColorBrush(Color.FromRgb(33, 38, 45));
    public static readonly IBrush SurfaceHover = new SolidColorBrush(Color.FromRgb(44, 50, 58));
    public static readonly IBrush Border = new SolidColorBrush(Color.FromRgb(48, 54, 61));
    public static readonly IBrush BorderHi = new SolidColorBrush(Color.FromRgb(88, 96, 108));
    public static readonly IBrush Text = new SolidColorBrush(Color.FromRgb(230, 237, 243));
    public static readonly IBrush Muted = new SolidColorBrush(Color.FromRgb(139, 148, 158));
    public static readonly IBrush Accent = new SolidColorBrush(Color.FromRgb(35, 134, 54));
    public static readonly IBrush AccentHi = new SolidColorBrush(Color.FromRgb(46, 160, 67));

    public static readonly IBrush Green = new SolidColorBrush(Color.FromRgb(63, 185, 80));
    public static readonly IBrush Amber = new SolidColorBrush(Color.FromRgb(210, 153, 34));
    public static readonly IBrush Red = new SolidColorBrush(Color.FromRgb(248, 81, 73));
    public static readonly IBrush Blue = new SolidColorBrush(Color.FromRgb(88, 166, 255));

    public static Bitmap LoadIcon() =>
        new(AssetLoader.Open(new Uri("avares://dev/Assets/AppIcon.png")));

    public static void ApplyChrome(Window w)
    {
        w.Background = Bg;
        try { w.Icon = new WindowIcon(LoadIcon()); } catch (Exception ex) { System.Diagnostics.Trace.WriteLine("GardenLauncher: couldn't load the window icon: " + ex.Message); }
    }

    public static Button PillButton(string text, bool primary, double width = double.NaN, double height = 42)
    {
        var b = new Button
        {
            Content = text,
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(8),
            Background = primary ? Accent : SurfaceAlt,
            Foreground = primary ? Brushes.White : Text,
            BorderBrush = primary ? Accent : Border,
            BorderThickness = new Thickness(primary ? 0 : 1),
            FontWeight = primary ? FontWeight.SemiBold : FontWeight.Normal,
            FontSize = primary ? 14 : 13,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Margin = new Thickness(0, 0, 10, 0),
        };
        b.Classes.Add(primary ? "primary" : "secondary");
        return b;
    }
}
