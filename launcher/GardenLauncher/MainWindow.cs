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

public sealed class MainWindow : Window
{
    string _root = "";
    string Root => _root;
    string EngineDir0 => Path.Combine(Root, "engine");
    string EngineCfg => Path.Combine(Root, ".engine-path");
    const string SourceUrl = "https://github.com/G-A-R-D-E-N/Garden-Engine.git";
    const int MinDotnet = 10;

    GitService _git = new(AppContext.BaseDirectory, SourceUrl);
    readonly StatusCard _cardDotnet = new(".NET SDK");
    readonly StatusCard _cardAccount = new("GitHub account (G-A-R-D-E-N org)");
    readonly StatusCard _cardSource = new("Source: GitHub (G-A-R-D-E-N/Garden-Engine)");
    readonly TextBlock _next = new() { Text = "Checking your setup…", FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = LauncherUi.Text, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _steps = new() { FontSize = 12, Foreground = LauncherUi.Muted, Margin = new Thickness(0, 8, 0, 0), IsVisible = false, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _activity = new() { FontSize = 11, Foreground = LauncherUi.Muted, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly StatusCard _cardEngine = new("Garden Godot engine");
    readonly StatusCard _cardFo4 = new("Fallout 4");
    readonly Button _btnSetup, _btnNoBuild, _btnBuildOnly, _btnEngine;
    readonly ProgressBar _progress;
    readonly TextBlock _statusLine;
    readonly Button _toggleOutput;
    readonly Border _outputPanel;
    readonly TextBox _output;
    readonly string[] _args;
    double _collapsedHeight;
    OnboardingWindow? _onboardingWindow;
    readonly LogBuffer _gameLog = new();
    DevLoggerWindow? _loggerWindow;
    readonly CheckBox _masterDebugToggle;
    bool _masterDebugEnabled;

    public MainWindow(string[] args)
    {
        _args = args;

        Title = "Garden Engine · Developer Launcher";
        Width = 980;
        Height = 700;
        MinWidth = 820;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI, Ubuntu, Cantarell, sans-serif");
        LauncherUi.ApplyChrome(this);
        Background = new SolidColorBrush(Color.Parse("#090D14"));

        var surfaceBg = new SolidColorBrush(Color.Parse("#0F1520"));
        var cardBg = new SolidColorBrush(Color.Parse("#131C2B"));
        var lineBorder = new SolidColorBrush(Color.Parse("#222E40"));
        var activeBg = new SolidColorBrush(Color.Parse("#166534"));
        var activeBorder = new SolidColorBrush(Color.Parse("#22C55E"));

        var logo = new Image { Width = 40, Height = 40, Source = LauncherUi.LoadIcon(), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var h1 = new TextBlock { Text = "Garden Engine", Foreground = LauncherUi.Text, FontWeight = FontWeight.Bold, FontSize = 19 };
        var h2 = new TextBlock { Text = "Developer Launcher · GitHub sync, Godot 4.8 build, and project tools", Foreground = new SolidColorBrush(Color.Parse("#94A3B8")), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
        var titles = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Children = { h1, h2 } };

        var graphButton = new Button
        {
            Content = Icons.LabelWithIcon(Icons.Graph, "Code Graph", new SolidColorBrush(Color.Parse("#38BDF8")), LauncherUi.Text, 14, 12.5),
            Height = 34,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.Parse("#151D2B")),
            BorderBrush = new SolidColorBrush(Color.Parse("#2B3B52")),
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        graphButton.Click += (_, _) =>
        {
            string? repoRoot = Root.Length == 0
                ? null
                : Directory.Exists(Path.Combine(Root, "opencw"))
                    ? Root
                    : Path.GetFullPath(Path.Combine(Root, ".."));
            new GraphWindow(
                previewRoot: repoRoot is not null && Directory.Exists(Path.Combine(repoRoot, "opencw")) ? repoRoot : null,
                localWorkspaceRoot: repoRoot is not null && Directory.Exists(repoRoot) ? repoRoot : null).Show(this);
        };

        var onboardingButton = new Button
        {
            Content = "Onboarding",
            Foreground = LauncherUi.Text,
            FontSize = 12.5,
            Height = 34,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.Parse("#151D2B")),
            BorderBrush = new SolidColorBrush(Color.Parse("#2B3B52")),
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        onboardingButton.Click += (_, _) => OpenOnboarding();

        var loggerButton = new Button
        {
            Content = "Dev Logger",
            Foreground = LauncherUi.Text,
            FontSize = 12.5,
            Height = 34,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.Parse("#151D2B")),
            BorderBrush = new SolidColorBrush(Color.Parse("#2B3B52")),
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        loggerButton.Click += (_, _) => OpenDevLogger();

        var headerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        headerButtons.Children.Add(loggerButton);
        headerButtons.Children.Add(onboardingButton);
        headerButtons.Children.Add(graphButton);

        var headerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(headerButtons, Dock.Right);
        DockPanel.SetDock(logo, Dock.Left);
        headerDock.Children.Add(headerButtons);
        headerDock.Children.Add(logo);
        headerDock.Children.Add(titles);
        var header = new Border
        {
            Child = headerDock,
            Padding = new Thickness(24, 14),
            Background = surfaceBg,
            BorderBrush = lineBorder,
            BorderThickness = new Thickness(0, 0, 0, 1)
        };

        _progress = new ProgressBar { IsIndeterminate = false, IsVisible = false, Height = 4, Margin = new Thickness(0, 8, 0, 0), Background = LauncherUi.SurfaceAlt, Foreground = LauncherUi.Blue, CornerRadius = new CornerRadius(2) };
        var nextStack = new StackPanel { Orientation = Orientation.Vertical };
        nextStack.Children.Add(_next);
        nextStack.Children.Add(_steps);
        nextStack.Children.Add(_activity);
        nextStack.Children.Add(_progress);
        var nextBox = new Border
        {
            Child = nextStack,
            Background = cardBg,
            BorderBrush = new SolidColorBrush(Color.Parse("#293C56")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 12),
            Margin = new Thickness(0, 0, 0, 12)
        };

        var bentoGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto")
        };
        _cardDotnet.Margin = new Thickness(0, 0, 6, 10);
        _cardAccount.Margin = new Thickness(6, 0, 0, 10);
        _cardSource.Margin = new Thickness(0, 0, 6, 10);
        _cardFo4.Margin = new Thickness(6, 0, 0, 10);
        _cardEngine.Margin = new Thickness(0, 0, 0, 0);

        Grid.SetRow(_cardDotnet, 0); Grid.SetColumn(_cardDotnet, 0);
        Grid.SetRow(_cardAccount, 0); Grid.SetColumn(_cardAccount, 1);
        Grid.SetRow(_cardSource, 1); Grid.SetColumn(_cardSource, 0);
        Grid.SetRow(_cardFo4, 1); Grid.SetColumn(_cardFo4, 1);
        Grid.SetRow(_cardEngine, 2); Grid.SetColumn(_cardEngine, 0); Grid.SetColumnSpan(_cardEngine, 2);

        bentoGrid.Children.Add(_cardDotnet);
        bentoGrid.Children.Add(_cardAccount);
        bentoGrid.Children.Add(_cardSource);
        bentoGrid.Children.Add(_cardFo4);
        bentoGrid.Children.Add(_cardEngine);

        _masterDebugEnabled = LauncherSettings.GetBool(LauncherSettings.MasterDebugModeKey, true);
        _masterDebugToggle = new CheckBox
        {
            Content = "Master Debug Mode",
            IsChecked = _masterDebugEnabled,
            Foreground = LauncherUi.Text,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        ToolTip.SetTip(_masterDebugToggle, "Passes GARDEN_DEBUG and GARDEN_DIAGNOSTICS (1 when on, 0 when off) to Godot.");
        _masterDebugToggle.IsCheckedChanged += (_, _) =>
        {
            _masterDebugEnabled = _masterDebugToggle.IsChecked == true;
            LauncherSettings.SetBool(LauncherSettings.MasterDebugModeKey, _masterDebugEnabled);
            Status($"Master Debug Mode: {(_masterDebugEnabled ? "ON" : "OFF")}.");
        };

        var toolRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                ToolAction("Run Tests", () => RunDevTests()),
                ToolAction("Play Game", () => PlayGameDirectly()),
                ToolAction("Kill Godot", () => KillGodot()),
                ToolAction("Tail Godot Log", () => TailGodotLog()),
                ToolAction("Copy Diagnostics", async () => await CopyDiagnosticsAsync()),
                _masterDebugToggle,
            }
        };

        var bodyStack = new StackPanel { Orientation = Orientation.Vertical };
        bodyStack.Children.Add(nextBox);
        bodyStack.Children.Add(bentoGrid);
        bodyStack.Children.Add(toolRow);
        var cards = new Border
        {
            Child = new ScrollViewer { Content = bodyStack, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto },
            Padding = new Thickness(24, 16)
        };

        _output = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            Background = new SolidColorBrush(Color.FromRgb(9, 12, 16)), Foreground = Brushes.Gainsboro,
            BorderThickness = new Thickness(1), BorderBrush = lineBorder, CornerRadius = new CornerRadius(8),
            FontFamily = new FontFamily("Consolas, Liberation Mono, monospace"), FontSize = 12,
        };
        var outputScroll = new ScrollViewer { Content = _output, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        _outputPanel = new Border { Child = outputScroll, Padding = new Thickness(24, 0, 24, 12), Height = 175, IsVisible = false };

        _btnSetup = LauncherUi.PillButton("Set up & Open Editor", true, double.NaN, 38);
        _btnSetup.Padding = new Thickness(18, 0);
        _btnSetup.Background = activeBg;
        _btnSetup.BorderBrush = activeBorder;
        _btnSetup.BorderThickness = new Thickness(1);
        _btnSetup.Margin = new Thickness(0);

        _btnNoBuild = LauncherUi.PillButton("Open editor", false, double.NaN, 38);
        _btnBuildOnly = LauncherUi.PillButton("Set up only", false, double.NaN, 38);
        _btnEngine = LauncherUi.PillButton("Choose engine…", false, double.NaN, 38);
        _btnNoBuild.Padding = _btnBuildOnly.Padding = _btnEngine.Padding = new Thickness(14, 0);
        _btnNoBuild.Margin = _btnBuildOnly.Margin = _btnEngine.Margin = new Thickness(0, 0, 8, 0);

        _btnSetup.Click += (_, _) => Start(true, true);
        _btnNoBuild.Click += (_, _) => Start(false, true);
        _btnBuildOnly.Click += (_, _) => Start(true, false);
        _btnEngine.Click += (_, _) => Start(true, true, pickEngine: true);
        ToolTip.SetTip(_btnNoBuild, "Skip the builds and just open the editor");
        ToolTip.SetTip(_btnBuildOnly, "Set up and build, but don't open the editor");
        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actionRow.Children.Add(_btnEngine);
        actionRow.Children.Add(_btnBuildOnly);
        actionRow.Children.Add(_btnNoBuild);
        actionRow.Children.Add(_btnSetup);

        _statusLine = new TextBlock { Foreground = new SolidColorBrush(Color.Parse("#94A3B8")), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        _toggleOutput = new Button
        {
            Content = "Show output ▾",
            Background = new SolidColorBrush(Color.Parse("#151D2B")),
            BorderBrush = lineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Foreground = LauncherUi.Blue,
            FontSize = 11.5,
            Padding = new Thickness(10, 5),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        _toggleOutput.Click += (_, _) => ToggleOutput();
        var footerLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Children = { _toggleOutput, _statusLine } };

        var footerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(actionRow, Dock.Right);
        DockPanel.SetDock(footerLeft, Dock.Left);
        footerDock.Children.Add(actionRow);
        footerDock.Children.Add(footerLeft);
        var bar = new Border
        {
            Child = footerDock,
            Padding = new Thickness(24, 12),
            Background = surfaceBg,
            BorderBrush = lineBorder,
            BorderThickness = new Thickness(0, 1, 0, 0)
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };
        Grid.SetRow(header, 0); Grid.SetRow(cards, 1); Grid.SetRow(_outputPanel, 2); Grid.SetRow(bar, 3);
        root.Children.Add(header); root.Children.Add(cards); root.Children.Add(_outputPanel); root.Children.Add(bar);
        Content = root;

        Opened += (_, _) => OnLoaded();
    }

    void ToggleOutput()
    {
        bool show = !_outputPanel.IsVisible;
        double dh = _outputPanel.Height;
        _outputPanel.IsVisible = show;
        _toggleOutput.Content = show ? "Hide output ▴" : "Show output ▾";

        var wa = Screens.Primary?.WorkingArea;
        if (show)
        {
            _collapsedHeight = Height;
            double newHeight = Height + dh;
            if (wa is { } r) newHeight = Math.Min(newHeight, r.Height);
            Height = newHeight;
        }
        else
        {
            Height = _collapsedHeight > 0 ? _collapsedHeight : Math.Max(MinHeight, Height - dh);
        }
    }

    void OnLoaded()
    {
        _root = ResolveRoot() ?? "";
        _git = new GitService(Root.Length > 0 ? Root : AppContext.BaseDirectory, SourceUrl);
        if (Root.Length == 0) { RunWork(() => { CheckDotnet(); CheckAccount(); CheckClone(); }); return; }
        string a0 = _args.Length > 0 ? _args[0] : "";
        if (Eq(a0, "/build")) { Start(true, false); return; }
        if (Eq(a0, "/nobuild")) { Start(false, true); return; }
        if (Eq(a0, "/engine")) { Start(true, true, pickEngine: true, engineArg: _args.Length > 1 ? _args[1] : null); return; }
        RunChecks();
    }

    void RunChecks() => RunWork(() => { CheckDotnet(); CheckAccount(); CheckSource(); CheckEngine(); CheckFallout4(); Ready(); });

    bool CheckDotnet()
    {
        _cardDotnet.Set(CardState.Busy, "Checking…");
        string? v = LauncherProcess.Capture("dotnet", "--version");
        if (v is null)
        {
            _cardDotnet.Set(CardState.Error, "Not found on PATH.", "Get .NET", () => LauncherProcess.OpenUrl("https://dotnet.microsoft.com/download"));
            return false;
        }
        if (!int.TryParse(v.Trim().Split('.')[0], out int major) || major < MinDotnet)
        {
            _cardDotnet.Set(CardState.Error, $".NET SDK {v.Trim()} is too old - the project needs {MinDotnet}+.", "Get .NET", () => LauncherProcess.OpenUrl("https://dotnet.microsoft.com/download"));
            return false;
        }
        _cardDotnet.Set(CardState.Ok, $".NET SDK {v.Trim()}", extra: $"Builds the C# projects. Needs {MinDotnet}+.");
        return true;
    }

    bool CheckAccount()
    {
        _cardAccount.Set(CardState.Busy, "Checking your GitHub sign-in…");
        var (state, message) = GitService.VerifyOrg();
        switch (state)
        {
            case GitService.OrgState.Member: _cardAccount.Set(CardState.Ok, message, extra: "Lets you clone and pull the private repo."); return true;
            case GitService.OrgState.Unverified: _cardAccount.Set(CardState.Warn, message, "Retry", () => RunWork(() => CheckAccount())); return true;
            default: _cardAccount.Set(CardState.Warn, message, "Sign in", SignIn); return false;
        }
    }

    void CheckSource()
    {
        _cardSource.Set(CardState.Busy, "Contacting GitHub…");
        if (!_git.IsRepo)
        {
            _cardSource.Set(CardState.Warn, "Not a git checkout, so it can't be verified against GitHub.");
            return;
        }
        var s = _git.CheckSource();
        switch (s.Reach)
        {
            case GitService.RemoteReachability.Ok when s.Behind == 0:
                _cardSource.Set(CardState.Ok, s.Ahead > 0
                    ? $"Up to date with {s.Branch} (you're {s.Ahead} ahead)."
                    : $"Up to date with GitHub {s.Branch}.", extra: SourceExtra(s));
                break;
            case GitService.RemoteReachability.Ok when s.LocalOnlyBranch is not null:
                _cardSource.Set(CardState.Warn,
                    Divergence(s) + $" You're on \"{s.LocalOnlyBranch}\", so switch to {s.Branch} to pull.", extra: SourceExtra(s));
                break;
            case GitService.RemoteReachability.Ok:
                _cardSource.Set(CardState.Warn, Divergence(s), "Pull latest", PullLatest, SourceExtra(s));
                break;
            case GitService.RemoteReachability.Auth:
                _cardSource.Set(CardState.Warn, "Not signed in to github.com (private repo).", "Sign in", SignIn);
                break;
            case GitService.RemoteReachability.Offline:
                _cardSource.Set(CardState.Warn, "GitHub unreachable (offline).", "Retry", () => RunWork(CheckSource));
                break;
            default:
                _cardSource.Set(CardState.Warn, s.Error ?? "Couldn't determine source state.");
                break;
        }
    }

    bool CheckFallout4()
    {
        _cardFo4.Set(CardState.Busy, OperatingSystem.IsWindows() ? "Scanning registry & Steam…" : "Scanning Steam libraries…");
        string? install = Fallout4Locator.FindFallout4();
        if (install is not null)
        {
            var (dataOk, dataMsg) = LauncherDiagnostics.CheckFallout4Data(install);
            _cardFo4.Set(dataOk ? CardState.Ok : CardState.Warn, install, extra: dataMsg);
            return dataOk;
        }
        _cardFo4.Set(CardState.Warn, "Not found. Conversion needs your own copy.", "Locate…", LocateFo4);
        return false;
    }

    void PullLatest() => RunWork(() =>
    {
        _cardSource.Set(CardState.Busy, "Pulling latest from GitHub…");
        string? err = _git.Pull(out int n, out string? note, out bool attention);
        if (err is null)
        {
            Log($"Pulled {n} commit(s) from GitHub.");
            if (note is not null) Log(note);
            CheckSource();
            if (attention) _cardSource.Set(CardState.Warn, note!); else if (note is not null) Status(note);
        }
        else { _cardSource.Set(CardState.Error, err); Log("Pull failed: " + err); }
    });

    async void SignIn()
    {
        try
        {
            LauncherProcess.OpenUrl("https://github.com/settings/tokens/new?scopes=repo&description=Garden%20dev%20launcher");
            string? token = await LauncherDialogs.PromptTextAsync(this,
                "Easiest: run `gh auth login` in a terminal, then leave this box empty and press OK to re-check.\n\n" +
                "Or a browser opened to GitHub's token page: create a token with the repo scope and paste it here:",
                "Sign in to GitHub");
            if (string.IsNullOrWhiteSpace(token)) { GitService.ResetTokenCache(); RunWork(() => { CheckAccount(); CheckSource(); }); return; }
            string? err = GitService.SaveToken("x-access-token", token.Trim());
            if (err is not null) { await LauncherDialogs.ShowMessageAsync(this, "Couldn't save the token: " + err, "Sign in"); return; }
            RunWork(() => { CheckAccount(); CheckSource(); });
        }
        catch (Exception ex) { Log("[X] Sign in failed: " + ex.Message); }
    }

    async void LocateFo4()
    {
        try
        {
            string? exe = await LauncherDialogs.PromptOpenFileAsync(this, "Locate Fallout4.exe", new[] { "Fallout4.exe", "*.exe" });
            if (exe is null) return;
            string dir = Path.GetDirectoryName(exe)!;
            if (!Fallout4Locator.IsValidInstall(dir))
            {
                _cardFo4.Set(CardState.Warn, "That folder has no Fallout4.exe / Data/Fallout4.esm.", "Locate…", LocateFo4);
                return;
            }
            string? saveErr = LauncherSettings.SetFallout4Path(dir);
            if (saveErr is not null)
            {
                Log("[!] Found Fallout 4 but couldn't save the path: " + saveErr);
                _cardFo4.Set(CardState.Warn, dir + "  (not saved - see output)", "Locate…", LocateFo4);
                return;
            }
            Log($"Fallout 4 path saved: {dir}");
            _cardFo4.Set(CardState.Ok, dir);
        }
        catch (Exception ex) { Log("[X] Locate failed: " + ex.Message); }
    }

    void Start(bool doBuild, bool doLaunch, bool pickEngine = false, string? engineArg = null)
    {
        RunWork(() =>
        {
            StartSteps(doBuild, doLaunch);
            if (!CheckDotnet()) { Step(0, "fail"); Fail("The .NET SDK is required."); return; }
            if (!CheckAccount()) { Step(0, "fail"); Fail("Sign in to GitHub with an account in the G-A-R-D-E-N org first."); return; }
            if (Root.Length == 0) { Step(0, "fail"); Fail("Clone Garden Engine first (the Source card)."); return; }
            CheckSource();
            CheckFallout4();
            Step(0, "ok"); Step(1, "run");

            Status(pickEngine ? "Choosing engine…" : "Resolving engine…");
            string engineDir = EngineDir0;
            string? godot = ResolveEngine(pickEngine, ref engineArg, ref engineDir, out bool cancelled);
            if (cancelled) { Step(1, "fail"); Fail("Engine setup cancelled."); return; }
            godot ??= DownloadEngine(ref engineDir);
            if (godot is null) { Step(1, "fail"); Fail("Couldn't locate or download the engine."); return; }

            if (!OperatingSystem.IsWindows()) LauncherProcess.MakeExecutable(godot);
            string? ver = LauncherProcess.Capture(godot, "--version");
            if (ver is null || !ver.Contains(".double."))
            {
                Log($"[X] {godot} isn't a double-precision build (reported \"{ver?.Trim()}\").");
                Step(1, "fail");
                Fail("Wrong engine build: it needs the double-precision editor.");
                ShowOutput();
                return;
            }
            Log($"Engine: {godot}");
            LauncherProcess.WriteVsCodeSettings(Root, godot);
            if (!CheckEngine(godot)) { Step(1, "fail"); Fail("The engine or project .NET SDK does not match the checkout. See the engine card."); return; }

            Step(1, "ok");
            if (doBuild)
            {
                Step(2, "run");
                Status("Building Radicle (native C++, can take several minutes)…");
                if (!BuildRadicle()) { Step(2, "fail"); Fail("Radicle build failed - see output."); ShowOutput(); return; }
                Step(2, "ok"); Step(3, "run");
                Status("Building C#…");
                Log("Building C# (dotnet build)…");
                int rc = LauncherProcess.Run("dotnet", "build -v quiet --nologo", Root, Log);
                if (rc != 0) { Step(3, "fail"); Fail("C# build failed, see output."); ShowOutput(); return; }
                Log("C# build OK.");
                Step(3, "ok");
            }

            if (!doLaunch) { Done("Setup complete."); return; }

            Step(4, "run");
            Status("Opening the editor…");
            try
            {
                if (!OperatingSystem.IsWindows()) LauncherProcess.MakeExecutable(godot);
                var psi = new ProcessStartInfo
                {
                    FileName = godot,
                    Arguments = $"-e --path \"{Root.TrimEnd(Path.DirectorySeparatorChar)}\"",
                    WorkingDirectory = Path.GetDirectoryName(godot)!,
                    UseShellExecute = false,
                };
                LauncherProcess.GiveGodotDotnet(psi, Log);
                LauncherChecks.ApplyMasterDebugEnvironment(psi, _masterDebugEnabled);
                LauncherChecks.StartEditor(psi, Root, Log);
            }
            catch (Exception ex) { Step(4, "fail"); Fail("Couldn't start the editor: " + ex.Message); return; }
            Step(4, "ok");
            Done("Editor launching. The first open imports assets and may take a while.");
        });
    }

    string? ResolveEngine(bool pickEngine, ref string? engineArg, ref string engineDir, out bool cancelled)
    {
        cancelled = false;
        string? ocGodot = null;
        if (!pickEngine)
        {
            string? env = Environment.GetEnvironmentVariable("OC_GODOT")?.Trim().Trim('"');
            if (!string.IsNullOrEmpty(env))
            {
                if (File.Exists(env)) return env;
                Log($"[!] OC_GODOT is set but not a file: {env} - ignoring it.");
            }
        }
        if (!pickEngine && File.Exists(EngineCfg))
        {
            string? p = LauncherProcess.ReadFirstLine(EngineCfg);
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) ocGodot = p;
        }
        if (!pickEngine)
        {
            string? found = EngineLocator.FindEngine(Root, out _);
            if (found is not null) return found;
        }
        if (engineArg is not null)
        {
            if (File.Exists(engineArg)) { LauncherProcess.Save(EngineCfg, engineArg); return engineArg; }
            engineDir = engineArg;
            return null;
        }

        int picked = Block(() => LauncherDialogs.ChooseAsync(this, "No engine found. Where should the double-precision Godot editor go?", "Engine setup",
            $"Download into this repo\n({EngineDir0})", "Download into a folder I choose", "Use an editor executable I already have"));
        var step = EngineSetup.FromChoice(picked, EngineDir0,
            () => Block(() => LauncherDialogs.PromptOpenFileAsync(this, "Select " + EngineLocator.EngineExe, new[] { EngineLocator.EngineExe, "*" })),
            () => Block(() => LauncherDialogs.PromptFolderAsync(this, "Choose a folder to install the engine into")));
        switch (step.Step)
        {
            case EngineStep.Cancelled:
                cancelled = true;
                Log("[X] Engine setup cancelled.");
                return null;
            case EngineStep.UseExisting:
                LauncherProcess.Save(EngineCfg, step.Path!);
                return step.Path;
            default:
                engineDir = step.Path!;
                Log($"Installing engine to: {engineDir}");
                return null;
        }
    }

    string SourceExtra(GitService.SourceStatus s)
    {
        static string Short(string? sha) => string.IsNullOrEmpty(sha) ? "?" : sha[..Math.Min(7, sha.Length)];
        return $"{Root}  |  local {Short(s.LocalSha)}, GitHub {Short(s.RemoteSha)}";
    }

    static string Divergence(GitService.SourceStatus s)
    {
        string behind = $"Behind GitHub {s.Branch} by {s.Behind} commit{(s.Behind == 1 ? "" : "s")}";
        return s.Ahead > 0 ? $"{behind}, ahead by {s.Ahead} - pulling merges the two." : behind + ".";
    }

    bool CheckEngine(string? godot = null)
    {
        _cardEngine.Set(CardState.Busy, "Checking…");
        godot ??= EngineLocator.FindEngine(Root, out _);
        if (godot is null)
        {
            _cardEngine.Set(CardState.Warn, "Not installed.", "Download", () => Start(false, false));
            return false;
        }
        string? want = PinnedSdkVersion();
        string? local = EngineReleases.WorkingTreeSdkVersion(Root);
        bool synced = false;
        if (want is not null && local != want)
        {
            var sync = EngineInstaller.CheckoutSyncState(Root, godot, want, local);
            if (sync == EngineInstaller.SyncState.MissingPackages)
            {
                _cardEngine.Set(CardState.Error, $"OpenCommonwealth.csproj pins .NET SDK {local}, but nuget/godot-double-precision lacks its packages.",
                    "Restore packages", () => RestoreCheckoutPackages(godot, local), $"Copies the .NET SDK {local} packages from the pinned engine into {Root}.");
                return false;
            }
            if (sync != EngineInstaller.SyncState.Synced)
            {
                string found = local is null ? "is missing or has no readable Godot.NET.Sdk version" : sync == EngineInstaller.SyncState.Downgrade ? $"was downgraded to .NET SDK {local}" : $"was changed to .NET SDK {local}";
                _cardEngine.Set(CardState.Error, $"OpenCommonwealth.csproj {found}, but the checkout pins {want}.",
                    extra: $"An editor with a different engine rewrote it. Restore the pin with `git checkout -- OpenCommonwealth.csproj` in {Root}, then retry. If you meant to change the SDK, commit it first.");
                return false;
            }
            want = local;
            synced = true;
        }
        string? have = EngineInstaller.InstalledSdkVersion(godot, want);
        string? marker = LauncherProcess.ReadFirstLine(Path.Combine(Path.GetDirectoryName(godot)!, ".engine-release"));
        string tag = marker ?? "unknown release";
        if (have is null || want is null)
        {
            _cardEngine.Set(CardState.Warn, $"{godot} ({tag}) - couldn't compare its .NET SDK with the checkout.");
            return true;
        }
        if (!LauncherChecks.SdkMatches(have, want))
        {
            _cardEngine.Set(CardState.Warn, $"Engine has .NET SDK {have}, checkout pins {want}.", "Update engine", UpdateEngine);
            return false;
        }
        var latest = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OC_GODOT")) ? EngineReleases.LatestCached(out _) : null;
        if (latest is not null && EngineReleases.IsNewer(marker, have, latest))
        {
            _cardEngine.Set(CardState.Warn, $"Update available: {latest.Tag} ({latest.SdkVersion ?? "unknown SDK"}), installed {tag} ({have}).", "Update engine", UpdateEngineToLatest, godot);
            return true;
        }
        string note = synced ? "matches the checkout (not committed yet)." : "matches the checkout.";
        _cardEngine.Set(CardState.Ok, $"{tag} - .NET SDK {have} {note}", extra: godot);
        return true;
    }

    void UpdateEngine() => UpdateEngine(false);

    void UpdateEngineToLatest() => UpdateEngine(true);

    void RestoreCheckoutPackages(string godot, string? sdk) => RunWork(() =>
    {
        string? tag = EngineReleases.PinnedReleaseTag(Root);
        if (tag is not null && File.Exists(godot) && EngineInstaller.SyncCheckoutNugetAndPin(Root, godot, tag, sdk, Log) is null)
        {
            if (!CheckEngine()) { Fail("Checkout packages copied, but the engine still doesn't match the checkout. See the engine card."); ShowOutput(); return; }
            Done("Checkout packages restored.");
            return;
        }
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OC_GODOT")))
        {
            Fail("OC_GODOT points at your own engine and didn't provide the needed .NET SDK packages.");
            return;
        }
        string? current = EngineInstaller.FindEngine(EngineCfg, EngineDir0);
        string dir = current is null ? EngineDir0 : Path.GetDirectoryName(current)!;
        string? exe = EngineInstaller.Download(Root, EngineCfg, ref dir, Log, requirePackages: false);
        if (exe is null) { Fail("Engine package restore failed."); ShowOutput(); return; }
        EngineReleases.ResetLatestCache();
        if (tag is not null && EngineInstaller.SyncCheckoutNugetAndPin(Root, exe, tag, sdk, Log) is string syncErr)
        { Fail($"Engine installed, but checkout packages could not be restored: {syncErr}"); ShowOutput(); return; }
        if (!CheckEngine()) { Fail("Engine installed, but it doesn't match the checkout. See the engine card."); ShowOutput(); return; }
        Done("Checkout packages restored.");
    });

    void UpdateEngine(bool latest) => RunWork(() =>
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OC_GODOT")))
        {
            Fail("OC_GODOT points at your own engine; update that one or unset OC_GODOT.");
            return;
        }
        string? current = EngineInstaller.FindEngine(EngineCfg, EngineDir0);
        string dir = current is null ? EngineDir0 : Path.GetDirectoryName(current)!;
        if (DownloadEngine(ref dir, latest) is null) { Fail("Engine update failed."); ShowOutput(); return; }
        EngineReleases.ResetLatestCache();
        if (!CheckEngine()) { Fail("Engine installed, but it doesn't match the checkout. See the engine card."); ShowOutput(); return; }
        Done("Engine updated.");
    });

    string? PinnedSdkVersion() => EngineReleases.PinnedSdkVersion(Root);

    static string? ResolveRoot()
    {
        string here = AppContext.BaseDirectory;
        string? saved = LauncherSettings.Get("ProjectPath");
        foreach (string? dir in new[] { here, Path.Combine(here, "opencw"), saved })
            if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "project.godot")))
                return dir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return null;
    }

    void CheckClone()
    {
        _cardSource.Set(CardState.Warn, "No Garden Engine checkout found next to the launcher.", "Clone…", CloneRepo);
        _cardEngine.Set(CardState.Idle, "Clone Garden Engine first.");
        _cardFo4.Set(CardState.Idle, "Clone Garden Engine first.");
        Ready();
    }

    async void CloneRepo()
    {
        try
        {
            string? parent = await LauncherDialogs.PromptFolderAsync(this, "Choose where to put the Garden-Engine folder");
            if (parent is null) return;
            string dest = Path.Combine(parent, "Garden-Engine");
            RunWork(() =>
            {
                _cardSource.Set(CardState.Busy, "Cloning Garden-Engine…");
                string? err = _git.Clone(dest, m => { _cardSource.Set(CardState.Busy, m); Status(m); });
                if (err is not null)
                {
                    bool auth = err.Contains("sign-in", StringComparison.OrdinalIgnoreCase);
                    _cardSource.Set(CardState.Warn, err, auth ? "Sign in" : "Clone…", auth ? (Action)SignIn : CloneRepo);
                    Log("[X] Clone failed: " + err);
                    return;
                }
                string project = Path.Combine(dest, "opencw");
                string? saveErr = LauncherSettings.Set("ProjectPath", project);
                if (saveErr is not null) Log("[!] Cloned, but couldn't remember the location: " + saveErr);
                _root = project + Path.DirectorySeparatorChar;
                _git = new GitService(Root, SourceUrl);
                Log("Cloned to " + dest);
                CheckSource(); CheckEngine(); CheckFallout4(); Ready();
            });
        }
        catch (Exception ex) { Log("[X] Clone failed: " + ex.Message); }
    }

    string? DownloadEngine(ref string engineDir, bool latest = false)
    {
        Status("Downloading the editor…");
        Log("Downloading the editor. This takes a few minutes.");
        ShowOutput();
        return latest ? EngineInstaller.DownloadLatest(Root, EngineCfg, ref engineDir, Log) : EngineInstaller.Download(Root, EngineCfg, ref engineDir, Log);
    }

    bool BuildRadicle()
    {
        string radicle = Path.Combine(Root, "native", "radicle");
        string? cmake = LauncherProcess.FindOnPath("cmake") ?? (OperatingSystem.IsWindows() ? LauncherProcess.VsCmake() : null);
        if (cmake is null)
        {
            if (LauncherChecks.ValidRadicle(Root, radicle, Log)) { Log("cmake not found - using the verified prebuilt Radicle."); return true; }
            Log(OperatingSystem.IsWindows()
                ? "[X] cmake not found. Install Visual Studio 2022 with \"Desktop development with C++\" (includes CMake) and Python 3."
                : "[X] cmake not found. Install CMake 3.25+, GCC 13+ or Clang 17+, and Python 3.");
            return false;
        }
        string build = Path.Combine(radicle, "build");
        Log("Building Radicle (cmake)…");
        if (LauncherProcess.Run(cmake, $"-S \"{radicle}\" -B \"{build}\" -DCMAKE_BUILD_TYPE=Release", Root, Log) != 0) return false;
        if (LauncherProcess.Run(cmake, $"--build \"{build}\" --config Release --target radicle_c --parallel", Root, Log) != 0) return false;
        Log("Radicle built.");
        return true;
    }

    int _busyFlag;

    void RunWork(Action work)
    {
        if (Interlocked.CompareExchange(ref _busyFlag, 1, 0) != 0) return;
        UI(() => { SetButtons(false); _progress.IsVisible = true; _progress.IsIndeterminate = true; }); ClockStart();
        Task.Run(() =>
        {
            try { work(); }
            catch (Exception ex) { Log("[X] Unexpected error: " + ex.Message); Status("Error, see output."); UI(() => { for (int i = 0; i < _stepState.Length; i++) if (_stepState[i] == "run") Step(i, "fail"); }); }
            finally { ClockStop(); UpdateNext(); Interlocked.Exchange(ref _busyFlag, 0); UI(() => { SetButtons(true); _progress.IsIndeterminate = false; _progress.IsVisible = false; }); }
        });
    }

    void SetButtons(bool on)
    {
        foreach (var b in new[] { _btnSetup, _btnNoBuild, _btnBuildOnly, _btnEngine }) b.IsEnabled = on;
    }

    void UI(Action a) { if (Dispatcher.UIThread.CheckAccess()) a(); else Dispatcher.UIThread.Post(a); }

    static T Block<T>(Func<Task<T>> uiWork)
    {
        if (Dispatcher.UIThread.CheckAccess())
            throw new InvalidOperationException("Block() called on the UI thread; await the *Async method instead.");
        return Dispatcher.UIThread.InvokeAsync(uiWork).GetAwaiter().GetResult();
    }

    const int MaxOutputChars = 200_000;
    readonly System.Text.StringBuilder _outputBuf = new();

    void Log(string line) => UI(() =>
    {
        if (!string.IsNullOrWhiteSpace(line)) _lastLine = line.Trim();
        _outputBuf.Append(line).Append('\n');
        if (_outputBuf.Length > MaxOutputChars) _outputBuf.Remove(0, _outputBuf.Length - MaxOutputChars);
        _output.Text = _outputBuf.ToString();
        _output.CaretIndex = _output.Text.Length;
    });
    void Status(string s) => UI(() => _statusLine.Text = s);
    void Ready() { Status("Ready."); UpdateNext(); }

    void UpdateNext() => UI(() =>
    {
        var blockers = new (StatusCard card, string msg)[]
        {
            (_cardDotnet, "install the .NET SDK."),
            (_cardAccount, "sign in to GitHub with an account in the G-A-R-D-E-N org."),
            (_cardSource, "bring the source up to date."),
            (_cardEngine, "install or update the Garden Godot engine."),
        };
        if (blockers.Any(x => x.card.State == CardState.Busy)) { _next.Text = "Checking your setup…"; return; }
        foreach (var (card, msg) in blockers)
            if (card.State is CardState.Warn or CardState.Error) { _next.Text = $"Next: {msg} ({card.Detail})"; return; }
        var idle = blockers.FirstOrDefault(x => x.card.State == CardState.Idle);
        if (idle.card is not null) { _next.Text = "Next: " + idle.card.Detail; return; }
        _next.Text = _cardFo4.State == CardState.Warn
            ? "All set. Press Set up & Open Editor. (Fallout 4 not found: only needed for asset conversion.)"
            : "All set. Press Set up & Open Editor.";
    });

    static readonly string[] StepNames = { "Checks", "Engine", "Radicle", "C# build", "Editor" };
    readonly string[] _stepState = new string[StepNames.Length];
    readonly Stopwatch _clock = new();
    DispatcherTimer? _tick;
    string _lastLine = "";

    void Step(int i, string state) => UI(() =>
    {
        _stepState[i] = state;
        _steps.IsVisible = true;
        _steps.Text = string.Join("   ", StepNames.Select((n, k) => (_stepState[k] switch
        {
            "run" => "▶ ", "ok" => "✔ ", "fail" => "✖ ", "skip" => "– ", _ => "○ ",
        }) + n));
    });

    void StartSteps(bool doBuild, bool doLaunch)
    {
        UI(() =>
        {
            for (int i = 0; i < StepNames.Length; i++) _stepState[i] = "wait";
            if (!doBuild) { _stepState[2] = "skip"; _stepState[3] = "skip"; }
            if (!doLaunch) _stepState[4] = "skip";
        });
        Step(0, "run");
        ShowOutput();
    }

    void ClockStart() => UI(() =>
    {
        _clock.Restart();
        _lastLine = "";
        _steps.IsVisible = false;
        _tick ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick -= OnTick; _tick.Tick += OnTick; _tick.Start();
    });

    void ClockStop() => UI(() => { _tick?.Stop(); _clock.Stop(); _activity.Text = ""; });

    void OnTick(object? s, EventArgs e) =>
        _activity.Text = $"{(int)_clock.Elapsed.TotalMinutes}:{_clock.Elapsed.Seconds:00} elapsed" + (_lastLine.Length > 0 ? "  |  " + _lastLine : "");
    void Done(string s) { Status(s); Log(s); }
    void Fail(string s) { Status(s); Log("[X] " + s); }
    static Button ToolAction(string text, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            Height = 28,
            Padding = new Thickness(10, 0),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.Parse("#141820")),
            Foreground = new SolidColorBrush(Color.Parse("#CBD5E1")),
            BorderBrush = new SolidColorBrush(Color.Parse("#222732")),
            BorderThickness = new Thickness(1),
            FontSize = 11.5,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    void RunDevTests()
    {
        if (!_outputPanel.IsVisible) ToggleOutput();
        RunWork(() =>
        {
            Status("Running launcher unit tests…");
            string repoRoot = Directory.Exists(Path.Combine(Root, "launcher"))
                ? Root
                : Path.GetFullPath(Path.Combine(Root, ".."));
            string proj = Path.Combine(repoRoot, "launcher", "GardenLauncher", "tests", "Launcher.Tests.csproj");
            if (!File.Exists(proj)) { Log("[!] Test project not found: " + proj); Status("Ready."); return; }
            int code = LauncherProcess.Run("dotnet", $"test \"{proj}\" --nologo", Root, Log);
            Status(code == 0 ? "All launcher tests passed." : $"Tests failed (exit {code}).");
        });
    }

    void PlayGameDirectly()
    {
        string? godot = EngineLocator.FindEngine(Root, out _);
        if (godot is null) { Log("[!] Godot engine not found."); Status("Godot engine not found."); return; }
        string projectDir = LauncherChecks.NormalizeProjectPath(
            File.Exists(Path.Combine(Root, "project.godot")) ? Root : Path.Combine(Root, "opencw"));
        if (!File.Exists(Path.Combine(projectDir, "project.godot"))) { Log("[!] opencw/project.godot not found."); return; }
        try
        {
            var logger = OpenDevLogger();
            bool masterDebug = _masterDebugEnabled;
            _gameLog.Add($"=== Launching {godot} --path \"{projectDir}\" (Master Debug Mode: {(masterDebug ? "ON" : "OFF")}) ===");
            var launched = LauncherChecks.StartGameCaptured(godot, projectDir,
                (line, isErr) => _gameLog.Add(line, isErr),
                code =>
                {
                    _gameLog.Add($"=== Game exited with code {code} ===");
                    UI(() => _loggerWindow?.SetStatus($"Game exited (code {code})."));
                }, Log, masterDebug: masterDebug);
            LauncherDiagnostics.TrackGodotProcess(launched);
            logger.SetStatus($"Game running (pid {launched.Id}).");
            Log($"Launched game with {godot} - output is in the Dev Logger.");
            Status("Game launched.");
        }
        catch (Exception ex) { Log("[X] Could not launch game: " + ex.Message); }
    }

    DevLoggerWindow OpenDevLogger()
    {
        if (_loggerWindow is { IsVisible: true })
        {
            _loggerWindow.Activate();
            return _loggerWindow;
        }
        var w = new DevLoggerWindow(_gameLog);
        w.Closed += (_, _) => { if (ReferenceEquals(_loggerWindow, w)) _loggerWindow = null; };
        _loggerWindow = w;
        w.Show();
        return w;
    }

    void KillGodot()
    {
        var (killed, failed) = LauncherDiagnostics.KillLaunchedGodotProcesses();
        string msg = killed == 0 && failed == 0
            ? "No launcher-started Godot processes are still running."
            : failed == 0
                ? $"Stopped {killed} Godot process(es) launched from here."
                : $"Stopped {killed} Godot process(es); {failed} could not be stopped.";
        Status(msg);
        Log(msg);
    }

    void TailGodotLog()
    {
        string? logPath = LauncherDiagnostics.FindLatestGodotLog();
        if (logPath is null) { Status("No Godot log file found in AppData."); return; }
        if (!LauncherDiagnostics.TryTailFile(logPath, 100, out string tail))
        {
            Status("Could not read Godot log.");
            Log("[X] " + tail);
            return;
        }
        if (!_outputPanel.IsVisible) ToggleOutput();
        _output.Text = $"=== {logPath} ===\n" + tail;
        _output.CaretIndex = _output.Text.Length;
        Status("Loaded latest Godot log.");
    }

    async Task CopyDiagnosticsAsync()
    {
        try
        {
            if (Clipboard is null) { Status("Clipboard unavailable."); return; }
            string root = Root;
            string output = _output.Text ?? "";
            string bundle = await Task.Run(() => LauncherDiagnostics.BuildDiagnosticBundle(root, output));
            await Clipboard.SetTextAsync(bundle);
            Status("Copied diagnostic bundle to clipboard.");
        }
        catch (Exception ex) { Status("Copy failed: " + ex.Message); }
    }

    void ShowOutput() => UI(() => { if (!_outputPanel.IsVisible) ToggleOutput(); });

    static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    void OpenOnboarding()
    {
        if (_onboardingWindow is { IsVisible: true })
        {
            _onboardingWindow.Activate();
            return;
        }
        _onboardingWindow = new OnboardingWindow();
        _onboardingWindow.Closed += (_, _) => _onboardingWindow = null;
        _onboardingWindow.Show();
    }
}

public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(desktop.Args ?? Array.Empty<string>());
        base.OnFrameworkInitializationCompleted();
    }
}
