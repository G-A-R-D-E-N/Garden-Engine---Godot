using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace OpenCommonwealth.Launcher;

internal sealed record GameCacheStagePlan(string StageKey, string Action, string Reason);

internal sealed record GameCacheProgressUpdate(int Percent, string Command, double? StagePercent, string? MemoryText, string Detail);

internal static partial class GameCacheProgressParser
{
    private const string Tag = "[convert_all] ";

    private static readonly Dictionary<string, string> StageLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["meshes"] = "Meshes & Textures",
        ["hkx"] = "Animations (HKX)",
        ["ba2"] = "BA2 Animations",
        ["audio"] = "Audio (.gfuz)",
        ["rigs"] = "Character Rigs",
        ["scripts"] = "Papyrus Scripts",
        ["quests"] = "Quests & Startup",
        ["cells"] = "Interior Cells",
        ["worldspace"] = "Worldspaces & HLOD",
        ["lodnifs"] = "LOD Models",
        ["hair"] = "Hair Strands",
        ["seamless"] = "Seamless Doorways",
    };

    [GeneratedRegex(@"^([a-z0-9_]+):\s+(Run|Skip|Blocked)\s+\((.+)\)$", RegexOptions.IgnoreCase)]
    private static partial Regex PlanRegex();

    [GeneratedRegex(@"^([a-z0-9_]+):\s+Done(?:\s+\((.+)\))?$", RegexOptions.IgnoreCase)]
    private static partial Regex StageDoneRegex();

    [GeneratedRegex(@"^(\d{1,3})%\s+(.+?)(?:\s+\[(\d{1,3}(?:\.\d+)?)%\])?\s+\(([^)]*MB)\)(?:\s+(.*))?$")]
    private static partial Regex ProgressWithMemRegex();

    [GeneratedRegex(@"^(\d{1,3})%\s+([^\s]+)(?:\s+(.*))?$")]
    private static partial Regex ProgressSimpleRegex();

    internal static string FriendlyStageName(string stageKey) =>
        StageLabels.TryGetValue(stageKey, out string? label) ? label : stageKey;

    internal static (string Label, string ForegroundHex, string BackgroundHex, bool Dimmed) ClassifyStageBadge(GameCacheStagePlan plan)
    {
        if (plan.Action.Equals("Blocked", StringComparison.OrdinalIgnoreCase))
            return ("Blocked", "#FCA5A5", "#3B1B22", false);
        if (!plan.Action.Equals("Skip", StringComparison.OrdinalIgnoreCase))
            return ("Queued", "#94A3B8", "#1E293B", false);
        if (plan.Reason.Contains("built by", StringComparison.OrdinalIgnoreCase)
            || plan.Reason.Contains("written by", StringComparison.OrdinalIgnoreCase))
            return ("Included", "#7DD3FC", "#0F2A3E", false);
        if (plan.Reason.Contains("no missing", StringComparison.OrdinalIgnoreCase))
            return ("Optional", "#64748B", "#161E2E", true);
        return ("Up to date", "#64748B", "#161E2E", true);
    }

    internal static GameCacheStagePlan? TryParsePlan(string line)
    {
        if (!line.StartsWith(Tag, StringComparison.Ordinal)) return null;
        var m = PlanRegex().Match(line[Tag.Length..].Trim());
        if (!m.Success) return null;
        return new GameCacheStagePlan(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
    }

    internal static string? TryParseStageDone(string line)
    {
        if (!line.StartsWith(Tag, StringComparison.Ordinal)) return null;
        var m = StageDoneRegex().Match(line[Tag.Length..].Trim());
        return m.Success ? m.Groups[1].Value : null;
    }

    internal static string? MatchStageKey(string command, IEnumerable<string> knownKeys)
    {
        foreach (string key in knownKeys)
        {
            if (command.Contains(key, StringComparison.OrdinalIgnoreCase))
                return key;
        }
        if (command.Contains("rig", StringComparison.OrdinalIgnoreCase)
            && knownKeys.Contains("rigs", StringComparer.OrdinalIgnoreCase))
            return "rigs";
        if (command.Contains("lod", StringComparison.OrdinalIgnoreCase)
            && knownKeys.Contains("lodnifs", StringComparer.OrdinalIgnoreCase))
            return "lodnifs";
        return null;
    }

    internal static GameCacheProgressUpdate? TryParseProgress(string line)
    {
        if (!line.StartsWith(Tag, StringComparison.Ordinal)) return null;
        string body = line[Tag.Length..].Trim();
        var m = ProgressWithMemRegex().Match(body);
        if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int pct))
        {
            double? stagePct = m.Groups[3].Success && double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double sp)
                ? Math.Clamp(sp, 0.0, 100.0)
                : null;
            return new GameCacheProgressUpdate(
                Math.Clamp(pct, 0, 100),
                m.Groups[2].Value.Trim(),
                stagePct,
                m.Groups[4].Value.Trim(),
                m.Groups[5].Success ? m.Groups[5].Value.Trim() : "");
        }
        var simple = ProgressSimpleRegex().Match(body);
        if (simple.Success && int.TryParse(simple.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int pct2))
        {
            return new GameCacheProgressUpdate(
                Math.Clamp(pct2, 0, 100),
                simple.Groups[2].Value.Trim(),
                null,
                null,
                simple.Groups[3].Success ? simple.Groups[3].Value.Trim() : "");
        }
        return null;
    }
}

internal sealed class GameCacheProgressPanel : Border
{
    private sealed record StageCard(Border Container, TextBlock Name, Border Pill, TextBlock PillText);

    private readonly TextBlock _title;
    private readonly TextBlock _subtitle;
    private readonly TextBlock _meta;
    private readonly TextBlock _detail;
    private readonly ProgressBar _bar;
    private readonly UniformGrid _stepsGrid;
    private readonly Button _cancelButton;
    private readonly DispatcherTimer _elapsedTimer;
    private readonly Stopwatch _stopwatch = new();
    private readonly Dictionary<string, StageCard> _cards = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _runningStages = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _completedStages = new(StringComparer.OrdinalIgnoreCase);

    private int _lastPercent;
    private double? _lastStagePercent;
    private string? _lastMemory;
    private int _plannedRunCount;
    private Action? _onCancel;

    public GameCacheProgressPanel()
    {
        Background = new SolidColorBrush(Color.Parse("#0F172A"));
        BorderBrush = new SolidColorBrush(Color.Parse("#24344D"));
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(16, 14);
        Margin = new Thickness(0, 12, 0, 0);
        IsVisible = false;

        _title = new TextBlock { Text = "Building GameCache", Foreground = LauncherUi.Text, FontWeight = FontWeight.SemiBold, FontSize = 14 };
        _subtitle = new TextBlock { Text = "", Foreground = new SolidColorBrush(Color.Parse("#64748B")), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        var titleStack = new StackPanel { Orientation = Orientation.Vertical, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(_title);
        titleStack.Children.Add(_subtitle);

        _meta = new TextBlock { Text = "Planning…", Foreground = new SolidColorBrush(Color.Parse("#38BDF8")), FontWeight = FontWeight.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        _cancelButton = new Button
        {
            Content = "Cancel",
            Height = 28,
            Padding = new Thickness(12, 0),
            FontSize = 12,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.Parse("#3B1B22")),
            BorderBrush = new SolidColorBrush(Color.Parse("#7F1D1D")),
            BorderThickness = new Thickness(1),
            Foreground = LauncherUi.Text,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        _cancelButton.Click += (_, _) => _onCancel?.Invoke();

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_meta);
        right.Children.Add(_cancelButton);

        var header = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(right, Dock.Right);
        header.Children.Add(right);
        header.Children.Add(titleStack);

        _bar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Color.Parse("#1E293B")),
            Foreground = new SolidColorBrush(Color.Parse("#38BDF8")),
            IsIndeterminate = true,
            Margin = new Thickness(0, 10, 0, 6),
        };
        _detail = new TextBlock
        {
            Text = "Checking Fallout 4 data and planning conversion stages…",
            Foreground = new SolidColorBrush(Color.Parse("#94A3B8")),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _stepsGrid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 10, 0, 0) };

        var stack = new StackPanel { Orientation = Orientation.Vertical };
        stack.Children.Add(header);
        stack.Children.Add(_bar);
        stack.Children.Add(_detail);
        stack.Children.Add(_stepsGrid);
        Child = stack;

        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += (_, _) => UpdateMetaLine();
    }

    public void Begin(string cacheDir, Action onCancel)
    {
        _onCancel = onCancel;
        _detail.TextWrapping = TextWrapping.NoWrap;
        _runningStages.Clear();
        _completedStages.Clear();
        _lastPercent = 0;
        _lastStagePercent = null;
        _lastMemory = null;
        _plannedRunCount = 0;
        _cards.Clear();
        _stepsGrid.Children.Clear();
        _title.Text = "Building GameCache";
        _subtitle.Text = cacheDir;
        _bar.IsIndeterminate = true;
        _bar.Value = 0;
        _detail.Text = "Checking existing cache and planning conversion stages…";
        _cancelButton.IsEnabled = true;
        _stopwatch.Restart();
        _elapsedTimer.Start();
        UpdateMetaLine();
        IsVisible = true;
    }

    public void AddPlannedStage(GameCacheStagePlan plan)
    {
        if (_cards.ContainsKey(plan.StageKey)) return;
        if (plan.Action.Equals("Run", StringComparison.OrdinalIgnoreCase)) _plannedRunCount++;

        var (badgeLabel, badgeFg, badgeBg, dimmed) = GameCacheProgressParser.ClassifyStageBadge(plan);
        var pillText = new TextBlock
        {
            Text = badgeLabel,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse(badgeFg)),
        };
        var pill = new Border
        {
            Child = pillText,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2),
            Background = new SolidColorBrush(Color.Parse(badgeBg)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var name = new TextBlock
        {
            Text = GameCacheProgressParser.FriendlyStageName(plan.StageKey),
            FontSize = 12,
            FontWeight = dimmed ? FontWeight.Normal : FontWeight.Medium,
            Foreground = new SolidColorBrush(Color.Parse(dimmed ? "#64748B" : "#E2E8F0")),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(pill, Dock.Right);
        row.Children.Add(pill);
        row.Children.Add(name);

        var card = new Border
        {
            Child = row,
            Background = new SolidColorBrush(Color.Parse("#131C2E")),
            BorderBrush = new SolidColorBrush(Color.Parse("#1E293B")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6),
            Margin = new Thickness(0, 0, 6, 6),
        };
        ToolTip.SetTip(card, $"{plan.StageKey}: {plan.Reason}");
        _cards[plan.StageKey] = new StageCard(card, name, pill, pillText);
        _stepsGrid.Children.Add(card);
        UpdateMetaLine();
    }

    public void UpdateProgress(GameCacheProgressUpdate update)
    {
        _lastPercent = update.Percent;
        _lastStagePercent = update.StagePercent;
        if (!string.IsNullOrEmpty(update.MemoryText)) _lastMemory = update.MemoryText;
        if (update.Percent > 0)
        {
            _bar.IsIndeterminate = false;
            _bar.Value = update.Percent;
        }
        else if (update.StagePercent is { } sp && sp > 0)
        {
            _bar.IsIndeterminate = false;
            _bar.Value = sp;
        }

        string? matched = GameCacheProgressParser.MatchStageKey(update.Command, _cards.Keys);
        if (matched is not null && !_completedStages.Contains(matched))
        {
            if (_runningStages.Add(matched))
                SetStageState(matched, "Running", "#38BDF8", "#0F2A3E", "#38BDF8");
        }

        string stageDisplay = matched is not null ? GameCacheProgressParser.FriendlyStageName(matched) : update.Command;
        _detail.Text = string.IsNullOrEmpty(update.Detail)
            ? $"Running {stageDisplay}…"
            : $"{stageDisplay}: {update.Detail}";
        UpdateMetaLine();
    }

    public void MarkStageDone(string stageKey)
    {
        if (string.IsNullOrWhiteSpace(stageKey)) return;
        _runningStages.Remove(stageKey);
        if (_completedStages.Add(stageKey))
            SetStageState(stageKey, "Done", "#4ADE80", "#132E24", "#1E293B");
        UpdateMetaLine();
    }

    public void Finish(bool succeeded, string message)
    {
        _elapsedTimer.Stop();
        _stopwatch.Stop();
        _cancelButton.IsEnabled = false;
        _onCancel = null;
        _bar.IsIndeterminate = false;
        if (succeeded)
        {
            foreach (string stage in _runningStages)
            {
                _completedStages.Add(stage);
                SetStageState(stage, "Done", "#4ADE80", "#132E24", "#1E293B");
            }
            _runningStages.Clear();
            _bar.Value = 100;
            _meta.Text = $"100% · {FormatElapsed()}";
            _meta.Foreground = new SolidColorBrush(Color.Parse("#4ADE80"));
            _detail.Text = message;
        }
        else
        {
            foreach (string stage in _runningStages)
                SetStageState(stage, "Failed", "#FCA5A5", "#3B1B22", "#7F1D1D");
            _runningStages.Clear();
            _meta.Text = $"Stopped · {FormatElapsed()}";
            _meta.Foreground = new SolidColorBrush(Color.Parse("#F87171"));
            _detail.TextWrapping = TextWrapping.Wrap;
            _detail.Text = message;
        }
    }

    private void UpdateMetaLine()
    {
        string stepPart = _plannedRunCount > 0
            ? _runningStages.Count > 1
                ? $"{_runningStages.Count} active · {_completedStages.Count}/{_plannedRunCount} done · "
                : $"Step {Math.Min(_completedStages.Count + (_runningStages.Count > 0 ? 1 : 0), _plannedRunCount)}/{_plannedRunCount} · "
            : "";
        string pctPart = _lastPercent > 0
            ? _lastStagePercent is { } sp && sp > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{_lastPercent}% (Stage {sp:0.0}%) · ")
                : $"{_lastPercent}% · "
            : _lastStagePercent is { } sp0 && sp0 > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Stage {sp0:0.0}% · ")
                : "Working… · ";
        string memPart = string.IsNullOrEmpty(_lastMemory) ? "" : $" · {_lastMemory}";
        _meta.Foreground = new SolidColorBrush(Color.Parse("#38BDF8"));
        _meta.Text = $"{stepPart}{pctPart}{FormatElapsed()}{memPart}";
    }

    private string FormatElapsed()
    {
        var t = _stopwatch.Elapsed;
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    private void SetStageState(string key, string label, string textHex, string pillBgHex, string borderHex)
    {
        if (!_cards.TryGetValue(key, out var card)) return;
        card.PillText.Text = label;
        card.PillText.Foreground = new SolidColorBrush(Color.Parse(textHex));
        card.Pill.Background = new SolidColorBrush(Color.Parse(pillBgHex));
        card.Container.BorderBrush = new SolidColorBrush(Color.Parse(borderHex));
    }
}
