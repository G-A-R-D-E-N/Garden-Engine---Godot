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

namespace OpenCommonwealth.Launcher;

internal static class GraphWindowUi
{
    internal static readonly IBrush WinBg = new SolidColorBrush(Color.Parse("#0A0E17"));
    internal static readonly IBrush PanelBg = new SolidColorBrush(Color.Parse("#111827"));
    internal static readonly IBrush ElevatedBg = new SolidColorBrush(Color.Parse("#172033"));
    internal static readonly IBrush HoverBg = new SolidColorBrush(Color.Parse("#1A2438"));
    internal static readonly IBrush InputBg = new SolidColorBrush(Color.Parse("#0D1320"));
    internal static readonly IBrush LineBorder = new SolidColorBrush(Color.Parse("#26334D"));
    internal static readonly IBrush ActiveBorder = new SolidColorBrush(Color.Parse("#38BDF8"));
    internal static readonly IBrush TextMain = new SolidColorBrush(Color.Parse("#EDF2F9"));
    internal static readonly IBrush TextMuted = new SolidColorBrush(Color.Parse("#8FA1BC"));
    internal static readonly IBrush AccentSky = new SolidColorBrush(Color.Parse("#38BDF8"));
    internal static readonly IBrush AccentBlue = new SolidColorBrush(Color.Parse("#60A5FA"));
    internal static readonly IBrush AccentAmber = new SolidColorBrush(Color.Parse("#FBBF24"));

    internal sealed class FilterRow : Border
    {
        readonly Border _dot;
        readonly TextBlock _label;
        readonly TextBlock _check;
        bool _isChecked;

        public bool IsChecked
        {
            get => _isChecked;
            set { _isChecked = value; UpdateVisual(); }
        }

        public event Action? Toggled;

        public FilterRow(string text, string hexColor, bool initial)
        {
            _isChecked = initial;
            Cursor = new Cursor(StandardCursorType.Hand);
            CornerRadius = new CornerRadius(5);
            Padding = new Thickness(6, 4);

            _dot = new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Background = new SolidColorBrush(Color.Parse(hexColor)),
                VerticalAlignment = VerticalAlignment.Center
            };
            _label = new TextBlock { Text = text, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
            _check = new TextBlock { Text = "✓", FontSize = 11, Foreground = TextMuted, VerticalAlignment = VerticalAlignment.Center };

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            Grid.SetColumn(_dot, 0);
            _label.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(_label, 1);
            Grid.SetColumn(_check, 2);
            grid.Children.Add(_dot);
            grid.Children.Add(_label);
            grid.Children.Add(_check);
            Child = grid;

            PointerEntered += (_, _) => Background = HoverBg;
            PointerExited += (_, _) => Background = Brushes.Transparent;
            PointerPressed += (_, _) => { IsChecked = !IsChecked; Toggled?.Invoke(); };
            UpdateVisual();
        }

        void UpdateVisual()
        {
            _dot.Opacity = _isChecked ? 1.0 : 0.25;
            _label.Foreground = _isChecked ? TextMain : TextMuted;
            _check.IsVisible = _isChecked;
        }
    }

    internal static ListBox CompactListBox()
    {
        var lb = new ListBox
        {
            Background = Brushes.Transparent,
            Foreground = TextMain,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 0, 0, 12)
        };
        var itemStyle = new Style(x => x.OfType<ListBoxItem>());
        itemStyle.Setters.Add(new Setter(Window.PaddingProperty, new Thickness(6, 4)));
        itemStyle.Setters.Add(new Setter(Window.MinHeightProperty, 24.0));
        itemStyle.Setters.Add(new Setter(Window.CornerRadiusProperty, new CornerRadius(5)));
        lb.Styles.Add(itemStyle);
        return lb;
    }

    internal static TextBlock SectionLabel(string text) => new()
    {
        Text = text,
        Foreground = TextMuted,
        FontSize = 11,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(2, 0, 0, 2)
    };

    internal static Border DegreeCell(string label, TextBlock valueText)
    {
        var stack = new StackPanel { Spacing = 1 };
        stack.Children.Add(new TextBlock { Text = label, Foreground = TextMuted, FontSize = 10 });
        stack.Children.Add(valueText);
        return new Border
        {
            Child = stack,
            Background = InputBg,
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5),
            Margin = new Thickness(0, 0, 4, 0)
        };
    }

    internal static Button SegmentedButton(string text, bool active) => new()
    {
        Content = text,
        Height = 24,
        Padding = new Thickness(10, 0),
        CornerRadius = new CornerRadius(4),
        Background = active ? ElevatedBg : Brushes.Transparent,
        Foreground = active ? TextMain : TextMuted,
        BorderBrush = active ? ActiveBorder : Brushes.Transparent,
        BorderThickness = new Thickness(1),
        FontSize = 11.5,
        FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
        Cursor = new Cursor(StandardCursorType.Hand)
    };

    internal static Button ActionButton(string text) => new()
    {
        Content = text,
        Height = 26,
        Padding = new Thickness(9, 0),
        CornerRadius = new CornerRadius(5),
        Background = InputBg,
        Foreground = TextMain,
        BorderBrush = LineBorder,
        BorderThickness = new Thickness(1),
        FontSize = 11.5,
        Cursor = new Cursor(StandardCursorType.Hand)
    };

    internal static void SetSegmentedState(Button btn, bool active)
    {
        btn.Background = active ? ElevatedBg : Brushes.Transparent;
        btn.Foreground = active ? TextMain : TextMuted;
        btn.BorderBrush = active ? ActiveBorder : Brushes.Transparent;
        btn.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
    }

    internal static FuncDataTemplate<ModuleItem> ModuleTemplate() => new FuncDataTemplate<ModuleItem>((item, _) =>
    {
        if (item is null) return new TextBlock();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var name = new TextBlock { Text = item.Name, Foreground = TextMain, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var count = new TextBlock { Text = item.Count.ToString("N0"), Foreground = TextMuted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(name, 0);
        Grid.SetColumn(count, 1);
        grid.Children.Add(name);
        grid.Children.Add(count);
        return grid;
    });

    internal static FuncDataTemplate<object> ConnectionTemplate() => new FuncDataTemplate<object>((item, _) =>
    {
        if (item is HotspotItem h)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
            var title = new TextBlock { Text = h.Node.Name, Foreground = TextMain, FontSize = 12, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
            var deg = new TextBlock { Text = h.Degree > 0 ? h.Degree.ToString("N0") : "", Foreground = AccentSky, FontSize = 11.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 0, 0, 0) };
            var sub = new TextBlock { Text = h.Summary, Foreground = TextMuted, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetRow(title, 0); Grid.SetColumn(title, 0);
            Grid.SetRow(deg, 0); Grid.SetColumn(deg, 1);
            Grid.SetRow(sub, 1); Grid.SetColumnSpan(sub, 2);
            g.Children.Add(title); g.Children.Add(deg); g.Children.Add(sub);
            return g;
        }
        if (item is ConnectionItem c)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
            var arrow = new TextBlock { Text = c.Arrow, Foreground = c.Arrow == "←" ? AccentBlue : AccentSky, FontSize = 12, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 0, 6, 0) };
            var title = new TextBlock { Text = c.Node.Name, Foreground = TextMain, FontSize = 12, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
            var rel = new TextBlock { Text = c.Relation, Foreground = TextMuted, FontSize = 10.5, Margin = new Thickness(8, 0, 0, 0) };
            var loc = new TextBlock { Text = c.Location, Foreground = TextMuted, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetRow(arrow, 0); Grid.SetColumn(arrow, 0);
            Grid.SetRow(title, 0); Grid.SetColumn(title, 1);
            Grid.SetRow(rel, 0); Grid.SetColumn(rel, 2);
            Grid.SetRow(loc, 1); Grid.SetColumn(loc, 1); Grid.SetColumnSpan(loc, 2);
            g.Children.Add(arrow); g.Children.Add(title); g.Children.Add(rel); g.Children.Add(loc);
            return g;
        }
        return new TextBlock { Text = item?.ToString() ?? "", Foreground = TextMuted, FontSize = 11, TextWrapping = TextWrapping.Wrap };
    });
}
